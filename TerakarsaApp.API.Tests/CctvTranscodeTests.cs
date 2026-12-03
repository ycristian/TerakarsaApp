using System.Text.Json.Nodes;
using TerakarsaApp.API.Services;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Tests;

// Prompt 105: perintah transcode, rencana PATCH, dan body add (runOnAvailable / runOnReady).
public class CctvTranscodeTests
{
    private const string Lama =
        "D:/mediamtx/ffmpeg.exe -rtsp_transport tcp -i rtsp://localhost:8554/cam8_87 -c:v libx264 -preset veryfast -tune zerolatency -g 15 -an -f rtsp -rtsp_transport tcp rtsp://localhost:8554/cam8_87_h264";

    private static readonly CctvOptions Opsi = new() { MosaicFfmpeg = "D:/mediamtx/ffmpeg.exe" };
    private static string Baru => CctvTranscode.Command(Opsi, "cam8_87");

    private static CctvMtxSourceResult Path(string? available, bool restart, string? ready = null, bool readyRestart = false) =>
        new(CctvMtxCallOutcome.Ok, "x")
        {
            RunOnAvailable = available,
            RunOnAvailableRestart = restart,
            RunOnReady = ready,
            HasRunOnReadyRestart = readyRestart
        };

    [Fact]
    public void Perintah_persis_prompt_dengan_log_fatal()
    {
        Assert.Equal(
            "D:/mediamtx/ffmpeg.exe -hide_banner -loglevel fatal -nostats"
            + " -rtsp_transport tcp -fflags +genpts+discardcorrupt -i rtsp://localhost:8554/cam8_87"
            + " -an -vf \"scale='min(1280,iw)':-2\""
            + " -c:v libx264 -preset ultrafast -tune zerolatency -profile:v main"
            + " -g 30 -bf 0 -b:v 1500k -maxrate 2000k -bufsize 2000k"
            + " -f rtsp -rtsp_transport tcp rtsp://localhost:8554/cam8_87_h264", Baru);
    }

    [Theory]
    [InlineData(1281, "min(1280,iw)")]   // selalu genap
    [InlineData(960, "min(960,iw)")]
    [InlineData(0, "min(320,iw)")]
    [InlineData(99999, "min(3840,iw)")]
    public void Lebar_maksimum_genap_dan_dibatasi(int lebar, string harap) =>
        Assert.Contains(harap, CctvTranscode.Command(new CctvOptions { TranscodeMaxWidth = lebar }, "cam8_87"));

    [Fact]
    public void Kenali_perintah_transcode_path_sendiri_saja()
    {
        Assert.True(CctvTranscode.IsTranscodeCommand(Lama, "cam8_87"));
        Assert.True(CctvTranscode.IsTranscodeCommand(Baru, "cam8_87"));
        Assert.False(CctvTranscode.IsTranscodeCommand(Baru, "cam8_8"));
        Assert.False(CctvTranscode.IsTranscodeCommand(Lama, "cam8_85"));
        Assert.False(CctvTranscode.IsTranscodeCommand("curl http://x/cam8_87", "cam8_87"));
        Assert.False(CctvTranscode.IsTranscodeCommand("", "cam8_87"));
        Assert.False(CctvTranscode.IsTranscodeCommand(null, "cam8_87"));
    }

    [Fact]
    public void Sudah_sesuai_tidak_patch()
    {
        Assert.Null(CctvTranscode.BuildPatch(Path(Baru, true), "cam8_87", Baru));
        Assert.Null(CctvTranscode.BuildPatch(Path(Baru, true, Baru, true), "cam8_87", Baru));
        Assert.Null(CctvTranscode.BuildPatch(Path("", false), "cam8_87", null));
        Assert.Null(CctvTranscode.BuildPatch(Path(null, false), "cam8_87", null));
        Assert.Null(CctvTranscode.BuildPatch(Path("", false, "", true), "cam8_87", null));
    }

    [Fact]
    public void Nyala_tanpa_runOnReady_hanya_runOnAvailable()
    {
        var p = CctvTranscode.BuildPatch(Path("", false), "cam8_87", Baru)!;
        Assert.Equal(2, p.Count);
        Assert.Equal(Baru, (string?)p["runOnAvailable"]);
        Assert.True((bool)p["runOnAvailableRestart"]!);
    }

    // runOnReady mengalahkan runOnAvailable di MediaMTX -> harus dikirim sama.
    [Fact]
    public void Nyala_dengan_runOnReady_lama_keduanya_diganti()
    {
        var p = CctvTranscode.BuildPatch(Path(Lama, true, Lama, true), "cam8_87", Baru)!;
        Assert.Equal(Baru, (string?)p["runOnAvailable"]);
        Assert.Equal(Baru, (string?)p["runOnReady"]);
        Assert.True((bool)p["runOnReadyRestart"]!);
    }

    [Fact]
    public void Restart_mati_dipasang_lagi() =>
        Assert.NotNull(CctvTranscode.BuildPatch(Path(Baru, false), "cam8_87", Baru));

    [Fact]
    public void Mati_melepas_perintah_transcode()
    {
        var p = CctvTranscode.BuildPatch(Path(Lama, true, Lama, true), "cam8_87", null)!;
        Assert.Equal("", (string?)p["runOnAvailable"]);
        Assert.Equal("", (string?)p["runOnReady"]);
        Assert.False((bool)p["runOnAvailableRestart"]!);
        Assert.False((bool)p["runOnReadyRestart"]!);
    }

    [Fact]
    public void Mati_tidak_menyentuh_perintah_lain() =>
        Assert.Null(CctvTranscode.BuildPatch(Path("D:/skrip/catat.exe", true), "cam8_87", null));

    private static JsonObject Obj(string json) => (JsonObject)JsonNode.Parse(json)!;

    [Fact]
    public void Body_add_perintah_lama_di_extra_json_diganti()
    {
        var body = Obj($$"""{"rtspTransport":"tcp","runOnAvailable":"{{Lama}}","runOnAvailableRestart":true,"runOnReady":"{{Lama}}","runOnReadyRestart":true}""");
        CctvTranscode.ApplyToAddBody(body, "cam8_87", Baru);
        Assert.Equal(3, body.Count);
        Assert.Equal("tcp", (string?)body["rtspTransport"]);
        Assert.Equal(Baru, (string?)body["runOnAvailable"]);
        Assert.True((bool)body["runOnAvailableRestart"]!);
    }

    [Fact]
    public void Body_add_transcode_mati_perintah_lama_dibuang_yang_lain_tetap()
    {
        var body = Obj($$"""{"runOnAvailable":"{{Lama}}","runOnAvailableRestart":true,"runOnReady":"{{Lama}}","runOnReadyRestart":true}""");
        CctvTranscode.ApplyToAddBody(body, "cam8_87", null);
        Assert.Empty(body);

        var lain = Obj("""{"runOnReady":"D:/skrip/catat.exe"}""");
        CctvTranscode.ApplyToAddBody(lain, "cam8_87", null);
        Assert.Single(lain);
    }

    [Theory]
    [InlineData("H265", true, "H.265")]
    [InlineData("HEVC", true, "H.265")]
    [InlineData("H264", false, "H.264")]
    [InlineData(null, false, "tidak diketahui")]
    public void Codec_video(string? codec, bool h265, string teks)
    {
        Assert.Equal(h265, CctvVideoCodec.IsH265(codec));
        Assert.Equal(teks, CctvVideoCodec.Text(codec));
    }
}
