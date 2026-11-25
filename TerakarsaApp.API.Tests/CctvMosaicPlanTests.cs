using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TerakarsaApp.API.Services;

namespace TerakarsaApp.API.Tests;

// Prompt 100: rencana video gabungan (mosaik) TV -- fungsi murni (tanpa MediaMTX).
public class CctvMosaicPlanTests
{
    private static CctvMosaicService Svc() =>
        new(Options.Create(new CctvOptions()), NullLogger<CctvMosaicService>.Instance);

    private static List<CctvMosaicSlot> Kamera(int n, params int[] offline) =>
        Enumerable.Range(1, n)
            .Select(i => new CctvMosaicSlot(i, $"cam8_{i:00}", !offline.Contains(i)))
            .ToList();

    [Fact]
    public void Dua_kali_dua_lima_kamera_jadi_dua_halaman()
    {
        var plans = Svc().Plan("2X2", Kamera(5));
        Assert.Equal(2, plans.Count);
        Assert.Equal(new[] { 1, 2, 3, 4 }, plans[0].Slots);
        Assert.Equal(new[] { 5 }, plans[1].Slots);
        Assert.All(plans, p => Assert.Matches("^mos_[0-9a-f]{12}$", p.Path));
        Assert.True(CctvPathRules.IsValidPath(plans[0].Path));
    }

    [Fact]
    public void Nama_stabil_dan_berubah_kalau_kamera_offline()
    {
        var a = Svc().Plan("2X2", Kamera(4));
        var b = Svc().Plan("2X2", Kamera(4));
        var c = Svc().Plan("2X2", Kamera(4, offline: 3));
        Assert.Equal(a[0].Path, b[0].Path);
        Assert.NotEqual(a[0].Path, c[0].Path);
    }

    [Fact]
    public void Nama_berubah_kalau_encoder_berubah()
    {
        var lain = new CctvMosaicService(
            Options.Create(new CctvOptions { MosaicVideoArgs = "-c:v h264_qsv -bf 0 -g 30" }),
            NullLogger<CctvMosaicService>.Instance);
        var a = Svc().Plan("2X2", Kamera(4))[0];
        var b = lain.Plan("2X2", Kamera(4))[0];
        Assert.NotEqual(a.Path, b.Path);
        Assert.Contains("h264_qsv", b.Command);
        Assert.DoesNotContain("{NAMA}", b.Command);
    }

    [Fact]
    public void Kamera_offline_dan_slot_kosong_jadi_kotak_hitam()
    {
        var plan = Svc().Plan("2X2", Kamera(3, offline: 2))[0];
        Assert.Contains("rtsp://localhost:8554/cam8_01", plan.Command);
        Assert.DoesNotContain("cam8_02", plan.Command);
        Assert.Contains("rtsp://localhost:8554/cam8_03", plan.Command);
        // kamera 2 offline + slot ke-4 kosong
        Assert.Equal(2, CountOf(plan.Command, "-f lavfi -i color=c=black"));
        Assert.EndsWith($"rtsp://localhost:8554/{plan.Path}", plan.Command);
    }

    [Fact]
    public void Tiga_kali_tiga_susunan_xstack()
    {
        var plan = Svc().Plan("3X3", Kamera(9))[0];
        Assert.Contains("xstack=inputs=9:layout=0_0|640_0|1280_0|0_360|640_360|1280_360|0_720|640_720|1280_720[out]",
            plan.Command);
    }

    [Fact]
    public void Filter_tanpa_spasi_dan_tanpa_kutip()
    {
        var cmd = Svc().Plan("2X2", Kamera(4))[0].Command;
        var args = cmd.Split(' ');
        var filter = args[Array.IndexOf(args, "-filter_complex") + 1];
        Assert.StartsWith("[0:v]", filter);
        Assert.EndsWith("[out]", filter);
        Assert.DoesNotContain("\"", cmd);
        Assert.DoesNotContain("'", cmd);
    }

    [Fact]
    public void Layout_satu_dan_satu_kali_dua_tanpa_mosaik()
    {
        Assert.Empty(Svc().Plan("1", Kamera(4)));
        Assert.Empty(Svc().Plan("1X2", Kamera(4)));
    }

    [Fact]
    public void Path_kamera_tidak_valid_tidak_masuk_perintah()
    {
        var cams = new List<CctvMosaicSlot> { new(1, "cam ok;rm", true), new(2, "cam8_02", true) };
        var plan = Svc().Plan("2X2", cams)[0];
        Assert.DoesNotContain("rm", plan.Command.Replace("-rtsp_transport", "").Replace("-fflags", ""));
        Assert.Contains("cam8_02", plan.Command);
    }

    private static int CountOf(string s, string sub)
    {
        var n = 0;
        for (var i = s.IndexOf(sub, StringComparison.Ordinal); i >= 0; i = s.IndexOf(sub, i + sub.Length, StringComparison.Ordinal)) n++;
        return n;
    }
}
