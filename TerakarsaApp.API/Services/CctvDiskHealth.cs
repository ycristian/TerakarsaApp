using System.Globalization;
using System.Text.Json;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Services;

public sealed record CctvDiskHealthSnapshot(string State, DateTimeOffset? GeneratedAt, List<CctvDiskDto> Disks);

// Prompt 103: pembaca file JSON kesehatan disk (tools/cctv/disk-health.ps1, dijalankan Task Scheduler
// sebagai SYSTEM karena Get-StorageReliabilityCounter butuh hak admin). API hanya MEMBACA file itu.
// Tidak pernah melempar: file tidak ada / rusak / lama -> State BELUM_ADA / RUSAK / LAMA.
public static class CctvDiskHealth
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(1);
    public const int WarnTemperatureC = 50;
    private const long MaxFileBytes = 1024 * 1024;

    public static CctvDiskHealthSnapshot ReadFile(string? path, DateTimeOffset now)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return new(CctvDiskHealthFileState.BelumAda, null, new());

            var info = new FileInfo(path);
            if (info.Length == 0) return new(CctvDiskHealthFileState.Rusak, null, new());
            if (info.Length > MaxFileBytes) return new(CctvDiskHealthFileState.Rusak, null, new());

            string json;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs))
                json = sr.ReadToEnd();

            return Parse(json, now, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
        }
        catch
        {
            return new(CctvDiskHealthFileState.Rusak, null, new());
        }
    }

    public static CctvDiskHealthSnapshot Parse(string? json, DateTimeOffset now, DateTimeOffset? fileTime = null)
    {
        if (string.IsNullOrWhiteSpace(json)) return new(CctvDiskHealthFileState.Rusak, null, new());

        try
        {
            // PowerShell 5.1 Out-File / Set-Content bisa menulis BOM.
            using var doc = JsonDocument.Parse(json.TrimStart('﻿'));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("disks", out var disks)
                || disks.ValueKind != JsonValueKind.Array)
                return new(CctvDiskHealthFileState.Rusak, null, new());

            DateTimeOffset? generated = null;
            if (root.TryGetProperty("generatedAt", out var g) && g.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(g.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var gt))
                generated = gt;
            generated ??= fileTime;

            var list = new List<CctvDiskDto>();
            foreach (var d in disks.EnumerateArray())
            {
                if (d.ValueKind != JsonValueKind.Object) continue;
                var disk = new CctvDiskDto
                {
                    Number = (int?)Long(d, "number"),
                    Model = Str(d, "model"),
                    SerialLast4 = Str(d, "serialLast4"),
                    MediaType = Str(d, "mediaType"),
                    BusType = Str(d, "busType"),
                    SizeBytes = Long(d, "sizeBytes"),
                    HealthStatus = Str(d, "healthStatus"),
                    OperationalStatus = Str(d, "operationalStatus"),
                    TemperatureC = (int?)Long(d, "temperatureC"),
                    PowerOnHours = Long(d, "powerOnHours"),
                    ReadErrors = Long(d, "readErrors"),
                    WriteErrors = Long(d, "writeErrors"),
                    DriveLetters = Letters(d)
                };
                disk.Status = Classify(disk);
                list.Add(disk);
            }

            var state = generated is null || now - generated.Value > MaxAge
                ? CctvDiskHealthFileState.Lama
                : CctvDiskHealthFileState.Ada;
            return new(state, generated, list);
        }
        catch
        {
            return new(CctvDiskHealthFileState.Rusak, null, new());
        }
    }

    // Bermasalah (Unhealthy) > Perlu dicek (Warning) > Tidak terbaca (RAID / data kosong)
    // > Perlu dicek (error baca/tulis, suhu >= 50 °C) > Sehat (Healthy).
    public static string Classify(CctvDiskDto d)
    {
        var health = d.HealthStatus?.Trim();
        if (Is(health, "Unhealthy")) return CctvDiskHealthStatus.Bermasalah;
        if (Is(health, "Warning")) return CctvDiskHealthStatus.PerluDicek;

        var kosong = d.TemperatureC is null && d.PowerOnHours is null && d.ReadErrors is null && d.WriteErrors is null;
        if (Is(d.BusType, "RAID") || kosong) return CctvDiskHealthStatus.TidakTerbaca;

        if (d.ReadErrors > 0 || d.WriteErrors > 0 || d.TemperatureC >= WarnTemperatureC)
            return CctvDiskHealthStatus.PerluDicek;

        return Is(health, "Healthy") ? CctvDiskHealthStatus.Sehat : CctvDiskHealthStatus.TidakTerbaca;
    }

    private static bool Is(string? a, string b) => string.Equals(a?.Trim(), b, StringComparison.OrdinalIgnoreCase);

    private static string? Str(JsonElement o, string name)
    {
        if (!o.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => NullIfEmpty(v.GetString()),
            JsonValueKind.Number => v.GetRawText(),
            // OperationalStatus PhysicalDisk bisa berisi beberapa nilai.
            JsonValueKind.Array => NullIfEmpty(string.Join(", ", v.EnumerateArray()
                .Where(x => x.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                .Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.GetRawText()))),
            _ => null
        };
    }

    private static long? Long(JsonElement o, string name)
    {
        if (!o.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number)
        {
            if (v.TryGetInt64(out var l)) return l;
            if (v.TryGetDouble(out var dbl) && dbl is >= long.MinValue and <= long.MaxValue) return (long)dbl;
            return null;
        }
        if (v.ValueKind == JsonValueKind.String
            && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s))
            return s;
        return null;
    }

    private static List<string> Letters(JsonElement o)
    {
        var hasil = new List<string>();
        if (!o.TryGetProperty("driveLetters", out var v)) return hasil;

        IEnumerable<string?> raw = v.ValueKind switch
        {
            JsonValueKind.Array => v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()),
            JsonValueKind.String => new[] { v.GetString() },
            _ => Array.Empty<string?>()
        };
        foreach (var r in raw)
        {
            var t = r?.Trim().TrimEnd(':', '\\');
            if (t is { Length: 1 } && char.IsAsciiLetter(t[0])) hasil.Add(t.ToUpperInvariant());
        }
        return hasil.Distinct().ToList();
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
