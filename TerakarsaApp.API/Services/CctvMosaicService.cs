using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Services;

// Prompt 100: video gabungan (mosaik) untuk TV CCTV yang decoder-nya sedikit (TV Changhong MT9676: 2).
// Satu halaman 2X2 / 3X3 = satu path MediaMTX "mos_<hash>" yang dijalankan MediaMTX sendiri
// (runOnDemand ffmpeg xstack) hanya selama ada yang menonton. Path dibuat lewat API MediaMTX
// (/v3/config/paths/add) -- mediamtx.yml tidak disentuh; hilang saat MediaMTX restart, jadi
// dipastikan ulang (EnsureAsync) setiap kali token diterbitkan.
//
// Keamanan: perintah ffmpeg hanya berisi path kamera dari DB yang lolos CctvPathRules + angka dari
// konfigurasi; tidak pernah dikirim ke klien / ditulis ke log.
public static class CctvMosaicRules
{
    public const string Prefix = "mos_";

    public static bool IsMosaicPath(string? path) =>
        path is not null && path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    // Mosaik hanya untuk layout banyak kamera; 1 dan 1X2 muat di 2 decoder.
    public static int Columns(string? layout) => layout switch
    {
        "2X2" => 2,
        "3X3" => 3,
        _ => 0
    };
}

// Prompt 102: Fisheye = pengaturan fisheye kamera (null = kamera biasa) -> kotaknya 5 arah lurus (v360).
public sealed record CctvMosaicSlot(int CameraId, string MtxPath, bool Online, CctvFisheyeConfig? Fisheye = null);

public sealed record CctvMosaicPlan(int Page, string Path, IReadOnlyList<int> Slots, string Command);

public class CctvMosaicService
{
    private const int TileW = 640;
    private const int TileH = 360;
    private static readonly TimeSpan EnsureCache = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan UnusedAfter = TimeSpan.FromMinutes(60);

    private readonly CctvOptions _options;
    private readonly ILogger<CctvMosaicService> _logger;

    // nama path -> terakhir dipakai (UTC) / terakhir dipastikan ada di MediaMTX (UTC)
    private readonly ConcurrentDictionary<string, DateTime> _lastUsed = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _ensuredAt = new(StringComparer.OrdinalIgnoreCase);

    public CctvMosaicService(IOptions<CctvOptions> options, ILogger<CctvMosaicService> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    // Halaman-halaman mosaik untuk daftar kamera TV (urutan = urutan tampil TV). Kosong kalau layout
    // tidak didukung. Kamera offline / path tidak valid -> kotak hitam.
    public List<CctvMosaicPlan> Plan(string layout, IReadOnlyList<CctvMosaicSlot> cams)
    {
        var cols = CctvMosaicRules.Columns(layout);
        var hasil = new List<CctvMosaicPlan>();
        if (cols == 0 || cams.Count == 0) return hasil;

        var per = cols * cols;
        for (int start = 0, page = 0; start < cams.Count; start += per, page++)
        {
            var halaman = cams.Skip(start).Take(per).ToList();
            var inputs = new List<(string? Path, CctvFisheyeConfig? Fisheye)>(per);
            for (var k = 0; k < per; k++)
            {
                var c = k < halaman.Count ? halaman[k] : null;
                inputs.Add(c is { Online: true } && CctvPathRules.IsValidPath(c.MtxPath) ? (c.MtxPath, c.Fisheye) : (null, null));
            }

            // Nama = hash dari perintah ffmpeg lengkap (layout, kamera per kotak, encoder, opsi). Perintah berubah
            // (mis. MosaicVideoArgs diganti) -> nama baru, jadi path lama di MediaMTX tidak terpakai lagi.
            const string Tanda = "{NAMA}";
            var perintah = Perintah(cols, inputs, Tanda);
            var nama = CctvMosaicRules.Prefix +
                       Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(perintah)))[..12];

            hasil.Add(new CctvMosaicPlan(page, nama, halaman.Select(c => c.CameraId).ToList(),
                perintah.Replace(Tanda, nama, StringComparison.Ordinal)));
        }

        return hasil;
    }

    // Tandai dipakai (state TV) supaya pembersih tidak menghapusnya.
    public void Touch(IEnumerable<string> names)
    {
        var now = DateTime.UtcNow;
        foreach (var n in names) _lastUsed[n] = now;
    }

    // Pastikan path mosaik ada di konfigurasi MediaMTX. false = MediaMTX tidak terjangkau / gagal.
    public async Task<bool> EnsureAsync(CctvMediaMtxClient mtx, CctvMosaicPlan plan, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        _lastUsed[plan.Path] = now;
        if (_ensuredAt.TryGetValue(plan.Path, out var t) && now - t < EnsureCache) return true;

        var ada = await mtx.ConfigPathExistsAsync(plan.Path, ct);
        if (ada == CctvMtxCallOutcome.NotFound)
        {
            var config = new Dictionary<string, object>
            {
                ["source"] = "publisher",
                ["runOnDemand"] = plan.Command,
                ["runOnDemandRestart"] = true,
                ["runOnDemandStartTimeout"] = "20s",
                ["runOnDemandCloseAfter"] = "15s",
                ["record"] = false
            };
            var tambah = await mtx.AddConfigPathAsync(plan.Path, config, ct);
            // Gagal karena TV lain menambahkan path yang sama barusan -> cek sekali lagi.
            ada = tambah == CctvMtxCallOutcome.Ok ? CctvMtxCallOutcome.Ok : await mtx.ConfigPathExistsAsync(plan.Path, ct);
            if (ada != CctvMtxCallOutcome.Ok)
                _logger.LogWarning("Path mosaik {Path} gagal ditambahkan ke MediaMTX ({Hasil}).", plan.Path, tambah);
        }

        if (ada != CctvMtxCallOutcome.Ok) return false;
        _ensuredAt[plan.Path] = now;
        return true;
    }

    // "Bangunkan" path mosaik sebelum token diserahkan ke TV: ffmpeg butuh +-9 detik (2x2) / 14 detik (3x3)
    // untuk membuka semua kamera. Tanpa ini pemutar TV menyerah di WebRTC (batas 10 detik) lalu jatuh ke
    // HLS (+ beberapa detik lagi) -> halaman yang disiapkan belum tampil saat waktunya ganti.
    // Pemicu = satu permintaan HLS ke MediaMTX (pembaca -> runOnDemand jalan); muxer HLS itu tetap memegang
    // sumber +-60 detik (hlsMuxerCloseAfter), cukup sampai TV tersambung. true = sudah ready.
    private static readonly HttpClient WarmHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = true,       // cookieCheck HLS MediaMTX (host yang sama)
        UseCookies = true,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    { Timeout = TimeSpan.FromSeconds(30) };

    public async Task<bool> WarmAsync(CctvMediaMtxClient mtx, string path, TimeSpan maxWait, CancellationToken ct)
    {
        if (!CctvMosaicRules.IsMosaicPath(path) || !CctvPathRules.IsValidPath(path)) return false;
        if (await mtx.PathReadyAsync(path, ct)) return true;

        using var picuCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var url = $"{_options.MtxHlsBaseUrl.TrimEnd('/')}/{path}/index.m3u8";
        var picu = WarmHttp.GetAsync(url, picuCts.Token);

        try
        {
            var batas = DateTime.UtcNow + maxWait;
            while (DateTime.UtcNow < batas)
            {
                await Task.Delay(500, ct);
                if (await mtx.PathReadyAsync(path, ct)) return true;
            }
            return false;
        }
        finally
        {
            picuCts.Cancel();
            try { using var _ = await picu; } catch (Exception) { /* dibatalkan / timeout: tidak masalah */ }
        }
    }

    // Path mosaik di MediaMTX yang tidak dipakai > 60 menit dihapus. Nama yang belum dikenal (mis. API
    // baru restart) diberi masa tenggang dulu, supaya mosaik yang sedang ditonton tidak terputus.
    public async Task CleanupAsync(CctvMediaMtxClient mtx, CancellationToken ct)
    {
        var names = await mtx.ListConfigPathNamesAsync(ct);
        if (names is null) return;

        var now = DateTime.UtcNow;
        foreach (var n in names.Where(CctvMosaicRules.IsMosaicPath))
        {
            if (!_lastUsed.TryGetValue(n, out var last))
            {
                _lastUsed[n] = now;
                continue;
            }
            if (now - last < UnusedAfter) continue;

            var hasil = await mtx.DeleteConfigPathAsync(n, ct);
            if (hasil is CctvMtxCallOutcome.Ok or CctvMtxCallOutcome.NotFound)
            {
                _lastUsed.TryRemove(n, out _);
                _ensuredAt.TryRemove(n, out _);
            }
        }
    }

    // ffmpeg: N input (RTSP lokal MediaMTX, atau kotak hitam) -> scale/pad 640x360 -> xstack -> RTSP lokal.
    // Tanpa spasi di dalam satu argumen dan tanpa tanda kutip (runOnDemand MediaMTX di Windows).
    private string Perintah(int cols, IReadOnlyList<(string? Path, CctvFisheyeConfig? Fisheye)> inputs, string nama)
    {
        var fps = Math.Clamp(_options.MosaicFps, 5, 30).ToString(CultureInfo.InvariantCulture);
        var rtsp = _options.MosaicRtspBaseUrl.TrimEnd('/');
        var sb = new StringBuilder(_options.MosaicFfmpeg).Append(" -hide_banner -loglevel error");

        foreach (var (path, _) in inputs)
        {
            if (path is null)
                sb.Append($" -re -f lavfi -i color=c=black:s={TileW}x{TileH}:r={fps}");
            else
                // analyzeduration/probesize kecil: ffmpeg membuka kamera satu per satu, bawaan 5 detik analisis
                // per kamera membuat mosaik 2x2 baru siap +-13 detik. Tanpa -use_wallclock_as_timestamps
                // (uji 2026-11-25: stempel jam dinding membuat gambar tersendat).
                sb.Append($" -rtsp_transport tcp -analyzeduration 1000000 -probesize 500000 -i {rtsp}/{path}");
        }

        var f = new StringBuilder();
        for (var i = 0; i < inputs.Count; i++)
        {
            // Prompt 102: kamera fisheye -> 5 arah lurus (2 + 3) pas 640x360, input tetap path kamera asli.
            if (inputs[i].Path is not null && inputs[i].Fisheye is { } fe)
            {
                f.Append(CctvFisheyeFilter.Tile(fe, $"{i}:v", $"v{i}", i.ToString(CultureInfo.InvariantCulture), fps))
                 .Append(';');
                continue;
            }
            f.Append($"[{i}:v]setpts=PTS-STARTPTS,scale={TileW}:{TileH}:force_original_aspect_ratio=decrease,")
             .Append($"pad={TileW}:{TileH}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fps}[v{i}];");
        }
        for (var i = 0; i < inputs.Count; i++) f.Append($"[v{i}]");

        var posisi = new List<string>();
        for (var i = 0; i < inputs.Count; i++)
            posisi.Add($"{(i % cols) * TileW}_{(i / cols) * TileH}");
        f.Append($"xstack=inputs={inputs.Count}:layout={string.Join("|", posisi)}[out]");

        sb.Append(" -filter_complex ").Append(f)
          .Append(" -map [out] -an ").Append(_options.MosaicVideoArgs.Trim())
          .Append($" -r {fps} -f rtsp -rtsp_transport tcp {rtsp}/{nama}");
        return sb.ToString();
    }
}

// Prompt 100: tiap 10 menit hapus path mosaik yang tidak dipakai dari konfigurasi MediaMTX.
public class CctvMosaicCleanupService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly CctvMosaicService _mosaic;

    public CctvMosaicCleanupService(IServiceScopeFactory scopes, CctvMosaicService mosaic)
    {
        _scopes = scopes;
        _mosaic = mosaic;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken);
                using var scope = _scopes.CreateScope();
                var mtx = scope.ServiceProvider.GetRequiredService<CctvMediaMtxClient>();
                await _mosaic.CleanupAsync(mtx, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // MediaMTX tidak terjangkau -- coba lagi putaran berikutnya.
            }
        }
    }
}
