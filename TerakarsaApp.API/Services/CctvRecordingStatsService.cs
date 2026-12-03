using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Services;

// Prompt 103 Tambahan A: hasil putaran hitung statistik terakhir (memori API, untuk halaman Lokasi rekaman
// dan laporan beban).
public sealed class CctvRecordingStatsState
{
    public sealed record Run(DateTime At, double Seconds, int Cameras, int Files);

    private volatile Run? _last;

    public Run? Last => _last;

    public void Set(Run run) => _last = run;
}

// Prompt 103 Tambahan A: statistik rekaman per kamera (total byte, jumlah file, rekaman paling lama/baru)
// untuk folder kamera + folder arsipnya. Sekali per Cctv:RecordingStatsMinutes (default 60), satu folder per
// giliran, berurutan, bisa dibatalkan. HANYA nama, ukuran, dan waktu file (CctvArchiveFolders.Scan) -- isi
// file tidak pernah dibuka, dan /list playback MediaMTX TIDAK dipakai (MediaMTX membuka tiap file untuk itu).
// UI hanya membaca tabel cctv.camera_recording_stats. Cctv:PathSyncEnabled = false -> tidak berjalan.
public class CctvRecordingStatsHostedService : BackgroundService
{
    private static readonly TimeSpan JedaAntarKamera = TimeSpan.FromMilliseconds(200);

    private readonly IServiceScopeFactory _scopes;
    private readonly CctvQualitySync _sync;
    private readonly CctvRecordingStatsState _state;
    private readonly CctvOptions _options;
    private readonly ILogger<CctvRecordingStatsHostedService> _logger;
    private bool _errorLogged;

    public CctvRecordingStatsHostedService(IServiceScopeFactory scopes, CctvQualitySync sync, CctvRecordingStatsState state,
        IOptions<CctvOptions> options, ILogger<CctvRecordingStatsHostedService> logger)
    {
        _scopes = scopes;
        _sync = sync;
        _state = state;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.PathSyncEnabled)
        {
            _logger.LogInformation("Cctv:PathSyncEnabled = false — statistik rekaman tidak dihitung di API ini.");
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(5, _options.RecordingStatsMinutes));

        // Tunggu sinkron path beberapa tick dulu, supaya recordPath tiap kamera sudah diketahui.
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await HitungAsync(stoppingToken);
                if (_errorLogged)
                {
                    _errorLogged = false;
                    _logger.LogInformation("Statistik rekaman kembali bisa dihitung.");
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (!_errorLogged)
                {
                    _errorLogged = true;
                    _logger.LogWarning("Statistik rekaman gagal dihitung ({Jenis}: {Pesan}) — dicoba lagi putaran berikutnya.",
                        ex.GetType().Name, ex.Message);
                }
            }

            try { await Task.Delay(interval, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task HitungAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var cameras = scope.ServiceProvider.GetRequiredService<CctvCameraService>();
        var store = scope.ServiceProvider.GetRequiredService<CctvStorageService>();
        var mtx = scope.ServiceProvider.GetRequiredService<CctvMediaMtxClient>();

        var sw = Stopwatch.StartNew();
        var targets = await cameras.GetSyncTargetsAsync(ct);
        var archives = (await store.GetArchiveRowsAsync(null, null, openOnly: true, ct))
            .Where(a => a.Status is CctvArchiveStatus.Menunggu or CctvArchiveStatus.Aktif or CctvArchiveStatus.Kedaluwarsa)
            .ToList();

        // recordPath bawaan hanya dibaca kalau ada kamera yang recordPath-nya belum diketahui sinkron.
        string? defaultsRp = null;
        var defaultsDibaca = false;

        var totalFiles = 0;
        foreach (var cam in targets.Cameras)
        {
            ct.ThrowIfCancellationRequested();

            var rp = _sync.LastRecordPath(cam.MtxPath);
            if (rp is null)
            {
                if (!defaultsDibaca)
                {
                    var d = await mtx.GetPathDefaultsAsync(ct);
                    defaultsRp = d.Config?["recordPath"]?.GetValue<string>();
                    defaultsDibaca = true;
                }
                rp = !string.IsNullOrWhiteSpace(cam.StorageRoot) && defaultsRp is not null
                    ? CctvRecordPath.Build(cam.StorageRoot, defaultsRp)
                    : defaultsRp;
            }

            try
            {
                if (!CctvRecordPath.TrySplit(rp, out var root, out var pola))
                {
                    await store.MarkRecordingStatsStaleAsync(cam.CameraId, "pola folder rekaman tidak dikenal", ct);
                    continue;
                }

                var kini = CctvArchiveFolders.Scan($"{root}\\{cam.MtxPath}", pola, ct);
                if (!kini.Exists && (kini.Error is not null || !CctvArchiveFolders.Exists(root)))
                {
                    // Folder tidak terjangkau: angka lama dibiarkan, ditandai data lama.
                    await store.MarkRecordingStatsStaleAsync(cam.CameraId, kini.Error ?? "folder lokasi tidak terjangkau", ct);
                    continue;
                }

                long arsipBytes = 0;
                var arsipFiles = 0;
                DateTime? oldest = kini.Oldest, newest = kini.Newest;

                foreach (var a in archives.Where(a => a.CameraId == cam.CameraId))
                {
                    var folder = a.Status == CctvArchiveStatus.Menunggu ? a.SourceFolder : a.ArchiveFolder;
                    var polaArsip = CctvRecordPath.TrySplit(a.RecordPath, out _, out var pa) ? pa : pola;
                    var s = CctvArchiveFolders.Scan(folder, polaArsip, ct);
                    if (!s.Exists) continue;

                    await store.SetArchiveStatsAsync(a.ArchiveId, s.Bytes, s.Files, ct);
                    arsipBytes += s.Bytes;
                    arsipFiles += s.Files;
                    if (s.Oldest is DateTime o && (oldest is null || o < oldest)) oldest = o;
                    if (s.Newest is DateTime n && (newest is null || n > newest)) newest = n;
                }

                await store.SaveRecordingStatsAsync(cam.CameraId, kini.Bytes + arsipBytes, kini.Files + arsipFiles,
                    arsipBytes, arsipFiles, oldest, newest, null, ct);
                totalFiles += kini.Files + arsipFiles;
            }
            catch (SqlException ex)
            {
                _logger.LogWarning("Statistik rekaman {Path} gagal disimpan ({Pesan}).", cam.MtxPath, ex.Message);
            }

            await Task.Delay(JedaAntarKamera, ct);
        }

        sw.Stop();
        _state.Set(new CctvRecordingStatsState.Run(DateTime.Now, sw.Elapsed.TotalSeconds, targets.Cameras.Count, totalFiles));
        _logger.LogInformation("Statistik rekaman: {Kamera} kamera, {File} file dibaca (nama/ukuran/waktu), {Detik:0.0} detik.",
            targets.Cameras.Count, totalFiles, sw.Elapsed.TotalSeconds);
    }
}
