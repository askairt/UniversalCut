using System;
using System.Collections.Generic;

namespace UniversalCut
{
    public static class CorelCutTools
    {
        private const int CdrCurveSegment = 1;

        public static string AddMarks(AppSettings settings)
        {
            string progId;
            dynamic app = CorelConnector.AttachRunning(settings.PreferredProgId, out progId);
            if (app == null)
                throw new InvalidOperationException("No running CorelDRAW instance detected.");

            try
            {
                dynamic doc = app.ActiveDocument;
                if (doc == null)
                    throw new InvalidOperationException("Please open or create a CorelDRAW document first.");

                int savedUnit = CorelConnector.CdrMillimeter;
                int savedRef = CorelConnector.CdrBottomLeft;
                bool unitChanged = false, refChanged = false, cmdOpen = false;

                try
                {
                    savedUnit = Convert.ToInt32(doc.Unit);
                    savedRef = Convert.ToInt32(doc.ReferencePoint);
                    if (savedUnit != CorelConnector.CdrMillimeter) { doc.Unit = CorelConnector.CdrMillimeter; unitChanged = true; }
                    if (savedRef != CorelConnector.CdrBottomLeft) { doc.ReferencePoint = CorelConnector.CdrBottomLeft; refChanged = true; }

                    dynamic page = doc.ActivePage;
                    dynamic sel = doc.Selection;
                    dynamic target = null;

                    if (sel != null && Convert.ToInt32(sel.Shapes.Count) > 0)
                    {
                        target = sel;
                    }
                    else
                    {
                        dynamic traceLayer = CorelConnector.FindLayer(page, "TraceLayer");
                        if (traceLayer != null && Convert.ToInt32(traceLayer.Shapes.Count) > 0)
                            target = traceLayer.Shapes.All();
                    }

                    if (target == null)
                        throw new InvalidOperationException("Select object(s) in CorelDRAW first (or create a TraceLayer contour).");

                    double left = Convert.ToDouble(target.LeftX);
                    double bottom = Convert.ToDouble(target.BottomY);
                    double right = left + Convert.ToDouble(target.SizeWidth);
                    double top = bottom + Convert.ToDouble(target.SizeHeight);

                    double mSize = Math.Max(1.0, settings.MarkSizeMm);
                    double ox = Math.Max(0.0, settings.MarkOffsetXMm);
                    double oy = Math.Max(0.0, settings.MarkOffsetYMm);
                    double thick = Math.Max(0.5, settings.MarkThicknessMm);

                    double x1 = left - ox;
                    double x2 = right + ox;
                    double y1 = bottom - oy;
                    double y2 = top + oy;

                    doc.BeginCommandGroup("UniversalCut Add Marks");
                    cmdOpen = true;

                    dynamic markLayer = CorelConnector.GetOrCreateLayer(page, "MarkLayer");
                    try { markLayer.Printable = true; } catch { }
                    if (settings.ClearExistingMarks)
                    {
                        try { markLayer.Shapes.All().Delete(); } catch { }
                    }
                    markLayer.Activate();

                    CreateLMark(app, markLayer, "MarkLine1", x1, y1, mSize, mSize, thick);
                    CreateLMark(app, markLayer, "MarkLine2", x2, y1, -mSize, mSize, thick);
                    CreateLMark(app, markLayer, "MarkLine3", x1, y2, mSize, -mSize, thick);
                    CreateLMark(app, markLayer, "MarkLine4", x2, y2, -mSize, -mSize, thick);

                    int extra = 0;
                    if (settings.UseMultiMarks)
                    {
                        int nx = Math.Max(2, settings.MultiMarkXCount);
                        int ny = Math.Max(2, settings.MultiMarkYCount);
                        for (int ix = 1; ix < nx - 1; ix++)
                        {
                            double xm = x1 + (x2 - x1) * ix / (nx - 1);
                            CreateTMark(app, markLayer, "TMarkB_" + ix, xm, y1, mSize, true, thick);
                            CreateTMark(app, markLayer, "TMarkT_" + ix, xm, y2, -mSize, true, thick);
                            extra += 2;
                        }
                        for (int iy = 1; iy < ny - 1; iy++)
                        {
                            double ym = y1 + (y2 - y1) * iy / (ny - 1);
                            CreateTMark(app, markLayer, "TMarkL_" + iy, x1, ym, mSize, false, thick);
                            CreateTMark(app, markLayer, "TMarkR_" + iy, x2, ym, -mSize, false, thick);
                            extra += 2;
                        }
                    }

                    return string.Format("Added 4 L-marks{0} on MarkLayer ({1:0.0} x {2:0.0} mm).",
                        extra > 0 ? (" + " + extra + " T-marks") : "", x2 - x1, y2 - y1);
                }
                finally
                {
                    if (cmdOpen) { try { doc.EndCommandGroup(); } catch { } }
                    if (unitChanged) { try { doc.Unit = savedUnit; } catch { } }
                    if (refChanged) { try { doc.ReferencePoint = savedRef; } catch { } }
                }
            }
            finally
            {
                CorelConnector.SafeRelease(app);
            }
        }

        public static string TraceContour(AppSettings settings)
        {
            string progId;
            dynamic app = CorelConnector.AttachRunning(settings.PreferredProgId, out progId);
            if (app == null)
                throw new InvalidOperationException("No running CorelDRAW instance detected.");

            try
            {
                dynamic doc = app.ActiveDocument;
                if (doc == null)
                    throw new InvalidOperationException("Please open or create a CorelDRAW document first.");

                int savedUnit = CorelConnector.CdrMillimeter;
                int savedRef = CorelConnector.CdrBottomLeft;
                bool unitChanged = false, refChanged = false, cmdOpen = false;

                try
                {
                    savedUnit = Convert.ToInt32(doc.Unit);
                    savedRef = Convert.ToInt32(doc.ReferencePoint);
                    if (savedUnit != CorelConnector.CdrMillimeter) { doc.Unit = CorelConnector.CdrMillimeter; unitChanged = true; }
                    if (savedRef != CorelConnector.CdrBottomLeft) { doc.ReferencePoint = CorelConnector.CdrBottomLeft; refChanged = true; }

                    dynamic selRange = doc.SelectionRange;
                    if (selRange == null || Convert.ToInt32(selRange.Count) == 0)
                        throw new InvalidOperationException("Select the object(s) to trace a contour around.");

                    dynamic page = doc.ActivePage;
                    double offsetMm = Math.Max(0.0, settings.ContourOffsetMm);

                    doc.BeginCommandGroup("UniversalCut Trace Contour");
                    cmdOpen = true;

                    dynamic traceLayer = CorelConnector.GetOrCreateLayer(page, "TraceLayer");
                    // Default print disabled so contour cutlines never print on paper
                    try { traceLayer.Printable = false; } catch { }
                    if (settings.ClearExistingContour)
                    {
                        try { traceLayer.Shapes.All().Delete(); } catch { }
                    }

                    dynamic boundary = selRange.CreateBoundary(0.0, 0.0, true, false);
                    if (boundary == null)
                        throw new InvalidOperationException("CreateBoundary returned null for the selected object(s).");

                    dynamic contourShape = boundary;
                    if (offsetMm > 0.001)
                    {
                        int cornerType = settings.ContourRoundCorners
                            ? CorelConnector.CdrContourCornerRound
                            : CorelConnector.CdrContourCornerBevel;

                        dynamic outlineRed = app.CreateRGBColor(255, 0, 0);
                        dynamic fillColor = app.CreateRGBColor(255, 255, 255);
                        dynamic eff = boundary.CreateContour(
                            CorelConnector.CdrContourOutside, offsetMm, 1, 0,
                            outlineRed, fillColor, fillColor, 0, 0, 2, cornerType, 0.0);

                        dynamic separated = eff.Separate();
                        boundary.Delete();
                        contourShape = separated.FirstShape;
                    }

                    contourShape.MoveToLayer(traceLayer);
                    contourShape.Name = "TraceLine";
                    try { contourShape.Fill.ApplyNoFill(); } catch { }
                    try
                    {
                        dynamic red = app.CreateRGBColor(255, 0, 0);
                        contourShape.Outline.Width = 0.1;
                        contourShape.Outline.Color.CopyAssign(red);
                    }
                    catch { }

                    double w = Convert.ToDouble(contourShape.SizeWidth);
                    double h = Convert.ToDouble(contourShape.SizeHeight);
                    return string.Format("Created contour on TraceLayer ({0:0.0} x {1:0.0} mm, offset {2:0.00} mm).",
                        w, h, offsetMm);
                }
                finally
                {
                    if (cmdOpen) { try { doc.EndCommandGroup(); } catch { } }
                    if (unitChanged) { try { doc.Unit = savedUnit; } catch { } }
                    if (refChanged) { try { doc.ReferencePoint = savedRef; } catch { } }
                }
            }
            finally
            {
                CorelConnector.SafeRelease(app);
            }
        }

        public static string DeleteLayer(AppSettings settings, string layerName)
        {
            string progId;
            dynamic app = CorelConnector.AttachRunning(settings.PreferredProgId, out progId);
            if (app == null)
                throw new InvalidOperationException("No running CorelDRAW instance detected.");

            try
            {
                dynamic doc = app.ActiveDocument;
                if (doc == null)
                    throw new InvalidOperationException("No active document open in CorelDRAW.");

                dynamic lyr = CorelConnector.FindLayer(doc.ActivePage, layerName);
                if (lyr == null) return layerName + " does not exist on the current page.";

                doc.BeginCommandGroup("UniversalCut Delete " + layerName);
                try { lyr.Delete(); }
                finally { try { doc.EndCommandGroup(); } catch { } }
                return "Deleted " + layerName + ".";
            }
            finally
            {
                CorelConnector.SafeRelease(app);
            }
        }

        public static CutJob LoadFromCorel(AppSettings settings, bool contourMode)
        {
            string progId;
            dynamic app = CorelConnector.AttachRunning(settings.PreferredProgId, out progId);
            if (app == null)
                throw new InvalidOperationException("No running CorelDRAW instance detected.");

            try
            {
                dynamic doc = app.ActiveDocument;
                if (doc == null)
                    throw new InvalidOperationException("Please open or create a CorelDRAW document first.");

                int savedUnit = CorelConnector.CdrMillimeter;
                int savedRef = CorelConnector.CdrBottomLeft;
                bool unitChanged = false, refChanged = false;
                bool prevOpt = false;

                try
                {
                    savedUnit = Convert.ToInt32(doc.Unit);
                    savedRef = Convert.ToInt32(doc.ReferencePoint);
                    if (savedUnit != CorelConnector.CdrMillimeter) { doc.Unit = CorelConnector.CdrMillimeter; unitChanged = true; }
                    if (savedRef != CorelConnector.CdrBottomLeft) { doc.ReferencePoint = CorelConnector.CdrBottomLeft; refChanged = true; }

                    dynamic page = doc.ActivePage;
                    dynamic selRange = doc.SelectionRange;
                    dynamic traceLayer = CorelConnector.FindLayer(page, "TraceLayer");
                    dynamic markLayer = CorelConnector.FindLayer(page, "MarkLayer");

                    dynamic targetShapes = null;
                    string srcLabel = Convert.ToString(doc.Name);

                    if (contourMode && settings.AutoCutTraceLayer && traceLayer != null && Convert.ToInt32(traceLayer.Shapes.Count) > 0)
                    {
                        targetShapes = traceLayer.Shapes.All();
                        srcLabel += " [TraceLayer]";
                    }
                    else if (selRange != null && Convert.ToInt32(selRange.Count) > 0)
                    {
                        targetShapes = selRange;
                        srcLabel += " [Selection]";
                    }
                    else if (traceLayer != null && Convert.ToInt32(traceLayer.Shapes.Count) > 0)
                    {
                        targetShapes = traceLayer.Shapes.All();
                        srcLabel += " [TraceLayer]";
                    }

                    if (targetShapes == null)
                        throw new InvalidOperationException("Select object(s) in CorelDRAW (or create a TraceLayer contour).");

                    CutJob job = new CutJob { SourceName = srcLabel };

                    if (contourMode && settings.IncludeMarksBounds && markLayer != null && Convert.ToInt32(markLayer.Shapes.Count) > 0)
                    {
                        dynamic ms = markLayer.Shapes.All();
                        job.HasBoundsOverride = true;
                        job.BoundMinX = Convert.ToDouble(ms.LeftX);
                        job.BoundMinY = Convert.ToDouble(ms.BottomY);
                        job.BoundMaxX = job.BoundMinX + Convert.ToDouble(ms.SizeWidth);
                        job.BoundMaxY = job.BoundMinY + Convert.ToDouble(ms.SizeHeight);
                    }

                    double tol = Math.Max(0.01, Math.Min(1.0, settings.CurveFlatnessMm));
                    try { prevOpt = Convert.ToBoolean(app.Optimization); app.Optimization = true; } catch { }
                    try
                    {
                        ExtractFromRange(targetShapes, tol, job.Paths);
                    }
                    finally
                    {
                        try { app.Optimization = prevOpt; } catch { }
                    }

                    if (job.Paths.Count == 0)
                        throw new InvalidOperationException("No vector paths could be extracted (bitmaps are skipped).");

                    return job;
                }
                finally
                {
                    if (unitChanged) { try { doc.Unit = savedUnit; } catch { } }
                    if (refChanged) { try { doc.ReferencePoint = savedRef; } catch { } }
                }
            }
            finally
            {
                CorelConnector.SafeRelease(app);
            }
        }

        private static void ExtractFromRange(dynamic shapes, double tolMm, List<CutPath> output)
        {
            int count = Convert.ToInt32(shapes.Count);
            for (int i = 1; i <= count; i++)
                ExtractFromShape(shapes.Item(i), tolMm, output);
        }

        private static void ExtractFromShape(dynamic shape, double tolMm, List<CutPath> output)
        {
            if (shape == null) return;
            int shapeType = 0;
            try { shapeType = Convert.ToInt32(shape.Type); } catch { }

            if (shapeType == 7) // group
            {
                ExtractFromRange(shape.Shapes, tolMm, output);
                return;
            }
            if (shapeType == 5) return; // bitmap

            dynamic dup = null;
            dynamic curve = null;
            bool createdTemp = false;

            try
            {
                if (shapeType == 3) // curve
                {
                    curve = shape.Curve;
                }
                else
                {
                    dup = shape.Duplicate(0.0, 0.0);
                    createdTemp = true;
                    try { dup.ConvertToCurves(); } catch { return; }
                    int dt = 0;
                    try { dt = Convert.ToInt32(dup.Type); } catch { }
                    if (dt == 7)
                    {
                        ExtractFromRange(dup.Shapes, tolMm, output);
                        return;
                    }
                    curve = dup.Curve;
                }

                if (curve == null) return;
                int subCount = Convert.ToInt32(curve.SubPaths.Count);
                for (int s = 1; s <= subCount; s++)
                {
                    dynamic sp = curve.SubPaths.Item(s);
                    int segCount = Convert.ToInt32(sp.Segments.Count);
                    if (segCount == 0) continue;

                    CutPath path = new CutPath();
                    dynamic firstSeg = sp.Segments.Item(1);
                    path.Points.Add(new PointD(
                        Convert.ToDouble(firstSeg.StartNode.PositionX),
                        Convert.ToDouble(firstSeg.StartNode.PositionY)));

                    for (int g = 1; g <= segCount; g++)
                    {
                        dynamic seg = sp.Segments.Item(g);
                        int segType = 0;
                        try { segType = Convert.ToInt32(seg.Type); } catch { }

                        PointD p0 = new PointD(
                            Convert.ToDouble(seg.StartNode.PositionX),
                            Convert.ToDouble(seg.StartNode.PositionY));
                        PointD p3 = new PointD(
                            Convert.ToDouble(seg.EndNode.PositionX),
                            Convert.ToDouble(seg.EndNode.PositionY));

                        if (segType == CdrCurveSegment)
                        {
                            double c1x = p0.X, c1y = p0.Y, c2x = p3.X, c2y = p3.Y;
                            try
                            {
                                c1x = Convert.ToDouble(seg.StartingControlPointX);
                                c1y = Convert.ToDouble(seg.StartingControlPointY);
                                c2x = Convert.ToDouble(seg.EndingControlPointX);
                                c2y = Convert.ToDouble(seg.EndingControlPointY);
                            }
                            catch { }
                            FlattenCubic(p0, new PointD(c1x, c1y), new PointD(c2x, c2y), p3, tolMm, path.Points, 0);
                        }
                        else
                        {
                            path.Points.Add(p3);
                        }
                    }

                    bool isClosed = false;
                    try { isClosed = Convert.ToBoolean(sp.Closed); } catch { }
                    path.Closed = isClosed;
                    if (isClosed && path.Points.Count >= 2)
                    {
                        PointD a = path.Points[0];
                        PointD b = path.Points[path.Points.Count - 1];
                        if (Math.Abs(a.X - b.X) > 0.001 || Math.Abs(a.Y - b.Y) > 0.001)
                            path.Points.Add(a);
                    }

                    if (path.Points.Count >= 2)
                        output.Add(path);
                }
            }
            finally
            {
                if (createdTemp && dup != null)
                {
                    try { dup.Delete(); } catch { }
                }
            }
        }

        private static void FlattenCubic(
            PointD p0, PointD p1, PointD p2, PointD p3, double tol, List<PointD> outPts, int depth)
        {
            if (depth >= 10 || Math.Max(PtLineDist(p1, p0, p3), PtLineDist(p2, p0, p3)) <= tol)
            {
                outPts.Add(p3);
                return;
            }
            PointD p01 = Mid(p0, p1), p12 = Mid(p1, p2), p23 = Mid(p2, p3);
            PointD p012 = Mid(p01, p12), p123 = Mid(p12, p23);
            PointD p0123 = Mid(p012, p123);
            FlattenCubic(p0, p01, p012, p0123, tol, outPts, depth + 1);
            FlattenCubic(p0123, p123, p23, p3, tol, outPts, depth + 1);
        }

        private static PointD Mid(PointD a, PointD b) { return new PointD((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5); }

        private static double PtLineDist(PointD p, PointD a, PointD b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-9) return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
            return Math.Abs(dy * p.X - dx * p.Y + b.X * a.Y - b.Y * a.X) / len;
        }

        private static void CreateLMark(dynamic app, dynamic layer, string name, double cornerX, double cornerY, double dx, double dy, double thickMm)
        {
            dynamic h = layer.CreateLineSegment(cornerX, cornerY, cornerX + dx, cornerY);
            dynamic v = layer.CreateLineSegment(cornerX, cornerY, cornerX, cornerY + dy);
            ApplyMarkStyle(app, h, thickMm);
            ApplyMarkStyle(app, v, thickMm);
            try
            {
                dynamic r = app.CreateShapeRange();
                r.Add(h); r.Add(v);
                dynamic combined = r.Combine();
                combined.Name = name;
                ApplyMarkStyle(app, combined, thickMm);
            }
            catch
            {
                try { h.Name = name + "_H"; v.Name = name + "_V"; } catch { }
            }
        }

        private static void CreateTMark(dynamic app, dynamic layer, string name, double cx, double cy, double len, bool horiz, double thickMm)
        {
            double half = Math.Abs(len) * 0.5;
            dynamic a = horiz
                ? layer.CreateLineSegment(cx - half, cy, cx + half, cy)
                : layer.CreateLineSegment(cx, cy - half, cx, cy + half);
            dynamic b = horiz
                ? layer.CreateLineSegment(cx, cy, cx, cy + len)
                : layer.CreateLineSegment(cx, cy, cx + len, cy);
            ApplyMarkStyle(app, a, thickMm);
            ApplyMarkStyle(app, b, thickMm);
            try { a.Name = name + "_A"; b.Name = name + "_B"; } catch { }
        }

        private static void ApplyMarkStyle(dynamic app, dynamic shape, double thickMm)
        {
            try
            {
                dynamic black = app.CreateCMYKColor(0, 0, 0, 100);
                shape.Outline.Width = thickMm;
                shape.Outline.Color.CopyAssign(black);
            }
            catch
            {
                try
                {
                    dynamic rgbBlack = app.CreateRGBColor(0, 0, 0);
                    shape.Outline.Width = thickMm;
                    shape.Outline.Color.CopyAssign(rgbBlack);
                }
                catch { }
            }
        }
    }
}
