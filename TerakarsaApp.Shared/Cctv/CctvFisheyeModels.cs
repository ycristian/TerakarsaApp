using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TerakarsaApp.Shared.Cctv;

// Prompt 102: kamera 360 (fisheye, pasang plafon) ditampilkan 5 arah lurus ("Quintile": 2 atas + 3 bawah).
// Kolom cctv.cameras.lens_type (NORMAL | FISHEYE) + fisheye_json (pengaturan, NULL = bawaan).
//
// Definisi SATU arah pandang (dipakai bersama pelurusan browser -- wwwroot/js/cctvFisheye.js -- dan
// mosaik TV -- filter ffmpeg v360 di CctvFisheyeFilter):
//   pan  = derajat keliling 0..360. 0 = arah kanan gambar bulat, bertambah searah jarum jam di layar.
//   tilt = derajat dari tegak lurus ke bawah: 0 = lurus ke lantai, 90 = mendatar.
//   fov  = lebar sudut pandang mendatar potongan (derajat).
// Lensa: equidistant (jarak dari pusat lingkaran sebanding sudut dari sumbu lensa).
//   cx, cy = pusat lingkaran (pecahan lebar / tinggi bingkai), r = jari-jari (pecahan LEBAR bingkai),
//   fov = sudut lensa penuh (derajat) di tepi lingkaran.

public static class CctvLensType
{
    public const string Normal = "NORMAL";
    public const string Fisheye = "FISHEYE";

    public static bool IsFisheye(string? lensType) =>
        string.Equals(lensType, Fisheye, StringComparison.OrdinalIgnoreCase);
}

public class CctvFisheyeView
{
    [JsonPropertyName("pan")] public double Pan { get; set; }
    [JsonPropertyName("tilt")] public double Tilt { get; set; }
    [JsonPropertyName("fov")] public double Fov { get; set; }
}

public class CctvFisheyeConfig
{
    [JsonPropertyName("cx")] public double Cx { get; set; } = CctvFisheye.DefaultCx;
    [JsonPropertyName("cy")] public double Cy { get; set; } = CctvFisheye.DefaultCy;
    [JsonPropertyName("r")] public double R { get; set; } = CctvFisheye.DefaultR;
    [JsonPropertyName("fov")] public double Fov { get; set; } = CctvFisheye.DefaultLensFov;
    [JsonPropertyName("views")] public List<CctvFisheyeView> Views { get; set; } = new();
}

// Bawaan & aturan fisheye -- SATU-SATUNYA tempat nilai bawaan ditetapkan.
public static class CctvFisheye
{
    public const int ViewCount = 5;

    // lingkaran penuh di tengah bingkai, lensa 180 derajat
    public const double DefaultCx = 0.5;
    public const double DefaultCy = 0.5;
    public const double DefaultR = 0.5;
    public const double DefaultLensFov = 180;

    // lima arah: pan 0/72/144/216/288, tilt 45, fov 75
    public const double DefaultTilt = 45;
    public const double DefaultViewFov = 75;

    // batas (validasi API + seret / zoom di browser)
    public const double MinViewFov = 30;
    public const double MaxViewFov = 110;
    public const double MinTilt = 0;
    public const double MaxTilt = 90;
    public const double MinLensFov = 120;
    public const double MaxLensFov = 240;
    public const double MinR = 0.2;
    public const double MaxR = 0.5;

    // Tata letak Quintile: baris atas 2 potongan (+-55% tinggi), baris bawah 3 potongan.
    public const double TopRowFraction = 0.55;

    public static CctvFisheyeConfig Default() => new()
    {
        Cx = DefaultCx,
        Cy = DefaultCy,
        R = DefaultR,
        Fov = DefaultLensFov,
        Views = Enumerable.Range(0, ViewCount)
            .Select(i => new CctvFisheyeView { Pan = i * 360.0 / ViewCount, Tilt = DefaultTilt, Fov = DefaultViewFov })
            .ToList()
    };

    private static readonly JsonSerializerOptions Json = new()
    {
        NumberHandling = JsonNumberHandling.Strict,
        ReadCommentHandling = JsonCommentHandling.Disallow
    };

    // Pengaturan yang berlaku untuk satu kamera: null kalau bukan fisheye; bawaan kalau fisheye_json
    // kosong / rusak (data lama tidak boleh membuat kamera hitam).
    public static CctvFisheyeConfig? Effective(string? lensType, string? fisheyeJson)
    {
        if (!CctvLensType.IsFisheye(lensType)) return null;
        if (string.IsNullOrWhiteSpace(fisheyeJson)) return Default();
        return TryParse(fisheyeJson, out var cfg, out _) ? cfg : Default();
    }

    // JSON -> pengaturan tervalidasi & dinormalkan (pan 0..360). Gagal = pesan Indonesia.
    public static bool TryParse(string? json, out CctvFisheyeConfig? config, out string? error)
    {
        config = null;
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "Pengaturan fisheye kosong.";
            return false;
        }

        CctvFisheyeConfig? cfg;
        try
        {
            cfg = JsonSerializer.Deserialize<CctvFisheyeConfig>(json, Json);
        }
        catch (JsonException)
        {
            error = "Pengaturan fisheye bukan JSON yang valid.";
            return false;
        }

        if (cfg is null)
        {
            error = "Pengaturan fisheye bukan JSON yang valid.";
            return false;
        }

        error = Validate(cfg);
        if (error is not null) return false;

        config = Normalize(cfg);
        return true;
    }

    // null = valid. Angka di luar rentang wajar ditolak (bukan dipotong diam-diam).
    public static string? Validate(CctvFisheyeConfig? cfg)
    {
        if (cfg is null) return "Pengaturan fisheye kosong.";
        if (cfg.Views is null || cfg.Views.Count != ViewCount)
            return $"Pengaturan fisheye harus berisi tepat {ViewCount} arah.";

        if (!Finite(cfg.Cx, cfg.Cy, cfg.R, cfg.Fov))
            return "Pengaturan lensa fisheye berisi angka yang tidak valid.";
        if (cfg.R < MinR || cfg.R > MaxR)
            return $"Jari-jari lingkaran fisheye harus {Fmt(MinR)} sampai {Fmt(MaxR)} lebar gambar.";
        // lingkaran harus muat mendatar di bingkai (pusat boleh sedikit bergeser)
        if (cfg.Cx - cfg.R < -0.0001 || cfg.Cx + cfg.R > 1.0001)
            return "Lingkaran fisheye keluar dari bingkai (pusat mendatar / jari-jari).";
        if (cfg.Cy < 0.2 || cfg.Cy > 0.8)
            return "Pusat tegak lingkaran fisheye harus 0,2 sampai 0,8 tinggi gambar.";
        if (cfg.Fov < MinLensFov || cfg.Fov > MaxLensFov)
            return $"Sudut lensa fisheye harus {Fmt(MinLensFov)} sampai {Fmt(MaxLensFov)} derajat.";

        for (var i = 0; i < cfg.Views.Count; i++)
        {
            var v = cfg.Views[i];
            var no = i + 1;
            if (v is null || !Finite(v.Pan, v.Tilt, v.Fov))
                return $"Arah {no} berisi angka yang tidak valid.";
            if (v.Pan < -360 || v.Pan > 720)
                return $"Pan arah {no} harus 0 sampai 360 derajat.";
            if (v.Tilt < MinTilt || v.Tilt > MaxTilt)
                return $"Tilt arah {no} harus {Fmt(MinTilt)} sampai {Fmt(MaxTilt)} derajat.";
            if (v.Fov < MinViewFov || v.Fov > MaxViewFov)
                return $"Lebar pandang arah {no} harus {Fmt(MinViewFov)} sampai {Fmt(MaxViewFov)} derajat.";
        }

        return null;
    }

    // Salinan dengan pan dibawa ke 0..360 dan angka dibulatkan (0,1 derajat / 0,0001) -- JSON tersimpan rapi
    // dan perintah ffmpeg stabil (nama path mosaik = hash perintah).
    public static CctvFisheyeConfig Normalize(CctvFisheyeConfig cfg) => new()
    {
        Cx = Math.Round(cfg.Cx, 4),
        Cy = Math.Round(cfg.Cy, 4),
        R = Math.Round(cfg.R, 4),
        Fov = Math.Round(cfg.Fov, 1),
        Views = cfg.Views.Select(v => new CctvFisheyeView
        {
            Pan = Math.Round(((v.Pan % 360) + 360) % 360, 1) % 360,
            Tilt = Math.Round(v.Tilt, 1),
            Fov = Math.Round(v.Fov, 1)
        }).ToList()
    };

    public static string Serialize(CctvFisheyeConfig cfg) => JsonSerializer.Serialize(Normalize(cfg));

    // Sama dengan bawaan -> disimpan NULL (ikut bawaan bila bawaan kelak diubah).
    public static bool IsDefault(CctvFisheyeConfig cfg) => Serialize(cfg) == Serialize(Default());

    private static bool Finite(params double[] xs) => xs.All(double.IsFinite);

    private static string Fmt(double d) => d.ToString("0.##", CultureInfo.GetCultureInfo("id-ID"));
}

// Prompt 102: simpan "Atur 5 arah". FisheyeJson = isi fisheye_json (teks JSON, divalidasi API dengan
// CctvFisheye.TryParse -> pesan Indonesia). Kosong = kembalikan ke bawaan (fisheye_json NULL).
public class CctvFisheyeSaveRequest
{
    public string? FisheyeJson { get; set; }
}
