namespace TerakarsaApp.Shared.Cctv;

// Prompt 98: TV CCTV -- TV (app Android TV / halaman /cctv-tv/) menampilkan live CCTV tanpa
// login user. Identitas TV = ID + rahasia perangkat (header X-Tv-Device / X-Tv-Secret);
// server hanya menyimpan hash rahasia. Rahasia TIDAK PERNAH ada di DTO mana pun.

public static class CctvTvStatus
{
    // status baris cctv.tv_devices
    public const string Pending = "PENDING";
    public const string Approved = "APPROVED";
    public const string Rejected = "REJECTED";
    public const string Revoked = "REVOKED";

    // tambahan hanya di jawaban api/cctv/tv/state
    public const string Nonaktif = "NONAKTIF";        // is_active = 0
    public const string LuarDitolak = "LUAR_DITOLAK";  // dibuka dari luar pabrik, allow_external = 0
    public const string Ok = "OK";
}

public static class CctvTvLayout
{
    public const string Satu = "1";
    public const string Dua = "2X2";
    public const string Tiga = "3X3";

    public static int PerPage(string? layout) => layout switch
    {
        Satu => 1,
        Tiga => 9,
        _ => 4
    };

    public static string Label(string? layout) => layout switch
    {
        Satu => "1 kamera",
        Tiga => "3×3",
        _ => "2×2"
    };
}

public static class CctvTvNetwork
{
    public const string Lan = "LAN";
    public const string Internet = "INTERNET";
}

// ==================== untuk TV (api/cctv/tv) ====================

public class CctvTvRegisterRequest
{
    public string? DeviceInfo { get; set; }
}

public class CctvTvRegisterResponse
{
    public string Status { get; set; } = string.Empty;
    public string DisplayCode { get; set; } = string.Empty;
}

public class CctvTvStateResponse
{
    // PENDING | REJECTED | REVOKED | NONAKTIF | LUAR_DITOLAK | OK
    public string Status { get; set; } = string.Empty;
    public string? DisplayCode { get; set; }
    // LAN | INTERNET -- dari mana request ini datang menurut server
    public string Network { get; set; } = CctvTvNetwork.Internet;

    // hanya kalau Status = OK
    public string? Name { get; set; }
    public string? Layout { get; set; }
    public int? RotateSeconds { get; set; }
    public string? ConfigVersion { get; set; }
    public List<CctvTvCameraDto>? Cameras { get; set; }
}

// Tidak pernah berisi alamat MediaMTX / URL RTSP -- Path = nama path, sama dengan token Live.
public class CctvTvCameraDto
{
    public int CameraId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Area { get; set; }
    public string Path { get; set; } = string.Empty;
    public bool Online { get; set; }
    public string? VideoCodec { get; set; }
}

public class CctvTvStreamTokensRequest
{
    public List<int> CameraIds { get; set; } = new();
}

public class CctvTvStreamTokenDto
{
    public int CameraId { get; set; }
    // path yang diputar (bisa "<path>_h264" untuk kamera H265, sama dengan Live)
    public string Path { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAt { get; set; }
}

// ==================== untuk admin (api/cctv/tv-admin) ====================

public class CctvTvDto
{
    public int TvId { get; set; }
    public string DisplayCode { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string Status { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public bool AllowExternal { get; set; }
    public string Layout { get; set; } = CctvTvLayout.Dua;
    public int RotateSeconds { get; set; }
    public bool AllCameras { get; set; }
    public int CameraCount { get; set; }
    public string? DeviceInfo { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public string? LastIp { get; set; }
    public string? LastNetwork { get; set; }
    public bool IsOnline { get; set; }
    public DateTime RequestedAt { get; set; }
    public DateTime? DecidedAt { get; set; }
}

public class CctvTvSelectedCameraDto
{
    public int CameraId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Area { get; set; }
    public int SortOrder { get; set; }
    public bool IsVisible { get; set; }
}

public class CctvTvDetailDto : CctvTvDto
{
    public List<CctvTvSelectedCameraDto> Cameras { get; set; } = new();
}

public class CctvTvApproveRequest
{
    public string Name { get; set; } = string.Empty;
}

public class CctvTvSaveRequest
{
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public bool AllowExternal { get; set; }
    public string Layout { get; set; } = CctvTvLayout.Dua;
    public int RotateSeconds { get; set; } = 15;
    public bool AllCameras { get; set; } = true;
    // urutan tampil = urutan di list (dipakai hanya kalau AllCameras = false)
    public List<int> CameraIds { get; set; } = new();
}
