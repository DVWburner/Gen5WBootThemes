# Gen5W Boot Themes — Server-Side Handoff: Separate Welcome Video Preview (`v1.2` Additive Update)

> **Goal:** Allow creators who include a separate Door-Open Welcome Video (`poweroff/welcome_1920x720.mp4`, `hasWelcomeVideo: true`) in **Boot Theme Studio** to also preview & demo the Welcome Video online on `https://market.ioniqthemes.com/` alongside the Goodbye Video — with **zero breaking changes** to existing `v1.0.0` / `v1.0.1` in-car apps.

---

## 1. Why Multipart Fields (Instead of New Files Inside the `.zip`)

Already-installed `Boot Themes v1.0.0` car apps enforce a strict `.zip` entry whitelist (`LocalThemeRepository.isAllowedEntryPath`) that allows only:
- `boottheme.json`
- `preview_onboot.*`, `preview_poweroff.*`, `preview_poweroff_poster.*`
- `onboot/splash_1920x720.*`, `onboot/splash_1280x720.*`
- `poweroff/goodbye_1920x720.mp4`, `poweroff/welcome_1920x720.mp4`

Adding `preview_welcome.*` directly inside the `.zip` would cause existing `v1.0.0` car apps to reject the package on install. Therefore, **Boot Theme Studio keeps the `.zip` structure 100% v1.1-identical**, and sends the optional Welcome Video preview + poster as **additional `multipart/form-data` fields** on `POST /api/v1/boot-themes` (using the same multi-part pattern already used for `thumbnail` on `POST /api/v1/themes`).

---

## 2. Updated Upload Contract (`POST /api/v1/boot-themes`)

Existing required parts remain unchanged:
1. `package` (`application/zip`, filename `<id>_v<version>_r<revision>.zip`) — **required**
2. `metadata` (`application/json`) — **required** (may now include optional `welcomeDurationMs: int | null`)

New **optional** multipart parts sent by **Boot Theme Studio** whenever `hasWelcomeVideo == true`:
3. `welcomePreview` (`video/mp4` as `preview_welcome.mp4`, or `image/gif` as `preview_welcome.gif`) — **optional**
4. `welcomePoster` (`image/jpeg` as `preview_welcome_poster.jpg`, or `image/png`) — **optional**

### Server-Side Validation Rules for `welcomePreview` & `welcomePoster`
- **Only allowed when the uploaded `.zip` actually contains `poweroff/welcome_1920x720.mp4` (`hasWelcomeVideo == true`)**:
  - If `hasWelcomeVideo == false` and either part is provided, either ignore or return `400 Bad Request`.
  - If `hasWelcomeVideo == true` and either part is omitted (e.g., older Studio version), succeed gracefully with `null` URLs (fully backward-compatible).
- **`welcomePreview` validation** (identical to `preview_poweroff.*`):
  - Exact dimensions: **`960×360`**
  - Max size: **`<= 10 MB`**
  - Allowed formats: silent H.264 (`avc1`) **`.mp4`** (no `soun` audio track) or **`.gif`** (no `.webp`, no executable/archive headers)
  - Store under `/boot-previews/{id}_v{version}_r{revision}_welcome.{mp4|gif}`
- **`welcomePoster` validation** (identical to `preview_poweroff_poster.*`):
  - Exact dimensions: **`960×360`**
  - Max size: **`<= 2 MB`**
  - Allowed formats: **`.jpg` / `.jpeg` / `.png`** (no `.webp`)
  - Store under `/boot-previews/{id}_v{version}_r{revision}_welcome_poster.{jpg|png}`
- **`welcomeDurationMs`**:
  - Accept optional integer in `metadata` / `boottheme.json`, or auto-extract from `poweroff/welcome_1920x720.mp4`'s `mvhd` box if omitted (same as `powerOffDurationMs`).

---

## 3. Updated Listing & Detail JSON Fields (`GET /api/v1/boot-themes` & `GET /api/v1/boot-themes/{id}`)

Add these 5 nullable fields to each item (all `null` when `hasWelcomeVideo == false` or no preview was uploaded):

```json
{
  "hasOnBoot": true,
  "hasPowerOff": true,
  "hasWelcomeVideo": true,
  "powerOffDurationMs": 5833,
  "welcomeDurationMs": 4200,
  "onBootPreviewUrl": "https://market.ioniqthemes.com/boot-previews/my-theme_v1.0.0_r1_onboot.jpg",
  "onBootPreviewType": "image/jpeg",
  "powerOffPreviewUrl": "https://market.ioniqthemes.com/boot-previews/my-theme_v1.0.0_r1_poweroff.mp4",
  "powerOffPreviewType": "video/mp4",
  "powerOffPosterUrl": "https://market.ioniqthemes.com/boot-previews/my-theme_v1.0.0_r1_poweroff_poster.jpg",
  "powerOffPosterType": "image/jpeg",
  "welcomePreviewUrl": "https://market.ioniqthemes.com/boot-previews/my-theme_v1.0.0_r1_welcome.mp4",
  "welcomePreviewType": "video/mp4",
  "welcomePosterUrl": "https://market.ioniqthemes.com/boot-previews/my-theme_v1.0.0_r1_welcome_poster.jpg",
  "welcomePosterType": "image/jpeg"
}
```

*(Existing `v1.0.0` / `v1.0.1` car apps safely ignore unknown JSON keys, and the updated **Boot Theme Studio** Store Browser already reads `welcomePreviewUrl` and `welcomePosterUrl`.)*

---

## 4. Web Storefront Demo UI (`https://market.ioniqthemes.com/`)

Whenever `item.hasWelcomeVideo && item.welcomePreviewUrl` is present:
- Render a **Welcome Video** preview alongside **Boot Image** and **Goodbye Video** (either as a 3rd preview slot or a `Goodbye | Welcome` pill toggle inside the video preview area) using the exact same renderer already built for Goodbye Video:
  - If `welcomePreviewType === "video/mp4"`: `<video autoplay loop muted playsinline poster={welcomePosterUrl} src={welcomePreviewUrl}>`
  - If `welcomePreviewType === "image/gif"`: `<img src={welcomePreviewUrl}>`
- On `DELETE /api/v1/boot-themes/{id}`, return `404 Not Found` / clean up `/boot-previews/*_welcome*` files alongside the other previews.
