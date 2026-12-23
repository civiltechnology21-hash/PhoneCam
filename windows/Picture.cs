using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace PhoneCam
{
    static class Picture
    {
        // Draws source into target keeping its shape, with black bars if needed.
        public static void Fit(Bitmap source, Bitmap target)
        {
            using (var g = Graphics.FromImage(target))
            {
                g.Clear(Color.Black);
                g.InterpolationMode = InterpolationMode.Bilinear;
                float s = Math.Min((float)target.Width / source.Width, (float)target.Height / source.Height);
                float w = source.Width * s, h = source.Height * s;
                g.DrawImage(source, (target.Width - w) / 2, (target.Height - h) / 2, w, h);
            }
        }

        // turns: quarter turns clockwise. brightness: -100..100 (software, on the PC).
        public static Bitmap Process(byte[] jpeg, int turns, bool mirror, int brightness)
        {
            Bitmap result;
            using (var stream = new MemoryStream(jpeg))
            using (var source = Image.FromStream(stream))
            {
                result = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(result))
                using (var attributes = new ImageAttributes())
                {
                    float gain = 1f + brightness / 100f;
                    var matrix = new ColorMatrix();
                    matrix.Matrix00 = matrix.Matrix11 = matrix.Matrix22 = gain;
                    attributes.SetColorMatrix(matrix);
                    g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height),
                        0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
                }
            }
            if (turns > 0) result.RotateFlip((RotateFlipType)turns);
            if (mirror) result.RotateFlip(RotateFlipType.RotateNoneFlipX);
            return result;
        }

        public static byte[] ToJpeg(Bitmap image)
        {
            ImageCodecInfo codec = null;
            foreach (var c in ImageCodecInfo.GetImageEncoders())
                if (c.FormatID == ImageFormat.Jpeg.Guid) codec = c;
            using (var parameters = new EncoderParameters(1))
            using (var stream = new MemoryStream())
            {
                parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 93L);
                image.Save(stream, codec, parameters);
                return stream.ToArray();
            }
        }
    }
}
