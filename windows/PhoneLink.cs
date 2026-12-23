using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace PhoneCam
{
    // Finds the phone with adb and exchanges messages: type (1), length (4, big endian), payload.
    class PhoneLink
    {
        const int Port = 27183;
        public event Action<string> Status;
        public event Action<char, byte[]> Message;
        public event Action<bool> Connected;

        readonly object sendLock = new object();
        volatile bool running = true;
        volatile TcpClient client;
        Thread thread;
        string launchedFor;

        static string BaseDir { get { return AppDomain.CurrentDomain.BaseDirectory; } }

        static string AdbPath
        {
            get
            {
                string bundled = Path.Combine(BaseDir, "platform-tools", "adb.exe");
                return File.Exists(bundled) ? bundled : "adb";
            }
        }

        public void Start()
        {
            thread = new Thread(Loop) { IsBackground = true };
            thread.Start();
        }

        public void Stop()
        {
            running = false;
            Drop();
        }

        void Drop()
        {
            TcpClient c = client;
            if (c != null) c.Close();
        }

        static string Adb(string args, int timeoutMs)
        {
            var info = new ProcessStartInfo(AdbPath, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            var text = new StringBuilder();
            using (var p = new Process { StartInfo = info })
            {
                DataReceivedEventHandler add = (s, e) => { if (e.Data != null) lock (text) text.AppendLine(e.Data); };
                p.OutputDataReceived += add;
                p.ErrorDataReceived += add;
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch (InvalidOperationException) { }
                }
                else p.WaitForExit();
            }
            lock (text) return text.ToString();
        }

        void Say(string text)
        {
            if (running && Status != null) Status(text);
        }

        void Loop()
        {
            while (running)
            {
                try
                {
                    TryConnect();
                }
                catch (SocketException)   // must come before Win32Exception, its base class
                {
                    Say("Unlock the phone and open the PhoneCam app.");
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    Say("adb.exe was not found. Keep the platform-tools folder next to PhoneCam.exe.");
                }
                catch (Exception e)
                {
                    Say("Connection lost: " + e.Message);
                }
                if (running) Thread.Sleep(1500);
            }
        }

        string FindDevice()
        {
            int unauthorized = 0;
            var ready = new List<string>();
            foreach (string line in Adb("devices", 15000).Split('\n'))
            {
                string[] p = line.Trim().Split('\t');
                if (p.Length != 2) continue;
                if (p[1] == "device") ready.Add(p[0]);
                if (p[1] == "unauthorized") unauthorized++;
            }
            if (ready.Count > 0) return ready[0];
            launchedFor = null;
            Say(unauthorized > 0
                ? "Unlock the phone and tap Allow on the USB debugging message."
                : "No phone found. Plug in the USB cable and turn on USB debugging.");
            return null;
        }

        void TryConnect()
        {
            string serial = FindDevice();
            if (serial == null) return;
            string s = "-s \"" + serial + "\" ";

            if (launchedFor != serial)
            {
                if (!Adb(s + "shell pm path com.phonecam", 15000).Contains("package:"))
                {
                    string apk = Path.Combine(BaseDir, "PhoneCam.apk");
                    if (!File.Exists(apk))
                    {
                        Say("Install PhoneCam.apk on the phone.");
                        return;
                    }
                    Say("Installing the phone app. Tap Install if the phone asks...");
                    string result = Adb(s + "install -r \"" + apk + "\"", 180000);
                    if (!result.Contains("Success"))
                    {
                        Say("Install failed. Copy PhoneCam.apk to the phone and install it by hand.");
                        return;
                    }
                }
                Adb(s + "shell am start -n com.phonecam/.MainActivity", 15000);
                launchedFor = serial;
                Thread.Sleep(1500);
            }

            Adb(s + "forward tcp:" + Port + " localabstract:phonecam", 15000);
            bool gotData = false;
            using (var c = new TcpClient())
            {
                try
                {
                    c.Connect("127.0.0.1", Port);
                    client = c;
                    NetworkStream stream = c.GetStream();
                    var header = new byte[5];
                    while (running && Fill(stream, header, 5))
                    {
                        int length = (header[1] << 24) | (header[2] << 16) | (header[3] << 8) | header[4];
                        if (length < 0 || length > 64 * 1024 * 1024) break;
                        var data = new byte[length];
                        if (!Fill(stream, data, length)) break;
                        if (!gotData)
                        {
                            gotData = true;
                            if (Connected != null) Connected(true);
                            Say("Connected");
                        }
                        if (Message != null) Message((char)header[0], data);
                    }
                }
                finally
                {
                    client = null;
                    if (gotData && Connected != null) Connected(false);
                }
            }
            if (!gotData) Say("Unlock the phone and open the PhoneCam app.");
        }

        static bool Fill(Stream stream, byte[] buffer, int count)
        {
            int done = 0;
            while (done < count)
            {
                int n = stream.Read(buffer, done, count - done);
                if (n <= 0) return false;
                done += n;
            }
            return true;
        }

        public void Send(string key, string value)
        {
            TcpClient c = client;
            if (c == null) return;
            byte[] body = Encoding.UTF8.GetBytes(key + "=" + value);
            var packet = new byte[body.Length + 5];
            packet[0] = (byte)'C';
            packet[3] = (byte)(body.Length >> 8);
            packet[4] = (byte)body.Length;
            Array.Copy(body, 0, packet, 5, body.Length);
            try
            {
                lock (sendLock) c.GetStream().Write(packet, 0, packet.Length);
            }
            catch (Exception)
            {
                Drop();
            }
        }
    }
}
