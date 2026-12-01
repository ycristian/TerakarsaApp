/* =============================================================
   TMOS - Module CCTV (Prompt 101) - Kamera MediaMTX dari database
   Tambah kolom pembentuk source RTSP ke cctv.cameras:
     rtsp_port, rtsp_user, rtsp_channel, rtsp_secret (TERENKRIPSI),
     rtsp_secret_updated_at/by, mtx_extra_json.

   rtsp_secret = kode verifikasi kamera, AES-GCM (nonce 12 byte + tag 16 byte +
   ciphertext) dengan kunci Cctv:CameraSecretKey di server API. Kunci TIDAK
   pernah disimpan di database. Tidak ada kolom kode dalam bentuk teks biasa.

   Semua kolom nullable / punya default -> baris lama tetap valid, kamera lama
   tetap memakai source dari mediamtx.yml sampai kodenya diisi (impor / form).

   Jalankan SEBELUM sql/cctv/sp_91_cctv_camera.sql versi Prompt 101.
   Idempotent: aman dijalankan berulang.
   ============================================================= */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH('cctv.cameras', 'rtsp_port') IS NULL
    ALTER TABLE cctv.cameras ADD rtsp_port int NOT NULL
        CONSTRAINT DF_cctv_cameras_rtsp_port DEFAULT 554
        CONSTRAINT CK_cctv_cameras_rtsp_port CHECK (rtsp_port BETWEEN 1 AND 65535);
GO
IF COL_LENGTH('cctv.cameras', 'rtsp_user') IS NULL
    ALTER TABLE cctv.cameras ADD rtsp_user nvarchar(64) NULL;      -- kosong = 'admin' saat dipakai
GO
IF COL_LENGTH('cctv.cameras', 'rtsp_channel') IS NULL
    ALTER TABLE cctv.cameras ADD rtsp_channel int NOT NULL
        CONSTRAINT DF_cctv_cameras_rtsp_channel DEFAULT 1
        CONSTRAINT CK_cctv_cameras_rtsp_channel CHECK (rtsp_channel BETWEEN 1 AND 999);
GO
IF COL_LENGTH('cctv.cameras', 'rtsp_secret') IS NULL
    ALTER TABLE cctv.cameras ADD rtsp_secret varbinary(512) NULL;  -- TERENKRIPSI, lihat kepala file
GO
IF COL_LENGTH('cctv.cameras', 'rtsp_secret_updated_at') IS NULL
    ALTER TABLE cctv.cameras ADD rtsp_secret_updated_at datetime2 NULL;
GO
IF COL_LENGTH('cctv.cameras', 'rtsp_secret_updated_by') IS NULL
    ALTER TABLE cctv.cameras ADD rtsp_secret_updated_by int NULL;
GO
IF COL_LENGTH('cctv.cameras', 'mtx_extra_json') IS NULL
    ALTER TABLE cctv.cameras ADD mtx_extra_json nvarchar(max) NULL; -- setting path selain source (hasil impor)
GO
