/* =============================================================
   TMOS - Module CCTV (Prompt 103) - lokasi rekaman per kamera
   1. cctv.storages          : satu baris = satu lokasi rekaman (folder induk, mis. G:\rekaman)
   2. cctv.cameras.storage_id: lokasi rekaman kamera. NULL = ikut bawaan server (mediamtx.yml,
                               persis seperti sebelum Prompt 103 -- recordPath tidak disentuh)
   3. cctv.camera_archives   : rekaman lama per perpindahan lokasi. Folder lama diganti nama
                               <root>\<path>_arsip<N> lalu didaftarkan ke MediaMTX sebagai path
                               arsip (tanpa source, record: false) supaya tetap bisa diputar dan
                               dihapus MediaMTX sendiri saat masa simpannya habis.

   Aturan operasi file (lihat juga kepala create_schema_cctv.sql, aturan 7):
   API hanya boleh membuat folder induk lokasi, mengganti nama folder kamera jadi folder arsip,
   menghapus folder arsip yang SUDAH KOSONG, dan membaca sisa ruang. API tidak pernah membaca,
   menyalin, memindahkan, atau menghapus file rekaman -- itu tugas MediaMTX.

   Jalankan SEBELUM sql/cctv/sp_91_cctv_camera.sql dan sql/cctv/sp_103_cctv_storage.sql versi
   Prompt 103. Idempotent: aman dijalankan berulang. Tidak mengubah data kamera yang ada
   (semua kamera tetap storage_id NULL = bawaan server).
   ============================================================= */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

-- ============ 1. LOKASI REKAMAN ============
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
 -- X:\folder[\sub...], tanpa %, bukan akar drive saja (validasi lengkap di SP & API)
 constraint CK_cctv_storages_root_path check (root_path LIKE '[A-Za-z]:\_%' AND root_path NOT LIKE '%[%]%')
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_cctv_storages_root_path' AND object_id = OBJECT_ID('cctv.storages'))
    CREATE UNIQUE INDEX UX_cctv_storages_root_path ON cctv.storages(root_path) WHERE deleted_at IS NULL;
GO

-- ============ 2. LOKASI PER KAMERA ============
IF COL_LENGTH('cctv.cameras', 'storage_id') IS NULL
    ALTER TABLE cctv.cameras ADD storage_id int NULL
        CONSTRAINT FK_cctv_cameras_storages FOREIGN KEY REFERENCES cctv.storages(storage_id);
GO

-- ============ 3. ARSIP REKAMAN LAMA ============
-- status:
--   MENUNGGU       folder lama belum bisa diganti nama (file masih dipakai) -> diulang tiap sinkron
--   AKTIF          folder sudah jadi <path>_arsip<N>; path arsip dipastikan ada di MediaMTX
--   KEDALUWARSA    masa simpan habis, path arsip sudah dihapus, folder masih berisi file
--   SELESAI        path arsip dihapus dan folder arsip (kosong) sudah dihapus
--   BATAL          folder lama tidak jadi diarsip (kamera kembali ke lokasi itu / folder hilang)
--   TIDAK_DIDUKUNG pola recordPath lama bukan <root>\%path\<pola file> -> tidak diarsip
IF OBJECT_ID('cctv.camera_archives','U') IS NULL
CREATE TABLE cctv.camera_archives(
 archive_id int primary key identity(1,1),
 camera_id int not null
   constraint FK_cctv_camera_archives_cameras foreign key references cctv.cameras(camera_id),
 mtx_path nvarchar(50) not null,            -- path kamera saat pindah
 archive_no int not null,                   -- N, urut per kamera
 archive_path nvarchar(70) not null,        -- nama path arsip di MediaMTX: <mtx_path>_arsip<N>
 record_path nvarchar(400) not null,        -- pola recordPath LAMA (masih memuat %path)
 record_format varchar(10) null,            -- recordFormat lama (ikut didaftarkan ke path arsip)
 delete_after varchar(20) null,             -- recordDeleteAfter lama, apa adanya dari MediaMTX
 source_folder nvarchar(400) null,          -- folder kamera sebelum diganti nama
 archive_folder nvarchar(400) null,         -- folder arsip; NULL kalau pola tidak didukung
 from_storage_id int null                   -- lokasi asal; NULL = bawaan server
   constraint FK_cctv_camera_archives_from foreign key references cctv.storages(storage_id),
 to_storage_id int null                     -- lokasi tujuan; NULL = bawaan server
   constraint FK_cctv_camera_archives_to foreign key references cctv.storages(storage_id),
 moved_at datetime2 not null,
 expires_at datetime2 null,                 -- moved_at + recordDeleteAfter + 1 hari; NULL = tanpa kedaluwarsa
 status varchar(15) not null
   constraint DF_cctv_camera_archives_status default 'MENUNGGU'
   constraint CK_cctv_camera_archives_status check (status in
     ('MENUNGGU', 'AKTIF', 'KEDALUWARSA', 'SELESAI', 'BATAL', 'TIDAK_DIDUKUNG')),
 last_error nvarchar(300) null,             -- alasan terakhir (tanpa isi file)
 cleaned_at datetime2 null,                 -- waktu folder arsip selesai dibersihkan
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

/* =============================================================
   Tambahan A (1 Des 2026, 16.45) -- statistik rekaman & masa simpan per kamera
   4. cctv.cameras.retention_days : masa simpan (hari) per kamera. NULL = ikut bawaan server
                                    (recordDeleteAfter pathdefaults, tidak disentuh).
   5. cctv.camera_recording_stats : statistik rekaman per kamera (folder kamera + folder arsip),
                                    dihitung hosted service API sekali per jam dari NAMA, UKURAN, dan
                                    WAKTU file saja (isi file tidak pernah dibuka).
   6. cctv.camera_archives.stats_* : ukuran per folder arsip (total per lokasi asal).
   ============================================================= */

IF COL_LENGTH('cctv.cameras', 'retention_days') IS NULL
    ALTER TABLE cctv.cameras ADD retention_days int NULL
        CONSTRAINT CK_cctv_cameras_retention_days CHECK (retention_days BETWEEN 1 AND 365);
GO
IF COL_LENGTH('cctv.cameras', 'retention_updated_at') IS NULL
    ALTER TABLE cctv.cameras ADD retention_updated_at datetime2 NULL;   -- terisi = pernah diatur Terakarsa
GO
IF COL_LENGTH('cctv.cameras', 'retention_updated_by') IS NULL
    ALTER TABLE cctv.cameras ADD retention_updated_by int NULL;
GO

IF COL_LENGTH('cctv.camera_archives', 'stats_bytes') IS NULL
    ALTER TABLE cctv.camera_archives ADD stats_bytes bigint NULL;
GO
IF COL_LENGTH('cctv.camera_archives', 'stats_files') IS NULL
    ALTER TABLE cctv.camera_archives ADD stats_files int NULL;
GO
IF COL_LENGTH('cctv.camera_archives', 'stats_at') IS NULL
    ALTER TABLE cctv.camera_archives ADD stats_at datetime2 NULL;
GO

IF OBJECT_ID('cctv.camera_recording_stats','U') IS NULL
CREATE TABLE cctv.camera_recording_stats(
 camera_id int primary key
   constraint FK_cctv_camera_recording_stats_cameras foreign key references cctv.cameras(camera_id),
 total_bytes bigint not null constraint DF_cctv_camera_recording_stats_total_bytes default 0,   -- folder kamera + arsip
 file_count int not null constraint DF_cctv_camera_recording_stats_file_count default 0,
 archive_bytes bigint not null constraint DF_cctv_camera_recording_stats_archive_bytes default 0, -- bagian arsip dari total_bytes
 archive_files int not null constraint DF_cctv_camera_recording_stats_archive_files default 0,
 oldest_at datetime2 null,                  -- rekaman paling lama (WIB, dari nama file)
 newest_at datetime2 null,                  -- rekaman paling baru
 computed_at datetime2 not null,            -- waktu dihitung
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
