# Laporan Prompt 102 — CCTV: kamera 360 (fisheye) tampil 5 arah lurus ("Quintile")

## Ringkasan

Kamera berjenis lensa **Fisheye 360 (plafon)** sekarang tampil sebagai 5 potongan lurus dalam satu
kotak, 2 di atas dan 3 di bawah. Tampilan ini berlaku di grid Live, mode dinding, layar penuh, Playback,
popup Lihat CCTV, halaman TV, dan mosaik TV. Kamera `NORMAL` tidak berubah.

- **Pengaturan kamera:** kolom `cctv.cameras.lens_type` (`NORMAL` | `FISHEYE`) dan `fisheye_json`
  (NULL = bawaan). Nilai bawaan dan batas angka ditetapkan di **satu** tempat:
  `TerakarsaApp.Shared/Cctv/CctvFisheyeModels.cs` (`CctvFisheye`). Bawaannya lingkaran penuh di
  tengah, lensa 180°, pan 0/72/144/216/288, tilt 45, fov 75.
- **Browser** (`wwwroot/js/cctvFisheye.js`, WebGL murni): satu `<canvas>` disisipkan tepat setelah
  `<video>` dengan satu tekstur dan lima viewport. Video tetap jadi sumber (satu decoder) dan
  tertutup canvas. Canvas hanya digambar saat ada frame baru (`requestVideoFrameCallback`, cadangan
  `requestAnimationFrame`). Penggambaran berhenti saat video berhenti, kotak tidak terlihat
  (IntersectionObserver), atau tab disembunyikan. Resolusi canvas = ukuran kotak × devicePixelRatio,
  dibatasi 1× di grid dan 2× saat interaktif.
- **Interaksi** (layar penuh Live, Playback, popup Lihat CCTV, Atur 5 arah):
  - Klik potongan → potongan memenuhi kotak.
  - Seret → menoleh.
  - Roda mouse / cubit → zoom (fov 30–110).
  - Tombol "Kembali ke 5 arah".
  - Di Live layar penuh ada juga tombol "✕ Keluar"; Esc dan ← → tetap jalan.

  Arah hasil seret hanya diingat selama halaman terbuka.
- **Tanpa WebGL / context hilang:** canvas dibuang, video bulat asli tampil dengan teks kecil "Tampilan
  360 tidak didukung di perangkat ini".
- **Mosaik TV:** kotak kamera fisheye diisi ffmpeg `crop` (hanya bila lingkaran bukan bawaan) →
  `split=5` → `v360` fisheye→flat ×5 → `pad` (garis pemisah) → `xstack` 2+3 = 640×360. Setelah itu
  kotak masuk `xstack` mosaik seperti kotak lain. Input tetap path asli (`cam8_87`), bukan `_h264`.
  Nama path mosaik tetap = hash perintah, jadi kalau arah berubah, namanya otomatis baru.
- **Master Kamera:** komponen bersama `CctvLensField` berisi pilihan "Jenis lensa" (Biasa / Fisheye 360
  (plafon)) dan tombol **Atur 5 arah**. Tombol itu membuka `CctvFisheyeSetup`: pratinjau live kamera
  itu dengan 5 potongan yang bisa diseret dan di-zoom, plus tombol Simpan, "Kembalikan ke bawaan", dan
  Batal. Ada badge `360` di kartu Live dan baris Master Kamera. Tidak ada permission baru: endpoint
  memakai module `CCTV` yang sama dengan edit kamera.

## File dibuat / diubah

**SQL (jalankan manual, urut):**
1. `sql/cctv/alter_102_cctv_fisheye.sql` — **baru**. Isinya kolom `lens_type` varchar(10) NOT NULL default
   `NORMAL` CHECK `NORMAL|FISHEYE`, kolom `fisheye_json` nvarchar(max) NULL, dan CHECK `ISJSON`. Idempotent.
2. `sql/cctv/sp_91_cctv_camera.sql` — diubah:
   - `SIS_Camera_Manage` mendapat parameter `@LensType` untuk CREATE/UPDATE (NULL di UPDATE = tidak
     diubah) dan aksi baru `SET_FISHEYE` (`@FisheyeJson`, NULL = bawaan). Aksi itu hanya untuk kamera
     yang tersimpan sebagai FISHEYE.
   - `SIS_Camera_List` / `SIS_Camera_Get` menambah kolom `LensType` dan `FisheyeJson`.
3. `sql/cctv/sp_94_cctv_camera_for_event.sql` — diubah: kedua result set menambah `LensType` dan `FisheyeJson`.
4. `sql/cctv/sp_98_cctv_tv.sql` — diubah: `SIS_Tv_State` result set 2 menambah `LensType` dan `FisheyeJson`.
- `sql/cctv/create_schema_cctv.sql` — canonical: kolom baru, blok ADD untuk DB lama, dan aturan nomor 6.

**Shared**
- `Cctv/CctvFisheyeModels.cs` — **baru**. Isinya `CctvLensType`, `CctvFisheyeConfig`/`View`, `CctvFisheye`
  (bawaan, batas, `TryParse`/`Validate` dengan pesan Indonesia, `Normalize`, `Serialize`, `IsDefault`,
  `Effective`), dan `CctvFisheyeSaveRequest`.
- `Cctv/CctvCameraModels.cs` — `LensType`/`Fisheye`/`IsFisheye` di `CctvCameraDto`, `LensType`/`Fisheye`/
  `FisheyeIsDefault` di detail, `LensType` di save request, `Fisheye` di `CctvEventCameraDto`.
- `Cctv/CctvTvModels.cs` — `Fisheye` di `CctvTvCameraDto`.

**API**
- `Services/CctvFisheyeFilter.cs` — **baru**. Pembuat filter `v360`: `Rotation`, `VerticalFov`, `Crop`,
  `View`, `Tile`, dan susunan sel 640×360.
- `Services/CctvMosaicService.cs` — `CctvMosaicSlot` mendapat `Fisheye`; `Perintah` memakai
  `CctvFisheyeFilter.Tile` untuk kotak fisheye.
- `Services/CctvCameraService.cs` — membaca/menulis `LensType`, `SetFisheyeAsync` (validasi
  `TryParse`; sama dengan bawaan → NULL), dan `Fisheye` di daftar/detail/for-event.
- `Services/CctvTvService.cs` — `CameraRow.Fisheye`; `ConfigVersion` ikut fisheye, jadi TV menyusun
  ulang saat arah diubah.
- `Controllers/CctvCameraController.cs` — `PUT api/cctv/cameras/{id}/fisheye`.
- `Controllers/CctvTvDeviceController.cs` — `Fisheye` di state TV dan di slot mosaik.

**Client**
- `wwwroot/js/cctvFisheye.js` — **baru**.
- `wwwroot/js/cctvPlayer.js` — hanya kait:
  - argumen opsional `fisheye` di `start` / `playClip`; lepas di `stop` / `stopClip`;
  - di layar penuh Live, kotak fisheye menjadi interaktif tanpa zoom kotak;
  - zoom kotak Playback dilewati saat kotaknya fisheye.

  Kamera tanpa `fisheye` menjalankan jalur lama apa adanya.
- `Pages/Cctv/Shared/CctvLensField.razor`, `Pages/Cctv/Shared/CctvFisheyeSetup.razor` — **baru**.
- `Pages/Cctv/Live.razor`:
  - mengirim `cam.Fisheye` ke pemutar;
  - badge `360`;
  - setelah Ubah kamera, kamera yang lensa/arahnya berubah diputar ulang.
- `Pages/Cctv/Playback.razor`, `Pages/Cctv/Shared/CctvEventButton.razor` — mengirim `Fisheye` ke `playClip`.
- `Pages/Cctv/Kamera.razor`, `Pages/Cctv/Shared/CctvCameraEditModal.razor` — `CctvLensField`, badge, dan `LensType` di simpan.
- `Services/CctvApiService.cs` — `SetFisheyeAsync`.
- `wwwroot/css/cctv.css` — `.cc-fe-*` dan `.cc-badge-360`.
- `wwwroot/index.html` — memuat `cctvFisheye.js`; versi cache `cctv.css`/`cctvPlayer.js` dinaikkan.
- `wwwroot/cctv-tv/cctvTv.js`, `cctvTv.css`, `index.html` — TV memuat `cctvFisheye.js` dan mengirim
  fisheye kamera ke pemutar, termasuk video layar penuh di mode gabungan.

**Test**
- `TerakarsaApp.API.Tests/CctvFisheyeTests.cs` — **baru**, 13 test. Total suite: **101/101 lulus**
  (`dotnet test TerakarsaApp.API.Tests`). Build solusi 0 error.

**Uji frame**
- `claude prompt/report/102-fisheye-uji-frame.png` — perbandingan, lihat di bawah.
- `claude prompt/report/102-fisheye-uji-frame.html` — halaman uji (membaca `cctvFisheye.js` dari folder repo).

## Rumus pemetaan

Koordinat kamera: x = kanan gambar bulat, y = bawah gambar, z = sumbu lensa (ke lantai).
Satu arah (pan p, tilt t, fov h):

```
depan  f = (sin t·cos p,  sin t·sin p,  cos t)
kanan  R = (-sin p,  cos p,  0)                    -> pan bertambah ke kanan potongan
bawah  D = (-cos t·cos p, -cos t·sin p, sin t)      -> "atas" potongan = ke luar lingkaran (dinding)
sinar  = normalize(f + sx·tan(h/2)·R + sy·tan(v/2)·D)     sx kanan, sy bawah, -1..1
         v = 2·atan(tan(h/2) · tinggi/lebar potongan)
lensa equidistant: θ = acos(z), φ = atan2(y, x), ρ = r·θ / (fovLensa/2)
         u = cx + ρ·cos φ,   v = cy + ρ·(lebar/tinggi gambar)·sin φ
```

**v360:** ffmpeg memutar vektor keluaran flat (x kanan, y bawah, z depan) dengan Ry(yaw)·Rx(pitch)·Rz(roll)
(rorder `ypr`). Sudutnya dipilih supaya matriks putarnya sama dengan `[R | D | f]`:

- pitch = asin(−sin t·sin p)
- yaw = atan2(sin t·cos p, cos t)
- roll = atan2(cos p, −cos t·sin p)
- gimbal (tilt 90, pan 90/270): roll = 0, yaw = atan2(0, −sin p)

Filternya `v360=input=fisheye:output=flat:ih_fov=L:iv_fov=L:h_fov=h:v_fov=v:yaw:pitch:roll:w:h`. Kalau
lingkaran bukan bawaan, gambar lebih dulu di-`crop` ke persegi tepat sekeliling lingkaran.

Contoh filter bawaan untuk satu frame (input `[0:v]`):

```
[0:v]split=5[s0][s1][s2][s3][s4];[s0]v360=input=fisheye:output=flat:ih_fov=180:iv_fov=180:h_fov=75:v_fov=50.7952:yaw=45:pitch=0:roll=90:w=320:h=198,pad=320:198:0:0:black[o0];[s1]v360=input=fisheye:output=flat:ih_fov=180:iv_fov=180:h_fov=75:v_fov=51.0741:yaw=17.172:pitch=-42.2602:roll=155.3209:w=318:h=198,pad=320:198:2:0:black[o1];[s2]v360=input=fisheye:output=flat:ih_fov=180:iv_fov=180:h_fov=75:v_fov=59.686:yaw=-38.9734:pitch=-24.5588:roll=-117.1915:w=214:h=160,pad=214:162:0:2:black[o2];[s3]v360=input=fisheye:output=flat:ih_fov=180:iv_fov=180:h_fov=75:v_fov=60.6237:yaw=-38.9734:pitch=24.5588:roll=-62.8085:w=210:h=160,pad=212:162:2:2:black[o3];[s4]v360=input=fisheye:output=flat:ih_fov=180:iv_fov=180:h_fov=75:v_fov=60.1515:yaw=17.172:pitch=42.2602:roll=24.6791:w=212:h=160,pad=214:162:2:2:black[o4];[o0][o1][o2][o3][o4]xstack=inputs=5:layout=0_0|320_0|0_198|214_198|426_198[out]
```

### Bukti kesamaan arah

1. **Unit test numerik** (`Rumus_browser_sama_dengan_v360`, `Rumus_browser_sama_dengan_crop_lalu_v360`).
   Untuk 12 arah, termasuk tilt 0, tilt 90, dan gimbal, serta 81 titik per potongan, koordinat
   fisheye dari rumus shader browser dibandingkan dengan tiruan langkah `vf_v360.c` (`flat_to_xyz` →
   `set_rotation`/`rotate` quaternion → `xyz_to_fisheye`). Selisihnya < 1e-6, juga dengan crop dan
   lensa 190°.
2. **Satu frame uji**: `102-fisheye-uji-frame.png`. Frame fisheye sintetis 768×768 (warna = arah
   keliling, garis gelap tiap 10° tilt, garis putih tiap 30° pan) diputar sebagai `<video>`. Lalu:
   - Atas: **tangkapan canvas WebGL `cctvFisheye.js` sungguhan** (Chrome headless, `cctvFisheye.snapshot`).
   - Bawah: hasil **tiruan CPU filter v360** dengan yaw/pitch/roll dan susunan sel 640×360 dari server.
   - Selisih rata-rata warna per potongan 2,5 / 1,8 / 2,5 / 2,6 / 0,8 dari 255 (1805 titik), sisa
     pembulatan di tepi garis. Garis pan (bidang tegak) tampak lurus, lantai di bawah, dinding di atas.

   **Belum** dibandingkan dengan `ffmpeg.exe` sungguhan, karena di PC dev tidak ada ffmpeg dan saya
   tidak mengakses server. Langkah untuk Ivander di server rekaman:
   ```
   D:\mediamtx\ffmpeg.exe -filters | findstr v360
   D:\mediamtx\ffmpeg.exe -rtsp_transport tcp -i rtsp://localhost:8554/cam8_87 -frames:v 1 fe_src.png
   D:\mediamtx\ffmpeg.exe -i fe_src.png -filter_complex "<filter bawaan di atas>" -map [out] -frames:v 1 fe_v360.png
   ```
   Sebagai pembanding, di browser buka `/cctv`, lalu di Console jalankan
   `open(cctvFisheye.snapshot('cc-v-<id kamera cam8_87>'))`. Kedua gambar seharusnya identik arahnya.

## Hasil uji terima

Belum ada deploy. Semua butir uji terima butuh `cam8_87` sungguhan setelah SQL dijalankan.

| # | Uji | Hasil |
|---|---|---|
| 1 | Set Fisheye → kartu 5 potongan, garis lurus tetap lurus | **Belum diuji** di kamera. Secara kode lulus; frame uji menunjukkan garis lurus (bidang tegak) tetap lurus. |
| 2 | Kamera lain tampil seperti biasa | **Lulus secara kode**: tanpa `Fisheye` (null), `start`/`playClip` tidak memanggil `cctvFisheye`, dan zoom/klik berjalan di jalur lama. Perlu dicek di browser. |
| 3 | Layar penuh → klik potongan, seret, roda, Kembali; HP cubit & seret | **Belum diuji** di perangkat. |
| 4 | Atur 5 arah → Simpan → muat ulang / perangkat lain sama | **Belum diuji**. Arah tersimpan di DB (`fisheye_json`) dan dibaca semua halaman. |
| 5 | Playback `cam8_87` | **Belum diuji**. Rekamannya H.265: Chrome/Edge di Windows memutarnya hanya kalau ada dekoder HEVC perangkat keras. Kalau tidak bisa, pesan "Rekaman tidak bisa diputar" (perilaku lama). |
| 6 | Popup Lihat CCTV `cam8_87` | **Belum diuji**; catatan H.265 sama dengan butir 5. |
| 7 | Grid 12 kamera, CPU browser | **Belum diukur**. Beban tambahan per kamera fisheye: satu unggah tekstur per frame + 5 draw call kecil, canvas maks 1× DPR di grid. |
| 8 | TV mosaik 2X2 dengan `cam8_87`, waktu siap & CPU server | **Belum diuji**. Lihat risiko 1 (versi ffmpeg) dan 2. |
| 9 | TV layout 1 `cam8_87` | **Belum diuji**. Kalau WebView TV tanpa WebGL → video bulat + teks. |
| 10 | WebGL dimatikan → bulat + teks, tidak hitam | **Lulus secara kode** (jalur `cadangan`); perlu dicek dengan flag browser. |
| 11 | Unit test | **Lulus**: validasi `fisheye_json` (JSON rusak, angka sebagai teks, jumlah arah ≠ 5, fov/tilt/lensa/lingkaran di luar rentang); nilai bawaan; filter `v360` satu arah (angka invariant walau culture id-ID, tanpa spasi/kutip/koma); susunan 2+3 menutup 640×360 tepat sekali per piksel dengan ukuran genap; mosaik (5 `v360`, input `cam8_87` bukan `_h264`, nama berubah saat arah berubah, offline = kotak hitam); kesamaan browser = v360. |

**Angka beban:** belum ada. Ukur saat uji 7 (Task Manager browser, grid 12 sebelum/sesudah) dan
uji 8 (CPU `ffmpeg.exe` mosaik di server). **Kualitas Main:** di luar prompt, belum dicoba. Catatan:
`cam8_87_h264` di-transcode libx264 tanpa skala, jadi aliran Main 2320×2320 akan membuat ffmpeg live
±9× lebih berat daripada Sub 768×768.

## Hal yang menyimpang dari prompt

1. **TV tanpa mosaik ikut diluruskan di semua layout** (1, 1X2, juga 2X2/3X3 kalau mosaik mati), plus
   video layar penuh (tombol OK) di mode gabungan. Prompt hanya menyebut 1 dan 1X2.
2. **Atur 5 arah butuh kamera yang sudah tersimpan sebagai Fisheye**, karena `SET_FISHEYE` menolak
   kamera NORMAL. Kalau jenis lensa baru diganti di form, ada petunjuk "Simpan dulu".
3. **Arah disimpan langsung dari dialog Atur 5 arah** (endpoint terpisah), bukan ikut tombol Simpan
   form. Popup Ubah kamera di Live tetap memuat ulang grid walau form dibatalkan setelah arah disimpan.
4. **Pratinjau Atur 5 arah membuka stream live kedua** untuk kamera itu selama dialog terbuka.
5. **`fisheye_json` tidak dihapus saat kamera diubah ke Biasa**, supaya kembali ke Fisheye
   mengembalikan arah lama. Arah yang sama dengan bawaan disimpan NULL.
6. **CHECK `ISJSON` di kolom `fisheye_json`** sebagai jaring pengaman tambahan.
7. **Di layar 5 arah, potongan juga bisa langsung diseret/di-zoom** (tidak harus diperbesar dulu),
   sesuai "tiap potongan bisa diseret dan di-zoom" di Atur 5 arah.
8. **Garis pemisah mosaik**: sel 2+3 menutup kotak tanpa celah, dan garis pemisah dibuat dengan `pad`
   hitam 2 px. Cara ini dipilih supaya tidak bergantung pada opsi `xstack fill` (ffmpeg ≥ 5). Ukuran
   potongan di browser dan di server beda 1–2 px; arahnya sama.
9. **Tombol "✕ Keluar"** di Live layar penuh untuk kamera fisheye, karena klik potongan dipakai untuk
   memperbesar sehingga klik tidak lagi berarti keluar.

## Temuan / risiko yang perlu diputuskan Ivander

1. **Filter `v360` butuh ffmpeg ≥ 4.3.** Cek `D:\mediamtx\ffmpeg.exe -filters | findstr v360` sebelum
   mengaktifkan mosaik untuk TV yang berisi `cam8_87`. Kalau tidak ada, ffmpeg mosaik gagal start dan
   halaman itu "Video gabungan tidak tersambung".
2. **Beban mosaik:** kotak fisheye membuka `cam8_87` (H.265) sekali lagi di ffmpeg mosaik, di luar
   ffmpeg `_h264`. Tabel remap `v360` dibuat sekali; per frame hanya 5 potongan kecil. Perkiraannya
   ringan, tapi belum diukur.
3. **Lingkaran tidak di tengah di server** memakai `crop` dengan asumsi lingkaran muat di bingkai.
   Validasi menjamin muat mendatar, sedangkan tegak hanya dibatasi pusat 0,2–0,8. Kamera dengan
   bingkai sangat melebar dan lingkaran besar bisa membuat `crop` ffmpeg gagal. Untuk E4p (persegi)
   aman. Belum ada UI untuk mengubah cx/cy/r/sudut lensa; nilainya hanya bisa diubah lewat
   `fisheye_json` (SQL) kalau ternyata lensa tidak pas.
4. **Arah sementara** (hasil seret di Live/Playback) disimpan di memori tab, per elemen video. Arah
   itu hilang saat halaman ditutup, sesuai prompt.
5. **H.265 di browser** (Playback / Lihat CCTV `cam8_87`) tergantung dekoder HEVC perangkat; ini di
   luar prompt.
