using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace PhoneCam
{
    // Motion-JPEG video plus 48 kHz mono PCM audio in an AVI file. No codec needed.
    class AviWriter : IDisposable
    {
        const int Fps = 30;
        const long Limit = 1800L * 1024 * 1024;

        readonly BinaryWriter w;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly List<uint[]> index = new List<uint[]>();
        long riffSize, totalFrames, videoLength, audioLength, moviSize, moviStart;
        int frames, audioBytes, maxChunk;
        bool closed;

        public readonly int Width, Height;
        public bool Full { get { return w.BaseStream.Length > Limit; } }

        public AviWriter(string path, int width, int height)
        {
            Width = width;
            Height = height;
            w = new BinaryWriter(new FileStream(path, FileMode.CreateNew));
            Tag("RIFF"); riffSize = Hole(); Tag("AVI ");

            Tag("LIST"); long hdrl = Hole(); Tag("hdrl");
            Tag("avih"); w.Write(56);
            w.Write(1000000 / Fps); w.Write(0); w.Write(0); w.Write(0x10);
            totalFrames = Hole();
            w.Write(0); w.Write(2); w.Write(0); w.Write(width); w.Write(height);
            for (int i = 0; i < 4; i++) w.Write(0);

            Tag("LIST"); long strl = Hole(); Tag("strl");
            videoLength = StreamHeader("vids", "MJPG", 1, Fps, 0);
            Tag("strf"); w.Write(40);
            w.Write(40); w.Write(width); w.Write(height); w.Write((short)1); w.Write((short)24);
            Tag("MJPG"); w.Write(width * height * 3);
            for (int i = 0; i < 4; i++) w.Write(0);
            Close(strl);

            Tag("LIST"); strl = Hole(); Tag("strl");
            audioLength = StreamHeader("auds", null, 2, 96000, 2);
            Tag("strf"); w.Write(16);
            w.Write((short)1); w.Write((short)1); w.Write(48000); w.Write(96000); w.Write((short)2); w.Write((short)16);
            Close(strl);
            Close(hdrl);

            Tag("LIST"); moviSize = Hole(); moviStart = w.BaseStream.Position; Tag("movi");
        }

        long StreamHeader(string type, string codec, int scale, int rate, int sampleSize)
        {
            Tag("strh"); w.Write(56);
            Tag(type);
            if (codec != null) Tag(codec); else w.Write(0);
            w.Write(0); w.Write(0); w.Write(0);
            w.Write(scale); w.Write(rate); w.Write(0);
            long length = Hole();
            w.Write(0); w.Write(-1); w.Write(sampleSize);
            w.Write(0); w.Write(0);
            return length;
        }

        void Tag(string s) { foreach (char c in s) w.Write((byte)c); }
        long Hole() { long at = w.BaseStream.Position; w.Write(0); return at; }

        void Patch(long at, long value)
        {
            long back = w.BaseStream.Position;
            w.BaseStream.Position = at;
            w.Write((uint)value);
            w.BaseStream.Position = back;
        }

        void Close(long sizeAt) { Patch(sizeAt, w.BaseStream.Position - sizeAt - 4); }

        void Chunk(string id, byte[] data, int length)
        {
            long at = w.BaseStream.Position;
            Tag(id); w.Write(length);
            w.Write(data, 0, length);
            if ((length & 1) == 1) w.Write((byte)0);
            uint fourcc = (uint)(id[0] | (id[1] << 8) | (id[2] << 16) | (id[3] << 24));
            index.Add(new[] { fourcc, length > 0 ? 0x10u : 0u, (uint)(at - moviStart), (uint)length });
            if (length > maxChunk) maxChunk = length;
        }

        // Frames arrive unevenly; empty chunks repeat the previous picture so timing stays right.
        public void Video(byte[] jpeg)
        {
            if (closed) return;
            long due = clock.ElapsedMilliseconds * Fps / 1000 + 1;
            if (due <= frames) return;
            while (frames < due - 1) { Chunk("00dc", jpeg, frames == 0 ? jpeg.Length : 0); frames++; }
            Chunk("00dc", jpeg, jpeg.Length);
            frames++;
        }

        public void Audio(byte[] pcm)
        {
            if (closed) return;
            Chunk("01wb", pcm, pcm.Length);
            audioBytes += pcm.Length;
        }

        public void Dispose()
        {
            if (closed) return;
            closed = true;
            Close(moviSize);
            Tag("idx1"); w.Write(index.Count * 16);
            foreach (var e in index) foreach (uint v in e) w.Write(v);
            Patch(riffSize, w.BaseStream.Length - 8);
            Patch(totalFrames, frames);
            Patch(videoLength, frames);
            Patch(audioLength, audioBytes / 2);
            w.Dispose();
        }
    }
}
