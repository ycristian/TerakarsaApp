using TerakarsaApp.API.Services;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Tests;

// Prompt 103, uji terima 12: pembentuk & pembanding recordPath, validasi folder lokasi, pemilih path
// playback (kamera vs arsip), durasi MediaMTX, pembaca JSON kesehatan disk, dan folder arsip.
public class CctvRecordPathTests
{
    private const string Bawaan = @"D:\rekaman\%path\%Y-%m-%d_%H-%M-%S-%f";

    [Fact]
    public void Build_memakai_pola_nama_file_bawaan()
    {
        Assert.Equal(@"G:\rekaman\%path\%Y-%m-%d_%H-%M-%S-%f", CctvRecordPath.Build(@"G:\rekaman", Bawaan));
        Assert.Equal(@"E:\cctv\data\%path\%Y-%m-%d_%H-%M-%S-%f", CctvRecordPath.Build(@"E:\cctv\data", Bawaan));
    }

    [Fact]
    public void Build_pola_bawaan_garis_miring_dan_subfolder()
    {
        Assert.Equal(@"G:\rekaman\%path\%Y\%m\%d\%H-%M-%S-%f",
            CctvRecordPath.Build(@"G:\rekaman", "D:/rekaman/%path/%Y/%m/%d/%H-%M-%S-%f"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"D:\rekaman\%Y-%m-%d_%H-%M-%S-%f")]             // tanpa %path
    [InlineData(@"D:\rekaman\%path")]                            // tanpa pola file
    [InlineData(@"D:\rekaman\cam_%path\%f")]                     // %path bukan satu folder utuh
    [InlineData(@"D:\%path\a\%path\%f")]                         // %path dua kali
    [InlineData(@"rekaman\%path\%f")]                            // root relatif
    public void Build_pola_bawaan_tidak_didukung_null(string? bawaan)
    {
        Assert.Null(CctvRecordPath.Build(@"G:\rekaman", bawaan));
    }

    [Fact]
    public void Same_abaikan_huruf_dan_garis_miring()
    {
        Assert.True(CctvRecordPath.Same(@"G:\Rekaman\%path\%f", "g:/rekaman/%path/%f"));
        Assert.True(CctvRecordPath.Same(@" G:\rekaman\%path\%f ", @"G:\rekaman\%path\%f"));
        Assert.False(CctvRecordPath.Same(@"G:\rekaman\%path\%f", @"E:\rekaman\%path\%f"));
        Assert.False(CctvRecordPath.Same(@"G:\rekaman\%path\%f", null));
    }

    [Theory]
    [InlineData(@"G:\rekaman", @"G:\rekaman")]
    [InlineData(@"g:/rekaman/cctv", @"G:\rekaman\cctv")]
    [InlineData(@"  E:\Backup 1\rekaman  ", @"E:\Backup 1\rekaman")]
    public void Root_valid(string input, string expected)
    {
        Assert.True(CctvRecordPath.TryNormalizeRoot(input, out var hasil, out var err), err);
        Assert.Equal(expected, hasil);
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"G:\")]                  // akar drive saja
    [InlineData("G:")]
    [InlineData(@"G:\rekaman\")]          // garis miring penutup
    [InlineData(@"G:\rek%path")]          // tanda %
    [InlineData(@"rekaman")]              // relatif
    [InlineData(@"\\TKA001\share\rek")]   // UNC
    [InlineData(@"G:\a\\b")]              // ganda
    [InlineData(@"G:\a\..\b")]
    [InlineData(@"G:\a\.")]
    [InlineData(@"G:\re*kam")]
    [InlineData(@"G:\a:b")]
    public void Root_tidak_valid(string input)
    {
        Assert.False(CctvRecordPath.TryNormalizeRoot(input, out _, out var err));
        Assert.False(string.IsNullOrWhiteSpace(err));
    }

    [Fact]
    public void Folder_dan_root_dari_pola()
    {
        Assert.Equal(@"D:\rekaman\cam8_83", CctvRecordPath.FolderFor(Bawaan, "cam8_83"));
        Assert.Equal(@"D:\rekaman", CctvRecordPath.RootOf(Bawaan));
        Assert.Null(CctvRecordPath.RootOf(@"D:\rekaman\%f"));
    }

    [Fact]
    public void Nama_path_arsip()
    {
        Assert.Equal("cam8_83_arsip2", CctvRecordPath.ArchiveName("cam8_83", 2));
        Assert.True(CctvRecordPath.IsArchivePath("cam8_83_arsip12"));
        Assert.False(CctvRecordPath.IsArchivePath("cam8_83"));
        Assert.False(CctvRecordPath.IsArchivePath("cam8_83_h264"));
        Assert.False(CctvRecordPath.IsArchivePath("arsip_cam"));
    }

    [Theory]
    [InlineData("1d", 86400)]
    [InlineData("24h0m0s", 86400)]
    [InlineData("720h", 2592000)]
    [InlineData("1d12h", 129600)]
    [InlineData("30s", 30)]
    [InlineData("1h30m", 5400)]
    [InlineData("0s", 0)]
    [InlineData("0", 0)]
    public void Durasi_mediamtx(string s, double detik)
    {
        Assert.Equal(TimeSpan.FromSeconds(detik), CctvRecordPath.ParseDuration(s));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("10x")]
    [InlineData("1d abc")]
    public void Durasi_tidak_terbaca_null(string? s)
    {
        Assert.Null(CctvRecordPath.ParseDuration(s));
    }

    [Fact]
    public void Kedaluwarsa_pindah_tambah_masa_simpan_tambah_satu_hari()
    {
        var pindah = new DateTime(2026, 12, 1, 10, 0, 0);
        Assert.Equal(pindah.AddDays(31), CctvRecordPath.ExpiresAt(pindah, "720h0m0s"));
        Assert.Null(CctvRecordPath.ExpiresAt(pindah, "0s"));     // tidak pernah dihapus
        Assert.Null(CctvRecordPath.ExpiresAt(pindah, null));
    }

    // ---------- pemilih path playback ----------

    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 0, 0, TimeSpan.FromHours(7));

    private static (string, IReadOnlyList<(DateTimeOffset, DateTimeOffset)>) C(string path, params (int Dari, int Sampai)[] menit) =>
        (path, menit.Select(m => (T0.AddMinutes(m.Dari), T0.AddMinutes(m.Sampai))).ToList());

    [Fact]
    public void Pilih_path_yang_memuat_waktu_mulai()
    {
        var kandidat = new[] { C("cam", (60, 120)), C("cam_arsip1", (0, 59)) };
        Assert.Equal("cam_arsip1", CctvRecordPath.ChoosePath(T0.AddMinutes(10), kandidat));
        Assert.Equal("cam", CctvRecordPath.ChoosePath(T0.AddMinutes(90), kandidat));
    }

    [Fact]
    public void Pilih_path_kamera_dulu_kalau_dua_duanya_memuat()
    {
        var kandidat = new[] { C("cam", (0, 30)), C("cam_arsip1", (0, 30)) };
        Assert.Equal("cam", CctvRecordPath.ChoosePath(T0.AddMinutes(5), kandidat));
    }

    [Fact]
    public void Mulai_di_celah_pilih_rekaman_berikutnya()
    {
        var kandidat = new[] { C("cam", (70, 120)), C("cam_arsip1", (0, 50)), C("cam_arsip2", (55, 65)) };
        Assert.Equal("cam_arsip2", CctvRecordPath.ChoosePath(T0.AddMinutes(52), kandidat));
    }

    [Fact]
    public void Tanpa_rekaman_kembali_ke_path_kamera()
    {
        var kandidat = new[] { C("cam"), C("cam_arsip1", (0, 10)) };
        Assert.Equal("cam", CctvRecordPath.ChoosePath(T0.AddMinutes(30), kandidat));
    }
}

public class CctvDiskHealthTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.FromHours(7));

    private const string Contoh = """
        { "generatedAt": "2026-12-01T14:50:00.000+07:00", "computer": "TKA001",
          "disks": [
            { "number": 0, "model": "SSD Sistem", "serialLast4": "AB12", "mediaType": "SSD", "busType": "RAID",
              "sizeBytes": 104857600000, "healthStatus": "Healthy", "operationalStatus": "OK",
              "temperatureC": null, "powerOnHours": null, "readErrors": null, "writeErrors": null, "driveLetters": ["C","D"] },
            { "number": 1, "model": "HDD 3TB", "mediaType": "HDD", "busType": "SATA", "sizeBytes": 3000592982016,
              "healthStatus": "Healthy", "operationalStatus": ["OK"], "temperatureC": 36, "powerOnHours": 1200,
              "readErrors": 0, "writeErrors": 0, "driveLetters": "G" },
            { "number": 2, "model": "HDD 1TB", "healthStatus": "Healthy", "temperatureC": 52, "powerOnHours": "800",
              "readErrors": 0, "writeErrors": 0, "driveLetters": ["E:"] }
          ] }
        """;

    [Fact]
    public void Parse_contoh_dan_klasifikasi()
    {
        var s = CctvDiskHealth.Parse(Contoh, Now);
        Assert.Equal(CctvDiskHealthFileState.Ada, s.State);
        Assert.Equal(3, s.Disks.Count);

        Assert.Equal(CctvDiskHealthStatus.TidakTerbaca, s.Disks[0].Status);      // RAID / tanpa counter
        Assert.Equal(new[] { "C", "D" }, s.Disks[0].DriveLetters);

        Assert.Equal(CctvDiskHealthStatus.Sehat, s.Disks[1].Status);
        Assert.Equal("OK", s.Disks[1].OperationalStatus);
        Assert.Equal(new[] { "G" }, s.Disks[1].DriveLetters);

        Assert.Equal(CctvDiskHealthStatus.PerluDicek, s.Disks[2].Status);        // suhu >= 50
        Assert.Equal(800, s.Disks[2].PowerOnHours);
        Assert.Equal(new[] { "E" }, s.Disks[2].DriveLetters);
    }

    [Theory]
    [InlineData("Unhealthy", 30, 0, CctvDiskHealthStatus.Bermasalah)]
    [InlineData("Warning", 30, 0, CctvDiskHealthStatus.PerluDicek)]
    [InlineData("Healthy", 30, 3, CctvDiskHealthStatus.PerluDicek)]
    [InlineData("Healthy", 49, 0, CctvDiskHealthStatus.Sehat)]
    [InlineData("Healthy", 50, 0, CctvDiskHealthStatus.PerluDicek)]
    [InlineData("Unknown", 30, 0, CctvDiskHealthStatus.TidakTerbaca)]
    public void Klasifikasi(string health, int suhu, long errBaca, string harapan)
    {
        var d = new CctvDiskDto { HealthStatus = health, TemperatureC = suhu, PowerOnHours = 10, ReadErrors = errBaca, WriteErrors = 0 };
        Assert.Equal(harapan, CctvDiskHealth.Classify(d));
    }

    [Fact]
    public void Data_lebih_tua_dari_satu_jam_lama()
    {
        var s = CctvDiskHealth.Parse(Contoh, Now.AddHours(2));
        Assert.Equal(CctvDiskHealthFileState.Lama, s.State);
        Assert.Equal(3, s.Disks.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bukan json")]
    [InlineData("{\"disks\": 5}")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"generatedAt\": \"x\", \"disks\": [")]
    public void Json_rusak_atau_kosong_tidak_melempar(string? json)
    {
        var s = CctvDiskHealth.Parse(json, Now);
        Assert.Equal(CctvDiskHealthFileState.Rusak, s.State);
        Assert.Empty(s.Disks);
    }

    [Fact]
    public void Tanpa_generatedAt_dan_waktu_file_dianggap_lama()
    {
        var s = CctvDiskHealth.Parse("{\"disks\": []}", Now);
        Assert.Equal(CctvDiskHealthFileState.Lama, s.State);
    }

    [Fact]
    public void Bom_di_depan_tetap_terbaca()
    {
        var s = CctvDiskHealth.Parse("\uFEFF" + Contoh, Now);
        Assert.Equal(CctvDiskHealthFileState.Ada, s.State);
    }

    [Fact]
    public void File_tidak_ada_kosong_rusak_tidak_melempar()
    {
        Assert.Equal(CctvDiskHealthFileState.BelumAda, CctvDiskHealth.ReadFile(null, Now).State);
        Assert.Equal(CctvDiskHealthFileState.BelumAda,
            CctvDiskHealth.ReadFile(Path.Combine(Path.GetTempPath(), $"tidak-ada-{Guid.NewGuid():N}.json"), Now).State);

        var f = Path.Combine(Path.GetTempPath(), $"disk-health-uji-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(f, "");
            Assert.Equal(CctvDiskHealthFileState.Rusak, CctvDiskHealth.ReadFile(f, Now).State);
            File.WriteAllText(f, "{rusak");
            Assert.Equal(CctvDiskHealthFileState.Rusak, CctvDiskHealth.ReadFile(f, Now).State);
            File.WriteAllText(f, Contoh);
            Assert.Equal(CctvDiskHealthFileState.Ada, CctvDiskHealth.ReadFile(f, Now).State);
        }
        finally
        {
            File.Delete(f);
        }
    }
}

// Folder arsip: hapus HANYA kalau kosong, ganti nama tidak menimpa. Folder uji di %TEMP%.
public class CctvArchiveFoldersTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"cctv-arsip-uji-{Guid.NewGuid():N}");

    public CctvArchiveFoldersTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void Folder_berisi_file_tidak_dihapus()
    {
        var dir = Path.Combine(_root, "cam_arsip1", "2026-12");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "seg.mp4");
        File.WriteAllText(file, "x");

        Assert.NotNull(CctvArchiveFolders.TryDeleteEmptyTree(Path.Combine(_root, "cam_arsip1")));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Folder_kosong_bertingkat_dihapus()
    {
        Directory.CreateDirectory(Path.Combine(_root, "cam_arsip1", "a", "b"));
        Assert.Null(CctvArchiveFolders.TryDeleteEmptyTree(Path.Combine(_root, "cam_arsip1")));
        Assert.False(Directory.Exists(Path.Combine(_root, "cam_arsip1")));
        Assert.Null(CctvArchiveFolders.TryDeleteEmptyTree(Path.Combine(_root, "cam_arsip1")));   // sudah tidak ada = beres
    }

    [Fact]
    public void Ganti_nama_tidak_menimpa_folder_yang_ada()
    {
        Directory.CreateDirectory(Path.Combine(_root, "cam"));
        Directory.CreateDirectory(Path.Combine(_root, "cam_arsip1"));
        Assert.NotNull(CctvArchiveFolders.TryRename(Path.Combine(_root, "cam"), Path.Combine(_root, "cam_arsip1")));
        Assert.True(Directory.Exists(Path.Combine(_root, "cam")));

        Assert.Null(CctvArchiveFolders.TryRename(Path.Combine(_root, "cam"), Path.Combine(_root, "cam_arsip2")));
        Assert.False(Directory.Exists(Path.Combine(_root, "cam")));
        Assert.True(Directory.Exists(Path.Combine(_root, "cam_arsip2")));
    }

    [Fact]
    public void Sisa_ruang_folder_tidak_ada_tidak_terjangkau()
    {
        Assert.False(CctvArchiveFolders.Space(Path.Combine(_root, "tidak-ada")).Reachable);
        var (ok, total, free) = CctvArchiveFolders.Space(_root);
        Assert.True(ok);
        Assert.True(total > 0 && free >= 0);
    }
}
