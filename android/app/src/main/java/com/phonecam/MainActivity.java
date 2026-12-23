package com.phonecam;

import android.Manifest;
import android.app.Activity;
import android.content.ActivityNotFoundException;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.os.Build;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.StateListDrawable;
import android.net.Uri;
import android.os.Bundle;
import android.os.PowerManager;
import android.provider.Settings;
import android.view.Gravity;
import android.view.View;
import android.view.WindowManager;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

public class MainActivity extends Activity {
    private static final int BACKGROUND = 0xFF262624;
    private static final int CARD = 0xFF30302E;
    private static final int BORDER = 0xFF3D3D3A;
    private static final int TEXT = 0xFFFAF9F5;
    private static final int MUTED = 0xFFA6A39A;
    private static final int ACCENT = 0xFFD97757;
    private static final int ACCENT_LIGHT = 0xFFE8956F;
    private static final int DANGER = 0xFFE5776B;

    private TextView status;
    private boolean dimmed;

    @Override
    protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setGravity(Gravity.CENTER);
        root.setPadding(48, 48, 48, 48);
        root.setBackgroundColor(BACKGROUND);

        status = new TextView(this);
        status.setTextSize(18);
        status.setTextColor(TEXT);
        status.setGravity(Gravity.CENTER);
        status.setPadding(36, 36, 36, 36);
        status.setBackground(box(CARD, BORDER));
        root.addView(status, spaced());

        root.addView(button("Dim / restore screen", ACCENT, v -> {
            dimmed = !dimmed;
            WindowManager.LayoutParams p = getWindow().getAttributes();
            p.screenBrightness = dimmed ? 0.01f : -1f;
            getWindow().setAttributes(p);
        }), spaced());

        root.addView(button("Allow running with screen off", CARD, v -> askBattery()), spaced());

        root.addView(button("Stop", DANGER, v -> {
            stopService(new Intent(this, CameraService.class));
            finish();
        }), spaced());

        TextView hint = new TextView(this);
        hint.setText("You can press the power button. The camera keeps running.");
        hint.setTextColor(MUTED);
        hint.setGravity(Gravity.CENTER);
        root.addView(hint, spaced());
        setContentView(root);

        if (!has(Manifest.permission.CAMERA) || !has(Manifest.permission.RECORD_AUDIO)) {
            requestPermissions(new String[]{Manifest.permission.CAMERA, Manifest.permission.RECORD_AUDIO}, 1);
        }
    }

    private GradientDrawable box(int fill, int line) {
        GradientDrawable d = new GradientDrawable();
        d.setColor(fill);
        d.setStroke(2, line);
        d.setCornerRadius(20);
        return d;
    }

    private Button button(String text, int fill, View.OnClickListener click) {
        Button b = new Button(this);
        b.setText(text);
        b.setAllCaps(false);
        b.setTextColor(TEXT);
        StateListDrawable states = new StateListDrawable();
        states.addState(new int[]{android.R.attr.state_pressed}, box(ACCENT_LIGHT, ACCENT_LIGHT));
        states.addState(new int[]{}, box(fill, fill == CARD ? BORDER : fill));
        b.setBackground(states);
        b.setOnClickListener(click);
        return b;
    }

    private LinearLayout.LayoutParams spaced() {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        p.setMargins(0, 12, 0, 12);
        return p;
    }

    /** Some phones stop background apps to save battery. This asks to be left alone. */
    private void askBattery() {
        PowerManager pm = (PowerManager) getSystemService(POWER_SERVICE);
        if (pm.isIgnoringBatteryOptimizations(getPackageName())) {
            Toast.makeText(this, "Already allowed", Toast.LENGTH_SHORT).show();
            return;
        }
        try {
            startActivity(new Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS,
                    Uri.parse("package:" + getPackageName())));
        } catch (ActivityNotFoundException e) {
            Toast.makeText(this, "Open Settings > Battery and allow PhoneCam", Toast.LENGTH_LONG).show();
        }
    }

    @Override
    protected void onResume() {
        super.onResume();
        startIfAllowed();
    }

    @Override
    public void onRequestPermissionsResult(int code, String[] permissions, int[] results) {
        startIfAllowed();
    }

    private boolean has(String permission) {
        return checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED;
    }

    private void startIfAllowed() {
        if (!has(Manifest.permission.CAMERA)) {
            status.setText("Allow the camera permission (Settings > Apps > PhoneCam > Permissions)");
            return;
        }
        Intent service = new Intent(this, CameraService.class);
        try {
            if (Build.VERSION.SDK_INT >= 26) {
                startForegroundService(service);
            } else {
                startService(service);
            }
            status.setText("Ready\nPlug in the USB cable and open PhoneCam on the laptop.\nHold the phone sideways.");
        } catch (RuntimeException e) {
            status.setText("Unlock the phone and open PhoneCam again.");
        }
    }
}
