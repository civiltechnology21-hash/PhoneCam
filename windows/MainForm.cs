using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace PhoneCam
{
    class Choice
    {
        public readonly string Id, Name;
        public Choice(string id, string name) { Id = id; Name = name; }
        public override string ToString() { return Name; }
    }

    class MainForm : Form
    {
        readonly PhoneLink link = new PhoneLink();
        readonly object media = new object();      // recorder and virtual camera
        readonly AutoResetEvent frameReady = new AutoResetEvent(false);
        byte[] latest;                             // newest frame not yet processed
        Bitmap lastFrame;                          // kept for photo fallback
        volatile int turns, brightness;
        volatile bool mirror, running = true, previewBusy, recording, loading;
        AviWriter avi;
        VirtualCam virtualCam;
        Recorder pcMic;
        Player player;
        volatile bool phoneMic;

        PictureBox preview;
        Label status;
        FlowLayoutPanel panel;
        ComboBox cameras, sizes, fpsBox, whiteBalance, mics, outputs, webcamSize, rotation;
        CheckBox torch, aeLock, stabilize, autoFocus, manual, webcam;
        Slider zoom, exposure, focus, bright, iso, shutter, quality;
        Label zoomText, exposureText;
        Button recordButton;
        double evStep;

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public MainForm()
        {
            Text = "PhoneCam";
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(1150, 720);
            MinimumSize = new Size(800, 500);
            StartPosition = FormStartPosition.CenterScreen;
            BuildUi();

            link.Status += text => Ui(() => status.Text = text);
            link.Connected += on => Ui(() => OnConnected(on));
            link.Message += OnMessage;
            new Thread(ProcessFrames) { IsBackground = true }.Start();
            Shown += (s, e) => link.Start();
            FormClosing += (s, e) => Shutdown();
        }

        void Ui(Action action)
        {
            if (!running || !IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }

        // ---------- layout ----------

        void BuildUi()
        {
            preview = new PictureBox { Dock = DockStyle.Fill, BackColor = Color.Black, SizeMode = PictureBoxSizeMode.Zoom };
            status = new Label { Dock = DockStyle.Bottom, Height = 34, BackColor = Theme.Card, ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 0, 0), Text = "Starting..." };
            panel = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 320, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Card, Padding = new Padding(10) };
            Controls.Add(preview);
            Controls.Add(panel);
            Controls.Add(status);

            Section("Capture");
            var photo = Add(Theme.Button("Take photo", Theme.Accent));
            photo.Click += (s, e) => link.Send("photo", "1");
            recordButton = Add(Theme.Button("Start recording", Theme.Accent));
            recordButton.Click += (s, e) => ToggleRecording();
            Add(Theme.Button("Open saved files", Theme.Card)).Click += (s, e) => OpenFolder();

            Section("Camera");
            cameras = AddCombo("Camera", id => link.Send("camera", id));
            sizes = AddCombo("Resolution", id => link.Send("size", id));
            fpsBox = AddCombo("Frame rate", id => link.Send("fps", id));
            zoom = AddSlider("Zoom", out zoomText, v => { link.Send("zoom", (v / 100.0).ToString(Inv)); zoomText.Text = "Zoom " + (v / 100.0).ToString("0.00", Inv) + "x"; });
            torch = AddCheck("Flash light", on => link.Send("torch", on ? "1" : "0"));
            stabilize = AddCheck("Video stabilization", on => link.Send("stab", on ? "1" : "0"));
            autoFocus = AddCheck("Auto focus", on => { focus.Enabled = !on; link.Send("focus", on ? "-1" : (focus.Current() / 100.0).ToString(Inv)); });
            Label unused;
            focus = AddSlider("Manual focus (far - near)", out unused, v => link.Send("focus", (v / 100.0).ToString(Inv)));

            Section("Light and colour");
            exposure = AddSlider("Exposure", out exposureText, v => { link.Send("ev", v.ToString()); ShowEv(v); });
            aeLock = AddCheck("Lock exposure (stops sudden changes)", on => link.Send("aelock", on ? "1" : "0"));
            bright = AddSlider("Extra brightness (on PC)", out unused, v => brightness = v);
            bright.Setup(-60, 100, 0);
            whiteBalance = AddCombo("White balance", id => link.Send("wb", id));
            manual = AddCheck("Manual ISO and shutter", on => { iso.Enabled = shutter.Enabled = on; link.Send("manual", on ? "1" : "0"); });
            iso = AddSlider("ISO", out unused, v => link.Send("iso", v.ToString()));
            shutter = AddSlider("Shutter time (short - long)", out unused, v => link.Send("shutter", v.ToString()));
            quality = AddSlider("Picture quality", out unused, v => link.Send("quality", v.ToString()));
            quality.Setup(50, 100, 90);

            Section("Picture");
            rotation = AddCombo("Rotate", id => turns = int.Parse(id));
            string[] angles = { "0°", "90°", "180°", "270°" };
            for (int i = 0; i < 4; i++) rotation.Items.Add(new Choice(i.ToString(), angles[i]));
            Select(rotation, "0");
            AddCheck("Mirror", on => mirror = on);

            Section("Microphone (one at a time)");
            mics = AddCombo("Source", id => ChangeMic());
            mics.Items.Add(new Choice("off", "Off"));
            mics.Items.Add(new Choice("phone", "Phone microphone"));
            var inputs = WinMM.Inputs();
            for (int i = 0; i < inputs.Count; i++) mics.Items.Add(new Choice(i.ToString(), "PC: " + inputs[i]));
            Select(mics, "off");
            outputs = AddCombo("Send phone mic to", id => ChangeOutput());
            outputs.Items.Add(new Choice("-1", "Recording only"));
            var outs = WinMM.Outputs();
            string cable = "-1";
            for (int i = 0; i < outs.Count; i++)
            {
                outputs.Items.Add(new Choice(i.ToString(), outs[i]));
                if (outs[i].StartsWith("CABLE Input")) cable = i.ToString();
            }
            Select(outputs, cable);
            ChangeOutput();

            Section("Webcam for Zoom / Meet");
            Add(Theme.Button("Install webcam (first time)", Theme.Card)).Click += (s, e) =>
                Info(VirtualCam.Register(false) ? "Webcam installed. Restart Zoom or the browser." : "Install failed. Allow the administrator prompt.");
            webcamSize = AddCombo("Webcam size", id => { if (webcam.Checked) { webcam.Checked = false; webcam.Checked = true; } });
            webcamSize.Items.Add(new Choice("1280x720", "1280 x 720"));
            webcamSize.Items.Add(new Choice("1920x1080", "1920 x 1080"));
            Select(webcamSize, "1280x720");
            webcam = AddCheck("Turn webcam on", SetWebcam);
            Add(Theme.Button("Uninstall webcam", Theme.Danger)).Click += (s, e) =>
            {
                webcam.Checked = false;
                Info(VirtualCam.Register(true) ? "Webcam removed." : "Could not remove the webcam.");
            };

            SetPhoneControls(false);
        }

        T Add<T>(T control) where T : Control
        {
            panel.Controls.Add(control);
            return control;
        }

        void Section(string title)
        {
            Add(new Label { Text = title, AutoSize = true, ForeColor = Theme.AccentLight, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Margin = new Padding(3, 14, 3, 6) });
        }

        Label Caption(string text)
        {
            return Add(new Label { Text = text, AutoSize = true, ForeColor = Theme.Muted });
        }

        ComboBox AddCombo(string title, Action<string> changed)
        {
            Caption(title);
            var box = Add(Theme.Combo());
            box.SelectedIndexChanged += (s, e) =>
            {
                var c = box.SelectedItem as Choice;
                if (!loading && c != null) changed(c.Id);
            };
            return box;
        }

        CheckBox AddCheck(string title, Action<bool> changed)
        {
            var box = Add(Theme.Check(title));
            box.CheckedChanged += (s, e) => { if (!loading) changed(box.Checked); };
            return box;
        }

        Slider AddSlider(string title, out Label caption, Action<int> changed)
        {
            caption = Caption(title);
            var slider = Add(new Slider());
            slider.Changed = changed;
            return slider;
        }

        void Select(ComboBox box, string id)
        {
            bool before = loading;
            loading = true;
            foreach (Choice c in box.Items)
                if (c.Id == id) box.SelectedItem = c;
            loading = before;
        }

        void SetPhoneControls(bool on)
        {
            foreach (Control c in new Control[] { cameras, sizes, fpsBox, zoom, torch, stabilize, autoFocus, focus, exposure, aeLock, whiteBalance, manual, iso, shutter, quality })
                c.Enabled = on;
        }

        void ShowEv(int v)
        {
            exposureText.Text = "Exposure " + (v * evStep).ToString("+0.0;-0.0;0.0", Inv) + " EV";
        }

        static void Info(string text)
        {
            MessageBox.Show(text, "PhoneCam");
        }

        // ---------- phone messages ----------

        void OnConnected(bool on)
        {
            if (on)
            {
                ChangeMic();
                if (quality.Current() != 90) link.Send("quality", quality.Current().ToString());
                return;
            }
            SetPhoneControls(false);
            StopRecording();
            var old = preview.Image;
            preview.Image = null;
            if (old != null) old.Dispose();
        }

        void OnMessage(char type, byte[] data)   // runs on the link thread
        {
            switch (type)
            {
                case 'V':
                    Interlocked.Exchange(ref latest, data);
                    frameReady.Set();
                    break;
                case 'A':
                    if (!phoneMic) return;
                    lock (media)
                    {
                        if (avi != null) avi.Audio(data);
                        if (player != null) player.Play(data);
                    }
                    break;
                case 'P':
                    SavePhoto(data);
                    break;
                case 'I':
                    string info = Encoding.UTF8.GetString(data);
                    Ui(() => LoadInfo(info));
                    break;
                case 'E':
                    string error = Encoding.UTF8.GetString(data);
                    Ui(() => status.Text = error);
                    break;
            }
        }

        void LoadInfo(string text)
        {
            var v = new Dictionary<string, string>();
            foreach (string line in text.Split('\n'))
            {
                int i = line.IndexOf('=');
                if (i > 0) v[line.Substring(0, i)] = line.Substring(i + 1);
            }
            Func<string, string> get = k => v.ContainsKey(k) ? v[k] : "";
            Func<string, double> num = k => { double d; return double.TryParse(get(k), NumberStyles.Float, Inv, out d) ? d : 0; };

            SetPhoneControls(true);
            loading = true;
            Fill(cameras, get("cameras"), get("camera"), "");
            Fill(sizes, get("sizes"), get("size"), "");
            Fill(fpsBox, get("fpsList"), get("fps"), " fps");
            Fill(whiteBalance, get("wbList"), get("wb"), "");

            zoom.Setup((int)Math.Round(num("zoomMin") * 100), (int)Math.Round(num("zoomMax") * 100), (int)Math.Round(num("zoom") * 100));
            zoomText.Text = "Zoom " + num("zoom").ToString("0.00", Inv) + "x";
            torch.Enabled = get("torchOk") == "1";
            torch.Checked = get("torch") == "1";
            stabilize.Enabled = get("stabOk") == "1";
            stabilize.Checked = get("stab") == "1";
            bool focusOk = get("focusOk") == "1";
            bool auto = num("focus") < 0;
            autoFocus.Enabled = focusOk;
            autoFocus.Checked = auto;
            focus.Setup(0, 100, auto ? 0 : (int)Math.Round(num("focus") * 100));
            focus.Enabled = focusOk && !auto;
            evStep = num("evStep");
            exposure.Setup((int)num("evMin"), (int)num("evMax"), (int)num("ev"));
            ShowEv((int)num("ev"));
            aeLock.Checked = get("aelock") == "1";
            bool manualOk = get("manualOk") == "1";
            manual.Enabled = manualOk;
            manual.Checked = get("manual") == "1";
            iso.Setup((int)num("isoMin"), (int)num("isoMax"), (int)num("iso"));
            shutter.Setup((int)num("shutterMin"), (int)num("shutterMax"), (int)num("shutter"));
            iso.Enabled = shutter.Enabled = manualOk && manual.Checked;
            loading = false;
        }

        // list is "a,b,c" or "id:name,id:name"
        void Fill(ComboBox box, string list, string selected, string suffix)
        {
            box.Items.Clear();
            foreach (string item in list.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] p = item.Split(':');
                box.Items.Add(new Choice(p[0], (p.Length > 1 ? p[1] : p[0]) + suffix));
            }
            Select(box, selected);
        }

        // ---------- video ----------

        void ProcessFrames()
        {
            while (running)
            {
                frameReady.WaitOne(500);
                byte[] jpeg = Interlocked.Exchange(ref latest, null);
                if (jpeg == null || !running) continue;
                try { ProcessOne(jpeg); }
                catch (ArgumentException) { }   // damaged picture: skip it
                catch (Exception e) { Ui(() => status.Text = "Video error: " + e.Message); StopRecording(); }
            }
        }

        void ProcessOne(byte[] jpeg)
        {
            int t = turns, b = brightness;
            bool m = mirror;
            Bitmap frame = Picture.Process(jpeg, t, m, b);
            bool untouched = t == 0 && !m && b == 0;
            lock (media)
            {
                if (virtualCam != null) virtualCam.Send(frame);
                if (avi != null)
                {
                    if (avi.Full) { avi.Dispose(); avi = NewVideo(frame.Width, frame.Height); }
                    if (frame.Width == avi.Width && frame.Height == avi.Height)
                        avi.Video(untouched ? jpeg : Picture.ToJpeg(frame));
                    else
                        using (var fitted = new Bitmap(avi.Width, avi.Height))
                        {
                            Picture.Fit(frame, fitted);
                            avi.Video(Picture.ToJpeg(fitted));
                        }
                }
                else if (recording) avi = NewVideo(frame.Width, frame.Height);
                if (lastFrame != null) lastFrame.Dispose();
                lastFrame = (Bitmap)frame.Clone();
            }
            if (previewBusy || !IsHandleCreated) { frame.Dispose(); return; }
            previewBusy = true;
            Ui(() =>
            {
                var old = preview.Image;
                preview.Image = frame;
                if (old != null) old.Dispose();
                previewBusy = false;
            });
        }

        // ---------- files ----------

        static string Folder(Environment.SpecialFolder root)
        {
            string path = Path.Combine(Environment.GetFolderPath(root), "PhoneCam");
            Directory.CreateDirectory(path);
            return path;
        }

        static string Stamp() { return DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", Inv); }

        static AviWriter NewVideo(int width, int height)
        {
            return new AviWriter(Path.Combine(Folder(Environment.SpecialFolder.MyVideos), "video_" + Stamp() + ".avi"), width, height);
        }

        void ToggleRecording()
        {
            if (recording) { StopRecording(); return; }
            if (preview.Image == null) { Info("Connect the phone first."); return; }
            recording = true;
            recordButton.Text = "Stop recording";
            recordButton.BackColor = Theme.Danger;
        }

        void StopRecording()
        {
            if (!recording) return;
            recording = false;
            lock (media)
            {
                if (avi != null) avi.Dispose();
                avi = null;
            }
            Ui(() =>
            {
                recordButton.Text = "Start recording";
                recordButton.BackColor = Theme.Accent;
                status.Text = "Video saved in the Videos\\PhoneCam folder.";
            });
        }

        void SavePhoto(byte[] data)
        {
            try
            {
                string path = Path.Combine(Folder(Environment.SpecialFolder.MyPictures), "photo_" + Stamp() + ".jpg");
                if (data.Length == 0)
                {
                    lock (media) { if (lastFrame == null) return; data = Picture.ToJpeg(lastFrame); }
                }
                else if (turns != 0 || mirror || brightness != 0)
                {
                    using (var image = Picture.Process(data, turns, mirror, brightness)) data = Picture.ToJpeg(image);
                }
                File.WriteAllBytes(path, data);
                Ui(() => status.Text = "Photo saved: " + path);
            }
            catch (Exception e)
            {
                Ui(() => status.Text = "Could not save the photo: " + e.Message);
            }
        }

        static void OpenFolder()
        {
            foreach (var root in new[] { Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos })
                Process.Start(new ProcessStartInfo(Folder(root)) { UseShellExecute = true });
        }

        // ---------- sound and webcam ----------

        void ChangeMic()
        {
            var c = mics.SelectedItem as Choice;
            if (c == null) return;
            if (pcMic != null) { pcMic.Dispose(); pcMic = null; }   // not under the lock: it joins a thread that uses it
            phoneMic = c.Id == "phone";
            link.Send("mic", phoneMic ? "1" : "0");
            int device;
            if (!int.TryParse(c.Id, out device)) return;
            pcMic = Recorder.Open(device, data => { lock (media) if (avi != null) avi.Audio(data); });
            if (pcMic == null) Info("Could not open this microphone.");
        }

        void ChangeOutput()
        {
            var c = outputs.SelectedItem as Choice;
            if (c == null) return;
            lock (media)
            {
                if (player != null) { player.Dispose(); player = null; }
                if (c.Id != "-1") player = Player.Open(int.Parse(c.Id));
            }
        }

        void SetWebcam(bool on)
        {
            lock (media)
            {
                if (virtualCam != null) { virtualCam.Dispose(); virtualCam = null; }
                if (on)
                {
                    string[] p = ((Choice)webcamSize.SelectedItem).Id.Split('x');
                    virtualCam = VirtualCam.Create(int.Parse(p[0]), int.Parse(p[1]));
                }
            }
            if (on && virtualCam == null)
            {
                loading = true;
                webcam.Checked = false;
                loading = false;
                Info("Could not start the webcam. Check that softcam.dll is next to PhoneCam.exe.");
            }
        }

        void Shutdown()
        {
            StopRecording();
            running = false;
            link.Stop();
            if (pcMic != null) pcMic.Dispose();
            lock (media)
            {
                if (player != null) player.Dispose();
                if (virtualCam != null) virtualCam.Dispose();
                player = null;
                virtualCam = null;
            }
        }
    }
}
