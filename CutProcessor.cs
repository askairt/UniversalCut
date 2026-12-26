using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace UniversalCut
{
    public static class CutProcessor
    {
        // Standard HPGL scale: 1016 units/inch = 40 units/mm.
        public const double UnitsPerMm = 40.0;

        public static ProcessedJob Process(CutJob job, AppSettings s)
        {
            if (job == null || job.Paths.Count == 0)
                throw new InvalidOperationException("No cut paths loaded.");

            double rawMinX, rawMinY, rawMaxX, rawMaxY;
            job.ComputeRawBounds(out rawMinX, out rawMinY, out rawMaxX, out rawMaxY);

            double bMinX = job.HasBoundsOverride ? Math.Min(rawMinX, job.BoundMinX) : rawMinX;
            double bMaxX = job.HasBoundsOverride ? Math.Max(rawMaxX, job.BoundMaxX) : rawMaxX;
            double bMinY = job.HasBoundsOverride ? Math.Min(rawMinY, job.BoundMinY) : rawMinY;
            double bMaxY = job.HasBoundsOverride ? Math.Max(rawMaxY, job.BoundMaxY) : rawMaxY;

            if (!job.HasBoundsOverride && s.MarginMm > 0)
            {
                bMinX -= s.MarginMm;
                bMaxX += s.MarginMm;
                bMinY -= s.MarginMm;
                bMaxY += s.MarginMm;
            }

            double rawW = Math.Max(0.0, bMaxX - bMinX);
            double rawH = Math.Max(0.0, bMaxY - bMinY);

            // Keep uncalibrated registration mark span for TB25 so the laser always
            // finds the exact printed corner marks while calibration adjusts only cut paths.
            double scanW = s.Rotate90 ? rawH : rawW;
            double scanH = s.Rotate90 ? rawW : rawH;
            double scaleX = Math.Max(0.5, Math.Min(1.5, s.CalibScaleXPct / 100.0));
            double scaleY = Math.Max(0.5, Math.Min(1.5, s.CalibScaleYPct / 100.0));

            // Transform paths into local [0..W, 0..H] mm space (apply Rotate/Mirror/Calibration/Offset)
            List<CutPath> transformed = new List<CutPath>(job.Paths.Count);
            foreach (CutPath src in job.Paths)
            {
                if (src.Points.Count < 2) continue;
                CutPath dst = new CutPath();
                dst.Closed = src.Closed;

                foreach (PointD pt in src.Points)
                {
                    double x = pt.X - bMinX;
                    double y = pt.Y - bMinY;
                    double w = rawW;
                    double h = rawH;

                    if (s.MirrorX) x = w - x;
                    if (s.MirrorY) y = h - y;

                    if (s.Rotate90)
                    {
                        double nx = y;
                        double ny = w - x;
                        x = nx;
                        y = ny;
                    }

                    x = x * scaleX + s.OffsetXMm + s.CalibOffsetXMm;
                    y = y * scaleY + s.OffsetYMm + s.CalibOffsetYMm;
                    dst.Points.Add(new PointD(x, y));
                }

                // Auto-detect closure if flag wasn't explicitly set
                if (!dst.Closed && dst.Points.Count >= 3)
                {
                    PointD a = dst.Points[0];
                    PointD b = dst.Points[dst.Points.Count - 1];
                    if (Dist(a, b) <= 0.05) dst.Closed = true;
                }

                if (s.EnableClosedOvercut && dst.Closed && s.ClosedOvercutMm > 0.001)
                {
                    ApplyClosedOvercut(dst, s.ClosedOvercutMm);
                }

                if (s.EnableBladeOffset && s.BladeOffsetMm > 0.001)
                {
                    dst = ApplyBladeOffset(dst, s.BladeOffsetMm);
                }

                if (dst.Points.Count >= 2)
                    transformed.Add(dst);
            }

            double finalW = scanW * scaleX + Math.Max(0.0, s.OffsetXMm + s.CalibOffsetXMm);
            double finalH = scanH * scaleY + Math.Max(0.0, s.OffsetYMm + s.CalibOffsetYMm);

            // Recompute tight bounds in case offsets/blade pushed past finalW/H
            double fMinX = 0, fMinY = 0, fMaxX = finalW, fMaxY = finalH;
            foreach (CutPath p in transformed)
            {
                foreach (PointD pt in p.Points)
                {
                    if (pt.X < fMinX) fMinX = pt.X;
                    if (pt.X > fMaxX) fMaxX = pt.X;
                    if (pt.Y < fMinY) fMinY = pt.Y;
                    if (pt.Y > fMaxY) fMaxY = pt.Y;
                }
            }

            // In direct cut mode (no laser marks), shift positive so nothing cuts below (0,0).
            // In TB25 laser mark scan mode, preserve signed calibration nudges relative to Mark 1.
            if (!s.IncludeTbHeader)
            {
                double shiftX = fMinX < 0 ? -fMinX : 0;
                double shiftY = fMinY < 0 ? -fMinY : 0;
                if (shiftX > 0 || shiftY > 0)
                {
                    foreach (CutPath p in transformed)
                    {
                        for (int i = 0; i < p.Points.Count; i++)
                            p.Points[i] = new PointD(p.Points[i].X + shiftX, p.Points[i].Y + shiftY);
                    }
                    fMaxX += shiftX;
                    fMaxY += shiftY;
                }
            }

            double cutLen = 0.0;
            double travelLen = 0.0;
            int totalPts = 0;
            PointD curPen = new PointD(0, 0);

            StringBuilder std = new StringBuilder(transformed.Count * 128);
            std.Append("IN;PA;");
            if (s.IncludeSpeedForce)
            {
                std.AppendFormat(CultureInfo.InvariantCulture, "VS{0};FS{1};",
                    Math.Max(1, s.CutSpeed), Math.Max(1, s.CutForce));
            }
            std.Append("PU0,0;");

            int widthU = Math.Max(1, (int)Math.Round(fMaxX * UnitsPerMm));
            int heightU = Math.Max(1, (int)Math.Round(fMaxY * UnitsPerMm));
            int tbWidthU = Math.Max(1, (int)Math.Round(scanW * UnitsPerMm));
            int tbHeightU = Math.Max(1, (int)Math.Round(scanH * UnitsPerMm));
            int rawMaxXU = (int)Math.Round(bMaxX * UnitsPerMm);
            int rawMinYU = (int)Math.Round(bMinY * UnitsPerMm);

            // Jinka / Kaxing STM32 optical/laser mark scan header:
            // TB25,<mark_X_span>,<mark_Y_span>;CT1;IN;PA;
            // verified directly against CutToolPro.exe (0x26b8 / 0x4bf4 / 0x497b).
            StringBuilder tb = new StringBuilder(transformed.Count * 128);
            tb.AppendFormat(CultureInfo.InvariantCulture, "TB25,{0},{1};CT1;IN;PA;", tbWidthU, tbHeightU);
            if (s.IncludeSpeedForce)
            {
                tb.AppendFormat(CultureInfo.InvariantCulture, "VS{0};FS{1};",
                    Math.Max(1, s.CutSpeed), Math.Max(1, s.CutForce));
            }
            tb.Append("PU0,0;");

            foreach (CutPath p in transformed)
            {
                PointD p0 = p.Points[0];
                travelLen += Dist(curPen, p0);
                int x0 = (int)Math.Round(p0.X * UnitsPerMm);
                int y0 = (int)Math.Round(p0.Y * UnitsPerMm);
                string up = string.Format(CultureInfo.InvariantCulture, "PU{0},{1};PD{0},{1};", x0, y0);
                std.Append(up);
                tb.Append(up);
                totalPts++;

                int lastX = x0, lastY = y0;
                PointD prev = p0;
                for (int i = 1; i < p.Points.Count; i++)
                {
                    PointD pt = p.Points[i];
                    cutLen += Dist(prev, pt);
                    prev = pt;

                    int xi = (int)Math.Round(pt.X * UnitsPerMm);
                    int yi = (int)Math.Round(pt.Y * UnitsPerMm);
                    if (xi == lastX && yi == lastY) continue;
                    string dn = string.Format(CultureInfo.InvariantCulture, "PD{0},{1};", xi, yi);
                    std.Append(dn);
                    tb.Append(dn);
                    lastX = xi;
                    lastY = yi;
                    totalPts++;
                }
                curPen = prev;
            }

            std.Append("PU0,0;!PG;\r\n");
            tb.AppendFormat(CultureInfo.InvariantCulture, "PU{0},0;!PG;\r\n", tbWidthU);

            return new ProcessedJob
            {
                Paths = transformed,
                WidthMm = fMaxX,
                HeightMm = fMaxY,
                WidthUnits = widthU,
                HeightUnits = heightU,
                MaxXUnits = rawMaxXU,
                MinYUnits = rawMinYU,
                PointCount = totalPts,
                CutLengthMm = cutLen,
                TravelLengthMm = travelLen,
                Hpgl = s.IncludeTbHeader ? tb.ToString() : std.ToString(),
                TbHpgl = tb.ToString()
            };
        }

        private static void ApplyClosedOvercut(CutPath path, double overcutMm)
        {
            if (path.Points.Count < 3) return;
            double remaining = overcutMm;
            for (int i = 1; i < path.Points.Count && remaining > 0.001; i++)
            {
                PointD a = path.Points[i - 1];
                PointD b = path.Points[i];
                double segLen = Dist(a, b);
                if (segLen < 1e-6) continue;

                if (segLen <= remaining)
                {
                    path.Points.Add(b);
                    remaining -= segLen;
                }
                else
                {
                    double t = remaining / segLen;
                    path.Points.Add(new PointD(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t));
                    remaining = 0;
                }
            }
        }

        private static CutPath ApplyBladeOffset(CutPath src, double offsetMm)
        {
            // Drag-knife compensation:
            // At each segment transition, extend the exit by `offsetMm` along the incoming
            // tangent, then step smoothly along the swivel arc toward the outgoing direction.
            CutPath dst = new CutPath();
            dst.Closed = src.Closed;
            if (src.Points.Count < 2) return src.Clone();

            List<PointD> pts = src.Points;
            dst.Points.Add(pts[0]);

            for (int i = 1; i < pts.Count - 1; i++)
            {
                PointD a = pts[i - 1];
                PointD b = pts[i];
                PointD c = pts[i + 1];

                double dx1 = b.X - a.X, dy1 = b.Y - a.Y;
                double dx2 = c.X - b.X, dy2 = c.Y - b.Y;
                double len1 = Math.Sqrt(dx1 * dx1 + dy1 * dy1);
                double len2 = Math.Sqrt(dx2 * dx2 + dy2 * dy2);

                if (len1 < 1e-5 || len2 < 1e-5)
                {
                    dst.Points.Add(b);
                    continue;
                }

                double ux1 = dx1 / len1, uy1 = dy1 / len1;
                double ux2 = dx2 / len2, uy2 = dy2 / len2;

                double dot = ux1 * ux2 + uy1 * uy2;
                if (dot > 1.0) dot = 1.0;
                if (dot < -1.0) dot = -1.0;
                double angle = Math.Acos(dot);

                // Only apply corner overcut/swivel on meaningful turns (> ~15 degrees)
                if (angle < 0.26)
                {
                    dst.Points.Add(b);
                    continue;
                }

                // Extend along incoming tangent
                PointD ext = new PointD(b.X + ux1 * offsetMm, b.Y + uy1 * offsetMm);
                dst.Points.Add(ext);

                // Small swivel target onto outgoing tangent
                PointD enter = new PointD(b.X + ux2 * offsetMm, b.Y + uy2 * offsetMm);
                dst.Points.Add(enter);
            }

            // Final point extended by offsetMm along final tangent
            PointD pPrev = pts[pts.Count - 2];
            PointD pLast = pts[pts.Count - 1];
            double fdx = pLast.X - pPrev.X, fdy = pLast.Y - pPrev.Y;
            double flen = Math.Sqrt(fdx * fdx + fdy * fdy);
            if (flen > 1e-5)
            {
                dst.Points.Add(new PointD(pLast.X + (fdx / flen) * offsetMm, pLast.Y + (fdy / flen) * offsetMm));
            }
            else
            {
                dst.Points.Add(pLast);
            }

            return dst;
        }

        public static double Dist(PointD a, PointD b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }
}
