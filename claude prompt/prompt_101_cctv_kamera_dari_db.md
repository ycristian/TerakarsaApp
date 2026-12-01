# Prompt 101 — CCTV: daftar kamera MediaMTX diambil dari database (tanpa `mediamtx.yml`)

Lanjutan module CCTV (Prompt 91–100). Baca dulu kode yang sudah ada sebelum menulis apa pun:
`sql/cctv/create_schema_cctv.sql`, `sql/cctv/sp_91_cctv_camera.sql`, `CctvMediaMtxClient`,
`CctvQualitySyncService.cs` (Prompt 97), `CctvMosaicService` (Prompt 100, sudah memakai
`config/paths/add` dan `delete`), `CctvCameraService`, `CctvCameraController`,
`Pages/Cctv/Kamera.razor`, `CctvCameraEditModal.razor`, dan laporan
`claude prompt/report/97-cctv-kualitas-rekaman-report.md`. Ikuti pola, penamaan, dan cara
otorisasi yang sudah dipakai di sana.

## Tujuan

Menambah, mengubah, dan menghapus kamera cukup dari Master Kamera. Terakarsa yang mendaftarkan
path kamera ke MediaMTX lewat API (`add` / `patch` / `delete`). Daftar kamera di `mediamtx.yml`
tidak diperlukan lagi; file itu tinggal berisi setting umum.

## Keputusan owner (27 Nov 2026)

| Hal | Keputusan |
|---|---|
| Kode verifikasi kamera (password RTSP) | Disimpan di database, **terenkripsi**. Ini mengubah aturan lama "kredensial kamera tidak disimpan di Terakarsa". |
| Data awal 27 kamera | **Impor otomatis** dari konfigurasi MediaMTX yang sedang jalan. Tidak diketik ulang. |
| Siapa boleh mengisi/mengganti kode | **Owner saja**, lewat module baru terpisah dari module `CCTV`. |
| Kode setelah disimpan | Tidak pernah ditampilkan lagi (write-only). |

## Latar belakang teknis

- MediaMTX v1.21 satu mesin dengan API TMOS, API kontrol `http://127.0.0.1:9997`.
- Source kamera: `rtsp://USER:KODE@IP:PORT/Streaming/Channels/<channel><01|02>/`
  (`01` = main, `02` = sub). Aturan tukar kualitas Prompt 97 tetap berlaku.
- Path yang ditambah/diubah lewat API hanya ada di memori MediaMTX. Setelah MediaMTX restart
  **atau** `mediamtx.yml` disimpan ulang (MediaMTX memuat ulang file), path dari API hilang.
  Database adalah sumber kebenaran; sinkron berkala yang memulihkannya.
- **IP di kolom `ip_address` belum tentu IP yang benar.** 14 kamera yang dulu dipegang NVR
  tetap memakai IP `192.168.10.x` walaupun nama path-nya `cam8_xx` (mis. `cam8_78` ada di
  `192.168.10.107`). IP yang benar adalah yang ada di source MediaMTX sekarang.
- Beberapa path punya setting tambahan di `mediamtx.yml` selain `source`
  (contoh: `cam8_85` punya `runOnReady` ffmpeg untuk path `cam8_85_h264`). Setting ini tidak
  boleh hilang saat kamera pindah ke database.

## Yang dikerjakan

### 1. SQL (file manual-run di `sql/cctv/`, tidak dieksekusi otomatis)

`alter_101_cctv_camera_source.sql`, idempotent. Tambah ke `cctv.cameras`:

- `rtsp_port` int NOT NULL default 554.
- `rtsp_user` nvarchar NULL (default pemakaian `admin`).
- `rtsp_channel` int NOT NULL default 1.
- `rtsp_secret` varbinary NULL — kode verifikasi **terenkripsi** (lihat butir 2).
- `rtsp_secret_updated_at`, `rtsp_secret_updated_by` — nullable.
- `mtx_extra_json` nvarchar(max) NULL — setting path selain `source` (hasil impor, butir 4).

`ip_address` yang sudah ada sekarang dipakai untuk membentuk source (bukan inventaris saja);
perbarui komentar kolomnya.

Perbarui `create_schema_cctv.sql` (canonical): kolom baru, dan **aturan nomor 4** di kepala file
diganti menjadi: kode verifikasi hanya boleh disimpan terenkripsi di `rtsp_secret`; tidak boleh
ada kolom kode dalam bentuk teks biasa.

Sesuaikan SP baca/simpan kamera yang ada (`SIS_Camera_Manage`, `SIS_Camera_List`,
`SIS_Camera_Get`). SP baca untuk UI **tidak boleh** mengembalikan `rtsp_secret`; cukup
`HasRtspSecret` (bit). Buat satu SP baca terpisah khusus sinkron yang mengembalikan data
lengkap termasuk `rtsp_secret`.

Module baru (ikuti pola `seed_91_cctv_module.sql`): kode `CCTV_KODE`, nama "CCTV — kode kamera".
Tidak diberikan otomatis ke siapa pun; owner mencentang sendiri di kelola user.

### 2. Enkripsi kode verifikasi

- AES-GCM, kunci 32 byte dari konfigurasi `Cctv:CameraSecretKey` (base64). Nonce acak per
  nilai; simpan nonce + tag + ciphertext dalam satu kolom `rtsp_secret`.
- Kunci diisi di server dengan cara yang sama seperti `Cctv:StreamTokenSecret`
  (appsettings server / env var); dev lewat user-secrets. Kosong di repo.
- **Jangan** memakai ASP.NET Data Protection bawaan: kuncinya bisa hilang saat app pool/profil
  IIS berganti, dan semua kode jadi tidak terbaca.
- Kunci kosong atau salah: API **tetap start**. Kamera yang punya `rtsp_secret` diberi status
  "kunci enkripsi belum diisi/salah" dan **tidak disentuh** di MediaMTX (tidak add, tidak patch,
  tidak delete). Satu Warning di log, tidak berulang.
- Buat class kecil tersendiri untuk enkripsi/dekripsi supaya bisa di-unit-test.

### 3. Sinkron path (kembangkan `CctvQualitySync`, jangan buat loop kedua)

Sinkron kualitas Prompt 97 diperluas menjadi sinkron path penuh. Tetap satu hosted service,
satu kunci (`SemaphoreSlim`), interval `Cctv:QualitySyncSeconds`.

Kamera disebut **dikelola** kalau punya `ip_address` dan `rtsp_secret`.

Tiap tick, untuk tiap kamera hidup (`deleted_at IS NULL`):

- **Dikelola:** bentuk source yang diinginkan dari DB
  (`rtsp://user:kode@ip:port/Streaming/Channels/<channel><01|02>/`, user & kode di-URL-encode).
  - Path belum ada di konfigurasi MediaMTX → `POST /v3/config/paths/add/{path}` dengan body
    `mtx_extra_json` (kalau ada) + `source`.
  - Path sudah ada → bandingkan **per komponen** (user, kode, host, port, channel, kualitas),
    bukan perbandingan teks. Beda → `PATCH` source. Sama → **jangan PATCH** (PATCH memutus
    kamera beberapa detik).
- **Tidak dikelola** (kode belum diisi): perilaku Prompt 97 apa adanya (tukar kualitas pada
  source yang ada). Tidak ada add/delete.

Kamera yang dihapus (soft delete): hapus path-nya dari MediaMTX
(`DELETE /v3/config/paths/delete/{path}`) hanya kalau path itu **pernah dikelola** (punya
`rtsp_secret`) dan tidak ada kamera hidup lain yang memakai `mtx_path` yang sama. Coba langsung
saat hapus, dan ulangi di tick berikutnya kalau gagal. File rekaman di disk tidak dihapus.

Saat simpan di form (tambah/ubah): simpan ke DB dulu, lalu langsung coba terapkan; gagal tidak
menggagalkan simpan (sama seperti Prompt 97).

Status per kamera (di memori, lewat endpoint baca kamera), tambahan dari yang sudah ada:
"kode belum diisi" (tidak dikelola dan path tidak ada di MediaMTX), "kunci enkripsi belum
diisi/salah", dan peringatan jumlah: kalau jumlah kamera dikelola ≠ jumlah path-nya yang ada di
MediaMTX setelah satu tick penuh, tampilkan banner di Master Kamera.

Tambah `Cctv:PathSyncEnabled` (default `true`). `false` = hosted service tidak menyentuh
MediaMTX sama sekali (untuk API dev yang memakai DB produksi; lihat temuan 1 laporan 97).
Set `false` di `appsettings.Development.json`.

### 4. Impor dari MediaMTX (sekali pakai, boleh diulang)

Tombol "Impor kode dari server rekaman" di Master Kamera, hanya untuk pemilik module `CCTV_KODE`.

Untuk tiap kamera hidup yang **belum** punya `rtsp_secret`:

1. `GET /v3/config/paths/get/{mtx_path}`.
2. Urai `source`: user, kode, host, port, channel, kualitas. Pola tidak cocok → lewati.
3. Simpan: `ip_address` = host dari source (**timpa** nilai lama kalau berbeda),
   `rtsp_port`, `rtsp_user`, `rtsp_channel`, `rtsp_secret` (terenkripsi).
   `record_quality` di DB **tidak diubah**.
4. `mtx_extra_json`: ambil `GET /v3/config/pathdefaults/get`, bandingkan dengan konfigurasi
   path; simpan hanya field yang nilainya berbeda dari default, **kecuali** `name` dan `source`.
   Tidak ada bedanya → NULL.

Hasil impor ditampilkan sebagai ringkasan: berapa berhasil, berapa dilewati beserta alasannya
(path tidak ada / pola tidak didukung / sudah punya kode), dan daftar kamera yang `ip_address`-nya
berubah (IP lama → IP baru). Ringkasan **tidak** memuat user maupun kode.

Kamera yang sudah punya kode tidak ditimpa oleh impor.

### 5. UI

**Form kamera** (`/cctv/kamera` dan popup Ubah kamera di Live, pakai satu komponen bersama
seperti `CctvQualityField`):

- IP kamera, Port (default 554), Channel (default 1) — untuk semua yang boleh edit kamera.
- User RTSP (default `admin`) dan **Kode verifikasi** — hanya tampil untuk pemilik module
  `CCTV_KODE`. Field kode selalu kosong saat form dibuka; placeholder "tersimpan — isi untuk
  mengganti" kalau sudah ada, "belum diisi" kalau belum. Kosong saat simpan = tidak diubah.
- Teks bantu di bawahnya: "Sebelum menambah kamera: kamera sudah online di aplikasi EZVIZ,
  RTSP sudah dinyalakan, dan kamera sudah di-bypass + diberi IP tetap di MikroTik."
- User tanpa module `CCTV_KODE` tetap bisa mengubah field lain; kode yang tersimpan tidak ikut
  berubah.

**Daftar Master Kamera:** penanda kecil per baris untuk "kode belum diisi" dan status sinkron
baru. Banner jumlah tidak cocok (butir 3).

Validasi di API (bukan hanya UI): request yang membawa kode/user RTSP dari user tanpa module
`CCTV_KODE` ditolak 403.

Ikuti komponen dan gaya halaman CCTV yang ada; jangan menambah library UI.

## Batasan keras (tidak boleh dilanggar)

- **Jangan mengedit, menulis, atau membaca `mediamtx.yml`.** Semua lewat API MediaMTX.
- Kode verifikasi dan URL source **tidak boleh**: dikirim ke browser, masuk DTO/response apa
  pun, ditulis ke log (samarkan dengan `MaskCredentials`), atau disimpan selain di
  `rtsp_secret` terenkripsi. Objek yang memegangnya meng-override `ToString()` seperti Prompt 97.
- Kunci enkripsi tidak boleh ada di repo, di database, atau di log.
- Jangan menyentuh path MediaMTX yang tidak terdaftar di `cctv.cameras`: path mosaik
  (Prompt 100), `*_h264`, `tes_*`, dan lain-lain.
- Jangan `PATCH` kalau tidak ada yang berbeda.
- Kamera yang belum punya kode harus tetap berjalan persis seperti sebelum prompt ini
  (source dari `mediamtx.yml`, kualitas lewat Prompt 97). Deploy prompt ini **tidak boleh**
  memutus kamera mana pun.
- Jangan mengubah nama path, live view, token stream, playback, TV (Prompt 98–100), selain
  yang disebut di atas.
- Jangan mengubah schema selain `cctv`, dan jangan mengubah SP di luar module CCTV
  (kecuali seed module `CCTV_KODE` mengikuti pola yang ada).

## Tidak termasuk prompt ini

- Membuat path `<kamera>_h264` otomatis untuk kamera baru yang H.265. Kalau kamera baru
  ternyata H.265, catat di laporan.
- Pengaturan rekam ya/tidak, retensi, dan segmen per kamera (tetap dari setting umum).
- Integrasi MikroTik (bypass + IP tetap otomatis).
- Menyalakan RTSP di kamera (tetap lewat aplikasi EZVIZ).

## Uji terima

1. **Deploy tanpa impor:** semua kamera tetap online, tidak ada `PATCH`/`add`/`delete` di log.
2. **Impor:** klik impor sebagai owner. Ringkasan muncul; semua kamera berpola didukung jadi
   "dikelola". Setelah impor **tidak ada** kamera yang terputus (source hasil bentukan sama
   per komponen dengan yang ada, jadi tanpa PATCH). `cam8_78` tercatat IP `192.168.10.x`,
   bukan `192.168.8.78`.
3. **Restart MediaMTX dengan yml masih berisi kamera:** tidak ada PATCH selain kamera Main.
4. **Kamera baru:** tambah kamera E4p (serial `BF7686875`) dari Master Kamera dengan IP dan
   kode verifikasinya, **tanpa** menyentuh `mediamtx.yml`. Dalam ≤ 60 detik path muncul di
   `GET /v3/paths/list` dan live view tampil (atau dicatat kalau H.265).
5. **Ubah IP** kamera uji ke IP salah → status offline; kembalikan → online lagi ≤ 60 detik.
6. **Hapus** kamera uji → path hilang dari `GET /v3/config/paths/list`; folder rekaman tetap ada.
7. **yml dikosongkan** (dikerjakan Ivander pada salinan cadangan dulu): hapus semua kamera dari
   `mediamtx.yml`, restart MediaMTX. Dalam ≤ 60 detik semua kamera dikelola kembali `ready`,
   termasuk `cam8_85` beserta `cam8_85_h264`.
8. **Hak akses:** user dengan module `CCTV` tanpa `CCTV_KODE` tidak melihat field user/kode;
   request API yang membawa kode dari user itu ditolak 403.
9. **Kunci enkripsi dikosongkan** lalu API restart: API tetap jalan, kamera tidak disentuh,
   status "kunci enkripsi belum diisi/salah".
10. **Log dan response:** tidak ada user/kode RTSP di log aplikasi maupun di response
    `GET api/cctv/cameras*` dan response impor.
11. **Unit test:** enkripsi-dekripsi bolak-balik; ciphertext rusak/kunci salah → gagal dengan
    rapi; pembentuk source (kode berkarakter khusus, channel dua digit, Sub/Main);
    pembanding per komponen (sama walau beda garis miring penutup; beda kalau IP/kode/kualitas
    beda); pemilih `mtx_extra_json` (buang `name`/`source`, hanya yang beda dari default).

## Urutan deploy

1. Jalankan `sql/cctv/alter_101_cctv_camera_source.sql` dan SP yang berubah, manual.
2. Isi `Cctv:CameraSecretKey` di server (32 byte acak, base64). **Simpan salinan kunci di
   tempat aman di luar server** — kalau kunci hilang, semua kode harus diisi ulang.
3. Deploy API dan Client.
4. Centang module `CCTV_KODE` untuk akun owner.
5. Uji 1, lalu impor (uji 2), lalu uji 3–6 dan 8–10.
6. (Ivander) cadangkan `mediamtx.yml`, kosongkan daftar kameranya, jalankan uji 7.

## Laporan

Buat `claude prompt/report/101-cctv-kamera-dari-db-report.md` berisi:

- Ringkasan yang dikerjakan dan file yang berubah (termasuk nama script SQL).
- Endpoint MediaMTX yang dipakai dan bentuk body `add`, serta bedanya dari prompt ini kalau ada.
- Hasil tiap butir uji terima (lulus / gagal / belum diuji, dengan alasan).
- Hal yang menyimpang dari prompt dan alasannya.
- Temuan atau risiko yang perlu diputuskan Ivander.

Perbarui juga `claude prompt/cctv prompt 91-95/module-cctv-keputusan-desain.md`: keputusan
teknis nomor 9 diganti sesuai tabel "Keputusan owner" di atas, dengan tanggal.
