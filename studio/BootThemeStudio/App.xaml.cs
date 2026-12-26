using System;
using System.IO;
using System.Windows;
using BootThemeStudio.Models;
using BootThemeStudio.Services;

namespace BootThemeStudio;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Headless CLI self-test support (`BootThemeStudio.exe --self-test <sampleImg> <sampleMp4> <outZip>`)
        if (e.Args.Length >= 4 && string.Equals(e.Args[0], "--self-test", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                RunSelfTest(e.Args[1], e.Args[2], e.Args[3]);
                Console.WriteLine("[SELF-TEST OK] Built and audited v1.1 Boot Theme package successfully.");
                Shutdown(0);
                return;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[SELF-TEST FAILED] " + ex);
                Shutdown(2);
                return;
            }
        }

        base.OnStartup(e);
    }

    private static void RunSelfTest(string sampleImgPath, string sampleMp4Path, string outZipPath)
    {
        var bmp = MediaProcessorService.LoadBitmapUnlocked(sampleImgPath);

        // 1. Wide 1920x720 Boot Image + Video + Welcome Video + Media Foundation check
        var bootAssets1920 = MediaProcessorService.ProcessBootImage(bmp, ImageCropMode.CoverFill, 0, 0, 1.0, StudioConstants.ResolutionWide1920);
        if (bootAssets1920.Splash1920Jpg == null || !BaselineJpeg444Encoder.IsValidJpu444Jpeg(bootAssets1920.Splash1920Jpg, 1920, 720))
            throw new InvalidOperationException("1920x720 JPEG failed 4:4:4 JPU check.");
        if (!BaselineJpeg444Encoder.IsValidJpu444Jpeg(bootAssets1920.Splash1280Jpg, 1280, 720))
            throw new InvalidOperationException("1280x720 JPEG failed 4:4:4 JPU check.");

        // 2. Standard 1280x720 Boot Image check
        var bootAssets1280 = MediaProcessorService.ProcessBootImage(bmp, ImageCropMode.CoverFill, 0, 0, 1.0, StudioConstants.ResolutionStandard1280);
        if (bootAssets1280.Splash1920Jpg != null)
            throw new InvalidOperationException("1280x720 theme should not emit splash_1920x720.jpg.");
        if (!BaselineJpeg444Encoder.IsValidJpu444Jpeg(bootAssets1280.Splash1280Jpg, 1280, 720))
            throw new InvalidOperationException("1280x720-only JPEG failed 4:4:4 JPU check.");
        var prev640Bmp = MediaProcessorService.DecodeBitmapFromBytes(bootAssets1280.Preview960Jpg);
        if (prev640Bmp.PixelWidth != 640 || prev640Bmp.PixelHeight != 360)
            throw new InvalidOperationException($"1280x720 Boot preview dimensions wrong: {prev640Bmp.PixelWidth}x{prev640Bmp.PixelHeight}");

        string tmpWork = Path.Combine(Path.GetTempPath(), "bt_studio_selftest_" + Guid.NewGuid().ToString("N")[..6]);
        string tmpWork1280 = Path.Combine(tmpWork, "std1280");
        string outZip1280 = Path.Combine(tmpWork, "studio-selftest-1280_v1.0.0_r1.zip");
        try
        {
            var vidAssets1920 = MediaProcessorService.ConvertVideosAsync(
                sampleMp4Path, sampleMp4Path, tmpWork, 0, 2.0, 0.5, ImageCropMode.CoverFill, panX: 0.0, panY: -0.6,
                targetResolution: StudioConstants.ResolutionWide1920).GetAwaiter().GetResult();
            if (!vidAssets1920.HasWelcomePreview || vidAssets1920.WelcomePreviewBytes == null || vidAssets1920.WelcomePoster960Jpg == null)
                throw new InvalidOperationException("Separate 1920x720 Welcome video did not produce preview + poster assets.");

            var wPosterBmp = MediaProcessorService.DecodeBitmapFromBytes(vidAssets1920.WelcomePoster960Jpg);
            if (wPosterBmp.PixelWidth != 960 || wPosterBmp.PixelHeight != 360)
                throw new InvalidOperationException($"1920x720 Welcome poster dimensions wrong: {wPosterBmp.PixelWidth}x{wPosterBmp.PixelHeight}");

            if (string.Equals(vidAssets1920.WelcomePreviewExtension, ".mp4", StringComparison.OrdinalIgnoreCase))
            {
                string tmpWPrev = Path.Combine(tmpWork, "check_wprev.mp4");
                File.WriteAllBytes(tmpWPrev, vidAssets1920.WelcomePreviewBytes);
                MediaProcessorService.InspectMp4File(tmpWPrev, out int pw, out int ph, out _, out bool pAvc, out bool pAud, out _, 960, 360);
                if (pw != 960 || ph != 360 || !pAvc || pAud)
                    throw new InvalidOperationException($"1920x720 Welcome preview MP4 invalid: {pw}x{ph} avc={pAvc} aud={pAud}");
            }

            var manifest1920 = new BootThemeManifest
            {
                Id = "studio-selftest-pack",
                Name = "Studio Self-Test Pack",
                Author = "BootThemeStudio",
                Version = "1.0.0",
                Revision = 1,
                Category = "OEM+",
                Description = "Automated .NET 10 Studio verification build (1920x720).",
                HasOnBoot = true,
                HasPowerOff = true,
                Resolution = StudioConstants.ResolutionWide1920,
                Tags = ["test", "gen5w"]
            };

            // Verify 1280x720 video transcode + 640x360 previews + Welcome preview + zip packaging
            var vidAssets1280 = MediaProcessorService.ConvertVideosAsync(
                sampleMp4Path, sampleMp4Path, tmpWork1280, 0, 2.0, 0.5, ImageCropMode.CoverFill, panX: 0.0, panY: 0.0,
                targetResolution: StudioConstants.ResolutionStandard1280).GetAwaiter().GetResult();
            if (!vidAssets1280.HasWelcomePreview || vidAssets1280.WelcomePreviewBytes == null || vidAssets1280.WelcomePoster960Jpg == null)
                throw new InvalidOperationException("Separate 1280x720 Welcome video did not produce 640x360 preview + poster.");
            var wPoster1280Bmp = MediaProcessorService.DecodeBitmapFromBytes(vidAssets1280.WelcomePoster960Jpg);
            if (wPoster1280Bmp.PixelWidth != 640 || wPoster1280Bmp.PixelHeight != 360)
                throw new InvalidOperationException($"1280x720 Welcome poster dimensions wrong: {wPoster1280Bmp.PixelWidth}x{wPoster1280Bmp.PixelHeight}");

            var manifest1280 = new BootThemeManifest
            {
                Id = "studio-selftest-1280",
                Name = "Studio Self-Test 1280x720",
                Author = "BootThemeStudio",
                Version = "1.0.0",
                Revision = 1,
                Category = "OEM+",
                Description = "Automated .NET 10 Studio verification build (1280x720).",
                HasOnBoot = true,
                HasPowerOff = true,
                Resolution = StudioConstants.ResolutionStandard1280,
                Tags = ["test", "gen5w", "1280x720"]
            };

            // Also verify zero-dependency Windows Media Foundation H.264 fallback for BOTH resolutions!
            string mfOut1920 = Path.Combine(tmpWork, "mf_test_1920x720.mp4");
            WindowsMediaFoundationTranscoder.TranscodeToSilentH264CustomSize(
                sampleMp4Path, mfOut1920, 1920, 720, 30, 8_000_000, 0, 1.5, ImageCropMode.CoverFill, 0.0, -0.6, true, default, 960, 360);
            if (!MediaProcessorService.InspectMp4File(mfOut1920, out int mfw, out int mfh, out _, out bool mfAvc, out bool mfAud, out string mfErr, 1920, 720))
                throw new InvalidOperationException($"Media Foundation 1920x720 MP4 check failed ({mfw}x{mfh} avc={mfAvc} aud={mfAud}): {mfErr}");

            string mfOut1280 = Path.Combine(tmpWork, "mf_test_1280x720.mp4");
            var (_, mfFrames640) = WindowsMediaFoundationTranscoder.TranscodeToSilentH264CustomSize(
                sampleMp4Path, mfOut1280, 1280, 720, 30, 6_000_000, 0, 1.5, ImageCropMode.CoverFill, 0.0, 0.0, true, default, 640, 360);
            if (!MediaProcessorService.InspectMp4File(mfOut1280, out int mfw2, out int mfh2, out _, out bool mfAvc2, out bool mfAud2, out string mfErr2, 1280, 720))
                throw new InvalidOperationException($"Media Foundation 1280x720 MP4 check failed ({mfw2}x{mfh2} avc={mfAvc2} aud={mfAud2}): {mfErr2}");
            if (mfFrames640.Count == 0 || mfFrames640[0].PixelWidth != 640 || mfFrames640[0].PixelHeight != 360)
                throw new InvalidOperationException("Media Foundation 1280x720 sampled preview frames were not 640x360.");

            BootThemePackager.BuildBootThemeZip(outZipPath, manifest1920, bootAssets1920, vidAssets1920);
            var audit1920 = BootThemePackager.ValidateZipArchive(outZipPath);
            if (!audit1920.IsValid)
                throw new InvalidOperationException("1920x720 Audit failed: " + string.Join("; ", audit1920.Errors));

            BootThemePackager.BuildBootThemeZip(outZip1280, manifest1280, bootAssets1280, vidAssets1280);
            var audit1280 = BootThemePackager.ValidateZipArchive(outZip1280);
            if (!audit1280.IsValid)
                throw new InvalidOperationException("1280x720 Audit failed: " + string.Join("; ", audit1280.Errors));

            // Verify LoadProjectFromZip round-trip for 1280x720
            var reloaded = BootThemePackager.LoadProjectFromZip(outZip1280, Path.Combine(tmpWork, "reload1280"));
            if (reloaded.Manifest.Resolution != StudioConstants.ResolutionStandard1280
                || reloaded.Splash1280Bytes == null
                || reloaded.ExtractedGoodbyeMp4Path == null
                || reloaded.ExtractedWelcomeMp4Path == null)
            {
                throw new InvalidOperationException("1280x720 LoadProjectFromZip round-trip missing assets.");
            }
        }
        finally
        {
            try { if (Directory.Exists(tmpWork)) Directory.Delete(tmpWork, recursive: true); } catch { }
        }
    }
}
