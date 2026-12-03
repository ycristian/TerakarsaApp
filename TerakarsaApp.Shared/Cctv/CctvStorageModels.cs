namespace TerakarsaApp.Shared.Cctv;

// Prompt 103: lokasi rekaman per kamera (cctv.storages), arsip rekaman lama (cctv.camera_archives),
// sisa ruang & kesehatan disk. Halaman "Lokasi rekaman" dan semua perubahan lokasi hanya untuk module
// CCTV_KODE. Nama path arsip MediaMTX TIDAK PERNAH ada di DTO ini.

// Status kesehatan disk (dari file JSON tools/cctv/disk-health.ps1).
public static class CctvDiskHealthStatus
{
    public const string Sehat = "SEHAT";
    public const string PerluDicek = "PERLU_DICEK";     // Windows Warning, ada error baca/tulis, atau suhu >= 50 °C
    public const string Bermasalah = "BERMASALAH";      // Windows Unhealthy
    public const string TidakTerbaca = "TIDAK_TERBACA"; // disk di belakang RAID / datanya kosong

    public static string Text(string? s) => s switch
    {
        Sehat => "Sehat",
        PerluDicek => "Perlu dicek",
        Bermasalah => "Bermasalah",
        _ => "Tidak terbaca"
    };
}

// Keadaan file data kesehatan disk.
public static class CctvDiskHealthFileState
{
    public const string Ada = "ADA";
    public const string BelumAda = "BELUM_ADA";   // file tidak ada / Cctv:DiskHealthFile kosong
    public const string Lama = "LAMA";            // lebih tua dari 1 jam
    public const string Rusak = "RUSAK";          // tidak bisa dibaca / bukan JSON yang dikenal
}

// Status arsip rekaman lama (kolom cctv.camera_archives.status).
public static class CctvArchiveStatus
{
    public const string Menunggu = "MENUNGGU";
    public const string Aktif = "AKTIF";
    public const string Kedaluwarsa = "KEDALUWARSA";
    public const string Selesai = "SELESAI";
    public const string Batal = "BATAL";
    public const string TidakDidukung = "TIDAK_DIDUKUNG";

    public static string Text(string? s) => s switch
    {
        Menunggu => "Menunggu folder dilepas",
        Aktif => "Bisa diputar",
        Kedaluwarsa => "Masa simpan habis — folder masih berisi file",
        Selesai => "Selesai dibersihkan",
        Batal => "Batal",
        TidakDidukung => "Pola folder lama tidak didukung — tidak diarsip",
        _ => s ?? "—"
    };
}

public class CctvDiskDto
{
    public int? Number { get; set; }
    public string? Model { get; set; }
    public string? SerialLast4 { get; set; }
    public string? MediaType { get; set; }       // HDD | SSD | Unspecified
    public string? BusType { get; set; }
    public long? SizeBytes { get; set; }
    public string? HealthStatus { get; set; }    // apa adanya dari Windows: Healthy | Warning | Unhealthy | Unknown
    public string? OperationalStatus { get; set; }
    public int? TemperatureC { get; set; }
    public long? PowerOnHours { get; set; }
    public long? ReadErrors { get; set; }
    public long? WriteErrors { get; set; }
    public List<string> DriveLetters { get; set; } = new();
    public string Status { get; set; } = CctvDiskHealthStatus.TidakTerbaca;   // CctvDiskHealthStatus
}

public class CctvStorageDto
{
    public int StorageId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string RootPath { get; set; } = string.Empty;
    public string? Note { get; set; }
    public int SortOrder { get; set; }
    public int CameraCount { get; set; }
    public int ArchiveCount { get; set; }

    // Sisa ruang (dibaca API langsung dari drive tempat RootPath berada).
    public bool Reachable { get; set; }
    public long? TotalBytes { get; set; }
    public long? FreeBytes { get; set; }
    public long? UsedBytes => TotalBytes is long t && FreeBytes is long f ? t - f : null;
    public double? FreePercent => TotalBytes is long t && t > 0 && FreeBytes is long f ? 100.0 * f / t : null;

    // Disk fisik tempat drive lokasi ini (null = data kesehatan belum ada / drive tidak ditemukan di data).
    public CctvDiskDto? Disk { get; set; }

    // Tambahan A: ukuran rekaman dari statistik per jam (null = belum dihitung) dan perkiraan kebutuhan
    // = jumlah (rata-rata per hari x masa simpan) kamera di lokasi ini.
    public long? RecordedBytes { get; set; }       // folder kamera yang sekarang di lokasi ini
    public long? ArchiveBytes { get; set; }        // folder arsip yang asalnya lokasi ini
    public long? EstimateBytes { get; set; }
    public int EstimateMissing { get; set; }       // kamera di lokasi ini yang belum punya statistik cukup
}

public class CctvCameraArchiveDto
{
    public int ArchiveId { get; set; }
    public int CameraId { get; set; }
    public string CameraName { get; set; } = string.Empty;
    public string MtxPath { get; set; } = string.Empty;
    public string? FromStorageName { get; set; }   // null = bawaan server
    public string? ToStorageName { get; set; }
    public DateTime MovedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }        // null = tanpa kedaluwarsa
    public string Status { get; set; } = CctvArchiveStatus.Menunggu;
    public string? LastError { get; set; }
}

public class CctvStorageAlertDto
{
    public int? StorageId { get; set; }
    public string StorageName { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public bool Severe { get; set; }   // tidak terjangkau / Bermasalah
}

public class CctvStorageOverviewResponse
{
    public List<CctvStorageDto> Storages { get; set; } = new();
    public List<CctvCameraArchiveDto> Archives { get; set; } = new();
    public List<CctvDiskDto> OtherDisks { get; set; } = new();   // disk server yang bukan lokasi rekaman
    public string HealthFileState { get; set; } = CctvDiskHealthFileState.BelumAda;
    public DateTimeOffset? HealthGeneratedAt { get; set; }
    public List<CctvStorageAlertDto> Alerts { get; set; } = new();
    public bool PathSyncEnabled { get; set; } = true;   // false = API ini (dev) tidak menerapkan lokasi

    // Tambahan A: putaran hitung statistik terakhir (memori API) dan masa simpan bawaan server.
    public DateTime? StatsRunAt { get; set; }
    public double? StatsRunSeconds { get; set; }
    public int? StatsRunFiles { get; set; }
    public double? DefaultRetentionHours { get; set; }
}

public class CctvStorageOptionDto
{
    public int StorageId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string RootPath { get; set; } = string.Empty;
}

public class CctvStorageSaveRequest
{
    public string Name { get; set; } = string.Empty;
    public string RootPath { get; set; } = string.Empty;
    public string? Note { get; set; }
    public int? SortOrder { get; set; }
}

// "Pindahkan lokasi rekaman" banyak kamera sekaligus. StorageId 0 = bawaan server.
public class CctvCameraStorageMoveRequest
{
    public List<int> CameraIds { get; set; } = new();
    public int StorageId { get; set; }
}

public class CctvCameraStorageMoveResultDto
{
    public int Changed { get; set; }   // kamera yang lokasinya benar-benar berubah
}

// ==================== Prompt 103 Tambahan A: statistik rekaman & masa simpan per kamera ====================

// Statistik rekaman satu kamera (folder kamera + arsip), dihitung API sekali per jam. Hanya angka --
// tanpa folder / path, boleh dilihat semua pemilik module CCTV.
public class CctvRecordingStatsDto
{
    public long TotalBytes { get; set; }
    public int FileCount { get; set; }
    public long ArchiveBytes { get; set; }            // bagian dari TotalBytes yang ada di folder arsip
    public DateTime? OldestAt { get; set; }            // WIB
    public DateTime? NewestAt { get; set; }
    public DateTime ComputedAt { get; set; }
    public bool IsStale { get; set; }                  // folder tidak terjangkau di putaran terakhir

    // Rentang rekaman yang tersimpan (paling lama -> paling baru).
    public TimeSpan? StoredSpan => OldestAt is DateTime o && NewestAt is DateTime n && n > o ? n - o : null;

    // Rata-rata per hari. Null kalau rentang < 1 jam (belum cukup data).
    public double? AvgBytesPerDay => StoredSpan is TimeSpan s && s.TotalHours >= 1 ? TotalBytes / s.TotalDays : null;
}

// "Atur masa simpan" banyak kamera sekaligus. RetentionDays 0 = bawaan server, 1-365 = hari.
public class CctvCameraRetentionRequest
{
    public List<int> CameraIds { get; set; } = new();
    public int RetentionDays { get; set; }
}

public static class CctvRetention
{
    public const int MinDays = 1;
    public const int MaxDays = 365;

    // "30 hari", "18 jam", "1 hari 12 jam".
    public static string Text(double? hours)
    {
        if (hours is not double h || h <= 0) return "tidak dihapus";
        var totalJam = (long)Math.Round(h);
        var hari = totalJam / 24;
        var jam = totalJam % 24;
        if (hari == 0) return $"{jam} jam";
        return jam == 0 ? $"{hari} hari" : $"{hari} hari {jam} jam";
    }

    // Masa simpan yang berlaku (jam): nilai kamera, atau bawaan server.
    public static double? EffectiveHours(int? retentionDays, double? defaultHours) =>
        retentionDays is int d && d > 0 ? d * 24.0 : defaultHours;
}

// Teks tampilan statistik (Master Kamera, popup Ubah kamera, Lokasi rekaman). Format Indonesia.
public static class CctvStatsText
{
    private static readonly System.Globalization.CultureInfo Id = System.Globalization.CultureInfo.GetCultureInfo("id-ID");

    public static string Bytes(long? bytes)
    {
        if (bytes is not long b) return "—";
        string[] unit = { "B", "KB", "MB", "GB", "TB" };
        double v = b;
        var i = 0;
        while (v >= 1024 && i < unit.Length - 1) { v /= 1024; i++; }
        return $"{v.ToString(i >= 3 ? "0.#" : "0", Id)} {unit[i]}";
    }

    public static string MbPerDay(double? bytesPerDay) =>
        bytesPerDay is double b ? $"{(b / 1024 / 1024).ToString("N0", Id)} MB/hari" : "—";

    public static string Span(TimeSpan? span)
    {
        if (span is not TimeSpan s) return "—";
        var hari = (int)s.TotalDays;
        var jam = s.Hours;
        if (hari == 0) return $"{Math.Max(jam, 0)} jam";
        return jam == 0 ? $"{hari} hari" : $"{hari} hari {jam} jam";
    }

    // "tersimpan 6 hari 4 jam · 12,3 GB · rata-rata 9.738 MB/hari"
    public static string Summary(CctvRecordingStatsDto? s) =>
        s is null ? "belum dihitung"
            : $"tersimpan {Span(s.StoredSpan)} · {Bytes(s.TotalBytes)} · rata-rata {MbPerDay(s.AvgBytesPerDay)}";
}
