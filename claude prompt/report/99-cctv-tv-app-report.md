# Laporan Prompt 99 — App Android TV "Terakarsa CCTV"

| | |
|---|---|
| Tanggal | 2026-11-25 |
| Project | `TerakarsaApp.Tv` (tidak didaftarkan di `TerakarsaApp.slnx`) |
| Package | `id.terakarsa.tv` · "Terakarsa CCTV" · versionCode 1 / versionName 1.0 · min API 26 |
| APK rilis | `publish\TerakarsaApp.Tv\terakarsa-tv-1-1.0.apk` (29,1 MB, bertanda tangan release) |
| Uji di TV | **belum diuji** — dilakukan owner (daftar di §6) |

Tidak ada perubahan pada `TerakarsaApp.Mobile`, API, SQL, maupun Client di prompt ini.

## 1. File dibuat

- [TerakarsaApp.Tv/TerakarsaApp.Tv.csproj](../../TerakarsaApp.Tv/TerakarsaApp.Tv.csproj) — MAUI Android saja; target signing (pakai `signing.local.json` sendiri, kalau tidak ada milik Mobile; Release tanpa keduanya → error jelas).
- [TerakarsaApp.Tv/App.cs](../../TerakarsaApp.Tv/App.cs), [MauiProgram.cs](../../TerakarsaApp.Tv/MauiProgram.cs) — app code-only, cek alamat saat app kembali ke depan & jaringan berubah.
- [TerakarsaApp.Tv/Pages/TvPage.cs](../../TerakarsaApp.Tv/Pages/TvPage.cs) — WebView layar penuh `/cctv-tv/`, layar "Tidak bisa terhubung ke server. Mencoba lagi…" (coba tiap 10 detik), menu Back, WebView dibuat ulang saat renderer mati, cek alamat publik tiap 5 menit.
- [TerakarsaApp.Tv/Pages/PengaturanPage.cs](../../TerakarsaApp.Tv/Pages/PengaturanPage.cs) — alamat lokal/publik, mode, sidik jari sertifikat lokal, Uji koneksi, Simpan, info versi/ID TV/alamat aktif.
- [TerakarsaApp.Tv/Pages/Gaya.cs](../../TerakarsaApp.Tv/Pages/Gaya.cs) — warna gelap + tanda fokus D-pad (VisualState "Focused").
- [TerakarsaApp.Tv/Services/TvIdentity.cs](../../TerakarsaApp.Tv/Services/TvIdentity.cs) — `DeviceUid` (GUID "N", Preferences) + `DeviceSecret` (32 byte base64url, SecureStorage), info perangkat, JSON jembatan.
- [TerakarsaApp.Tv/Services/TvPrefs.cs](../../TerakarsaApp.Tv/Services/TvPrefs.cs), [TvServerResolver.cs](../../TerakarsaApp.Tv/Services/TvServerResolver.cs), [SertifikatLokal.cs](../../TerakarsaApp.Tv/Services/SertifikatLokal.cs).
- [TerakarsaApp.Tv/Platforms/Android/MainActivity.cs](../../TerakarsaApp.Tv/Platforms/Android/MainActivity.cs) — landscape terkunci, immersive, `FLAG_KEEP_SCREEN_ON`, intent-filter MAIN + LAUNCHER + LEANBACK_LAUNCHER, tombol Back → menu.
- [TerakarsaApp.Tv/Platforms/Android/TvWebViewGlue.cs](../../TerakarsaApp.Tv/Platforms/Android/TvWebViewGlue.cs) — pengaturan WebView, pembatasan navigasi, error/renderer, SSL fingerprint, jembatan `TerakarsaTv.getDevice()`.
- [TerakarsaApp.Tv/Platforms/Android/AndroidManifest.xml](../../TerakarsaApp.Tv/Platforms/Android/AndroidManifest.xml), [MainApplication.cs](../../TerakarsaApp.Tv/Platforms/Android/MainApplication.cs), [Resources/values/colors.xml](../../TerakarsaApp.Tv/Platforms/Android/Resources/values/colors.xml), [Resources/drawable-xhdpi/tv_banner.png](../../TerakarsaApp.Tv/Platforms/Android/Resources/drawable-xhdpi/tv_banner.png) (320×180).
- [TerakarsaApp.Tv/Resources/AppIcon/appicon.svg](../../TerakarsaApp.Tv/Resources/AppIcon/appicon.svg), [appiconfg.svg](../../TerakarsaApp.Tv/Resources/AppIcon/appiconfg.svg), [Resources/Splash/splash.svg](../../TerakarsaApp.Tv/Resources/Splash/splash.svg).
- [TerakarsaApp.Tv/publish-apk.ps1](../../TerakarsaApp.Tv/publish-apk.ps1), [README.md](../../TerakarsaApp.Tv/README.md), [signing.example.json](../../TerakarsaApp.Tv/signing.example.json), [.gitignore](../../TerakarsaApp.Tv/.gitignore).

Script SQL: **tidak ada**.

## 2. Kode Mobile yang dipakai ulang

Tidak ada yang di-link (`<Compile Include=…>`) — semuanya **disalin minimal**, karena:

| File Mobile | Alasan tidak di-link | Yang disalin |
|---|---|---|
| `Services/ServerResolver.cs` | memakai `AppPrefs` Mobile (bagian login/stasiun, default alamat lokal kosong; TV butuh `http://192.168.8.233`) | `ApiBaseUrlFrom` (aturan alamat API sama), cek `api/health` 1,5 detik, `UjiAsync`, HttpClient dengan pinning fingerprint lokal. Ditambah kunci antar-panggilan dan `IsAllowedUrl`. |
| `Services/SertifikatLokal.cs` | memakai `ServerResolver` Mobile | utuh, menunjuk `TvServerResolver`. |
| `Services/AppPrefs.cs` | membawa bagian Mode Stasiun | pola `LocalBaseUrl` / `PublicBaseUrl` / `UrlMode` / `LocalCertSha256` + `Normalisasi`. |
| `Platforms/Android/TerakarsaWebViewGlue.cs` | memakai `AppPrefs`/`ServerResolver` Mobile + izin kamera & pemilih file (tidak dibutuhkan TV) | `OnReceivedSslError` + `BolehLanjut` (fingerprint, hanya host lokal, API 29+). |
| `signing.local.json` (bacaan csproj) | — | pola target `TerakarsaReadSigning`; file Mobile dipakai sebagai cadangan. |

## 3. Library

Tidak ada library pihak ketiga baru. Hanya `Microsoft.Maui.Controls` (`$(MauiVersion)`, sama dengan
Mobile). ZXing dan `TerakarsaApp.Printing`/`Shared` milik Mobile tidak dipakai.

## 4. Hasil verifikasi

1. **Build** — lulus:
   - `dotnet build TerakarsaApp.Tv -v q` → Build succeeded, 0 warning.
   - `dotnet build TerakarsaApp.slnx -v q` → Build succeeded.
   - `dotnet build TerakarsaApp.Mobile -v q` → Build succeeded.
2. **`publish-apk.ps1`** — lulus. Hasil `publish\TerakarsaApp.Tv\terakarsa-tv-1-1.0.apk`.
   `apksigner verify`: **Verifies**, skema v2 + v3, signer `CN=Terakarsa, O=Terakarsa, L=Bandung, C=ID`
   (keystore release dari `TerakarsaApp.Mobile\signing.local.json`, bukan keystore debug).
3. **Manifest APK** (`aapt dump badging`) — lulus dengan satu catatan:
   - `leanback-launchable-activity` dan `launchable-activity` = `MainActivity` (LEANBACK_LAUNCHER + LAUNCHER).
   - `banner='res/drawable-xhdpi-v4/tv_banner.png'`, label "Terakarsa CCTV", `sdkVersion 26`.
   - `uses-feature-not-required`: `android.software.leanback`, `android.hardware.touchscreen`.
   - Izin: `INTERNET`, `ACCESS_NETWORK_STATE`, dan **`id.terakarsa.tv.DYNAMIC_RECEIVER_NOT_EXPORTED_PERMISSION`**
     — izin internal bertipe *signature* milik app sendiri yang ditambahkan otomatis oleh AndroidX
     Core (dipakai `ContextCompat.registerReceiver`, mis. receiver konektivitas MAUI). Bukan izin
     perangkat/pengguna dan tidak bisa diminta app lain; tidak saya buang karena dipakai receiver jaringan.
   - `usesCleartextTraffic="true"`, `screenOrientation="sensorLandscape"`.

## 5. Menyimpang dari prompt / keputusan sendiri

- **`TerakarsaApp.Mobile/publish-apk.ps1` tidak ada di repo** (prompt menyebutnya sebagai pola).
  Script TV ditulis dari perintah publish di README Mobile + ketentuan §7.
- **Kode Mobile disalin, bukan di-link** (lihat §2).
- **Landscape = `SensorLandscape`** (landscape dua arah) — tetap terkunci landscape.
- **Jembatan `TerakarsaTv`** dipasang sekali saat WebView dibuat; `getDevice()` hanya mengembalikan
  identitas bila URL halaman saat itu (dicatat `OnPageStarted`) berasal dari alamat lokal/publik,
  selain itu `{}`. Lapis pertama tetap: navigasi (halaman utama maupun frame) ke host lain dibatalkan
  di `ShouldOverrideUrlLoading`. Efeknya sama dengan "hanya dipasang untuk alamat yang diizinkan"
  tanpa perlu memuat ulang halaman saat jembatan dipasang/dilepas.
- **Identitas baru = uid DAN rahasia baru.** Server Prompt 98 menolak uid sama + rahasia beda, jadi
  saat SecureStorage gagal dibaca app membuat keduanya baru → TV tampil sebagai permintaan baru.
- **Error HTTP halaman utama (≥ 400)** juga dianggap "tidak bisa terhubung" (mis. Cloudflare 530,
  IIS 503, 404 kalau `/cctv-tv/` belum ter-deploy) — selain error jaringan.
- **Poster video bawaan WebView** (abu-abu + ikon play) dihilangkan lewat `DefaultVideoPoster` transparan.
- **Sidik jari sertifikat lokal** bisa diisi manual atau diambil dari server (TOFU, berlaku setelah Simpan) — sama dengan Mobile.
- **Keluar** = `FinishAndRemoveTask()`.

## 6. Langkah uji untuk owner (di TV Changhong)

Prasyarat: Prompt 98 sudah ter-deploy (SQL dijalankan, API + Client).

1. Pasang `terakarsa-tv-1-1.0.apk` lewat flashdisk + file manager (izinkan *Install unknown apps*).
2. Ikon/banner "Terakarsa CCTV" muncul di baris aplikasi launcher TV; buka.
3. Layar langsung penuh (tanpa status/navigation bar), landscape, tidak ada kilatan putih.
4. TV di WiFi pabrik → layar "Menunggu persetujuan" + kode. Terima di Terakarsa → CCTV → TV → live ≤ 5 detik.
5. Panah kiri/kanan berpindah halaman kamera; biarkan 1 jam — layar tidak mati / screensaver tidak muncul.
6. Back → menu tampil dengan fokus jelas di "Kembali ke CCTV"; panah atas/bawah memindah fokus; OK menjalankan.
   Coba **Muat ulang**, lalu **Pengaturan server** → **Uji koneksi** (lokal OK, publik OK) → Back (tanpa simpan).
7. Pengaturan: Mode `Internet` → Simpan → CCTV dimuat ulang lewat `app.terakarsa.id` (pesan "hanya boleh
   di jaringan pabrik" kalau belum diizinkan dari luar). Kembalikan ke `Auto`.
8. Cabut kabel LAN / matikan WiFi → layar "Tidak bisa terhubung ke server. Mencoba lagi…"; sambungkan lagi
   → CCTV kembali sendiri dalam ±10 detik.
9. Pindahkan TV ke jaringan luar (hotspot HP) dengan mode Auto → pindah ke alamat publik; kembali ke WiFi
   pabrik → pindah ke lokal sendiri (saat jaringan berubah, atau paling lambat 5 menit).
10. Tekan Home lalu buka app lagi → kembali ke CCTV, tanpa minta otorisasi ulang.
11. Pengaturan → baris info menampilkan versi 1.0 (1), ID TV 8 karakter, alamat yang dipakai; rahasia tidak tampil di mana pun.
12. **Keluar** dari menu menutup app.

## 7. Tambahan setelah laporan (2026-11-25)

- **1.1 (versionCode 2)** — info decoder H.264 di layar Pengaturan
  ([DecoderInfo.cs](../../TerakarsaApp.Tv/Platforms/Android/DecoderInfo.cs)): nama decoder,
  hardware/software, maks video bersamaan yang dilaporkan chip.
- **1.2 (versionCode 3)** — app membuka `{alamat}/cctv-tv/index.html`, bukan `{alamat}/cctv-tv/`
  (menyimpang dari §4 prompt, disetujui owner). Di TKA001 IIS memakai `web.config` hasil publish
  Blazor (root `TerakarsaApp.Client`, aturan fallback hanya "bukan file"), sehingga folder
  `/cctv-tv/` dialihkan ke `index.html` Blazor: TV harus menyalakan seluruh app Blazor dulu lalu
  dialihkan `TvPageRedirect.razor`. `/cctv-tv/index.html` disajikan langsung (diuji: 200, halaman TV).
  `web.config` server tidak diubah.
- APK terbaru: `publish\TerakarsaApp.Tv\terakarsa-tv-3-1.2.apk`.
- **1.3 (versionCode 4)** — tombol Back ditanyakan dulu ke halaman web (`window.cctvTvBack()`,
  batas 1 detik); halaman memakainya untuk keluar dari layar penuh / melanjutkan pergantian yang
  dijeda, selain itu menu app. Halaman TV (`cctvTv.js?v=98d`): OK = jeda + sorot kamera, OK lagi =
  satu kamera layar penuh, ← → di layar penuh = kamera lain. APK: `terakarsa-tv-4-1.3.apk`.
