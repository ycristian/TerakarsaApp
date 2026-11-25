# Prompt 99 — App Android TV "Terakarsa CCTV"

Lanjutan Prompt 98 (harus sudah selesai: halaman `/cctv-tv/` dan API `api/cctv/tv`). App ini
hanya pembungkus WebView layar penuh untuk halaman `/cctv-tv/`. Semua tampilan dan logika CCTV
ada di web; **tidak ada perubahan API, SQL, atau web di prompt ini.**

Baca dulu `TerakarsaApp.Mobile` (README, `ServerResolver`, `SertifikatLokal`, `AppPrefs`,
`WebPage`, `TerakarsaWebViewGlue`, `publish-apk.ps1`, csproj + signing). App TV mengikuti pola
yang sama, tetapi berdiri sendiri.

## Keputusan desain (sudah dibahas dengan owner)

- **App terpisah**, bukan mode di app "Terakarsa": project baru `TerakarsaApp.Tv`, package id
  `id.terakarsa.tv`, nama "Terakarsa CCTV". Tidak didaftarkan di `TerakarsaApp.slnx`
  (alasan sama dengan `TerakarsaApp.Mobile`).
- Target: Android TV / Google TV (TV owner: Changhong, Android TV OS 14). Minimum Android 8.0
  (API 26), `net10.0-android`, UI code-only.
- Satu APK untuk semua TV, di dalam maupun di luar pabrik.
- Tanpa login. Identitas TV = ID + rahasia yang dibuat app sekali, lalu diotorisasi dari
  Terakarsa (Prompt 98).
- Dipasang lewat USB / file manager (sideload). Tidak lewat Play Store.

## 1. Project

- `TerakarsaApp.Tv/` — MAUI Android saja. Pakai ulang kode `TerakarsaApp.Mobile` yang cocok
  (`ServerResolver`, `SertifikatLokal`, pembacaan `signing.local.json`) lewat
  `<Compile Include="..\TerakarsaApp.Mobile\...\X.cs" Link="..." />` **hanya** kalau file itu
  tidak menyeret ketergantungan lain dari Mobile. Kalau menyeret, salin bagian minimalnya ke
  project TV. **Jangan mengubah perilaku `TerakarsaApp.Mobile`.**
- `ApplicationVersion` 1, `ApplicationDisplayVersion` 1.0.
- Signing release memakai keystore dan `signing.local.json` dengan cara yang sama seperti Mobile
  (boleh menunjuk file yang sama). Tanpa `signing.local.json`, build Release ditolak dengan
  pesan jelas.

## 2. Manifest & tampilan TV

- `android.software.leanback` (`required="false"`), `android.hardware.touchscreen`
  (`required="false"`).
- Activity utama punya intent-filter `MAIN` dengan `LEANBACK_LAUNCHER` **dan** `LAUNCHER`.
- `android:banner` 320×180 (teks "Terakarsa CCTV" di latar gelap) + ikon app.
- Landscape terkunci, layar penuh (immersive, tanpa status/navigation bar), layar tetap menyala
  (`FLAG_KEEP_SCREEN_ON`) selama app di depan.
- Izin: hanya `INTERNET` dan `ACCESS_NETWORK_STATE`. Tanpa kamera, mikrofon, lokasi, Bluetooth.
- `usesCleartextTraffic="true"` (alamat lokal pabrik memakai `http://`).

## 3. Identitas perangkat

- `DeviceUid`: GUID `"N"`, dibuat sekali.
- `DeviceSecret`: 32 byte acak (base64url), dibuat sekali, disimpan di `SecureStorage`.
  Kalau `SecureStorage` gagal dibaca (terjadi di sebagian perangkat setelah restore), buat
  rahasia baru — TV akan meminta otorisasi ulang; itu perilaku yang benar.
- `info`: `"{Manufacturer} {Model} · Android TV {VersionString}"`.
- Jembatan JS `TerakarsaTv` (`AddJavascriptInterface`) dengan satu fungsi `getDevice()` yang
  mengembalikan JSON `{ "uid", "secret", "info" }`. Jembatan **hanya** dipasang saat halaman
  yang dimuat berasal dari alamat lokal atau alamat publik yang tersimpan di pengaturan; untuk
  host lain, navigasi dibatalkan (WebView tidak boleh membuka situs lain).

## 4. Alamat server

- Pengaturan: **Alamat lokal** (default `http://192.168.8.233`), **Alamat publik**
  (default `https://app.terakarsa.id`), **Mode** `Auto` / `Lokal` / `Internet` (default `Auto`).
- `Auto`: coba alamat lokal dulu (`GET api/health`, timeout 1,5 detik — aturan penurunan alamat
  API sama dengan Mobile). Tidak terjangkau → alamat publik.
- Dicek ulang saat app dibuka, saat jaringan berubah, saat app kembali ke depan, dan tiap
  5 menit selama memakai alamat publik (supaya TV yang kembali ke jaringan pabrik pindah ke
  lokal sendiri). Pindah alamat = muat ulang WebView.
- Kalau alamat lokal memakai `https://` dengan sertifikat self-signed: pakai mekanisme
  fingerprint yang sama dengan Mobile. Default `http://` tidak membutuhkannya.
- Halaman yang dibuka: `{alamat}/cctv-tv/`.

## 5. WebView

- JavaScript + DOM storage aktif, `MediaPlaybackRequiresUserGesture = false`, zoom dan teks
  seleksi dimatikan, latar hitam (tidak ada kilatan putih saat memuat).
- Cache normal; saat alamat berganti atau "Muat ulang" ditekan, muat tanpa cache.
- Halaman gagal dimuat (tidak ada jaringan / server mati) → layar native gelap
  "Tidak bisa terhubung ke server. Mencoba lagi…" dan coba lagi tiap 10 detik. Tidak pernah
  menampilkan halaman error bawaan WebView.
- Proses renderer WebView mati (`OnRenderProcessGone`) → buat ulang WebView dan muat lagi,
  jangan biarkan app crash.

## 6. Remote

- Panah kiri/kanan dan OK diteruskan ke halaman web (dipakai halaman TV).
- Tombol **Back** → menu native kecil yang bisa dijalankan dengan D-pad (fokus terlihat jelas):
  **Kembali ke CCTV** (default), **Muat ulang**, **Pengaturan server**, **Keluar**.
- Layar Pengaturan server: tiga isian §4, tombol **Uji koneksi** (hasil lokal + publik),
  **Simpan**, dan baris info: versi app, ID TV (8 karakter pertama), alamat yang sedang dipakai
  (Lokal / Internet). Semua bisa dioperasikan dengan D-pad dan keyboard layar TV.

## 7. Script rilis — `TerakarsaApp.Tv/publish-apk.ps1`

Sama polanya dengan script Mobile: tolak kalau `signing.local.json` tidak ada,
`dotnet publish -c Release -f net10.0-android -p:AndroidPackageFormat=apk`, output ke
`<repo_root>\publish\TerakarsaApp.Tv`, salin APK bertanda tangan dengan nama
`terakarsa-tv-<versionCode>-<versionName>.apk`. Parameter `-Folder` opsional (default folder
publish itu sendiri).

## 8. README — `TerakarsaApp.Tv/README.md`

Singkat: cara build, cara rilis, cara pasang lewat USB (file manager TV + izin "Install unknown
apps"), cara mengisi alamat server, dan cara otorisasi dari Terakarsa → CCTV → TV.

## Batasan keras

- Jangan mengubah `TerakarsaApp.Mobile`, API, SQL, atau Client.
- Rahasia perangkat tidak ditulis ke log dan tidak ditampilkan di layar mana pun.
- WebView hanya boleh memuat alamat lokal/publik dari pengaturan.
- Jangan menambah library pihak ketiga kecuali benar-benar diperlukan; kalau ada, sebut nama
  dan versinya di laporan.

## Tidak termasuk prompt ini

- Update otomatis APK (pola Prompt 87).
- Jalan otomatis saat TV menyala (boot).
- Tampilan native untuk video (semua video tetap di halaman web).

## Verifikasi

1. `dotnet build TerakarsaApp.Tv -v q` sukses; `dotnet build TerakarsaApp.slnx -v q` dan
   `dotnet build TerakarsaApp.Mobile -v q` tetap sukses.
2. `publish-apk.ps1` menghasilkan APK bertanda tangan release.
3. Periksa manifest hasil build: ada `LEANBACK_LAUNCHER`, banner, dan tidak ada izin selain §2.
4. Pengujian di TV dilakukan owner (lihat daftar di laporan).

## Laporan

Buat `claude prompt/report/99-cctv-tv-app-report.md` berisi: file dibuat (markdown link), file
Mobile yang dipakai ulang (link atau salin, dan alasannya), library + versi, hasil verifikasi
1–3, path APK hasil rilis, hal yang menyimpang dari prompt, dan daftar langkah uji untuk owner
di TV. Jangan menulis password keystore.
