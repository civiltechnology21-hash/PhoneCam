using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace PhoneCam
{
    // Small wrapper over the Windows waveIn / waveOut API (48 kHz, mono, 16 bit).
    static class WinMM
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Format
        {
            public ushort Tag, Channels;
            public uint Rate, BytesPerSecond;
            public ushort Align, Bits, Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Header
        {
            public IntPtr Data;
            public uint Length, Recorded;
            public IntPtr User;
            public uint Flags, Loops;
            public IntPtr Next, Reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct InCaps
        {
            public ushort Mid, Pid;
            public uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            public uint Formats;
            public ushort Channels, Reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct OutCaps
        {
            public ushort Mid, Pid;
            public uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            public uint Formats;
            public ushort Channels, Reserved;
            public uint Support;
        }

        [DllImport("winmm.dll")] public static extern int waveInGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] public static extern int waveInGetDevCaps(IntPtr id, out InCaps caps, int size);
        [DllImport("winmm.dll")] public static extern int waveInOpen(out IntPtr h, int id, ref Format f, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] public static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] public static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] public static extern int waveInClose(IntPtr h);
        [DllImport("winmm.dll")] public static extern int waveOutGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] public static extern int waveOutGetDevCaps(IntPtr id, out OutCaps caps, int size);
        [DllImport("winmm.dll")] public static extern int waveOutOpen(out IntPtr h, int id, ref Format f, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] public static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] public static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] public static extern int waveOutClose(IntPtr h);

        public const uint Done = 1;
        public static readonly int HeaderSize = Marshal.SizeOf(typeof(Header));
        public static Format Pcm()
        {
            return new Format { Tag = 1, Channels = 1, Rate = 48000, BytesPerSecond = 96000, Align = 2, Bits = 16 };
        }

        public static IntPtr NewHeader(int bytes)
        {
            IntPtr p = Marshal.AllocHGlobal(HeaderSize);
            var h = new Header { Data = Marshal.AllocHGlobal(bytes), Length = (uint)bytes };
            Marshal.StructureToPtr(h, p, false);
            return p;
        }

        public static Header Read(IntPtr p) { return (Header)Marshal.PtrToStructure(p, typeof(Header)); }

        public static void Free(IntPtr p)
        {
            Marshal.FreeHGlobal(Read(p).Data);
            Marshal.FreeHGlobal(p);
        }

        public static List<string> Inputs()
        {
            var list = new List<string>();
            try
            {
                for (int i = 0; i < waveInGetNumDevs(); i++)
                {
                    InCaps c;
                    waveInGetDevCaps((IntPtr)i, out c, Marshal.SizeOf(typeof(InCaps)));
                    list.Add(c.Name);
                }
            }
            catch (DllNotFoundException) { }
            return list;
        }

        public static List<string> Outputs()
        {
            var list = new List<string>();
            try
            {
                for (int i = 0; i < waveOutGetNumDevs(); i++)
                {
                    OutCaps c;
                    waveOutGetDevCaps((IntPtr)i, out c, Marshal.SizeOf(typeof(OutCaps)));
                    list.Add(c.Name);
                }
            }
            catch (DllNotFoundException) { }
            return list;
        }
    }

    class Recorder : IDisposable
    {
        IntPtr handle;
        readonly IntPtr[] buffers = new IntPtr[6];
        Thread thread;
        volatile bool running;

        public static Recorder Open(int device, Action<byte[]> data)
        {
            var r = new Recorder();
            var f = WinMM.Pcm();
            if (WinMM.waveInOpen(out r.handle, device, ref f, IntPtr.Zero, IntPtr.Zero, 0) != 0) return null;
            for (int i = 0; i < r.buffers.Length; i++)
            {
                r.buffers[i] = WinMM.NewHeader(1920);
                WinMM.waveInPrepareHeader(r.handle, r.buffers[i], WinMM.HeaderSize);
                WinMM.waveInAddBuffer(r.handle, r.buffers[i], WinMM.HeaderSize);
            }
            r.running = true;
            WinMM.waveInStart(r.handle);
            r.thread = new Thread(() =>
            {
                int next = 0;
                while (r.running)
                {
                    var h = WinMM.Read(r.buffers[next]);
                    if ((h.Flags & WinMM.Done) == 0) { Thread.Sleep(5); continue; }
                    var bytes = new byte[h.Recorded];
                    Marshal.Copy(h.Data, bytes, 0, bytes.Length);
                    if (bytes.Length > 0) data(bytes);
                    WinMM.waveInAddBuffer(r.handle, r.buffers[next], WinMM.HeaderSize);
                    next = (next + 1) % r.buffers.Length;
                }
            }) { IsBackground = true };
            r.thread.Start();
            return r;
        }

        public void Dispose()
        {
            if (!running) return;
            running = false;
            thread.Join();
            WinMM.waveInReset(handle);
            foreach (var b in buffers)
            {
                WinMM.waveInUnprepareHeader(handle, b, WinMM.HeaderSize);
                WinMM.Free(b);
            }
            WinMM.waveInClose(handle);
        }
    }

    class Player : IDisposable
    {
        IntPtr handle;
        readonly IntPtr[] buffers = new IntPtr[10];
        readonly bool[] used = new bool[10];
        bool open;

        public static Player Open(int device)
        {
            var p = new Player();
            var f = WinMM.Pcm();
            if (WinMM.waveOutOpen(out p.handle, device, ref f, IntPtr.Zero, IntPtr.Zero, 0) != 0) return null;
            for (int i = 0; i < p.buffers.Length; i++) p.buffers[i] = WinMM.NewHeader(3840);
            p.open = true;
            return p;
        }

        // Drops sound when all buffers are busy, so the delay never grows.
        public void Play(byte[] data)
        {
            lock (buffers)
            {
                if (!open) return;
                for (int i = 0; i < buffers.Length; i++)
                {
                    var h = WinMM.Read(buffers[i]);
                    if (used[i] && (h.Flags & WinMM.Done) == 0) continue;
                    if (used[i]) WinMM.waveOutUnprepareHeader(handle, buffers[i], WinMM.HeaderSize);
                    int n = Math.Min(data.Length, 3840);
                    h.Flags = 0;
                    h.Length = (uint)n;
                    Marshal.StructureToPtr(h, buffers[i], false);
                    Marshal.Copy(data, 0, h.Data, n);
                    WinMM.waveOutPrepareHeader(handle, buffers[i], WinMM.HeaderSize);
                    WinMM.waveOutWrite(handle, buffers[i], WinMM.HeaderSize);
                    used[i] = true;
                    return;
                }
            }
        }

        public void Dispose()
        {
            lock (buffers)
            {
                if (!open) return;
                open = false;
                WinMM.waveOutReset(handle);
                for (int i = 0; i < buffers.Length; i++)
                {
                    if (used[i]) WinMM.waveOutUnprepareHeader(handle, buffers[i], WinMM.HeaderSize);
                    WinMM.Free(buffers[i]);
                }
                WinMM.waveOutClose(handle);
            }
        }
    }
}
