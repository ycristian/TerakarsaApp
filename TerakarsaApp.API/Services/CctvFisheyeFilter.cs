using System.Globalization;
using System.Text;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Services;

// Prompt 102: pelurusan fisheye di server -- HANYA dipakai di perintah mosaik TV (CctvMosaicService).
// Satu kotak mosaik 640x360 = 5 potongan lurus (2 atas + 3 bawah) dari SATU input kamera:
//   crop (lingkaran -> persegi) -> split=5 -> v360 fisheye->flat per arah -> pad (garis pemisah) -> xstack.
//
// Rumus SAMA dengan wwwroot/js/cctvFisheye.js (lihat CctvFisheyeModels.cs untuk definisi pan/tilt/fov):
//   kamera (x kanan gambar, y bawah gambar, z = sumbu lensa ke lantai)
//   depan  f = (sin t cos p, sin t sin p, cos t)
//   kanan  R = (-sin p, cos p, 0)                 -> pan bertambah ke kanan potongan
//   bawah  D = (-cos t cos p, -cos t sin p, sin t) -> "atas" potongan = ke luar lingkaran (ke dinding)
//   sinar potongan = f + sx*tan(hfov/2)*R + sy*tan(vfov/2)*D   (sx kanan, sy bawah, -1..1)
//   fisheye equidistant: jarak dari pusat = r * theta / (lensFov/2)
// v360 (ffmpeg) memutar vektor keluaran flat (x kanan, y bawah, z depan) dengan Ry(yaw)*Rx(pitch)*Rz(roll)
// (rorder bawaan "ypr") ke koordinat input fisheye -> yaw/pitch/roll dipilih supaya matriks putarnya
// = [R | D | f] (kolom). Lihat Rotation().
//
// Aturan perintah mosaik tetap: tanpa spasi di dalam satu argumen, tanpa tanda kutip, angka invariant.
public static class CctvFisheyeFilter
{
    // Ukuran kotak mosaik (sama dengan CctvMosaicService).
    public const int TileW = 640;
    public const int TileH = 360;

    // Susunan 2 + 3 di kotak 640x360: sel menutup kotak tanpa celah; potongan = sel dikurangi garis pemisah
    // 2 px di kiri (kolom > 0) / atas (baris bawah), diisi hitam oleh pad. Semua ukuran & posisi genap (yuv420p).
    // Baris atas 198 px = 55% tinggi (CctvFisheye.TopRowFraction).
    public sealed record Cell(int X, int Y, int W, int H, int PadX, int PadY)
    {
        public int SliceW => W - PadX;
        public int SliceH => H - PadY;
    }

    public static readonly IReadOnlyList<Cell> Cells = new[]
    {
        new Cell(0,   0,   320, 198, 0, 0),
        new Cell(320, 0,   320, 198, 2, 0),
        new Cell(0,   198, 214, 162, 0, 2),
        new Cell(214, 198, 212, 162, 2, 2),
        new Cell(426, 198, 214, 162, 2, 2)
    };

    private const double Deg = Math.PI / 180.0;

    // yaw/pitch/roll (derajat) untuk v360 dari satu arah pandang.
    public static (double Yaw, double Pitch, double Roll) Rotation(CctvFisheyeView v)
    {
        var p = v.Pan * Deg;
        var t = v.Tilt * Deg;
        double sp = Math.Sin(p), cp = Math.Cos(p), st = Math.Sin(t), ct = Math.Cos(t);

        // M = [R | D | f]
        double m00 = -sp, m10 = cp, m20 = 0;          // R
        double m11 = -ct * sp;                        // D.y
        double m02 = st * cp, m12 = st * sp, m22 = ct; // f

        // M = Ry(yaw) * Rx(pitch) * Rz(roll):  M12 = -sin(pitch), M02 = sin(yaw)cos(pitch),
        // M22 = cos(yaw)cos(pitch), M10 = cos(pitch)sin(roll), M11 = cos(pitch)cos(roll)
        var pitch = Math.Asin(Math.Clamp(-m12, -1, 1));
        double yaw, roll;
        if (Math.Abs(Math.Cos(pitch)) > 1e-6)
        {
            yaw = Math.Atan2(m02, m22);
            roll = Math.Atan2(m10, m11);
        }
        else
        {
            // gimbal (mendatar tepat ke arah pan 90 / 270): roll = 0, yaw dari baris 0 / 2
            roll = 0;
            yaw = Math.Atan2(-m20, m00);
        }

        return (yaw / Deg, pitch / Deg, roll / Deg);
    }

    // Lebar pandang tegak dari lebar pandang mendatar + aspek potongan (sama dengan browser).
    public static double VerticalFov(double hFov, int w, int h) =>
        2 * Math.Atan(Math.Tan(hFov * Deg / 2) * h / w) / Deg;

    // Potong lingkaran jadi persegi tepat sekeliling lingkaran -> v360 memakai lensFov untuk ih_fov & iv_fov.
    // Bawaan (pusat di tengah, r = setengah lebar) -> null: gambar persegi dipakai utuh.
    public static string? Crop(CctvFisheyeConfig cfg)
    {
        if (Same(cfg.Cx, 0.5) && Same(cfg.Cy, 0.5) && Same(cfg.R, 0.5)) return null;
        var d = N(2 * cfg.R);
        return $"crop=w=iw*{d}:h=iw*{d}:x=iw*{N(cfg.Cx - cfg.R)}:y=ih*{N(cfg.Cy)}-iw*{N(cfg.R)}";
    }

    // Satu potongan: v360 fisheye -> flat ukuran w x h.
    public static string View(CctvFisheyeConfig cfg, CctvFisheyeView v, int w, int h)
    {
        var (yaw, pitch, roll) = Rotation(v);
        var lens = N(cfg.Fov);
        return "v360=input=fisheye:output=flat" +
               $":ih_fov={lens}:iv_fov={lens}" +
               $":h_fov={N(v.Fov)}:v_fov={N(VerticalFov(v.Fov, w, h))}" +
               $":yaw={N(yaw)}:pitch={N(pitch)}:roll={N(roll)}" +
               $":w={w}:h={h}";
    }

    // Rantai filter lengkap satu kotak fisheye: [input] -> ... -> [output] 640x360.
    // tag membuat label unik per kotak (mis. indeks input).
    public static string Tile(CctvFisheyeConfig cfg, string input, string output, string tag, string fps)
    {
        var sb = new StringBuilder();
        sb.Append($"[{input}]setpts=PTS-STARTPTS,fps={fps},");
        var crop = Crop(cfg);
        if (crop is not null) sb.Append(crop).Append(',');
        sb.Append($"split={Cells.Count}");
        for (var k = 0; k < Cells.Count; k++) sb.Append($"[fe{tag}s{k}]");
        sb.Append(';');

        for (var k = 0; k < Cells.Count; k++)
        {
            var c = Cells[k];
            var v = k < cfg.Views.Count ? cfg.Views[k] : CctvFisheye.Default().Views[k];
            sb.Append($"[fe{tag}s{k}]").Append(View(cfg, v, c.SliceW, c.SliceH))
              .Append($",pad={c.W}:{c.H}:{c.PadX}:{c.PadY}:black[fe{tag}o{k}];");
        }

        for (var k = 0; k < Cells.Count; k++) sb.Append($"[fe{tag}o{k}]");
        sb.Append($"xstack=inputs={Cells.Count}:layout=")
          .Append(string.Join("|", Cells.Select(c => $"{c.X}_{c.Y}")))
          .Append($",setsar=1[{output}]");
        return sb.ToString();
    }

    private static bool Same(double a, double b) => Math.Abs(a - b) < 1e-6;

    // angka invariant, tanpa notasi ilmiah, maks 4 desimal ("-0" jadi "0")
    public static string N(double d)
    {
        var s = Math.Round(d, 4).ToString("0.####", CultureInfo.InvariantCulture);
        return s == "-0" ? "0" : s;
    }
}
