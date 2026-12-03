using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TerakarsaApp.API.Data;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Services;

// Prompt 103: baris arsip lengkap dari cctv.SIS_CameraArchive_List -- KHUSUS API (sinkron & playback).
// Memuat nama path arsip & folder: JANGAN dikirim ke browser (pakai CctvCameraArchiveDto).
public sealed class CctvArchiveRow
{
    public int ArchiveId { get; set; }
    public int CameraId { get; set; }
    public string CameraName { get; set; } = string.Empty;
    public string MtxPath { get; set; } = string.Empty;
    public int ArchiveNo { get; set; }
    public string ArchivePath { get; set; } = string.Empty;
    public string RecordPath { get; set; } = string.Empty;
    public string? RecordFormat { get; set; }
    public string? DeleteAfter { get; set; }
    public string? SourceFolder { get; set; }
    public string? ArchiveFolder { get; set; }
    public int? FromStorageId { get; set; }
    public string? FromStorageName { get; set; }
    public int? ToStorageId { get; set; }
    public string? ToStorageName { get; set; }
    public DateTime MovedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public string Status { get; set; } = CctvArchiveStatus.Menunggu;
    public string? LastError { get; set; }
    public DateTime? CleanedAt { get; set; }
    public long? StatsBytes { get; set; }      // Tambahan A
    public int? StatsFiles { get; set; }
    public DateTime? StatsAt { get; set; }

    public override string ToString() => $"CctvArchiveRow {{ {ArchiveId}, {MtxPath} #{ArchiveNo}, {Status} }}";
}

// Prompt 103: satu perpindahan yang akan dicatat (dirakit CctvQualitySync).
public sealed record CctvArchiveNew(
    int CameraId, string MtxPath, int ArchiveNo, string ArchivePath, string RecordPath,
    string? RecordFormat, string? DeleteAfter, string? SourceFolder, string? ArchiveFolder,
    int? FromStorageId, int? ToStorageId, DateTime? ExpiresAt, string Status, string? LastError);

// Prompt 103: lokasi rekaman (cctv.storages) + arsip rekaman lama + sisa ruang & kesehatan disk.
// Aturan (root unik, tidak dihapus saat dipakai) ditegakkan di SP; service merakit parameter, membuat
// folder induk saat lokasi disimpan, dan membaca sisa ruang / file kesehatan disk.
public class CctvStorageService
{
    private const double LowFreePercent = 10;

    private readonly AppDbContext _db;
    private readonly CctvOptions _options;
    private readonly int? _systemUserId;
    private readonly CctvMediaMtxClient _mtx;                // Tambahan A: masa simpan bawaan server
    private readonly CctvRecordingStatsState _statsState;    // Tambahan A: putaran hitung terakhir

    public CctvStorageService(AppDbContext db, IOptions<CctvOptions> options, IConfiguration config,
        CctvMediaMtxClient mtx, CctvRecordingStatsState statsState)
    {
        _db = db;
        _options = options.Value;
        _systemUserId = config.GetValue<int?>("Station:SystemUserId");
        _mtx = mtx;
        _statsState = statsState;
    }

    private sealed class StorageRow
    {
        public int StorageId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string RootPath { get; set; } = string.Empty;
        public string? Note { get; set; }
        public int SortOrder { get; set; }
        public int CameraCount { get; set; }
        public int ArchiveCount { get; set; }
        public long? CurrentBytes { get; set; }   // Tambahan A
        public long? ArchiveBytes { get; set; }
    }

    // Tambahan A: kolom SIS_Camera_List yang dipakai perkiraan kebutuhan ruang.
    private sealed class CameraEstRow
    {
        public int CameraId { get; set; }
        public int? StorageId { get; set; }
        public int? RetentionDays { get; set; }
        public long? StatsTotalBytes { get; set; }
        public long? StatsArchiveBytes { get; set; }
        public DateTime? StatsOldestAt { get; set; }
        public DateTime? StatsNewestAt { get; set; }
        public DateTime? StatsComputedAt { get; set; }
    }

    // ==================== BACA ====================

    public async Task<List<CctvStorageOptionDto>> GetOptionsAsync(CancellationToken ct = default) =>
        (await GetRowsAsync(ct))
        .Select(r => new CctvStorageOptionDto { StorageId = r.StorageId, Name = r.Name, RootPath = r.RootPath })
        .ToList();

    private Task<List<StorageRow>> GetRowsAsync(CancellationToken ct) =>
        _db.Database.SqlQueryRaw<StorageRow>("EXEC cctv.SIS_Storage_List").ToListAsync(ct);

    // Halaman "Lokasi rekaman": lokasi + sisa ruang + kesehatan, arsip terbuka, disk lain, peringatan.
    public async Task<CctvStorageOverviewResponse> GetOverviewAsync(CancellationToken ct = default)
    {
        var rows = await GetRowsAsync(ct);
        var archives = await GetArchiveRowsAsync(null, null, openOnly: true, ct);
        var (storages, health) = BacaKondisi(rows);

        var dipakai = new HashSet<string>(storages.Select(s => DriveLetter(s.RootPath)).OfType<string>(),
            StringComparer.OrdinalIgnoreCase);

        // Tambahan A: ukuran tercatat (statistik per jam) + perkiraan kebutuhan = Σ rata-rata/hari × masa simpan.
        var defHours = await DefaultRetentionHoursAsync(ct);
        var cams = await _db.Database
            .SqlQueryRaw<CameraEstRow>("EXEC cctv.SIS_Camera_List @OnlyVisible = 0, @Area = NULL")
            .ToListAsync(ct);
        var alerts = BuildAlerts(storages, health.State);

        foreach (var s in storages)
        {
            var row = rows.First(r => r.StorageId == s.StorageId);
            s.RecordedBytes = row.CurrentBytes;
            s.ArchiveBytes = row.ArchiveBytes;

            long est = 0;
            var kurang = 0;
            foreach (var c in cams.Where(c => c.StorageId == s.StorageId))
            {
                var stats = c.StatsComputedAt is DateTime at
                    ? new CctvRecordingStatsDto
                    {
                        TotalBytes = c.StatsTotalBytes ?? 0, ArchiveBytes = c.StatsArchiveBytes ?? 0,
                        OldestAt = c.StatsOldestAt, NewestAt = c.StatsNewestAt, ComputedAt = at
                    }
                    : null;
                var perHari = stats?.AvgBytesPerDay;
                var jam = CctvRetention.EffectiveHours(c.RetentionDays, defHours);
                if (perHari is null || jam is null) { kurang++; continue; }
                est += (long)(perHari.Value * jam.Value / 24);
            }
            s.EstimateBytes = est;
            s.EstimateMissing = kurang;

            if (_options.PathSyncEnabled && s.TotalBytes is long cap && est > cap)
                alerts.Add(new CctvStorageAlertDto
                {
                    StorageId = s.StorageId,
                    StorageName = s.Name,
                    Message = $"Perkiraan kebutuhan lokasi \"{s.Name}\" ({FormatBytes(est)}) melebihi kapasitas ({FormatBytes(cap)}). Pendekkan masa simpan atau pindahkan sebagian kamera.",
                    Severe = false
                });
        }

        var run = _statsState.Last;

        return new CctvStorageOverviewResponse
        {
            StatsRunAt = run?.At,
            StatsRunSeconds = run?.Seconds,
            StatsRunFiles = run?.Files,
            DefaultRetentionHours = defHours,
            Storages = storages,
            Archives = archives.Select(a => new CctvCameraArchiveDto
            {
                ArchiveId = a.ArchiveId,
                CameraId = a.CameraId,
                CameraName = a.CameraName,
                MtxPath = a.MtxPath,
                FromStorageName = a.FromStorageName,
                ToStorageName = a.ToStorageName,
                MovedAt = a.MovedAt,
                ExpiresAt = a.ExpiresAt,
                Status = a.Status,
                LastError = a.LastError
            }).ToList(),
            OtherDisks = health.Disks.Where(d => !d.DriveLetters.Any(dipakai.Contains)).ToList(),
            HealthFileState = health.State,
            HealthGeneratedAt = health.GeneratedAt,
            Alerts = alerts,
            PathSyncEnabled = _options.PathSyncEnabled
        };
    }

    // Tambahan A: masa simpan bawaan server (recordDeleteAfter pathdefaults) dalam jam. Null = tidak terbaca.
    private async Task<double?> DefaultRetentionHoursAsync(CancellationToken ct)
    {
        var d = await _mtx.GetPathDefaultsAsync(ct);
        if (d.Outcome != CctvMtxCallOutcome.Ok || d.Config is null) return null;
        var raw = d.Config.TryGetPropertyValue("recordDeleteAfter", out var v) && v is System.Text.Json.Nodes.JsonValue jv
                  && jv.TryGetValue<string>(out var s) ? s : null;
        return CctvRecordPath.ParseDuration(raw)?.TotalHours;
    }

    // Banner CCTV Live (semua user module CCTV): hanya teks peringatan, tanpa folder.
    public async Task<List<CctvStorageAlertDto>> GetAlertsAsync(CancellationToken ct = default)
    {
        var rows = await GetRowsAsync(ct);
        if (rows.Count == 0) return new();
        var (storages, health) = BacaKondisi(rows);
        return BuildAlerts(storages, health.State);
    }

    // Sisa ruang dibaca langsung dari drive; kesehatan dari file JSON. API yang tidak menjalankan
    // sinkron (dev, Cctv:PathSyncEnabled = false) bukan mesin server rekaman -> drive tidak dibaca.
    private (List<CctvStorageDto> Storages, CctvDiskHealthSnapshot Health) BacaKondisi(List<StorageRow> rows)
    {
        var health = _options.PathSyncEnabled
            ? CctvDiskHealth.ReadFile(_options.DiskHealthFile, DateTimeOffset.Now)
            : CctvDiskHealth.ReadFile(null, DateTimeOffset.Now);

        var storages = rows.Select(r =>
        {
            var (reach, total, free) = _options.PathSyncEnabled
                ? CctvArchiveFolders.Space(r.RootPath)
                : (false, (long?)null, (long?)null);
            var letter = DriveLetter(r.RootPath);
            return new CctvStorageDto
            {
                StorageId = r.StorageId,
                Name = r.Name,
                RootPath = r.RootPath,
                Note = r.Note,
                SortOrder = r.SortOrder,
                CameraCount = r.CameraCount,
                ArchiveCount = r.ArchiveCount,
                Reachable = reach,
                TotalBytes = total,
                FreeBytes = free,
                Disk = letter is null ? null
                    : health.Disks.FirstOrDefault(d => d.DriveLetters.Contains(letter, StringComparer.OrdinalIgnoreCase))
            };
        }).ToList();

        return (storages, health);
    }

    private List<CctvStorageAlertDto> BuildAlerts(List<CctvStorageDto> storages, string healthState)
    {
        var hasil = new List<CctvStorageAlertDto>();
        if (!_options.PathSyncEnabled) return hasil;

        foreach (var s in storages)
        {
            CctvStorageAlertDto Alert(string pesan, bool berat) =>
                new() { StorageId = s.StorageId, StorageName = s.Name, Message = pesan, Severe = berat };

            if (!s.Reachable)
            {
                hasil.Add(Alert($"Lokasi rekaman \"{s.Name}\" tidak terjangkau — folder tidak ada atau drive terkunci.", true));
            }
            else if (s.FreePercent is double pct && pct < LowFreePercent)
            {
                hasil.Add(Alert(string.Create(CultureInfo.InvariantCulture,
                    $"Sisa ruang lokasi rekaman \"{s.Name}\" tinggal {pct:0.#}% ({FormatBytes(s.FreeBytes)})."), pct < 3));
            }

            if (healthState == CctvDiskHealthFileState.Ada && s.Disk is { } d)
            {
                if (d.Status == CctvDiskHealthStatus.Bermasalah)
                    hasil.Add(Alert($"Disk lokasi rekaman \"{s.Name}\" dilaporkan Bermasalah oleh Windows. Segera cek / ganti disk.", true));
                else if (d.Status == CctvDiskHealthStatus.PerluDicek)
                    hasil.Add(Alert($"Disk lokasi rekaman \"{s.Name}\" perlu dicek ({AlasanCek(d)}).", false));
            }
        }
        return hasil;
    }

    private static string AlasanCek(CctvDiskDto d)
    {
        var x = new List<string>();
        if (string.Equals(d.HealthStatus, "Warning", StringComparison.OrdinalIgnoreCase)) x.Add("Windows melaporkan Warning");
        if (d.ReadErrors > 0) x.Add($"{d.ReadErrors} error baca");
        if (d.WriteErrors > 0) x.Add($"{d.WriteErrors} error tulis");
        if (d.TemperatureC >= CctvDiskHealth.WarnTemperatureC) x.Add($"suhu {d.TemperatureC} °C");
        return x.Count == 0 ? "lihat halaman Lokasi rekaman" : string.Join(", ", x);
    }

    public static string FormatBytes(long? bytes)
    {
        if (bytes is not long b) return "—";
        string[] unit = { "B", "KB", "MB", "GB", "TB" };
        double v = b;
        var i = 0;
        while (v >= 1024 && i < unit.Length - 1) { v /= 1024; i++; }
        return string.Create(CultureInfo.InvariantCulture, $"{v:0.#} {unit[i]}");
    }

    private static string? DriveLetter(string? root) =>
        root is { Length: >= 2 } && root[1] == ':' && char.IsAsciiLetter(root[0])
            ? char.ToUpperInvariant(root[0]).ToString()
            : null;

    // ==================== MUTASI LOKASI ====================

    public Task<(bool Success, string Error, int Id)> AddAsync(CctvStorageSaveRequest r, int userId) =>
        SimpanAsync("ADD", null, r, userId);

    public Task<(bool Success, string Error, int Id)> UpdateAsync(int storageId, CctvStorageSaveRequest r, int userId) =>
        SimpanAsync("UPDATE", storageId, r, userId);

    public Task<(bool Success, string Error, int Id)> DeleteAsync(int storageId, int userId) =>
        ManageAsync("EXEC cctv.SIS_Storage_Manage @Action = 'DELETE', @StorageId = @StorageId, @UserId = @UserId",
            P("@StorageId", storageId), P("@UserId", userId));

    private async Task<(bool Success, string Error, int Id)> SimpanAsync(string action, int? storageId, CctvStorageSaveRequest r, int userId)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) return (false, "Nama lokasi wajib diisi.", 0);
        if (!CctvRecordPath.TryNormalizeRoot(r.RootPath, out var root, out var err)) return (false, err!, 0);

        // Folder dibuat di server rekaman (API produksi satu mesin dengan MediaMTX). API dev
        // (PathSyncEnabled = false) tidak membuat folder di PC dev.
        if (_options.PathSyncEnabled)
        {
            var gagal = CctvArchiveFolders.EnsureRoot(root);
            if (gagal is not null)
                return (false, $"Folder {root} tidak bisa dibuat di server rekaman ({gagal}). Cek drive terbuka (BitLocker) dan hak tulis app pool API.", 0);
        }

        return await ManageAsync(
            @"EXEC cctv.SIS_Storage_Manage @Action = @Action, @StorageId = @StorageId, @Name = @Name,
                @RootPath = @RootPath, @Note = @Note, @SortOrder = @SortOrder, @UserId = @UserId",
            P("@Action", action), P("@StorageId", storageId), P("@Name", r.Name.Trim()),
            P("@RootPath", root), P("@Note", string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim()),
            P("@SortOrder", r.SortOrder), P("@UserId", userId));
    }

    // ==================== ARSIP (khusus API) ====================

    public Task<List<CctvArchiveRow>> GetArchiveRowsAsync(int? cameraId, string? mtxPath, bool openOnly, CancellationToken ct = default) =>
        _db.Database.SqlQueryRaw<CctvArchiveRow>(
                "EXEC cctv.SIS_CameraArchive_List @CameraId = @CameraId, @MtxPath = @MtxPath, @OpenOnly = @OpenOnly",
                P("@CameraId", cameraId), P("@MtxPath", mtxPath), P("@OpenOnly", openOnly))
            .ToListAsync(ct);

    // Playback: path arsip yang sedang melayani rekaman lama path kamera ini (status AKTIF).
    public async Task<List<string>> GetPlaybackArchivePathsAsync(string mtxPath, CancellationToken ct = default) =>
        (await GetArchiveRowsAsync(null, mtxPath, openOnly: true, ct))
        .Where(a => a.Status == CctvArchiveStatus.Aktif)
        .OrderByDescending(a => a.ArchiveNo)
        .Select(a => a.ArchivePath)
        .ToList();

    public async Task<int> CreateArchiveAsync(CctvArchiveNew a, CancellationToken ct = default)
    {
        var ids = await _db.Database.SqlQueryRaw<int>(
                @"EXEC cctv.SIS_CameraArchive_Manage @Action = 'CREATE', @CameraId = @CameraId, @MtxPath = @MtxPath,
                    @ArchiveNo = @ArchiveNo, @ArchivePath = @ArchivePath, @RecordPath = @RecordPath,
                    @RecordFormat = @RecordFormat, @DeleteAfter = @DeleteAfter, @SourceFolder = @SourceFolder,
                    @ArchiveFolder = @ArchiveFolder, @FromStorageId = @FromStorageId, @ToStorageId = @ToStorageId,
                    @ExpiresAt = @ExpiresAt, @Status = @Status, @LastError = @LastError, @UserId = @UserId",
                P("@CameraId", a.CameraId), P("@MtxPath", a.MtxPath), P("@ArchiveNo", a.ArchiveNo),
                P("@ArchivePath", a.ArchivePath), P("@RecordPath", a.RecordPath), P("@RecordFormat", a.RecordFormat),
                P("@DeleteAfter", a.DeleteAfter), P("@SourceFolder", a.SourceFolder), P("@ArchiveFolder", a.ArchiveFolder),
                P("@FromStorageId", a.FromStorageId), P("@ToStorageId", a.ToStorageId),
                new SqlParameter("@ExpiresAt", SqlDbType.DateTime2) { Value = (object?)a.ExpiresAt ?? DBNull.Value },
                P("@Status", a.Status), P("@LastError", Potong(a.LastError)), P("@UserId", SystemUserId()))
            .ToListAsync(ct);
        return ids.FirstOrDefault();
    }

    public Task SetArchiveStatusAsync(int archiveId, string status, string? lastError, CancellationToken ct = default) =>
        _db.Database.SqlQueryRaw<int>(
                @"EXEC cctv.SIS_CameraArchive_Manage @Action = 'SET_STATUS', @ArchiveId = @ArchiveId,
                    @Status = @Status, @LastError = @LastError, @UserId = @UserId",
                P("@ArchiveId", archiveId), P("@Status", status), P("@LastError", Potong(lastError)),
                P("@UserId", SystemUserId()))
            .ToListAsync(ct);

    // Tambahan A: masa simpan arsip ikut kameranya.
    public Task SetArchiveRetentionAsync(int archiveId, string deleteAfter, DateTime? expiresAt, CancellationToken ct = default) =>
        _db.Database.SqlQueryRaw<int>(
                @"EXEC cctv.SIS_CameraArchive_Manage @Action = 'SET_RETENTION', @ArchiveId = @ArchiveId,
                    @DeleteAfter = @DeleteAfter, @ExpiresAt = @ExpiresAt, @UserId = @UserId",
                P("@ArchiveId", archiveId), P("@DeleteAfter", deleteAfter),
                new SqlParameter("@ExpiresAt", SqlDbType.DateTime2) { Value = (object?)expiresAt ?? DBNull.Value },
                P("@UserId", SystemUserId()))
            .ToListAsync(ct);

    // ==================== Tambahan A: statistik rekaman (khusus hosted service) ====================

    public Task SetArchiveStatsAsync(int archiveId, long bytes, int files, CancellationToken ct = default) =>
        _db.Database.SqlQueryRaw<int>(
                @"EXEC cctv.SIS_CameraArchive_Manage @Action = 'SET_STATS', @ArchiveId = @ArchiveId,
                    @StatsBytes = @StatsBytes, @StatsFiles = @StatsFiles, @UserId = @UserId",
                P("@ArchiveId", archiveId), P("@StatsBytes", bytes), P("@StatsFiles", files), P("@UserId", SystemUserId()))
            .ToListAsync(ct);

    public Task SaveRecordingStatsAsync(int cameraId, long totalBytes, int fileCount, long archiveBytes, int archiveFiles,
        DateTime? oldest, DateTime? newest, string? lastError, CancellationToken ct = default) =>
        _db.Database.SqlQueryRaw<int>(
                @"EXEC cctv.SIS_RecordingStats_Manage @Action = 'SAVE', @CameraId = @CameraId, @TotalBytes = @TotalBytes,
                    @FileCount = @FileCount, @ArchiveBytes = @ArchiveBytes, @ArchiveFiles = @ArchiveFiles,
                    @OldestAt = @OldestAt, @NewestAt = @NewestAt, @LastError = @LastError, @UserId = @UserId",
                P("@CameraId", cameraId), P("@TotalBytes", totalBytes), P("@FileCount", fileCount),
                P("@ArchiveBytes", archiveBytes), P("@ArchiveFiles", archiveFiles),
                new SqlParameter("@OldestAt", SqlDbType.DateTime2) { Value = (object?)oldest ?? DBNull.Value },
                new SqlParameter("@NewestAt", SqlDbType.DateTime2) { Value = (object?)newest ?? DBNull.Value },
                P("@LastError", Potong(lastError)), P("@UserId", SystemUserId()))
            .ToListAsync(ct);

    public Task MarkRecordingStatsStaleAsync(int cameraId, string? reason, CancellationToken ct = default) =>
        _db.Database.SqlQueryRaw<int>(
                "EXEC cctv.SIS_RecordingStats_Manage @Action = 'STALE', @CameraId = @CameraId, @LastError = @LastError, @UserId = @UserId",
                P("@CameraId", cameraId), P("@LastError", Potong(reason)), P("@UserId", SystemUserId()))
            .ToListAsync(ct);

    // Arsip dicatat sinkron path (bukan aksi langsung user) -> user sistem.
    private int SystemUserId() =>
        _systemUserId is > 0 ? _systemUserId.Value
            : throw new InvalidOperationException("Station:SystemUserId belum diisi — arsip rekaman tidak bisa dicatat.");

    private static string? Potong(string? s) => s is { Length: > 300 } ? s[..300] : s;

    // ==================== bantuan ====================

    private async Task<(bool Success, string Error, int Id)> ManageAsync(string sql, params SqlParameter[] parameters)
    {
        try
        {
            var ids = await _db.Database.SqlQueryRaw<int>(sql, parameters).ToListAsync();
            return (true, string.Empty, ids.FirstOrDefault());
        }
        catch (SqlException ex)
        {
            return (false, ex.Message, 0);
        }
    }

    private static SqlParameter P(string name, object? value) => new(name, value ?? DBNull.Value);
}
