# Laporan Prompt 105 — Transcode ffmpeg kamera H.265 dibuat ringan & otomatis

| | |
|---|---|
| Tanggal | 3 Des 2026 |
| Build / unit test | `dotnet build TerakarsaApp.slnx` 0 error; `dotnet test TerakarsaApp.API.Tests` **207/207 lulus** |
| SQL | **belum dijalankan** di TKA001 (diuji di LocalDB, database sementara, sudah dihapus) |
| Deploy & uji di server | **belum** — API MediaMTX produksi tidak dibaca (izin ditolak), hanya `SELECT` ke `cctv.cameras` |

## Letak konfigurasi ffmpeg yang ditemukan

- **Tidak ada kode** yang membentuk perintah transcode. Perintahnya teks jadi di `cctv.cameras.mtx_extra_json`
  (dari `sql/cctv/update_cctv_cam8_87_h264.sql` dan impor Prompt 101), dikirim hanya saat path **ditambah**
  (`CctvRtspSource.BuildAddBody`). Path yang sudah ada tidak pernah di-PATCH.
- Penentu kamera = siapa pun yang `mtx_extra_json`-nya berisi perintah itu. Di DB ada **dua**: `cam8_87`
  (MAIN, fisheye) dan `cam8_85` (A1 - Halaman, SUB).
- Keduanya menyimpan `runOnReady` **dan** `runOnAvailable`.
- Dewarp Prompt 102 (`cctvFisheye.js`) tidak bergantung resolusi: lingkaran dalam koordinat 0–1, rasio dari
  `videoWidth/videoHeight`. Mosaik TV memakai `cam8_87` asli, bukan `_h264`.

## Keputusan owner (3 Des 2026)

| Hal | Keputusan |
|---|---|
| `cam8_85` (tidak disebut prompt) | **Tetap transcode.** Migrasi menandai `cam8_85` dan `cam8_87`. |
| `-loglevel error` vs "jangan banjir" | **`fatal`.** `error` tetap mencetak 370 baris error dekoder dari 300 frame rusak. |

Akibatnya di uji terima: `runOnAvailable` ada di `cam8_87` **dan** `cam8_85`, bukan `cam8_87` saja.

## Cara kerja sekarang

- `CctvTranscode.cs` = satu-satunya pembentuk perintah, persis prompt kecuali `-loglevel fatal`. Executable dari
  `Cctv:MosaicFfmpeg`, alamat dari `Cctv:MosaicRtspBaseUrl`. Lebar: `Cctv:TranscodeMaxWidth` (1280). Encoder:
  `Cctv:TranscodeVideoArgs`.
- Sinkron (tiap 30 detik + langsung saat simpan): `transcode_h264 = 1` → `runOnAvailable` + restart otomatis;
  `0` → perintah transcode dilepas. `runOnAvailable` lain (bukan ke `<path>_h264`) tidak disentuh.
  Digabung dalam satu PATCH dengan source/recordPath, hanya kalau beda.
- Path tujuan `<path>_h264` dipastikan ada lewat API (`source: publisher`, `record: false`), jadi kamera baru
  tidak lagi butuh entri di `mediamtx.yml`.
- Pengaman: kalau MediaMTX menjawab OK tetapi nilainya tidak berlaku, PATCH transcode yang sama ditahan
  10 menit (tiap PATCH yang mengubah konfigurasi memutus kamera).
- Master Kamera & popup Ubah kamera: toggle + codec aktual (`/v3/paths/get`) + peringatan H.265. Hak edit sama
  dengan kualitas rekaman (module `CCTV`). Daftar kamera: codec, "H.265 → H.264 (transcode)", atau peringatan.
- Live: toggle mati → langsung path asli. Halaman yang sudah terbuka membaca ulang path saat stream `_h264`
  terputus atau saat transcode baru siap. TV: path `_h264` dipakai selama siap (≤ 30 detik setelah dimatikan).

## Yang ditemukan saat uji MediaMTX v1.21.4 lokal

Dijalankan di PC dev dengan config sendiri; server & kamera pabrik tidak disentuh.

1. **`runOnReady` mengalahkan `runOnAvailable`.** PATCH `runOnAvailable` saja dijawab `ok` tetapi tidak berlaku;
   `null` tidak menghapus `runOnReady`. Karena itu kalau field itu ada, keduanya dikirim sama.
2. **Escape:** hanya `"scale='min(1280,iw)':-2"` (kutip ganda) yang jalan. Tanpa kutip ganda / `\,` →
   `No such filter: '1280)'`.
3. Path tujuan yang tidak terdaftar → ffmpeg ditolak `400 Bad Request` dan mati berulang.

## Encoder

**libx264** (argumen prompt). Encoder hardware tidak dipakai: server tidak bisa saya uji, dan satu perintah ffmpeg
tidak bisa fallback sendiri. `h264_qsv` sudah terbukti untuk mosaik (Prompt 100). Kalau mau dicoba, isi
`Cctv:TranscodeVideoArgs` di appsettings server; kembali ke libx264 = hapus baris itu.

## CPU dan fps

Diukur di PC dev (Intel Core Ultra 5 225U), HEVC 2320×2320 15 fps, 300 frame, secepat mungkin:

| | Sebelum (veryfast, 2320²) | Sesudah (ultrafast, 1280²) |
|---|---|---|
| Waktu CPU untuk 20 detik video | 56,9 dtk (± 2,8 core) | 18,1 dtk (± 0,9 core) |
| Kemampuan | 37 fps (2,45×) | 141 fps (9,4×) |

Sisa beban = dekode HEVC 2320² (8,5 dtk CPU), tidak bisa dikurangi tanpa menurunkan aliran kamera.
**CPU dan fps di server belum diukur**; angka "sebelum" harus dicatat sebelum deploy.

## Hasil uji

| Uji | Hasil |
|---|---|
| Migrasi (dari skema lama, dijalankan dua kali) | **Lulus** di LocalDB: `cam8_85` & `cam8_87` = 1, field transcode dibuang dari JSON, field lain tetap, toggle yang dimatikan tidak menyala lagi saat diulang. |
| `sp_91` CREATE/UPDATE/List/Get/SyncList | **Lulus** di LocalDB; UPDATE tanpa `@TranscodeH264` tidak mengubah nilai. |
| Path lama (`runOnReady` + `runOnAvailable`) → argumen baru | **Lulus** lokal, lewat `CctvQualitySync` sungguhan. |
| Hasil `_h264` | **Lulus** lokal: H.264 1280×1280 dari 2320×2320. |
| Toggle mati → nyala lagi | **Lulus** lokal: perintah lepas & ffmpeg berhenti; dinyalakan → siap lagi. |
| ffmpeg dibunuh | **Lulus** lokal: dijalankan ulang MediaMTX, `_h264` siap dalam 12 detik. |
| Path hilang (MediaMTX restart) → add | **Lulus** lokal: `runOnAvailable` ikut, tanpa `runOnReady`. |
| 10 menit fps ±15, tanpa `reader is too slow` / `command exited` | **Belum** (server). |
| Live & TV `cam8_87`, dewarp 5 arah | **Belum** di perangkat; secara kode tidak bergantung resolusi. |
| Tampilan toggle di browser | **Belum** dibuka di browser. |

## Urutan deploy

1. Catat CPU `ffmpeg.exe` server (sebelum).
2. **Cek appsettings API server: `Cctv:MosaicFfmpeg` = `D:/mediamtx/ffmpeg.exe`.** Transcode sekarang memakai
   setting ini; kalau kosong, ffmpeg tidak ditemukan dan live `cam8_85` / `cam8_87` mati.
3. SQL manual: `alter_105_cctv_transcode.sql` → `sp_91_cctv_camera.sql`. Wajib sebelum API.
4. Deploy API + Client.
5. ≤ 30 detik: `cam8_85` & `cam8_87` putus beberapa detik sekali (PATCH), lalu cek
   `GET /v3/config/paths/get/cam8_87` → `runOnAvailable` (dan `runOnReady`) berisi argumen baru.

Jangan menjalankan `update_cctv_cam8_87_h264.sql` lagi (kalau terlanjur, perintah lamanya diabaikan API).

## Temuan / risiko

1. **MediaMTX v1.21.4 menyamarkan kredensial di jawaban GET** (`rtsp://<redacted>:<redacted>@…`). Sinkron
   Prompt 101 jadi menganggap user & kode selalu beda dan mengirim PATCH **tiap tick untuk tiap kamera**. Di uji
   lokal kamera tidak putus karena isinya sama, tetapi log berisi "berubah: user, kode" dan MediaMTX memuat ulang
   konfigurasi terus; impor kode juga tidak bisa lagi. Cek versi MediaMTX server dan log API. **Tidak diperbaiki**
   (batasan prompt: kredensial Prompt 101).
2. Dengan `fatal`, `Could not find ref with POC` tidak tercetak, tetapi paket WiFi tetap hilang; gambar rusak
   sesaat tetap mungkin terlihat.
3. Kamera dihapus / toggle mati: entri `<path>_h264` tetap ada di memori MediaMTX (kosong, tidak merekam) sampai restart.
4. `PathSyncEnabled = false` (API dev) tidak memasang / melepas transcode; diterapkan API produksi ≤ 30 detik.

## File

Baru: `sql/cctv/alter_105_cctv_transcode.sql`, `TerakarsaApp.API/Services/CctvTranscode.cs`,
`TerakarsaApp.Client/Pages/Cctv/Shared/CctvTranscodeField.razor`, `TerakarsaApp.API.Tests/CctvTranscodeTests.cs`.

Diubah: `sql/cctv/sp_91_cctv_camera.sql`, `sql/cctv/create_schema_cctv.sql`; API `CctvQualitySyncService.cs`,
`CctvMediaMtxClient.cs`, `CctvCameraService.cs`, `CctvCameraController.cs`, `appsettings.json`; Shared
`CctvCameraModels.cs`; Client `Kamera.razor`, `Live.razor`, `CctvCameraEditModal.razor`.
