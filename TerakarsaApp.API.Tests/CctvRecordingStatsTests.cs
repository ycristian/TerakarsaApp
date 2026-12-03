using TerakarsaApp.API.Services;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Tests;

// Prompt 103 Tambahan A, uji terima 18: pembanding durasi masa simpan, waktu dari nama file segmen,
// dan penghitung statistik folder (folder kosong, nama file tidak dikenal). Folder uji di %TEMP%.
public class CctvRetentionTests
{
    [Theory]
    [InlineData("30d", "720h")]
    [InlineData("720h", "720h0m0s")]
    [InlineData("30d", "720h0m0s")]
    [InlineData("18h0m0s", "18h")]
    [InlineData("7d", "168h")]
    public void Durasi_sama(string a, string b)
    {
        Assert.True(CctvRecordPath.SameDuration(a, b));
        Assert.True(CctvRecordPath.SameDuration(b, a));
    }

    [Theory]
    [InlineData("30d", "29d")]
    [InlineData("18h0m0s", "7d")]
    [InlineData("720h", null)]
    public void Durasi_beda(string a, string? b)
    {
        Assert.False(CctvRecordPath.SameDuration(a, b));
    }

    [Fact]
    public void Nilai_masa_simpan_format_go()
    {
        Assert.Equal("168h", CctvRecordPath.RetentionValue(7));
        Assert.Equal(TimeSpan.FromDays(7), CctvRecordPath.ParseDuration(CctvRecordPath.RetentionValue(7)));
    }

    [Fact]
    public void Masa_simpan_berlaku_dan_teks()
    {
        Assert.Equal(168, CctvRetention.EffectiveHours(7, 18));
        Assert.Equal(18, CctvRetention.EffectiveHours(null, 18));
        Assert.Equal(18, CctvRetention.EffectiveHours(0, 18));
        Assert.Null(CctvRetention.EffectiveHours(null, null));
        Assert.Equal("18 jam", CctvRetention.Text(18));
        Assert.Equal("7 hari", CctvRetention.Text(168));
        Assert.Equal("1 hari 12 jam", CctvRetention.Text(36));
    }

    [Fact]
    public void Rata_rata_per_hari_butuh_minimal_satu_jam()
    {
        var t0 = new DateTime(2026, 12, 1, 0, 0, 0);
        var s = new CctvRecordingStatsDto { TotalBytes = 10L * 1024 * 1024 * 1024, OldestAt = t0, NewestAt = t0.AddDays(2) };
        Assert.Equal(5.0 * 1024 * 1024 * 1024, s.AvgBytesPerDay!.Value, 3);

        var pendek = new CctvRecordingStatsDto { TotalBytes = 100, OldestAt = t0, NewestAt = t0.AddMinutes(30) };
        Assert.Null(pendek.AvgBytesPerDay);
    }
}

public class CctvSegmentTimeTests
{
    private const string Pola = "%Y-%m-%d_%H-%M-%S-%f";

    [Fact]
    public void Waktu_dari_nama_file_bawaan()
    {
        Assert.True(CctvRecordPath.TryParseSegmentTime("2026-12-01_15-57-46-763604.mp4", Pola, out var t));
        Assert.Equal(new DateTime(2026, 12, 1, 15, 57, 46).AddTicks(7636040), t);
    }

    [Fact]
    public void Pola_bersubfolder()
    {
        Assert.True(CctvRecordPath.TryParseSegmentTime(@"2026\12\01\08-10-00-000000.mp4", @"%Y\%m\%d\%H-%M-%S-%f", out var t));
        Assert.Equal(new DateTime(2026, 12, 1, 8, 10, 0), t);
        Assert.True(CctvRecordPath.TryParseSegmentTime("2026/12/01/08-10-00-000000.mp4", @"%Y\%m\%d\%H-%M-%S-%f", out _));
    }

    [Fact]
    public void Pola_unix_dan_zona()
    {
        Assert.True(CctvRecordPath.TryParseSegmentTime("1796112000.ts", "%s", out var t));
        Assert.Equal(new DateTime(2026, 12, 1, 15, 0, 0), t);   // 08:00 UTC = 15:00 WIB

        Assert.True(CctvRecordPath.TryParseSegmentTime("2026-12-01_08-00-00+0000.mp4", "%Y-%m-%d_%H-%M-%S%z", out var z));
        Assert.Equal(new DateTime(2026, 12, 1, 15, 0, 0), z);
    }

    [Theory]
    [InlineData("catatan.txt")]
    [InlineData("2026-13-01_15-57-46-763604.mp4")]   // bulan 13
    [InlineData("rekaman.mp4")]
    public void Nama_tidak_cocok_false(string nama)
    {
        Assert.False(CctvRecordPath.TryParseSegmentTime(nama, Pola, out _));
    }
}

public class CctvFolderScanTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"cctv-stat-uji-{Guid.NewGuid():N}");

    public CctvFolderScanTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string Tulis(string rel, int bytes)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[bytes]);
        return p;
    }

    [Fact]
    public void Folder_tidak_ada()
    {
        var s = CctvArchiveFolders.Scan(Path.Combine(_root, "tidak-ada"), "%Y-%m-%d_%H-%M-%S-%f", CancellationToken.None);
        Assert.False(s.Exists);
        Assert.Equal(0, s.Files);
    }

    [Fact]
    public void Folder_kosong()
    {
        Directory.CreateDirectory(Path.Combine(_root, "kosong"));
        var s = CctvArchiveFolders.Scan(Path.Combine(_root, "kosong"), "%Y-%m-%d_%H-%M-%S-%f", CancellationToken.None);
        Assert.True(s.Exists);
        Assert.Equal(0, s.Bytes);
        Assert.Null(s.Oldest);
    }

    [Fact]
    public void Jumlah_ukuran_dan_waktu_dari_nama_file()
    {
        Tulis(@"cam\2026-11-28_08-00-00-000000.mp4", 1000);
        Tulis(@"cam\2026-11-30_08-00-00-000000.mp4", 2000);
        var aneh = Tulis(@"cam\catatan.txt", 50);                   // nama tidak dikenal -> waktu file
        File.SetLastWriteTime(aneh, new DateTime(2026, 11, 29, 12, 0, 0));
        var sub = Tulis(@"cam\sub\x.bin", 500);                   // subfolder ikut dihitung; nama tidak cocok pola
        File.SetLastWriteTime(sub, new DateTime(2026, 11, 30, 9, 0, 0));
        foreach (var f in Directory.GetFiles(Path.Combine(_root, "cam"), "*.mp4"))
            File.SetLastWriteTime(f, new DateTime(2026, 11, 30, 8, 10, 0));

        var s = CctvArchiveFolders.Scan(Path.Combine(_root, "cam"), "%Y-%m-%d_%H-%M-%S-%f", CancellationToken.None);
        Assert.True(s.Exists);
        Assert.Equal(4, s.Files);
        Assert.Equal(3550, s.Bytes);
        Assert.Equal(new DateTime(2026, 11, 28, 8, 0, 0), s.Oldest);    // dari nama file
        Assert.Equal(new DateTime(2026, 11, 30, 9, 0, 0), s.Newest);    // waktu tulis terakhir paling baru
        Assert.Null(s.Error);
    }

    [Fact]
    public void Dibatalkan_melempar()
    {
        Tulis(@"c2\2026-11-28_08-00-00-000000.mp4", 10);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            CctvArchiveFolders.Scan(Path.Combine(_root, "c2"), "%Y-%m-%d_%H-%M-%S-%f", cts.Token));
    }
}
