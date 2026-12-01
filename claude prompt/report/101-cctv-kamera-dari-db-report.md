# Laporan Prompt 101 — CCTV: daftar kamera MediaMTX diambil dari database

## Ringkasan

Kamera sekarang bisa ditambah, diubah, dan dihapus dari Master Kamera. API TMOS yang mendaftarkan
path kamera ke MediaMTX lewat API kontrol (`add` / `patch` / `delete`). Database jadi sumber
kebenaran, dan sinkron berkala yang sudah ada (Prompt 97) memulihkan path setelah MediaMTX restart.

- **Kamera dikelola** = punya `ip_address` **dan** `rtsp_secret`. Source dibentuk dari DB:
  `rtsp://user:kode@ip:port/Streaming/Channels/<channel><01|02>/` (user & kode di-URL-encode).
  - Path belum ada di MediaMTX → `POST config/paths/add` (body = `mtx_extra_json` + `source`).
  - Path sudah ada → dibandingkan **per komponen** (user, kode, host, port, channel, kualitas).
    Hanya di-PATCH kalau ada yang beda.
- **Kamera tidak dikelola** (kode belum diisi): perilaku Prompt 97 apa adanya, tanpa add/delete.
  Kalau path-nya juga tidak ada di MediaMTX → status baru "kode belum diisi".
- **Kamera dihapus** yang pernah dikelola: path dihapus dari MediaMTX saat itu juga (kalau tidak
  dipakai kamera hidup lain), dan diulang di tick berikutnya kalau gagal. File rekaman tidak dihapus.
- **Kode verifikasi** disimpan terenkripsi AES-GCM (`CctvSecretProtector`), kunci dari
  `Cctv:CameraSecretKey`. Kunci kosong/salah: API tetap start, kamera berkode tidak disentuh
  (status "kunci enkripsi belum diisi/salah"), dan hanya ada satu Warning di log.
- **Impor** (tombol "Impor kode dari server rekaman", module `CCTV_KODE`): mengisi IP (menimpa),
  port, user, channel, kode, dan `mtx_extra_json` untuk kamera yang belum punya kode, dari
  konfigurasi MediaMTX yang sedang jalan. `record_quality` tidak diubah. Ringkasannya tanpa user/kode.
- **`Cctv:PathSyncEnabled`** (default `true`, `false` di `appsettings.Development.json`).

Tetap satu hosted service (`CctvQualitySyncHostedService`), satu kunci (`SemaphoreSlim` di
`CctvQualitySync`), interval `Cctv:QualitySyncSeconds`.

## File dibuat / diubah

**SQL (jalankan manual, urut):**
1. `sql/cctv/alter_101_cctv_camera_source.sql` — **baru**. Kolom `rtsp_port` (int, default 554,
   CHECK 1–65535), `rtsp_user` (nvarchar(64) NULL), `rtsp_channel` (int, default 1, CHECK 1–999),
   `rtsp_secret` (varbinary(512) NULL), `rtsp_secret_updated_at/by`, `mtx_extra_json` (nvarchar(max)). Idempotent.
2. `sql/cctv/sp_91_cctv_camera.sql` — diubah. `SIS_Camera_Manage`: parameter `@RtspPort`,
   `@RtspChannel`, `@RtspUser`, `@RtspSecret` (sudah terenkripsi), `@MtxExtraJson`. Di UPDATE, NULL
   berarti tidak diubah. Ada validasi port/channel/IP/user, dan aksi baru `IMPORT_SOURCE` yang hanya
   jalan kalau `rtsp_secret IS NULL`. `SIS_Camera_List` / `SIS_Camera_Get` menambah `RtspPort`,
   `RtspChannel`, `HasRtspSecret` (bit), **tanpa** `rtsp_secret` maupun `rtsp_user`.
   SP baru `SIS_Camera_SyncList` (khusus API) punya dua result set: kamera hidup dengan data lengkap,
   dan path kamera terhapus yang pernah dikelola.
3. `sql/cctv/seed_101_cctv_kode_module.sql` — **baru**. Module `CCTV_KODE` "CCTV — kode kamera"
   (Sistem, route `cctv/kamera`), tidak di-assign ke siapa pun.
- `sql/cctv/create_schema_cctv.sql` — canonical: kolom baru, blok ADD untuk DB lama, dan aturan
  nomor 4 diganti.

**API**
- `Services/CctvSecretProtector.cs` — **baru**: enkripsi/dekripsi AES-GCM (nonce 12 + tag 16 + ciphertext).
- `Services/CctvRtspSource.cs` — **baru**: fungsi murni pembentuk, pengurai, dan pembanding per
  komponen, pemilih `mtx_extra_json`, dan body `add`. `CctvRtspSourceParts.ToString()` disamarkan.
- `Services/CctvQualitySyncService.cs` — `CctvQualitySync` diperluas jadi sinkron path penuh
  (`ApplyCameraAsync`, `DeletePathAsync`, `RunTickAsync`, hitungan dikelola vs ada di MediaMTX).
  `ApplyAsync` lama diganti `ApplyCameraAsync`. Ada `CctvSyncCamera` / `CctvSyncTargets` dengan `ToString()` disamarkan.
- `Services/CctvCameraService.cs` — enkripsi kode saat simpan, terapkan langsung setelah tambah/ubah,
  hapus path setelah hapus kamera, `GetSyncTargetsAsync`, `ImportSourcesAsync`. `GetQualityTargetsAsync` dihapus
  (diganti `GetSyncTargetsAsync`).
- `Services/CctvMediaMtxClient.cs` — opsi `CameraSecretKey` & `PathSyncEnabled`, `GetConfigPathAsync`,
  `GetPathDefaultsAsync`, record `CctvMtxPathConfig`.
- `Controllers/CctvCameraController.cs` — 403 kalau request membawa user/kode tanpa `CCTV_KODE`;
  endpoint `POST api/cctv/cameras/import-source` (`CCTV` + `CCTV_KODE`).
- `Program.cs` — registrasi singleton `CctvSecretProtector`.
- `appsettings.json` — `Cctv:CameraSecretKey: ""`, `Cctv:PathSyncEnabled: true`.
- `appsettings.Development.json` — `Cctv:PathSyncEnabled: false`.

**Shared**
- `Cctv/CctvCameraModels.cs` — status baru (`KODE_BELUM_DIISI`, `KUNCI_SALAH`, `IP_TIDAK_VALID`),
  `HasRtspSecret`/`RtspPort`/`RtspChannel` di DTO, `ManagedCount`/`ManagedInMtxCount` di list
  response, `RtspPort`/`RtspChannel`/`RtspUser`/`RtspSecret` di save request (dengan `ToString()`
  disamarkan), dan `CctvImportResultDto`.

**Client**
- `Pages/Cctv/Shared/CctvSourceFields.razor` + `CctvSourceForm.cs` — **baru**: komponen bersama
  IP/Port/Channel, User RTSP & Kode verifikasi (hanya `CCTV_KODE`), dan teks bantu.
- `Pages/Cctv/Kamera.razor` — komponen di form, tombol impor + ringkasan, penanda per baris, banner jumlah.
- `Pages/Cctv/Shared/CctvCameraEditModal.razor` — komponen di popup Ubah kamera (Live).
- `Services/CctvApiService.cs` — `ImportSourceAsync`. Pesan 403 dari API sekarang ditampilkan apa adanya.
- `wwwroot/css/cctv.css` — `.cc-grid3`, `.cc-list`.

**Test**
- `TerakarsaApp.API.Tests/CctvCameraSourceTests.cs` — **baru**.

**Dokumen**
- `claude prompt/cctv prompt 91-95/module-cctv-keputusan-desain.md` — keputusan teknis 9 diganti.

## Endpoint MediaMTX yang dipakai

| Keperluan | Endpoint | Catatan |
|---|---|---|
| Baca source path (sinkron) | `GET /v3/config/paths/get/{path}` | sudah ada (Prompt 97) |
| Baca konfigurasi lengkap (impor) | `GET /v3/config/paths/get/{path}` | baru, JSON utuh |
| Setting bawaan (impor) | `GET /v3/config/pathdefaults/get` | baru |
| Tambah path | `POST /v3/config/paths/add/{path}` | sudah ada (Prompt 100) |
| Ganti source | `PATCH /v3/config/paths/patch/{path}` body `{"source":"..."}` | sudah ada (Prompt 97) |
| Hapus path | `DELETE /v3/config/paths/delete/{path}` | sudah ada (Prompt 100) |
| Daftar path konfigurasi | `GET /v3/config/paths/list` | sudah ada; dipakai untuk retry hapus |

Bentuk body `add`: isi `mtx_extra_json` (field yang beda dari pathdefaults, tanpa `name`/`source`),
lalu `"source": "rtsp://..."` ditimpakan. Contoh untuk kamera tanpa setting tambahan:
`{"source":"rtsp://admin:***@192.168.8.78:554/Streaming/Channels/102/"}`. Sesuai dengan prompt.

## Hasil uji terima

Deploy TKA001 (27 Nov 2026): keempat script SQL sudah dijalankan (`alter_101_cctv_camera_source.sql`,
`sp_91_cctv_camera.sql`, `seed_101_cctv_kode_module.sql`, `update_cctv_cam8_87_h264.sql`) dan
API/Client sudah di-deploy. Saya sengaja tidak memanggil `config/paths/get` kamera sungguhan dan
tidak membaca `mediamtx.yml`, karena keduanya memuat kode RTSP.

| # | Uji | Hasil |
|---|---|---|
| 1 | Deploy tanpa impor: tidak ada PATCH/add/delete | **Lulus secara kode** — tanpa kode, semua kamera lewat jalur Prompt 97 yang tidak berubah; daftar path terhapus-dikelola masih kosong. PATCH kualitas Main tetap terjadi seperti biasa kalau source belum sesuai. Perlu dicek di log server. |
| 2 | Impor tanpa memutus kamera, `cam8_78` IP 192.168.10.x | **Lulus** (27 Nov 2026, TKA001): 28 kamera diimpor, 0 dilewati, tidak ada IP berubah (IP di DB sudah sama dengan host source; `cam8_78` = 192.168.10.107). Semua kamera tetap Online setelah impor, tidak ada banner jumlah tidak cocok. Jumlah 28 (bukan 27) karena `cam8_70` sudah terdaftar. |
| 3 | Restart MediaMTX (yml berisi kamera): PATCH hanya kamera Main | **Lulus** (28 Nov 2026, TKA001, dilaporkan Ivander). |
| 4 | Kamera baru E4p `BF7686875` tanpa yml ≤ 60 dtk | **Lulus sebagian** (27 Nov 2026): `cam8_87` (192.168.8.87) ditambah dari Master Kamera, path langsung terdaftar di konfigurasi MediaMTX tanpa yml. Awalnya Offline karena RTSP kamera belum dinyalakan (port 554 tertutup); setelah RTSP dinyalakan, path `ready` dalam hitungan detik. **Kamera ini H.265** (aliran sub 768×768 + audio MPEG-4) → live view tidak tampil di browser (path `_h264` otomatis di luar cakupan); rekaman tetap jalan. |
| 5 | Ubah IP salah → offline → kembali ≤ 60 dtk | **Lulus** (28 Nov 2026, TKA001, dilaporkan Ivander). PATCH langsung saat simpan. |
| 6 | Hapus kamera uji → path hilang, folder rekaman tetap | **Lulus** (28 Nov 2026, TKA001, dilaporkan Ivander). DELETE langsung saat hapus, diulang tiap tick kalau gagal. Tidak ada kode yang menyentuh file rekaman. |
| 7 | yml dikosongkan → semua kembali `ready` ≤ 60 dtk, termasuk `cam8_85` + `cam8_85_h264` | **Lulus** (28 Nov 2026, TKA001): MediaMTX start 17:50:50 dengan yml tanpa daftar kamera; 17:50:54 sinkron menambah 29 path (27 kamera + `cam8_85` + `cam8_87`), semua online dan merekam; `cam8_87_h264` online 17:50:55 dan `cam8_85_h264` 17:50:57 (ffmpeg dari `mtx_extra_json`). Pulih ±4 detik. `ERR [API] path configuration not found` di log MediaMTX = jawaban 404 atas `GET config/paths/get` sinkron sebelum `add` (satu per path yang hilang), bukan kegagalan. Satu `ERR [recorder] detected drift ... resetting` di `cam8_85` (17:52:33) pulih sendiri 2 detik kemudian. |
| 8 | Hak akses tanpa `CCTV_KODE` | **Lulus secara kode** — field user/kode tidak dirender, tombol impor tidak tampil, API 403 untuk request yang membawa user/kode, dan `import-source` memakai `RequireModule("CCTV_KODE")`. |
| 9 | Kunci kosong → API tetap jalan, status kunci salah | **Lulus secara kode** + unit test (kunci kosong / bukan base64 / panjang salah tidak melempar). |
| 10 | Tidak ada user/kode di log & response | **Lulus secara kode** — SP UI tidak mengembalikan `rtsp_secret`/`rtsp_user`, DTO hanya `HasRtspSecret`, ringkasan impor tanpa kredensial, dan log hanya memakai `CctvRtspSourceParts.ToString()` / `MaskCredentials`. Perlu dicek di log server. |
| 11 | Unit test | **Lulus** — `dotnet test TerakarsaApp.API.Tests -c Release`: 67/67 lulus (test lama Prompt 97/100 + test baru `CctvCameraSourceTests.cs`). |

Build: `dotnet build TerakarsaApp.slnx -c Release` sukses tanpa warning baru. Build Debug terkunci
karena `TerakarsaApp.API.exe` sedang jalan di PC dev.

## Penyimpangan dari prompt

1. **`PathSyncEnabled = false` juga mematikan penerapan langsung saat simpan/hapus**, bukan hanya
   hosted service. Tujuannya supaya API dev (DB produksi) sama sekali tidak mengubah MediaMTX.
   Perubahan dari dev tetap diterapkan API produksi di tick berikutnya (DB sama). Impor tetap bisa
   dari dev karena hanya membaca MediaMTX, tetapi kunci dev harus sama dengan kunci server.
2. **`rtsp_user` juga write-only** (tidak dikembalikan SP UI / DTO), karena uji 10 meminta tidak ada
   user RTSP di response. Placeholder field user: "tersimpan — isi untuk mengganti" kalau kode sudah
   ada, "admin" kalau belum.
3. **Request simpan membawa kode** (`CctvCameraSaveRequest.RtspSecret`), dari browser ke API saja.
   Ini satu-satunya jalan mengisi kode dari form. Kode tidak pernah ada di DTO response, dan
   `ToString()` request disamarkan.
4. **Status baru tambahan `IP_TIDAK_VALID`** — kamera punya kode tetapi IP/port/channel tidak bisa
   membentuk URL. Tidak disentuh.
5. **Validasi IP di SP** (hanya huruf/angka/titik/tanda hubung) hanya dicek saat nilainya berubah,
   supaya data lama yang belum rapi tidak menghalangi simpan field lain.
6. **Hitungan banner** hanya memakai kamera dikelola yang sampai dibaca MediaMTX (kamera dengan
   status kunci salah / IP tidak valid punya penanda sendiri). Tidak dihitung kalau MediaMTX tidak
   terjangkau di tick itu.
7. **Route module `CCTV_KODE` = `cctv/kamera`**: semua module di menu butuh route, jadi menu
   "CCTV — kode kamera" membuka Master Kamera.

## Temuan / risiko yang perlu diputuskan Ivander

1. **Kunci enkripsi.** Isi `Cctv__CameraSecretKey` di server (32 byte acak base64; bisa dibuat
   dengan PowerShell `$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)`
   atau `CctvSecretProtector.GenerateKey()`). **Simpan salinannya di luar server**, karena kunci
   hilang = semua kode harus diisi ulang. Kunci diganti = semua kamera berkode jadi "kunci salah"
   (tidak disentuh, tetap jalan dari konfigurasi MediaMTX saat itu) sampai kode diisi ulang / diimpor ulang.
2. **Module ada di token JWT.** Setelah mencentang `CCTV_KODE`, owner harus **login ulang** supaya
   field kode dan tombol impor muncul.
3. **`cam8_85_h264` (uji 7).** `mtx_extra_json` `cam8_85` ikut menyimpan `runOnReady` ffmpeg, jadi
   ffmpeg jalan lagi setelah path ditambah. Tetapi path tujuan `cam8_85_h264` **bukan** kamera di
   `cctv.cameras` dan tidak dibuat oleh sinkron. Kalau di yml path itu punya entri sendiri (bukan lewat
   `all_others`), **jangan ikut dihapus** saat mengosongkan daftar kamera di uji 7.
4. **Isi `mtx_extra_json` tersimpan teks biasa.** Hanya `name` & `source` yang dibuang. Kalau ada path
   yang di yml menyimpan kredensial di field lain (mis. `runOnReady` berisi URL kamera dengan
   password, `readPass`), nilai itu ikut tersimpan apa adanya di DB. Cek hasil impor untuk `cam8_85`.
5. **Seret urutan di Live** mengirim ulang IP dari daftar yang dimuat saat halaman dibuka (pola lama,
   sama seperti nama/area). Kalau IP kamera diubah di tab lain lalu urutan diseret di Live yang belum
   di-refresh, IP lama akan tertulis lagi dan kamera di-PATCH ke IP lama. Kemungkinannya kecil;
   perbaikannya butuh mengubah alur seret urutan (di luar cakupan).
6. **Encoding kode di URL.** Source dibentuk dengan user/kode di-percent-encode. MediaMTX (Go `url.Parse`)
   men-decode userinfo, jadi kode berkarakter khusus seharusnya aman, tetapi belum diuji dengan kamera sungguhan.
7. **Kamera baru H.265**: belum ada path `_h264` otomatis (di luar cakupan). E4p `cam8_87` ternyata H.265.
   Ditangani manual 27 Nov 2026, disamakan dengan `cam8_85`: `runOnReady`/`runOnAvailable` ffmpeg →
   `cam8_87_h264` (di-PATCH langsung ke MediaMTX + disimpan di `mtx_extra_json` lewat
   `sql/cctv/update_cctv_cam8_87_h264.sql`, sudah dijalankan di TKA001), dan path `cam8_87_h264` (`record: no`) ditambah lewat API.
   Path `_h264` **bukan kamera** sehingga tidak dikelola sinkron: supaya tidak hilang saat MediaMTX restart,
   entrinya harus ada di `mediamtx.yml` (salin entri `cam8_85_h264`, atau satu entri regex `"~_h264$": record: no`
   untuk semua kamera H.265 berikutnya). Kalau kamera H.265 akan sering ditambah, sebaiknya dibuat prompt
   tersendiri untuk membuat `_h264` otomatis dari Master Kamera.
8. **Nama module berisi tanda pisah panjang (—).** Seed memakai `N'...'`. Kalau kolom `Modules.Name`
   bertipe varchar, karakter itu bisa tersimpan sebagai `?`.
