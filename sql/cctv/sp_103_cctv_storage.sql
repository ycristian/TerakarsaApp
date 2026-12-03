/* =============================================================
   TMOS - Module CCTV (Prompt 103) - Stored procedure lokasi rekaman & arsip rekaman lama
   cctv.SIS_Storage_Manage       : ADD | UPDATE | DELETE
   cctv.SIS_Storage_List         : lokasi hidup + jumlah kamera + jumlah arsip terbuka
   cctv.SIS_CameraArchive_Manage : CREATE | SET_STATUS  (dipanggil sinkron path di API saja)
   cctv.SIS_CameraArchive_List   : arsip (filter kamera / path / terbuka)
   cctv.SIS_RecordingStats_Manage: SAVE | STALE  (Tambahan A, dipanggil hosted service statistik API saja)

   Lokasi (cctv.storages):
     - root_path = folder induk absolut Windows "X:\folder[\sub]": tanpa %, tanpa garis miring
       penutup, bukan akar drive saja, unik di antara baris hidup, tidak boleh di dalam / memuat
       folder lokasi lain.
     - Tidak boleh dihapus kalau masih dipakai kamera hidup atau masih punya arsip terbuka.
     - root_path tidak boleh diubah kalau sudah dipakai kamera / punya arsip terbuka (buat lokasi baru).
   Arsip terbuka = status MENUNGGU | AKTIF | KEDALUWARSA.

   Hanya schema cctv. Jalankan sql/cctv/alter_103_cctv_storage.sql lebih dulu.
   Idempotent: CREATE OR ALTER.
   ============================================================= */

SET ANSI_NULLS ON;
GO
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER PROCEDURE cctv.SIS_Storage_Manage
    @Action    VARCHAR(10),            -- ADD | UPDATE | DELETE
    @StorageId INT = NULL,
    @Name      NVARCHAR(50) = NULL,
    @RootPath  NVARCHAR(200) = NULL,
    @Note      NVARCHAR(200) = NULL,
    @SortOrder INT = NULL,
    @UserId    INT = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    SET @Name     = NULLIF(LTRIM(RTRIM(ISNULL(@Name, N''))), N'');
    SET @RootPath = NULLIF(LTRIM(RTRIM(ISNULL(@RootPath, N''))), N'');
    SET @Note     = NULLIF(LTRIM(RTRIM(ISNULL(@Note, N''))), N'');

    IF @UserId IS NULL
    BEGIN
        RAISERROR('User wajib diisi.', 16, 1);
        RETURN;
    END

    IF @Action IN ('ADD', 'UPDATE')
    BEGIN
        IF @Name IS NULL
        BEGIN
            RAISERROR('Nama lokasi wajib diisi.', 16, 1);
            RETURN;
        END

        IF @RootPath IS NULL
        BEGIN
            RAISERROR('Folder lokasi wajib diisi, mis. G:\rekaman.', 16, 1);
            RETURN;
        END

        -- Validasi sama dengan API (CctvRecordPath.TryNormalizeRoot).
        IF @RootPath NOT LIKE N'[A-Za-z]:\_%'
           OR @RootPath LIKE N'%/%'
           OR @RootPath LIKE N'%\\%'
           OR RIGHT(@RootPath, 1) = N'\'
           OR SUBSTRING(@RootPath, 3, 200) LIKE N'%[:*?"<>|]%'
           OR N'\' + SUBSTRING(@RootPath, 4, 200) + N'\' LIKE N'%\.\%'
           OR N'\' + SUBSTRING(@RootPath, 4, 200) + N'\' LIKE N'%\..\%'
        BEGIN
            RAISERROR('Folder harus path Windows lengkap tanpa garis miring penutup, bukan akar drive saja (mis. G:\rekaman).', 16, 1);
            RETURN;
        END

        IF @RootPath LIKE N'%[%]%'
        BEGIN
            RAISERROR('Folder lokasi tidak boleh berisi tanda %%.', 16, 1);
            RETURN;
        END

        IF EXISTS (SELECT 1 FROM cctv.storages
                   WHERE deleted_at IS NULL AND root_path = @RootPath
                     AND storage_id <> ISNULL(@StorageId, 0))
        BEGIN
            RAISERROR('Folder "%s" sudah dipakai lokasi lain.', 16, 1, @RootPath);
            RETURN;
        END

        -- Folder lokasi tidak boleh berada di dalam folder lokasi lain (atau sebaliknya):
        -- folder kamera & arsip satu lokasi bisa tertukar dengan lokasi lain.
        IF EXISTS (SELECT 1 FROM cctv.storages s
                   WHERE s.deleted_at IS NULL AND s.storage_id <> ISNULL(@StorageId, 0)
                     AND (   LEFT(@RootPath + N'\', LEN(s.root_path) + 1) = s.root_path + N'\'
                          OR LEFT(s.root_path + N'\', LEN(@RootPath) + 1) = @RootPath + N'\'))
        BEGIN
            RAISERROR('Folder lokasi tidak boleh berada di dalam folder lokasi lain (atau memuatnya).', 16, 1);
            RETURN;
        END
    END

    IF @Action = 'ADD'
    BEGIN
        INSERT INTO cctv.storages (name, root_path, note, sort_order, created_by)
        VALUES (@Name, @RootPath, @Note,
                ISNULL(@SortOrder, ISNULL((SELECT MAX(sort_order) FROM cctv.storages WHERE deleted_at IS NULL), 0) + 1),
                @UserId);

        SELECT CAST(SCOPE_IDENTITY() AS INT) AS Value;
        RETURN;
    END

    DECLARE @oldRoot NVARCHAR(200);
    SELECT @oldRoot = root_path FROM cctv.storages WHERE storage_id = @StorageId AND deleted_at IS NULL;

    IF @oldRoot IS NULL
    BEGIN
        RAISERROR('Lokasi rekaman tidak ditemukan.', 16, 1);
        RETURN;
    END

    DECLARE @cams INT = (SELECT COUNT(*) FROM cctv.cameras WHERE storage_id = @StorageId AND deleted_at IS NULL);
    DECLARE @arch INT = (SELECT COUNT(*) FROM cctv.camera_archives
                         WHERE deleted_at IS NULL AND status IN ('MENUNGGU', 'AKTIF', 'KEDALUWARSA')
                           AND (from_storage_id = @StorageId OR to_storage_id = @StorageId));

    IF @Action = 'UPDATE'
    BEGIN
        -- Beda huruf besar-kecil saja dianggap sama (collation CI).
        IF @RootPath <> @oldRoot AND (@cams > 0 OR @arch > 0)
        BEGIN
            RAISERROR('Folder lokasi ini tidak bisa diubah karena sudah dipakai %d kamera / %d arsip rekaman. Buat lokasi baru saja.', 16, 1, @cams, @arch);
            RETURN;
        END

        UPDATE cctv.storages
        SET name       = @Name,
            root_path  = @RootPath,
            note       = @Note,
            sort_order = ISNULL(@SortOrder, sort_order),
            updated_at = SYSDATETIME(),
            updated_by = @UserId
        WHERE storage_id = @StorageId;

        SELECT @StorageId AS Value;
        RETURN;
    END

    IF @Action = 'DELETE'
    BEGIN
        IF @cams > 0
        BEGIN
            RAISERROR('Lokasi ini masih dipakai %d kamera. Pindahkan kameranya dulu.', 16, 1, @cams);
            RETURN;
        END

        IF @arch > 0
        BEGIN
            RAISERROR('Lokasi ini masih punya %d arsip rekaman yang belum habis masa simpannya.', 16, 1, @arch);
            RETURN;
        END

        UPDATE cctv.storages
        SET deleted_at = SYSDATETIME(), deleted_by = @UserId
        WHERE storage_id = @StorageId;

        SELECT @StorageId AS Value;
        RETURN;
    END

    RAISERROR('Action tidak dikenal.', 16, 1);
END
GO

-- Lokasi hidup. CameraCount = kamera hidup di lokasi ini; ArchiveCount = arsip terbuka
-- (MENUNGGU | AKTIF | KEDALUWARSA) yang foldernya ada di lokasi ini.
CREATE OR ALTER PROCEDURE cctv.SIS_Storage_List
AS
BEGIN
    SET NOCOUNT ON;

    SELECT
        s.storage_id AS StorageId,
        s.name       AS Name,
        s.root_path  AS RootPath,
        s.note       AS Note,
        s.sort_order AS SortOrder,
        (SELECT COUNT(*) FROM cctv.cameras c
         WHERE c.storage_id = s.storage_id AND c.deleted_at IS NULL) AS CameraCount,
        (SELECT COUNT(*) FROM cctv.camera_archives a
         WHERE a.from_storage_id = s.storage_id AND a.deleted_at IS NULL
           AND a.status IN ('MENUNGGU', 'AKTIF', 'KEDALUWARSA')) AS ArchiveCount,
        -- Tambahan A: ukuran rekaman dari statistik per jam (NULL = belum dihitung)
        (SELECT SUM(st.total_bytes - st.archive_bytes) FROM cctv.cameras c
         JOIN cctv.camera_recording_stats st ON st.camera_id = c.camera_id AND st.deleted_at IS NULL
         WHERE c.storage_id = s.storage_id AND c.deleted_at IS NULL) AS CurrentBytes,
        (SELECT SUM(a.stats_bytes) FROM cctv.camera_archives a
         WHERE a.from_storage_id = s.storage_id AND a.deleted_at IS NULL
           AND a.status IN ('AKTIF', 'KEDALUWARSA')) AS ArchiveBytes
    FROM cctv.storages s
    WHERE s.deleted_at IS NULL
    ORDER BY s.sort_order, s.name;
END
GO

-- KHUSUS sinkron path di API (CctvQualitySync). created_by = user sistem (Station:SystemUserId).
--   CREATE     : catat satu perpindahan (status MENUNGGU atau TIDAK_DIDUKUNG) -> Value = archive_id
--   SET_STATUS : MENUNGGU -> AKTIF / BATAL, AKTIF -> KEDALUWARSA / SELESAI, KEDALUWARSA -> SELESAI.
--   SET_RETENTION (Tambahan A): delete_after + expires_at baru (masa simpan kamera berubah).
--   SET_STATS     (Tambahan A): ukuran folder arsip.
--                @LastError NULL = dikosongkan. SELESAI mengisi cleaned_at.
CREATE OR ALTER PROCEDURE cctv.SIS_CameraArchive_Manage
    @Action        VARCHAR(20),
    @ArchiveId     INT = NULL,
    @CameraId      INT = NULL,
    @MtxPath       NVARCHAR(50) = NULL,
    @ArchiveNo     INT = NULL,
    @ArchivePath   NVARCHAR(70) = NULL,
    @RecordPath    NVARCHAR(400) = NULL,
    @RecordFormat  VARCHAR(10) = NULL,
    @DeleteAfter   VARCHAR(20) = NULL,
    @SourceFolder  NVARCHAR(400) = NULL,
    @ArchiveFolder NVARCHAR(400) = NULL,
    @FromStorageId INT = NULL,
    @ToStorageId   INT = NULL,
    @ExpiresAt     DATETIME2 = NULL,
    @Status        VARCHAR(15) = NULL,
    @LastError     NVARCHAR(300) = NULL,
    @StatsBytes    BIGINT = NULL,          -- Tambahan A: SET_STATS
    @StatsFiles    INT = NULL,
    @UserId        INT = NULL
AS
BEGIN
    SET NOCOUNT ON;

    IF @UserId IS NULL
    BEGIN
        RAISERROR('User wajib diisi.', 16, 1);
        RETURN;
    END

    IF @Action = 'CREATE'
    BEGIN
        IF @Status NOT IN ('MENUNGGU', 'TIDAK_DIDUKUNG')
        BEGIN
            RAISERROR('Status awal arsip harus MENUNGGU atau TIDAK_DIDUKUNG.', 16, 1);
            RETURN;
        END

        IF NOT EXISTS (SELECT 1 FROM cctv.cameras WHERE camera_id = @CameraId)
           OR @MtxPath IS NULL OR @ArchivePath IS NULL OR @RecordPath IS NULL OR @ArchiveNo IS NULL
        BEGIN
            RAISERROR('Data arsip tidak lengkap.', 16, 1);
            RETURN;
        END

        IF @ArchivePath LIKE N'%[^A-Za-z0-9_-]%'
        BEGIN
            RAISERROR('Nama path arsip tidak valid.', 16, 1);
            RETURN;
        END

        IF EXISTS (SELECT 1 FROM cctv.camera_archives WHERE archive_path = @ArchivePath AND deleted_at IS NULL)
        BEGIN
            RAISERROR('Path arsip "%s" sudah tercatat.', 16, 1, @ArchivePath);
            RETURN;
        END

        INSERT INTO cctv.camera_archives (camera_id, mtx_path, archive_no, archive_path, record_path,
                                          record_format, delete_after, source_folder, archive_folder,
                                          from_storage_id, to_storage_id, moved_at, expires_at, status,
                                          last_error, created_by)
        VALUES (@CameraId, @MtxPath, @ArchiveNo, @ArchivePath, @RecordPath,
                @RecordFormat, @DeleteAfter, @SourceFolder, @ArchiveFolder,
                @FromStorageId, @ToStorageId, SYSDATETIME(), @ExpiresAt, @Status,
                @LastError, @UserId);

        SELECT CAST(SCOPE_IDENTITY() AS INT) AS Value;
        RETURN;
    END

    IF @Action = 'SET_STATUS'
    BEGIN
        DECLARE @cur VARCHAR(15);
        SELECT @cur = status FROM cctv.camera_archives WHERE archive_id = @ArchiveId AND deleted_at IS NULL;

        IF @cur IS NULL
        BEGIN
            RAISERROR('Arsip tidak ditemukan.', 16, 1);
            RETURN;
        END

        IF NOT (   (@cur = 'MENUNGGU'    AND @Status IN ('MENUNGGU', 'AKTIF', 'BATAL'))
                OR (@cur = 'AKTIF'       AND @Status IN ('AKTIF', 'KEDALUWARSA', 'SELESAI'))
                OR (@cur = 'KEDALUWARSA' AND @Status IN ('KEDALUWARSA', 'SELESAI')))
        BEGIN
            RAISERROR('Status arsip tidak bisa diubah dari %s ke %s.', 16, 1, @cur, @Status);
            RETURN;
        END

        UPDATE cctv.camera_archives
        SET status     = @Status,
            last_error = @LastError,
            cleaned_at = CASE WHEN @Status = 'SELESAI' THEN SYSDATETIME() ELSE cleaned_at END,
            updated_at = SYSDATETIME(),
            updated_by = @UserId
        WHERE archive_id = @ArchiveId;

        SELECT @ArchiveId AS Value;
        RETURN;
    END

    -- Tambahan A: masa simpan arsip ikut kameranya -> recordDeleteAfter & waktu kedaluwarsa dihitung ulang API.
    IF @Action = 'SET_RETENTION'
    BEGIN
        IF NOT EXISTS (SELECT 1 FROM cctv.camera_archives
                       WHERE archive_id = @ArchiveId AND deleted_at IS NULL AND status IN ('MENUNGGU', 'AKTIF'))
        BEGIN
            RAISERROR('Arsip tidak ditemukan atau sudah tidak aktif.', 16, 1);
            RETURN;
        END

        UPDATE cctv.camera_archives
        SET delete_after = @DeleteAfter,
            expires_at   = @ExpiresAt,
            updated_at   = SYSDATETIME(),
            updated_by   = @UserId
        WHERE archive_id = @ArchiveId;

        SELECT @ArchiveId AS Value;
        RETURN;
    END

    -- Tambahan A: ukuran folder arsip dari hosted service statistik.
    IF @Action = 'SET_STATS'
    BEGIN
        UPDATE cctv.camera_archives
        SET stats_bytes = @StatsBytes,
            stats_files = @StatsFiles,
            stats_at    = SYSDATETIME()
        WHERE archive_id = @ArchiveId AND deleted_at IS NULL;

        SELECT @ArchiveId AS Value;
        RETURN;
    END

    RAISERROR('Action tidak dikenal.', 16, 1);
END
GO

-- Tambahan A: statistik rekaman per kamera (satu baris per kamera), KHUSUS hosted service statistik API.
--   SAVE  : hasil putaran hitung (folder kamera + arsip). Upsert.
--   STALE : folder tak terjangkau -> angka lama dibiarkan, ditandai data lama (+ alasan).
CREATE OR ALTER PROCEDURE cctv.SIS_RecordingStats_Manage
    @Action       VARCHAR(10),
    @CameraId     INT,
    @TotalBytes   BIGINT = NULL,
    @FileCount    INT = NULL,
    @ArchiveBytes BIGINT = NULL,
    @ArchiveFiles INT = NULL,
    @OldestAt     DATETIME2 = NULL,
    @NewestAt     DATETIME2 = NULL,
    @LastError    NVARCHAR(300) = NULL,
    @UserId       INT = NULL
AS
BEGIN
    SET NOCOUNT ON;

    IF @UserId IS NULL
    BEGIN
        RAISERROR('User wajib diisi.', 16, 1);
        RETURN;
    END

    IF NOT EXISTS (SELECT 1 FROM cctv.cameras WHERE camera_id = @CameraId)
    BEGIN
        RAISERROR('Kamera tidak ditemukan.', 16, 1);
        RETURN;
    END

    IF @Action = 'SAVE'
    BEGIN
        IF EXISTS (SELECT 1 FROM cctv.camera_recording_stats WHERE camera_id = @CameraId)
            UPDATE cctv.camera_recording_stats
            SET total_bytes   = ISNULL(@TotalBytes, 0),
                file_count    = ISNULL(@FileCount, 0),
                archive_bytes = ISNULL(@ArchiveBytes, 0),
                archive_files = ISNULL(@ArchiveFiles, 0),
                oldest_at     = @OldestAt,
                newest_at     = @NewestAt,
                computed_at   = SYSDATETIME(),
                is_stale      = 0,
                last_error    = @LastError,
                updated_at    = SYSDATETIME(),
                updated_by    = @UserId,
                deleted_at    = NULL,
                deleted_by    = NULL
            WHERE camera_id = @CameraId;
        ELSE
            INSERT INTO cctv.camera_recording_stats (camera_id, total_bytes, file_count, archive_bytes, archive_files,
                                                     oldest_at, newest_at, computed_at, is_stale, last_error, created_by)
            VALUES (@CameraId, ISNULL(@TotalBytes, 0), ISNULL(@FileCount, 0), ISNULL(@ArchiveBytes, 0),
                    ISNULL(@ArchiveFiles, 0), @OldestAt, @NewestAt, SYSDATETIME(), 0, @LastError, @UserId);

        SELECT @CameraId AS Value;
        RETURN;
    END

    IF @Action = 'STALE'
    BEGIN
        UPDATE cctv.camera_recording_stats
        SET is_stale   = 1,
            last_error = @LastError,
            updated_at = SYSDATETIME(),
            updated_by = @UserId
        WHERE camera_id = @CameraId AND deleted_at IS NULL;

        SELECT @CameraId AS Value;
        RETURN;
    END

    RAISERROR('Action tidak dikenal.', 16, 1);
END
GO

-- @OpenOnly = 1 : MENUNGGU | AKTIF | KEDALUWARSA | TIDAK_DIDUKUNG (yang perlu dilihat / diproses)
-- @CameraId / @MtxPath : filter opsional.
-- ArchivePath & folder HANYA untuk API (sinkron / playback) -- tidak diteruskan ke browser.
CREATE OR ALTER PROCEDURE cctv.SIS_CameraArchive_List
    @CameraId INT = NULL,
    @MtxPath  NVARCHAR(50) = NULL,
    @OpenOnly BIT = 1
AS
BEGIN
    SET NOCOUNT ON;

    SELECT
        a.archive_id      AS ArchiveId,
        a.camera_id       AS CameraId,
        c.name            AS CameraName,
        a.mtx_path        AS MtxPath,
        a.archive_no      AS ArchiveNo,
        a.archive_path    AS ArchivePath,
        a.record_path     AS RecordPath,
        a.record_format   AS RecordFormat,
        a.delete_after    AS DeleteAfter,
        a.source_folder   AS SourceFolder,
        a.archive_folder  AS ArchiveFolder,
        a.from_storage_id AS FromStorageId,
        sf.name           AS FromStorageName,
        a.to_storage_id   AS ToStorageId,
        st.name           AS ToStorageName,
        a.moved_at        AS MovedAt,
        a.expires_at      AS ExpiresAt,
        a.status          AS Status,
        a.last_error      AS LastError,
        a.cleaned_at      AS CleanedAt,
        a.stats_bytes     AS StatsBytes,      -- Tambahan A
        a.stats_files     AS StatsFiles,
        a.stats_at        AS StatsAt
    FROM cctv.camera_archives a
    JOIN cctv.cameras c ON c.camera_id = a.camera_id
    LEFT JOIN cctv.storages sf ON sf.storage_id = a.from_storage_id
    LEFT JOIN cctv.storages st ON st.storage_id = a.to_storage_id
    WHERE a.deleted_at IS NULL
      AND (@CameraId IS NULL OR a.camera_id = @CameraId)
      AND (@MtxPath IS NULL OR a.mtx_path = @MtxPath)
      AND (@OpenOnly = 0 OR a.status IN ('MENUNGGU', 'AKTIF', 'KEDALUWARSA', 'TIDAK_DIDUKUNG'))
    ORDER BY a.moved_at DESC, a.archive_id DESC;
END
GO
