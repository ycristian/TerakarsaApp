using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TerakarsaApp.API.Services;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Tests;

// Prompt 102: kamera 360 (fisheye) -- validasi fisheye_json, nilai bawaan, pembuat filter v360, susunan 2 + 3,
// dan bukti numerik bahwa pelurusan browser (cctvFisheye.js) = v360 ffmpeg untuk arah yang sama.
public class CctvFisheyeTests
{
    // ==================== bawaan ====================

    [Fact]
    public void Bawaan_lima_arah_pan_72_tilt_45_fov_75_lingkaran_penuh()
    {
        var d = CctvFisheye.Default();
        Assert.Equal((0.5, 0.5, 0.5, 180.0), (d.Cx, d.Cy, d.R, d.Fov));
        Assert.Equal(new[] { 0.0, 72, 144, 216, 288 }, d.Views.Select(v => v.Pan));
        Assert.All(d.Views, v => { Assert.Equal(45, v.Tilt); Assert.Equal(75, v.Fov); });
        Assert.Null(CctvFisheye.Validate(d));
        Assert.True(CctvFisheye.IsDefault(d));
    }

    [Fact]
    public void Effective_normal_null_fisheye_kosong_atau_rusak_jadi_bawaan()
    {
        Assert.Null(CctvFisheye.Effective(CctvLensType.Normal, "{\"cx\":0.5}"));
        Assert.Null(CctvFisheye.Effective(null, null));
        Assert.True(CctvFisheye.IsDefault(CctvFisheye.Effective(CctvLensType.Fisheye, null)!));
        Assert.True(CctvFisheye.IsDefault(CctvFisheye.Effective("FISHEYE", "{rusak")!));
        Assert.True(CctvFisheye.IsDefault(CctvFisheye.Effective("FISHEYE", "{\"views\":[]}")!));
    }

    // ==================== validasi fisheye_json ====================

    private static string Json(double cx = 0.5, double cy = 0.5, double r = 0.5, double fov = 180,
        int count = 5, double pan = 10, double tilt = 45, double vfov = 75)
    {
        var views = string.Join(",", Enumerable.Range(0, count).Select(i =>
            FormattableString.Invariant($"{{\"pan\":{pan + i * 72},\"tilt\":{tilt},\"fov\":{vfov}}}")));
        return FormattableString.Invariant($"{{\"cx\":{cx},\"cy\":{cy},\"r\":{r},\"fov\":{fov},\"views\":[{views}]}}");
    }

    [Fact]
    public void Json_valid_diterima_dan_pan_dinormalkan()
    {
        Assert.True(CctvFisheye.TryParse(Json(pan: -30), out var cfg, out var err), err);
        Assert.Equal(330, cfg!.Views[0].Pan);
        Assert.Equal(42, cfg.Views[1].Pan);
    }

    [Theory]
    [InlineData("bukan json", "bukan JSON yang valid")]
    [InlineData("", "kosong")]
    [InlineData("{\"views\":\"x\"}", "bukan JSON yang valid")]
    [InlineData("{\"cx\":\"0.5\",\"views\":[]}", "bukan JSON yang valid")]   // angka sebagai teks ditolak
    public void Json_tidak_valid_ditolak_dengan_pesan_indonesia(string json, string pesan)
    {
        Assert.False(CctvFisheye.TryParse(json, out _, out var err));
        Assert.Contains(pesan, err);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(0)]
    public void Jumlah_arah_harus_tepat_lima(int n)
    {
        Assert.False(CctvFisheye.TryParse(Json(count: n), out _, out var err));
        Assert.Contains("tepat 5 arah", err);
    }

    [Theory]
    [InlineData(29.9, "Lebar pandang")]
    [InlineData(110.1, "Lebar pandang")]
    public void Fov_potongan_30_sampai_110(double fov, string pesan)
    {
        Assert.False(CctvFisheye.TryParse(Json(vfov: fov), out _, out var err));
        Assert.Contains(pesan, err);
        Assert.True(CctvFisheye.TryParse(Json(vfov: 30), out _, out _));
        Assert.True(CctvFisheye.TryParse(Json(vfov: 110), out _, out _));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(90.5)]
    public void Tilt_0_sampai_90(double tilt)
    {
        Assert.False(CctvFisheye.TryParse(Json(tilt: tilt), out _, out var err));
        Assert.Contains("Tilt", err);
    }

    [Fact]
    public void Lensa_dan_lingkaran_di_luar_rentang_ditolak()
    {
        Assert.False(CctvFisheye.TryParse(Json(fov: 100), out _, out _));      // sudut lensa
        Assert.False(CctvFisheye.TryParse(Json(r: 0.6), out _, out _));        // jari-jari > setengah lebar
        Assert.False(CctvFisheye.TryParse(Json(cx: 0.6, r: 0.5), out _, out var e1));   // keluar bingkai
        Assert.Contains("keluar dari bingkai", e1);
        Assert.False(CctvFisheye.TryParse(Json(cy: 0.9, r: 0.3), out _, out _));
        Assert.True(CctvFisheye.TryParse(Json(cx: 0.52, cy: 0.48, r: 0.45, fov: 190), out _, out _));
    }

    // ==================== filter v360 ====================

    [Fact]
    public void Filter_satu_arah_invariant_tanpa_spasi_dan_kutip()
    {
        var lama = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("id-ID");   // koma desimal -- tidak boleh bocor ke perintah
        try
        {
            var cfg = CctvFisheye.Default();
            var f = CctvFisheyeFilter.View(cfg, new CctvFisheyeView { Pan = 72, Tilt = 45.5, Fov = 75 }, 320, 198);
            Assert.StartsWith("v360=input=fisheye:output=flat:ih_fov=180:iv_fov=180:h_fov=75:v_fov=", f);
            Assert.EndsWith(":w=320:h=198", f);
            Assert.DoesNotContain(" ", f);
            Assert.DoesNotContain("\"", f);
            Assert.DoesNotContain("'", f);
            Assert.DoesNotContain(",", f);   // koma = pemisah filter di filtergraph
            Assert.Matches(@"yaw=-?\d+(\.\d+)?:pitch=-?\d+(\.\d+)?:roll=-?\d+(\.\d+)?", f);
        }
        finally
        {
            CultureInfo.CurrentCulture = lama;
        }
    }

    [Fact]
    public void Crop_hanya_kalau_lingkaran_bukan_bawaan()
    {
        Assert.Null(CctvFisheyeFilter.Crop(CctvFisheye.Default()));
        var cfg = CctvFisheye.Default();
        cfg.Cx = 0.52; cfg.Cy = 0.5; cfg.R = 0.45;
        Assert.Equal("crop=w=iw*0.9:h=iw*0.9:x=iw*0.07:y=ih*0.5-iw*0.45", CctvFisheyeFilter.Crop(cfg));
    }

    [Fact]
    public void Susunan_dua_tambah_tiga_pas_640x360_tanpa_tumpang_tindih()
    {
        var cells = CctvFisheyeFilter.Cells;
        Assert.Equal(5, cells.Count);
        Assert.Equal(CctvFisheyeFilter.TileW * CctvFisheyeFilter.TileH, cells.Sum(c => c.W * c.H));
        for (var y = 0; y < CctvFisheyeFilter.TileH; y++)
        for (var x = 0; x < CctvFisheyeFilter.TileW; x++)
            Assert.Equal(1, cells.Count(c => x >= c.X && x < c.X + c.W && y >= c.Y && y < c.Y + c.H));

        // 2 atas + 3 bawah, baris atas +-55%
        Assert.Equal(2, cells.Count(c => c.Y == 0));
        Assert.Equal(3, cells.Count(c => c.Y > 0));
        Assert.InRange(cells[0].H / (double)CctvFisheyeFilter.TileH, 0.54, 0.56);
        // ukuran & posisi genap (yuv420p)
        Assert.All(cells, c => Assert.True(c.X % 2 == 0 && c.Y % 2 == 0 && c.SliceW % 2 == 0 && c.SliceH % 2 == 0));
    }

    [Fact]
    public void Tile_lima_v360_dari_satu_input()
    {
        var t = CctvFisheyeFilter.Tile(CctvFisheye.Default(), "2:v", "v2", "2", "15");
        Assert.StartsWith("[2:v]setpts=PTS-STARTPTS,fps=15,split=5", t);
        Assert.Equal(5, Count(t, "v360=input=fisheye"));
        Assert.EndsWith("xstack=inputs=5:layout=0_0|320_0|0_198|214_198|426_198,setsar=1[v2]", t);
        Assert.DoesNotContain(" ", t);
    }

    [Fact]
    public void Mosaik_kotak_fisheye_lima_arah_input_path_asli()
    {
        var svc = new CctvMosaicService(Options.Create(new CctvOptions()), NullLogger<CctvMosaicService>.Instance);
        var cams = new List<CctvMosaicSlot>
        {
            new(1, "cam8_01", true),
            new(2, "cam8_87", true, CctvFisheye.Default()),
            new(3, "cam8_03", true),
            new(4, "cam8_04", true)
        };
        var plan = svc.Plan("2X2", cams)[0];
        Assert.Contains("-i rtsp://localhost:8554/cam8_87 ", plan.Command);
        Assert.DoesNotContain("_h264", plan.Command);
        Assert.Equal(5, Count(plan.Command, "v360="));
        // kotak lain tetap scale/pad seperti sebelum Prompt 102
        Assert.Contains("[0:v]setpts=PTS-STARTPTS,scale=640:360:force_original_aspect_ratio=decrease,", plan.Command);
        Assert.Contains("[1:v]setpts=PTS-STARTPTS,fps=", plan.Command);
        Assert.Contains("xstack=inputs=4:layout=0_0|640_0|0_360|640_360[out]", plan.Command);

        var args = plan.Command.Split(' ');
        var filter = args[Array.IndexOf(args, "-filter_complex") + 1];
        Assert.EndsWith("[out]", filter);
        Assert.DoesNotContain("\"", plan.Command);
        Assert.DoesNotContain("'", plan.Command);

        // arah diubah -> perintah & nama path baru
        var ubah = CctvFisheye.Default();
        ubah.Views[0].Pan = 10;
        cams[1] = new CctvMosaicSlot(2, "cam8_87", true, ubah);
        var plan2 = svc.Plan("2X2", cams)[0];
        Assert.NotEqual(plan.Path, plan2.Path);

        // kamera fisheye offline -> kotak hitam, tanpa v360
        cams[1] = new CctvMosaicSlot(2, "cam8_87", false, CctvFisheye.Default());
        Assert.DoesNotContain("v360", svc.Plan("2X2", cams)[0].Command);
    }

    // ==================== browser == v360 ====================
    // Untuk titik-titik di dalam satu potongan: koordinat gambar fisheye dari rumus browser (shader cctvFisheye.js)
    // dibandingkan dengan tiruan langkah v360 ffmpeg (flat_to_xyz -> rotate(quaternion ypr) -> xyz_to_fisheye),
    // memakai yaw/pitch/roll dari CctvFisheyeFilter.Rotation.

    public static IEnumerable<object[]> Arah() =>
        new[]
        {
            new object[] { 0.0, 45.0, 75.0 }, new object[] { 72.0, 45.0, 75.0 }, new object[] { 144.0, 45.0, 75.0 },
            new object[] { 216.0, 45.0, 75.0 }, new object[] { 288.0, 45.0, 75.0 }, new object[] { 33.3, 10.0, 40.0 },
            new object[] { 200.0, 80.0, 110.0 }, new object[] { 90.0, 90.0, 60.0 }, new object[] { 270.0, 90.0, 60.0 },
            new object[] { 0.0, 0.0, 90.0 }, new object[] { 359.9, 60.0, 30.0 }, new object[] { 123.0, 89.0, 75.0 }
        };

    [Theory]
    [MemberData(nameof(Arah))]
    public void Rumus_browser_sama_dengan_v360(double pan, double tilt, double fov)
    {
        var cfg = CctvFisheye.Default();
        var view = new CctvFisheyeView { Pan = pan, Tilt = tilt, Fov = fov };
        BandingkanSemuaTitik(cfg, view, 320, 198, crop: false);
    }

    [Fact]
    public void Rumus_browser_sama_dengan_crop_lalu_v360()
    {
        var cfg = CctvFisheye.Default();
        cfg.Cx = 0.52; cfg.Cy = 0.47; cfg.R = 0.45; cfg.Fov = 190;
        foreach (var o in Arah())
            BandingkanSemuaTitik(cfg, new CctvFisheyeView { Pan = (double)o[0], Tilt = (double)o[1], Fov = (double)o[2] }, 212, 160, crop: true);
    }

    [Fact]
    public void Arah_pan_0_tilt_45_menghadap_kanan_gambar_bulat()
    {
        // pusat potongan pan 0 ada di kanan pusat lingkaran, sejajar mendatar; pan 90 di bawah pusat (layar)
        var (u0, v0) = Browser(CctvFisheye.Default(), new CctvFisheyeView { Pan = 0, Tilt = 45, Fov = 75 }, 0, 0, 1);
        Assert.True(u0 > 0.7 && Math.Abs(v0 - 0.5) < 1e-9);
        var (u1, v1) = Browser(CctvFisheye.Default(), new CctvFisheyeView { Pan = 90, Tilt = 45, Fov = 75 }, 0, 0, 1);
        Assert.True(v1 > 0.7 && Math.Abs(u1 - 0.5) < 1e-9);
        // "atas" potongan (sy = -1) lebih jauh dari pusat lingkaran daripada "bawah" -> dinding di atas, lantai di bawah
        var (ua, _) = Browser(CctvFisheye.Default(), new CctvFisheyeView { Pan = 0, Tilt = 45, Fov = 75 }, 0, -1, 1);
        var (ub, _) = Browser(CctvFisheye.Default(), new CctvFisheyeView { Pan = 0, Tilt = 45, Fov = 75 }, 0, 1, 1);
        Assert.True(ua > ub);
    }

    private static void BandingkanSemuaTitik(CctvFisheyeConfig cfg, CctvFisheyeView view, int w, int h, bool crop)
    {
        var (yaw, pitch, roll) = CctvFisheyeFilter.Rotation(view);
        var vfov = CctvFisheyeFilter.VerticalFov(view.Fov, w, h);
        for (var sy = -1.0; sy <= 1.0001; sy += 0.25)
        for (var sx = -1.0; sx <= 1.0001; sx += 0.25)
        {
            // gambar persegi (kamera fisheye) -> aspek 1
            var (ub, vb) = Browser(cfg, view, sx, sy, (double)w / h);
            var (uf, vf) = V360(cfg.Fov, view.Fov, vfov, yaw, pitch, roll, sx, sy);
            if (crop)
            {
                // koordinat di gambar hasil crop (persegi 2r sekeliling pusat lingkaran) -> gambar asli
                uf = cfg.Cx - cfg.R + uf * 2 * cfg.R;
                vf = cfg.Cy - cfg.R + vf * 2 * cfg.R;
            }
            Assert.True(Math.Abs(ub - uf) < 1e-6 && Math.Abs(vb - vf) < 1e-6,
                $"pan {view.Pan} tilt {view.Tilt} fov {view.Fov} titik ({sx},{sy}): browser ({ub:0.######},{vb:0.######}) v360 ({uf:0.######},{vf:0.######})");
        }
    }

    // Shader cctvFisheye.js (gambar persegi: uAsp = 1). sx kanan, sy bawah.
    private static (double U, double V) Browser(CctvFisheyeConfig cfg, CctvFisheyeView v, double sx, double sy, double sliceAspect)
    {
        const double deg = Math.PI / 180;
        double p = v.Pan * deg, t = v.Tilt * deg;
        double[] f = { Math.Sin(t) * Math.Cos(p), Math.Sin(t) * Math.Sin(p), Math.Cos(t) };
        double[] r = { -Math.Sin(p), Math.Cos(p), 0 };
        double[] d = { -Math.Cos(t) * Math.Cos(p), -Math.Cos(t) * Math.Sin(p), Math.Sin(t) };
        var tx = Math.Tan(v.Fov * deg / 2);
        var ty = tx / sliceAspect;
        var ray = new double[3];
        for (var i = 0; i < 3; i++) ray[i] = f[i] + sx * tx * r[i] + sy * ty * d[i];
        Normalize(ray);
        var th = Math.Acos(Math.Clamp(ray[2], -1, 1));
        var hh = Math.Sqrt(ray[0] * ray[0] + ray[1] * ray[1]);
        double dx = hh > 1e-12 ? ray[0] / hh : 0, dy = hh > 1e-12 ? ray[1] / hh : 0;
        var rr = cfg.R * th / (cfg.Fov * deg / 2);
        return (cfg.Cx + rr * dx, cfg.Cy + rr * 1.0 * dy);
    }

    // Tiruan vf_v360.c: flat_to_xyz, set_rotation (rorder "ypr"), rotate, xyz_to_fisheye. Hasil 0..1 (u kanan, v bawah).
    private static (double U, double V) V360(double ihFov, double hFov, double vFov, double yaw, double pitch, double roll,
        double sx, double sy)
    {
        const double deg = Math.PI / 180;
        double[] vec = { Math.Tan(hFov * deg / 2) * sx, Math.Tan(vFov * deg / 2) * sy, 1 };
        Normalize(vec);

        double[] qy = { Math.Cos(yaw * deg / 2), 0, Math.Sin(yaw * deg / 2), 0 };
        double[] qp = { Math.Cos(pitch * deg / 2), Math.Sin(pitch * deg / 2), 0, 0 };
        double[] qr = { Math.Cos(roll * deg / 2), 0, 0, Math.Sin(roll * deg / 2) };
        double[] q = Mul(Mul(Mul(new double[] { 1, 0, 0, 0 }, qy), qp), qr);
        double[] qc = { q[0], -q[1], -q[2], -q[3] };
        var rq = Mul(Mul(q, new[] { 0, vec[0], vec[1], vec[2] }), qc);
        double x = rq[1], y = rq[2], z = rq[3];

        var h = Math.Sqrt(x * x + y * y);
        var lh = h > 0 ? h : 1;
        var phi = Math.Atan2(h, z) / Math.PI;
        var uf = x / lh * phi / (ihFov / 180);
        var vf = y / lh * phi / (ihFov / 180);
        return (uf + 0.5, vf + 0.5);   // scale(uf*2) dinormalkan ke 0..1
    }

    // multiply_quaternion ffmpeg (Hamilton)
    private static double[] Mul(double[] a, double[] b) => new[]
    {
        a[0] * b[0] - a[1] * b[1] - a[2] * b[2] - a[3] * b[3],
        a[1] * b[0] + a[0] * b[1] + a[2] * b[3] - a[3] * b[2],
        a[2] * b[0] + a[0] * b[2] + a[3] * b[1] - a[1] * b[3],
        a[3] * b[0] + a[0] * b[3] + a[1] * b[2] - a[2] * b[1]
    };

    private static void Normalize(double[] v)
    {
        var n = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        for (var i = 0; i < v.Length; i++) v[i] /= n;
    }

    private static int Count(string s, string sub)
    {
        var n = 0;
        for (var i = s.IndexOf(sub, StringComparison.Ordinal); i >= 0; i = s.IndexOf(sub, i + sub.Length, StringComparison.Ordinal)) n++;
        return n;
    }
}
