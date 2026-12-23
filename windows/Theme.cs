using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PhoneCam
{
    static class Theme
    {
        public static readonly Color Background = ColorTranslator.FromHtml("#262624");
        public static readonly Color Card = ColorTranslator.FromHtml("#30302e");
        public static readonly Color Border = ColorTranslator.FromHtml("#3d3d3a");
        public static readonly Color Text = ColorTranslator.FromHtml("#faf9f5");
        public static readonly Color Muted = ColorTranslator.FromHtml("#a6a39a");
        public static readonly Color Accent = ColorTranslator.FromHtml("#d97757");
        public static readonly Color AccentLight = ColorTranslator.FromHtml("#e8956f");
        public static readonly Color Danger = ColorTranslator.FromHtml("#e5776b");

        public static Button Button(string text, Color fill)
        {
            var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = fill, ForeColor = Text, Height = 34, Width = 280 };
            b.FlatAppearance.BorderColor = fill == Card ? Border : fill;
            b.FlatAppearance.MouseOverBackColor = AccentLight;
            return b;
        }

        public static ComboBox Combo()
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Card, ForeColor = Text, Width = 280 };
            c.DrawMode = DrawMode.OwnerDrawFixed;
            c.DrawItem += (s, e) =>
            {
                bool selected = (e.State & DrawItemState.Selected) != 0;
                using (var back = new SolidBrush(selected ? Accent : Card)) e.Graphics.FillRectangle(back, e.Bounds);
                if (e.Index >= 0) TextRenderer.DrawText(e.Graphics, c.Items[e.Index].ToString(), c.Font, e.Bounds, Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            };
            return c;
        }

        public static CheckBox Check(string text)
        {
            return new CheckBox { Text = text, ForeColor = Text, AutoSize = true, FlatStyle = FlatStyle.Flat };
        }
    }

    // A themed slider. Changed fires only for user actions.
    class Slider : Control
    {
        int min, max = 100, value;
        public Action<int> Changed;

        public Slider()
        {
            DoubleBuffered = true;
            Size = new Size(280, 24);
        }

        public void Setup(int low, int high, int current)
        {
            min = low;
            max = Math.Max(low, high);
            value = Math.Max(min, Math.Min(max, current));
            Invalidate();
        }

        public int Current() { return value; }

        void Drag(int x)
        {
            float t = Math.Max(0f, Math.Min(1f, (x - 8f) / (Width - 16f)));
            int v = min + (int)Math.Round(t * (double)(max - min));
            if (v == value) return;
            value = v;
            Invalidate();
            if (Changed != null) Changed(v);
        }

        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Drag(e.X); }
        protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Drag(e.X); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float t = max == min ? 0f : (float)(value - min) / (max - min);
            float x = 8 + t * (Width - 16);
            using (var line = new SolidBrush(Theme.Border)) g.FillRectangle(line, 8, Height / 2 - 2, Width - 16, 4);
            using (var bar = new SolidBrush(Enabled ? Theme.Accent : Theme.Muted))
            {
                g.FillRectangle(bar, 8, Height / 2 - 2, x - 8, 4);
                g.FillEllipse(bar, x - 7, Height / 2 - 7, 14, 14);
            }
        }
    }
}
