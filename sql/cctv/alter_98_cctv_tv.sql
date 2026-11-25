/* =============================================================
   TMOS - Module CCTV (Prompt 98) - TV CCTV
   Tabel baru schema cctv:
     cctv.tv_devices        : satu baris = satu TV (app Android TV / browser uji)
     cctv.tv_device_cameras : kamera pilihan per TV (dipakai hanya kalau all_cameras = 0)

   Keamanan:
     - TV punya ID (device_uid) + rahasia. Server HANYA menyimpan SHA-256 rahasia
       (secret_hash, hex). Rahasia asli tidak pernah disimpan / dikirim balik.
     - TV baru bisa tampil setelah status APPROVED (diterima admin ber-module CCTV).

   created_by baris yang dibuat TV = user sistem stasiun (Station:SystemUserId),
   sama dengan perangkat stasiun. decided_by / updated_by dari admin = user id.

   Urutan jalan manual:
     1. script ini
     2. sql/cctv/sp_98_cctv_tv.sql

   Idempotent: tiap objek dicek dulu. Tabel yang sama juga ada di
   sql/cctv/create_schema_cctv.sql (canonical).
   ============================================================= */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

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
   constraint CK_cctv_tv_devices_layout check (layout in ('1', '2X2', '3X3')),
 rotate_seconds int not null
   constraint DF_cctv_tv_devices_rotate_seconds default 15
   constraint CK_cctv_tv_devices_rotate_seconds check (rotate_seconds between 10 and 600),
 all_cameras bit not null constraint DF_cctv_tv_devices_all_cameras default 1,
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
