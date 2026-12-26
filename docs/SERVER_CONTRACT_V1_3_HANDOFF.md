# Gen5W Boot Themes — Server-Side Handoff (`v1.3`: Dual-Resolution `1920×720` + `1280×720` & Welcome Video Previews)

> **Scope:** Extends the existing `v1.1` Boot Themes marketplace (`https://market.ioniqthemes.com/api/v1/boot-themes`) to support **Standard-class `1280×720` Gen5W head units** (e.g., Hyundai Veloster N `tcc897x`) alongside **Wide-class `1920×720` Gen5W head units**, and consolidates the optional separate **Welcome Video** multipart preview contract — while keeping **100% backward compatibility** for already-deployed `v1.0.0` / `v1.0.1` in-car apps and older **Boot Theme Studio** clients.
>
> **No Audio Policy (Unchanged):** Audio remains **strictly disallowed**. All `.mp4` payloads and previews must remain silent (zero `soun` tracks), and standalone audio files remain rejected.

---

## 1. Summary of Changes vs. `v1.1`

1. **Dual Target Resolution Support (`resolution`: `"1920x720"` | `"1280x720"`):**
   - Each `.zip` targets **one** display resolution cleanly (`"1920x720"` default if omitted, or `"1280x720"`).
   - `"1920x720"` packages remain **100% byte-for-byte identical to `v1.1`** (payloads `1920×720`, previews/posters `960×360`, `minAppVersion: "1.0.0"`).
   - `"1280x720"` packages carry `1280×720` payloads (`onboot/splash_1280x720.*`, `poweroff/goodbye_1280x720.mp4`, optional `poweroff/welcome_1280x720.mp4`), **`640×360`** previews/posters (exact `16:9` aspect ratio with the same `360px` height as `960×360` for clean card grids), and `minAppVersion: "1.1.0"`.
2. **Resolution Filtering (`?resolution=all|1920x720|1280x720`) + Automatic Legacy Car-App Shield:**
   - Adds optional `resolution` query parameter on `GET /api/v1/boot-themes`.
   - Protects already-installed `v1.0.0` / `v1.0.1` car apps automatically via `User-Agent` fallback (see Section 2).
3. **Optional Separate Welcome Video Previews (Multipart Parts on `POST /api/v1/boot-themes`):**
   - Keeps `.zip` entry lists untouched for legacy car apps while allowing **Boot Theme Studio** (`v1.0.1+` / `v1.1.0+`) to upload optional `welcomePreview` & `welcomePoster` parts whenever `hasWelcomeVideo == true` (matching `960×360` or `640×360` per `resolution`).

---

## 2. Backward Compatibility Matrix (CRITICAL)

Already-installed **`Gen5WBootThemes` `v1.0.0` and `v1.0.1`** in-car apps:
- Send `User-Agent: Gen5WBootThemes/1.0.0 (Android 4.4.2; Gen5W)`
- Do **not** send a `resolution` query parameter on `GET /api/v1/boot-themes`
- Enforce a hardcoded `.zip` entry whitelist that **only** allows `poweroff/goodbye_1920x720.mp4` & `poweroff/welcome_1920x720.mp4` — if an old car app downloads a `1280x720` `.zip`, its installer will throw `SecurityException: Disallowed file in Boot Theme package: poweroff/goodbye_1280x720.mp4`.
- Safely ignore any unknown JSON fields (`welcomePreviewUrl`, `welcomePosterUrl`, `welcomeDurationMs`, etc.).

### Required Server Routing Rule on `GET /api/v1/boot-themes`

| Query Param `resolution` | `User-Agent` Header | Server Filter Behavior |
|---|---|---|
| `1920x720` | Any | Return only `resolution == "1920x720"` themes |
| `1280x720` | Any | Return only `resolution == "1280x720"` themes |
| `all` | Any | Return both `1920x720` and `1280x720` themes |
| *(omitted / empty)* | Starts with `Gen5WBootThemes/1.0.` | **Automatically filter to `resolution == "1920x720"` ONLY** (protects legacy car apps!) |
| *(omitted / empty)* | Any other client (web browser, `BootThemeStudio/*`, `Gen5WBootThemes/1.1.*`, etc.) | Return `all` resolutions |

- **New `v1.1.0+` car app behavior:** Sends `User-Agent: Gen5WBootThemes/1.1.0 (Android 4.4.2; Gen5W)` AND explicitly passes `?resolution=1920x720` (on Wide units), `?resolution=1280x720` (on Standard units), or `?resolution=all` if the user toggles the store filter.
- **Legacy `BootThemeStudio` `v1.0.0` / `v1.0.1` uploaders:** Omit `resolution` or send `"1920x720"` with `960×360` previews (and `v1.0.0` omits `welcomePreview`/`welcomePoster`). If `resolution` is missing/empty in `boottheme.json` / `metadata`, default to `"1920x720"` and accept cleanly.
- **Direct Detail Endpoint (`GET /api/v1/boot-themes/{id}`):** Always returns the requested theme regardless of `User-Agent`.

---

## 3. `.zip` Package Validation Rules by `resolution`

Every uploaded `.zip` keeps the exact same global safety ceilings:
- Max total archive & uncompressed size: **`<= 60 MB`**
- Max single entry: **`<= 40 MB`** (`35 MB` payload MP4, `10 MB` video preview, `5 MB` splash image, `2 MB` static preview/poster)
- Max non-OS files: **`<= 20`**
- **Strictly Forbidden (all resolutions):** `.webp`, standalone audio (`.mp3`, `.wav`, `.ogg`, `.aac`, `.m4a`), `desc.txt`, nested `PK\x03\x04` archives, and any `.mp4` containing a `soun` audio track.

### Resolution Value Validation (`boottheme.json` & `metadata`)
- Allowed values: **`"1920x720"`** (default if omitted) or **`"1280x720"`**. Any other value -> `400 Bad Request`.
- If both `boottheme.json` and the `metadata` form part specify `resolution`, they must match.
- Recommended defaults if omitted:
  - For `"1920x720"`: `minAppVersion: "1.0.0"`, `compatibleVersions: ["1.0.0+"]`
  - For `"1280x720"`: `minAppVersion: "1.1.0"`, `compatibleVersions: ["1.1.0+"]`

### Allowed & Required Entries Inside `.zip`

| Entry Path | `resolution == "1920x720"` (v1.1 unchanged) | `resolution == "1280x720"` (new in v1.3) | Limits & Format |
|---|---|---|---|
| `boottheme.json` | Required | Required | UTF-8 JSON manifest |
| `preview_onboot.{jpg,jpeg,png}` | Required iff `hasOnBoot` (**`960×360`**) | Required iff `hasOnBoot` (**`640×360`**) | `<= 2 MB`, no `.webp` |
| `onboot/splash_1920x720.{jpg,jpeg,png}` | Required iff `hasOnBoot` (**`1920×720`**) | Optional (`1920×720`; normally omitted) | `<= 5 MB` |
| `onboot/splash_1280x720.{jpg,jpeg,png}` | Optional (`1280×720`) | Required iff `hasOnBoot` (**`1280×720`**) | `<= 5 MB` |
| `preview_poweroff.{mp4,gif}` | Required iff `hasPowerOff` (**`960×360`**) | Required iff `hasPowerOff` (**`640×360`**) | `<= 10 MB`; silent H.264 (`avc1`) if `.mp4` |
| `preview_poweroff_poster.{jpg,jpeg,png}` | Required iff `hasPowerOff` (**`960×360`**) | Required iff `hasPowerOff` (**`640×360`**) | `<= 2 MB`, no `.webp` |
| `poweroff/goodbye_1920x720.mp4` | Required iff `hasPowerOff` (**`1920×720`**) | Not allowed (use `goodbye_1280x720.mp4`) | `<= 35 MB`, silent H.264 (`avc1`) |
| `poweroff/welcome_1920x720.mp4` | Optional iff `hasPowerOff` (**`1920×720`**) | Not allowed (use `welcome_1280x720.mp4`) | `<= 35 MB`, silent H.264 (`avc1`) |
| `poweroff/goodbye_1280x720.mp4` | Not allowed (use `goodbye_1920x720.mp4`) | Required iff `hasPowerOff` (**`1280×720`**) | `<= 35 MB`, silent H.264 (`avc1`) |
| `poweroff/welcome_1280x720.mp4` | Not allowed (use `welcome_1920x720.mp4`) | Optional iff `hasPowerOff` (**`1280×720`**) | `<= 35 MB`, silent H.264 (`avc1`) |

- **`hasWelcomeVideo` auto-detection:** True iff the matching welcome file (`poweroff/welcome_1920x720.mp4` for `1920x720`, or `poweroff/welcome_1280x720.mp4` for `1280x720`) exists in the `.zip`.
- **`powerOffDurationMs` / `welcomeDurationMs`:** Accepted from `metadata` / `boottheme.json`, or auto-extracted from the matching `goodbye_<res>.mp4` / `welcome_<res>.mp4` `mvhd` box if omitted.
- **No cross-resolution mutations on revision update:** Optionally reject changing an existing theme slug's `resolution` between revisions (or keep `resolution` immutable per slug ID so existing subscribers/updaters don't switch screen classes unexpectedly — please confirm your preference).

---

## 4. Upload Multipart Contract (`POST /api/v1/boot-themes`)

Required form parts (unchanged):
1. `package` (`application/zip`, `<id>_v<version>_r<revision>.zip`)
2. `metadata` (`application/json`)

Optional multipart parts sent by **Boot Theme Studio** (`v1.0.1+` / `v1.1.0+`) whenever `hasWelcomeVideo == true`:
3. `welcomePreview` (`video/mp4` as `preview_welcome.mp4`, or `image/gif` as `preview_welcome.gif`)
4. `welcomePoster` (`image/jpeg` as `preview_welcome_poster.jpg`, or `image/png`)

### Validation for `welcomePreview` & `welcomePoster`
- Expected dimensions match the package's preview size:
  - **`960×360`** when `resolution == "1920x720"`
  - **`640×360`** when `resolution == "1280x720"`
- Same format & ceiling checks as `preview_poweroff.*` (`<= 10 MB`, silent `avc1` `.mp4` or `.gif`) and `preview_poweroff_poster.*` (`<= 2 MB`, `.jpg`/`.jpeg`/`.png`, no `.webp`).
- Only allowed when `hasWelcomeVideo == true` (ignore or `400` if `hasWelcomeVideo == false`; gracefully succeed with `null` URLs if omitted by an older uploader).
- Stored under `/boot-previews/{id}_v{version}_r{revision}_welcome.{mp4|gif}` and `/boot-previews/{id}_v{version}_r{revision}_welcome_poster.{jpg|png}`, and cleaned up on `DELETE /api/v1/boot-themes/{id}`.

---

## 5. Listing & Detail JSON Schema (`GET /api/v1/boot-themes` & `GET /api/v1/boot-themes/{id}`)

Example `1280x720` item response (all keys are backward-compatible with `v1.0.0` / `v1.0.1` / `v1.1.0` clients):

```json
{
  "id": "veloster-n-redline",
  "name": "Veloster N Redline",
  "author": "CreatorName",
  "version": "1.0.0",
  "revision": 1,
  "category": "OEM+",
  "description": "Custom 1280x720 N-Mode boot splash and startup/shutdown animations.",
  "resolution": "1280x720",
  "minAppVersion": "1.1.0",
  "compatibleVersions": ["1.1.0+"],
  "formatVersion": 1,
  "hasOnBoot": true,
  "hasPowerOff": true,
  "hasWelcomeVideo": true,
  "powerOffDurationMs": 5500,
  "welcomeDurationMs": 4200,
  "onBootPreviewUrl": "https://market.ioniqthemes.com/boot-previews/veloster-n-redline_v1.0.0_r1_onboot.jpg",
  "onBootPreviewType": "image/jpeg",
  "powerOffPreviewUrl": "https://market.ioniqthemes.com/boot-previews/veloster-n-redline_v1.0.0_r1_poweroff.mp4",
  "powerOffPreviewType": "video/mp4",
  "powerOffPosterUrl": "https://market.ioniqthemes.com/boot-previews/veloster-n-redline_v1.0.0_r1_poweroff_poster.jpg",
  "powerOffPosterType": "image/jpeg",
  "welcomePreviewUrl": "https://market.ioniqthemes.com/boot-previews/veloster-n-redline_v1.0.0_r1_welcome.mp4",
  "welcomePreviewType": "video/mp4",
  "welcomePosterUrl": "https://market.ioniqthemes.com/boot-previews/veloster-n-redline_v1.0.0_r1_welcome_poster.jpg",
  "welcomePosterType": "image/jpeg",
  "downloadUrl": "https://market.ioniqthemes.com/boot-downloads/veloster-n-redline_v1.0.0_r1.zip",
  "fileSizeBytes": 4812345,
  "sha256": "...",
  "downloads": 12,
  "tags": ["veloster-n", "1280x720", "gen5w"],
  "isOwner": false,
  "createdAt": "2026-12-26T18:00:00Z",
  "updatedAt": "2026-12-26T18:00:00Z"
}
```

- Existing `1920x720` themes continue returning `"resolution": "1920x720"`, `"minAppVersion": "1.0.0"`, `"compatibleVersions": ["1.0.0+"]`, and `null` for `welcome*` fields when absent.

---

## 6. Web Storefront UI Updates (`https://market.ioniqthemes.com/`)

1. **Resolution Filter:** Add a filter pill/dropdown in the Boot Themes catalog: **`All Resolutions` | `1920×720 (Wide)` | `1280×720 (Standard)`** (wired to `?resolution=`).
2. **Resolution Badge on Cards:** Show a small **`1920×720`** or **`1280×720`** pill on each Boot Theme card and detail modal so visitors immediately know which Gen5W screen class it targets. (Use `object-contain` or natural aspect ratio `8/3` vs `16/9` so `640×360` previews aren't stretched into `8:3`!)
3. **Welcome Video Preview:** Whenever `hasWelcomeVideo && welcomePreviewUrl` is present, render a **Goodbye | Welcome** toggle or 3rd preview slot using the existing `<video autoplay loop muted playsinline poster={welcomePosterUrl} src={welcomePreviewUrl}>` (or `<img>` for `.gif`) renderer.

---

## 7. Quick Confirmation Items for the Server-Side Agent

Please confirm if anything needs adjustment on the server side:
1. Is filtering `User-Agent: Gen5WBootThemes/1.0.*` (when `?resolution=` is omitted) to `resolution == "1920x720"` clean to implement in your catalog route?
2. Should `resolution` be locked/immutable across revisions of the same slug ID (recommended so a `1920x720` theme can't accidentally turn into `1280x720` on `r2`)?
3. Are the `640×360` preview/poster dimensions for `1280x720` themes and the optional `welcomePreview` / `welcomePoster` multipart fields good to lock in?
