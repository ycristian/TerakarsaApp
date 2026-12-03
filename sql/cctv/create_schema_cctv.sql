/* =============================================================
   TMOS - Module CCTV (Prompt 91-105) - Skema `cctv`
   FILE CANONICAL untuk seluruh tabel schema cctv.
   Tabel schema dbo TIDAK disentuh dari file ini
   (sql/create_tables_tmos_final.sql tetap canonical untuk dbo).

   Aturan:
   1. snake_case. NVARCHAR untuk teks (nama kamera/area bebas ketik).
   2. Kode unik via filtered unique index WHERE deleted_at IS NULL.
   3. created_by/updated_by/deleted_by: int tanpa FK -- sama dengan tabel
      dbo, tni, inv (selalu Users.Id).
   4. (Prompt 101, keputusan owner 27 Nov 2026) Kode verifikasi kamera (password
      RTSP) HANYA boleh disimpan terenkripsi di cctv.cameras.rtsp_secret
      (AES-GCM, kunci Cctv:CameraSecretKey di server API -- tidak pernah di DB).
      TIDAK BOLEH ada kolom kode dalam bentuk teks biasa. Terakarsa tetap hanya
      bicara ke MediaMTX (API), tidak pernah langsung ke kamera.
   5. Hanya MEMBACA dbo.resources & dbo.divisions (FK tautan).
   6. (Prompt 102) Kamera fisheye (lens_type = FISHEYE) diluruskan HANYA saat ditampilkan
      (browser / mosaik TV). Rekaman, source, dan path MediaMTX kamera tidak berubah.
   7. (Prompt 103, keputusan owner 1 Des 2026) Lokasi rekaman per kamera (cctv.storages,
      cctv.cameras.storage_id; NULL = bawaan server). recordPath dikirim ke MediaMTX lewat API --
      mediamtx.yml tidak pernah dibaca / ditulis. Aturan lama "API tidak pernah menyentuh folder
      rekaman" dilonggarkan HANYA untuk: membuat folder induk lokasi, mengganti nama folder kamera
      menjadi folder arsip (<root>\<path>_arsip<N>), menghapus folder arsip yang SUDAH KOSONG,
      membaca sisa ruang, dan (Tambahan A) membaca NAMA, UKURAN, dan WAKTU file untuk statistik
      rekaman (hosted service, sekali per jam). API TIDAK BOLEH membuka isi, menyalin, memindahkan,
      atau menghapus file rekaman. Menghapus rekaman tetap tugas MediaMTX (recordDeleteAfter;
      Tambahan A: masa simpan per kamera cctv.cameras.retention_days, NULL = bawaan server).

   Idempotent: tiap objek dibungkus IF ... IS NULL / NOT EXISTS.
   ============================================================= */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF NOT EXISTS (SELECT 1 FROM sys.schemas WHERE name = 'cctv')
    EXEC('CREATE SCHEMA cctv');
GO

-- ============ 0. LOKASI REKAMAN (Prompt 103) ============
-- Satu baris = satu folder induk rekaman (mis. G:\rekaman). Dibuat sebelum cctv.cameras (FK).
-- Lihat sql/cctv/alter_103_cctv_storage.sql.
IF OBJECT_ID('cctv.storages','U') IS NULL
CREATE TABLE cctv.storages(
 storage_id int primary key identity(1,1),
 name nvarchar(50) not null,                -- nama tampil, mis. "HDD 3 TB"
 root_path nvarchar(200) not null,          -- folder induk absolut, mis. G:\rekaman (tanpa "\" penutup)
 note nvarchar(200) null,
 sort_order int not null constraint DF_cctv_storages_sort_order default 0,
 created_at datetime2 not null default sysdatetime(),
 created_by int not null,
 updated_at datetime2 null,
 updated_by int null,
 deleted_at datetime2 null,
 deleted_by int null,
 constraint CK_cctv_storages_root_path check (root_path LIKE '[A-Za-z]:\_%' AND root_path NOT LIKE '%[%]%')
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_cctv_storages_root_path' AND object_id = OBJECT_ID('cctv.storages'))
    CREATE UNIQUE INDEX UX_cctv_storages_root_path ON cctv.storages(root_path) WHERE deleted_at IS NULL;
GO

-- ============ 1. KAMERA ============
-- Satu baris = satu path MediaMTX (mis. cam8_83). Serial / channel NVR hanya data
-- inventaris. Prompt 101: ip_address + rtsp_* membentuk source path MediaMTX
-- (rtsp://user:kode@ip:port/Streaming/Channels/<channel><01|02>/) yang didaftarkan API
-- TMOS ke MediaMTX lewat API -- Terakarsa tetap tidak pernah menghubungi kamera langsung.
IF OBJECT_ID('cctv.cameras','U') IS NULL
CREATE TABLE cctv.cameras(
 camera_id int primary key identity(1,1),
 name nvarchar(100) not null,               -- nama tampil
 area nvarchar(50) null,                    -- teks bebas: Cutting, Sewing, Gudang, ...
 mtx_path nvarchar(50) not null,            -- path MediaMTX, mis. cam8_83
 ip_address nvarchar(45) null,              -- Prompt 101: host source RTSP (bukan inventaris saja)
 serial_no nvarchar(30) null,               -- inventaris saja
 nvr_channel int null,                      -- inventaris saja (NVR cadangan)
 sort_order int not null default 0,
 is_visible bit not null default 1,         -- tampil di grid live
 note nvarchar(200) null,
 -- Prompt 97: kualitas rekaman (SUB = aliran 02, MAIN = aliran 01). Sumber kebenaran;
 -- API TMOS menyinkronkan source path MediaMTX ke nilai ini lewat API MediaMTX.
 record_quality varchar(4) not null
   constraint DF_cctv_cameras_record_quality default 'SUB'
   constraint CK_cctv_cameras_record_quality check (record_quality in ('SUB', 'MAIN')),
 record_quality_updated_at datetime2 null,
 record_quality_updated_by int null,
 -- Prompt 101: pembentuk source RTSP. Kamera "dikelola" = ip_address DAN rtsp_secret terisi.
 rtsp_port int not null
   constraint DF_cctv_cameras_rtsp_port default 554
   constraint CK_cctv_cameras_rtsp_port check (rtsp_port between 1 and 65535),
 rtsp_user nvarchar(64) null,               -- kosong = 'admin' saat dipakai
 rtsp_channel int not null
   constraint DF_cctv_cameras_rtsp_channel default 1
   constraint CK_cctv_cameras_rtsp_channel check (rtsp_channel between 1 and 999),
 rtsp_secret varbinary(512) null,           -- kode verifikasi TERENKRIPSI (nonce + tag + ciphertext)
 rtsp_secret_updated_at datetime2 null,
 rtsp_secret_updated_by int null,
 mtx_extra_json nvarchar(max) null,         -- setting path MediaMTX selain source (hasil impor; tanpa perintah transcode, Prompt 105)
 -- Prompt 102: kamera 360 (fisheye plafon) -> ditampilkan 5 arah lurus. Rekaman tidak diubah.
 lens_type varchar(10) not null
   constraint DF_cctv_cameras_lens_type default 'NORMAL'
   constraint CK_cctv_cameras_lens_type check (lens_type in ('NORMAL', 'FISHEYE')),
 fisheye_json nvarchar(max) null            -- {"cx","cy","r","fov","views":[5 x {pan,tilt,fov}]}; NULL = bawaan
   constraint CK_cctv_cameras_fisheye_json check (fisheye_json is null or isjson(fisheye_json) = 1),
 -- Prompt 103: lokasi rekaman. NULL = ikut bawaan server (recordPath tidak disentuh).
 storage_id int null
   constraint FK_cctv_cameras_storages foreign key references cctv.storages(storage_id),
 -- Prompt 103 Tambahan A: masa simpan (hari). NULL = ikut bawaan server (recordDeleteAfter tidak disentuh).
 retention_days int null
   constraint CK_cctv_cameras_retention_days check (retention_days between 1 and 365),
 retention_updated_at datetime2 null,       -- terisi = pernah diatur Terakarsa
 retention_updated_by int null,
 -- Prompt 105: 1 = API memasang runOnAvailable (ffmpeg H.265 -> H.264, path "<path>_h264") untuk live view.
 transcode_h264 bit not null
   constraint DF_cctv_cameras_transcode_h264 default 0,
 created_at datetime2 not null default sysdatetime(),
 created_by int not null,
 updated_at datetime2 null,
 updated_by int null,
 deleted_at datetime2 null,
 deleted_by int null,
 -- hanya huruf/angka/_/- (path ini ikut dipakai di URL proxy API)
 constraint CK_cctv_cameras_mtx_path check (mtx_path <> '' AND mtx_path NOT LIKE '%[^A-Za-z0-9_-]%')
);
GO

-- Prompt 97: database lama (tabel sudah ada sebelum kolom kualitas) -- lihat juga
-- sql/cctv/alter_97_cctv_record_quality.sql.
IF COL_LENGTH('cctv.cameras', 'record_quality') IS NULL
    ALTER TABLE cctv.cameras ADD record_quality varchar(4) NOT NULL
        CONSTRAINT DF_cctv_cameras_record_quality DEFAULT 'SUB'
        CONSTRAINT CK_cctv_cameras_record_quality CHECK (record_quality IN ('SUB', 'MAIN'));
GO
IF COL_LENGTH('cctv.cameras', 'record_quality_updated_at') IS NULL
    ALTER TABLE cctv.cameras ADD record_quality_updated_at datetime2 NULL;
GO
IF COL_LENGTH('cctv.cameras', 'record_quality_updated_by') IS NULL
    ALTER TABLE cctv.cameras ADD record_quality_updated_by int NULL;
GO

-- Prompt 101: database lama -- lihat juga sql/cctv/alter_101_cctv_camera_source.sql.
IF COL_LENGTH('cctv.cameras', 'rtsp_port') IS NULL
    ALTER TABLE cctv.cameras ADD rtsp_port int NOT NULL
        CONSTRAINT DF_cctv_cameras_rtsp_port DEFAULT 554
        CONSTRAINT CK_cctv_cameras_rtsp_port CHECK (rtsp_port BETWEEN 1 AND 65535);
GO
IF COL_LENGTH('cctv.cameras', 'rtsp_user') IS NULL
    ALTER TABLE cctv.cameras ADD rtsp_user nvarchar(64) NULL;
GO
IF COL_LENGTH('cctv.cameras', 'rtsp_channel') IS NULL
    ALTER TABLE cctv.cameras ADD rtsp_channel int NOT NULL
        CONSTRAINT DF_cctv_cameras_rtsp_channel DEFAULT 1
        CONSTRAINT CK_cctv_cameras_rtsp_channel CHECK (rtsp_channel BETWEEN 1 AND 999);
GO
IF COL_LENGTH('cctv.cameras', 'rtsp_secret') IS NULL
    ALTER TABLE cctv.cameras ADD rtsp_secret varbinary(512) NULL;
GO
IF COL_LENGTH('cctv.cameras', 'rtsp_secret_updated_at') IS NULL
    ALTER TABLE cctv.cameras ADD rtsp_secret_updated_at datetime2 NULL;
GO
IF COL_LENGTH('cctv.cameras', 'rtsp_secret_updated_by') IS NULL
    ALTER TABLE cctv.cameras ADD rtsp_secret_updated_by int NULL;
GO
IF COL_LENGTH('cctv.cameras', 'mtx_extra_json') IS NULL
    ALTER TABLE cctv.cameras ADD mtx_extra_json nvarchar(max) NULL;
GO

-- Prompt 102: database lama -- lihat juga sql/cctv/alter_102_cctv_fisheye.sql.
IF COL_LENGTH('cctv.cameras', 'lens_type') IS NULL
    ALTER TABLE cctv.cameras ADD lens_type varchar(10) NOT NULL
        CONSTRAINT DF_cctv_cameras_lens_type DEFAULT 'NORMAL'
        CONSTRAINT CK_cctv_cameras_lens_type CHECK (lens_type IN ('NORMAL', 'FISHEYE'));
GO
IF COL_LENGTH('cctv.cameras', 'fisheye_json') IS NULL
    ALTER TABLE cctv.cameras ADD fisheye_json nvarchar(max) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = 'CK_cctv_cameras_fisheye_json' AND parent_object_id = OBJECT_ID('cctv.cameras'))
    ALTER TABLE cctv.cameras ADD CONSTRAINT CK_cctv_cameras_fisheye_json
        CHECK (fisheye_json IS NULL OR ISJSON(fisheye_json) = 1);
GO

-- Prompt 103: database lama -- lihat juga sql/cctv/alter_103_cctv_storage.sql.
IF COL_LENGTH('cctv.cameras', 'storage_id') IS NULL
    ALTER TABLE cctv.cameras ADD storage_id int NULL
        CONSTRAINT FK_cctv_cameras_storages FOREIGN KEY REFERENCES cctv.storages(storage_id);
GO
IF COL_LENGTH('cctv.cameras', 'retention_days') IS NULL
    ALTER TABLE cctv.cameras ADD retention_days int NULL
        CONSTRAINT CK_cctv_cameras_retention_days CHECK (retention_days BETWEEN 1 AND 365);
GO
IF COL_LENGTH('cctv.cameras', 'retention_updated_at') IS NULL
    ALTER TABLE cctv.cameras ADD retention_updated_at datetime2 NULL;
GO
IF COL_LENGTH('cctv.cameras', 'retention_updated_by') IS NULL
    ALTER TABLE cctv.cameras ADD retention_updated_by int NULL;
GO

-- Prompt 105: database lama -- lihat juga sql/cctv/alter_105_cctv_transcode.sql (juga memindahkan
-- perintah transcode lama dari mtx_extra_json).
IF COL_LENGTH('cctv.cameras', 'transcode_h264') IS NULL
    ALTER TABLE cctv.cameras ADD transcode_h264 bit NOT NULL
        CONSTRAINT DF_cctv_cameras_transcode_h264 DEFAULT 0;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_cctv_cameras_mtx_path' AND object_id = OBJECT_ID('cctv.cameras'))
    CREATE UNIQUE INDEX UX_cctv_cameras_mtx_path ON cctv.cameras(mtx_path) WHERE deleted_at IS NULL;
GO

-- ============ 1b. ARSIP REKAMAN LAMA (Prompt 103) ============
-- Satu baris = satu perpindahan lokasi rekaman kamera yang folder lamanya berisi rekaman.
-- Folder lama diganti nama <root>\<path>_arsip<N> dan didaftarkan ke MediaMTX sebagai path arsip
-- (tanpa source, record: false) -> MediaMTX yang melayani playback & menghapus saat kedaluwarsa.
-- Nama path arsip TIDAK PERNAH dikirim ke browser. Status: MENUNGGU | AKTIF | KEDALUWARSA |
-- SELESAI | BATAL | TIDAK_DIDUKUNG (lihat sql/cctv/alter_103_cctv_storage.sql).
IF OBJECT_ID('cctv.camera_archives','U') IS NULL
CREATE TABLE cctv.camera_archives(
 archive_id int primary key identity(1,1),
 camera_id int not null
   constraint FK_cctv_camera_archives_cameras foreign key references cctv.cameras(camera_id),
 mtx_path nvarchar(50) not null,            -- path kamera saat pindah
 archive_no int not null,                   -- N, urut per kamera
 archive_path nvarchar(70) not null,        -- nama path arsip di MediaMTX: <mtx_path>_arsip<N>
 record_path nvarchar(400) not null,        -- pola recordPath LAMA (masih memuat %path)
 record_format varchar(10) null,
 delete_after varchar(20) null,             -- recordDeleteAfter lama, apa adanya dari MediaMTX
 source_folder nvarchar(400) null,
 archive_folder nvarchar(400) null,         -- NULL kalau pola tidak didukung
 from_storage_id int null                   -- NULL = bawaan server
   constraint FK_cctv_camera_archives_from foreign key references cctv.storages(storage_id),
 to_storage_id int null
   constraint FK_cctv_camera_archives_to foreign key references cctv.storages(storage_id),
 moved_at datetime2 not null,
 expires_at datetime2 null,                 -- NULL = tanpa kedaluwarsa (recordDeleteAfter 0)
 status varchar(15) not null
   constraint DF_cctv_camera_archives_status default 'MENUNGGU'
   constraint CK_cctv_camera_archives_status check (status in
     ('MENUNGGU', 'AKTIF', 'KEDALUWARSA', 'SELESAI', 'BATAL', 'TIDAK_DIDUKUNG')),
 last_error nvarchar(300) null,
 cleaned_at datetime2 null,
 -- Tambahan A: ukuran folder arsip (statistik per jam)
 stats_bytes bigint null,
 stats_files int null,
 stats_at datetime2 null,
 created_at datetime2 not null default sysdatetime(),
 created_by int not null,
 updated_at datetime2 null,
 updated_by int null,
 deleted_at datetime2 null,
 deleted_by int null
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_cctv_camera_archives_path' AND object_id = OBJECT_ID('cctv.camera_archives'))
    CREATE UNIQUE INDEX UX_cctv_camera_archives_path ON cctv.camera_archives(archive_path) WHERE deleted_at IS NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_cctv_camera_archives_camera' AND object_id = OBJECT_ID('cctv.camera_archives'))
    CREATE INDEX IX_cctv_camera_archives_camera ON cctv.camera_archives(camera_id, archive_no)
        INCLUDE (status, archive_path) WHERE deleted_at IS NULL;
GO

-- Tambahan A: database lama (tabel arsip dibuat sebelum statistik).
IF COL_LENGTH('cctv.camera_archives', 'stats_bytes') IS NULL
    ALTER TABLE cctv.camera_archives ADD stats_bytes bigint NULL;
GO
IF COL_LENGTH('cctv.camera_archives', 'stats_files') IS NULL
    ALTER TABLE cctv.camera_archives ADD stats_files int NULL;
GO
IF COL_LENGTH('cctv.camera_archives', 'stats_at') IS NULL
    ALTER TABLE cctv.camera_archives ADD stats_at datetime2 NULL;
GO

-- ============ 1c. STATISTIK REKAMAN PER KAMERA (Prompt 103 Tambahan A) ============
-- Satu baris per kamera: folder kamera + folder arsip aktifnya. Dihitung hosted service API sekali per
-- jam (Cctv:RecordingStatsMinutes) dari nama, ukuran, dan waktu file -- tidak saat halaman dibuka,
-- tidak lewat /list playback MediaMTX. UI hanya membaca tabel ini.
IF OBJECT_ID('cctv.camera_recording_stats','U') IS NULL
CREATE TABLE cctv.camera_recording_stats(
 camera_id int primary key
   constraint FK_cctv_camera_recording_stats_cameras foreign key references cctv.cameras(camera_id),
 total_bytes bigint not null constraint DF_cctv_camera_recording_stats_total_bytes default 0,   -- folder kamera + arsip
 file_count int not null constraint DF_cctv_camera_recording_stats_file_count default 0,
 archive_bytes bigint not null constraint DF_cctv_camera_recording_stats_archive_bytes default 0, -- bagian arsip dari total_bytes
 archive_files int not null constraint DF_cctv_camera_recording_stats_archive_files default 0,
 oldest_at datetime2 null,                  -- rekaman paling lama (WIB, dari nama file)
 newest_at datetime2 null,
 computed_at datetime2 not null,
 is_stale bit not null constraint DF_cctv_camera_recording_stats_is_stale default 0,  -- folder tak terjangkau di putaran terakhir
 last_error nvarchar(300) null,
 created_at datetime2 not null default sysdatetime(),
 created_by int not null,
 updated_at datetime2 null,
 updated_by int null,
 deleted_at datetime2 null,
 deleted_by int null
);
GO

-- ============ 2. TAUTAN KAMERA -> PRODUKSI ============
-- Kamera <-> resource (line/station) ATAU kamera <-> divisi; tepat satu terisi.
-- Dipakai tombol "Lihat CCTV" (Prompt 94): cari dari resource dulu, lalu divisi.
IF OBJECT_ID('cctv.camera_links','U') IS NULL
CREATE TABLE cctv.camera_links(
 camera_link_id int primary key identity(1,1),
 camera_id int not null
   constraint FK_cctv_camera_links_cameras foreign key references cctv.cameras(camera_id),
 resource_id int null
   constraint FK_cctv_camera_links_resources foreign key references dbo.resources(resource_id),
 division_id int null
   constraint FK_cctv_camera_links_divisions foreign key references dbo.divisions(division_id),
 created_at datetime2 not null default sysdatetime(),
 created_by int not null,
 updated_at datetime2 null,
 updated_by int null,
 deleted_at datetime2 null,
 deleted_by int null,
 constraint CK_cctv_camera_links_one_target check (
   (resource_id IS NOT NULL AND division_id IS NULL) OR
   (resource_id IS NULL AND division_id IS NOT NULL))
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_cctv_camera_links_resource' AND object_id = OBJECT_ID('cctv.camera_links'))
    CREATE UNIQUE INDEX UX_cctv_camera_links_resource ON cctv.camera_links(camera_id, resource_id)
        WHERE deleted_at IS NULL AND resource_id IS NOT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_cctv_camera_links_division' AND object_id = OBJECT_ID('cctv.camera_links'))
    CREATE UNIQUE INDEX UX_cctv_camera_links_division ON cctv.camera_links(camera_id, division_id)
        WHERE deleted_at IS NULL AND division_id IS NOT NULL;
GO

-- Pencarian kamera untuk sebuah transaksi (Prompt 94): dari resource / divisi.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_cctv_camera_links_resource_lookup' AND object_id = OBJECT_ID('cctv.camera_links'))
    CREATE INDEX IX_cctv_camera_links_resource_lookup ON cctv.camera_links(resource_id) INCLUDE (camera_id)
        WHERE deleted_at IS NULL AND resource_id IS NOT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_cctv_camera_links_division_lookup' AND object_id = OBJECT_ID('cctv.camera_links'))
    CREATE INDEX IX_cctv_camera_links_division_lookup ON cctv.camera_links(division_id) INCLUDE (camera_id)
        WHERE deleted_at IS NULL AND division_id IS NOT NULL;
GO

-- ============ 3. CATATAN KEJADIAN DI REKAMAN ============
-- Satu baris = satu kejadian di satu kamera pada satu detik (WIB). Dipakai Playback:
-- penanda garis waktu + daftar kejadian urut waktu. Lihat sql/cctv/alter_cctv_camera_notes.sql.
IF OBJECT_ID('cctv.camera_notes','U') IS NULL
CREATE TABLE cctv.camera_notes(
 note_id int primary key identity(1,1),
 camera_id int not null
   constraint FK_cctv_camera_notes_cameras foreign key references cctv.cameras(camera_id),
 event_at datetime2(0) not null,            -- WIB, ketelitian detik
 tag nvarchar(30) null,                     -- teks bebas pendek, mis. "Barang masuk"
 note nvarchar(500) not null,
 created_at datetime2 not null default sysdatetime(),
 created_by int not null,
 updated_at datetime2 null,
 updated_by int null,
 deleted_at datetime2 null,
 deleted_by int null
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_cctv_camera_notes_event_at' AND object_id = OBJECT_ID('cctv.camera_notes'))
    CREATE INDEX IX_cctv_camera_notes_event_at ON cctv.camera_notes(event_at) INCLUDE (camera_id)
        WHERE deleted_at IS NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_cctv_camera_notes_camera' AND object_id = OBJECT_ID('cctv.camera_notes'))
    CREATE INDEX IX_cctv_camera_notes_camera ON cctv.camera_notes(camera_id, event_at)
        WHERE deleted_at IS NULL;
GO

-- ============ 4. TV CCTV (Prompt 98) ============
-- TV (app Android TV) yang boleh menampilkan live CCTV tanpa login user. Server hanya
-- menyimpan SHA-256 rahasia perangkat. Lihat sql/cctv/alter_98_cctv_tv.sql.
IF OBJECT_ID('cctv.tv_devices','U') IS NULL
CREATE TABLE cctv.tv_devices(
 tv_id int primary key identity(1,1),
 device_uid varchar(32) not null,           -- GUID "N" dari app (32 hex)
 secret_hash char(64) not null,             -- SHA-256 rahasia perangkat (hex huruf kecil)
 display_code varchar(7) not null,          -- TV-XXXX, hanya untuk mencocokkan di layar
 name nvarchar(100) null,                   -- diisi admin saat menerima
 status varchar(10) not null
   constraint DF_cctv_tv_devices_status default 'PENDING'
   constraint CK_cctv_tv_devices_status check (status in ('PENDING', 'APPROVED', 'REJECTED', 'REVOKED')),
 is_active bit not null constraint DF_cctv_tv_devices_is_active default 1,
 allow_external bit not null constraint DF_cctv_tv_devices_allow_external default 0,
 layout varchar(3) not null
   constraint DF_cctv_tv_devices_layout default '2X2'
   constraint CK_cctv_tv_devices_layout check (layout in ('1', '1X2', '2X2', '3X3')),
 rotate_seconds int not null
   constraint DF_cctv_tv_devices_rotate_seconds default 15
   constraint CK_cctv_tv_devices_rotate_seconds check (rotate_seconds between 10 and 600),
 all_cameras bit not null constraint DF_cctv_tv_devices_all_cameras default 1,
 -- alter_98b: halaman berikutnya disiapkan 5 detik sebelum ganti; jalur video AUTO (WebRTC dulu) / HLS
 preload_next bit not null constraint DF_cctv_tv_devices_preload_next default 1,
 stream_mode varchar(4) not null
   constraint DF_cctv_tv_devices_stream_mode default 'AUTO'
   constraint CK_cctv_tv_devices_stream_mode check (stream_mode in ('AUTO', 'HLS')),
 -- alter_100: 1 = layout 2X2/3X3 diputar sebagai satu video gabungan (mosaik) dari server
 mosaic bit not null constraint DF_cctv_tv_devices_mosaic default 0,
 device_info nvarchar(200) null,            -- merek/model/versi Android dari app
 last_seen_at datetime2 null,
 last_ip varchar(45) null,
 last_network varchar(8) null
   constraint CK_cctv_tv_devices_last_network check (last_network in ('LAN', 'INTERNET')),
 requested_at datetime2 not null constraint DF_cctv_tv_devices_requested_at default sysdatetime(),
 decided_at datetime2 null,
 decided_by int null,
 created_at datetime2 not null default sysdatetime(),
 created_by int not null,
 updated_at datetime2 null,
 updated_by int null,
 deleted_at datetime2 null,
 deleted_by int null,
 constraint CK_cctv_tv_devices_uid check (len(device_uid) = 32 AND device_uid NOT LIKE '%[^0-9a-f]%'),
 constraint CK_cctv_tv_devices_code check (display_code LIKE 'TV-[A-Z0-9][A-Z0-9][A-Z0-9][A-Z0-9]')
);
GO

-- Database lama (tabel dibuat sebelum alter_98b) -- lihat sql/cctv/alter_98b_cctv_tv_options.sql.
IF EXISTS (SELECT 1 FROM sys.check_constraints
           WHERE name = 'CK_cctv_tv_devices_layout' AND parent_object_id = OBJECT_ID('cctv.tv_devices')
             AND definition NOT LIKE '%1X2%')
    ALTER TABLE cctv.tv_devices DROP CONSTRAINT CK_cctv_tv_devices_layout;
GO
IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
               WHERE name = 'CK_cctv_tv_devices_layout' AND parent_object_id = OBJECT_ID('cctv.tv_devices'))
    ALTER TABLE cctv.tv_devices ADD CONSTRAINT CK_cctv_tv_devices_layout
        CHECK (layout IN ('1', '1X2', '2X2', '3X3'));
GO
IF COL_LENGTH('cctv.tv_devices', 'preload_next') IS NULL
    ALTER TABLE cctv.tv_devices ADD preload_next bit NOT NULL
        CONSTRAINT DF_cctv_tv_devices_preload_next DEFAULT 1;
GO
IF COL_LENGTH('cctv.tv_devices', 'stream_mode') IS NULL
    ALTER TABLE cctv.tv_devices ADD stream_mode varchar(4) NOT NULL
        CONSTRAINT DF_cctv_tv_devices_stream_mode DEFAULT 'AUTO'
        CONSTRAINT CK_cctv_tv_devices_stream_mode CHECK (stream_mode IN ('AUTO', 'HLS'));
GO

-- Database lama (tabel dibuat sebelum alter_100) -- lihat sql/cctv/alter_100_cctv_tv_mosaic.sql.
IF COL_LENGTH('cctv.tv_devices', 'mosaic') IS NULL
    ALTER TABLE cctv.tv_devices ADD mosaic bit NOT NULL
        CONSTRAINT DF_cctv_tv_devices_mosaic DEFAULT 0;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_cctv_tv_devices_uid' AND object_id = OBJECT_ID('cctv.tv_devices'))
    CREATE UNIQUE INDEX UX_cctv_tv_devices_uid ON cctv.tv_devices(device_uid) WHERE deleted_at IS NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_cctv_tv_devices_code' AND object_id = OBJECT_ID('cctv.tv_devices'))
    CREATE UNIQUE INDEX UX_cctv_tv_devices_code ON cctv.tv_devices(display_code) WHERE deleted_at IS NULL;
GO

IF OBJECT_ID('cctv.tv_device_cameras','U') IS NULL
CREATE TABLE cctv.tv_device_cameras(
 tv_device_camera_id int primary key identity(1,1),
 tv_id int not null
   constraint FK_cctv_tv_device_cameras_tv foreign key references cctv.tv_devices(tv_id),
 camera_id int not null
   constraint FK_cctv_tv_device_cameras_cameras foreign key references cctv.cameras(camera_id),
 sort_order int not null default 0,
 created_at datetime2 not null default sysdatetime(),
 created_by int not null,
 updated_at datetime2 null,
 updated_by int null,
 deleted_at datetime2 null,
 deleted_by int null
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_cctv_tv_device_cameras' AND object_id = OBJECT_ID('cctv.tv_device_cameras'))
    CREATE UNIQUE INDEX UX_cctv_tv_device_cameras ON cctv.tv_device_cameras(tv_id, camera_id) WHERE deleted_at IS NULL;
GO
