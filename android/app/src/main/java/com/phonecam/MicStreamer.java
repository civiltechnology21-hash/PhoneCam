package com.phonecam;

import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.MediaRecorder;

import java.util.Arrays;

/** Phone microphone: 48 kHz, mono, 16 bit. */
public class MicStreamer {
    private final Link link;
    private volatile Thread thread;

    public MicStreamer(Link link) {
        this.link = link;
    }

    public synchronized void start() {
        if (thread != null) return;
        thread = new Thread(this::run, "mic");
        thread.start();
    }

    public synchronized void stop() {
        Thread t = thread;
        thread = null;
        if (t != null) {
            try {
                t.join(1000);
            } catch (InterruptedException ignored) {
            }
        }
    }

    private void run() {
        AudioRecord record = null;
        try {
            int min = AudioRecord.getMinBufferSize(48000, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT);
            record = new AudioRecord(MediaRecorder.AudioSource.MIC, 48000, AudioFormat.CHANNEL_IN_MONO,
                    AudioFormat.ENCODING_PCM_16BIT, Math.max(min, 3840) * 2);
            record.startRecording();
            byte[] buffer = new byte[1920]; // 20 ms
            while (thread == Thread.currentThread()) {
                int n = record.read(buffer, 0, buffer.length);
                if (n <= 0) break;
                link.send('A', Arrays.copyOf(buffer, n));
            }
        } catch (RuntimeException e) {
            link.sendError("Could not start the phone microphone.");
        } finally {
            if (record != null) record.release();
        }
    }
}
