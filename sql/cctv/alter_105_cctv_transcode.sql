/* =============================================================
   TMOS - Module CCTV (Prompt 105) - transcode live H.265 -> H.264 per kamera
   Tambah kolom ke cctv.cameras:
     transcode_h264 bit NOT NULL default 0
       1 = API memasang runOnAvailable (ffmpeg) di path kamera; hasilnya path "<path>_h264" yang
           dipakai live view browser / TV. Perintah ffmpeg dibentuk API (CctvTranscode.cs).
       0 = runOnAvailable transcode dilepas dari path; live view memakai path asli.
     Rekaman tidak terpengaruh (selalu dari path asli).

   Data lama: perintah transcode disimpan sebagai teks jadi di mtx_extra_json (runOnReady /
   runOnAvailable yang menulis ke "<path>_h264"). Kamera seperti itu (3 Des 2026: cam8_85 dan
   cam8_87, keputusan owner: keduanya tetap di-transcode) ditandai transcode_h264 = 1, lalu keempat
   field itu dibuang dari mtx_extra_json -- field lain di JSON tetap.

   Jalankan SEBELUM sql/cctv/sp_91_cctv_camera.sql versi Prompt 105.
   Idempotent: aman dijalankan berulang (toggle yang sudah dimatikan user tidak dinyalakan lagi,
   karena field lamanya sudah tidak ada di mtx_extra_json).
   ============================================================= */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH('cctv.cameras', 'transcode_h264') IS NULL
    ALTER TABLE cctv.cameras ADD transcode_h264 bit NOT NULL
        CONSTRAINT DF_cctv_cameras_transcode_h264 DEFAULT 0;
GO

-- Pindahkan perintah transcode lama dari mtx_extra_json ke kolom transcode_h264.
UPDATE c
SET transcode_h264 = 1,
    mtx_extra_json = NULLIF(JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(JSON_MODIFY(c.mtx_extra_json,
                         '$.runOnAvailable', NULL), '$.runOnAvailableRestart', NULL),
                         '$.runOnReady', NULL), '$.runOnReadyRestart', NULL), N'{}'),
    updated_at = SYSDATETIME()
FROM cctv.cameras c
WHERE c.deleted_at IS NULL
  AND ISJSON(c.mtx_extra_json) = 1
  AND CHARINDEX(N'/' + c.mtx_path + N'_h264',
                ISNULL(JSON_VALUE(c.mtx_extra_json, '$.runOnAvailable'), N'') + N' '
                + ISNULL(JSON_VALUE(c.mtx_extra_json, '$.runOnReady'), N'')) > 0;
GO

SELECT camera_id, name, mtx_path, transcode_h264, mtx_extra_json
FROM cctv.cameras
WHERE deleted_at IS NULL AND transcode_h264 = 1
ORDER BY mtx_path;
GO
