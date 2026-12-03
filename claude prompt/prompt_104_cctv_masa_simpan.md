> **DIGANTI (1 Des 2026, 17.15):** isi prompt ini sudah dicakup dan diputuskan ulang oleh **Prompt 103 Tambahan A**
> (masa simpan per kamera, kosong = bawaan server; statistik dari nama/ukuran/waktu file sekali per jam).
> Jangan dikerjakan; simpan hanya sebagai catatan (perkiraan data 1 Des 2026 di bagian "Latar belakang").

# Prompt 104 — CCTV: masa simpan rekaman (bawaan per lokasi + per kamera), perkiraan ruang, dan rekaman tersimpan per kamera

Lanjutan module CCTV (Prompt 91–103). Baca dulu kode yang sudah ada sebelum menulis apa pun:
`sql/cctv/create_schema_cctv.sql`, `sql/cctv/sp_91_cctv_camera.sql`, `sql/cctv/sp_103_cctv_storage.sql`,
`CctvQualitySyncService.cs` (`RencanaRecordPathAsync`, `PatchPathAsync`, arsip), `CctvRecordPath.cs`
(`ParseDuration`, `ExpiresAt`), `CctvStorageService.cs`, `CctvMediaMtxClient.cs`, `Pages/Cctv/Lokasi.razor`,
`Kamera.razor`, `Shared/CctvStorageField.razor`, dan laporan
`claude prompt/report/103-cctv-lokasi-rekaman-report.md`. Ikuti pola, penamaan, dan cara otorisasi
yang sudah dipakai di sana (Prompt 103 sudah di-deploy ke TKA001 1 Des 2026).

## Tujuan

Owner mengatur **lama rekaman disimpan** dari Terakarsa, bukan dari `mediamtx.yml`: nilai bawaan per
lokasi rekaman, dan boleh diganti per kamera. Terakarsa mengirim `recordDeleteAfter` ke MediaMTX lewat
API; MediaMTX sendiri yang menghapus rekaman yang lewat masa simpan. Halaman Lokasi rekaman
menampilkan perkiraan ruang yang dibutuhkan supaya owner bisa menyesuaikan.

## Keputusan owner (1 Des 2026)

| Hal | Keputusan |
|---|---|
| Tingkat pengaturan | **Bawaan per lokasi + boleh diganti per kamera.** Kamera tanpa nilai sendiri ikut lokasinya. |
| Nilai bawaan | **30 hari**, bisa diganti kapan saja dari aplikasi. |
| Siapa boleh mengatur | Owner saja — module `CCTV_KODE` (sama dengan lokasi rekaman, Prompt 103). |
| Keterangan per kamera | Di Master Kamera tampil **berapa MB rekaman tersimpan sekarang** dan **berapa hari yang tercatat**. |
| Ukuran rekaman | API **boleh membaca ukuran folder rekaman** (nama & ukuran file saja, bukan isi) untuk keterangan ini. Pelonggaran aturan 7 `create_schema_cctv.sql`. |

## Latar belakang teknis

- Sekarang (dibaca 1 Des 2026 dari `GET /v3/config/pathdefaults/get` TKA001): `recordDeleteAfter = 18h`,
  `recordSegmentDuration = 10m`, `recordFormat = fmp4`, `recordPath = D:/rekaman/%path/...`. Semua
  kamera ikut nilai ini.
- `recordDeleteAfter` adalah setting **per path** MediaMTX, jadi bisa berbeda per kamera. Pembersih
  MediaMTX v1.21.4 (`internal/recordcleaner/cleaner.go`): memproses semua path yang punya segmen; timer =
  setengah `recordDeleteAfter` terkecil, maksimal 30 menit, dihitung sejak MediaMTX start.
- **Perkiraan data per kamera** (diukur 1 Des 2026 dari `bytesReceived` / waktu sejak `readyTime` di
  `GET /v3/paths/list`, ±3,5 jam siang hari): total 29 kamera ≈ **110 GB/hari**, 30 hari ≈ **3,2 TB**.
  Terbesar `cam8_76` ±9,7 GB/hari, `cam8_79` ±9,4, `cam8_75` ±8,2, `cam8_47` ±8,1 (kemungkinan kualitas
  Main); terkecil `cam8_78` ±1 GB/hari. G: (2,72 TB) + E: (931 GB) muat 30 hari untuk semua kamera **nyaris
  tanpa sisa**. D: (SSD 97,6 GB) dengan 18 jam sudah terisi ±84 GB.
- **Belum diketahui** apakah `PATCH {"recordDeleteAfter": ...}` membuat path dimuat ulang (kamera putus
  beberapa detik) atau diterapkan tanpa memutus. Lihat butir 2.

## Yang dikerjakan

### 1. SQL (file manual-run di `sql/cctv/`, tidak dieksekusi otomatis)

`alter_104_cctv_retention.sql`, idempotent:

- `cctv.storages.retention_days` int NOT NULL default **30**, CHECK 1–365. Baris lokasi yang sudah ada ikut
  terisi 30.
- `cctv.cameras.retention_days` int NULL, CHECK 1–365. **NULL = ikut lokasinya.**
- Catat jejak ganti (`retention_updated_at/by`) di kedua tabel, pola `record_quality_updated_*` Prompt 97.

SP: `SIS_Storage_Manage` / `SIS_Storage_List` membawa `RetentionDays`. `SIS_Camera_Manage` UPDATE
membawa `@RetentionDays` (pola `@StorageId`: NULL = tidak diubah, **0 = ikut lokasi**, 1–365 = nilai kamera)
dan aksi baru `SET_RETENTION` (banyak kamera, `@CameraIds` JSON). `SIS_Camera_List` / `Get` /
`SyncList` membawa `RetentionDays` kamera dan masa simpan yang berlaku (`EffectiveRetentionDays` =
nilai kamera ?? nilai lokasi; NULL untuk kamera bawaan server). Perbarui `create_schema_cctv.sql`.

### 2. Pembuktian dulu di MediaMTX dev (sebelum menulis butir 3)

Pakai MediaMTX v1.21.4 lokal (cara Prompt 103: config uji sendiri, path uji `tes_cam`, ffmpeg `testsrc`,
bukan kamera pabrik, TKA001 tidak disentuh). Buktikan dan catat di laporan:

1. `PATCH {"recordDeleteAfter":"720h"}` pada path yang sedang menerima video: apakah publisher/reader
   putus (lihat log MediaMTX dan `readyTime` di `/v3/paths/list`)?
2. Sama untuk `PATCH` gabungan `recordPath` + `recordDeleteAfter`.
3. Setelah `recordDeleteAfter` dipendekkan, file lama terhapus pada run pembersih berikutnya.

Kalau `PATCH recordDeleteAfter` memutus kamera, ganti masa simpan tetap boleh, tetapi konfirmasi di UI
wajib menyebut "kamera putus beberapa detik" (sama dengan pindah lokasi). Kalau tidak memutus, teks itu
tidak dipakai untuk ganti masa simpan saja.

### 3. Sinkron `recordDeleteAfter` (kembangkan loop yang ada, jangan buat loop kedua)

- Kamera **dengan lokasi**: `recordDeleteAfter` yang diinginkan = `<EffectiveRetentionDays>d` (format
  yang diterima MediaMTX, mis. `30d`; bandingkan sebagai durasi dengan `CctvRecordPath.ParseDuration`,
  bukan teks — `720h0m0s` = `30d` = sama, jangan PATCH).
- Kamera **bawaan server** (`storage_id` NULL): `recordDeleteAfter` **tidak disentuh** (ikut
  `mediamtx.yml`, sekarang 18 jam), kecuali kasus "kembali ke bawaan" Prompt 103 (recordPath dikembalikan
  → `recordDeleteAfter` juga dikembalikan ke nilai `mtx_extra_json` / `pathdefaults`). Alasan: D: hanya
  97,6 GB; 30 hari di D: memenuhi disk dalam sehari dan rekaman berhenti.
- Digabung dalam `PATCH` yang sama dengan `source` / `recordPath` kalau beberapa field berubah. Body `add`
  ikut membawa nilai ini. Jangan PATCH kalau sama.
- `Cctv:PathSyncEnabled = false` juga mematikan butir ini. Deploy prompt ini tidak boleh mengirim PATCH
  ke kamera bawaan server.
- **Arsip (Prompt 103) tidak ikut berubah**: path arsip tetap memakai `recordDeleteAfter` saat dipindah,
  `expires_at` tidak dihitung ulang.

### 4. Perkiraan ruang

- API membaca laju data per kamera dari `GET /v3/paths/list` (`bytesReceived` dan `readyTime`, path
  kamera saja; `_h264`, mosaik, arsip, `tes_*` tidak dihitung). **Tidak membaca file / folder rekaman.**
- Supaya tidak tergantung jam pengukuran, simpan rata-rata bergerak per kamera di memori API (sampel tiap
  tick sinkron, selisih `bytesReceived` / selisih waktu; reset kalau `readyTime` berubah). Perkiraan
  "belum cukup data" sampai minimal 1 jam sampel. Tidak ke DB.
- Per lokasi tampilkan: **MB/hari** total kamera di lokasi itu, **ruang yang dibutuhkan** = Σ (MB/hari ×
  masa simpan kamera) untuk kamera di lokasi itu, dibanding **kapasitas** drive. Ruang yang sudah terpakai
  file lain di drive itu tetap dihitung dari sisa ruang (Prompt 103).
- Peringatan (pola banner Prompt 103, halaman Lokasi rekaman + CCTV Live): kebutuhan > 90% kapasitas
  drive lokasi itu. Hanya peringatan — tidak ada pengurangan masa simpan otomatis.

### 4b. Rekaman tersimpan per kamera (MB & hari tercatat)

- **Hari tercatat**: dari playback MediaMTX `GET :9996/list?path=...` (tanpa start/end) untuk path kamera
  **dan** path arsip aktifnya (pola `CctvPlaybackController.RekamanSemuaAsync`). Tampilkan rekaman paling
  lama, lama tercatat (`N hari M jam`), dan total jam rekaman sebenarnya (jumlah durasi segmen — beda dengan
  rentang kalau kamera sempat offline). Tidak membaca disk.
- **MB tersimpan**: jumlah ukuran file di folder kamera (`<root>\<path>` dari `recordPath` yang berlaku)
  ditambah folder arsip aktifnya. Hanya `FileInfo.Length` lewat enumerasi folder — **tidak membuka, membaca
  isi, menyalin, memindah, atau menghapus file**. Taruh di `CctvArchiveFolders` (satu-satunya tempat API
  menyentuh folder), dan perbarui aturan 7 di kepala `create_schema_cctv.sql`.
- Dihitung di **background** (bukan saat halaman dibuka): satu kamera per giliran, seluruh kamera paling
  sering tiap 15 menit, hasil di memori API dengan waktu hitung. Folder tidak terjangkau → "tidak
  terbaca", bukan error. ±4.300 file per kamera untuk 30 hari (segmen 10 menit) — ukur lama enumerasi di
  TKA001 dan catat di laporan.
- `Cctv:PathSyncEnabled = false` (dev, bukan mesin server rekaman): ukuran tidak dihitung ("tidak dibaca");
  hari tercatat tetap tampil (hanya membaca playback).
- Total per lokasi di halaman Lokasi rekaman = jumlah MB kamera + arsip di lokasi itu, dibanding sisa ruang.

Kalau owner menolak pelonggaran membaca ukuran folder: MB tersimpan diganti **perkiraan** = laju data
(butir 4) × total jam rekaman (dari playback), dengan label "perkiraan".

### 5. UI

Ikuti komponen dan gaya halaman CCTV yang ada; jangan menambah library UI. Teks Indonesia.

**Lokasi rekaman** (`Lokasi.razor`):
- Form lokasi: field "Masa simpan bawaan" (hari, 1–365, isi awal 30).
- Kolom tabel: masa simpan bawaan, MB/hari, perkiraan kebutuhan vs kapasitas (batang, pola sisa ruang).
- Tabel baru "Perkiraan per kamera": kamera, lokasi, kualitas (Sub/Main), MB/jam, MB/hari, masa simpan yang
  berlaku (tandai "ikut lokasi" / "khusus"), perkiraan GB. Bisa diurut dari yang terbesar.

**Master Kamera** (`Kamera.razor`, `CctvCameraEditModal.razor`, `CctvStorageField.razor` atau komponen
baru):
- Field "Masa simpan": pilihan "Ikut lokasi (N hari)" atau angka hari. Hanya `CCTV_KODE`; user lain melihat
  nilainya saja. Kamera bawaan server: field nonaktif, teks "ikut server rekaman (18 jam)" — angka diambil
  dari `pathdefaults`, jangan ditulis mati.
- Kolom "Masa simpan" di daftar kamera.
- **Kolom "Rekaman"** (semua user module `CCTV`, hanya angka — tanpa folder/path): mis.
  `12.345 MB · 17 hari 4 jam` dengan tooltip "paling lama 14/11/2026 08:10 · dihitung 16:40". Kamera yang
  masa simpannya belum terpenuhi (mis. baru pindah) tetap menampilkan hari yang tercatat apa adanya.
  Di form Ubah kamera tampil keterangan yang sama, plus laju data (MB/hari) dari butir 4.
- Ubah banyak sekaligus: di bar "Pindahkan lokasi rekaman" yang sudah ada, tambah aksi "Atur masa simpan"
  (angka hari atau "ikut lokasi").
- **Konfirmasi sebelum menyimpan masa simpan yang lebih pendek**: "Rekaman lebih lama dari N hari akan
  dihapus server dalam ±30 menit dan tidak bisa dikembalikan." Masa simpan lebih panjang: tampilkan
  perkiraan tambahan ruang dan sisa ruang lokasi.

Validasi di API (bukan hanya UI): perubahan masa simpan dari user tanpa `CCTV_KODE` ditolak 403; nilai di
luar 1–365 ditolak 400.

## Batasan keras (tidak boleh dilanggar)

- Jangan mengedit, menulis, atau membaca `mediamtx.yml`. Jangan mengubah `pathdefaults` (lewat API pun).
- Kamera bawaan server berjalan persis seperti sebelum prompt ini (masa simpan tidak disentuh).
- API tetap tidak boleh membuka / membaca isi, menyalin, memindahkan, atau menghapus file rekaman.
  Satu-satunya tambahan: membaca **nama & ukuran** file di folder kamera / arsip untuk butir 4b.
  Penghapusan rekaman tetap tugas MediaMTX. Perkiraan laju data hanya dari statistik `/v3/paths/list`.
- Path / folder rekaman tidak pernah dikirim ke browser untuk user tanpa `CCTV_KODE` (kolom Rekaman hanya angka).
- Jangan PATCH kalau tidak ada yang berbeda.
- Tidak ada pengurangan masa simpan atau pindah lokasi otomatis.
- Jangan mengubah `recordSegmentDuration`, `recordFormat`, kualitas rekaman, live view, token stream, TV,
  fisheye, atau arsip Prompt 103, selain yang disebut di atas.
- Jangan mengubah schema selain `cctv`, dan jangan mengubah SP di luar module CCTV.

## Tidak termasuk prompt ini

- Rekam ya/tidak per kamera, jadwal rekam, rekam hanya saat ada gerakan.
- Masa simpan untuk kamera bawaan server (D:).
- Mengubah masa simpan arsip yang sudah ada.
- Notifikasi keluar (email/WhatsApp).

## Uji terima

1. **Deploy tanpa mengatur apa pun:** tidak ada PATCH ke kamera bawaan server (cek `readyTime` di
   `/v3/paths/list` tidak berubah). Lokasi yang sudah ada terisi masa simpan 30 hari.
2. **Kamera berlokasi** (setelah Prompt 103 uji 3): `recordDeleteAfter` path-nya jadi 30 hari; pastikan
   lewat `GET /v3/config/paths/get` **tanpa** mencetak `source` (kredensial) ke log/laporan.
3. **Ganti masa simpan lokasi** 30 → 14: semua kamera "ikut lokasi" di sana ikut 14; kamera "khusus"
   tidak berubah.
4. **Ganti per kamera** + **ubah banyak sekaligus**: hanya kamera itu yang berubah.
5. **Dipendekkan:** konfirmasi muncul; rekaman lebih lama dari batas baru terhapus MediaMTX ≤ 30 menit
   (uji di kamera uji, bukan kamera produksi penting).
6. **Restart MediaMTX:** ≤ 60 detik nilai masa simpan kembali seperti di DB.
7. **Perkiraan ruang:** angka MB/hari per kamera wajar (bandingkan dengan tabel di "Latar belakang");
   peringatan muncul kalau kebutuhan > 90% kapasitas (uji dengan lokasi uji kecil).
8. **Hak akses:** user tanpa `CCTV_KODE` tidak bisa mengubah; API 403.
8b. **Rekaman tersimpan:** kolom Rekaman tiap kamera menampilkan MB dan hari tercatat. Cocokkan satu
    kamera dengan Properties folder `D:\rekaman\<path>` di server (selisih < 1%) dan dengan "Rekaman paling
    lama" di Playback. Kamera yang baru dipindah lokasi: MB & hari ikut menghitung arsipnya.
9. **Unit test:** pembanding durasi (`30d` = `720h0m0s`), masa simpan yang berlaku (kamera ?? lokasi;
   bawaan server = tidak disentuh), perhitungan rata-rata laju data (reset saat `readyTime` berubah, data
   kurang dari 1 jam = belum cukup), perkiraan kebutuhan vs kapasitas, penjumlah ukuran folder (folder
   tidak ada / tidak terbaca tidak melempar, subfolder ikut), dan lama tercatat dari daftar rentang
   playback (kamera + arsip digabung, ada celah offline).

## Urutan deploy

1. Jalankan `sql/cctv/alter_104_cctv_retention.sql` dan SP yang berubah, manual.
2. Deploy API dan Client.
3. Uji 1, lalu uji 2–5 dengan **satu kamera uji dulu**. Lalu uji 6–8.

## Laporan

Buat `claude prompt/report/104-cctv-masa-simpan-report.md` berisi:

- Ringkasan yang dikerjakan dan file yang berubah (termasuk nama script SQL).
- Hasil pembuktian butir 2 (PATCH `recordDeleteAfter` memutus kamera atau tidak).
- Endpoint MediaMTX yang dipakai dan bentuk body.
- Hasil tiap butir uji terima (lulus / gagal / belum diuji, dengan alasan).
- Perkiraan ruang terbaru per lokasi setelah kamera dibagi ke G: dan E:.
- Hal yang menyimpang dari prompt dan alasannya.
- Temuan atau risiko yang perlu diputuskan Ivander.

Perbarui juga `claude prompt/cctv prompt 91-95/module-cctv-keputusan-desain.md` dengan tabel
"Keputusan owner" di atas, bertanggal.
