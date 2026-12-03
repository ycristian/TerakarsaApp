using System.Globalization;
using System.Text.Json.Nodes;

namespace TerakarsaApp.API.Services;

// Prompt 105: transcode live H.265 -> H.264 (kamera ber-transcode_h264 = 1). SATU-SATUNYA tempat perintah
// ffmpeg transcode dibentuk; dijalankan MediaMTX (runOnAvailable) selama kamera tersambung dan hasilnya
// dikirim ke path "<path>_h264". Rekaman tetap dari path asli. Fungsi murni, tidak menulis log.
// Perintah tidak pernah dikirim ke klien.
//
// Diuji di MediaMTX v1.21.4 Windows + ffmpeg (3 Des 2026):
//  - Koma di min() harus dilindungi: hanya "scale='min(1280,iw)':-2" berkutip ganda yang jalan
//    (tanpa kutip ganda / dengan \, -> "No such filter").
//  - runOnReady (nama lama) yang ada di path MENANG atas runOnAvailable, dan tidak bisa dihapus dengan
//    null -> kalau field itu ada, keduanya dikirim dengan nilai yang sama.
//  - -loglevel error tetap mencetak error dekoder ("Could not find ref with POC", 370 baris / 300 frame
//    rusak). fatal = 0 baris, sedangkan gagal buka input / encoder tetap tercetak (keputusan owner).
public static class CctvTranscode
{
    private const string Available = "runOnAvailable";
    private const string AvailableRestart = "runOnAvailableRestart";
    private const string Ready = "runOnReady";
    private const string ReadyRestart = "runOnReadyRestart";

    // Perintah ffmpeg satu kamera. Path sudah lolos CctvPathRules (huruf/angka/_/-).
    public static string Command(CctvOptions o, string mtxPath)
    {
        var w = (Math.Clamp(o.TranscodeMaxWidth, 320, 3840) / 2 * 2).ToString(CultureInfo.InvariantCulture);
        var rtsp = o.MosaicRtspBaseUrl.TrimEnd('/');
        return $"{o.MosaicFfmpeg} -hide_banner -loglevel fatal -nostats"
               + $" -rtsp_transport tcp -fflags +genpts+discardcorrupt -i {rtsp}/{mtxPath}"
               + $" -an -vf \"scale='min({w},iw)':-2\" {o.TranscodeVideoArgs.Trim()}"
               + $" -f rtsp -rtsp_transport tcp {rtsp}/{CctvCameraService.LiveAlias(mtxPath)}";
    }

    // Perintah transcode (bentuk lama atau baru): menulis ke "<path>_h264". Perintah lain tidak disentuh.
    public static bool IsTranscodeCommand(string? command, string mtxPath) =>
        !string.IsNullOrWhiteSpace(command)
        && command.TrimEnd().TrimEnd('"', '\'').EndsWith("/" + CctvCameraService.LiveAlias(mtxPath), StringComparison.OrdinalIgnoreCase);

    // Field yang harus di-PATCH supaya path sesuai. Null = sudah sesuai (JANGAN PATCH: PATCH memutus kamera).
    // desired null = transcode mati -> hanya perintah transcode yang dilepas.
    public static JsonObject? BuildPatch(CctvMtxSourceResult current, string mtxPath, string? desired)
    {
        var adaReady = current.RunOnReady is not null;
        var berlaku = adaReady ? current.RunOnReady : current.RunOnAvailable;

        if (desired is null)
        {
            if (!IsTranscodeCommand(berlaku, mtxPath)) return null;
            return Isi(string.Empty, false, current);
        }

        if (string.Equals(berlaku, desired, StringComparison.Ordinal) && current.RunOnAvailableRestart) return null;
        return Isi(desired, true, current);
    }

    // Body POST config/paths/add: perintah transcode lama dari mtx_extra_json dibuang, yang baru dipasang.
    public static void ApplyToAddBody(JsonObject body, string mtxPath, string? desired)
    {
        foreach (var (key, restart) in new[] { (Available, AvailableRestart), (Ready, ReadyRestart) })
        {
            var lama = body.TryGetPropertyValue(key, out var v) && v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : null;
            // Transcode hidup: runOnReady apa pun dibuang, karena akan mengalahkan runOnAvailable.
            if (!IsTranscodeCommand(lama, mtxPath) && !(desired is not null && key == Ready)) continue;
            body.Remove(key);
            body.Remove(restart);
        }

        if (desired is null) return;
        body[Available] = desired;
        body[AvailableRestart] = true;
    }

    private static JsonObject Isi(string command, bool restart, CctvMtxSourceResult current)
    {
        var o = new JsonObject { [Available] = command, [AvailableRestart] = restart };
        if (current.RunOnReady is not null) o[Ready] = command;
        if (current.HasRunOnReadyRestart) o[ReadyRestart] = restart;
        return o;
    }
}
