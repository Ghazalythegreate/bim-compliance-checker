using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using BimChecker.Core.Reference;

namespace BimChecker.AddinUi
{
    /// <summary>Shows the 3D and side view of the selected geometry finding above its text. Hidden when there is none.</summary>
    internal sealed class PicturePanel : Panel
    {
        private GeometryPicture? _picture;

        public PicturePanel() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Color.White; }

        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public GeometryPicture? Picture
        {
            get => _picture;
            set { _picture = value; Visible = value is not null; Fit(); Invalidate(); }
        }

        /// <summary>The two views under each other: the panel beside the findings is narrow.</summary>
        private void Fit()
        {
            var h = Width * 2 * GeometryPicture.Height / (GeometryPicture.Width / 2);
            Height = Math.Max(80, Math.Min(h, (Parent?.Height ?? 400) * 65 / 100));
        }

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            if (Parent is { } p) p.SizeChanged += (s, a) => Fit();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_picture is null || Width < 20 || Height < 20) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            const float half = GeometryPicture.Width / 2f;
            var state = g.Save();
            for (int view = 0; view < 2; view++)
            {
                var area = new RectangleF(0, view * Height / 2f, Width, Height / 2f);
                float scale = Math.Min(area.Width / half, area.Height / GeometryPicture.Height);
                g.Restore(state);
                state = g.Save();
                g.SetClip(area);
                g.TranslateTransform(area.X + (area.Width - half * scale) / 2 - view * half * scale, area.Y + (area.Height - GeometryPicture.Height * scale) / 2);
                g.ScaleTransform(scale, scale);
                foreach (var s in _picture.Strokes)
                {
                    if ((s.X1 + s.X2) / 2 >= half != (view == 1)) continue;
                    using var pen = new Pen(Color.FromArgb(205, ColorTranslator.FromHtml(s.C)), (float)s.W);
                    g.DrawLine(pen, (float)s.X1, (float)s.Y1, (float)s.X2, (float)s.Y2);
                }
            }
            g.Restore(state);
            using var line = new Pen(Color.FromArgb(0xC4, 0xCC, 0xD4));
            g.DrawLine(line, 0, Height / 2f, Width, Height / 2f);
            using var brush = new SolidBrush(Color.FromArgb(0x3E, 0x4C, 0x59));
            g.DrawString("3D view", Font, brush, 6, 4);
            g.DrawString("Side view", Font, brush, 6, Height / 2f + 4);
        }
    }
}
