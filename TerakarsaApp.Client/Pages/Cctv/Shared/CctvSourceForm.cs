using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.Client.Pages.Cctv.Shared;

// Prompt 101: isian pembentuk source RTSP di form kamera (CctvSourceFields). User & kode selalu
// kosong saat form dibuka (write-only); kosong saat simpan = tidak diubah.
public class CctvSourceForm
{
    public string? IpAddress { get; set; }
    public int RtspPort { get; set; } = 554;
    public int RtspChannel { get; set; } = 1;
    public string? RtspUser { get; set; }
    public string? RtspSecret { get; set; }
    public bool HasRtspSecret { get; set; }

    public static CctvSourceForm From(CctvCameraDetailDto d) => new()
    {
        IpAddress = d.IpAddress,
        RtspPort = d.RtspPort,
        RtspChannel = d.RtspChannel,
        HasRtspSecret = d.HasRtspSecret
    };

    // Isi request simpan. User/kode hanya dikirim kalau diisi (API menolak 403 tanpa module CCTV_KODE).
    public void ApplyTo(CctvCameraSaveRequest r)
    {
        r.IpAddress = string.IsNullOrWhiteSpace(IpAddress) ? null : IpAddress.Trim();
        r.RtspPort = RtspPort;
        r.RtspChannel = RtspChannel;
        r.RtspUser = string.IsNullOrWhiteSpace(RtspUser) ? null : RtspUser.Trim();
        r.RtspSecret = string.IsNullOrEmpty(RtspSecret) ? null : RtspSecret;
    }

    // Setelah simpan (berhasil / gagal) kode jangan tertinggal di memori form.
    public void ClearSecret()
    {
        RtspSecret = null;
        RtspUser = null;
    }
}
