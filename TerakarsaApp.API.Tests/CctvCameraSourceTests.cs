using System.Text.Json.Nodes;
using TerakarsaApp.API.Services;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Tests;

// Prompt 101, uji terima 11: enkripsi kode kamera, pembentuk / pengurai / pembanding source RTSP,
// dan pemilih mtx_extra_json. Kredensial & kunci di bawah palsu (contoh), bukan milik kamera sungguhan.
public class CctvSecretProtectorTests
{
    private static readonly string Key = CctvSecretProtector.GenerateKey();

    [Fact]
    public void Enkripsi_dekripsi_bolak_balik()
    {
        var p = new CctvSecretProtector(Key);
        Assert.True(p.IsKeyValid);

        var data = p.Protect("ABCDEF");
        Assert.True(p.TryUnprotect(data, out var hasil));
        Assert.Equal("ABCDEF", hasil);
    }

    [Fact]
    public void Nonce_acak_ciphertext_selalu_beda()
    {
        var p = new CctvSecretProtector(Key);
        Assert.NotEqual(p.Protect("ABCDEF"), p.Protect("ABCDEF"));
    }

    [Fact]
    public void Karakter_khusus_dan_unicode_aman()
    {
        var p = new CctvSecretProtector(Key);
        const string kode = "p@ss:w/rd#%?é";
        Assert.True(p.TryUnprotect(p.Protect(kode), out var hasil));
        Assert.Equal(kode, hasil);
    }

    [Fact]
    public void Kunci_salah_gagal_dengan_rapi()
    {
        var data = new CctvSecretProtector(Key).Protect("ABCDEF");
        var lain = new CctvSecretProtector(CctvSecretProtector.GenerateKey());
        Assert.False(lain.TryUnprotect(data, out var hasil));
        Assert.Equal(string.Empty, hasil);
    }

    [Fact]
    public void Ciphertext_rusak_atau_terpotong_gagal_dengan_rapi()
    {
        var p = new CctvSecretProtector(Key);
        var data = p.Protect("ABCDEF");

        var rusak = (byte[])data.Clone();
        rusak[^1] ^= 0xFF;
        Assert.False(p.TryUnprotect(rusak, out _));
        Assert.False(p.TryUnprotect(data[..10], out _));
        Assert.False(p.TryUnprotect(Array.Empty<byte>(), out _));
        Assert.False(p.TryUnprotect(null, out _));
    }

    [Theory]
    [InlineData(null, "kosong")]
    [InlineData("", "kosong")]
    [InlineData("bukan-base64!!", "bukan base64")]
    [InlineData("AAECAw==", "panjang 4 byte, harus 32 byte")]
    public void Kunci_tidak_valid_tidak_melempar(string? key, string masalah)
    {
        var p = new CctvSecretProtector(key);
        Assert.False(p.IsKeyValid);
        Assert.Equal(masalah, CctvSecretProtector.KeyProblem(key));
        Assert.False(p.TryUnprotect(new byte[40], out _));
        Assert.Throws<InvalidOperationException>(() => p.Protect("x"));
    }

    [Fact]
    public void ToString_tidak_membocorkan_kunci()
    {
        Assert.DoesNotContain(Key, new CctvSecretProtector(Key).ToString());
    }
}

public class CctvRtspSourceTests
{
    private static CctvRtspSourceParts Parts(string secret = "KODE", string host = "192.168.8.78", int port = 554,
        int channel = 1, string quality = CctvRecordQuality.Sub, string user = "admin") =>
        new(user, secret, host, port, channel, quality);

    // ---------- pembentuk ----------

    [Fact]
    public void Build_sub_dan_main()
    {
        Assert.Equal("rtsp://admin:KODE@192.168.8.78:554/Streaming/Channels/102/", CctvRtspSource.Build(Parts()));
        Assert.Equal("rtsp://admin:KODE@192.168.8.78:554/Streaming/Channels/101/",
            CctvRtspSource.Build(Parts(quality: CctvRecordQuality.Main)));
    }

    [Fact]
    public void Build_channel_dua_digit()
    {
        Assert.Equal("rtsp://admin:KODE@192.168.10.107:554/Streaming/Channels/1202/",
            CctvRtspSource.Build(Parts(host: "192.168.10.107", channel: 12)));
    }

    [Fact]
    public void Build_kode_berkarakter_khusus_di_url_encode_dan_bisa_diurai_lagi()
    {
        var p = Parts(secret: "a@b:c/d#e%f?g h", user: "us er");
        var src = CctvRtspSource.Build(p)!;
        Assert.StartsWith("rtsp://us%20er:a%40b%3Ac%2Fd%23e%25f%3Fg%20h@192.168.8.78:554/", src);

        Assert.True(CctvRtspSource.TryParse(src, out var balik));
        Assert.Equal(p, balik);
    }

    [Fact]
    public void Build_user_kosong_jadi_admin()
    {
        Assert.StartsWith("rtsp://admin:KODE@", CctvRtspSource.Build(Parts(user: "")));
    }

    [Theory]
    [InlineData("192.168.8.78/x")]
    [InlineData("a@b")]
    [InlineData("")]
    [InlineData("fe80::1")]
    public void Build_host_tidak_valid_null(string host)
    {
        Assert.Null(CctvRtspSource.Build(Parts(host: host)));
    }

    [Fact]
    public void Build_kode_kosong_null()
    {
        Assert.Null(CctvRtspSource.Build(Parts(secret: "")));
    }

    // ---------- pengurai ----------

    [Fact]
    public void Parse_tanpa_port_pakai_554_dan_tanpa_slash_penutup()
    {
        Assert.True(CctvRtspSource.TryParse("rtsp://admin:KODE@192.168.8.78/Streaming/Channels/101", out var p));
        Assert.Equal(Parts(quality: CctvRecordQuality.Main), p);
    }

    [Fact]
    public void Parse_kode_dengan_at_mentah_ambil_at_terakhir()
    {
        Assert.True(CctvRtspSource.TryParse("rtsp://admin:ab@cd@192.168.8.78:554/Streaming/Channels/102/", out var p));
        Assert.Equal("ab@cd", p!.Secret);
        Assert.Equal("192.168.8.78", p.Host);
    }

    [Theory]
    [InlineData("rtsp://192.168.8.78:554/Streaming/Channels/102/")]              // tanpa kredensial
    [InlineData("rtsp://admin@192.168.8.78:554/Streaming/Channels/102/")]        // tanpa kode
    [InlineData("rtsp://admin:KODE@192.168.8.78:554/Streaming/Channels/103/")]   // aliran 03
    [InlineData("rtsp://admin:KODE@192.168.8.78:554/Streaming/Channels/02/")]    // tanpa channel
    [InlineData("rtsp://admin:KODE@192.168.8.78:554/Streaming/Channels/102/?x=1")]
    [InlineData("rtsp://admin:KODE@192.168.8.78:554/h264/ch1/main")]
    [InlineData("rtsp://admin:KODE@192.168.8.78:99999/Streaming/Channels/102/")]
    [InlineData("")]
    [InlineData(null)]
    public void Parse_pola_tidak_didukung(string? source)
    {
        Assert.False(CctvRtspSource.TryParse(source, out _));
    }

    // ---------- pembanding per komponen ----------

    [Fact]
    public void Sama_walau_beda_garis_miring_penutup_port_eksplisit_dan_huruf_besar()
    {
        var desired = Parts();
        Assert.True(CctvRtspSource.SameAsSource("rtsp://admin:KODE@192.168.8.78:554/Streaming/Channels/102/", desired));
        Assert.True(CctvRtspSource.SameAsSource("rtsp://admin:KODE@192.168.8.78:554/Streaming/Channels/102", desired));
        Assert.True(CctvRtspSource.SameAsSource("rtsp://admin:KODE@192.168.8.78/streaming/channels/102", desired));
        // channel ditulis dengan nol di depan
        Assert.True(CctvRtspSource.SameAsSource("rtsp://admin:KODE@192.168.8.78:554/Streaming/Channels/0102/", desired));
    }

    [Fact]
    public void Sama_kalau_kode_ditulis_mentah_vs_ter_encode()
    {
        var desired = Parts(secret: "a#b");
        Assert.True(CctvRtspSource.SameAsSource("rtsp://admin:a%23b@192.168.8.78:554/Streaming/Channels/102/", desired));
    }

    [Theory]
    [InlineData("rtsp://admin:KODE@192.168.10.107:554/Streaming/Channels/102/")]   // IP beda
    [InlineData("rtsp://admin:LAIN@192.168.8.78:554/Streaming/Channels/102/")]     // kode beda
    [InlineData("rtsp://admin:KODE@192.168.8.78:554/Streaming/Channels/101/")]     // kualitas beda
    [InlineData("rtsp://admin:KODE@192.168.8.78:8554/Streaming/Channels/102/")]    // port beda
    [InlineData("rtsp://admin:KODE@192.168.8.78:554/Streaming/Channels/202/")]     // channel beda
    [InlineData("rtsp://root:KODE@192.168.8.78:554/Streaming/Channels/102/")]      // user beda
    [InlineData("rtsp://admin:kode@192.168.8.78:554/Streaming/Channels/102/")]     // kode beda huruf
    [InlineData("rtsp://admin:KODE@192.168.8.78:554/h264/ch1/sub")]                // pola lain = beda
    public void Beda_kalau_salah_satu_komponen_beda(string current)
    {
        Assert.False(CctvRtspSource.SameAsSource(current, Parts()));
    }

    [Fact]
    public void ToString_parts_tidak_membocorkan_user_dan_kode()
    {
        var s = Parts(secret: "RAHASIA", user: "pengguna").ToString();
        Assert.DoesNotContain("RAHASIA", s);
        Assert.DoesNotContain("pengguna", s);
        Assert.Contains("192.168.8.78", s);
    }

    // ---------- mtx_extra_json ----------

    private static JsonObject Obj(string json) => (JsonObject)JsonNode.Parse(json)!;

    [Fact]
    public void Extra_buang_name_dan_source_ambil_yang_beda_dari_default()
    {
        var defaults = Obj("""{"name":"","source":"publisher","record":true,"runOnReady":"","rtspTransport":"automatic","sourceOnDemand":false}""");
        var path = Obj("""{"name":"cam8_85","source":"rtsp://admin:KODE@192.168.8.85/Streaming/Channels/102/","record":true,"runOnReady":"ffmpeg -i rtsp://localhost:8554/cam8_85 ... cam8_85_h264","rtspTransport":"tcp","sourceOnDemand":false}""");

        var extra = CctvRtspSource.SelectExtraJson(path, defaults);
        Assert.NotNull(extra);
        var o = Obj(extra!);
        Assert.Equal(2, o.Count);
        Assert.Equal("tcp", (string?)o["rtspTransport"]);
        Assert.StartsWith("ffmpeg", (string?)o["runOnReady"]);
        Assert.False(o.ContainsKey("name"));
        Assert.False(o.ContainsKey("source"));
        Assert.DoesNotContain("KODE", extra);
    }

    [Fact]
    public void Extra_sama_semua_dengan_default_null()
    {
        var defaults = Obj("""{"name":"","source":"publisher","record":true,"recordSegmentDuration":"1h","runOnInit":[]}""");
        var path = Obj("""{"name":"cam8_70","source":"rtsp://admin:KODE@192.168.8.70/Streaming/Channels/102/","record":true,"recordSegmentDuration":"1h","runOnInit":[]}""");
        Assert.Null(CctvRtspSource.SelectExtraJson(path, defaults));
    }

    [Fact]
    public void Extra_field_tidak_ada_di_default_ikut_disimpan_dan_bandingan_dalam()
    {
        var defaults = Obj("""{"record":true,"nested":{"a":1,"b":[1,2]}}""");
        var path = Obj("""{"record":true,"nested":{"a":1,"b":[1,3]},"baru":"x"}""");
        var o = Obj(CctvRtspSource.SelectExtraJson(path, defaults)!);
        Assert.True(o.ContainsKey("nested"));
        Assert.True(o.ContainsKey("baru"));
        Assert.False(o.ContainsKey("record"));
    }

    [Fact]
    public void Body_add_gabung_extra_dan_source_baru()
    {
        var body = CctvRtspSource.BuildAddBody("""{"runOnReady":"ffmpeg","source":"lama","name":"x"}""", "rtsp://baru");
        Assert.Equal("rtsp://baru", (string?)body["source"]);
        Assert.Equal("ffmpeg", (string?)body["runOnReady"]);
        Assert.False(body.ContainsKey("name"));

        var tanpaExtra = CctvRtspSource.BuildAddBody(null, "rtsp://baru");
        Assert.Single(tanpaExtra);

        var rusak = CctvRtspSource.BuildAddBody("{bukan json", "rtsp://baru");
        Assert.Single(rusak);
    }
}

public class CctvSaveRequestTests
{
    [Fact]
    public void ToString_request_tidak_membocorkan_kode()
    {
        var r = new CctvCameraSaveRequest { Name = "Kamera", RtspUser = "admin", RtspSecret = "RAHASIA" };
        Assert.DoesNotContain("RAHASIA", r.ToString());
        Assert.True(r.HasCredential);
        Assert.False(new CctvCameraSaveRequest { Name = "Kamera" }.HasCredential);
    }
}
