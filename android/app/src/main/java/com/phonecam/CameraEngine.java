package com.phonecam;

import android.content.Context;
import android.graphics.ImageFormat;
import android.graphics.Rect;
import android.graphics.YuvImage;
import android.hardware.camera2.CameraCaptureSession;
import android.hardware.camera2.CameraCharacteristics;
import android.hardware.camera2.CameraDevice;
import android.hardware.camera2.CameraManager;
import android.hardware.camera2.CameraMetadata;
import android.hardware.camera2.CaptureRequest;
import android.hardware.camera2.params.StreamConfigurationMap;
import android.media.Image;
import android.media.ImageReader;
import android.os.Build;
import android.os.Handler;
import android.os.HandlerThread;
import android.util.Range;
import android.util.Rational;
import android.util.Size;
import android.view.Surface;

import java.io.ByteArrayOutputStream;
import java.nio.ByteBuffer;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;

/** All camera work runs on the "camera" thread; JPEG encoding runs on the "encode" thread. */
public class CameraEngine {
    private final CameraManager manager;
    private final Link link;
    private final Handler camera;
    private final Handler encode;

    private boolean wanted;
    private int generation;
    private CameraDevice device;
    private CameraCaptureSession session;
    private ImageReader video;
    private ImageReader still;
    private CameraCharacteristics info;

    // Current settings
    private String cameraId;
    private Size size = new Size(1280, 720);
    private int fps = 30;
    private float zoom = 1f;
    private int ev = 0;
    private boolean aeLock;
    private boolean torch;
    private boolean stabilize;
    private float focus = -1f; // -1 = auto, otherwise 0 (far) .. 1 (near)
    private int whiteBalance = CameraMetadata.CONTROL_AWB_MODE_AUTO;
    private boolean manual;
    private int iso = 400;
    private long shutterUs = 16000;
    private volatile int quality = 90;

    private byte[] nv21;
    private final ByteArrayOutputStream jpegOut = new ByteArrayOutputStream(1 << 20);

    public CameraEngine(Context context, Link link) {
        this.manager = (CameraManager) context.getSystemService(Context.CAMERA_SERVICE);
        this.link = link;
        this.camera = newThread("camera");
        this.encode = newThread("encode");
    }

    private static Handler newThread(String name) {
        HandlerThread t = new HandlerThread(name);
        t.start();
        return new Handler(t.getLooper());
    }

    public void open() {
        camera.post(() -> {
            wanted = true;
            openCamera();
        });
    }

    public void close() {
        camera.post(() -> {
            wanted = false;
            torch = false;
            closeCamera();
        });
    }

    public void release() {
        camera.post(() -> {
            closeCamera();
            camera.getLooper().quitSafely();
            encode.post(() -> encode.getLooper().quitSafely());
        });
    }

    public void apply(Map<String, String> values) {
        camera.post(() -> {
            boolean reopen = false;
            try {
                for (Map.Entry<String, String> e : values.entrySet()) {
                    String v = e.getValue();
                    switch (e.getKey()) {
                        case "camera":
                            if (!v.equals(cameraId)) {
                                cameraId = v;
                                zoom = 1f;
                                ev = 0;
                                torch = false;
                                focus = -1f;
                                aeLock = false;
                                manual = false;
                                whiteBalance = CameraMetadata.CONTROL_AWB_MODE_AUTO;
                                reopen = true;
                            }
                            break;
                        case "size": {
                            String[] p = v.split("x");
                            Size s = new Size(Integer.parseInt(p[0]), Integer.parseInt(p[1]));
                            if (!s.equals(size)) {
                                size = s;
                                reopen = true;
                            }
                            break;
                        }
                        case "fps": fps = Integer.parseInt(v); break;
                        case "zoom": zoom = Float.parseFloat(v); break;
                        case "ev": ev = Integer.parseInt(v); break;
                        case "aelock": aeLock = v.equals("1"); break;
                        case "torch": torch = v.equals("1"); break;
                        case "stab": stabilize = v.equals("1"); break;
                        case "focus": focus = Float.parseFloat(v); break;
                        case "wb": whiteBalance = Integer.parseInt(v); break;
                        case "manual": manual = v.equals("1"); break;
                        case "iso": iso = Integer.parseInt(v); break;
                        case "shutter": shutterUs = Long.parseLong(v); break;
                        case "quality": quality = Math.max(50, Math.min(100, Integer.parseInt(v))); break;
                        case "photo": takePhoto(); break;
                        default: break;
                    }
                }
            } catch (RuntimeException ex) {
                link.sendError("Bad command: " + ex.getMessage());
            }
            if (reopen && wanted) {
                closeCamera();
                openCamera();
            } else {
                repeat();
            }
        });
    }

    private void openCamera() {
        closeCamera();
        final int mine = generation;
        try {
            String[] ids = manager.getCameraIdList();
            if (ids.length == 0) {
                link.sendError("No camera found.");
                return;
            }
            if (cameraId == null || !Arrays.asList(ids).contains(cameraId)) cameraId = ids[0];
            info = manager.getCameraCharacteristics(cameraId);
            List<Size> sizes = videoSizes();
            if (!sizes.contains(size)) {
                size = sizes.contains(new Size(1280, 720)) ? new Size(1280, 720) : sizes.get(0);
            }
            manager.openCamera(cameraId, new CameraDevice.StateCallback() {
                @Override
                public void onOpened(CameraDevice d) {
                    if (mine != generation) {
                        d.close();
                        return;
                    }
                    device = d;
                    startSession(true);
                }

                @Override
                public void onDisconnected(CameraDevice d) {
                    d.close();
                    if (mine == generation) link.sendError("Another app took the camera. Reconnect.");
                }

                @Override
                public void onError(CameraDevice d, int error) {
                    d.close();
                    if (mine == generation) link.sendError("Camera error: " + error);
                }
            }, camera);
        } catch (SecurityException e) {
            link.sendError("Camera permission is missing.");
        } catch (Exception e) {
            link.sendError("Could not open camera: " + e.getMessage());
        }
    }

    private void closeCamera() {
        generation++;
        if (session != null) {
            session.close();
            session = null;
        }
        if (device != null) {
            device.close();
            device = null;
        }
        // Close readers on the encode thread, so no frame is in use while closing.
        final ImageReader v = video;
        final ImageReader s = still;
        video = null;
        still = null;
        encode.post(() -> {
            if (v != null) v.close();
            if (s != null) s.close();
        });
    }

    private void startSession(boolean withStill) {
        final int mine = generation;
        try {
            video = ImageReader.newInstance(size.getWidth(), size.getHeight(), ImageFormat.YUV_420_888, 3);
            video.setOnImageAvailableListener(this::onFrame, encode);
            List<Surface> targets = new ArrayList<>();
            targets.add(video.getSurface());
            if (withStill) {
                Size big = largest(map().getOutputSizes(ImageFormat.JPEG));
                still = ImageReader.newInstance(big.getWidth(), big.getHeight(), ImageFormat.JPEG, 2);
                still.setOnImageAvailableListener(this::onPhoto, encode);
                targets.add(still.getSurface());
            }
            device.createCaptureSession(targets, new CameraCaptureSession.StateCallback() {
                @Override
                public void onConfigured(CameraCaptureSession s) {
                    if (mine != generation) return;
                    session = s;
                    repeat();
                    sendInfo();
                }

                @Override
                public void onConfigureFailed(CameraCaptureSession s) {
                    if (mine != generation) return;
                    if (withStill) {
                        // Some phones cannot do both; keep video and drop full size photo.
                        final ImageReader v = video;
                        final ImageReader p = still;
                        video = null;
                        still = null;
                        encode.post(() -> {
                            v.close();
                            p.close();
                        });
                        startSession(false);
                    } else {
                        link.sendError("This resolution does not work on this phone. Pick another.");
                        sendInfo();
                    }
                }
            }, camera);
        } catch (Exception e) {
            link.sendError("Camera did not start: " + e.getMessage());
        }
    }

    private StreamConfigurationMap map() {
        return info.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP);
    }

    private List<Size> videoSizes() {
        List<Size> list = new ArrayList<>();
        for (Size s : map().getOutputSizes(ImageFormat.YUV_420_888)) {
            if (s.getWidth() <= 1920 && s.getHeight() <= 1440 && s.getWidth() >= 640) list.add(s);
        }
        if (list.isEmpty()) list.add(map().getOutputSizes(ImageFormat.YUV_420_888)[0]);
        Collections.sort(list, (a, b) -> Long.compare((long) b.getWidth() * b.getHeight(), (long) a.getWidth() * a.getHeight()));
        return list;
    }

    private static Size largest(Size[] sizes) {
        Size best = sizes[0];
        for (Size s : sizes) {
            if ((long) s.getWidth() * s.getHeight() > (long) best.getWidth() * best.getHeight()) best = s;
        }
        return best;
    }

    private float[] zoomRange() {
        if (Build.VERSION.SDK_INT >= 30) {
            Range<Float> r = info.get(CameraCharacteristics.CONTROL_ZOOM_RATIO_RANGE);
            if (r != null) return new float[]{r.getLower(), r.getUpper()};
        }
        Float max = info.get(CameraCharacteristics.SCALER_AVAILABLE_MAX_DIGITAL_ZOOM);
        return new float[]{1f, max == null ? 1f : max};
    }

    private static int fpsValue(int v) {
        return v >= 1000 ? v / 1000 : v; // some old phones report 30000 instead of 30
    }

    /** For each top fps keep the range with the lowest floor, so dim rooms do not go black. */
    private TreeMap<Integer, Range<Integer>> fpsRanges() {
        TreeMap<Integer, Range<Integer>> out = new TreeMap<>();
        Range<Integer>[] all = info.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES);
        if (all == null) return out;
        for (Range<Integer> r : all) {
            int top = fpsValue(r.getUpper());
            Range<Integer> old = out.get(top);
            if (old == null || r.getLower() < old.getLower()) out.put(top, r);
        }
        return out;
    }

    private boolean has(CameraCharacteristics.Key<int[]> key, int value) {
        int[] all = info.get(key);
        if (all == null) return false;
        for (int v : all) {
            if (v == value) return true;
        }
        return false;
    }

    private boolean manualSupported() {
        return has(CameraCharacteristics.REQUEST_AVAILABLE_CAPABILITIES,
                CameraMetadata.REQUEST_AVAILABLE_CAPABILITIES_MANUAL_SENSOR)
                && info.get(CameraCharacteristics.SENSOR_INFO_SENSITIVITY_RANGE) != null
                && info.get(CameraCharacteristics.SENSOR_INFO_EXPOSURE_TIME_RANGE) != null;
    }

    private void settings(CaptureRequest.Builder b) {
        b.set(CaptureRequest.CONTROL_MODE, CameraMetadata.CONTROL_MODE_AUTO);

        float[] z = zoomRange();
        zoom = Math.max(z[0], Math.min(z[1], zoom));
        if (Build.VERSION.SDK_INT >= 30 && info.get(CameraCharacteristics.CONTROL_ZOOM_RATIO_RANGE) != null) {
            b.set(CaptureRequest.CONTROL_ZOOM_RATIO, zoom);
        } else {
            Rect full = info.get(CameraCharacteristics.SENSOR_INFO_ACTIVE_ARRAY_SIZE);
            if (full != null) {
                int w = Math.round(full.width() / zoom);
                int h = Math.round(full.height() / zoom);
                int x = (full.width() - w) / 2;
                int y = (full.height() - h) / 2;
                b.set(CaptureRequest.SCALER_CROP_REGION, new Rect(x, y, x + w, y + h));
            }
        }

        if (manual && manualSupported()) {
            Range<Integer> isoRange = info.get(CameraCharacteristics.SENSOR_INFO_SENSITIVITY_RANGE);
            Range<Long> timeRange = info.get(CameraCharacteristics.SENSOR_INFO_EXPOSURE_TIME_RANGE);
            long ns = timeRange.clamp(shutterUs * 1000L);
            b.set(CaptureRequest.CONTROL_AE_MODE, CameraMetadata.CONTROL_AE_MODE_OFF);
            b.set(CaptureRequest.SENSOR_SENSITIVITY, isoRange.clamp(iso));
            b.set(CaptureRequest.SENSOR_EXPOSURE_TIME, ns);
            b.set(CaptureRequest.SENSOR_FRAME_DURATION, Math.max(ns, 1000000000L / Math.max(1, fps)));
        } else {
            b.set(CaptureRequest.CONTROL_AE_MODE, CameraMetadata.CONTROL_AE_MODE_ON);
            Range<Integer> evRange = info.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_RANGE);
            if (evRange != null) b.set(CaptureRequest.CONTROL_AE_EXPOSURE_COMPENSATION, evRange.clamp(ev));
            b.set(CaptureRequest.CONTROL_AE_LOCK, aeLock);
            TreeMap<Integer, Range<Integer>> ranges = fpsRanges();
            Map.Entry<Integer, Range<Integer>> r = ranges.floorEntry(fps);
            if (r == null) r = ranges.firstEntry();
            if (r != null) b.set(CaptureRequest.CONTROL_AE_TARGET_FPS_RANGE, r.getValue());
        }
        b.set(CaptureRequest.CONTROL_AE_ANTIBANDING_MODE, CameraMetadata.CONTROL_AE_ANTIBANDING_MODE_AUTO);

        b.set(CaptureRequest.FLASH_MODE,
                torch ? CameraMetadata.FLASH_MODE_TORCH : CameraMetadata.FLASH_MODE_OFF);

        Float near = info.get(CameraCharacteristics.LENS_INFO_MINIMUM_FOCUS_DISTANCE);
        if (focus >= 0 && near != null && near > 0
                && has(CameraCharacteristics.CONTROL_AF_AVAILABLE_MODES, CameraMetadata.CONTROL_AF_MODE_OFF)) {
            b.set(CaptureRequest.CONTROL_AF_MODE, CameraMetadata.CONTROL_AF_MODE_OFF);
            b.set(CaptureRequest.LENS_FOCUS_DISTANCE, near * Math.min(1f, focus));
        } else if (has(CameraCharacteristics.CONTROL_AF_AVAILABLE_MODES,
                CameraMetadata.CONTROL_AF_MODE_CONTINUOUS_VIDEO)) {
            b.set(CaptureRequest.CONTROL_AF_MODE, CameraMetadata.CONTROL_AF_MODE_CONTINUOUS_VIDEO);
        }

        if (has(CameraCharacteristics.CONTROL_AWB_AVAILABLE_MODES, whiteBalance)) {
            b.set(CaptureRequest.CONTROL_AWB_MODE, whiteBalance);
        }
        b.set(CaptureRequest.CONTROL_VIDEO_STABILIZATION_MODE, stabilize
                ? CameraMetadata.CONTROL_VIDEO_STABILIZATION_MODE_ON
                : CameraMetadata.CONTROL_VIDEO_STABILIZATION_MODE_OFF);
    }

    private void repeat() {
        if (session == null || device == null || video == null) return;
        try {
            CaptureRequest.Builder b = device.createCaptureRequest(CameraDevice.TEMPLATE_RECORD);
            b.addTarget(video.getSurface());
            settings(b);
            session.setRepeatingRequest(b.build(), null, camera);
        } catch (Exception e) {
            link.sendError("Setting failed: " + e.getMessage());
        }
    }

    private void takePhoto() {
        if (session == null || device == null) return;
        if (still == null) {
            link.send('P', new byte[0]); // PC saves the current video frame instead
            return;
        }
        try {
            CaptureRequest.Builder b = device.createCaptureRequest(CameraDevice.TEMPLATE_STILL_CAPTURE);
            b.addTarget(still.getSurface());
            settings(b);
            b.set(CaptureRequest.JPEG_QUALITY, (byte) 97);
            b.set(CaptureRequest.JPEG_ORIENTATION, 0);
            session.capture(b.build(), null, camera);
        } catch (Exception e) {
            link.sendError("Photo failed: " + e.getMessage());
        }
    }

    private void onPhoto(ImageReader reader) {
        try (Image image = reader.acquireNextImage()) {
            if (image == null) return;
            ByteBuffer buffer = image.getPlanes()[0].getBuffer();
            byte[] data = new byte[buffer.remaining()];
            buffer.get(data);
            link.send('P', data);
        } catch (IllegalStateException ignored) {
        }
    }

    private void onFrame(ImageReader reader) {
        try (Image image = reader.acquireLatestImage()) {
            if (image == null) return;
            int w = image.getWidth();
            int h = image.getHeight();
            toNv21(image, w, h);
            jpegOut.reset();
            new YuvImage(nv21, ImageFormat.NV21, w, h, null).compressToJpeg(new Rect(0, 0, w, h), quality, jpegOut);
            link.sendVideo(jpegOut.toByteArray());
        } catch (IllegalStateException ignored) {
            // the reader was closed while switching camera
        }
    }

    private void toNv21(Image image, int w, int h) {
        int total = w * h * 3 / 2;
        if (nv21 == null || nv21.length != total) nv21 = new byte[total];
        Image.Plane[] planes = image.getPlanes();

        ByteBuffer y = planes[0].getBuffer();
        int yStride = planes[0].getRowStride();
        for (int row = 0; row < h; row++) {
            y.position(row * yStride);
            y.get(nv21, row * w, w);
        }

        ByteBuffer u = planes[1].getBuffer();
        ByteBuffer v = planes[2].getBuffer();
        int stride = planes[1].getRowStride();
        int step = planes[1].getPixelStride();
        int rowLength = (w / 2 - 1) * step + 1;
        byte[] uRow = new byte[rowLength];
        byte[] vRow = new byte[rowLength];
        int out = w * h;
        for (int row = 0; row < h / 2; row++) {
            u.position(row * stride);
            u.get(uRow);
            v.position(row * stride);
            v.get(vRow);
            for (int col = 0; col < w / 2; col++) {
                nv21[out++] = vRow[col * step];
                nv21[out++] = uRow[col * step];
            }
        }
    }

    private void sendInfo() {
        StringBuilder s = new StringBuilder();
        try {
            s.append("cameras=");
            String[] ids = manager.getCameraIdList();
            for (int i = 0; i < ids.length; i++) {
                Integer facing = manager.getCameraCharacteristics(ids[i]).get(CameraCharacteristics.LENS_FACING);
                String name = facing == null ? "Camera"
                        : facing == CameraMetadata.LENS_FACING_FRONT ? "Front"
                        : facing == CameraMetadata.LENS_FACING_BACK ? "Back" : "External";
                if (i > 0) s.append(',');
                s.append(ids[i]).append(':').append(name).append(' ').append(ids[i]);
            }
        } catch (Exception e) {
            s.append(cameraId).append(":Camera");
        }
        s.append("\ncamera=").append(cameraId);

        s.append("\nsizes=");
        List<Size> sizes = videoSizes();
        for (int i = 0; i < sizes.size(); i++) {
            if (i > 0) s.append(',');
            s.append(sizes.get(i).getWidth()).append('x').append(sizes.get(i).getHeight());
        }
        s.append("\nsize=").append(size.getWidth()).append('x').append(size.getHeight());

        s.append("\nfpsList=");
        boolean first = true;
        for (int f : fpsRanges().keySet()) {
            if (!first) s.append(',');
            s.append(f);
            first = false;
        }
        s.append("\nfps=").append(fps);

        float[] z = zoomRange();
        s.append("\nzoomMin=").append(z[0]).append("\nzoomMax=").append(z[1]).append("\nzoom=").append(zoom);

        Range<Integer> evRange = info.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_RANGE);
        Rational step = info.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_STEP);
        s.append("\nevMin=").append(evRange == null ? 0 : evRange.getLower());
        s.append("\nevMax=").append(evRange == null ? 0 : evRange.getUpper());
        s.append("\nevStep=").append(step == null ? 0f : step.floatValue());
        s.append("\nev=").append(ev);
        s.append("\naelock=").append(aeLock ? 1 : 0);

        Boolean flash = info.get(CameraCharacteristics.FLASH_INFO_AVAILABLE);
        s.append("\ntorchOk=").append(flash != null && flash ? 1 : 0);
        s.append("\ntorch=").append(torch ? 1 : 0);

        Float near = info.get(CameraCharacteristics.LENS_INFO_MINIMUM_FOCUS_DISTANCE);
        s.append("\nfocusOk=").append(near != null && near > 0
                && has(CameraCharacteristics.CONTROL_AF_AVAILABLE_MODES, CameraMetadata.CONTROL_AF_MODE_OFF) ? 1 : 0);
        s.append("\nfocus=").append(focus);

        s.append("\nstabOk=").append(has(CameraCharacteristics.CONTROL_AVAILABLE_VIDEO_STABILIZATION_MODES,
                CameraMetadata.CONTROL_VIDEO_STABILIZATION_MODE_ON) ? 1 : 0);
        s.append("\nstab=").append(stabilize ? 1 : 0);

        String[] wbNames = {"Off", "Auto", "Incandescent", "Fluorescent", "Warm fluorescent", "Daylight",
                "Cloudy", "Twilight", "Shade"};
        s.append("\nwbList=");
        first = true;
        for (int mode = 1; mode < wbNames.length; mode++) {
            if (!has(CameraCharacteristics.CONTROL_AWB_AVAILABLE_MODES, mode)) continue;
            if (!first) s.append(',');
            s.append(mode).append(':').append(wbNames[mode]);
            first = false;
        }
        s.append("\nwb=").append(whiteBalance);

        if (manualSupported()) {
            Range<Integer> isoRange = info.get(CameraCharacteristics.SENSOR_INFO_SENSITIVITY_RANGE);
            Range<Long> time = info.get(CameraCharacteristics.SENSOR_INFO_EXPOSURE_TIME_RANGE);
            s.append("\nmanualOk=1");
            s.append("\nisoMin=").append(isoRange.getLower()).append("\nisoMax=").append(isoRange.getUpper());
            s.append("\nshutterMin=").append(Math.max(1, time.getLower() / 1000));
            s.append("\nshutterMax=").append(Math.min(100000, time.getUpper() / 1000));
        } else {
            s.append("\nmanualOk=0");
        }
        s.append("\nmanual=").append(manual ? 1 : 0);
        s.append("\niso=").append(iso).append("\nshutter=").append(shutterUs);
        s.append("\nquality=").append(quality);
        link.sendText('I', s.toString());
    }
}
