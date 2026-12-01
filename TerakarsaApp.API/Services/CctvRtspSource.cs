using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TerakarsaApp.Shared.Cctv;

namespace TerakarsaApp.API.Services;

// Prompt 101: komponen source RTSP satu kamera. Memegang kode verifikasi -> ToString() disamarkan
// (record bawaan akan mencetak semua properti). JANGAN di-log / diserialisasi / dikirim ke browser.
public sealed record CctvRtspSourceParts(string User, string Secret, string Host, int Port, int Channel, string Quality)
{
    public override string ToString() =>
        $"rtsp://***@{Host}:{Port}/Streaming/Channels/{Channel}{CctvRtspSource.QualityDigits(Quality)}/";
}

// Prompt 101: fungsi murni pembentuk / pengurai / pembanding source RTSP kamera, dan pemilih
// setting tambahan path (mtx_extra_json). Tidak menulis log sama sekali.
//
// Bentuk source: rtsp://USER:KODE@IP:PORT/Streaming/Channels/<channel><01|02>/
//   01 = Main, 02 = Sub (aturan Prompt 97). User & kode di-URL-encode saat dibentuk dan di-decode
//   saat diurai, sehingga perbandingan per komponen tidak terpengaruh cara penulisan di mediamtx.yml.
public static class CctvRtspSource
{
    public const string DefaultUser = "admin";
    public const int DefaultPort = 554;
    public const int DefaultChannel = 1;

    // Kredensial = semua sebelum '@' TERAKHIR di bagian authority (kode boleh berisi '@' mentah).
    private static readonly Regex Pattern = new(
        @"^rtsp://(?<cred>[^/]*)@(?<host>[A-Za-z0-9.\-]+)(?::(?<port>\d{1,5}))?/Streaming/Channels/(?<ch>\d+?)(?<q>0[12])/?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string QualityDigits(string quality) => quality == CctvRecordQuality.Main ? "01" : "02";

    // Host yang boleh dipakai di URL: IPv4 / nama DNS (IPv6 tidak didukung).
    public static bool IsValidHost(string? host) =>
        !string.IsNullOrWhiteSpace(host)
        && Uri.CheckHostName(host) is UriHostNameType.IPv4 or UriHostNameType.Dns
        && !host.Contains(':');

    // Null kalau komponen tidak valid (host / port / channel / kode kosong).
    public static string? Build(CctvRtspSourceParts p)
    {
        if (!IsValidHost(p.Host) || p.Port is < 1 or > 65535 || p.Channel < 1 || string.IsNullOrEmpty(p.Secret))
            return null;
        if (p.Quality is not (CctvRecordQuality.Main or CctvRecordQuality.Sub)) return null;

        var user = string.IsNullOrWhiteSpace(p.User) ? DefaultUser : p.User;
        return string.Create(CultureInfo.InvariantCulture,
            $"rtsp://{Uri.EscapeDataString(user)}:{Uri.EscapeDataString(p.Secret)}@{p.Host}:{p.Port}/Streaming/Channels/{p.Channel}{QualityDigits(p.Quality)}/");
    }

    // Urai source MediaMTX. Pola lain (tanpa kode, query string, IPv6, channel 0, dst.) -> false.
    public static bool TryParse(string? source, out CctvRtspSourceParts? parts)
    {
        parts = null;
        if (string.IsNullOrWhiteSpace(source)) return false;

        var m = Pattern.Match(source.Trim());
        if (!m.Success) return false;

        var cred = m.Groups["cred"].Value;
        var colon = cred.IndexOf(':');
        if (colon <= 0 || colon == cred.Length - 1) return false;   // user & kode wajib ada

        var user = Uri.UnescapeDataString(cred[..colon]);
        var secret = Uri.UnescapeDataString(cred[(colon + 1)..]);

        var port = DefaultPort;
        if (m.Groups["port"].Success
            && (!int.TryParse(m.Groups["port"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out port)
                || port is < 1 or > 65535))
            return false;

        if (!int.TryParse(m.Groups["ch"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var channel)
            || channel < 1 || channel > 999)
            return false;

        var host = m.Groups["host"].Value;
        if (!IsValidHost(host)) return false;

        var quality = m.Groups["q"].Value == "01" ? CctvRecordQuality.Main : CctvRecordQuality.Sub;
        parts = new CctvRtspSourceParts(user, secret, host, port, channel, quality);
        return true;
    }

    // Sama per komponen (bukan teks): user, kode, host, port, channel, kualitas.
    public static bool SameTarget(CctvRtspSourceParts a, CctvRtspSourceParts b) =>
        string.Equals(NormUser(a.User), NormUser(b.User), StringComparison.Ordinal)
        && string.Equals(a.Secret, b.Secret, StringComparison.Ordinal)
        && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase)
        && a.Port == b.Port
        && a.Channel == b.Channel
        && a.Quality == b.Quality;

    // Source yang sedang dipakai MediaMTX sudah sama dengan yang diinginkan? Pola tidak dikenal = beda.
    public static bool SameAsSource(string? currentSource, CctvRtspSourceParts desired) =>
        TryParse(currentSource, out var cur) && SameTarget(cur!, desired);

    private static string NormUser(string? user) => string.IsNullOrWhiteSpace(user) ? DefaultUser : user;

    // Field yang tidak pernah masuk mtx_extra_json: nama path dan source (dibentuk dari DB).
    private static readonly HashSet<string> ExtraExcluded = new(StringComparer.Ordinal) { "name", "source" };

    // Setting path yang nilainya BERBEDA dari pathdefaults, kecuali name & source. Tidak ada -> null.
    public static string? SelectExtraJson(JsonObject pathConfig, JsonObject pathDefaults)
    {
        var extra = new JsonObject();
        foreach (var (key, value) in pathConfig)
        {
            if (ExtraExcluded.Contains(key)) continue;
            if (pathDefaults.TryGetPropertyValue(key, out var def) && JsonNode.DeepEquals(value, def)) continue;
            extra[key] = value?.DeepClone();
        }
        return extra.Count == 0 ? null : extra.ToJsonString();
    }

    // Body POST /v3/config/paths/add/{path}: mtx_extra_json (kalau ada) + source.
    // JSON tambahan rusak diabaikan (path tetap ditambah dengan source saja).
    public static JsonObject BuildAddBody(string? extraJson, string source)
    {
        JsonObject body;
        try
        {
            body = string.IsNullOrWhiteSpace(extraJson) ? new JsonObject()
                : JsonNode.Parse(extraJson) as JsonObject ?? new JsonObject();
        }
        catch (System.Text.Json.JsonException)
        {
            body = new JsonObject();
        }

        foreach (var k in ExtraExcluded) body.Remove(k);
        body["source"] = source;
        return body;
    }
}
