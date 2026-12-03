using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TerakarsaApp.API.Data;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Services;

// Prompt 98: TV CCTV. Aturan (status, batas 20 pending, kode TV-XXXX, daftar kamera) ditegakkan
// di cctv.SIS_Tv_Manage / SIS_Tv_State -- service merakit parameter dan membaca result set.
// Rahasia perangkat hanya lewat sebagai hash SHA-256; tidak pernah di-log.
public class CctvTvService
{
    private readonly AppDbContext _db;

    public CctvTvService(AppDbContext db)
    {
        _db = db;
    }

    // ==================== identitas perangkat ====================

    // SHA-256 (hex huruf kecil) dari rahasia perangkat -- satu-satunya bentuk yang disimpan.
    public static string HashSecret(string secret) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    // Perbandingan waktu-tetap dua hash hex.
    public static bool HashEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a.Trim().ToLowerInvariant()),
                                                Encoding.ASCII.GetBytes(b.Trim().ToLowerInvariant()));

    // GUID "N": 32 hex.
    public static bool IsValidUid(string? uid) =>
        uid is { Length: 32 } && uid.All(Uri.IsHexDigit);

    // Rahasia dari app = 32 byte base64url (43 karakter); browser uji sama. Batas longgar saja.
    public static bool IsValidSecret(string? secret) =>
        secret is { Length: >= 16 and <= 256 } && secret.All(c => c > ' ' && c < 127);

    // ==================== TV ====================

    public class StateRow
    {
        public int TvId { get; set; }
        public string SecretHash { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string DisplayCode { get; set; } = string.Empty;
        public string? Name { get; set; }
        public bool IsActive { get; set; }
        public bool AllowExternal { get; set; }
        public string Layout { get; set; } = CctvTvLayout.Dua;
        public int RotateSeconds { get; set; }
        public bool AllCameras { get; set; }
        public bool PreloadNext { get; set; } = true;
        public string StreamMode { get; set; } = CctvTvStreamMode.Auto;
        public bool Mosaic { get; set; }
        public string? LastIp { get; set; }
        public string? LastNetwork { get; set; }
        public int? SecondsSinceSeen { get; set; }
        public List<CameraRow> Cameras { get; } = new();
    }

    // Prompt 102: Fisheye = pengaturan yang berlaku (null = kamera biasa).
    public record CameraRow(int CameraId, string Name, string? Area, string MtxPath, CctvFisheyeConfig? Fisheye = null);

    private class RegisterRow
    {
        public int TvId { get; set; }
        public string Status { get; set; } = string.Empty;
        public string DisplayCode { get; set; } = string.Empty;
    }

    public async Task<(bool Success, string Error, CctvTvRegisterResponse? Result)> RegisterAsync(
        string uid, string secretHash, string? deviceInfo, string? ip, string network, int systemUserId)
    {
        try
        {
            var rows = await _db.Database.SqlQueryRaw<RegisterRow>(
                    @"EXEC cctv.SIS_Tv_Manage @Action = 'REGISTER', @DeviceUid = @DeviceUid, @SecretHash = @SecretHash,
                        @DeviceInfo = @DeviceInfo, @Ip = @Ip, @Network = @Network, @UserId = @UserId",
                    P("@DeviceUid", uid), P("@SecretHash", secretHash), P("@DeviceInfo", Potong(deviceInfo, 200)),
                    P("@Ip", Potong(ip, 45)), P("@Network", network), P("@UserId", systemUserId))
                .ToListAsync();

            var r = rows.FirstOrDefault();
            if (r is null) return (false, "Gagal mendaftarkan TV.", null);
            return (true, string.Empty, new CctvTvRegisterResponse { Status = r.Status, DisplayCode = r.DisplayCode });
        }
        catch (SqlException ex)
        {
            return (false, ex.Message, null);
        }
    }

    // null = TV tidak dikenal. Rahasia BELUM dicek di sini -- pemanggil wajib HashEquals.
    public async Task<StateRow?> GetStateAsync(string uid, CancellationToken ct = default)
    {
        var conn = (SqlConnection)_db.Database.GetDbConnection();
        var wasClosed = conn.State != ConnectionState.Open;
        if (wasClosed) await conn.OpenAsync(ct);

        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "cctv.SIS_Tv_State";
            cmd.CommandType = CommandType.StoredProcedure;
            cmd.Parameters.Add(new SqlParameter("@DeviceUid", SqlDbType.VarChar, 40) { Value = uid });

            using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;

            var row = new StateRow
            {
                TvId = reader.GetInt32(reader.GetOrdinal("TvId")),
                SecretHash = reader.GetString(reader.GetOrdinal("SecretHash")),
                Status = reader.GetString(reader.GetOrdinal("Status")),
                DisplayCode = reader.GetString(reader.GetOrdinal("DisplayCode")),
                Name = Str(reader, "Name"),
                IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive")),
                AllowExternal = reader.GetBoolean(reader.GetOrdinal("AllowExternal")),
                Layout = reader.GetString(reader.GetOrdinal("Layout")),
                RotateSeconds = reader.GetInt32(reader.GetOrdinal("RotateSeconds")),
                AllCameras = reader.GetBoolean(reader.GetOrdinal("AllCameras")),
                PreloadNext = reader.GetBoolean(reader.GetOrdinal("PreloadNext")),
                StreamMode = reader.GetString(reader.GetOrdinal("StreamMode")),
                Mosaic = reader.GetBoolean(reader.GetOrdinal("Mosaic")),
                LastIp = Str(reader, "LastIp"),
                LastNetwork = Str(reader, "LastNetwork"),
                SecondsSinceSeen = Int(reader, "SecondsSinceSeen")
            };

            if (await reader.NextResultAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    row.Cameras.Add(new CameraRow(
                        reader.GetInt32(reader.GetOrdinal("CameraId")),
                        reader.GetString(reader.GetOrdinal("Name")),
                        Str(reader, "Area"),
                        reader.GetString(reader.GetOrdinal("MtxPath")),
                        CctvFisheye.Effective(Str(reader, "LensType"), Str(reader, "FisheyeJson"))));
                }
            }

            return row;
        }
        finally
        {
            if (wasClosed) await conn.CloseAsync();
        }
    }

    // Terakhir terlihat. Dibatasi di sini: tulis hanya kalau >= 30 detik sejak tulisan terakhir
    // atau jaringan/IP berubah -- polling TV tidak menulis tabel tiap request.
    public const int SeenMinSeconds = 30;

    public async Task SeenIfDueAsync(StateRow row, string? ip, string network, int systemUserId)
    {
        ip = Potong(ip, 45);
        var due = row.SecondsSinceSeen is null or >= SeenMinSeconds
                  || !string.Equals(row.LastNetwork, network, StringComparison.Ordinal)
                  || !string.Equals(row.LastIp, ip, StringComparison.Ordinal);
        if (!due) return;

        await ManageAsync(
            "EXEC cctv.SIS_Tv_Manage @Action = 'SEEN', @TvId = @TvId, @Ip = @Ip, @Network = @Network, @UserId = @UserId",
            P("@TvId", row.TvId), P("@Ip", ip), P("@Network", network), P("@UserId", systemUserId));
    }

    // Berubah tiap pengaturan tampilan / daftar kamera (termasuk nama kamera) berubah.
    // Status online kamera SENGAJA tidak ikut: kamera putus-sambung tidak menyusun ulang grid TV.
    public static string ConfigVersion(StateRow row)
    {
        var sb = new StringBuilder();
        sb.Append(row.Name).Append('|').Append(row.Layout).Append('|')
          .Append(row.RotateSeconds.ToString(CultureInfo.InvariantCulture)).Append('|')
          .Append(row.PreloadNext ? '1' : '0').Append('|').Append(row.StreamMode).Append('|')
          .Append(row.Mosaic ? '1' : '0');
        foreach (var c in row.Cameras)
        {
            sb.Append('|').Append(c.CameraId.ToString(CultureInfo.InvariantCulture)).Append(':').Append(c.Name);
            // Prompt 102: jenis lensa / arah fisheye berubah -> TV menyusun ulang (pelurusan ikut baru).
            if (c.Fisheye is not null) sb.Append(":fe=").Append(CctvFisheye.Serialize(c.Fisheye));
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }

    // ==================== admin ====================

    public Task<List<CctvTvDto>> GetListAsync(CancellationToken ct = default) =>
        _db.Database.SqlQueryRaw<CctvTvDto>("EXEC cctv.SIS_Tv_List").ToListAsync(ct);

    public async Task<CctvTvDetailDto?> GetByIdAsync(int tvId, CancellationToken ct = default)
    {
        var conn = (SqlConnection)_db.Database.GetDbConnection();
        var wasClosed = conn.State != ConnectionState.Open;
        if (wasClosed) await conn.OpenAsync(ct);

        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "cctv.SIS_Tv_Get";
            cmd.CommandType = CommandType.StoredProcedure;
            cmd.Parameters.Add(new SqlParameter("@TvId", tvId));

            using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;

            var d = new CctvTvDetailDto
            {
                TvId = reader.GetInt32(reader.GetOrdinal("TvId")),
                DisplayCode = reader.GetString(reader.GetOrdinal("DisplayCode")),
                Name = Str(reader, "Name"),
                Status = reader.GetString(reader.GetOrdinal("Status")),
                IsActive = reader.GetBoolean(reader.GetOrdinal("IsActive")),
                AllowExternal = reader.GetBoolean(reader.GetOrdinal("AllowExternal")),
                Layout = reader.GetString(reader.GetOrdinal("Layout")),
                RotateSeconds = reader.GetInt32(reader.GetOrdinal("RotateSeconds")),
                AllCameras = reader.GetBoolean(reader.GetOrdinal("AllCameras")),
                PreloadNext = reader.GetBoolean(reader.GetOrdinal("PreloadNext")),
                StreamMode = reader.GetString(reader.GetOrdinal("StreamMode")),
                Mosaic = reader.GetBoolean(reader.GetOrdinal("Mosaic")),
                CameraCount = reader.GetInt32(reader.GetOrdinal("CameraCount")),
                DeviceInfo = Str(reader, "DeviceInfo"),
                LastSeenAt = Dt(reader, "LastSeenAt"),
                LastIp = Str(reader, "LastIp"),
                LastNetwork = Str(reader, "LastNetwork"),
                IsOnline = reader.GetBoolean(reader.GetOrdinal("IsOnline")),
                RequestedAt = reader.GetDateTime(reader.GetOrdinal("RequestedAt")),
                DecidedAt = Dt(reader, "DecidedAt")
            };

            if (await reader.NextResultAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    d.Cameras.Add(new CctvTvSelectedCameraDto
                    {
                        CameraId = reader.GetInt32(reader.GetOrdinal("CameraId")),
                        Name = reader.GetString(reader.GetOrdinal("Name")),
                        Area = Str(reader, "Area"),
                        SortOrder = reader.GetInt32(reader.GetOrdinal("SortOrder")),
                        IsVisible = reader.GetBoolean(reader.GetOrdinal("IsVisible"))
                    });
                }
            }

            return d;
        }
        finally
        {
            if (wasClosed) await conn.CloseAsync();
        }
    }

    public Task<(bool Success, string Error, int Id)> ApproveAsync(int tvId, string? name, int userId) =>
        ManageAsync("EXEC cctv.SIS_Tv_Manage @Action = 'APPROVE', @TvId = @TvId, @Name = @Name, @UserId = @UserId",
            P("@TvId", tvId), P("@Name", name), P("@UserId", userId));

    public Task<(bool Success, string Error, int Id)> RejectAsync(int tvId, int userId) =>
        ManageAsync("EXEC cctv.SIS_Tv_Manage @Action = 'REJECT', @TvId = @TvId, @UserId = @UserId",
            P("@TvId", tvId), P("@UserId", userId));

    public Task<(bool Success, string Error, int Id)> RevokeAsync(int tvId, int userId) =>
        ManageAsync("EXEC cctv.SIS_Tv_Manage @Action = 'REVOKE', @TvId = @TvId, @UserId = @UserId",
            P("@TvId", tvId), P("@UserId", userId));

    public Task<(bool Success, string Error, int Id)> DeleteAsync(int tvId, int userId) =>
        ManageAsync("EXEC cctv.SIS_Tv_Manage @Action = 'DELETE', @TvId = @TvId, @UserId = @UserId",
            P("@TvId", tvId), P("@UserId", userId));

    public Task<(bool Success, string Error, int Id)> UpdateAsync(int tvId, CctvTvSaveRequest r, int userId) =>
        ManageAsync(
            @"EXEC cctv.SIS_Tv_Manage @Action = 'UPDATE', @TvId = @TvId, @Name = @Name, @IsActive = @IsActive,
                @AllowExternal = @AllowExternal, @Layout = @Layout, @RotateSeconds = @RotateSeconds,
                @AllCameras = @AllCameras, @CameraIds = @CameraIds, @PreloadNext = @PreloadNext,
                @StreamMode = @StreamMode, @Mosaic = @Mosaic, @UserId = @UserId",
            P("@TvId", tvId), P("@Name", r.Name), P("@IsActive", r.IsActive), P("@AllowExternal", r.AllowExternal),
            P("@Layout", r.Layout), P("@RotateSeconds", r.RotateSeconds), P("@AllCameras", r.AllCameras),
            P("@CameraIds", JsonSerializer.Serialize(r.CameraIds ?? new List<int>())), P("@PreloadNext", r.PreloadNext),
            P("@StreamMode", r.StreamMode), P("@Mosaic", r.Mosaic), P("@UserId", userId));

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

    private static string? Potong(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        return s.Length <= max ? s : s[..max];
    }

    private static string? Str(SqlDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    private static int? Int(SqlDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetInt32(i);
    }

    private static DateTime? Dt(SqlDataReader r, string col)
    {
        var i = r.GetOrdinal(col);
        return r.IsDBNull(i) ? null : r.GetDateTime(i);
    }
}

// Prompt 98: dalam / luar pabrik. Dalam = TANPA header Cloudflare (CF-Connecting-IP) DAN IP asal
// ada di Cctv:TvLanCidrs. Header lain dari klien tidak dipercaya untuk keputusan ini
// (X-Forwarded-For hanya diterapkan Program.cs dari proxy loopback = cloudflared).
public class CctvTvNetworkResolver
{
    public static readonly string[] DefaultLanCidrs = ["192.168.8.0/22", "127.0.0.1/32"];

    private readonly List<System.Net.IPNetwork> _lan = new();

    public CctvTvNetworkResolver(IOptions<CctvOptions> options, ILogger<CctvTvNetworkResolver> logger)
    {
        var cidrs = options.Value.TvLanCidrs is { Length: > 0 } c ? c : DefaultLanCidrs;
        foreach (var s in cidrs)
        {
            if (System.Net.IPNetwork.TryParse(s?.Trim() ?? string.Empty, out var net)) _lan.Add(net);
            else logger.LogWarning("Cctv:TvLanCidrs berisi nilai tidak valid: {Nilai}", s);
        }
    }

    public string Resolve(HttpContext ctx)
    {
        if (ctx.Request.Headers.ContainsKey("CF-Connecting-IP")) return CctvTvNetwork.Internet;

        var ip = ctx.Connection.RemoteIpAddress;
        if (ip is null) return CctvTvNetwork.Internet;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

        return _lan.Any(n => n.Contains(ip)) ? CctvTvNetwork.Lan : CctvTvNetwork.Internet;
    }

    // IP untuk ditampilkan di admin. Lewat Cloudflare: CF-Connecting-IP (diisi Cloudflare).
    public static string? ClientIp(HttpContext ctx)
    {
        var cf = ctx.Request.Headers["CF-Connecting-IP"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(cf) && System.Net.IPAddress.TryParse(cf.Trim(), out var cfIp))
            return cfIp.ToString();

        var ip = ctx.Connection.RemoteIpAddress;
        if (ip is null) return null;
        return (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
    }
}
