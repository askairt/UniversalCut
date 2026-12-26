using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;

namespace UniversalCut
{
    public static class FileImporters
    {
        public static CutJob LoadFile(string path, double flatnessMm)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            if (ext == ".svg") return LoadSvg(path, flatnessMm);
            return LoadPlt(path);
        }

        public static CutJob LoadPlt(string path)
        {
            string raw = File.ReadAllText(path);
            Regex rx = new Regex(@"(PU|PD)(-?\d+(?:\.\d+)?)[,\s]+(-?\d+(?:\.\d+)?);", RegexOptions.IgnoreCase);
            MatchCollection matches = rx.Matches(raw);
            if (matches.Count == 0)
                throw new InvalidOperationException("No HPGL PU/PD commands found in " + Path.GetFileName(path));

            CutJob job = new CutJob { SourceName = Path.GetFileName(path) };
            CutPath current = null;

            foreach (Match m in matches)
            {
                string cmd = m.Groups[1].Value.ToUpperInvariant();
                double xMm = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / CutProcessor.UnitsPerMm;
                double yMm = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) / CutProcessor.UnitsPerMm;

                if (cmd == "PU")
                {
                    if (current != null && current.Points.Count >= 2)
                        job.Paths.Add(current);
                    current = new CutPath();
                    current.Points.Add(new PointD(xMm, yMm));
                }
                else
                {
                    if (current == null) current = new CutPath();
                    current.Points.Add(new PointD(xMm, yMm));
                }
            }

            if (current != null && current.Points.Count >= 2)
                job.Paths.Add(current);

            if (job.Paths.Count == 0)
                throw new InvalidOperationException("No valid cut paths found in " + Path.GetFileName(path));

            return job;
        }

        public static CutJob LoadSvg(string path, double flatnessMm)
        {
            if (flatnessMm < 0.01) flatnessMm = 0.01;

            XmlDocument doc = new XmlDocument();
            doc.XmlResolver = null;
            doc.Load(path);

            XmlElement root = doc.DocumentElement;
            if (root == null) throw new InvalidOperationException("Invalid SVG document.");

            double scaleToMm = 25.4 / 96.0; // standard CSS/SVG px -> mm
            double viewH = 0;
            string vbAttr = root.GetAttribute("viewBox");
            string hAttr = root.GetAttribute("height");
            string wAttr = root.GetAttribute("width");

            double vbW = 0, vbH = 0;
            if (!string.IsNullOrEmpty(vbAttr))
            {
                double[] vb = ParseNumbers(vbAttr);
                if (vb.Length == 4)
                {
                    vbW = vb[2];
                    vbH = vb[3];
                    viewH = vbH;
                }
            }

            double physW = ParseLengthMm(wAttr);
            double physH = ParseLengthMm(hAttr);
            if (physW > 0 && vbW > 0) scaleToMm = physW / vbW;
            else if (physH > 0 && vbH > 0) scaleToMm = physH / vbH;
            if (viewH <= 0 && physH > 0) viewH = physH / scaleToMm;

            CutJob job = new CutJob { SourceName = Path.GetFileName(path) };
            Affine identity = Affine.Identity;
            WalkSvgNode(root, identity, flatnessMm, scaleToMm, viewH, job.Paths);

            if (job.Paths.Count == 0)
                throw new InvalidOperationException("No vector paths found in SVG.");

            return job;
        }

        private static void WalkSvgNode(
            XmlNode node, Affine parentXform, double flatnessMm, double scaleToMm, double viewH, List<CutPath> output)
        {
            if (node.NodeType != XmlNodeType.Element) return;
            XmlElement el = (XmlElement)node;
            string tag = (el.LocalName ?? "").ToLowerInvariant();
            if (tag == "defs" || tag == "clippath" || tag == "mask" || tag == "style" || tag == "title" || tag == "desc")
                return;

            Affine xf = parentXform;
            string tf = el.GetAttribute("transform");
            if (!string.IsNullOrEmpty(tf))
                xf = Affine.Multiply(parentXform, ParseTransform(tf));

            if (tag == "path")
            {
                string d = el.GetAttribute("d");
                if (!string.IsNullOrEmpty(d))
                    ParseSvgPath(d, xf, flatnessMm / scaleToMm, scaleToMm, viewH, output);
            }
            else if (tag == "rect")
            {
                double x = ParseNum(el.GetAttribute("x"), 0);
                double y = ParseNum(el.GetAttribute("y"), 0);
                double w = ParseNum(el.GetAttribute("width"), 0);
                double h = ParseNum(el.GetAttribute("height"), 0);
                if (w > 0 && h > 0)
                {
                    CutPath p = new CutPath { Closed = true };
                    p.Points.Add(ToMm(xf.Apply(x, y), scaleToMm, viewH));
                    p.Points.Add(ToMm(xf.Apply(x + w, y), scaleToMm, viewH));
                    p.Points.Add(ToMm(xf.Apply(x + w, y + h), scaleToMm, viewH));
                    p.Points.Add(ToMm(xf.Apply(x, y + h), scaleToMm, viewH));
                    p.Points.Add(p.Points[0]);
                    output.Add(p);
                }
            }
            else if (tag == "line")
            {
                double x1 = ParseNum(el.GetAttribute("x1"), 0);
                double y1 = ParseNum(el.GetAttribute("y1"), 0);
                double x2 = ParseNum(el.GetAttribute("x2"), 0);
                double y2 = ParseNum(el.GetAttribute("y2"), 0);
                CutPath p = new CutPath();
                p.Points.Add(ToMm(xf.Apply(x1, y1), scaleToMm, viewH));
                p.Points.Add(ToMm(xf.Apply(x2, y2), scaleToMm, viewH));
                output.Add(p);
            }
            else if (tag == "polyline" || tag == "polygon")
            {
                double[] nums = ParseNumbers(el.GetAttribute("points"));
                if (nums.Length >= 4)
                {
                    CutPath p = new CutPath { Closed = (tag == "polygon") };
                    for (int i = 0; i + 1 < nums.Length; i += 2)
                        p.Points.Add(ToMm(xf.Apply(nums[i], nums[i + 1]), scaleToMm, viewH));
                    if (p.Closed && p.Points.Count > 1) p.Points.Add(p.Points[0]);
                    output.Add(p);
                }
            }
            else if (tag == "circle" || tag == "ellipse")
            {
                double cx = ParseNum(el.GetAttribute("cx"), 0);
                double cy = ParseNum(el.GetAttribute("cy"), 0);
                double rx = tag == "circle" ? ParseNum(el.GetAttribute("r"), 0) : ParseNum(el.GetAttribute("rx"), 0);
                double ry = tag == "circle" ? rx : ParseNum(el.GetAttribute("ry"), 0);
                if (rx > 0 && ry > 0)
                {
                    int segs = Math.Max(24, (int)Math.Ceiling(Math.PI * 2 * Math.Max(rx, ry) * scaleToMm / 0.5));
                    if (segs > 180) segs = 180;
                    CutPath p = new CutPath { Closed = true };
                    for (int i = 0; i <= segs; i++)
                    {
                        double a = 2.0 * Math.PI * i / segs;
                        p.Points.Add(ToMm(xf.Apply(cx + rx * Math.Cos(a), cy + ry * Math.Sin(a)), scaleToMm, viewH));
                    }
                    output.Add(p);
                }
            }

            foreach (XmlNode child in el.ChildNodes)
                WalkSvgNode(child, xf, flatnessMm, scaleToMm, viewH, output);
        }

        private static PointD ToMm(PointD svgPt, double scaleToMm, double viewH)
        {
            double y = viewH > 0 ? (viewH - svgPt.Y) : -svgPt.Y;
            return new PointD(svgPt.X * scaleToMm, y * scaleToMm);
        }

        private static void ParseSvgPath(
            string d, Affine xf, double tolSvg, double scaleToMm, double viewH, List<CutPath> output)
        {
            Regex tokenRx = new Regex(@"[MmZzLlHhVvCcSsQqTt]|[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?");
            MatchCollection toks = tokenRx.Matches(d);
            int idx = 0;
            char cmd = ' ';
            double cx = 0, cy = 0, sx = 0, sy = 0;
            double lastCtrlX = 0, lastCtrlY = 0;
            char prevCmd = ' ';
            CutPath cur = null;

            while (idx < toks.Count)
            {
                string t = toks[idx].Value;
                if (t.Length == 1 && char.IsLetter(t[0]))
                {
                    cmd = t[0];
                    idx++;
                }

                bool rel = char.IsLower(cmd);
                char u = char.ToUpperInvariant(cmd);

                if (u == 'Z')
                {
                    if (cur != null && cur.Points.Count >= 2)
                    {
                        cur.Closed = true;
                        cur.Points.Add(ToMm(xf.Apply(sx, sy), scaleToMm, viewH));
                        output.Add(cur);
                    }
                    cx = sx; cy = sy;
                    cur = null;
                    prevCmd = cmd;
                    continue;
                }

                if (u == 'M')
                {
                    if (idx + 1 >= toks.Count) break;
                    double x = ReadNext(toks, ref idx) + (rel ? cx : 0);
                    double y = ReadNext(toks, ref idx) + (rel ? cy : 0);
                    if (cur != null && cur.Points.Count >= 2) output.Add(cur);
                    cur = new CutPath();
                    cur.Points.Add(ToMm(xf.Apply(x, y), scaleToMm, viewH));
                    cx = sx = x; cy = sy = y;
                    prevCmd = cmd;
                    cmd = rel ? 'l' : 'L';
                }
                else if (u == 'L')
                {
                    if (idx + 1 >= toks.Count) break;
                    double x = ReadNext(toks, ref idx) + (rel ? cx : 0);
                    double y = ReadNext(toks, ref idx) + (rel ? cy : 0);
                    if (cur == null) { cur = new CutPath(); cur.Points.Add(ToMm(xf.Apply(cx, cy), scaleToMm, viewH)); }
                    cur.Points.Add(ToMm(xf.Apply(x, y), scaleToMm, viewH));
                    cx = x; cy = y;
                    prevCmd = cmd;
                }
                else if (u == 'H')
                {
                    if (idx >= toks.Count) break;
                    double x = ReadNext(toks, ref idx) + (rel ? cx : 0);
                    if (cur == null) cur = new CutPath();
                    cur.Points.Add(ToMm(xf.Apply(x, cy), scaleToMm, viewH));
                    cx = x;
                    prevCmd = cmd;
                }
                else if (u == 'V')
                {
                    if (idx >= toks.Count) break;
                    double y = ReadNext(toks, ref idx) + (rel ? cy : 0);
                    if (cur == null) cur = new CutPath();
                    cur.Points.Add(ToMm(xf.Apply(cx, y), scaleToMm, viewH));
                    cy = y;
                    prevCmd = cmd;
                }
                else if (u == 'C')
                {
                    if (idx + 5 >= toks.Count) break;
                    double x1 = ReadNext(toks, ref idx) + (rel ? cx : 0);
                    double y1 = ReadNext(toks, ref idx) + (rel ? cy : 0);
                    double x2 = ReadNext(toks, ref idx) + (rel ? cx : 0);
                    double y2 = ReadNext(toks, ref idx) + (rel ? cy : 0);
                    double x = ReadNext(toks, ref idx) + (rel ? cx : 0);
                    double y = ReadNext(toks, ref idx) + (rel ? cy : 0);
                    if (cur == null) { cur = new CutPath(); cur.Points.Add(ToMm(xf.Apply(cx, cy), scaleToMm, viewH)); }
                    FlattenCubic(new PointD(cx, cy), new PointD(x1, y1), new PointD(x2, y2), new PointD(x, y),
                        tolSvg, xf, scaleToMm, viewH, cur.Points, 0);
                    lastCtrlX = x2; lastCtrlY = y2;
                    cx = x; cy = y;
                    prevCmd = cmd;
                }
                else if (u == 'S')
                {
                    if (idx + 3 >= toks.Count) break;
                    double x1 = (char.ToUpperInvariant(prevCmd) == 'C' || char.ToUpperInvariant(prevCmd) == 'S')
                        ? (2 * cx - lastCtrlX) : cx;
                    double y1 = (char.ToUpperInvariant(prevCmd) == 'C' || char.ToUpperInvariant(prevCmd) == 'S')
                        ? (2 * cy - lastCtrlY) : cy;
                    double x2 = ReadNext(toks, ref idx) + (rel ? cx : 0);
                    double y2 = ReadNext(toks, ref idx) + (rel ? cy : 0);
                    double x = ReadNext(toks, ref idx) + (rel ? cx : 0);
                    double y = ReadNext(toks, ref idx) + (rel ? cy : 0);
                    if (cur == null) { cur = new CutPath(); cur.Points.Add(ToMm(xf.Apply(cx, cy), scaleToMm, viewH)); }
                    FlattenCubic(new PointD(cx, cy), new PointD(x1, y1), new PointD(x2, y2), new PointD(x, y),
                        tolSvg, xf, scaleToMm, viewH, cur.Points, 0);
                    lastCtrlX = x2; lastCtrlY = y2;
                    cx = x; cy = y;
                    prevCmd = cmd;
                }
                else if (u == 'Q')
                {
                    if (idx + 3 >= toks.Count) break;
                    double qx = ReadNext(toks, ref idx) + (rel ? cx : 0);
                    double qy = ReadNext(toks, ref idx) + (rel ? cy : 0);
                    double x = ReadNext(toks, ref idx) + (rel ? cx : 0);
                    double y = ReadNext(toks, ref idx) + (rel ? cy : 0);
                    // Elevate quadratic to cubic
                    PointD c1 = new PointD(cx + (2.0 / 3.0) * (qx - cx), cy + (2.0 / 3.0) * (qy - cy));
                    PointD c2 = new PointD(x + (2.0 / 3.0) * (qx - x), y + (2.0 / 3.0) * (qy - y));
                    if (cur == null) { cur = new CutPath(); cur.Points.Add(ToMm(xf.Apply(cx, cy), scaleToMm, viewH)); }
                    FlattenCubic(new PointD(cx, cy), c1, c2, new PointD(x, y), tolSvg, xf, scaleToMm, viewH, cur.Points, 0);
                    lastCtrlX = qx; lastCtrlY = qy;
                    cx = x; cy = y;
                    prevCmd = cmd;
                }
                else
                {
                    idx++;
                }
            }

            if (cur != null && cur.Points.Count >= 2)
                output.Add(cur);
        }

        private static void FlattenCubic(
            PointD p0, PointD p1, PointD p2, PointD p3, double tol,
            Affine xf, double scaleToMm, double viewH, List<PointD> outPts, int depth)
        {
            if (depth >= 10 || Math.Max(PtLineDist(p1, p0, p3), PtLineDist(p2, p0, p3)) <= tol)
            {
                outPts.Add(ToMm(xf.Apply(p3.X, p3.Y), scaleToMm, viewH));
                return;
            }
            PointD p01 = Mid(p0, p1), p12 = Mid(p1, p2), p23 = Mid(p2, p3);
            PointD p012 = Mid(p01, p12), p123 = Mid(p12, p23);
            PointD p0123 = Mid(p012, p123);
            FlattenCubic(p0, p01, p012, p0123, tol, xf, scaleToMm, viewH, outPts, depth + 1);
            FlattenCubic(p0123, p123, p23, p3, tol, xf, scaleToMm, viewH, outPts, depth + 1);
        }

        private static PointD Mid(PointD a, PointD b) { return new PointD((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5); }

        private static double PtLineDist(PointD p, PointD a, PointD b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-9) return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
            return Math.Abs(dy * p.X - dx * p.Y + b.X * a.Y - b.Y * a.X) / len;
        }

        private static double ReadNext(MatchCollection toks, ref int idx)
        {
            double v = double.Parse(toks[idx].Value, CultureInfo.InvariantCulture);
            idx++;
            return v;
        }

        private static double[] ParseNumbers(string s)
        {
            if (string.IsNullOrEmpty(s)) return new double[0];
            MatchCollection ms = Regex.Matches(s, @"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?");
            double[] arr = new double[ms.Count];
            for (int i = 0; i < ms.Count; i++)
                arr[i] = double.Parse(ms[i].Value, CultureInfo.InvariantCulture);
            return arr;
        }

        private static double ParseNum(string s, double def)
        {
            double v;
            if (!string.IsNullOrEmpty(s) && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                return v;
            return def;
        }

        private static double ParseLengthMm(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            Match m = Regex.Match(s.Trim(), @"^([-+]?\d*\.?\d+)\s*(mm|cm|in|pt|px)?$", RegexOptions.IgnoreCase);
            if (!m.Success) return 0;
            double val = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            string unit = m.Groups[2].Value.ToLowerInvariant();
            switch (unit)
            {
                case "mm": return val;
                case "cm": return val * 10.0;
                case "in": return val * 25.4;
                case "pt": return val * 25.4 / 72.0;
                default: return val * 25.4 / 96.0;
            }
        }

        private static Affine ParseTransform(string tf)
        {
            Affine res = Affine.Identity;
            foreach (Match m in Regex.Matches(tf, @"(matrix|translate|scale|rotate)\s*\(([^)]*)\)", RegexOptions.IgnoreCase))
            {
                string fn = m.Groups[1].Value.ToLowerInvariant();
                double[] n = ParseNumbers(m.Groups[2].Value);
                Affine cur = Affine.Identity;
                if (fn == "matrix" && n.Length == 6)
                {
                    cur = new Affine(n[0], n[1], n[2], n[3], n[4], n[5]);
                }
                else if (fn == "translate" && n.Length >= 1)
                {
                    cur = new Affine(1, 0, 0, 1, n[0], n.Length >= 2 ? n[1] : 0);
                }
                else if (fn == "scale" && n.Length >= 1)
                {
                    cur = new Affine(n[0], 0, 0, n.Length >= 2 ? n[1] : n[0], 0, 0);
                }
                else if (fn == "rotate" && n.Length >= 1)
                {
                    double rad = n[0] * Math.PI / 180.0;
                    double c = Math.Cos(rad), s = Math.Sin(rad);
                    cur = new Affine(c, s, -s, c, 0, 0);
                }
                res = Affine.Multiply(res, cur);
            }
            return res;
        }

        private struct Affine
        {
            public double A, B, C, D, E, F;
            public Affine(double a, double b, double c, double d, double e, double f)
            { A = a; B = b; C = c; D = d; E = e; F = f; }
            public static Affine Identity { get { return new Affine(1, 0, 0, 1, 0, 0); } }
            public static Affine Multiply(Affine m1, Affine m2)
            {
                return new Affine(
                    m1.A * m2.A + m1.C * m2.B,
                    m1.B * m2.A + m1.D * m2.B,
                    m1.A * m2.C + m1.C * m2.D,
                    m1.B * m2.C + m1.D * m2.D,
                    m1.A * m2.E + m1.C * m2.F + m1.E,
                    m1.B * m2.E + m1.D * m2.F + m1.F);
            }
            public PointD Apply(double x, double y)
            {
                return new PointD(A * x + C * y + E, B * x + D * y + F);
            }
        }
    }
}
