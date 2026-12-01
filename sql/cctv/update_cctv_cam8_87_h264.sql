/* =============================================================
   CCTV (lanjutan Prompt 101) -- kamera cam8_87 (EZVIZ E4p, BF7686875) H.265.
   Disamakan dengan cam8_85 (H8c): ffmpeg di server rekaman mengubah video ke H.264
   dan mengirimnya ke path cam8_87_h264, yang dipakai live view browser.
   Rekaman tetap dari cam8_87 (H.265 asli).

   Disimpan di cctv.cameras.mtx_extra_json supaya sinkron path (CctvQualitySync)
   ikut memasang setting ini saat menambah ulang path setelah MediaMTX restart.
   Path tujuan cam8_87_h264 (record: no) BUKAN kamera -- tidak dikelola dari DB;
   lihat catatan di laporan Prompt 101 (entri ~_h264$ di mediamtx.yml).

   Idempotent: hanya UPDATE baris cam8_87 yang hidup.
   ============================================================= */

UPDATE cctv.cameras
SET mtx_extra_json = N'{"runOnAvailable":"D:/mediamtx/ffmpeg.exe -rtsp_transport tcp -i rtsp://localhost:8554/cam8_87 -c:v libx264 -preset veryfast -tune zerolatency -g 15 -an -f rtsp -rtsp_transport tcp rtsp://localhost:8554/cam8_87_h264","runOnAvailableRestart":true,"runOnReady":"D:/mediamtx/ffmpeg.exe -rtsp_transport tcp -i rtsp://localhost:8554/cam8_87 -c:v libx264 -preset veryfast -tune zerolatency -g 15 -an -f rtsp -rtsp_transport tcp rtsp://localhost:8554/cam8_87_h264","runOnReadyRestart":true}',
    updated_at = SYSDATETIME()
WHERE mtx_path = N'cam8_87' AND deleted_at IS NULL;

SELECT camera_id, name, mtx_path, ISJSON(mtx_extra_json) AS json_valid
FROM cctv.cameras
WHERE mtx_path = N'cam8_87' AND deleted_at IS NULL;
GO
