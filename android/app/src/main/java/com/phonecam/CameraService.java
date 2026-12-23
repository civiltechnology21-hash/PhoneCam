package com.phonecam;

import android.Manifest;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.content.pm.ServiceInfo;
import android.os.Build;
import android.os.IBinder;
import android.os.PowerManager;

import java.util.Map;

/** Keeps the camera alive when the screen goes off. */
public class CameraService extends Service implements Link.Listener {
    private Link link;
    private CameraEngine camera;
    private MicStreamer mic;
    private PowerManager.WakeLock wakeLock;

    @Override
    public void onCreate() {
        super.onCreate();
        link = new Link(this);
        camera = new CameraEngine(this, link);
        mic = new MicStreamer(link);
        PowerManager pm = (PowerManager) getSystemService(POWER_SERVICE);
        wakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "phonecam:camera");
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        try {
            showNotification();
        } catch (RuntimeException e) {
            stopSelf();
            return START_NOT_STICKY;
        }
        link.start();
        return START_NOT_STICKY;
    }

    private void showNotification() {
        Notification.Builder b;
        if (Build.VERSION.SDK_INT >= 26) {
            NotificationManager nm = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
            nm.createNotificationChannel(new NotificationChannel("cam", "PhoneCam", NotificationManager.IMPORTANCE_LOW));
            b = new Notification.Builder(this, "cam");
        } else {
            b = new Notification.Builder(this);
        }
        PendingIntent open = PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class),
                PendingIntent.FLAG_IMMUTABLE);
        Notification n = b.setSmallIcon(android.R.drawable.ic_menu_camera)
                .setContentTitle("PhoneCam is running")
                .setContentIntent(open)
                .setColor(0xFFD97757)
                .build();
        if (Build.VERSION.SDK_INT >= 30) {
            int type = ServiceInfo.FOREGROUND_SERVICE_TYPE_CAMERA;
            if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED) {
                type |= ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE;
            }
            startForeground(1, n, type);
        } else {
            startForeground(1, n);
        }
    }

    @Override
    public void onConnected() {
        if (!wakeLock.isHeld()) wakeLock.acquire();
        camera.open();
    }

    @Override
    public void onDisconnected() {
        mic.stop();
        camera.close();
        if (wakeLock.isHeld()) wakeLock.release();
    }

    @Override
    public void onCommand(Map<String, String> values) {
        String m = values.remove("mic");
        if (m != null) {
            if (!m.equals("1")) {
                mic.stop();
            } else if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED) {
                mic.start();
            } else {
                link.sendError("Microphone permission is not granted on the phone.");
            }
        }
        if (!values.isEmpty()) camera.apply(values);
    }

    @Override
    public void onDestroy() {
        link.stop();
        onDisconnected();
        camera.release();
        super.onDestroy();
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }
}
