from __future__ import annotations

import math
import re
import xml.etree.ElementTree as ET
from dataclasses import dataclass
from pathlib import Path
from typing import List, Optional, Tuple

from .cut_processor import UNITS_PER_MM
from .models import AppSettings, CutJob, CutPath, PointD

_NUM_RE = re.compile(r"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?")
_PATH_TOK_RE = re.compile(r"[MmZzLlHhVvCcSsQqTt]|[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?")
_PLT_CMD_RE = re.compile(r"(PU|PD)(-?\d+(?:\.\d+)?)[,\s]+(-?\d+(?:\.\d+)?);", re.IGNORECASE)
_LEN_RE = re.compile(r"^([-+]?\d*\.?\d+)\s*(mm|cm|in|pt|px)?$", re.IGNORECASE)
_TF_RE = re.compile(r"(matrix|translate|scale|rotate)\s*\(([^)]*)\)", re.IGNORECASE)

TRACEDRAW_CONVERTIBLE_EXTS = {
    ".tdraw", ".cdr", ".cmx", ".ai", ".pdf", ".eps", ".ps", ".dxf", ".emf", ".wmf",
}


@dataclass(frozen=True)
class Affine:
    a: float = 1.0
    b: float = 0.0
    c: float = 0.0
    d: float = 1.0
    e: float = 0.0
    f: float = 0.0

    def multiply(self, o: "Affine") -> "Affine":
        return Affine(
            self.a * o.a + self.c * o.b,
            self.b * o.a + self.d * o.b,
            self.a * o.c + self.c * o.d,
            self.b * o.c + self.d * o.d,
            self.a * o.e + self.c * o.f + self.e,
            self.b * o.e + self.d * o.f + self.f,
        )

    def apply(self, x: float, y: float) -> PointD:
        return PointD(self.a * x + self.c * y + self.e, self.b * x + self.d * y + self.f)


def load_plt(path: str | Path) -> CutJob:
    p = Path(path)
    raw = p.read_text(encoding="utf-8", errors="ignore")
    matches = list(_PLT_CMD_RE.finditer(raw))
    if not matches:
        raise ValueError(f"No HPGL PU/PD commands found in {p.name}")

    job = CutJob(source_name=p.name)
    current: Optional[CutPath] = None

    for m in matches:
        cmd = m.group(1).upper()
        x_mm = float(m.group(2)) / UNITS_PER_MM
        y_mm = float(m.group(3)) / UNITS_PER_MM

        if cmd == "PU":
            if current is not None and len(current.points) >= 2:
                job.paths.append(current)
            current = CutPath(points=[PointD(x_mm, y_mm)])
        else:
            if current is None:
                current = CutPath()
            current.points.append(PointD(x_mm, y_mm))

    if current is not None and len(current.points) >= 2:
        job.paths.append(current)

    if not job.paths:
        raise ValueError(f"No valid cut paths found in {p.name}")

    return job


def _local_tag(tag: str) -> str:
    if "}" in tag:
        return tag.rsplit("}", 1)[1].lower()
    return tag.lower()


def _layer_name(el: ET.Element) -> str:
    data_name = (el.attrib.get("data-name") or "").strip()
    if data_name:
        return data_name
    for k, v in el.attrib.items():
        if k.endswith("}label") or k == "label":
            val = v.strip()
            if val:
                return val
    return (el.attrib.get("id") or "").strip()


def _parse_numbers(s: str) -> List[float]:
    if not s:
        return []
    return [float(x) for x in _NUM_RE.findall(s)]


def _parse_num(s: Optional[str], default: float = 0.0) -> float:
    if not s:
        return default
    try:
        return float(s.strip())
    except ValueError:
        return default


def _parse_length_mm(s: Optional[str]) -> float:
    if not s:
        return 0.0
    m = _LEN_RE.match(s.strip())
    if not m:
        return 0.0
    val = float(m.group(1))
    unit = (m.group(2) or "px").lower()
    if unit == "mm":
        return val
    if unit == "cm":
        return val * 10.0
    if unit == "in":
        return val * 25.4
    if unit == "pt":
        return val * 25.4 / 72.0
    return val * 25.4 / 96.0


def _parse_transform(tf: str) -> Affine:
    res = Affine()
    for m in _TF_RE.finditer(tf):
        fn = m.group(1).lower()
        n = _parse_numbers(m.group(2))
        cur = Affine()
        if fn == "matrix" and len(n) == 6:
            cur = Affine(n[0], n[1], n[2], n[3], n[4], n[5])
        elif fn == "translate" and len(n) >= 1:
            cur = Affine(1, 0, 0, 1, n[0], n[1] if len(n) >= 2 else 0.0)
        elif fn == "scale" and len(n) >= 1:
            cur = Affine(n[0], 0, 0, n[1] if len(n) >= 2 else n[0], 0, 0)
        elif fn == "rotate" and len(n) >= 1:
            rad = math.radians(n[0])
            c, s = math.cos(rad), math.sin(rad)
            if len(n) >= 3:
                cx, cy = n[1], n[2]
                cur = Affine(1, 0, 0, 1, cx, cy).multiply(Affine(c, s, -s, c, 0, 0)).multiply(Affine(1, 0, 0, 1, -cx, -cy))
            else:
                cur = Affine(c, s, -s, c, 0, 0)
        res = res.multiply(cur)
    return res


def _to_mm(svg_pt: PointD, scale_to_mm: float, view_h: float) -> PointD:
    y = (view_h - svg_pt.y) if view_h > 0 else -svg_pt.y
    return PointD(svg_pt.x * scale_to_mm, y * scale_to_mm)


def _mid(a: PointD, b: PointD) -> PointD:
    return PointD((a.x + b.x) * 0.5, (a.y + b.y) * 0.5)


def _pt_line_dist(p: PointD, a: PointD, b: PointD) -> float:
    dx, dy = b.x - a.x, b.y - a.y
    length = math.hypot(dx, dy)
    if length < 1e-9:
        return math.hypot(p.x - a.x, p.y - a.y)
    return abs(dy * p.x - dx * p.y + b.x * a.y - b.y * a.x) / length


def _flatten_cubic(
    p0: PointD, p1: PointD, p2: PointD, p3: PointD,
    tol: float, xf: Affine, scale_to_mm: float, view_h: float,
    out_pts: List[PointD], depth: int = 0,
) -> None:
    if depth >= 10 or max(_pt_line_dist(p1, p0, p3), _pt_line_dist(p2, p0, p3)) <= tol:
        out_pts.append(_to_mm(xf.apply(p3.x, p3.y), scale_to_mm, view_h))
        return
    p01 = _mid(p0, p1)
    p12 = _mid(p1, p2)
    p23 = _mid(p2, p3)
    p012 = _mid(p01, p12)
    p123 = _mid(p12, p23)
    p0123 = _mid(p012, p123)
    _flatten_cubic(p0, p01, p012, p0123, tol, xf, scale_to_mm, view_h, out_pts, depth + 1)
    _flatten_cubic(p0123, p123, p23, p3, tol, xf, scale_to_mm, view_h, out_pts, depth + 1)


def _parse_svg_path(
    d: str, xf: Affine, tol_svg: float, scale_to_mm: float, view_h: float, output: List[CutPath]
) -> None:
    toks = _PATH_TOK_RE.findall(d)
    idx = 0
    cmd = " "
    cx = cy = sx = sy = 0.0
    last_ctrl_x = last_ctrl_y = 0.0
    prev_cmd = " "
    cur: Optional[CutPath] = None

    def read_next() -> float:
        nonlocal idx
        v = float(toks[idx])
        idx += 1
        return v

    while idx < len(toks):
        t = toks[idx]
        if len(t) == 1 and t.isalpha():
            cmd = t
            idx += 1

        rel = cmd.islower()
        u = cmd.upper()

        if u == "Z":
            if cur is not None and len(cur.points) >= 2:
                cur.closed = True
                cur.points.append(_to_mm(xf.apply(sx, sy), scale_to_mm, view_h))
                output.append(cur)
            cx, cy = sx, sy
            cur = None
            prev_cmd = cmd
            continue

        if u == "M":
            if idx + 1 >= len(toks):
                break
            x = read_next() + (cx if rel else 0.0)
            y = read_next() + (cy if rel else 0.0)
            if cur is not None and len(cur.points) >= 2:
                output.append(cur)
            cur = CutPath(points=[_to_mm(xf.apply(x, y), scale_to_mm, view_h)])
            cx = sx = x
            cy = sy = y
            prev_cmd = cmd
            cmd = "l" if rel else "L"
        elif u == "L":
            if idx + 1 >= len(toks):
                break
            x = read_next() + (cx if rel else 0.0)
            y = read_next() + (cy if rel else 0.0)
            if cur is None:
                cur = CutPath(points=[_to_mm(xf.apply(cx, cy), scale_to_mm, view_h)])
            cur.points.append(_to_mm(xf.apply(x, y), scale_to_mm, view_h))
            cx, cy = x, y
            prev_cmd = cmd
        elif u == "H":
            if idx >= len(toks):
                break
            x = read_next() + (cx if rel else 0.0)
            if cur is None:
                cur = CutPath(points=[_to_mm(xf.apply(cx, cy), scale_to_mm, view_h)])
            cur.points.append(_to_mm(xf.apply(x, cy), scale_to_mm, view_h))
            cx = x
            prev_cmd = cmd
        elif u == "V":
            if idx >= len(toks):
                break
            y = read_next() + (cy if rel else 0.0)
            if cur is None:
                cur = CutPath(points=[_to_mm(xf.apply(cx, cy), scale_to_mm, view_h)])
            cur.points.append(_to_mm(xf.apply(cx, y), scale_to_mm, view_h))
            cy = y
            prev_cmd = cmd
        elif u == "C":
            if idx + 5 >= len(toks):
                break
            x1 = read_next() + (cx if rel else 0.0)
            y1 = read_next() + (cy if rel else 0.0)
            x2 = read_next() + (cx if rel else 0.0)
            y2 = read_next() + (cy if rel else 0.0)
            x = read_next() + (cx if rel else 0.0)
            y = read_next() + (cy if rel else 0.0)
            if cur is None:
                cur = CutPath(points=[_to_mm(xf.apply(cx, cy), scale_to_mm, view_h)])
            _flatten_cubic(
                PointD(cx, cy), PointD(x1, y1), PointD(x2, y2), PointD(x, y),
                tol_svg, xf, scale_to_mm, view_h, cur.points, 0
            )
            last_ctrl_x, last_ctrl_y = x2, y2
            cx, cy = x, y
            prev_cmd = cmd
        elif u == "S":
            if idx + 3 >= len(toks):
                break
            if prev_cmd.upper() in ("C", "S"):
                x1, y1 = 2 * cx - last_ctrl_x, 2 * cy - last_ctrl_y
            else:
                x1, y1 = cx, cy
            x2 = read_next() + (cx if rel else 0.0)
            y2 = read_next() + (cy if rel else 0.0)
            x = read_next() + (cx if rel else 0.0)
            y = read_next() + (cy if rel else 0.0)
            if cur is None:
                cur = CutPath(points=[_to_mm(xf.apply(cx, cy), scale_to_mm, view_h)])
            _flatten_cubic(
                PointD(cx, cy), PointD(x1, y1), PointD(x2, y2), PointD(x, y),
                tol_svg, xf, scale_to_mm, view_h, cur.points, 0
            )
            last_ctrl_x, last_ctrl_y = x2, y2
            cx, cy = x, y
            prev_cmd = cmd
        elif u == "Q":
            if idx + 3 >= len(toks):
                break
            qx = read_next() + (cx if rel else 0.0)
            qy = read_next() + (cy if rel else 0.0)
            x = read_next() + (cx if rel else 0.0)
            y = read_next() + (cy if rel else 0.0)
            c1 = PointD(cx + (2.0 / 3.0) * (qx - cx), cy + (2.0 / 3.0) * (qy - cy))
            c2 = PointD(x + (2.0 / 3.0) * (qx - x), y + (2.0 / 3.0) * (qy - y))
            if cur is None:
                cur = CutPath(points=[_to_mm(xf.apply(cx, cy), scale_to_mm, view_h)])
            _flatten_cubic(
                PointD(cx, cy), c1, c2, PointD(x, y),
                tol_svg, xf, scale_to_mm, view_h, cur.points, 0
            )
            last_ctrl_x, last_ctrl_y = qx, qy
            cx, cy = x, y
            prev_cmd = cmd
        else:
            idx += 1

    if cur is not None and len(cur.points) >= 2:
        output.append(cur)


def _walk_svg(
    el: ET.Element,
    parent_xf: Affine,
    flatness_mm: float,
    scale_to_mm: float,
    view_h: float,
    all_out: List[CutPath],
    trace_out: List[CutPath],
    mark_out: List[CutPath],
    active_layer: Optional[str] = None,
) -> None:
    tag = _local_tag(el.tag)
    if tag in ("defs", "clippath", "mask", "style", "title", "desc", "metadata"):
        return

    xf = parent_xf
    tf = el.attrib.get("transform")
    if tf:
        xf = parent_xf.multiply(_parse_transform(tf))

    layer = active_layer
    lname = _layer_name(el).lower()
    if lname == "tracelayer" or lname.startswith("traceline"):
        layer = "trace"
    elif lname == "marklayer" or lname.startswith("markline") or lname.startswith("tmark"):
        layer = "mark"

    target = trace_out if layer == "trace" else (mark_out if layer == "mark" else all_out)

    if tag == "path":
        d = el.attrib.get("d")
        if d:
            _parse_svg_path(d, xf, flatness_mm / scale_to_mm, scale_to_mm, view_h, target)
    elif tag == "rect":
        x = _parse_num(el.attrib.get("x"), 0.0)
        y = _parse_num(el.attrib.get("y"), 0.0)
        w = _parse_num(el.attrib.get("width"), 0.0)
        h = _parse_num(el.attrib.get("height"), 0.0)
        if w > 0 and h > 0:
            pts = [
                _to_mm(xf.apply(x, y), scale_to_mm, view_h),
                _to_mm(xf.apply(x + w, y), scale_to_mm, view_h),
                _to_mm(xf.apply(x + w, y + h), scale_to_mm, view_h),
                _to_mm(xf.apply(x, y + h), scale_to_mm, view_h),
            ]
            pts.append(pts[0])
            target.append(CutPath(points=pts, closed=True))
    elif tag == "line":
        x1 = _parse_num(el.attrib.get("x1"), 0.0)
        y1 = _parse_num(el.attrib.get("y1"), 0.0)
        x2 = _parse_num(el.attrib.get("x2"), 0.0)
        y2 = _parse_num(el.attrib.get("y2"), 0.0)
        target.append(CutPath(points=[
            _to_mm(xf.apply(x1, y1), scale_to_mm, view_h),
            _to_mm(xf.apply(x2, y2), scale_to_mm, view_h),
        ]))
    elif tag in ("polyline", "polygon"):
        nums = _parse_numbers(el.attrib.get("points", ""))
        if len(nums) >= 4:
            closed = tag == "polygon"
            pts = [_to_mm(xf.apply(nums[i], nums[i + 1]), scale_to_mm, view_h) for i in range(0, len(nums) - 1, 2)]
            if closed and len(pts) > 1:
                pts.append(pts[0])
            target.append(CutPath(points=pts, closed=closed))
    elif tag in ("circle", "ellipse"):
        cx = _parse_num(el.attrib.get("cx"), 0.0)
        cy = _parse_num(el.attrib.get("cy"), 0.0)
        rx = _parse_num(el.attrib.get("r"), 0.0) if tag == "circle" else _parse_num(el.attrib.get("rx"), 0.0)
        ry = rx if tag == "circle" else _parse_num(el.attrib.get("ry"), 0.0)
        if rx > 0 and ry > 0:
            segs = max(24, min(180, int(math.ceil(2.0 * math.pi * max(rx, ry) * scale_to_mm / 0.5))))
            pts = [
                _to_mm(xf.apply(cx + rx * math.cos(2.0 * math.pi * i / segs), cy + ry * math.sin(2.0 * math.pi * i / segs)), scale_to_mm, view_h)
                for i in range(segs + 1)
            ]
            target.append(CutPath(points=pts, closed=True))

    for child in el:
        _walk_svg(child, xf, flatness_mm, scale_to_mm, view_h, all_out, trace_out, mark_out, layer)


def get_svg_dimensions(root: ET.Element) -> Tuple[float, float, float]:
    """Return (scale_to_mm, view_w_svg, view_h_svg)."""
    scale_to_mm = 25.4 / 96.0
    vb_w = vb_h = 0.0
    vb_attr = root.attrib.get("viewBox", "")
    if vb_attr:
        vb = _parse_numbers(vb_attr)
        if len(vb) == 4:
            vb_w, vb_h = vb[2], vb[3]

    phys_w = _parse_length_mm(root.attrib.get("width"))
    phys_h = _parse_length_mm(root.attrib.get("height"))
    if phys_w > 0 and vb_w > 0:
        scale_to_mm = phys_w / vb_w
    elif phys_h > 0 and vb_h > 0:
        scale_to_mm = phys_h / vb_h

    view_h = vb_h if vb_h > 0 else (phys_h / scale_to_mm if phys_h > 0 else 0.0)
    view_w = vb_w if vb_w > 0 else (phys_w / scale_to_mm if phys_w > 0 else 0.0)
    return scale_to_mm, view_w, view_h


def load_svg(
    path: str | Path,
    flatness_mm: float = 0.08,
    contour_mode: bool = True,
    auto_trace_layer: bool = True,
    include_marks_bounds: bool = True,
    display_name: Optional[str] = None,
) -> CutJob:
    flatness_mm = max(0.01, flatness_mm)
    p = Path(path)
    tree = ET.parse(p)
    root = tree.getroot()

    scale_to_mm, _, view_h = get_svg_dimensions(root)

    artwork_paths: List[CutPath] = []
    trace_paths: List[CutPath] = []
    mark_paths: List[CutPath] = []
    _walk_svg(root, Affine(), flatness_mm, scale_to_mm, view_h, artwork_paths, trace_paths, mark_paths)

    src_name = display_name or p.name
    if contour_mode and auto_trace_layer and trace_paths:
        chosen = trace_paths
        src_name += " [TraceLayer]"
    elif artwork_paths:
        chosen = artwork_paths
    elif trace_paths:
        chosen = trace_paths
        src_name += " [TraceLayer]"
    else:
        chosen = mark_paths

    if not chosen:
        raise ValueError(f"No vector paths found in {p.name}.")

    job = CutJob(source_name=src_name, paths=chosen)

    if contour_mode and include_marks_bounds and mark_paths:
        mark_job = CutJob(paths=mark_paths)
        mnx, mny, mxx, mxy = mark_job.compute_raw_bounds()
        job.has_bounds_override = True
        job.bound_min_x = mnx
        job.bound_min_y = mny
        job.bound_max_x = mxx
        job.bound_max_y = mxy

    return job


def load_file(path: str | Path, settings: AppSettings, contour_mode: bool = True) -> CutJob:
    p = Path(path)
    ext = p.suffix.lower()
    if ext in (".plt", ".hpgl"):
        return load_plt(p)
    if ext == ".svg":
        return load_svg(
            p,
            flatness_mm=settings.curve_flatness_mm,
            contour_mode=contour_mode,
            auto_trace_layer=settings.auto_cut_trace_layer,
            include_marks_bounds=settings.include_marks_bounds,
        )
    if ext in TRACEDRAW_CONVERTIBLE_EXTS:
        from .tracedraw_bridge import load_via_tracedraw
        return load_via_tracedraw(p, settings, contour_mode=contour_mode)
    return load_plt(p)
