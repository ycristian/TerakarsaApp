using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using TerakarsaApp.API.Services;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Controllers;

// Prompt 98: endpoint untuk TV CCTV (halaman statis /cctv-tv/ di app Android TV). TANPA login
// user: identitas TV lewat header X-Tv-Device (uid) + X-Tv-Secret (rahasia). Server hanya
// menyimpan hash rahasia dan membandingkannya waktu-tetap. Header & rahasia tidak pernah di-log.
//
// Endpoint ini HANYA memberi: status TV, pengaturan tampilan, daftar kamera yang diizinkan, dan
// token stream live (CctvStreamTokenService, sama dengan Live) untuk kamera di daftar itu.
// Tidak ada playback / unduh / catatan. created_by baris dari TV & userId token = user sistem
// stasiun (Station:SystemUserId), sama dengan perangkat stasiun.
[ApiController]
[Route("api/cctv/tv")]
[AllowAnonymous]
[EnableRateLimiting(RateLimitPolicy)]
public class CctvTvDeviceController : ControllerBase
{
    public const string RateLimitPolicy = "cctv-tv";
    public const string RegisterRateLimitPolicy = "cctv-tv-register";

    public const string DeviceHeader = "X-Tv-Device";
    public const string SecretHeader = "X-Tv-Secret";

    private const int MaxTokensPerCall = 9;
    private const int MaxMosaicsPerCall = 2;   // Prompt 100: halaman ini + halaman berikutnya

    private readonly CctvTvService _tv;
    private readonly CctvTvNetworkResolver _network;
    private readonly CctvMediaMtxClient _mtx;
    private readonly CctvStreamTokenService _tokens;
    private readonly CctvMosaicService _mosaic;
    private readonly int _systemUserId;

    public CctvTvDeviceController(CctvTvService tv, CctvTvNetworkResolver network, CctvMediaMtxClient mtx,
        CctvStreamTokenService tokens, CctvMosaicService mosaic, IOptions<StationOptions> stationOptions)
    {
        _tv = tv;
        _network = network;
        _mtx = mtx;
        _tokens = tokens;
        _mosaic = mosaic;
        _systemUserId = stationOptions.Value.SystemUserId;
    }

    // TV meminta otorisasi (atau membuka ulang app). Jawaban: status + kode TV-XXXX.
    [HttpPost("register")]
    [EnableRateLimiting(RegisterRateLimitPolicy)]
    public async Task<IActionResult> Register([FromBody] CctvTvRegisterRequest? body)
    {
        if (!BacaIdentitas(out var uid, out var secret)) return Unauthorized();

        var (ok, error, hasil) = await _tv.RegisterAsync(uid, CctvTvService.HashSecret(secret), body?.DeviceInfo,
            CctvTvNetworkResolver.ClientIp(HttpContext), _network.Resolve(HttpContext), _systemUserId);

        if (!ok) return BadRequest(error);
        return Ok(hasil);
    }

    // Satu jawaban untuk semua keadaan TV. 401 = TV tidak dikenal / rahasia salah.
    [HttpGet("state")]
    public async Task<IActionResult> State(CancellationToken ct)
    {
        var (row, network) = await Otentikasi(ct);
        if (row is null) return Unauthorized();

        var status = StatusTampil(row, network);
        var hasil = new CctvTvStateResponse { Status = status, Network = network };

        if (status == CctvTvStatus.Pending) hasil.DisplayCode = row.DisplayCode;

        if (status == CctvTvStatus.Ok)
        {
            var mtx = await _mtx.GetPathsAsync(ct);
            var paths = mtx.Paths
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            hasil.Name = row.Name;
            hasil.Layout = row.Layout;
            hasil.RotateSeconds = row.RotateSeconds;
            hasil.PreloadNext = row.PreloadNext;
            hasil.StreamMode = row.StreamMode;
            hasil.ConfigVersion = CctvTvService.ConfigVersion(row);
            hasil.Cameras = row.Cameras.Select(c =>
            {
                paths.TryGetValue(c.MtxPath, out var p);
                return new CctvTvCameraDto
                {
                    CameraId = c.CameraId,
                    Name = c.Name,
                    Area = c.Area,
                    Path = c.MtxPath,
                    // Server rekaman tidak terjangkau -> status tidak diketahui -> tetap dicoba.
                    Online = !mtx.Reachable || p is { Ready: true },
                    VideoCodec = p?.VideoCodec,
                    Fisheye = c.Fisheye   // Prompt 102
                };
            }).ToList();

            // Prompt 100: video gabungan -- satu path mosaik per halaman (2X2 / 3X3).
            var rencana = RencanaMosaik(row, mtx);
            hasil.Mosaic = rencana.Count > 0;
            if (rencana.Count > 0)
            {
                hasil.Mosaics = rencana
                    .Select(m => new CctvTvMosaicDto { Page = m.Page, Path = m.Path, Slots = m.Slots.ToList() })
                    .ToList();
                _mosaic.Touch(rencana.Select(m => m.Path));
            }
        }

        return Ok(hasil);
    }

    // Token stream live untuk kamera di daftar TV ini saja, hanya saat status OK. Maks 9 kamera.
    [HttpPost("stream-tokens")]
    public async Task<IActionResult> StreamTokens([FromBody] CctvTvStreamTokensRequest? body, CancellationToken ct)
    {
        var (row, network) = await Otentikasi(ct);
        if (row is null) return Unauthorized();

        if (StatusTampil(row, network) != CctvTvStatus.Ok)
            return StatusCode(StatusCodes.Status403Forbidden, "TV ini tidak diizinkan menampilkan kamera.");

        var ids = (body?.CameraIds ?? new List<int>()).Distinct().ToList();
        var mosaicPaths = (body?.MosaicPaths ?? new List<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count + mosaicPaths.Count == 0 || ids.Count > MaxTokensPerCall || mosaicPaths.Count > MaxMosaicsPerCall)
            return BadRequest($"Jumlah kamera per permintaan 1 sampai {MaxTokensPerCall} (mosaik maks {MaxMosaicsPerCall}).");

        var izin = row.Cameras.ToDictionary(c => c.CameraId);
        if (ids.Any(id => !izin.ContainsKey(id)))
            return StatusCode(StatusCodes.Status403Forbidden, "Kamera tidak ada di daftar TV ini.");

        // Path live sama dengan Live.razor: "<path>_h264" kalau siap (kamera H265), selain itu path kamera.
        var mtx = await _mtx.GetPathsAsync(ct);
        var siap = new HashSet<string>(mtx.Paths.Where(p => p.Ready).Select(p => p.Name), StringComparer.OrdinalIgnoreCase);

        var hasil = ids.Select(id =>
        {
            var cam = izin[id];
            var alias = CctvCameraService.LiveAlias(cam.MtxPath);
            var path = siap.Contains(alias) ? alias : cam.MtxPath;
            var (token, expiresAt) = _tokens.Create(path, _systemUserId);
            return new CctvTvStreamTokenDto { CameraId = id, Path = path, Token = token, ExpiresAt = expiresAt };
        }).ToList();

        // Prompt 100: mosaik -- hanya path yang dihitung ulang server untuk TV ini saat ini. Path berganti
        // kalau kamera online/offline sejak state terakhir -> 403, TV mengambil state baru.
        if (mosaicPaths.Count > 0)
        {
            var rencana = RencanaMosaik(row, mtx).ToDictionary(m => m.Path, StringComparer.OrdinalIgnoreCase);
            if (mosaicPaths.Any(p => !rencana.ContainsKey(p)))
                return StatusCode(StatusCodes.Status403Forbidden, "Video gabungan tidak ada di daftar TV ini.");

            foreach (var p in mosaicPaths)
            {
                var plan = rencana[p];
                if (!await _mosaic.EnsureAsync(_mtx, plan, ct))
                    return StatusCode(StatusCodes.Status503ServiceUnavailable, "Server rekaman tidak terjangkau.");

                // Tunggu video gabungan menyala (maks 20 detik) supaya TV langsung tersambung lewat WebRTC.
                // Belum menyala pun token tetap diberikan -- pemutar TV mencoba ulang sendiri.
                await _mosaic.WarmAsync(_mtx, plan.Path, TimeSpan.FromSeconds(20), ct);

                var (token, expiresAt) = _tokens.Create(plan.Path, _systemUserId);
                hasil.Add(new CctvTvStreamTokenDto { CameraId = 0, Path = plan.Path, Token = token, ExpiresAt = expiresAt });
            }
        }

        return Ok(hasil);
    }

    // Prompt 100: halaman mosaik TV ini (kosong kalau mosaik mati / layout 1 atau 1X2).
    private List<CctvMosaicPlan> RencanaMosaik(CctvTvService.StateRow row, CctvMtxPathsResult mtx)
    {
        if (!row.Mosaic || CctvMosaicRules.Columns(row.Layout) == 0) return new List<CctvMosaicPlan>();

        var siap = new HashSet<string>(mtx.Paths.Where(p => p.Ready).Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
        var slots = row.Cameras
            .Select(c => new CctvMosaicSlot(c.CameraId, c.MtxPath, !mtx.Reachable || siap.Contains(c.MtxPath), c.Fisheye))
            .ToList();
        return _mosaic.Plan(row.Layout, slots);
    }

    // ==================== bantuan ====================

    private bool BacaIdentitas(out string uid, out string secret)
    {
        uid = (Request.Headers[DeviceHeader].FirstOrDefault() ?? string.Empty).Trim().ToLowerInvariant();
        secret = (Request.Headers[SecretHeader].FirstOrDefault() ?? string.Empty).Trim();
        return CctvTvService.IsValidUid(uid) && CctvTvService.IsValidSecret(secret);
    }

    // row null = 401. Sekaligus memperbarui "terakhir terlihat" (dibatasi 1x / 30 detik).
    private async Task<(CctvTvService.StateRow? Row, string Network)> Otentikasi(CancellationToken ct)
    {
        var network = _network.Resolve(HttpContext);
        if (!BacaIdentitas(out var uid, out var secret)) return (null, network);

        var row = await _tv.GetStateAsync(uid, ct);
        if (row is null || !CctvTvService.HashEquals(row.SecretHash, CctvTvService.HashSecret(secret)))
            return (null, network);

        await _tv.SeenIfDueAsync(row, CctvTvNetworkResolver.ClientIp(HttpContext), network, _systemUserId);
        return (row, network);
    }

    private static string StatusTampil(CctvTvService.StateRow row, string network)
    {
        if (row.Status != CctvTvStatus.Approved) return row.Status;   // PENDING | REJECTED | REVOKED
        if (!row.IsActive) return CctvTvStatus.Nonaktif;
        if (network != CctvTvNetwork.Lan && !row.AllowExternal) return CctvTvStatus.LuarDitolak;
        return CctvTvStatus.Ok;
    }
}
