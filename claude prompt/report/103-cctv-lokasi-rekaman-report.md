# Laporan Prompt 103 — CCTV: lokasi rekaman per kamera + sisa ruang & kesehatan disk

## Ringkasan

Owner sekarang bisa membuat **lokasi rekaman** (mis. "HDD 3 TB" = `G:\rekaman`) di tab baru
**Lokasi rekaman**, lalu memilih kamera mana merekam ke mana dari **Master Kamera**: satu per satu
lewat form, atau beberapa sekaligus lewat centang → "Pindahkan lokasi rekaman". Terakarsa mengirim
`recordPath` ke MediaMTX lewat API. `mediamtx.yml` tidak dibaca dan tidak ditulis.

- **Kamera "Bawaan server"** (`storage_id` NULL, kondisi semua kamera sesudah deploy) berjalan persis
  seperti sebelumnya. Selama tabel `cctv.storages` masih kosong, sinkron tidak menambah satu panggilan
  pun ke MediaMTX dan tidak mengirim `PATCH`.
- **Kamera berlokasi**: `recordPath` yang diinginkan = `<root lokasi>\%path\<pola nama file dari
  pathdefaults>`. Tiap tick (loop & kunci yang sama dengan Prompt 97/101), `recordPath` yang berlaku
  dibaca dari respons `GET config/paths/get` yang sudah ada, lalu dibandingkan (beda huruf besar-kecil
  dan garis miring diabaikan). `PATCH` dikirim hanya kalau berbeda, dan digabung dengan `source`
  dalam satu `PATCH` kalau keduanya berubah, supaya kamera hanya putus sekali. Untuk path yang belum ada,
  `recordPath` ikut di body `add` dan mengalahkan `mtx_extra_json`.
- **Rekaman lama (arsip)**: setelah `PATCH` berhasil, folder lama yang berisi rekaman diganti nama
  `<root lama>\<path>_arsip<N>`, dicatat di `cctv.camera_archives`, lalu didaftarkan ke MediaMTX
  sebagai path arsip (tanpa `source`, `record: false`, `recordPath` = pola lama). Playback
  menggabungkan path kamera dengan path arsipnya, dan MediaMTX sendiri yang menghapus file saat masa
  simpan habis.
- **Sisa ruang** dibaca API langsung dari drive. **Kesehatan disk** dibaca dari file JSON yang ditulis
  `tools/cctv/disk-health.ps1` (Task Scheduler, SYSTEM).
- **Peringatan** (lokasi tidak terjangkau, sisa < 10%, disk "Perlu dicek"/"Bermasalah") muncul di
  halaman Lokasi rekaman dan sebagai banner di CCTV Live.
- **Hak akses**: halaman, dropdown lokasi, dan semua perubahan lokasi hanya untuk `CCTV_KODE`. API
  menolak dengan 403 (request kamera yang membawa `StorageId`, semua endpoint `api/cctv/storages`
  kecuali `alerts`, dan `PUT api/cctv/cameras/storage`).

## File dibuat / diubah

**SQL (jalankan manual, urut):**
1. `sql/cctv/alter_103_cctv_storage.sql` — **baru**. Tabel `cctv.storages` (`root_path` unik di antara
   baris hidup, CHECK path `X:\...` tanpa `%`), kolom `cctv.cameras.storage_id` (FK, NULL = bawaan
   server), tabel `cctv.camera_archives` (status `MENUNGGU | AKTIF | KEDALUWARSA | SELESAI | BATAL |
   TIDAK_DIDUKUNG`). Idempotent.
2. `sql/cctv/sp_91_cctv_camera.sql` — diubah. `SIS_Camera_Manage`: `@StorageId` di CREATE/UPDATE
   (NULL = tidak diubah, 0 = bawaan, >0 = lokasi) dan aksi baru `SET_STORAGE` (`@CameraIds` JSON).
   `SIS_Camera_List`/`Get` membawa `StorageId` + `StorageName`. `SIS_Camera_SyncList` membawa
   `StorageId` + `StorageRoot`, ditambah result set 3 (semua lokasi, termasuk yang sudah dihapus).
3. `sql/cctv/sp_103_cctv_storage.sql` — **baru**. `SIS_Storage_Manage` (ADD/UPDATE/DELETE),
   `SIS_Storage_List`, `SIS_CameraArchive_Manage` (CREATE/SET_STATUS), `SIS_CameraArchive_List`.
- `sql/cctv/create_schema_cctv.sql` — canonical: `cctv.storages` (dibuat sebelum `cctv.cameras` karena FK),
  kolom `storage_id`, `cctv.camera_archives`, blok ADD untuk DB lama, dan **aturan 7** di kepala file
  (batasan operasi file).

**API**
- `Services/CctvRecordPath.cs` — **baru**. Fungsi murni: pecah/bentuk/banding `recordPath`, validasi
  folder lokasi, nama path arsip, durasi MediaMTX (`1d`, `24h0m0s`), waktu kedaluwarsa, pemilih path
  playback.
- `Services/CctvArchiveFolders.cs` — **baru**. Satu-satunya tempat API menyentuh folder: buat folder
  induk, ganti nama folder → arsip (satu drive, tidak menimpa), hapus folder arsip **hanya kalau tidak
  ada satu file pun**, dan baca sisa ruang. Tidak ada method yang membaca isi, menyalin, memindah, atau
  menghapus file.
- `Services/CctvDiskHealth.cs` — **baru**. Pembaca file JSON kesehatan disk + klasifikasi. Tidak
  pernah melempar.
- `Services/CctvStorageService.cs` — **baru**. Lokasi (CRUD + buat folder), ringkasan halaman, peringatan,
  akses SP arsip.
- `Services/CctvQualitySyncService.cs` — sinkron diperluas: rencana `recordPath`, `PATCH` gabungan,
  `recordPath` di body `add`, arsip setelah pindah, dan proses arsip tiap tick (ganti nama tertunda,
  pemulihan path arsip setelah MediaMTX restart, kedaluwarsa). `CctvSyncCamera` dapat `StorageId` /
  `StorageRoot`, `CctvSyncTargets` dapat `Storages`.
- `Services/CctvMediaMtxClient.cs` — `GetPathSourceAsync` ikut membaca `recordPath`, `recordFormat`,
  `recordDeleteAfter` dari respons yang sama. Ada `PatchPathAsync` (beberapa field sekaligus), opsi
  `Cctv:DiskHealthFile`, dan `ListRecordingsAsync` memperlakukan HTTP 400 "path not configured" sebagai
  "tanpa rekaman".
- `Services/CctvCameraService.cs` — `StorageId` di simpan/list/detail, `SetStorageAsync` (banyak kamera),
  langsung diterapkan setelah simpan, path `_arsip<N>` dikecualikan dari "Ambil kamera baru dari server".
- `Controllers/CctvStorageController.cs` — **baru**. `GET/POST/PUT/DELETE api/cctv/storages`,
  `GET api/cctv/storages/options` (`CCTV` + `CCTV_KODE`), dan `GET api/cctv/storages/alerts` (`CCTV`).
- `Controllers/CctvCameraController.cs` — 403 untuk `StorageId` tanpa `CCTV_KODE`; endpoint
  `PUT api/cctv/cameras/storage` (`CCTV_KODE`).
- `Controllers/CctvPlaybackController.cs` — `list`/`range` menggabungkan path kamera dengan path arsip
  aktif; `get`/`download` memilih path yang punya rekaman pada waktu mulai. Kamera tanpa arsip tetap
  dilayani persis seperti dulu, tanpa panggilan tambahan.
- `Program.cs` — registrasi `CctvStorageService`. `appsettings.json` — `Cctv:DiskHealthFile`.

**Shared**: `Cctv/CctvStorageModels.cs` (**baru**) dan `Cctv/CctvCameraModels.cs` (`StorageId`/`StorageName`,
status `LOKASI_TIDAK_TERJANGKAU` dan `POLA_REKAMAN_TIDAK_DIDUKUNG`).

**Client**
- `Pages/Cctv/Lokasi.razor` — **baru**. Daftar lokasi (folder, jumlah kamera, batang sisa ruang, status
  kesehatan + suhu + jam nyala, waktu data), tambah/ubah/hapus, arsip aktif, dan disk lain (hanya-baca).
- `Pages/Cctv/Shared/CctvStorageField.razor` — **baru**. Dropdown "Lokasi rekaman" (pilihan pertama
  "Bawaan server") untuk `CCTV_KODE`; user lain hanya melihat nama lokasinya.
- `Pages/Cctv/Kamera.razor` — kolom Lokasi rekaman, kolom centang + bar "Pindahkan lokasi rekaman",
  field di form, konfirmasi dua langkah, dan penanda status lokasi.
- `Pages/Cctv/Shared/CctvCameraEditModal.razor` (popup Live) — field + konfirmasi yang sama.
- `Pages/Cctv/Shared/CctvTabs.razor` — tab "Lokasi rekaman" (hanya `CCTV_KODE`).
- `Pages/Cctv/Live.razor` — banner peringatan lokasi.
- `Services/CctvApiService.cs`, `wwwroot/css/cctv.css`.

**Lain-lain**
- `tools/cctv/disk-health.ps1` — **baru** (hanya membaca, tidak pernah gagal, ditulis atomik).
- `TerakarsaApp.API.Tests/CctvStorageTests.cs` — **baru**.
- `claude prompt/cctv prompt 91-95/module-cctv-keputusan-desain.md` — tabel keputusan owner 1 Des 2026.

## Pembuktian butir 3 di MediaMTX dev

Dijalankan 1 Des 2026 di PC dev. MediaMTX **v1.21.4** windows/amd64 (rilis resmi GitHub) dijalankan
terpisah dengan config uji sendiri (API `127.0.0.1:19997`, playback `:19996`, RTSP `:18554`, folder
rekaman di scratchpad sesi). Video dari ffmpeg `testsrc`, path uji `tes_cam`. **Tidak ada kamera pabrik
dan TKA001 tidak disentuh.**

Langkah: `tes_cam` merekam ke folder A → `PATCH {"recordPath": "...\B\%path\..."}` → folder
`A\tes_cam` diganti nama `A\tes_cam_arsipN` → `POST config/paths/add/tes_cam_arsipN` body
`{"record":false,"recordPath":"...\A\%path\%Y-%m-%d_%H-%M-%S-%f","recordFormat":"fmp4","recordDeleteAfter":"1d"}`
→ `tes_cam` merekam lagi (masuk ke B).

| Cek | Hasil |
|---|---|
| `add` path tanpa `source`, `record: false` | **Diterima** (HTTP 200). Konfigurasi: `source = publisher`, `record = false`, `recordPath` = pola A. |
| `PATCH recordPath` | Diterima. Segmen berikutnya masuk `B\tes_cam\`. |
| `/list?path=tes_cam_arsip1` (dan arsip2, arsip3) | **200**, rentang rekaman dari folder arsip masing-masing (mis. 15:57:46, durasi 24,4 dtk). |
| `/list?path=tes_cam` | Hanya rekaman di B. Rekaman lama tidak terlihat dari path kamera, jadi path arsip memang diperlukan. |
| `/get?path=tes_cam_arsip1&start=…&duration=10` (fmp4) | **200** `video/mp4`, 309.900 byte, didekode ffmpeg tanpa error (10,03 dtk, H.264 640×360). |
| `/get … &format=mp4` (unduhan) | **200**, 307.816 byte, valid (10,27 dtk). |
| `/get?path=tes_cam` pada jam arsip | 404 "no recording segments found", sehingga pemilih path di playback memang diperlukan. |
| `/list` path yang tidak terdaftar | **400** "path '…' is not configured" (bukan 404) → ditangani sebagai "tanpa rekaman". |
| Pembersih (`recordcleaner`) | Dibaca dari kode sumber v1.21.4: memproses **semua** path yang punya segmen (`FindAllPathsWithSegments`, tidak melihat `record`), dan menghapus folder kosong sendiri (`deleteEmptyDirs`). Timer = setengah `recordDeleteAfter` terkecil, maksimal 30 menit, dan dihitung **sejak MediaMTX start** (reload config tidak mereset timer). **Dibuktikan:** `recordDeleteAfter` path `tes_cam_arsip2` di-PATCH jadi `20s`. Pada run pembersih berikutnya (16:27:36, tepat 30 menit sejak MediaMTX start 15:57:34), semua file `tes_cam_arsip2` dihapus MediaMTX dan folder kosongnya ikut dihapus. `tes_cam_arsip1`/`arsip3` (1d) dan folder kamera di B tidak tersentuh. |

**Kesimpulan: path arsip melayani `/list` dan `/get` dari folder `recordPath`-nya.** Kode butir 3
ditulis setelah pembuktian ini. Tidak ada kode yang membaca atau menyalin file rekaman.

## Endpoint MediaMTX yang dipakai

| Keperluan | Endpoint | Body |
|---|---|---|
| Baca source + recordPath kamera (sinkron) | `GET /v3/config/paths/get/{path}` | — (sudah ada; `recordPath`, `recordFormat`, `recordDeleteAfter` ikut dibaca dari respons yang sama) |
| Pola nama file bawaan | `GET /v3/config/pathdefaults/get` | — (hanya kalau sudah ada lokasi; paling banyak sekali per tick) |
| Pindah lokasi | `PATCH /v3/config/paths/patch/{path}` | `{"recordPath":"G:\\rekaman\\%path\\%Y-%m-%d_%H-%M-%S-%f"}`, atau digabung `{"source":"rtsp://…","recordPath":"…"}` |
| Kamera baru berlokasi | `POST /v3/config/paths/add/{path}` | `mtx_extra_json` + `"source"` + `"recordPath"` (lokasi menang) |
| Daftarkan path arsip | `POST /v3/config/paths/add/{path}_arsip{N}` | `{"record":false,"recordPath":"<pola lama>","recordFormat":"fmp4","recordDeleteAfter":"<lama>"}` |
| Cek path arsip ada (pemulihan) | `GET /v3/config/paths/list` | — |
| Hapus path arsip kedaluwarsa | `DELETE /v3/config/paths/delete/{path}_arsip{N}` | — (hanya nama berakhiran `_arsip<angka>` yang tercatat di DB) |
| Playback | `GET :9996/list`, `GET :9996/get` | — (path kamera + path arsip, nama arsip tidak keluar dari API) |

## Kesehatan disk — Task Scheduler

Salin `tools/cctv/disk-health.ps1` ke server (mis. `C:\TMOS\tools\cctv\`), lalu di PowerShell
**sebagai Administrator**:

```powershell
$a = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "C:\TMOS\tools\cctv\disk-health.ps1"'
$t = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 15)
$s = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Minutes 5) -StartWhenAvailable
Register-ScheduledTask -TaskName 'TMOS CCTV disk health' -Action $a -Trigger $t -Settings $s -User 'SYSTEM' -RunLevel Highest -Force
Start-ScheduledTask -TaskName 'TMOS CCTV disk health'
# beri app pool hak baca file hasil
icacls 'C:\ProgramData\Terakarsa\cctv' /grant 'IIS AppPool\TerakarsaApiPool:(OI)(CI)RX'
```

File default `C:\ProgramData\Terakarsa\cctv\disk-health.json` (= `Cctv:DiskHealthFile` di
`appsettings.json`). Contoh isi (dijalankan di PC dev tanpa admin, jadi counter `null`; dijalankan
sebagai SYSTEM, suhu, jam nyala, dan error akan terisi):

```json
{
    "generatedAt":  "2026-12-01T16:08:08.424+07:00",
    "computer":  "IVANDERPC",
    "disks":  [
                  {
                      "number":  0,
                      "model":  "KBG60ZNV1T02 KIOXIA",
                      "serialLast4":  "DC7",
                      "mediaType":  "SSD",
                      "busType":  "NVMe",
                      "sizeBytes":  1024209543168,
                      "healthStatus":  "Healthy",
                      "operationalStatus":  "OK",
                      "temperatureC":  null,
                      "powerOnHours":  null,
                      "readErrors":  null,
                      "writeErrors":  null,
                      "driveLetters":  [ "C", "D" ]
                  }
              ]
}
```

Status per disk: **Bermasalah** (Windows `Unhealthy`) → **Perlu dicek** (`Warning`) → **Tidak terbaca**
(`BusType` RAID, atau suhu/jam nyala/error semuanya kosong) → **Perlu dicek** (ada error baca/tulis
atau suhu ≥ 50 °C) → **Sehat** (`Healthy`).

## Hasil uji terima

Build `dotnet build TerakarsaApp.slnx` sukses. `dotnet test TerakarsaApp.API.Tests`: **168/168 lulus**
(termasuk test baru `CctvStorageTests.cs`).

**Deploy TKA001 (1 Des 2026):**
- SQL dijalankan Claude **atas persetujuan Ivander** (sekali ini, di luar aturan manual-run), urut:
  `alter_103_cctv_storage.sql` → `sp_91_cctv_camera.sql` → `sp_103_cctv_storage.sql`, ke
  `TKA001/TerakarsaDB`, semuanya tanpa error. Sebelumnya dicek bahwa SQL Prompt 102 sudah terpasang.
  Hasilnya: tabel & kolom ada, 29 kamera hidup semuanya `storage_id` NULL, `SIS_Camera_List` mengembalikan
  `StorageId`/`StorageName`, `SIS_Storage_List` & `SIS_CameraArchive_List` kosong.
- `deploy/publish-to-tka001.ps1` pukul 16:22: API 4 file, Client 16 file (exit robocopy 3 = berhasil).
  `https://api.terakarsa.id/api/cctv/storages/alerts` → 401 (endpoint baru hidup, butuh login).
- Langkah deploy 2–3 (hak folder, BitLocker, Task Scheduler disk-health, `Cctv:DiskHealthFile` di
  appsettings server) **belum** dikerjakan, karena ini di server dan dikerjakan Ivander.

| # | Uji | Hasil |
|---|---|---|
| 1 | Deploy tanpa mengatur apa pun | **Lulus** (TKA001, 16:25): MediaMTX `/v3/paths/list` → 31 path, semuanya `ready`. `readyTime` terbaru 13:02, jadi tidak ada path yang tersambung ulang setelah deploy 16:22 (tidak ada `PATCH`/`add`/`delete`). Secara kode: selama `cctv.storages` kosong, tidak ada panggilan tambahan ke MediaMTX. |
| 2 | Tambah lokasi G: dan E: | Belum diuji (butuh deploy). Folder dibuat API saat simpan; gagal → simpan ditolak dengan pesan. |
| 3 | Pindah satu kamera ke G: | Belum diuji di TKA001. Alurnya (PATCH → ganti nama → path arsip) sudah dibuktikan di MediaMTX dev. |
| 4 | Playback sebelum & sesudah pindah | Belum diuji di TKA001. `/list` + `/get` path arsip terbukti di dev; pemilih path ada unit test-nya. |
| 5 | Restart MediaMTX | Belum diuji. Secara kode: tick melihat `recordPath` kembali ke bawaan → PATCH ke G:; path arsip AKTIF ditambah lagi kalau tidak ada di `config/paths/list`. Lihat temuan 1. |
| 6 | Pindah 5 kamera sekaligus | Belum diuji (butuh deploy). `PUT api/cctv/cameras/storage` diterapkan satu per satu. |
| 7 | Bolak-balik G → E → G | Belum diuji. Secara kode: N naik per path dan dilewati kalau folder `_arsipN` sudah ada; ganti nama tidak pernah menimpa (ada unit test-nya). |
| 8 | Kedaluwarsa | Belum diuji. Secara kode: hapus path arsip → hapus folder kalau kosong → `SELESAI`; masih berisi → `KEDALUWARSA`, folder tetap ada. |
| 9 | Lokasi tidak terjangkau | Belum diuji. Secara kode: status "Tidak terjangkau" + banner; kamera yang akan dipindah ke sana tidak di-PATCH (`LOKASI_TIDAK_TERJANGKAU`); tidak ada pindah otomatis. |
| 10 | Hak akses tanpa `CCTV_KODE` | **Lulus secara kode**: tab & dropdown tidak dirender, `StorageId` tidak dikirim, API 403 (lihat Ringkasan). |
| 11 | Kesehatan disk | Script dicoba di PC dev (non-admin, format benar, counter `null` seperti seharusnya). File tidak ada / rusak / lama sudah ada unit test-nya dan tidak melempar. Belum diuji sebagai SYSTEM di TKA001. |
| 12 | Unit test | **Lulus**: pembentuk `recordPath`, pembanding (huruf / garis miring), validasi `root_path`, pemilih path kamera vs arsip, pembaca JSON kesehatan (rusak / kosong / lama / BOM), durasi MediaMTX, dan folder arsip (tidak menghapus folder berisi, tidak menimpa saat ganti nama). |

## Penyimpangan dari prompt

1. **Kamera dikembalikan ke "Bawaan server"**: prompt menulis `recordPath` kamera NULL "tidak disentuh
   sama sekali". Kalau aturan itu dipakai apa adanya, kamera yang dipindah ke G: lalu dikembalikan ke
   bawaan tetap merekam di G: sampai MediaMTX restart, dan rekaman G:-nya tidak bisa diputar dan tidak
   pernah dihapus. Karena itu: kamera bawaan **hanya** disentuh kalau `recordPath`-nya masih berada di
   folder salah satu lokasi Terakarsa (termasuk lokasi yang sudah dihapus). Dalam kasus itu kamera
   dikembalikan ke `recordPath` bawaan (`mtx_extra_json`, atau `pathdefaults`), dan folder G:-nya
   diarsip seperti perpindahan biasa. Kamera yang tidak pernah dipindah tetap tidak pernah disentuh.
2. **Folder lokasi tujuan tidak ada → tidak di-PATCH** (status "lokasi tidak terjangkau"). Kalau
   MediaMTX diarahkan ke drive terkunci, rekamannya gagal ditulis.
3. **Path arsip ikut `recordFormat` dan `recordDeleteAfter` lama** (selain `record:false` +
   `recordPath`), supaya playback dan penghapusan berjalan sama seperti saat rekaman dibuat walaupun
   kamera itu punya setting khusus di `mtx_extra_json`.
4. **Folder lama yang kosong / tidak ada tidak dibuatkan arsip.**
5. **Status arsip tambahan `BATAL`**: ganti nama yang tertunda dibatalkan kalau kamera sudah kembali
   merekam ke folder itu (mis. dipindah balik sebelum file dilepas), atau kalau folder lamanya hilang.
6. **Expired → path dihapus dulu, folder belakangan**: kalau folder masih berisi file, statusnya
   `KEDALUWARSA` (path sudah dihapus, folder dibiarkan) dan dicek ulang tiap tick. Ini sesuai uji 8.
7. **API dev (`PathSyncEnabled = false`) tidak membaca sisa ruang/kesehatan dan tidak membuat folder**:
   drive yang dimaksud ada di TKA001, bukan di PC dev. Halaman menampilkan keterangan itu. Playback
   arsip tetap jalan di dev karena hanya membaca.
8. **Arsip dicatat dengan `created_by` = user sistem `Station:SystemUserId`**: yang membuatnya sinkron
   (bisa di tick background), bukan aksi langsung user.
9. **HTTP 400 dari `/list` dianggap "tanpa rekaman"**: MediaMTX v1.21.4 menjawab 400 (bukan 404) untuk
   path yang tidak terdaftar, mis. path arsip sesaat setelah MediaMTX restart.

## Temuan / risiko yang perlu diputuskan Ivander

1. **Restart MediaMTX membuat arsip kecil.** Path yang ditambah/diubah lewat API hilang saat MediaMTX
   restart, sehingga kamera merekam beberapa detik (sampai tick berikutnya, ≤ 30 dtk) ke folder bawaan
   `D:\rekaman\<path>`. Tick lalu memindahkannya lagi ke G: dan potongan beberapa detik itu dijadikan arsip
   baru, supaya tetap bisa diputar dan nanti terhapus. Akibatnya **tiap restart MediaMTX menambah satu
   arsip per kamera yang dipindah**. Ini benar secara data, tetapi daftar arsip bisa panjang. Cara
   menghindarinya: setelah semua kamera pindah, ubah `pathdefaults.recordPath` di `mediamtx.yml` ke
   `G:\rekaman\...` (keputusan Ivander, di luar Terakarsa).
2. **Timer pembersih MediaMTX maksimal 30 menit** (lihat pembuktian). Karena kedaluwarsa arsip =
   pindah + masa simpan + 1 hari, sisa waktu 1 hari itu lebih dari cukup.
3. **Hak akses folder** (Urutan deploy langkah 2): app pool `TerakarsaApiPool` butuh **Modify** pada
   folder induk lokasi dan pada `D:\rekaman`, karena ganti nama folder kamera di `D:\rekaman` terjadi
   saat kamera dipindah dari bawaan. Tanpa hak ini, arsip tertahan di status "Menunggu" dengan pesan
   akses ditolak.
4. **Pertama kali pindah dari `D:\rekaman`**: arsipnya berlokasi asal "Bawaan server" dan foldernya
   `D:\rekaman\<path>_arsip1`. File tetap di SSD sampai masa simpannya habis.
5. **Ganti nama tertahan selama ada yang menonton rekaman lama** (file dibuka playback MediaMTX).
   Statusnya "Menunggu" dan dicoba lagi tiap tick; selama itu rekaman lama belum bisa diputar.
6. **`Station:SystemUserId`** harus terisi di server (sudah: 6). Kalau kosong, arsip gagal dicatat dan
   ada peringatan di log.
7. **Jangan menamai kamera dengan akhiran `_arsip<angka>`**: nama seperti itu dianggap path arsip dan
   dilewati oleh "Ambil kamera baru dari server".

## Urutan deploy (ringkas)

1. SQL manual: `alter_103_cctv_storage.sql` → `sp_91_cctv_camera.sql` → `sp_103_cctv_storage.sql`.
2. BitLocker buka otomatis G: & E:; `IIS AppPool\TerakarsaApiPool` **Modify** pada `D:\rekaman`, `G:\`,
   `E:\` (atau folder `rekaman`-nya); akun MediaMTX bisa menulis di sana.
3. `disk-health.ps1` + Task Scheduler (perintah di atas), `Cctv:DiskHealthFile`.
4. Deploy API & Client. Login ulang tidak diperlukan (module `CCTV_KODE` sudah ada).
5. Uji 1, lalu uji 2–5 dengan **satu kamera dulu**. Kalau lulus, baru pindahkan kamera lain. Lalu uji 6–11.

---

## Tambahan A — statistik rekaman & masa simpan per kamera (1 Des 2026)

### Ringkasan

- **Statistik per kamera** (`cctv.camera_recording_stats`): total byte, jumlah file, rekaman paling
  lama/baru, waktu dihitung, tanda "data lama". Folder arsip kamera ikut dijumlahkan, dan ukuran tiap
  folder arsip dicatat di `cctv.camera_archives.stats_*` (untuk total per lokasi asal).
- Dihitung `CctvRecordingStatsHostedService` **sekali per jam** (`Cctv:RecordingStatsMinutes`, default
  60, mulai 2 menit setelah API start): satu kamera per giliran, berurutan, jeda 200 ms, bisa dibatalkan.
  Hanya **nama, ukuran, dan waktu file** (`CctvArchiveFolders.Scan`, enumerasi folder). Isi file tidak
  pernah dibuka, dan `/list` playback MediaMTX tidak dipakai. Waktu rekaman diambil dari nama file sesuai
  pola `recordPath` (`%Y %m %d %H %M %S %f %s %z`, boleh bersubfolder). Kalau nama tidak cocok, dipakai
  waktu tulis file. Folder kamera diambil dari `recordPath` terakhir yang dilihat sinkron (bukan ditebak).
  Folder tidak terjangkau → angka lama dibiarkan, ditandai "data lama". Tidak jalan kalau
  `PathSyncEnabled = false`.
- UI hanya membaca tabel. Membuka halaman tidak memicu enumerasi folder maupun `/list`.
- **Masa simpan per kamera** (`cctv.cameras.retention_days`, 1–365, NULL = bawaan server). Dikirim
  sebagai `recordDeleteAfter` (`"<hari×24>h"`) di loop sinkron yang sama, dibandingkan **sebagai durasi**,
  digabung dalam satu `PATCH` dengan `source`/`recordPath`, ikut di body `add`, dan menang atas
  `mtx_extra_json`.
- **Arsip ikut kameranya**: `recordDeleteAfter` path arsip di-PATCH dan `expires_at` dihitung ulang
  (`SET_RETENTION`). Arsip baru langsung memakai masa simpan kamera.
- **UI**: kolom "Masa simpan" dan "Rekaman" (`N hari · X GB` + `Y MB/hari`, tooltip waktu dihitung) di
  Master Kamera untuk semua pemilik `CCTV`. Field "Masa simpan (hari)" (kosong = "Bawaan server (18 jam)")
  di form dan popup Ubah kamera, hanya `CCTV_KODE`. "Atur masa simpan" di bar ubah banyak. Konfirmasi
  **hanya saat memendekkan**, menyebut path dan batas harinya. Halaman Lokasi rekaman: tercatat per lokasi
  (+ arsip), perkiraan kebutuhan (= Σ rata-rata/hari × masa simpan) dibanding kapasitas dengan peringatan
  kalau melebihi, masa simpan bawaan server, dan putaran hitung terakhir (waktu, jumlah file, detik).
- **API**: `PUT api/cctv/cameras/retention` (`CCTV_KODE`). `RetentionDays` di request simpan tanpa
  `CCTV_KODE` → 403; di luar 0/1–365 → 400.

### File tambahan / berubah

- SQL (jalankan lagi, idempotent): [alter_103_cctv_storage.sql](../../sql/cctv/alter_103_cctv_storage.sql)
  (kolom `retention_*`, `stats_*` arsip, tabel `camera_recording_stats`) →
  [sp_91_cctv_camera.sql](../../sql/cctv/sp_91_cctv_camera.sql) (`@RetentionDays`, `SET_RETENTION`, kolom
  statistik di List/Get, `RetentionDays` + `RetentionEverSet` di SyncList) →
  [sp_103_cctv_storage.sql](../../sql/cctv/sp_103_cctv_storage.sql) (`SIS_RecordingStats_Manage`, arsip
  `SET_RETENTION`/`SET_STATS`, `CurrentBytes`/`ArchiveBytes` di `SIS_Storage_List`). Canonical ikut diperbarui.
- API: `CctvRecordingStatsService.cs` (**baru**), `CctvQualitySyncService.cs`, `CctvRecordPath.cs`,
  `CctvArchiveFolders.cs`, `CctvStorageService.cs`, `CctvCameraService.cs`, `CctvCameraController.cs`,
  `CctvMediaMtxClient.cs` (`Cctv:RecordingStatsMinutes`), `Program.cs`.
- Shared: `CctvStorageModels.cs` (`CctvRecordingStatsDto`, `CctvRetention`, `CctvStatsText`,
  `CctvCameraRetentionRequest`), `CctvCameraModels.cs`.
- Client: `Shared/CctvRetentionField.razor` (**baru**), `Kamera.razor`, `CctvCameraEditModal.razor`,
  `Lokasi.razor`, `CctvApiService.cs`.
- Test: `TerakarsaApp.API.Tests/CctvRecordingStatsTests.cs` (**baru**).

### Pembuktian di MediaMTX dev (v1.21.4, lokal)

| Cek | Hasil |
|---|---|
| `PATCH {"recordDeleteAfter":"168h"}` saat path menerima video | **Tidak memutus.** `readyTime` tetap 17:08:40, `ready` tetap true. Nilai tersimpan sebagai `"7d"`, jadi pembandingan memang harus sebagai durasi. |
| `PATCH {"recordPath":"…\C\…","recordDeleteAfter":"240h"}` | **Tidak memutus.** `readyTime` tetap; segmen berikutnya (±6 dtk kemudian) langsung masuk folder baru C. |

Ini **berbeda dari anggapan prompt** ("PATCH recordPath memutus kamera beberapa detik"). Ujinya memakai path
`publisher` (ffmpeg), sedangkan kamera pabrik memakai sumber RTSP tarik. Perlu dicek pada kamera pertama
yang dipindah (`readyTime` di `/v3/paths/list`). Teks konfirmasi UI tetap menyebut "putus beberapa detik"
supaya aman.

### Hasil uji terima tambahan

Build sukses. `dotnet test`: **189/189 lulus**. SQL Tambahan A **belum dijalankan** dan belum di-deploy.

| # | Uji | Hasil |
|---|---|---|
| 13 | Statistik per kamera & total per lokasi | Belum diuji (butuh deploy + satu putaran, ≤ 1 jam 2 menit setelah API start). |
| 14 | Membuka halaman tidak memicu enumerasi / `/list` | **Lulus secara kode**: hanya hosted service yang memanggil `CctvArchiveFolders.Scan`; halaman membaca SP. |
| 15 | Masa simpan 1 hari → file > 1 hari hilang satu putaran pembersih | Belum diuji di TKA001. Pembersih untuk path dengan `recordDeleteAfter` diubah sudah dibuktikan di dev (Prompt 103, uji arsip2). |
| 16 | Dikosongkan lagi → kembali bawaan, tidak PATCH berulang | **Lulus secara kode**: `RetentionEverSet` → kembali ke `mtx_extra_json`/`pathdefaults`, dibanding sebagai durasi. |
| 17 | Deploy tanpa mengisi masa simpan → tidak ada PATCH | **Lulus secara kode**: kamera yang tidak pernah diatur (`retention_updated_at` NULL) tidak disentuh. |
| 18 | Unit test durasi & penghitung statistik | **Lulus** (`CctvRecordingStatsTests.cs`: `30d`/`720h`/`720h0m0s`, pola nama file + subfolder + `%s`/`%z`, folder kosong/tidak ada, nama file tidak dikenal, pembatalan). |

### Penyimpangan / catatan

1. **"Kembali ke bawaan" hanya untuk kamera yang pernah diatur** (`retention_updated_at` terisi), pola yang
   sama dengan `recordPath` bawaan. Tanpa ini, mengosongkan masa simpan tidak berpengaruh sampai MediaMTX
   restart.
2. **Waktu "paling baru" = waktu tulis terakhir file** (akhir segmen), bukan waktu mulai di nama file.
3. **Kamera dihapus**: arsipnya tetap memakai masa simpan terakhir.
4. **Perkiraan kebutuhan** memakai rata-rata dari rentang rekaman tersimpan, jadi baru akurat setelah
   beberapa hari. Kamera dengan rentang < 1 jam dihitung "belum cukup data".

### Beban (A4)

Belum ada angka TKA001. Satu putaran tercatat di halaman Lokasi rekaman ("Statistik rekaman dihitung …
(N file, X detik)") dan di log API. Untuk 29 kamera × segmen 10 menit × 7 hari ≈ 29 × 1.008 ≈ 29.000 file
per putaran.
