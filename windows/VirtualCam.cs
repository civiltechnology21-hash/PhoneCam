using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace PhoneCam
{
    // Sends pictures to softcam.dll (a DirectShow virtual camera, MIT license).
    class VirtualCam : IDisposable
    {
        [DllImport("softcam.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr scCreateCamera(int width, int height, float framerate);
        [DllImport("softcam.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern void scDeleteCamera(IntPtr camera);
        [DllImport("softcam.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern void scSendFrame(IntPtr camera, byte[] bgr);

        IntPtr camera;
        Bitmap canvas;
        byte[] pixels;

        static string DllPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "softcam.dll"); } }

        // One time only, needs administrator rights.
        public static bool Register(bool remove)
        {
            if (!File.Exists(DllPath)) return false;
            var info = new ProcessStartInfo("regsvr32.exe", (remove ? "/u " : "") + "/s \"" + DllPath + "\"")
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            try
            {
                using (var p = Process.Start(info))
                {
                    p.WaitForExit();
                    return p.ExitCode == 0;
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }

        public static VirtualCam Create(int width, int height)
        {
            try
            {
                IntPtr h = scCreateCamera(width, height, 0f);
                if (h == IntPtr.Zero) return null;
                return new VirtualCam
                {
                    camera = h,
                    canvas = new Bitmap(width, height, PixelFormat.Format24bppRgb),
                    pixels = new byte[width * height * 3]
                };
            }
            catch (DllNotFoundException)
            {
                return null;
            }
        }

        public void Send(Bitmap frame)
        {
            Picture.Fit(frame, canvas);
            var data = canvas.LockBits(new Rectangle(0, 0, canvas.Width, canvas.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            for (int y = 0; y < canvas.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * canvas.Width * 3, canvas.Width * 3);
            canvas.UnlockBits(data);
            scSendFrame(camera, pixels);
        }

        public void Dispose()
        {
            if (camera == IntPtr.Zero) return;
            scDeleteCamera(camera);
            camera = IntPtr.Zero;
            canvas.Dispose();
        }
    }
}
