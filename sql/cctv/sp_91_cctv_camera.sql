/* =============================================================
   TMOS - Module CCTV (Prompt 91) - Stored procedure master kamera
   cctv.SIS_Camera_Manage   : CREATE | UPDATE | DELETE | SYNC_ADD | SET_LINKS | IMPORT_SOURCE
   cctv.SIS_Camera_List     : daftar kamera + ringkasan tautan
   cctv.SIS_Camera_Get      : detail (result set 1) + tautan (result set 2)
   cctv.SIS_Camera_Lookup   : resource & divisi hidup untuk form
   cctv.SIS_Camera_SyncList : KHUSUS sinkron path MediaMTX di API (Prompt 101)

   Prompt 97: kolom record_quality (SUB | MAIN) ikut di CREATE/UPDATE/List/Get.
   Jalankan sql/cctv/alter_97_cctv_record_quality.sql lebih dulu.

   Prompt 101: kolom rtsp_port / rtsp_channel / rtsp_user / rtsp_secret / mtx_extra_json.
   SP baca untuk UI (List, Get) TIDAK mengembalikan rtsp_secret maupun rtsp_user --
   hanya HasRtspSecret (bit). Data lengkap hanya dari SIS_Camera_SyncList.
   rtsp_secret sudah terenkripsi oleh API (SP tidak pernah melihat kode asli).
   Jalankan sql/cctv/alter_101_cctv_camera_source.sql lebih dulu.

   Prompt 102: kolom lens_type (NORMAL | FISHEYE) ikut di CREATE/UPDATE/List/Get; aksi baru
   SET_FISHEYE menyimpan fisheye_json (NULL = bawaan). Isi JSON divalidasi API
   (CctvFisheye.TryParse) -- SP memastikan JSON valid & kamera fisheye.
   Jalankan sql/cctv/alter_102_cctv_fisheye.sql lebih dulu.

   Prompt 103: kolom storage_id (lokasi rekaman; NULL = bawaan server). @StorageId di CREATE/UPDATE:
   NULL = tidak diubah, 0 = bawaan server, >0 = lokasi. Aksi baru SET_STORAGE (pindah banyak kamera
   sekaligus, @CameraIds JSON array). List/Get membawa StorageId + StorageName; SyncList membawa
   StorageRoot + result set 3 (semua folder lokasi, termasuk yang sudah dihapus).
   Prompt 103 Tambahan A: retention_days (masa simpan per kamera; NULL = bawaan server). @RetentionDays di
   CREATE/UPDATE: NULL = tidak diubah, 0 = bawaan server, 1-365 = hari. Aksi baru SET_RETENTION (banyak
   kamera). List/Get membawa RetentionDays + statistik rekaman (cctv.camera_recording_stats); SyncList
   membawa RetentionDays + RetentionEverSet.
   Jalankan sql/cctv/alter_103_cctv_storage.sql lebih dulu.

   Prompt 105: transcode_h264 (live H.265 -> H.264). @TranscodeH264 di CREATE/UPDATE: NULL = tidak diubah
   (CREATE: 0). List/Get/SyncList membawa TranscodeH264.
   Jalankan sql/cctv/alter_105_cctv_transcode.sql lebih dulu.

   Hanya MEMBACA dbo.resources & dbo.divisions.
   Idempotent: CREATE OR ALTER.
   ============================================================= */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER PROCEDURE cctv.SIS_Camera_Manage
    @Action      VARCHAR(20),          -- CREATE | UPDATE | DELETE | SYNC_ADD | SET_LINKS | IMPORT_SOURCE | SET_FISHEYE | SET_STORAGE | SET_RETENTION
    @CameraId    INT = NULL,
    @Name        NVARCHAR(100) = NULL,
    @Area        NVARCHAR(50) = NULL,
    @MtxPath     NVARCHAR(50) = NULL,
    @IpAddress   NVARCHAR(45) = NULL,
    @SerialNo    NVARCHAR(30) = NULL,
    @NvrChannel  INT = NULL,
    @SortOrder   INT = NULL,
    @IsVisible   BIT = NULL,
    @Note        NVARCHAR(200) = NULL,
    @RecordQuality VARCHAR(10) = NULL, -- Prompt 97: SUB | MAIN; NULL di UPDATE = tidak diubah
    @ResourceIds NVARCHAR(MAX) = NULL, -- SET_LINKS: id dipisah koma, boleh kosong
    @DivisionIds NVARCHAR(MAX) = NULL, -- SET_LINKS: id dipisah koma, boleh kosong
    -- Prompt 101: pembentuk source RTSP. NULL di UPDATE = tidak diubah.
    @RtspPort    INT = NULL,
    @RtspChannel INT = NULL,
    @RtspUser    NVARCHAR(64) = NULL,
    @RtspSecret  VARBINARY(512) = NULL, -- sudah terenkripsi oleh API
    @MtxExtraJson NVARCHAR(MAX) = NULL, -- IMPORT_SOURCE saja
    -- Prompt 102
    @LensType    VARCHAR(10) = NULL,    -- NORMAL | FISHEYE; NULL di UPDATE = tidak diubah
    @FisheyeJson NVARCHAR(MAX) = NULL,  -- SET_FISHEYE saja; NULL = kembali ke bawaan
    -- Prompt 103
    @StorageId   INT = NULL,            -- NULL = tidak diubah, 0 = bawaan server, >0 = lokasi
    @CameraIds   NVARCHAR(MAX) = NULL,  -- SET_STORAGE / SET_RETENTION: JSON array id kamera, mis. [3,7,9]
    @RetentionDays INT = NULL,          -- Tambahan A: NULL = tidak diubah, 0 = bawaan server, 1-365 = hari
    @TranscodeH264 BIT = NULL,          -- Prompt 105: NULL = tidak diubah (CREATE: 0)
    @UserId      INT = NULL
AS
BEGIN
    SET NOCOUNT ON;

    SET @Name      = NULLIF(LTRIM(RTRIM(ISNULL(@Name, N''))), N'');
    SET @Area      = NULLIF(LTRIM(RTRIM(ISNULL(@Area, N''))), N'');
    SET @MtxPath   = NULLIF(LTRIM(RTRIM(ISNULL(@MtxPath, N''))), N'');
    SET @IpAddress = NULLIF(LTRIM(RTRIM(ISNULL(@IpAddress, N''))), N'');
    SET @SerialNo  = NULLIF(LTRIM(RTRIM(ISNULL(@SerialNo, N''))), N'');
    SET @Note      = NULLIF(LTRIM(RTRIM(ISNULL(@Note, N''))), N'');
    SET @RecordQuality = NULLIF(UPPER(LTRIM(RTRIM(ISNULL(@RecordQuality, '')))), '');
    SET @RtspUser  = NULLIF(LTRIM(RTRIM(ISNULL(@RtspUser, N''))), N'');
    SET @MtxExtraJson = NULLIF(LTRIM(RTRIM(ISNULL(@MtxExtraJson, N''))), N'');
    SET @LensType  = NULLIF(UPPER(LTRIM(RTRIM(ISNULL(@LensType, '')))), '');
    SET @FisheyeJson = NULLIF(LTRIM(RTRIM(ISNULL(@FisheyeJson, N''))), N'');
    IF DATALENGTH(@RtspSecret) = 0 SET @RtspSecret = NULL;

    IF @UserId IS NULL
    BEGIN
        RAISERROR('User wajib diisi.', 16, 1);
        RETURN;
    END

    -- ---------- SYNC_ADD: path dari server MediaMTX ----------
    -- Path yang sudah ada (atau tidak valid) dilewati TANPA error -> Value = 0.
    IF @Action = 'SYNC_ADD'
    BEGIN
        IF @MtxPath IS NULL OR @MtxPath LIKE N'%[^A-Za-z0-9_-]%'
           OR EXISTS (SELECT 1 FROM cctv.cameras WHERE mtx_path = @MtxPath AND deleted_at IS NULL)
        BEGIN
            SELECT CAST(0 AS INT) AS Value;
            RETURN;
        END

        INSERT INTO cctv.cameras (name, mtx_path, sort_order, is_visible, created_by)
        VALUES (@MtxPath, @MtxPath,
                ISNULL((SELECT MAX(sort_order) FROM cctv.cameras WHERE deleted_at IS NULL), 0) + 1,
                1, @UserId);

        SELECT CAST(SCOPE_IDENTITY() AS INT) AS Value;
        RETURN;
    END

    -- ---------- Prompt 103: lokasi rekaman (CREATE / UPDATE / SET_STORAGE) ----------
    IF @StorageId IS NOT NULL AND @StorageId < 0
    BEGIN
        RAISERROR('Lokasi rekaman tidak valid.', 16, 1);
        RETURN;
    END

    IF @StorageId > 0 AND @Action IN ('CREATE', 'UPDATE', 'SET_STORAGE')
       AND NOT EXISTS (SELECT 1 FROM cctv.storages WHERE storage_id = @StorageId AND deleted_at IS NULL)
    BEGIN
        RAISERROR('Lokasi rekaman tidak ditemukan atau sudah dihapus.', 16, 1);
        RETURN;
    END

    -- ---------- Prompt 103: SET_STORAGE -- pindahkan banyak kamera sekaligus ----------
    -- @StorageId 0 = bawaan server. Value = jumlah kamera yang lokasinya benar-benar berubah.
    IF @Action = 'SET_STORAGE'
    BEGIN
        IF @StorageId IS NULL
        BEGIN
            RAISERROR('Pilih lokasi rekaman.', 16, 1);
            RETURN;
        END

        IF @CameraIds IS NULL OR ISJSON(@CameraIds) <> 1
           OR EXISTS (SELECT 1 FROM OPENJSON(@CameraIds) WHERE TRY_CAST(value AS INT) IS NULL)
        BEGIN
            RAISERROR('Daftar kamera tidak valid.', 16, 1);
            RETURN;
        END

        DECLARE @ids TABLE (id INT PRIMARY KEY);
        INSERT INTO @ids (id)
        SELECT DISTINCT TRY_CAST(value AS INT) FROM OPENJSON(@CameraIds);

        IF NOT EXISTS (SELECT 1 FROM @ids)
        BEGIN
            RAISERROR('Pilih minimal satu kamera.', 16, 1);
            RETURN;
        END

        IF EXISTS (SELECT 1 FROM @ids x
                   WHERE NOT EXISTS (SELECT 1 FROM cctv.cameras c WHERE c.camera_id = x.id AND c.deleted_at IS NULL))
        BEGIN
            RAISERROR('Ada kamera yang tidak ditemukan atau sudah dihapus.', 16, 1);
            RETURN;
        END

        UPDATE c
        SET storage_id = NULLIF(@StorageId, 0),
            updated_at = SYSDATETIME(),
            updated_by = @UserId
        FROM cctv.cameras c
        JOIN @ids x ON x.id = c.camera_id
        WHERE ISNULL(c.storage_id, 0) <> @StorageId;

        SELECT @@ROWCOUNT AS Value;
        RETURN;
    END

    -- ---------- Tambahan A: masa simpan (CREATE / UPDATE / SET_RETENTION) ----------
    IF @RetentionDays IS NOT NULL AND (@RetentionDays < 0 OR @RetentionDays > 365)
    BEGIN
        RAISERROR('Masa simpan harus 1 sampai 365 hari (kosong = bawaan server).', 16, 1);
        RETURN;
    END

    -- SET_RETENTION: banyak kamera sekaligus. @RetentionDays 0 = bawaan server.
    -- Value = jumlah kamera yang masa simpannya benar-benar berubah.
    IF @Action = 'SET_RETENTION'
    BEGIN
        IF @RetentionDays IS NULL
        BEGIN
            RAISERROR('Isi masa simpan (hari) atau pilih bawaan server.', 16, 1);
            RETURN;
        END

        IF @CameraIds IS NULL OR ISJSON(@CameraIds) <> 1
           OR EXISTS (SELECT 1 FROM OPENJSON(@CameraIds) WHERE TRY_CAST(value AS INT) IS NULL)
        BEGIN
            RAISERROR('Daftar kamera tidak valid.', 16, 1);
            RETURN;
        END

        DECLARE @rids TABLE (id INT PRIMARY KEY);
        INSERT INTO @rids (id)
        SELECT DISTINCT TRY_CAST(value AS INT) FROM OPENJSON(@CameraIds);

        IF NOT EXISTS (SELECT 1 FROM @rids)
        BEGIN
            RAISERROR('Pilih minimal satu kamera.', 16, 1);
            RETURN;
        END

        IF EXISTS (SELECT 1 FROM @rids x
                   WHERE NOT EXISTS (SELECT 1 FROM cctv.cameras c WHERE c.camera_id = x.id AND c.deleted_at IS NULL))
        BEGIN
            RAISERROR('Ada kamera yang tidak ditemukan atau sudah dihapus.', 16, 1);
            RETURN;
        END

        UPDATE c
        SET retention_days       = NULLIF(@RetentionDays, 0),
            retention_updated_at = SYSDATETIME(),
            retention_updated_by = @UserId,
            updated_at           = SYSDATETIME(),
            updated_by           = @UserId
        FROM cctv.cameras c
        JOIN @rids x ON x.id = c.camera_id
        WHERE ISNULL(c.retention_days, 0) <> @RetentionDays;

        SELECT @@ROWCOUNT AS Value;
        RETURN;
    END

    -- ---------- validasi bersama CREATE / UPDATE ----------
    IF @Action IN ('CREATE', 'UPDATE')
    BEGIN
        IF @Name IS NULL
        BEGIN
            RAISERROR('Nama kamera wajib diisi.', 16, 1);
            RETURN;
        END

        IF @NvrChannel IS NOT NULL AND @NvrChannel < 0
        BEGIN
            RAISERROR('Channel NVR tidak boleh minus.', 16, 1);
            RETURN;
        END

        IF @RecordQuality IS NOT NULL AND @RecordQuality NOT IN ('SUB', 'MAIN')
        BEGIN
            RAISERROR('Kualitas rekaman harus Sub atau Main.', 16, 1);
            RETURN;
        END

        IF @LensType IS NOT NULL AND @LensType NOT IN ('NORMAL', 'FISHEYE')
        BEGIN
            RAISERROR('Jenis lensa harus Biasa atau Fisheye 360.', 16, 1);
            RETURN;
        END
    END

    -- ---------- Prompt 101: validasi pembentuk source RTSP ----------
    IF @Action IN ('CREATE', 'UPDATE', 'IMPORT_SOURCE')
    BEGIN
        IF @RtspPort IS NOT NULL AND (@RtspPort < 1 OR @RtspPort > 65535)
        BEGIN
            RAISERROR('Port RTSP harus 1 sampai 65535.', 16, 1);
            RETURN;
        END

        IF @RtspChannel IS NOT NULL AND (@RtspChannel < 1 OR @RtspChannel > 999)
        BEGIN
            RAISERROR('Channel kamera harus 1 sampai 999.', 16, 1);
            RETURN;
        END

        -- IP dipakai membentuk URL source: hanya huruf/angka/titik/tanda hubung. Dicek saat nilainya
        -- berubah saja, supaya data lama yang belum rapi tidak menghalangi simpan field lain.
        IF @IpAddress IS NOT NULL AND @IpAddress LIKE N'%[^0-9A-Za-z.-]%'
           AND (@Action <> 'UPDATE'
                OR ISNULL((SELECT ip_address FROM cctv.cameras WHERE camera_id = @CameraId), N'') <> @IpAddress)
        BEGIN
            RAISERROR('IP kamera hanya boleh berisi angka, huruf, titik, dan tanda hubung (mis. 192.168.8.78).', 16, 1);
            RETURN;
        END

        IF @RtspUser IS NOT NULL AND (@RtspUser LIKE N'%[:@/]%' OR @RtspUser LIKE N'% %')
        BEGIN
            RAISERROR('User RTSP tidak boleh berisi spasi, titik dua, @, atau garis miring.', 16, 1);
            RETURN;
        END
    END

    IF @Action = 'CREATE'
    BEGIN
        IF @MtxPath IS NULL
        BEGIN
            RAISERROR('Path MediaMTX wajib diisi.', 16, 1);
            RETURN;
        END

        IF @MtxPath LIKE N'%[^A-Za-z0-9_-]%'
        BEGIN
            RAISERROR('Path hanya boleh berisi huruf, angka, garis bawah (_), dan tanda hubung (-).', 16, 1);
            RETURN;
        END

        IF EXISTS (SELECT 1 FROM cctv.cameras WHERE mtx_path = @MtxPath AND deleted_at IS NULL)
        BEGIN
            RAISERROR('Path "%s" sudah dipakai kamera lain.', 16, 1, @MtxPath);
            RETURN;
        END

        INSERT INTO cctv.cameras (name, area, mtx_path, ip_address, serial_no, nvr_channel,
                                  sort_order, is_visible, note, record_quality,
                                  record_quality_updated_at, record_quality_updated_by,
                                  rtsp_port, rtsp_channel, rtsp_user, rtsp_secret,
                                  rtsp_secret_updated_at, rtsp_secret_updated_by, lens_type, storage_id,
                                  retention_days, retention_updated_at, retention_updated_by,
                                  transcode_h264, created_by)
        VALUES (@Name, @Area, @MtxPath, @IpAddress, @SerialNo, @NvrChannel,
                ISNULL(@SortOrder, 0), ISNULL(@IsVisible, 1), @Note, ISNULL(@RecordQuality, 'SUB'),
                CASE WHEN @RecordQuality = 'MAIN' THEN SYSDATETIME() END,
                CASE WHEN @RecordQuality = 'MAIN' THEN @UserId END,
                ISNULL(@RtspPort, 554), ISNULL(@RtspChannel, 1), @RtspUser, @RtspSecret,
                CASE WHEN @RtspSecret IS NOT NULL THEN SYSDATETIME() END,
                CASE WHEN @RtspSecret IS NOT NULL THEN @UserId END,
                ISNULL(@LensType, 'NORMAL'), NULLIF(@StorageId, 0),
                NULLIF(@RetentionDays, 0),
                CASE WHEN ISNULL(@RetentionDays, 0) > 0 THEN SYSDATETIME() END,
                CASE WHEN ISNULL(@RetentionDays, 0) > 0 THEN @UserId END,
                ISNULL(@TranscodeH264, 0), @UserId);

        SELECT CAST(SCOPE_IDENTITY() AS INT) AS Value;
        RETURN;
    END

    -- Aksi di bawah ini butuh kamera hidup.
    IF NOT EXISTS (SELECT 1 FROM cctv.cameras WHERE camera_id = @CameraId AND deleted_at IS NULL)
    BEGIN
        RAISERROR('Kamera tidak ditemukan.', 16, 1);
        RETURN;
    END

    -- Path TIDAK ikut diubah di UPDATE: path hanya diisi saat tambah manual / sync.
    IF @Action = 'UPDATE'
    BEGIN
        UPDATE cctv.cameras
        SET name        = @Name,
            area        = @Area,
            ip_address  = @IpAddress,
            serial_no   = @SerialNo,
            nvr_channel = @NvrChannel,
            sort_order  = ISNULL(@SortOrder, sort_order),
            is_visible  = ISNULL(@IsVisible, is_visible),
            note        = @Note,
            -- Prompt 97: jejak ganti kualitas hanya diisi kalau nilainya benar-benar berubah.
            record_quality = ISNULL(@RecordQuality, record_quality),
            record_quality_updated_at = CASE WHEN @RecordQuality IS NOT NULL AND @RecordQuality <> record_quality
                                             THEN SYSDATETIME() ELSE record_quality_updated_at END,
            record_quality_updated_by = CASE WHEN @RecordQuality IS NOT NULL AND @RecordQuality <> record_quality
                                             THEN @UserId ELSE record_quality_updated_by END,
            -- Prompt 101: NULL = tidak diubah (mis. seret urutan di Live, user tanpa module CCTV_KODE).
            rtsp_port    = ISNULL(@RtspPort, rtsp_port),
            rtsp_channel = ISNULL(@RtspChannel, rtsp_channel),
            rtsp_user    = ISNULL(@RtspUser, rtsp_user),
            rtsp_secret  = ISNULL(@RtspSecret, rtsp_secret),
            rtsp_secret_updated_at = CASE WHEN @RtspSecret IS NOT NULL THEN SYSDATETIME() ELSE rtsp_secret_updated_at END,
            rtsp_secret_updated_by = CASE WHEN @RtspSecret IS NOT NULL THEN @UserId ELSE rtsp_secret_updated_by END,
            -- Prompt 102: NULL = tidak diubah. fisheye_json dibiarkan saat jadi NORMAL (kembali ke
            -- FISHEYE = arah lama kembali).
            lens_type   = ISNULL(@LensType, lens_type),
            -- Prompt 103: NULL = tidak diubah, 0 = bawaan server.
            storage_id  = CASE WHEN @StorageId IS NULL THEN storage_id ELSE NULLIF(@StorageId, 0) END,
            -- Tambahan A: NULL = tidak diubah, 0 = bawaan server. Jejak hanya kalau nilainya berubah.
            retention_days = CASE WHEN @RetentionDays IS NULL THEN retention_days ELSE NULLIF(@RetentionDays, 0) END,
            retention_updated_at = CASE WHEN @RetentionDays IS NOT NULL AND ISNULL(retention_days, 0) <> @RetentionDays
                                        THEN SYSDATETIME() ELSE retention_updated_at END,
            retention_updated_by = CASE WHEN @RetentionDays IS NOT NULL AND ISNULL(retention_days, 0) <> @RetentionDays
                                        THEN @UserId ELSE retention_updated_by END,
            -- Prompt 105: NULL = tidak diubah (mis. seret urutan di Live).
            transcode_h264 = ISNULL(@TranscodeH264, transcode_h264),
            updated_at  = SYSDATETIME(),
            updated_by  = @UserId
        WHERE camera_id = @CameraId;

        SELECT @CameraId AS Value;
        RETURN;
    END

    -- ---------- Prompt 102: SET_FISHEYE -- simpan "Atur 5 arah" (NULL = kembali ke bawaan) ----------
    -- Isi (5 arah, rentang angka) divalidasi API; di sini hanya JSON valid & kamera fisheye.
    IF @Action = 'SET_FISHEYE'
    BEGIN
        IF @FisheyeJson IS NOT NULL AND ISJSON(@FisheyeJson) = 0
        BEGIN
            RAISERROR('Pengaturan fisheye bukan JSON yang valid.', 16, 1);
            RETURN;
        END

        IF NOT EXISTS (SELECT 1 FROM cctv.cameras WHERE camera_id = @CameraId AND lens_type = 'FISHEYE')
        BEGIN
            RAISERROR('Kamera ini bukan Fisheye 360. Simpan jenis lensa Fisheye dulu.', 16, 1);
            RETURN;
        END

        UPDATE cctv.cameras
        SET fisheye_json = @FisheyeJson,
            updated_at   = SYSDATETIME(),
            updated_by   = @UserId
        WHERE camera_id = @CameraId;

        SELECT @CameraId AS Value;
        RETURN;
    END

    -- ---------- Prompt 101: IMPORT_SOURCE -- hasil urai source MediaMTX yang sedang jalan ----------
    -- Hanya untuk kamera yang BELUM punya kode (kode tersimpan tidak pernah ditimpa impor) -> Value = 0.
    -- ip_address DITIMPA dengan host dari source (IP yang benar); record_quality TIDAK diubah.
    IF @Action = 'IMPORT_SOURCE'
    BEGIN
        IF EXISTS (SELECT 1 FROM cctv.cameras WHERE camera_id = @CameraId AND rtsp_secret IS NOT NULL)
        BEGIN
            SELECT CAST(0 AS INT) AS Value;
            RETURN;
        END

        IF @IpAddress IS NULL OR @RtspSecret IS NULL OR @RtspPort IS NULL OR @RtspChannel IS NULL
        BEGIN
            RAISERROR('Data impor tidak lengkap (IP, port, channel, kode).', 16, 1);
            RETURN;
        END

        IF @MtxExtraJson IS NOT NULL AND ISJSON(@MtxExtraJson) = 0
        BEGIN
            RAISERROR('Setting tambahan path bukan JSON yang valid.', 16, 1);
            RETURN;
        END

        UPDATE cctv.cameras
        SET ip_address   = @IpAddress,
            rtsp_port    = @RtspPort,
            rtsp_channel = @RtspChannel,
            rtsp_user    = @RtspUser,
            rtsp_secret  = @RtspSecret,
            rtsp_secret_updated_at = SYSDATETIME(),
            rtsp_secret_updated_by = @UserId,
            mtx_extra_json = @MtxExtraJson,
            updated_at   = SYSDATETIME(),
            updated_by   = @UserId
        WHERE camera_id = @CameraId AND rtsp_secret IS NULL;

        SELECT CASE WHEN @@ROWCOUNT > 0 THEN @CameraId ELSE 0 END AS Value;
        RETURN;
    END

    IF @Action = 'DELETE'
    BEGIN
        BEGIN TRAN;

        UPDATE cctv.camera_links
        SET deleted_at = SYSDATETIME(), deleted_by = @UserId
        WHERE camera_id = @CameraId AND deleted_at IS NULL;

        UPDATE cctv.cameras
        SET deleted_at = SYSDATETIME(), deleted_by = @UserId
        WHERE camera_id = @CameraId;

        COMMIT;

        SELECT @CameraId AS Value;
        RETURN;
    END

    -- ---------- SET_LINKS: ganti seluruh tautan satu kamera ----------
    IF @Action = 'SET_LINKS'
    BEGIN
        DECLARE @res TABLE (id INT PRIMARY KEY);
        DECLARE @div TABLE (id INT PRIMARY KEY);

        IF EXISTS (SELECT 1 FROM STRING_SPLIT(ISNULL(@ResourceIds, N''), N',')
                   WHERE LTRIM(RTRIM(value)) <> N'' AND TRY_CAST(LTRIM(RTRIM(value)) AS INT) IS NULL)
           OR EXISTS (SELECT 1 FROM STRING_SPLIT(ISNULL(@DivisionIds, N''), N',')
                      WHERE LTRIM(RTRIM(value)) <> N'' AND TRY_CAST(LTRIM(RTRIM(value)) AS INT) IS NULL)
        BEGIN
            RAISERROR('Daftar station / divisi tidak valid.', 16, 1);
            RETURN;
        END

        INSERT INTO @res (id)
        SELECT DISTINCT TRY_CAST(LTRIM(RTRIM(value)) AS INT)
        FROM STRING_SPLIT(ISNULL(@ResourceIds, N''), N',')
        WHERE LTRIM(RTRIM(value)) <> N'';

        INSERT INTO @div (id)
        SELECT DISTINCT TRY_CAST(LTRIM(RTRIM(value)) AS INT)
        FROM STRING_SPLIT(ISNULL(@DivisionIds, N''), N',')
        WHERE LTRIM(RTRIM(value)) <> N'';

        IF EXISTS (SELECT 1 FROM @res x
                   WHERE NOT EXISTS (SELECT 1 FROM dbo.resources r
                                     WHERE r.resource_id = x.id AND r.deleted_at IS NULL))
        BEGIN
            RAISERROR('Ada station / line yang tidak ditemukan atau sudah dihapus.', 16, 1);
            RETURN;
        END

        IF EXISTS (SELECT 1 FROM @div x
                   WHERE NOT EXISTS (SELECT 1 FROM dbo.divisions d
                                     WHERE d.division_id = x.id AND d.deleted_at IS NULL))
        BEGIN
            RAISERROR('Ada divisi yang tidak ditemukan atau sudah dihapus.', 16, 1);
            RETURN;
        END

        BEGIN TRAN;

        -- lepas tautan yang tidak ada lagi di daftar
        UPDATE l
        SET deleted_at = SYSDATETIME(), deleted_by = @UserId
        FROM cctv.camera_links l
        WHERE l.camera_id = @CameraId AND l.deleted_at IS NULL
          AND (   (l.resource_id IS NOT NULL AND l.resource_id NOT IN (SELECT id FROM @res))
               OR (l.division_id IS NOT NULL AND l.division_id NOT IN (SELECT id FROM @div)));

        -- tambah tautan baru
        INSERT INTO cctv.camera_links (camera_id, resource_id, division_id, created_by)
        SELECT @CameraId, x.id, NULL, @UserId
        FROM @res x
        WHERE NOT EXISTS (SELECT 1 FROM cctv.camera_links l
                          WHERE l.camera_id = @CameraId AND l.resource_id = x.id AND l.deleted_at IS NULL);

        INSERT INTO cctv.camera_links (camera_id, resource_id, division_id, created_by)
        SELECT @CameraId, NULL, x.id, @UserId
        FROM @div x
        WHERE NOT EXISTS (SELECT 1 FROM cctv.camera_links l
                          WHERE l.camera_id = @CameraId AND l.division_id = x.id AND l.deleted_at IS NULL);

        COMMIT;

        SELECT @CameraId AS Value;
        RETURN;
    END

    RAISERROR('Action tidak dikenal.', 16, 1);
END
GO

CREATE OR ALTER PROCEDURE cctv.SIS_Camera_List
    @OnlyVisible BIT = 0,
    @Area        NVARCHAR(50) = NULL
AS
BEGIN
    SET NOCOUNT ON;

    SELECT
        c.camera_id   AS CameraId,
        c.name        AS Name,
        c.area        AS Area,
        c.mtx_path    AS MtxPath,
        c.ip_address  AS IpAddress,
        c.serial_no   AS SerialNo,
        c.nvr_channel AS NvrChannel,
        c.sort_order  AS SortOrder,
        c.is_visible  AS IsVisible,
        c.note        AS Note,
        c.record_quality AS RecordQuality,
        c.rtsp_port   AS RtspPort,
        c.rtsp_channel AS RtspChannel,
        CAST(CASE WHEN c.rtsp_secret IS NULL THEN 0 ELSE 1 END AS BIT) AS HasRtspSecret,   -- Prompt 101
        c.lens_type   AS LensType,       -- Prompt 102
        c.fisheye_json AS FisheyeJson,
        c.storage_id  AS StorageId,      -- Prompt 103 (NULL = bawaan server)
        s.name        AS StorageName,
        c.retention_days AS RetentionDays,   -- Tambahan A (NULL = bawaan server)
        c.transcode_h264 AS TranscodeH264,   -- Prompt 105
        st.total_bytes AS StatsTotalBytes,   -- Tambahan A: statistik rekaman (NULL = belum dihitung)
        st.file_count  AS StatsFileCount,
        st.archive_bytes AS StatsArchiveBytes,
        st.oldest_at   AS StatsOldestAt,
        st.newest_at   AS StatsNewestAt,
        st.computed_at AS StatsComputedAt,
        st.is_stale    AS StatsStale,
        (SELECT STRING_AGG(CAST(r.resource_name AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY r.resource_name)
         FROM cctv.camera_links l
         JOIN dbo.resources r ON r.resource_id = l.resource_id
         WHERE l.camera_id = c.camera_id AND l.deleted_at IS NULL) AS ResourceNames,
        (SELECT STRING_AGG(CAST(d.division_name AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY d.division_name)
         FROM cctv.camera_links l
         JOIN dbo.divisions d ON d.division_id = l.division_id
         WHERE l.camera_id = c.camera_id AND l.deleted_at IS NULL) AS DivisionNames
    FROM cctv.cameras c
    LEFT JOIN cctv.storages s ON s.storage_id = c.storage_id
    LEFT JOIN cctv.camera_recording_stats st ON st.camera_id = c.camera_id AND st.deleted_at IS NULL
    WHERE c.deleted_at IS NULL
      AND (@OnlyVisible = 0 OR c.is_visible = 1)
      AND (@Area IS NULL OR c.area = @Area)
    ORDER BY c.sort_order, c.name;
END
GO

CREATE OR ALTER PROCEDURE cctv.SIS_Camera_Get
    @CameraId INT
AS
BEGIN
    SET NOCOUNT ON;

    -- result set 1: detail kamera
    SELECT
        c.camera_id   AS CameraId,
        c.name        AS Name,
        c.area        AS Area,
        c.mtx_path    AS MtxPath,
        c.ip_address  AS IpAddress,
        c.serial_no   AS SerialNo,
        c.nvr_channel AS NvrChannel,
        c.sort_order  AS SortOrder,
        c.is_visible  AS IsVisible,
        c.note        AS Note,
        c.record_quality AS RecordQuality,
        c.rtsp_port   AS RtspPort,
        c.rtsp_channel AS RtspChannel,
        CAST(CASE WHEN c.rtsp_secret IS NULL THEN 0 ELSE 1 END AS BIT) AS HasRtspSecret,   -- Prompt 101
        c.lens_type   AS LensType,       -- Prompt 102
        c.fisheye_json AS FisheyeJson,
        c.storage_id  AS StorageId,      -- Prompt 103 (NULL = bawaan server)
        s.name        AS StorageName,
        c.retention_days AS RetentionDays,   -- Tambahan A
        c.transcode_h264 AS TranscodeH264,   -- Prompt 105
        st.total_bytes AS StatsTotalBytes,
        st.file_count  AS StatsFileCount,
        st.archive_bytes AS StatsArchiveBytes,
        st.oldest_at   AS StatsOldestAt,
        st.newest_at   AS StatsNewestAt,
        st.computed_at AS StatsComputedAt,
        st.is_stale    AS StatsStale
    FROM cctv.cameras c
    LEFT JOIN cctv.storages s ON s.storage_id = c.storage_id
    LEFT JOIN cctv.camera_recording_stats st ON st.camera_id = c.camera_id AND st.deleted_at IS NULL
    WHERE c.camera_id = @CameraId AND c.deleted_at IS NULL;

    -- result set 2: tautan hidup
    SELECT
        l.camera_link_id AS CameraLinkId,
        l.resource_id    AS ResourceId,
        r.resource_name  AS ResourceName,
        l.division_id    AS DivisionId,
        d.division_name  AS DivisionName
    FROM cctv.camera_links l
    JOIN cctv.cameras c ON c.camera_id = l.camera_id AND c.deleted_at IS NULL
    LEFT JOIN dbo.resources r ON r.resource_id = l.resource_id
    LEFT JOIN dbo.divisions d ON d.division_id = l.division_id
    WHERE l.camera_id = @CameraId AND l.deleted_at IS NULL
    ORDER BY CASE WHEN l.resource_id IS NOT NULL THEN 0 ELSE 1 END, r.resource_name, d.division_name;
END
GO

-- Satu result set: Kind = RESOURCE | DIVISION. GroupName = nama divisi resource.
CREATE OR ALTER PROCEDURE cctv.SIS_Camera_Lookup
AS
BEGIN
    SET NOCOUNT ON;

    SELECT Kind, Id, Name, GroupName
    FROM (
        SELECT 'RESOURCE' AS Kind,
               r.resource_id AS Id,
               CAST(r.resource_name AS NVARCHAR(150)) AS Name,
               CAST(d.division_name AS NVARCHAR(150)) AS GroupName,
               0 AS SortKind
        FROM dbo.resources r
        JOIN dbo.divisions d ON d.division_id = r.division_id
        WHERE r.deleted_at IS NULL AND r.is_active = 1
        UNION ALL
        SELECT 'DIVISION', d.division_id, CAST(d.division_name AS NVARCHAR(150)), CAST(NULL AS NVARCHAR(150)), 1
        FROM dbo.divisions d
        WHERE d.deleted_at IS NULL
    ) x
    ORDER BY SortKind, GroupName, Name;
END
GO

-- Prompt 101: KHUSUS sinkron path MediaMTX di API (CctvQualitySync). JANGAN dipakai untuk UI:
-- result set ini memuat rtsp_secret (terenkripsi) dan rtsp_user.
--   result set 1: semua kamera hidup + pembentuk source
--   result set 2: path kamera yang SUDAH DIHAPUS, PERNAH DIKELOLA (punya rtsp_secret), dan tidak
--                 dipakai kamera hidup lain -> kandidat DELETE path di MediaMTX
--   result set 3 (Prompt 103): folder induk SEMUA lokasi, termasuk yang sudah dihapus. Kamera "bawaan
--                 server" yang recordPath-nya masih di salah satu folder ini = pernah dipindah Terakarsa
--                 -> dikembalikan ke recordPath bawaan. Kamera lain (bawaan) tidak pernah disentuh.
CREATE OR ALTER PROCEDURE cctv.SIS_Camera_SyncList
AS
BEGIN
    SET NOCOUNT ON;

    SELECT
        c.camera_id      AS CameraId,
        c.name           AS Name,
        c.mtx_path       AS MtxPath,
        c.ip_address     AS IpAddress,
        c.rtsp_port      AS RtspPort,
        c.rtsp_user      AS RtspUser,
        c.rtsp_channel   AS RtspChannel,
        c.rtsp_secret    AS RtspSecret,
        c.mtx_extra_json AS MtxExtraJson,
        c.record_quality AS RecordQuality,
        c.storage_id     AS StorageId,      -- Prompt 103
        s.root_path      AS StorageRoot,
        c.retention_days AS RetentionDays,  -- Tambahan A
        CAST(CASE WHEN c.retention_updated_at IS NULL THEN 0 ELSE 1 END AS BIT) AS RetentionEverSet,
        c.transcode_h264 AS TranscodeH264   -- Prompt 105
    FROM cctv.cameras c
    LEFT JOIN cctv.storages s ON s.storage_id = c.storage_id AND s.deleted_at IS NULL
    WHERE c.deleted_at IS NULL
    ORDER BY c.sort_order, c.name;

    SELECT DISTINCT d.mtx_path AS MtxPath
    FROM cctv.cameras d
    WHERE d.deleted_at IS NOT NULL
      AND d.rtsp_secret IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM cctv.cameras l
                      WHERE l.deleted_at IS NULL AND l.mtx_path = d.mtx_path);

    SELECT s.storage_id AS StorageId,
           s.root_path  AS RootPath,
           CAST(CASE WHEN s.deleted_at IS NULL THEN 0 ELSE 1 END AS BIT) AS IsDeleted
    FROM cctv.storages s
    ORDER BY s.storage_id;
END
GO
