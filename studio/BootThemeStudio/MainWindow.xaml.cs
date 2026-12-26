using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using BootThemeStudio.Models;
using BootThemeStudio.Services;
using Microsoft.Win32;

namespace BootThemeStudio;

public partial class MainWindow : Window
{
    private readonly string _storeUrl = StudioConstants.DefaultStoreUrl;
    private readonly string _sessionWorkDir = Path.Combine(
        Path.GetTempPath(),
        "BootThemeStudio_Work_" + Guid.NewGuid().ToString("N")[..8]);

    private StoredStoreSession? _session;
    private bool _idManuallyEdited;
    private bool _isPlayingPreview;

    private BitmapSource? _rawBootSourceBitmap;
    private ProcessedBootImageAssets? _processedBootAssets;

    private string? _goodbyeInputPath;
    private string? _welcomeInputPath;
    private BitmapSource? _rawVideoSampleFrame;
    private BitmapSource? _rawWelcomeSampleFrame;
    private bool _previewingWelcomeVideo;
    private ProcessedVideoAssets? _processedVideoAssets;

    public MainWindow()
    {
        InitializeComponent();
        Directory.CreateDirectory(_sessionWorkDir);

        foreach (string c in BootThemeStoreClient.CachedOrDefaultCategories)
            CmbCategory.Items.Add(c);
        CmbCategory.SelectedIndex = 0;

        RefreshEncoderLabel();
        UpdateResolutionUi();
        UpdatePartStates();

        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
    }

    private string CurrentTargetResolution =>
        StudioConstants.NormalizeResolution((CmbResolution?.SelectedItem as ComboBoxItem)?.Tag as string);

    private void SelectResolutionInUi(string? resolution)
    {
        if (CmbResolution == null) return;
        string norm = StudioConstants.NormalizeResolution(resolution);
        CmbResolution.SelectedIndex = norm == StudioConstants.ResolutionStandard1280 ? 1 : 0;
    }

    private void CmbResolution_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateResolutionUi();
        if (_rawBootSourceBitmap != null)
            RebuildBootImageAssets();
        if (_processedVideoAssets != null
            && !string.Equals(_processedVideoAssets.TargetResolution, CurrentTargetResolution, StringComparison.OrdinalIgnoreCase))
        {
            StopMediaPreview();
            _processedVideoAssets = null;
            BtnSwitchVideoPreview.Visibility = Visibility.Collapsed;
            var (pw, ph, prevW, prevH) = StudioConstants.GetDimensionsForResolution(CurrentTargetResolution);
            TxtVideoStats.Text = $"Target changed to {pw}×{ph} — click 'Convert & Build Previews' to generate {pw}×{ph} video + {prevW}×{prevH} previews.";
        }
        UpdateLiveVideoCropPreview();
    }

    private void UpdateResolutionUi()
    {
        if (BootPreviewCanvas == null || VideoPreviewCanvas == null) return;
        string res = CurrentTargetResolution;
        bool is1280 = res == StudioConstants.ResolutionStandard1280;
        var (pw, ph, prevW, prevH) = StudioConstants.GetDimensionsForResolution(res);

        BootPreviewCanvas.Width = prevW;
        BootPreviewCanvas.Height = prevH;
        VideoPreviewCanvas.Width = prevW;
        VideoPreviewCanvas.Height = prevH;

        ChkHasOnBoot.Content = $"Include Boot Image ({pw}×{ph} Static Splash)";
        ChkHasPowerOff.Content = $"Include Goodbye / Start Video ({pw}×{ph} Silent H.264)";
        CmbBootCoverItem.Content = $"Cover / Fill {pw}×{ph} (Recommended)";
        CmbVideoCoverItem.Content = $"Cover / Fill {pw}×{ph}";

        TxtBootPlaceholder.Text = is1280
            ? "No Boot Image loaded (1280×720 16:9 Standard)"
            : "No Boot Image loaded (1920×720 8:3 Widescreen)";
        TxtVideoPlaceholder.Text = $"No Goodbye Video converted yet ({pw}×{ph} Silent H.264)";

        if (_processedBootAssets == null)
        {
            TxtBootStats.Text = is1280
                ? "Outputs hardware-JPU Baseline 4:4:4 1280×720 JPEG (≤ 450 KB) + 640×360 preview."
                : "Outputs hardware-JPU Baseline 4:4:4 1920×720 + 1280×720 JPEGs (≤ 450 KB).";
        }
        if (_processedVideoAssets == null)
        {
            TxtVideoStats.Text = $"Converts any MP4/MOV/MKV/WEBM to silent {pw}×{ph} H.264 + {prevW}×{prevH} preview & poster.";
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // 1. Load shared creator account session (shared with Gen5WStudio via DPAPI!)
        var saved = StoreAuthStorage.LoadSession(_storeUrl);
        if (saved != null && !saved.IsExpired())
        {
            _session = saved;
            if (string.IsNullOrWhiteSpace(TxtAuthor.Text))
                TxtAuthor.Text = saved.Username;
            UpdateAccountUi();

            try
            {
                var me = await BootThemeStoreClient.ValidateSessionAsync(_storeUrl, saved.Token);
                if (me.Ok && me.Account != null)
                {
                    saved.Username = me.Account.Username;
                    StoreAuthStorage.SaveSession(_storeUrl, saved);
                    _session = saved;
                    UpdateAccountUi();
                }
            }
            catch (BootThemeStoreException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                StoreAuthStorage.ClearSession(_storeUrl);
                _session = null;
                UpdateAccountUi();
            }
            catch
            {
                // Offline or transient network error — keep cached session ready
            }
        }
        else
        {
            UpdateAccountUi();
        }

        // 2. Sync live store categories asynchronously
        try
        {
            var liveCats = await BootThemeStoreClient.RefreshCategoriesAsync(_storeUrl);
            if (liveCats.Count > 0)
            {
                string? prev = CmbCategory.SelectedItem as string;
                CmbCategory.Items.Clear();
                foreach (string c in liveCats) CmbCategory.Items.Add(c);
                int idx = prev != null ? CmbCategory.Items.IndexOf(prev) : 0;
                CmbCategory.SelectedIndex = idx >= 0 ? idx : 0;
            }
        }
        catch { }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        StopMediaPreview();
        try
        {
            if (Directory.Exists(_sessionWorkDir))
                Directory.Delete(_sessionWorkDir, recursive: true);
        }
        catch { }
    }

    private void RefreshEncoderLabel()
    {
        string? ff = MediaProcessorService.FindFfmpegExecutable();
        TxtEncoderInfo.Text = ff != null
            ? $"Video engine: FFmpeg ({Path.GetFileName(ff)}) + JPU 4:4:4 JPEG encoder."
            : "Video engine: Built-in Windows Media Foundation H.264 + JPU 4:4:4 JPEG encoder (zero external tools needed).";
    }

    private void UpdateAccountUi()
    {
        if (_session != null)
        {
            TxtAccountStatus.Text = $"Signed in: @{_session.Username}";
            BtnSignIn.Content = "Switch Account";
            BtnSignOut.Visibility = Visibility.Visible;
        }
        else
        {
            TxtAccountStatus.Text = "Not signed in (shared with Launcher Studio)";
            BtnSignIn.Content = "Sign In / Register";
            BtnSignOut.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdatePartStates()
    {
        if (CardOnBoot == null || CardPowerOff == null) return;
        bool onBoot = ChkHasOnBoot.IsChecked == true;
        bool powerOff = ChkHasPowerOff.IsChecked == true;
        bool sepWelcome = powerOff && ChkSeparateWelcome.IsChecked == true;

        CardOnBoot.Opacity = onBoot ? 1.0 : 0.42;
        CardOnBoot.IsEnabled = onBoot;

        CardPowerOff.Opacity = powerOff ? 1.0 : 0.42;
        CardPowerOff.IsEnabled = powerOff;
        ChkSeparateWelcome.IsEnabled = powerOff;
        PanelWelcomePicker.Visibility = sepWelcome ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PartToggle_Changed(object sender, RoutedEventArgs e) => UpdatePartStates();

    private void TxtName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtId == null || _idManuallyEdited) return;
        string slug = BootThemePackager.SanitizeSlug(TxtName.Text);
        if (!string.IsNullOrEmpty(slug))
            TxtId.Text = slug;
    }

    private void TxtId_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtId != null && TxtId.IsKeyboardFocused)
            _idManuallyEdited = true;
    }

    private void BtnBumpRev_Click(object sender, RoutedEventArgs e)
    {
        int rev = int.TryParse(TxtRevision.Text.Trim(), out int r) ? Math.Max(1, r + 1) : 2;
        TxtRevision.Text = rev.ToString(CultureInfo.InvariantCulture);
    }

    private void BtnNew_Click(object sender, RoutedEventArgs e)
    {
        StopMediaPreview();
        _idManuallyEdited = false;
        TxtName.Text = "My Gen5W Boot Theme";
        TxtId.Text = "my-gen5w-boot-theme";
        TxtVersion.Text = "1.0.0";
        TxtRevision.Text = "1";
        TxtTags.Text = "ioniq, gen5w";
        TxtDescription.Text = "";
        ChkHasOnBoot.IsChecked = true;
        ChkHasPowerOff.IsChecked = true;
        ChkSeparateWelcome.IsChecked = false;

        _rawBootSourceBitmap = null;
        _processedBootAssets = null;
        ImgBootPreview.Source = null;
        TxtBootPlaceholder.Visibility = Visibility.Visible;

        _goodbyeInputPath = null;
        _welcomeInputPath = null;
        _rawVideoSampleFrame = null;
        _rawWelcomeSampleFrame = null;
        _previewingWelcomeVideo = false;
        _processedVideoAssets = null;
        SldVideoPanX.Value = 0;
        SldVideoPanY.Value = 0;
        ImgVideoPoster.Source = null;
        BadgeVideoMode.Visibility = Visibility.Collapsed;
        BtnSwitchVideoPreview.Visibility = Visibility.Collapsed;
        TxtGoodbyeSource.Text = "Source: (none)";
        TxtWelcomeSource.Text = "Welcome: (none)";
        TxtVideoPlaceholder.Visibility = Visibility.Visible;
        UpdateResolutionUi();
        TxtStatusBar.Text = "Started a new Boot Theme project.";
    }

    private void BtnOpenZip_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Open Boot Theme (.zip)",
            Filter = "Boot Theme Archive (*.zip)|*.zip"
        };
        if (dlg.ShowDialog(this) != true) return;
        LoadProjectZipIntoEditor(dlg.FileName);
    }

    private void LoadProjectZipIntoEditor(string zipPath)
    {
        try
        {
            StopMediaPreview();
            var loaded = BootThemePackager.LoadProjectFromZip(zipPath, _sessionWorkDir);
            var m = loaded.Manifest;

            _idManuallyEdited = true;
            TxtName.Text = m.Name;
            TxtId.Text = m.Id;
            TxtAuthor.Text = m.Author;
            TxtVersion.Text = m.Version;
            TxtRevision.Text = m.Revision.ToString(CultureInfo.InvariantCulture);
            TxtDescription.Text = m.Description ?? "";
            TxtTags.Text = m.Tags != null ? string.Join(", ", m.Tags) : "";

            if (!string.IsNullOrWhiteSpace(m.Category))
            {
                if (!CmbCategory.Items.Contains(m.Category))
                    CmbCategory.Items.Add(m.Category);
                CmbCategory.SelectedItem = m.Category;
            }

            string normRes = StudioConstants.NormalizeResolution(m.Resolution);
            SelectResolutionInUi(normRes);
            UpdateResolutionUi();

            ChkHasOnBoot.IsChecked = m.HasOnBoot;
            ChkHasPowerOff.IsChecked = m.HasPowerOff;
            ChkSeparateWelcome.IsChecked = m.HasWelcomeVideo;

            byte[]? loadedSplash = normRes == StudioConstants.ResolutionStandard1280
                ? (loaded.Splash1280Bytes ?? loaded.Splash1920Bytes)
                : (loaded.Splash1920Bytes ?? loaded.Splash1280Bytes);
            if (m.HasOnBoot && loadedSplash != null)
            {
                _rawBootSourceBitmap = MediaProcessorService.DecodeBitmapFromBytes(loadedSplash);
                RebuildBootImageAssets();
            }

            if (m.HasPowerOff && loaded.ExtractedGoodbyeMp4Path != null)
            {
                _goodbyeInputPath = loaded.ExtractedGoodbyeMp4Path;
                _welcomeInputPath = loaded.ExtractedWelcomeMp4Path;
                TxtGoodbyeSource.Text = "Source: " + Path.GetFileName(_goodbyeInputPath);
                TxtWelcomeSource.Text = _welcomeInputPath != null ? "Welcome: " + Path.GetFileName(_welcomeInputPath) : "Welcome: (none)";

                byte[] posterBytes = loaded.Poster960Bytes ?? [];
                BitmapSource? posterBmp = posterBytes.Length > 0 ? MediaProcessorService.DecodeBitmapFromBytes(posterBytes) : null;
                if (posterBmp != null && posterBytes.Length > 0 && loaded.PreviewPowerOffBytes != null)
                {
                    var (pw, ph, _, _) = StudioConstants.GetDimensionsForResolution(normRes);
                    MediaProcessorService.InspectMp4File(_goodbyeInputPath, out _, out _, out int durMs, out _, out _, out _, pw, ph);
                    _processedVideoAssets = new ProcessedVideoAssets
                    {
                        TargetResolution = normRes,
                        GoodbyeMp4Path = _goodbyeInputPath,
                        WelcomeMp4Path = _welcomeInputPath,
                        PreviewGifOrMp4Bytes = loaded.PreviewPowerOffBytes,
                        PreviewExtension = loaded.PreviewPowerOffExt,
                        Poster960Jpg = posterBytes,
                        DurationMs = m.PowerOffDurationMs ?? durMs,
                        PosterBitmap = posterBmp,
                        EngineUsed = "Loaded Archive"
                    };
                    ShowProcessedVideoInUi(_processedVideoAssets);
                }
            }

            TxtStatusBar.Text = $"Loaded Boot Theme '{m.Name}' ({Path.GetFileName(zipPath)}).";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Failed to Open Archive", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnPickFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Locate ffmpeg.exe",
            Filter = "FFmpeg Executable (ffmpeg*.exe)|ffmpeg*.exe|All Executables (*.exe)|*.exe"
        };
        if (dlg.ShowDialog(this) == true)
        {
            MediaProcessorService.CustomFfmpegPath = dlg.FileName;
            RefreshEncoderLabel();
        }
    }

    private void BtnSignIn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new StoreAuthDialog(_storeUrl) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.AuthenticatedSession != null)
        {
            _session = dlg.AuthenticatedSession;
            if (string.IsNullOrWhiteSpace(TxtAuthor.Text))
                TxtAuthor.Text = _session.Username;
            UpdateAccountUi();
            TxtStatusBar.Text = $"Signed in to market.ioniqthemes.com as @{_session.Username}.";
        }
    }

    private void BtnSignOut_Click(object sender, RoutedEventArgs e)
    {
        StoreAuthStorage.ClearSession(_storeUrl);
        _session = null;
        UpdateAccountUi();
        TxtStatusBar.Text = "Signed out of creator account on this PC.";
    }

    private void BtnBrowseStore_Click(object sender, RoutedEventArgs e)
    {
        var win = new StoreBrowserWindow(_storeUrl, _session) { Owner = this };
        if (win.ShowDialog() == true && !string.IsNullOrWhiteSpace(win.DownloadedZipToOpen))
        {
            LoadProjectZipIntoEditor(win.DownloadedZipToOpen!);
        }
    }

    private void BtnPickBootImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose Source Boot Image",
            Filter = "Images (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            _rawBootSourceBitmap = MediaProcessorService.LoadBitmapUnlocked(dlg.FileName);
            SldPanX.Value = 0;
            SldPanY.Value = 0;
            SldZoom.Value = 1.0;
            RebuildBootImageAssets();
            TxtStatusBar.Text = $"Loaded Boot Image '{Path.GetFileName(dlg.FileName)}' ({_rawBootSourceBitmap.PixelWidth}×{_rawBootSourceBitmap.PixelHeight}).";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Image Load Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BootCropControl_Changed(object sender, SelectionChangedEventArgs e) => RebuildBootImageAssets();

    private void BootCropSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => RebuildBootImageAssets();

    private void BtnResetCrop_Click(object sender, RoutedEventArgs e)
    {
        SldPanX.Value = 0;
        SldPanY.Value = 0;
        SldZoom.Value = 1.0;
        RebuildBootImageAssets();
    }

    private void RebuildBootImageAssets()
    {
        if (_rawBootSourceBitmap == null || ImgBootPreview == null) return;
        try
        {
            string res = CurrentTargetResolution;
            bool is1280 = res == StudioConstants.ResolutionStandard1280;
            var (_, _, prevW, prevH) = StudioConstants.GetDimensionsForResolution(res);
            var mode = CmbBootCropMode.SelectedIndex == 1 ? ImageCropMode.FitLetterbox : ImageCropMode.CoverFill;
            _processedBootAssets = MediaProcessorService.ProcessBootImage(
                _rawBootSourceBitmap,
                mode,
                SldPanX.Value,
                SldPanY.Value,
                SldZoom.Value,
                res);

            ImgBootPreview.Source = _processedBootAssets.PreviewBitmap;
            TxtBootPlaceholder.Visibility = Visibility.Collapsed;
            TxtBootStats.Text = is1280
                ? $"Ready • 1280×720 JPU 4:4:4: {_processedBootAssets.Splash1280Jpg.Length / 1024.0:0.#} KB  |  " +
                  $"{prevW}×{prevH} Preview: {_processedBootAssets.Preview960Jpg.Length / 1024.0:0.#} KB"
                : $"Ready • 1920×720 JPU 4:4:4: {(_processedBootAssets.Splash1920Jpg?.Length ?? 0) / 1024.0:0.#} KB  |  " +
                  $"1280×720: {_processedBootAssets.Splash1280Jpg.Length / 1024.0:0.#} KB  |  " +
                  $"{prevW}×{prevH} Preview: {_processedBootAssets.Preview960Jpg.Length / 1024.0:0.#} KB";
        }
        catch (Exception ex)
        {
            TxtBootStats.Text = "Crop error: " + ex.Message;
        }
    }

    private async void BtnPickGoodbyeVideo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose Goodbye / Startup Video",
            Filter = "Video Files (*.mp4;*.mov;*.mkv;*.webm;*.avi;*.wmv;*.gif)|*.mp4;*.mov;*.mkv;*.webm;*.avi;*.wmv;*.gif|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        _goodbyeInputPath = dlg.FileName;
        _processedVideoAssets = null;
        StopMediaPreview();

        SldVideoPanX.Value = 0;
        SldVideoPanY.Value = 0;
        TxtGoodbyeSource.Text = "Source: " + Path.GetFileName(dlg.FileName);
        TxtStatusBar.Text = "Extracting video preview frame for live pan/crop framing...";

        double trimStart = double.TryParse(TxtTrimStart.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ts) ? Math.Max(0, ts) : 0;
        string picked = dlg.FileName;
        _previewingWelcomeVideo = false;
        _rawVideoSampleFrame = await Task.Run(() => MediaProcessorService.ExtractRawVideoFrame(picked, trimStart + 0.5));
        UpdateLiveVideoCropPreview();

        TxtStatusBar.Text = _rawVideoSampleFrame != null
            ? $"Loaded '{Path.GetFileName(picked)}' ({_rawVideoSampleFrame.PixelWidth}×{_rawVideoSampleFrame.PixelHeight}). Adjust Vertical/Horizontal Pan, then click 'Convert & Build Previews'."
            : "Selected video. Adjust Vertical/Horizontal Pan if needed, then click 'Convert & Build Previews'.";
    }

    private void VideoCropControl_Changed(object sender, SelectionChangedEventArgs e) => UpdateLiveVideoCropPreview();

    private void VideoPanSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateLiveVideoCropPreview();

    private void BtnResetVideoPan_Click(object sender, RoutedEventArgs e)
    {
        SldVideoPanX.Value = 0;
        SldVideoPanY.Value = 0;
        UpdateLiveVideoCropPreview();
    }

    private void UpdateLiveVideoCropPreview()
    {
        BitmapSource? frame = (_previewingWelcomeVideo && _rawWelcomeSampleFrame != null)
            ? _rawWelcomeSampleFrame
            : _rawVideoSampleFrame;
        if (frame == null || ImgVideoPoster == null || CmbVideoCropMode == null)
            return;

        // Show live cropped still frame while adjusting pan/mode (stops looping old transcode so pan movement is visible!)
        StopMediaPreview();
        var (_, _, prevW, prevH) = StudioConstants.GetDimensionsForResolution(CurrentTargetResolution);
        var mode = CmbVideoCropMode.SelectedIndex == 1 ? ImageCropMode.FitLetterbox : ImageCropMode.CoverFill;
        var previewFrame = MediaProcessorService.RenderCroppedOrFitted(
            frame,
            prevW,
            prevH,
            mode,
            SldVideoPanX.Value,
            SldVideoPanY.Value);

        ImgVideoPoster.Source = previewFrame;
        TxtVideoPlaceholder.Visibility = Visibility.Collapsed;
        BadgeVideoMode.Visibility = Visibility.Visible;
        TxtVideoModeBadge.Text = (_previewingWelcomeVideo && _rawWelcomeSampleFrame != null)
            ? "WELCOME VIDEO (FRAMING)"
            : "GOODBYE VIDEO (FRAMING)";

        if (_processedVideoAssets != null)
        {
            TxtVideoStats.Text =
                $"Framing changed (Vertical Pan: {SldVideoPanY.Value:+0.00;-0.00;0.00}, Horizontal: {SldVideoPanX.Value:+0.00;-0.00;0.00}) — click 'Convert & Build Previews' to apply to video.";
        }
    }

    private async void BtnPickWelcomeVideo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose Separate Door-Open Welcome Video",
            Filter = "Video Files (*.mp4;*.mov;*.mkv;*.webm;*.avi;*.wmv;*.gif)|*.mp4;*.mov;*.mkv;*.webm;*.avi;*.wmv;*.gif|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        _welcomeInputPath = dlg.FileName;
        TxtWelcomeSource.Text = "Welcome: " + Path.GetFileName(dlg.FileName);

        double trimStart = double.TryParse(TxtTrimStart.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ts) ? Math.Max(0, ts) : 0;
        string picked = dlg.FileName;
        _rawWelcomeSampleFrame = await Task.Run(() => MediaProcessorService.ExtractRawVideoFrame(picked, trimStart + 0.5));
        if (_rawWelcomeSampleFrame != null)
        {
            _previewingWelcomeVideo = true;
            UpdateLiveVideoCropPreview();
            TxtStatusBar.Text = $"Loaded Welcome Video '{Path.GetFileName(picked)}' ({_rawWelcomeSampleFrame.PixelWidth}×{_rawWelcomeSampleFrame.PixelHeight}). Click 'Convert & Build Previews' to generate both Goodbye & Welcome previews.";
        }
    }

    private void BtnSwitchVideoPreview_Click(object sender, RoutedEventArgs e)
    {
        if (_processedVideoAssets == null || string.IsNullOrWhiteSpace(_processedVideoAssets.WelcomeMp4Path))
            return;
        _previewingWelcomeVideo = !_previewingWelcomeVideo;
        ShowProcessedVideoInUi(_processedVideoAssets);
    }

    private async void BtnConvertVideo_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_goodbyeInputPath) || !File.Exists(_goodbyeInputPath))
        {
            MessageBox.Show(this, "Please choose a Goodbye Video file first.", "No Video Selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        double trimStart = double.TryParse(TxtTrimStart.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ts) ? Math.Max(0, ts) : 0;
        double maxDur = double.TryParse(TxtMaxDuration.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double md) ? Math.Clamp(md, 0.5, 30.0) : 10.0;
        double posterPct = double.TryParse(TxtPosterPct.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double pp) ? Math.Clamp(pp / 100.0, 0.05, 0.95) : 0.5;
        var mode = CmbVideoCropMode.SelectedIndex == 1 ? ImageCropMode.FitLetterbox : ImageCropMode.CoverFill;
        double panX = SldVideoPanX.Value;
        double panY = SldVideoPanY.Value;
        string? welcomeIn = ChkSeparateWelcome.IsChecked == true ? _welcomeInputPath : null;
        string targetRes = CurrentTargetResolution;
        var (pw, ph, prevW, prevH) = StudioConstants.GetDimensionsForResolution(targetRes);

        StopMediaPreview();
        BtnConvertVideo.IsEnabled = false;
        try
        {
            var prog = new Progress<string>(msg => TxtStatusBar.Text = msg);
            _processedVideoAssets = await MediaProcessorService.ConvertVideosAsync(
                _goodbyeInputPath,
                welcomeIn,
                _sessionWorkDir,
                trimStart,
                maxDur,
                posterPct,
                mode,
                panX,
                panY,
                prog,
                targetResolution: targetRes);

            _previewingWelcomeVideo = false;
            ShowProcessedVideoInUi(_processedVideoAssets);
            TxtStatusBar.Text = _processedVideoAssets.HasWelcomePreview
                ? $"Converted {pw}×{ph} Goodbye & Welcome videos + generated {prevW}×{prevH} previews & posters for both!"
                : $"Converted {pw}×{ph} video & generated {prevW}×{prevH} previews!";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Video Conversion Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            TxtStatusBar.Text = "Video conversion failed.";
        }
        finally
        {
            BtnConvertVideo.IsEnabled = true;
        }
    }

    private void ShowProcessedVideoInUi(ProcessedVideoAssets assets)
    {
        bool hasWelcome = !string.IsNullOrWhiteSpace(assets.WelcomeMp4Path) && File.Exists(assets.WelcomeMp4Path);
        if (!hasWelcome) _previewingWelcomeVideo = false;

        BtnSwitchVideoPreview.Visibility = hasWelcome ? Visibility.Visible : Visibility.Collapsed;
        BtnSwitchVideoPreview.Content = _previewingWelcomeVideo ? "Show Goodbye Preview" : "Show Welcome Preview";
        BadgeVideoMode.Visibility = Visibility.Visible;
        TxtVideoModeBadge.Text = _previewingWelcomeVideo ? "WELCOME VIDEO" : "GOODBYE VIDEO";

        ImgVideoPoster.Source = (_previewingWelcomeVideo && assets.WelcomePosterBitmap != null)
            ? assets.WelcomePosterBitmap
            : assets.PosterBitmap;
        TxtVideoPlaceholder.Visibility = Visibility.Collapsed;

        long mp4Bytes = new FileInfo(assets.GoodbyeMp4Path).Length;
        string stats =
            $"Ready ({assets.EngineUsed}) • Goodbye {assets.DurationMs / 1000.0:0.1}s: {mp4Bytes / (1024.0 * 1024.0):0.##} MB " +
            $"(Prev {assets.PreviewExtension}: {assets.PreviewGifOrMp4Bytes.Length / 1024.0:0.#} KB, Poster: {assets.Poster960Jpg.Length / 1024.0:0.#} KB)";

        if (hasWelcome && assets.WelcomeMp4Path != null)
        {
            long wBytes = new FileInfo(assets.WelcomeMp4Path).Length;
            string wPrevInfo = assets.HasWelcomePreview
                ? $"Prev {assets.WelcomePreviewExtension}: {assets.WelcomePreviewBytes!.Length / 1024.0:0.#} KB, Poster: {assets.WelcomePoster960Jpg!.Length / 1024.0:0.#} KB"
                : "preview will be generated on upload";
            stats += $"\nWelcome {(assets.WelcomeDurationMs ?? 0) / 1000.0:0.1}s: {wBytes / (1024.0 * 1024.0):0.##} MB ({wPrevInfo})";
        }
        TxtVideoStats.Text = stats;

        string playPath = (_previewingWelcomeVideo && hasWelcome && assets.WelcomeMp4Path != null)
            ? assets.WelcomeMp4Path
            : assets.GoodbyeMp4Path;

        try
        {
            MediaPreview.Stop();
            MediaPreview.Source = new Uri(playPath, UriKind.Absolute);
            MediaPreview.Play();
            _isPlayingPreview = true;
        }
        catch { }
    }

    private void MediaPreview_MediaEnded(object sender, RoutedEventArgs e)
    {
        if (_isPlayingPreview)
        {
            MediaPreview.Position = TimeSpan.Zero;
            MediaPreview.Play();
        }
    }

    private void BtnTogglePlay_Click(object sender, RoutedEventArgs e)
    {
        if (MediaPreview.Source == null) return;
        if (_isPlayingPreview)
        {
            MediaPreview.Pause();
            _isPlayingPreview = false;
        }
        else
        {
            MediaPreview.Play();
            _isPlayingPreview = true;
        }
    }

    private void StopMediaPreview()
    {
        try
        {
            _isPlayingPreview = false;
            MediaPreview.Stop();
            MediaPreview.Source = null;
        }
        catch { }
    }

    private BootThemeManifest CollectManifestFromUi()
    {
        int rev = int.TryParse(TxtRevision.Text.Trim(), out int r) ? Math.Max(1, r) : 1;
        var tags = TxtTags.Text
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => t.Length > 0 && t.Length <= 32)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();

        string targetRes = CurrentTargetResolution;
        bool is1280 = targetRes == StudioConstants.ResolutionStandard1280;

        return new BootThemeManifest
        {
            FormatVersion = 1,
            Id = BootThemePackager.SanitizeSlug(TxtId.Text),
            Name = TxtName.Text.Trim(),
            Author = TxtAuthor.Text.Trim(),
            Version = TxtVersion.Text.Trim(),
            Revision = rev,
            Category = (CmbCategory.SelectedItem as string) ?? "OEM+",
            Description = (TxtDescription.Text ?? "").Replace("\r\n", "\n").Trim(),
            HasOnBoot = ChkHasOnBoot.IsChecked == true,
            HasPowerOff = ChkHasPowerOff.IsChecked == true,
            HasWelcomeVideo = ChkHasPowerOff.IsChecked == true
                              && ChkSeparateWelcome.IsChecked == true
                              && !string.IsNullOrWhiteSpace(_processedVideoAssets?.WelcomeMp4Path),
            PowerOffDurationMs = ChkHasPowerOff.IsChecked == true ? _processedVideoAssets?.DurationMs : null,
            WelcomeDurationMs = (ChkHasPowerOff.IsChecked == true && ChkSeparateWelcome.IsChecked == true)
                                ? _processedVideoAssets?.WelcomeDurationMs
                                : null,
            Resolution = targetRes,
            MinAppVersion = is1280 ? "1.1.0" : "1.0.0",
            CompatibleVersions = is1280 ? ["1.1.0+"] : ["1.0.0+"],
            Tags = tags
        };
    }

    private void BtnExportZip_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var manifest = CollectManifestFromUi();
            var errs = BootThemePackager.ValidateMetadata(manifest);
            if (errs.Count > 0)
            {
                MessageBox.Show(this, string.Join("\n• ", errs), "Metadata Incomplete", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var sfd = new SaveFileDialog
            {
                Title = "Export Boot Theme (.zip)",
                FileName = BootThemePackager.GetCanonicalZipFileName(manifest),
                Filter = "Boot Theme Archive (*.zip)|*.zip"
            };
            if (sfd.ShowDialog(this) != true) return;

            BootThemePackager.BuildBootThemeZip(sfd.FileName, manifest, _processedBootAssets, _processedVideoAssets);
            var fi = new FileInfo(sfd.FileName);
            TxtStatusBar.Text = $"Exported & verified {fi.Name} ({fi.Length / (1024.0 * 1024.0):0.##} MB).";
            MessageBox.Show(
                this,
                $"Successfully built & verified Boot Theme package:\n{sfd.FileName}\n\nSize: {fi.Length / (1024.0 * 1024.0):0.##} MB",
                "Export Complete",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Export Failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnUploadStore_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null || _session.IsExpired())
        {
            var auth = new StoreAuthDialog(_storeUrl) { Owner = this };
            if (auth.ShowDialog() != true || auth.AuthenticatedSession == null)
                return;
            _session = auth.AuthenticatedSession;
            if (string.IsNullOrWhiteSpace(TxtAuthor.Text))
                TxtAuthor.Text = _session.Username;
            UpdateAccountUi();
        }

        string? tempZip = null;
        BtnUploadStore.IsEnabled = false;
        try
        {
            var manifest = CollectManifestFromUi();
            TxtId.Text = manifest.Id;

            // If this theme has a separate Welcome video (e.g. opened from an existing .zip) and no Welcome preview
            // was generated yet, synthesize the 960x360 Welcome preview + poster automatically before upload!
            if (manifest.HasWelcomeVideo
                && _processedVideoAssets != null
                && !_processedVideoAssets.HasWelcomePreview
                && !string.IsNullOrWhiteSpace(_processedVideoAssets.WelcomeMp4Path)
                && File.Exists(_processedVideoAssets.WelcomeMp4Path))
            {
                var (_, _, prevW, prevH) = StudioConstants.GetDimensionsForResolution(manifest.Resolution);
                TxtStatusBar.Text = $"Generating {prevW}×{prevH} Welcome video preview & poster for store upload...";
                double posterPct = double.TryParse(TxtPosterPct.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double pp)
                    ? Math.Clamp(pp / 100.0, 0.05, 0.95)
                    : 0.5;
                var (wPosterJpg, wPosterBmp, wPrevBytes, wPrevExt, wDurMs) =
                    await MediaProcessorService.BuildPreviewAndPosterForMp4Async(
                        _processedVideoAssets.WelcomeMp4Path, _sessionWorkDir, posterPct, targetResolution: manifest.Resolution);
                _processedVideoAssets.WelcomePoster960Jpg = wPosterJpg;
                _processedVideoAssets.WelcomePosterBitmap = wPosterBmp;
                _processedVideoAssets.WelcomePreviewBytes = wPrevBytes;
                _processedVideoAssets.WelcomePreviewExtension = wPrevExt;
                _processedVideoAssets.WelcomeDurationMs = wDurMs;
                manifest.WelcomeDurationMs = wDurMs;
            }

            tempZip = Path.Combine(_sessionWorkDir, BootThemePackager.GetCanonicalZipFileName(manifest));
            TxtStatusBar.Text = "Building & validating Boot Theme package for upload...";
            BootThemePackager.BuildBootThemeZip(tempZip, manifest, _processedBootAssets, _processedVideoAssets);

            long mb = new FileInfo(tempZip).Length;
            string welcomeNote = (manifest.HasWelcomeVideo && _processedVideoAssets?.HasWelcomePreview == true)
                ? "\nIncludes separate Welcome Video preview + poster for the web storefront."
                : "";
            var confirm = MessageBox.Show(
                this,
                $"Upload '{manifest.Name}' ({Path.GetFileName(tempZip)}, {mb / (1024.0 * 1024.0):0.##} MB) to market.ioniqthemes.com as @{_session.Username}?{welcomeNote}",
                "Confirm Store Upload",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            TxtStatusBar.Text = $"Uploading {Path.GetFileName(tempZip)} to market.ioniqthemes.com...";
            var resp = await BootThemeStoreClient.UploadBootThemeAsync(
                _storeUrl,
                tempZip,
                manifest,
                _session.Token,
                welcomePreviewBytes: manifest.HasWelcomeVideo ? _processedVideoAssets?.WelcomePreviewBytes : null,
                welcomePreviewExt: manifest.HasWelcomeVideo ? _processedVideoAssets?.WelcomePreviewExtension : null,
                welcomePosterJpg: manifest.HasWelcomeVideo ? _processedVideoAssets?.WelcomePoster960Jpg : null);
            TxtStatusBar.Text = resp.Message ?? "Uploaded successfully!";
            MessageBox.Show(
                this,
                (resp.Message ?? "Uploaded to Boot Themes Store successfully!") + $"\n\nSlug ID: {manifest.Id}\nVersion: v{manifest.Version} (r{manifest.Revision})",
                "Upload Complete",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (BootThemeStoreException ex)
        {
            TxtStatusBar.Text = "Upload failed.";
            MessageBox.Show(this, ex.FormatFriendlyMessage(), "Store Upload Rejected", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception ex)
        {
            TxtStatusBar.Text = "Upload failed.";
            MessageBox.Show(this, ex.Message, "Upload Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BtnUploadStore.IsEnabled = true;
            if (tempZip != null)
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }
        }
    }

    private void BtnPrepareUsb_Click(object sender, RoutedEventArgs e)
    {
        var drives = DriveInfo.GetDrives()
            .Where(d => d.IsReady && (d.DriveType == DriveType.Removable || d.DriveType == DriveType.Fixed))
            .ToList();

        var folderDlg = new OpenFolderDialog
        {
            Title = "Select USB Flash Drive Root (e.g. H:\\) to Stage 'Boot Themes' Installer & Theme"
        };
        var removable = drives.FirstOrDefault(d => d.DriveType == DriveType.Removable);
        if (removable != null)
            folderDlg.InitialDirectory = removable.RootDirectory.FullName;

        if (folderDlg.ShowDialog(this) != true) return;
        string targetRoot = folderDlg.FolderName;

        try
        {
            string? builtZip = null;
            bool hasCurrentTheme = (ChkHasOnBoot.IsChecked == true && _processedBootAssets != null)
                                   || (ChkHasPowerOff.IsChecked == true && _processedVideoAssets != null);

            if (hasCurrentTheme)
            {
                var manifest = CollectManifestFromUi();
                if (string.IsNullOrWhiteSpace(manifest.Author)) manifest.Author = "Creator";
                if (BootThemePackager.ValidateMetadata(manifest).Count == 0)
                {
                    builtZip = Path.Combine(_sessionWorkDir, BootThemePackager.GetCanonicalZipFileName(manifest));
                    BootThemePackager.BuildBootThemeZip(builtZip, manifest, _processedBootAssets, _processedVideoAssets);
                }
            }

            var written = BootThemePackager.StageUsbDrive(targetRoot, builtZip, includeNemesisInstaller: true);
            TxtStatusBar.Text = $"Staged {written.Count} file(s) onto {targetRoot}.";
            MessageBox.Show(
                this,
                "Staged onto USB drive:\n• " + string.Join("\n• ", written) +
                "\n\nPlug the USB drive into the car to install 'Boot Themes' via NEMESIS, or open 'Boot Themes' -> 'Import USB' to load themes from /BootThemes/.",
                "USB Drive Ready",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "USB Staging Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
