using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using BimChecker.Core.Review;

namespace BimChecker.AddinUi
{
    /// <summary>
    /// Draws review markups on a splash screen / title block picture: a red circle around each wrong field,
    /// its comment number, and the correct value beside it. The picture's edges must be the title block's extents.
    /// </summary>
    public static class MarkupPicture
    {
        public static byte[] Draw(byte[] png, IEnumerable<ReviewItem> items)
        {
            using var input = new MemoryStream(png);
            using var source = new Bitmap(input);
            using var bitmap = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.DrawImage(source, 0, 0, source.Width, source.Height);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                float scale = Math.Max(1f, bitmap.Width / 1000f);
                using var pen = new Pen(Color.FromArgb(230, 220, 20, 20), 3f * scale);
                using var dashed = new Pen(Color.FromArgb(230, 220, 20, 20), 3f * scale) { DashStyle = DashStyle.Dash };
                using var red = new SolidBrush(Color.FromArgb(235, 200, 16, 16));
                using var white = new SolidBrush(Color.White);
                using var paper = new SolidBrush(Color.FromArgb(235, 255, 255, 255));
                using var numberFont = new Font("Segoe UI", 9f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
                using var noteFont = new Font("Segoe UI", 11f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
                var taken = new List<RectangleF>();

                foreach (var item in items.Where(i => i.Markup is not null))
                {
                    var b = item.Markup!.Box;
                    var r = new RectangleF((float)(b.X * bitmap.Width), (float)(b.Y * bitmap.Height),
                        Math.Max(8f, (float)(b.W * bitmap.Width)), Math.Max(8f, (float)(b.H * bitmap.Height)));
                    var ring = RectangleF.Inflate(r, Math.Max(4f * scale, r.Width * 0.08f), Math.Max(4f * scale, r.Height * 0.35f));
                    // A position read from the model gets a solid ring; a typical template position a dashed one.
                    g.DrawEllipse(b.Approximate ? dashed : pen, ring);

                    var n = item.Number.ToString();
                    var d = 18f * scale;
                    var badge = new RectangleF(ring.Left - d * 0.4f, ring.Top - d * 0.6f, d, d);
                    g.FillEllipse(red, badge);
                    var ns = g.MeasureString(n, numberFont);
                    g.DrawString(n, numberFont, white, badge.X + (d - ns.Width) / 2, badge.Y + (d - ns.Height) / 2);

                    var note = item.Markup.Note;
                    if (string.IsNullOrEmpty(note)) continue;
                    var size = g.MeasureString(note, noteFont, (int)(bitmap.Width * 0.45f));
                    // Beside the ring: above it, or below when there is no room above; kept inside the picture and off other notes.
                    var at = new PointF(Math.Min(ring.Left, bitmap.Width - size.Width - 4), ring.Top - size.Height - 4 * scale);
                    if (at.Y < 0) at.Y = ring.Bottom + 4 * scale;
                    var box = new RectangleF(at, size);
                    for (int i = 0; i < 6 && taken.Any(t => t.IntersectsWith(box)); i++) box.Offset(0, -(size.Height + 2 * scale));
                    if (box.Top < 0) box.Location = new PointF(box.X, ring.Bottom + 4 * scale);
                    taken.Add(box);
                    g.FillRectangle(paper, RectangleF.Inflate(box, 3 * scale, 2 * scale));
                    g.DrawString(note, noteFont, red, box);
                }
            }
            using var output = new MemoryStream();
            bitmap.Save(output, ImageFormat.Png);
            return output.ToArray();
        }
    }
}
