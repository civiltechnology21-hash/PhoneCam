package com.phonecam;

import android.net.LocalServerSocket;
import android.net.LocalSocket;

import java.io.BufferedOutputStream;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayDeque;
import java.util.HashMap;
import java.util.Map;

/**
 * Connection to the PC through "adb forward". Every message is:
 * 1 byte type, 4 bytes length (big endian), payload.
 */
public class Link {
    public interface Listener {
        void onConnected();
        void onDisconnected();
        void onCommand(Map<String, String> values);
    }

    private static final class Message {
        final char type;
        final byte[] data;

        Message(char type, byte[] data) {
            this.type = type;
            this.data = data;
        }
    }

    private final Listener listener;
    private final Object lock = new Object();
    private final ArrayDeque<Message> queue = new ArrayDeque<>();
    private byte[] latestVideo;
    private boolean connected;
    private volatile boolean running;
    private LocalServerSocket server;
    private LocalSocket client;

    public Link(Listener listener) {
        this.listener = listener;
    }

    public synchronized void start() {
        if (running) return;
        running = true;
        new Thread(this::acceptLoop, "link").start();
    }

    public synchronized void stop() {
        running = false;
        closeQuietly(client);
        try {
            if (server != null) {
                // close() alone does not wake accept() on Android.
                android.system.Os.shutdown(server.getFileDescriptor(), android.system.OsConstants.SHUT_RDWR);
                server.close();
            }
        } catch (Exception ignored) {
        }
    }

    public void sendVideo(byte[] jpeg) {
        synchronized (lock) {
            if (!connected) return;
            latestVideo = jpeg; // old frames are dropped, so delay never builds up
            lock.notifyAll();
        }
    }

    public void send(char type, byte[] data) {
        synchronized (lock) {
            if (!connected) return;
            if (type == 'A' && queue.size() > 25) return;
            queue.add(new Message(type, data));
            lock.notifyAll();
        }
    }

    public void sendText(char type, String text) {
        send(type, text.getBytes(StandardCharsets.UTF_8));
    }

    public void sendError(String text) {
        sendText('E', text);
    }

    private void acceptLoop() {
        try {
            server = new LocalServerSocket("phonecam");
            while (running) {
                LocalSocket s = server.accept();
                if (!running) {
                    closeQuietly(s);
                    break;
                }
                int uid = s.getPeerCredentials().getUid();
                // Only adb (shell or root) may connect. Other apps are refused.
                if (uid != 2000 && uid != 0) {
                    closeQuietly(s);
                    continue;
                }
                serve(s);
            }
        } catch (IOException e) {
            running = false;
        }
    }

    private void serve(LocalSocket s) {
        client = s;
        synchronized (lock) {
            queue.clear();
            latestVideo = null;
            connected = true;
        }
        Thread writer = new Thread(() -> writeLoop(s), "link-write");
        writer.start();
        listener.onConnected();
        try {
            DataInputStream in = new DataInputStream(s.getInputStream());
            while (running) {
                char type = (char) in.readUnsignedByte();
                int length = in.readInt();
                if (length < 0 || length > 65536) break;
                byte[] data = new byte[length];
                in.readFully(data);
                if (type != 'C') continue;
                Map<String, String> values = new HashMap<>();
                for (String line : new String(data, StandardCharsets.UTF_8).split("\n")) {
                    int i = line.indexOf('=');
                    if (i > 0) values.put(line.substring(0, i), line.substring(i + 1));
                }
                listener.onCommand(values);
            }
        } catch (IOException ignored) {
        }
        synchronized (lock) {
            connected = false;
            lock.notifyAll();
        }
        closeQuietly(s);
        listener.onDisconnected();
    }

    private void writeLoop(LocalSocket s) {
        try {
            DataOutputStream out = new DataOutputStream(new BufferedOutputStream(s.getOutputStream(), 65536));
            while (true) {
                Message m;
                synchronized (lock) {
                    while (connected && queue.isEmpty() && latestVideo == null) lock.wait();
                    if (!connected) return;
                    m = queue.poll();
                    if (m == null) {
                        m = new Message('V', latestVideo);
                        latestVideo = null;
                    }
                }
                out.writeByte(m.type);
                out.writeInt(m.data.length);
                out.write(m.data);
                out.flush();
            }
        } catch (IOException | InterruptedException e) {
            closeQuietly(s);
        }
    }

    private static void closeQuietly(LocalSocket s) {
        if (s == null) return;
        try {
            s.shutdownInput();
            s.shutdownOutput();
        } catch (IOException ignored) {
        }
        try {
            s.close();
        } catch (IOException ignored) {
        }
    }
}
