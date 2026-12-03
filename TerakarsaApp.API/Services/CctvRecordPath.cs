using System.Globalization;
using System.Text.RegularExpressions;

namespace TerakarsaApp.API.Services;

// Prompt 103: fungsi murni lokasi rekaman (recordPath MediaMTX). Tidak menyentuh disk dan tidak
// menulis log -- semua operasi folder ada di CctvArchiveFolders.
//
// Bentuk recordPath yang didukung: <root>\%path\<pola nama file>
//   root  = folder absolut Windows tanpa '%' (mis. D:\rekaman)
//   %path = muncul tepat sekali, sebagai satu bagian folder utuh
//   pola  = sisa setelah "%path\" (mis. %Y-%m-%d_%H-%M-%S-%f), tidak kosong
// Garis miring '/' dan '\' dianggap sama (MediaMTX di Windows menerima keduanya).
public static partial class CctvRecordPath
{
    public const string PathToken = "%path";

    // Nama path arsip: <path kamera>_arsip<N>. Tidak pernah dipakai kamera sungguhan.
    [GeneratedRegex(@"_arsip\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArchiveSuffixRegex();

    // Satu bagian folder: tanpa karakter terlarang Windows, tanpa '%', tidak "." / "..".
    [GeneratedRegex(@"^[^<>:""|?*%\\/\x00-\x1F]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SegmentRegex();

    public static bool IsArchivePath(string? mtxPath) =>
        !string.IsNullOrEmpty(mtxPath) && ArchiveSuffixRegex().IsMatch(mtxPath);

    public static string ArchiveName(string mtxPath, int n) =>
        string.Create(CultureInfo.InvariantCulture, $"{mtxPath}_arsip{n}");

    // '/' -> '\'. Tidak mengubah huruf (MediaMTX menyimpan apa adanya).
    public static string Normalize(string? path) => (path ?? string.Empty).Trim().Replace('/', '\\');

    // Sama = beda huruf besar-kecil / garis miring diabaikan (NTFS tidak membedakan huruf).
    public static bool Same(string? a, string? b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    // Validasi folder lokasi dari form: path Windows absolut X:\folder[\sub], tanpa '%', tanpa garis
    // miring penutup, bukan akar drive saja. normalized = versi '\' yang disimpan.
    public static bool TryNormalizeRoot(string? input, out string normalized, out string? error)
    {
        normalized = Normalize(input);
        error = null;

        if (normalized.Length == 0)
        {
            error = "Folder lokasi wajib diisi, mis. G:\\rekaman.";
            return false;
        }
        if (normalized.Contains('%'))
        {
            error = "Folder lokasi tidak boleh berisi tanda %.";
            return false;
        }
        if (normalized.EndsWith('\\'))
        {
            error = normalized.Length <= 3
                ? "Folder lokasi tidak boleh akar drive saja (mis. G:\\). Pakai subfolder, mis. G:\\rekaman."
                : "Folder lokasi tanpa garis miring penutup, mis. G:\\rekaman.";
            return false;
        }
        if (normalized.Length < 4 || !char.IsAsciiLetter(normalized[0]) || normalized[1] != ':' || normalized[2] != '\\')
        {
            error = "Folder harus path Windows lengkap, mis. G:\\rekaman.";
            return false;
        }

        foreach (var seg in normalized[3..].Split('\\'))
        {
            if (seg.Length == 0 || seg == "." || seg == ".." || !SegmentRegex().IsMatch(seg)
                || seg.EndsWith(' ') || seg.EndsWith('.'))
            {
                error = "Folder lokasi berisi bagian yang tidak valid (garis miring ganda, \".\", \"..\", atau karakter terlarang).";
                return false;
            }
        }

        normalized = char.ToUpperInvariant(normalized[0]) + normalized[1..];
        return true;
    }

    // Pecah recordPath jadi root + pola nama file. False = bentuk tidak didukung.
    public static bool TrySplit(string? recordPath, out string root, out string filePattern)
    {
        root = filePattern = string.Empty;
        var p = Normalize(recordPath);
        if (p.Length == 0) return false;

        var first = p.IndexOf(PathToken, StringComparison.Ordinal);
        if (first <= 0 || p.IndexOf(PathToken, first + 1, StringComparison.Ordinal) >= 0) return false;

        // "%path" harus satu bagian folder utuh: diawali '\' dan diikuti '\'.
        if (p[first - 1] != '\\') return false;
        var after = first + PathToken.Length;
        if (after >= p.Length || p[after] != '\\') return false;

        var r = p[..(first - 1)];
        var f = p[(after + 1)..];
        if (f.Length == 0 || r.Contains('%')) return false;
        if (!TryNormalizeRoot(r, out _, out _)) return false;

        root = r;
        filePattern = f;
        return true;
    }

    // recordPath untuk lokasi: <root>\%path\<pola nama file dari recordPath bawaan>. Null = recordPath
    // bawaan tidak berbentuk <root>\%path\<pola> (tidak bisa dipakai membentuk lokasi).
    public static string? Build(string storageRoot, string? defaultRecordPath)
    {
        if (!TrySplit(defaultRecordPath, out _, out var pola)) return null;
        var root = Normalize(storageRoot).TrimEnd('\\');
        return root.Length == 0 ? null : $"{root}\\{PathToken}\\{pola}";
    }

    // Folder kamera untuk pola tertentu: <root>\<namaPath>. Null = pola tidak didukung.
    public static string? FolderFor(string? recordPath, string mtxPath) =>
        TrySplit(recordPath, out var root, out _) ? $"{root}\\{mtxPath}" : null;

    // Root dari recordPath (null kalau pola tidak didukung).
    public static string? RootOf(string? recordPath) => TrySplit(recordPath, out var root, out _) ? root : null;

    // Durasi gaya Go / MediaMTX: "24h0m0s", "1d", "720h", "1d12h", "30s", "0s". Null = tidak terbaca.
    [GeneratedRegex(@"(?<n>\d+(?:\.\d+)?)(?<u>ns|us|µs|ms|s|m|h|d)", RegexOptions.CultureInvariant)]
    private static partial Regex DurationPartRegex();

    public static TimeSpan? ParseDuration(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = value.Trim();
        if (s == "0") return TimeSpan.Zero;

        var total = 0.0;
        var pos = 0;
        foreach (Match m in DurationPartRegex().Matches(s))
        {
            if (m.Index != pos) return null;
            pos = m.Index + m.Length;
            var n = double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
            total += m.Groups["u"].Value switch
            {
                "d" => n * 86400,
                "h" => n * 3600,
                "m" => n * 60,
                "s" => n,
                "ms" => n / 1e3,
                "us" or "µs" => n / 1e6,
                _ => n / 1e9
            };
        }
        if (pos != s.Length || pos == 0) return null;
        return TimeSpan.FromSeconds(total);
    }

    // Tambahan A: dua nilai recordDeleteAfter sama sebagai DURASI ("30d" = "720h" = "720h0m0s").
    // Salah satu tidak terbaca -> dibanding sebagai teks (huruf besar-kecil diabaikan).
    public static bool SameDuration(string? a, string? b)
    {
        var da = ParseDuration(a);
        var db = ParseDuration(b);
        if (da is not null && db is not null) return da.Value == db.Value;
        return string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    // Nilai recordDeleteAfter untuk masa simpan N hari (format Go standar, pasti diterima MediaMTX).
    public static string RetentionValue(int days) =>
        string.Create(CultureInfo.InvariantCulture, $"{days * 24}h");

    // Tambahan A: waktu mulai segmen dari nama file, menurut pola nama file recordPath
    // (bagian setelah "%path\", mis. %Y-%m-%d_%H-%M-%S-%f). relativePath = path file relatif terhadap
    // folder kamera ('/' atau '\'), dengan ekstensi. Hasil dalam WIB. False = nama tidak cocok pola.
    public static bool TryParseSegmentTime(string relativePath, string filePattern, out DateTime wib)
    {
        wib = default;
        if (string.IsNullOrEmpty(relativePath) || string.IsNullOrEmpty(filePattern)) return false;

        var regex = SegmentRegexCache.GetOrAdd(Normalize(filePattern), BuildSegmentRegex);
        if (regex is null) return false;

        var m = regex.Match(Normalize(relativePath));
        if (!m.Success) return false;

        try
        {
            if (m.Groups["s"].Success)
            {
                var unix = long.Parse(m.Groups["s"].Value, CultureInfo.InvariantCulture);
                wib = DateTimeOffset.FromUnixTimeSeconds(unix).ToOffset(CctvTime.Wib).DateTime;
                return true;
            }

            int G(string n) => int.Parse(m.Groups[n].Value, CultureInfo.InvariantCulture);
            var t = new DateTime(G("Y"), G("m"), G("d"),
                m.Groups["H"].Success ? G("H") : 0, m.Groups["M"].Success ? G("M") : 0,
                m.Groups["S"].Success ? G("S") : 0);
            if (m.Groups["f"].Success) t = t.AddTicks(G("f") * 10L);   // mikrodetik

            if (m.Groups["z"].Success && TryParseOffset(m.Groups["z"].Value, out var off))
                t = new DateTimeOffset(t, off).ToOffset(CctvTime.Wib).DateTime;

            wib = t;
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Regex?> SegmentRegexCache = new();

    // Pola -> regex. Wajib ada tahun/bulan/hari ATAU %s; kalau tidak -> null (pakai waktu file).
    private static Regex? BuildSegmentRegex(string pattern)
    {
        var sb = new System.Text.StringBuilder("^");
        var dipakai = new HashSet<char>();
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '%' && i + 1 < pattern.Length)
            {
                var c = pattern[++i];
                string? grup = c switch
                {
                    'Y' => @"(?<Y>\d{4})",
                    'm' or 'd' or 'H' or 'M' or 'S' => $@"(?<{c}>\d{{2}})",
                    'f' => @"(?<f>\d{6})",
                    's' => @"(?<s>\d+)",
                    'z' => @"(?<z>Z|[+-]\d{2}:?\d{2})",
                    _ => null
                };
                if (grup is null) return null;          // token tidak dikenal (mis. %path di pola file)
                if (!dipakai.Add(c)) grup = c switch    // token kedua kalinya: cocokkan tanpa grup bernama
                {
                    'Y' => @"\d{4}",
                    'f' => @"\d{6}",
                    's' => @"\d+",
                    'z' => @"(?:Z|[+-]\d{2}:?\d{2})",
                    _ => @"\d{2}"
                };
                sb.Append(grup);
            }
            else
            {
                sb.Append(Regex.Escape(pattern[i].ToString()));
            }
        }
        if (!dipakai.Contains('s') && !(dipakai.Contains('Y') && dipakai.Contains('m') && dipakai.Contains('d')))
            return null;

        sb.Append(@"\.[A-Za-z0-9]+$");   // .mp4 (fmp4) / .ts (mpegts)
        return new Regex(sb.ToString(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    }

    private static bool TryParseOffset(string z, out TimeSpan offset)
    {
        offset = TimeSpan.Zero;
        if (z is "Z" or "z") return true;
        var s = z.Replace(":", "");
        if (s.Length != 5) return false;
        var sign = s[0] == '-' ? -1 : 1;
        if (!int.TryParse(s.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var h)
            || !int.TryParse(s.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var mm))
            return false;
        offset = sign * new TimeSpan(h, mm, 0);
        return true;
    }

    // Waktu kedaluwarsa arsip = pindah + recordDeleteAfter + 1 hari. 0 / tidak terbaca = tanpa kedaluwarsa.
    public static DateTime? ExpiresAt(DateTime movedAt, string? deleteAfter)
    {
        var d = ParseDuration(deleteAfter);
        if (d is null || d.Value <= TimeSpan.Zero) return null;
        return movedAt + d.Value + TimeSpan.FromDays(1);
    }

    // Playback: path (kamera atau arsip) yang punya rekaman pada waktu mulai. Urutan kandidat = urutan
    // prioritas (path kamera dulu). Tidak ada yang memuat `start` -> path dengan rekaman pertama sesudah
    // start (start jatuh di celah). Tidak ada sama sekali -> kandidat pertama (MediaMTX menjawab 404).
    public static string ChoosePath(DateTimeOffset start,
        IReadOnlyList<(string Path, IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> Spans)> candidates)
    {
        if (candidates.Count == 0) throw new ArgumentException("Minimal satu kandidat.", nameof(candidates));

        foreach (var c in candidates)
            if (c.Spans.Any(s => s.Start <= start && start < s.End)) return c.Path;

        string? best = null;
        DateTimeOffset bestStart = DateTimeOffset.MaxValue;
        foreach (var c in candidates)
        {
            foreach (var s in c.Spans)
            {
                if (s.Start > start && s.Start < bestStart)
                {
                    bestStart = s.Start;
                    best = c.Path;
                }
            }
        }
        return best ?? candidates[0].Path;
    }
}
