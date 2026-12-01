using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Services;

// Prompt 101: satu kamera untuk sinkron path (dari cctv.SIS_Camera_SyncList). Memegang kode
// TERENKRIPSI -- ToString() disamarkan, jangan diserialisasi / dikirim ke browser.
public sealed class CctvSyncCamera
{
    public int CameraId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string MtxPath { get; set; } = string.Empty;
    public string? IpAddress { get; set; }
    public int RtspPort { get; set; } = CctvRtspSource.DefaultPort;
    public string? RtspUser { get; set; }
    public int RtspChannel { get; set; } = CctvRtspSource.DefaultChannel;
    public byte[]? RtspSecret { get; set; }
    public string? MtxExtraJson { get; set; }
    public string RecordQuality { get; set; } = CctvRecordQuality.Sub;

    // Dikelola = punya IP dan kode -> Terakarsa yang mendaftarkan path ke MediaMTX (add/patch/delete).
    public bool IsManaged => !string.IsNullOrWhiteSpace(IpAddress) && RtspSecret is { Length: > 0 };

    public override string ToString() => $"CctvSyncCamera {{ {MtxPath}, dikelola = {IsManaged} }}";
}

// Prompt 101: hasil cctv.SIS_Camera_SyncList. DeletedManagedPaths = path kamera yang sudah dihapus,
// pernah dikelola, dan tidak dipakai kamera hidup lain (kandidat DELETE di MediaMTX).
public sealed record CctvSyncTargets(List<CctvSyncCamera> Cameras, List<string> DeletedManagedPaths)
{
    public override string ToString() => $"CctvSyncTargets ({Cameras.Count} kamera, {DeletedManagedPaths.Count} path terhapus)";
}

// Prompt 97: sinkron kualitas rekaman (cctv.cameras.record_quality) ke source path MediaMTX.
// Prompt 101: diperluas jadi sinkron path PENUH. Database = sumber kebenaran; perubahan lewat API
// MediaMTX hanya di memori MediaMTX (hilang saat MediaMTX restart / mediamtx.yml dimuat ulang), karena
// itu dicek ulang berkala oleh CctvQualitySyncHostedService (satu loop, satu kunci).
//
//  - Kamera DIKELOLA (IP + kode): source dibentuk dari DB. Path belum ada -> add (mtx_extra_json +
//    source). Path ada -> bandingkan PER KOMPONEN; beda -> PATCH source; sama -> TIDAK PATCH.
//  - Kamera TIDAK dikelola: perilaku Prompt 97 apa adanya (tukar kualitas pada source yang ada).
//  - Kamera dihapus yang pernah dikelola: path dihapus dari MediaMTX (kalau tidak dipakai kamera lain).
//  - Kunci enkripsi kosong/salah: kamera yang punya kode TIDAK disentuh (tidak add/patch/delete).
//  - Cctv:PathSyncEnabled = false: tidak ada panggilan yang mengubah MediaMTX dari class ini.
//
// Singleton: status per path di memori (tidak ke DB). Log tidak membanjiri: satu peringatan saat
// MediaMTX mulai tak terjangkau, satu info saat kembali, peringatan per path hanya saat statusnya
// berubah, satu peringatan kunci enkripsi.
//
// Kode & URL source hanya dipegang di variabel lokal selama satu penerapan; tidak pernah disimpan di
// field, di-log (kecuali disamarkan MaskCredentials), atau dikirim ke browser.
public class CctvQualitySync
{
    private readonly ConcurrentDictionary<string, string> _status = new(StringComparer.OrdinalIgnoreCase);
    // Satu penerapan dalam satu waktu: simpan / hapus kamera & tick background tidak mengubah MediaMTX
    // bersamaan (yang kedua membaca source yang sudah benar -> tidak PATCH ulang).
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly ILogger<CctvQualitySync> _logger;
    private readonly CctvOptions _options;
    private readonly CctvSecretProtector _protector;
    private bool _mtxDown;
    private bool _keyWarned;

    // Prompt 101: hasil tick penuh terakhir (banner jumlah tidak cocok di Master Kamera).
    private volatile CountSnapshot? _counts;

    private sealed record CountSnapshot(int Managed, int InMtx);

    public CctvQualitySync(ILogger<CctvQualitySync> logger, IOptions<CctvOptions> options, CctvSecretProtector protector)
    {
        _logger = logger;
        _options = options.Value;
        _protector = protector;
    }

    public bool IsMtxDown => _mtxDown;

    public bool Enabled => _options.PathSyncEnabled;

    public bool KeyValid => _protector.IsKeyValid;

    public (int? Managed, int? InMtx) LastCounts => _counts is { } c ? (c.Managed, c.InMtx) : (null, null);

    public string? GetStatus(string mtxPath) => _status.TryGetValue(mtxPath, out var s) ? s : null;

    // Buang status path yang sudah tidak terdaftar / dihapus.
    public void Retain(IEnumerable<string> mtxPaths)
    {
        var keep = new HashSet<string>(mtxPaths, StringComparer.OrdinalIgnoreCase);
        foreach (var key in _status.Keys.Where(k => !keep.Contains(k)).ToList())
            _status.TryRemove(key, out _);
    }

    // ==================== satu kamera ====================

    // Simpan form / tick: terapkan satu kamera (dikelola atau tidak). Tidak pernah melempar kecuali dibatalkan.
    public async Task<string?> ApplyCameraAsync(CctvMediaMtxClient mtx, CctvSyncCamera cam, CancellationToken ct)
    {
        var (status, _) = await ApplyCameraCoreLockedAsync(mtx, cam, ct);
        return status;
    }

    private async Task<(string? Status, bool? InMtx)> ApplyCameraCoreLockedAsync(CctvMediaMtxClient mtx, CctvSyncCamera cam, CancellationToken ct)
    {
        if (!Enabled) return (GetStatus(cam.MtxPath), null);

        await _lock.WaitAsync(ct);
        try
        {
            var hasil = cam.IsManaged
                ? await ApplyManagedCoreAsync(mtx, cam, ct)
                : (await ApplyQualityCoreAsync(mtx, cam.MtxPath, cam.RecordQuality, ct), (bool?)null);
            SetStatus(cam.MtxPath, hasil.Item1);
            return hasil;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Pesan exception HttpClient hanya berisi URL API MediaMTX (tanpa source), tetapi cukup
            // tipe exception supaya aman.
            _logger.LogWarning("Sinkron path {Path} gagal ({Jenis}).", cam.MtxPath, ex.GetType().Name);
            SetStatus(cam.MtxPath, CctvQualitySyncStatus.Menunggu);
            return (CctvQualitySyncStatus.Menunggu, null);
        }
        finally
        {
            _lock.Release();
        }
    }

    // Kamera dikelola: source dari DB. InMtx = path ada di konfigurasi MediaMTX setelah penerapan
    // (null = tidak diketahui: kunci salah / IP tidak valid / MediaMTX bermasalah).
    private async Task<(string? Status, bool? InMtx)> ApplyManagedCoreAsync(CctvMediaMtxClient mtx, CctvSyncCamera cam, CancellationToken ct)
    {
        var path = cam.MtxPath;
        if (!_protector.IsKeyValid)
        {
            WarnKeyOnce(null);
            return (CctvQualitySyncStatus.KunciSalah, null);
        }
        if (!_protector.TryUnprotect(cam.RtspSecret, out var secret))
        {
            WarnKeyOnce(path);
            return (CctvQualitySyncStatus.KunciSalah, null);
        }

        var desired = new CctvRtspSourceParts(
            string.IsNullOrWhiteSpace(cam.RtspUser) ? CctvRtspSource.DefaultUser : cam.RtspUser.Trim(),
            secret, cam.IpAddress!.Trim(), cam.RtspPort, cam.RtspChannel, cam.RecordQuality);
        var source = CctvRtspSource.Build(desired);
        if (source is null)
        {
            if (GetStatus(path) != CctvQualitySyncStatus.IpTidakValid)
                _logger.LogWarning("Kamera {Path}: IP / port / channel tidak bisa dipakai membentuk source ({Target}) — tidak diterapkan.",
                    path, desired.ToString());
            return (CctvQualitySyncStatus.IpTidakValid, null);
        }

        var get = await mtx.GetPathSourceAsync(path, ct);
        switch (get.Outcome)
        {
            case CctvMtxCallOutcome.Unreachable:
                TandaiMati();
                return (CctvQualitySyncStatus.Menunggu, null);
            case CctvMtxCallOutcome.Failed:
                TandaiHidup();
                if (GetStatus(path) != CctvQualitySyncStatus.Menunggu)
                    _logger.LogWarning("MediaMTX menolak membaca konfigurasi path {Path} (HTTP {Status}).", path, get.StatusCode);
                return (CctvQualitySyncStatus.Menunggu, null);
            case CctvMtxCallOutcome.NotFound:
            {
                TandaiHidup();
                var add = await mtx.AddConfigPathAsync(path, CctvRtspSource.BuildAddBody(cam.MtxExtraJson, source), ct);
                switch (add)
                {
                    case CctvMtxCallOutcome.Ok:
                        _logger.LogInformation("Path {Path} ditambahkan ke MediaMTX dari database ({Target}{Extra}).",
                            path, desired.ToString(), string.IsNullOrWhiteSpace(cam.MtxExtraJson) ? "" : " + setting tambahan");
                        return (CctvQualitySyncStatus.Sesuai, true);
                    case CctvMtxCallOutcome.Unreachable:
                        TandaiMati();
                        return (CctvQualitySyncStatus.Menunggu, null);
                    default:
                        if (GetStatus(path) != CctvQualitySyncStatus.Menunggu)
                            _logger.LogWarning("MediaMTX menolak menambah path {Path}.", path);
                        return (CctvQualitySyncStatus.Menunggu, false);
                }
            }
        }

        TandaiHidup();
        // Sama per komponen -> JANGAN PATCH (PATCH memutus sambungan kamera beberapa detik).
        if (CctvRtspSource.SameAsSource(get.Source, desired)) return (CctvQualitySyncStatus.Sesuai, true);

        var beda = KomponenBeda(get.Source, desired);
        var patch = await mtx.PatchPathSourceAsync(path, source, ct);
        switch (patch)
        {
            case CctvMtxCallOutcome.Ok:
                _logger.LogInformation("Source path {Path} diperbarui dari database (berubah: {Komponen}).", path, beda);
                return (CctvQualitySyncStatus.Sesuai, true);
            case CctvMtxCallOutcome.Unreachable:
                TandaiMati();
                return (CctvQualitySyncStatus.Menunggu, null);
            case CctvMtxCallOutcome.NotFound:
                // Hilang di antara GET dan PATCH (mis. MediaMTX memuat ulang yml) -> ditambah tick berikutnya.
                return (CctvQualitySyncStatus.Menunggu, false);
            default:
                if (GetStatus(path) != CctvQualitySyncStatus.Menunggu)
                    _logger.LogWarning("MediaMTX menolak mengubah source path {Path}.", path);
                return (CctvQualitySyncStatus.Menunggu, true);
        }
    }

    // Nama komponen yang berbeda, untuk log (TANPA nilai user / kode).
    private static string KomponenBeda(string? currentSource, CctvRtspSourceParts desired)
    {
        if (!CctvRtspSource.TryParse(currentSource, out var cur)) return "source lama tidak berpola standar";
        var c = cur!;
        var list = new List<string>();
        if (!string.Equals(c.User, desired.User, StringComparison.Ordinal)) list.Add("user");
        if (!string.Equals(c.Secret, desired.Secret, StringComparison.Ordinal)) list.Add("kode");
        if (!string.Equals(c.Host, desired.Host, StringComparison.OrdinalIgnoreCase)) list.Add($"IP {c.Host} -> {desired.Host}");
        if (c.Port != desired.Port) list.Add($"port {c.Port} -> {desired.Port}");
        if (c.Channel != desired.Channel) list.Add($"channel {c.Channel} -> {desired.Channel}");
        if (c.Quality != desired.Quality) list.Add($"kualitas {c.Quality} -> {desired.Quality}");
        return list.Count == 0 ? "-" : string.Join(", ", list);
    }

    // Prompt 97 (kamera tidak dikelola): baca source -> tukar kualitas -> PATCH hanya kalau berbeda.
    private async Task<string?> ApplyQualityCoreAsync(CctvMediaMtxClient mtx, string mtxPath, string quality, CancellationToken ct)
    {
        var get = await mtx.GetPathSourceAsync(mtxPath, ct);
        switch (get.Outcome)
        {
            case CctvMtxCallOutcome.Unreachable:
                TandaiMati();
                return StatusSaatMtxMati(quality);
            case CctvMtxCallOutcome.NotFound:
                // Prompt 101: tidak dikelola DAN path tidak ada -> isi kode supaya Terakarsa yang mendaftarkan.
                TandaiHidup();
                if (GetStatus(mtxPath) != CctvQualitySyncStatus.KodeBelumDiisi)
                    _logger.LogWarning("Path {Path} tidak ada di konfigurasi MediaMTX dan kode kamera belum diisi — kamera tidak bisa didaftarkan.", mtxPath);
                return CctvQualitySyncStatus.KodeBelumDiisi;
            case CctvMtxCallOutcome.Failed:
                TandaiHidup();
                if (GetStatus(mtxPath) != CctvQualitySyncStatus.Menunggu)
                    _logger.LogWarning("MediaMTX menolak membaca konfigurasi path {Path} (HTTP {Status}).", mtxPath, get.StatusCode);
                return CctvQualitySyncStatus.Menunggu;
        }

        TandaiHidup();
        var swap = CctvMediaMtxClient.SwapQuality(get.Source, quality);
        if (!swap.Supported)
        {
            if (GetStatus(mtxPath) != CctvQualitySyncStatus.TidakDidukung)
                _logger.LogWarning("Source path {Path} tidak berpola .../Streaming/Channels/<ch><01|02> ({Source}) — kualitas tidak diubah.",
                    mtxPath, CctvMediaMtxClient.MaskCredentials(get.Source));
            return CctvQualitySyncStatus.TidakDidukung;
        }

        // Sudah sama -> JANGAN PATCH (PATCH memutus sambungan kamera beberapa detik).
        if (swap.CurrentQuality == quality) return CctvQualitySyncStatus.Sesuai;

        var patch = await mtx.PatchPathSourceAsync(mtxPath, swap.Source!, ct);
        switch (patch)
        {
            case CctvMtxCallOutcome.Ok:
                _logger.LogInformation("Kualitas rekaman path {Path} diganti {Dari} -> {Ke}.", mtxPath, swap.CurrentQuality, quality);
                return CctvQualitySyncStatus.Sesuai;
            case CctvMtxCallOutcome.Unreachable:
                TandaiMati();
                return CctvQualitySyncStatus.Menunggu;
            case CctvMtxCallOutcome.NotFound:
                return CctvQualitySyncStatus.KodeBelumDiisi;
            default:
                if (GetStatus(mtxPath) != CctvQualitySyncStatus.Menunggu)
                    _logger.LogWarning("MediaMTX menolak mengubah source path {Path}.", mtxPath);
                return CctvQualitySyncStatus.Menunggu;
        }
    }

    // ==================== hapus path ====================

    // Kamera yang pernah dikelola dihapus: hapus path-nya dari MediaMTX. True = sudah tidak ada.
    // Kunci tidak valid / sinkron dimatikan -> tidak disentuh (false, dicoba lagi tick berikutnya).
    public async Task<bool> DeletePathAsync(CctvMediaMtxClient mtx, string mtxPath, CancellationToken ct)
    {
        if (!Enabled || !_protector.IsKeyValid) return false;
        if (CctvCameraService.IsLiveAlias(mtxPath) || CctvMosaicRules.IsMosaicPath(mtxPath)) return false;

        await _lock.WaitAsync(ct);
        try
        {
            var hasil = await mtx.DeleteConfigPathAsync(mtxPath, ct);
            switch (hasil)
            {
                case CctvMtxCallOutcome.Ok:
                    TandaiHidup();
                    _logger.LogInformation("Path {Path} dihapus dari MediaMTX (kamera dihapus di Master Kamera; file rekaman tetap).", mtxPath);
                    return true;
                case CctvMtxCallOutcome.NotFound:
                    TandaiHidup();
                    return true;
                case CctvMtxCallOutcome.Unreachable:
                    TandaiMati();
                    return false;
                default:
                    _logger.LogWarning("MediaMTX menolak menghapus path {Path} — dicoba lagi pada sinkron berikutnya.", mtxPath);
                    return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Hapus path {Path} gagal ({Jenis}).", mtxPath, ex.GetType().Name);
            return false;
        }
        finally
        {
            _lock.Release();
        }
    }

    // ==================== satu tick penuh ====================

    public async Task RunTickAsync(CctvMediaMtxClient mtx, CctvSyncTargets targets, CancellationToken ct)
    {
        if (!Enabled) return;

        Retain(targets.Cameras.Select(c => c.MtxPath));

        var managed = 0;
        var inMtx = 0;
        var countValid = true;
        var mtxMatiDiTickIni = false;

        foreach (var cam in targets.Cameras)
        {
            // Sekali tak terjangkau di tick ini, sisanya ditandai tanpa menunggu timeout per kamera.
            if (mtxMatiDiTickIni)
            {
                SetStatus(cam.MtxPath, cam.IsManaged ? CctvQualitySyncStatus.Menunggu : StatusSaatMtxMati(cam.RecordQuality));
                continue;
            }

            var (status, ada) = await ApplyCameraCoreLockedAsync(mtx, cam, ct);
            mtxMatiDiTickIni = _mtxDown;

            if (!cam.IsManaged || status is CctvQualitySyncStatus.KunciSalah or CctvQualitySyncStatus.IpTidakValid) continue;
            managed++;
            if (ada == true) inMtx++;
            else if (ada is null) countValid = false;   // tidak diketahui (MediaMTX bermasalah)
        }

        if (mtxMatiDiTickIni) countValid = false;
        _counts = countValid ? new CountSnapshot(managed, inMtx) : null;

        // Path kamera terhapus yang pernah dikelola: hapus dari MediaMTX kalau masih ada.
        if (mtxMatiDiTickIni || targets.DeletedManagedPaths.Count == 0) return;
        if (!_protector.IsKeyValid)
        {
            WarnKeyOnce(null);
            return;
        }

        var hidup = new HashSet<string>(targets.Cameras.Select(c => c.MtxPath), StringComparer.OrdinalIgnoreCase);
        var names = await mtx.ListConfigPathNamesAsync(ct);
        if (names is null) return;
        var ada2 = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);

        foreach (var path in targets.DeletedManagedPaths)
        {
            if (hidup.Contains(path) || !ada2.Contains(path)) continue;
            await DeletePathAsync(mtx, path, ct);
        }
    }

    // ==================== bantuan ====================

    // MediaMTX mati: saat menyala lagi path dari yml kembali ke source yml (= sub). Kamera MAIN pasti
    // menunggu sinkron; kamera SUB akan sesuai sendiri -> status tidak diketahui (tanpa penanda).
    private static string? StatusSaatMtxMati(string quality) =>
        quality == CctvRecordQuality.Main ? CctvQualitySyncStatus.Menunggu : null;

    private void SetStatus(string mtxPath, string? status)
    {
        if (status is null) _status.TryRemove(mtxPath, out _);
        else _status[mtxPath] = status;
    }

    // Satu peringatan saja (tidak berulang) -- tanpa isi kunci maupun kode.
    private void WarnKeyOnce(string? pathGagalDibuka)
    {
        if (_keyWarned) return;
        _keyWarned = true;
        var masalah = CctvSecretProtector.KeyProblem(_options.CameraSecretKey);
        if (masalah is not null)
            _logger.LogWarning("Cctv:CameraSecretKey {Masalah} — kamera yang punya kode TIDAK disentuh di MediaMTX (status \"kunci enkripsi belum diisi/salah\").", masalah);
        else
            _logger.LogWarning("Kode kamera {Path} tidak bisa dibuka dengan Cctv:CameraSecretKey (kunci salah atau data rusak) — kamera itu TIDAK disentuh di MediaMTX.", pathGagalDibuka);
    }

    private void TandaiMati()
    {
        if (_mtxDown) return;
        _mtxDown = true;
        _logger.LogWarning("MediaMTX API tidak terjangkau — sinkron path / kualitas rekaman ditunda sampai tersambung kembali.");
    }

    private void TandaiHidup()
    {
        if (!_mtxDown) return;
        _mtxDown = false;
        _logger.LogInformation("MediaMTX API tersambung kembali — sinkron path / kualitas rekaman dilanjutkan.");
    }
}

// Prompt 97: tiap Cctv:QualitySyncSeconds (default 30) cocokkan path semua kamera hidup di cctv.cameras.
// Prompt 101: sinkron path penuh (CctvQualitySync.RunTickAsync). Path MediaMTX yang tidak terdaftar di
// cctv.cameras tidak pernah disentuh. Cctv:PathSyncEnabled = false -> service ini tidak berjalan.
public class CctvQualitySyncHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly CctvQualitySync _sync;
    private readonly CctvOptions _options;
    private readonly ILogger<CctvQualitySyncHostedService> _logger;
    private bool _dbErrorLogged;

    public CctvQualitySyncHostedService(IServiceScopeFactory scopes, CctvQualitySync sync,
        IOptions<CctvOptions> options, ILogger<CctvQualitySyncHostedService> logger)
    {
        _scopes = scopes;
        _sync = sync;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.PathSyncEnabled)
        {
            _logger.LogInformation("Cctv:PathSyncEnabled = false — API ini tidak mengubah konfigurasi path MediaMTX.");
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Max(5, _options.QualitySyncSeconds));

        // Beri waktu API selesai start.
        try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Mis. database tidak terjangkau -- satu peringatan sampai pulih.
                if (!_dbErrorLogged)
                {
                    _dbErrorLogged = true;
                    _logger.LogWarning("Sinkron path kamera gagal membaca daftar kamera ({Jenis}: {Pesan}).",
                        ex.GetType().Name, ex.Message);
                }
            }

            try { await Task.Delay(interval, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var targets = await scope.ServiceProvider.GetRequiredService<CctvCameraService>().GetSyncTargetsAsync(ct);
        var mtx = scope.ServiceProvider.GetRequiredService<CctvMediaMtxClient>();

        if (_dbErrorLogged)
        {
            _dbErrorLogged = false;
            _logger.LogInformation("Sinkron path kamera: daftar kamera terbaca kembali.");
        }

        await _sync.RunTickAsync(mtx, targets, ct);
    }
}
