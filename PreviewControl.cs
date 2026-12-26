using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace UniversalCut
{
    public sealed class PreviewControl : Control
    {
        private ProcessedJob _job;
        private bool _showTravel = true;

        public PreviewControl()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.UserPaint, true);
            BackColor = Color.FromArgb(18, 22, 29);
        }

        public void SetJob(ProcessedJob job, bool showTravel)
        {
            _job = job;
            _showTravel = showTravel;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);

            int pad = 28;
            int w = Math.Max(10, ClientSize.Width - pad * 2);
            int h = Math.Max(10, ClientSize.Height - pad * 2);

            if (_job == null || _job.Paths.Count == 0)
            {
                using (Brush b = new SolidBrush(Color.FromArgb(130, 145, 165)))
                using (Font f = new Font("Segoe UI", 9.5f))
                {
                    StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString("Load paths from CorelDRAW\nor open a .PLT / .SVG file to preview",
                        f, b, new RectangleF(0, 0, ClientSize.Width, ClientSize.Height), sf);
                }
                return;
            }

            double jw = Math.Max(1.0, _job.WidthMm);
            double jh = Math.Max(1.0, _job.HeightMm);
            double scale = Math.Min(w / jw, h / jh);
            float drawW = (float)(jw * scale);
            float drawH = (float)(jh * scale);
            float ox = pad + (w - drawW) * 0.5f;
            float oy = pad + (h - drawH) * 0.5f;

            // Background sheet grid (every 10 mm or scaled)
            double stepMm = 10.0;
            if (Math.Max(jw, jh) > 400) stepMm = 50.0;
            else if (Math.Max(jw, jh) > 200) stepMm = 20.0;

            using (Pen gridPen = new Pen(Color.FromArgb(32, 40, 52), 1f))
            {
                for (double gx = 0; gx <= jw + 0.01; gx += stepMm)
                {
                    float sx = ox + (float)(gx * scale);
                    g.DrawLine(gridPen, sx, oy, sx, oy + drawH);
                }
                for (double gy = 0; gy <= jh + 0.01; gy += stepMm)
                {
                    float sy = oy + drawH - (float)(gy * scale);
                    g.DrawLine(gridPen, ox, sy, ox + drawW, sy);
                }
            }

            // Job bounding box
            using (Pen boxPen = new Pen(Color.FromArgb(80, 96, 120), 1f))
            {
                boxPen.DashStyle = DashStyle.Dash;
                g.DrawRectangle(boxPen, ox, oy, drawW, drawH);
            }

            // Travel moves (pen-up dashed)
            if (_showTravel)
            {
                using (Pen trPen = new Pen(Color.FromArgb(90, 239, 68, 68), 1f))
                {
                    trPen.DashStyle = DashStyle.Dot;
                    PointF cur = new PointF(ox, oy + drawH);
                    foreach (CutPath p in _job.Paths)
                    {
                        if (p.Points.Count < 2) continue;
                        PointF p0 = new PointF(
                            ox + (float)(p.Points[0].X * scale),
                            oy + drawH - (float)(p.Points[0].Y * scale));
                        g.DrawLine(trPen, cur, p0);
                        PointD last = p.Points[p.Points.Count - 1];
                        cur = new PointF(ox + (float)(last.X * scale), oy + drawH - (float)(last.Y * scale));
                    }
                }
            }

            // Cut paths
            using (Pen cutPen = new Pen(Color.FromArgb(56, 189, 248), 1.6f))
            {
                foreach (CutPath p in _job.Paths)
                {
                    if (p.Points.Count < 2) continue;
                    PointF[] pts = new PointF[p.Points.Count];
                    for (int i = 0; i < p.Points.Count; i++)
                    {
                        pts[i] = new PointF(
                            ox + (float)(p.Points[i].X * scale),
                            oy + drawH - (float)(p.Points[i].Y * scale));
                    }
                    g.DrawLines(cutPen, pts);
                }
            }

            // Origin (0,0) marker at bottom-left
            float zx = ox;
            float zy = oy + drawH;
            using (Pen orgPen = new Pen(Color.FromArgb(34, 197, 94), 2f))
            {
                g.DrawLine(orgPen, zx - 6, zy, zx + 14, zy);
                g.DrawLine(orgPen, zx, zy + 6, zx, zy - 14);
                g.FillEllipse(Brushes.LimeGreen, zx - 3, zy - 3, 6, 6);
            }

            // Dimension labels
            using (Font f = new Font("Segoe UI", 8f))
            using (Brush txt = new SolidBrush(Color.FromArgb(180, 195, 215)))
            {
                string dimText = string.Format("{0:0.1} mm \u00d7 {1:0.1} mm  |  {2} paths  |  Cut: {3:0.2} m",
                    _job.WidthMm, _job.HeightMm, _job.Paths.Count, _job.CutLengthMm / 1000.0);
                g.DrawString(dimText, f, txt, 8, 6);
            }
        }
    }
}
