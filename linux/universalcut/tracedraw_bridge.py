from __future__ import annotations

import math
import os
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET
from dataclasses import dataclass
from pathlib import Path
from typing import List, Optional, Tuple

from .contour import generate_offset_contours
from .importers import TRACEDRAW_CONVERTIBLE_EXTS, get_svg_dimensions, load_svg
from .models import AppSettings, CutJob, PointD

SVG_NS = "http://www.w3.org/2000/svg"
ET.register_namespace("", SVG_NS)

_DOC_EXTS = TRACEDRAW_CONVERTIBLE_EXTS | {".svg"}


def find_tracedraw_active_document() -> Optional[Path]:
    """Best-effort detection of the document currently open in a running TraceDraw instance."""
    try:
        res = subprocess.run(
            ["pgrep", "-x", "tracedraw"],
            capture_output=True,
            text=True,
            check=False,
        )
        pids = [p.strip() for p in res.stdout.splitlines() if p.strip().isdigit()]
    except OSError:
        pids = []

    candidates: List[Path] = []
    for pid in pids:
        # 1. Check command-line arguments passed to tracedraw
        try:
            raw_cmd = Path(f"/proc/{pid}/cmdline").read_bytes()
            for arg in raw_cmd.split(b"\x00")[1:]:
                if not arg:
                    continue
                s = arg.decode("utf-8", errors="ignore")
                if s.startswith("-"):
                    continue
                p = Path(s)
                if p.suffix.lower() in _DOC_EXTS and p.is_file():
                    candidates.append(p)
        except OSError:
            pass

        # 2. Check open file descriptors
        fd_dir = Path(f"/proc/{pid}/fd")
        try:
            for fd in fd_dir.iterdir():
                try:
                    target = Path(os.readlink(fd))
                    if target.suffix.lower() in _DOC_EXTS and target.is_file():
                        candidates.append(target)
                except OSError:
                    continue
        except OSError:
            pass

    if candidates:
        candidates.sort(key=lambda p: p.stat().st_mtime, reverse=True)
        return candidates[0]

    return None


@dataclass
class TraceDrawStatus:
    gui_bin: Optional[str]
    cli_bin: Optional[str]
    is_running: bool
    summary: str


def find_tracedraw_bins() -> Tuple[Optional[str], Optional[str]]:
    home_bin = Path.home() / ".local" / "bin"
    gui = str(home_bin / "tracedraw") if (home_bin / "tracedraw").is_file() else shutil.which("tracedraw")
    cli = str(home_bin / "tracedraw-cli") if (home_bin / "tracedraw-cli").is_file() else shutil.which("tracedraw-cli")
    if not gui and Path("/usr/bin/tracedraw").is_file():
        gui = "/usr/bin/tracedraw"
    if not cli and Path("/usr/bin/tracedraw-cli").is_file():
        cli = "/usr/bin/tracedraw-cli"
    return gui, cli


def detect_tracedraw() -> TraceDrawStatus:
    gui, cli = find_tracedraw_bins()
    running = False
    try:
        res = subprocess.run(
            ["pgrep", "-x", "tracedraw"],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            check=False,
        )
        running = res.returncode == 0
    except OSError:
        running = False

    if gui and cli:
        state = "Running" if running else "Installed (Ready)"
        summary = f"TraceDraw {state}"
    elif cli:
        summary = "tracedraw-cli installed (GUI binary not found)"
    else:
        summary = "TraceDraw not found in PATH or /usr/bin"

    return TraceDrawStatus(gui_bin=gui, cli_bin=cli, is_running=running, summary=summary)


def launch_tracedraw(file_path: Optional[str | Path] = None) -> None:
    gui, _ = find_tracedraw_bins()
    if not gui:
        raise RuntimeError("TraceDraw binary was not found on this system.")
    cmd = [gui]
    if file_path:
        cmd.append(str(file_path))
    subprocess.Popen(
        cmd,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        start_new_session=True,
    )


def convert_with_tracedraw(in_path: str | Path, out_path: str | Path) -> None:
    _, cli = find_tracedraw_bins()
    if not cli:
        raise RuntimeError("tracedraw-cli was not found on this system.")
    res = subprocess.run(
        [cli, "convert", str(in_path), str(out_path)],
        capture_output=True,
        text=True,
        check=False,
    )
    if res.returncode != 0:
        err = (res.stderr or res.stdout or "").strip()
        raise RuntimeError(f"tracedraw-cli convert failed (code {res.returncode}): {err}")


def load_via_tracedraw(doc_path: str | Path, settings: AppSettings, contour_mode: bool = True) -> CutJob:
    p = Path(doc_path)
    if not p.exists():
        raise FileNotFoundError(f"Document not found: {p}")

    with tempfile.TemporaryDirectory(prefix="universalcut_td_") as td:
        tmp_svg = Path(td) / (p.stem + ".svg")
        convert_with_tracedraw(p, tmp_svg)
        return load_svg(
            tmp_svg,
            flatness_mm=settings.curve_flatness_mm,
            contour_mode=contour_mode,
            auto_trace_layer=settings.auto_cut_trace_layer,
            include_marks_bounds=settings.include_marks_bounds,
            display_name=p.name,
        )


def _open_as_svg_tree(doc_path: Path, tmp_dir: Path) -> Tuple[ET.ElementTree, Path]:
    if doc_path.suffix.lower() == ".svg":
        return ET.parse(doc_path), doc_path
    tmp_svg = tmp_dir / (doc_path.stem + ".svg")
    convert_with_tracedraw(doc_path, tmp_svg)
    return ET.parse(tmp_svg), tmp_svg


def _save_svg_tree_back(tree: ET.ElementTree, doc_path: Path, tmp_svg: Path) -> Path:
    tree.write(tmp_svg, encoding="utf-8", xml_declaration=True)
    ext = doc_path.suffix.lower()
    if ext == ".svg":
        return doc_path
    if ext in (".tdraw", ".cdr"):
        convert_with_tracedraw(tmp_svg, doc_path)
        return doc_path
    out_tdraw = doc_path.with_name(doc_path.stem + "_cut.tdraw")
    convert_with_tracedraw(tmp_svg, out_tdraw)
    return out_tdraw


def _remove_layer_groups(root: ET.Element, layer_name: str) -> int:
    target = layer_name.lower()
    is_trace = target == "tracelayer"
    is_mark = target == "marklayer"
    removed = 0

    def prune(parent: ET.Element) -> None:
        nonlocal removed
        for child in list(parent):
            cid = (child.attrib.get("id") or "").strip().lower()
            dname = (child.attrib.get("data-name") or "").strip().lower()
            match = (cid == target or dname == target)
            if not match and is_trace:
                match = cid.startswith("traceline") or dname.startswith("traceline")
            elif not match and is_mark:
                match = (
                    cid.startswith("markline") or dname.startswith("markline")
                    or cid.startswith("tmark") or dname.startswith("tmark")
                )
            if match:
                parent.remove(child)
                removed += 1
            else:
                prune(child)

    prune(root)
    return removed


def _mm_to_svg(x_mm: float, y_mm: float, scale_to_mm: float, view_h: float) -> Tuple[float, float]:
    sx = x_mm / scale_to_mm
    sy = (view_h - (y_mm / scale_to_mm)) if view_h > 0 else -(y_mm / scale_to_mm)
    return sx, sy


def _ensure_bounds_in_viewbox(root: ET.Element, min_x_mm: float, min_y_mm: float, max_x_mm: float, max_y_mm: float) -> None:
    scale_to_mm, view_w, view_h = get_svg_dimensions(root)
    if view_w <= 0 or view_h <= 0:
        w_mm = max(10.0, max_x_mm - min_x_mm + 20.0)
        h_mm = max(10.0, max_y_mm - min_y_mm + 20.0)
        root.attrib["width"] = f"{w_mm:.3f}mm"
        root.attrib["height"] = f"{h_mm:.3f}mm"
        root.attrib["viewBox"] = f"0 0 {w_mm:.3f} {h_mm:.3f}"


def trace_contour_in_document(doc_path: str | Path, settings: AppSettings) -> Tuple[str, Path]:
    p = Path(doc_path)
    if not p.exists():
        raise FileNotFoundError(f"Document not found: {p}")

    with tempfile.TemporaryDirectory(prefix="universalcut_contour_") as td:
        tmp_dir = Path(td)
        tree, tmp_svg = _open_as_svg_tree(p, tmp_dir)
        root = tree.getroot()

        # Load artwork paths (excluding TraceLayer/MarkLayer) to compute true offset contour
        job = load_svg(
            tmp_svg,
            flatness_mm=settings.curve_flatness_mm,
            contour_mode=False,
            auto_trace_layer=False,
            include_marks_bounds=False,
        )
        offset = max(0.0, settings.contour_offset_mm)
        contours = generate_offset_contours(
            job.paths,
            offset_mm=offset,
            round_corners=settings.contour_round_corners,
            simplify_mm=max(0.05, settings.curve_flatness_mm),
        )

        c_job = CutJob(paths=contours)
        x1, y1, x2, y2 = c_job.compute_raw_bounds()

        _ensure_bounds_in_viewbox(root, x1, y1, x2, y2)
        scale_to_mm, _, view_h = get_svg_dimensions(root)

        if settings.clear_existing_contour:
            _remove_layer_groups(root, "TraceLayer")

        g = ET.SubElement(root, f"{{{SVG_NS}}}g", {"id": "TraceLayer", "data-name": "TraceLayer"})
        stroke_w = max(0.1 / scale_to_mm, 0.25)

        for idx, cp in enumerate(contours, start=1):
            svg_pts = [_mm_to_svg(pt.x, pt.y, scale_to_mm, view_h) for pt in cp.points]
            d_parts = [f"M {svg_pts[0][0]:.3f} {svg_pts[0][1]:.3f}"]
            for sx, sy in svg_pts[1:]:
                d_parts.append(f"L {sx:.3f} {sy:.3f}")
            d_parts.append("Z")
            ET.SubElement(g, f"{{{SVG_NS}}}path", {
                "id": f"TraceLine_{idx}",
                "d": " ".join(d_parts),
                "fill": "none",
                "stroke": "#ff0000",
                "stroke-width": f"{stroke_w:.4f}",
            })

        out_path = _save_svg_tree_back(tree, p, tmp_svg)
        w = x2 - x1
        h = y2 - y1
        msg = (
            f"Created {len(contours)} shape-hugging contour(s) on TraceLayer "
            f"({w:.1f} x {h:.1f} mm, offset {offset:.2f} mm) in {out_path.name}."
        )
        return msg, out_path


def add_marks_to_document(doc_path: str | Path, settings: AppSettings) -> Tuple[str, Path]:
    p = Path(doc_path)
    if not p.exists():
        raise FileNotFoundError(f"Document not found: {p}")

    with tempfile.TemporaryDirectory(prefix="universalcut_marks_") as td:
        tmp_dir = Path(td)
        tree, tmp_svg = _open_as_svg_tree(p, tmp_dir)
        root = tree.getroot()

        # Prefer TraceLayer bounds if present, else artwork bounds
        job = load_svg(
            tmp_svg,
            flatness_mm=settings.curve_flatness_mm,
            contour_mode=True,
            auto_trace_layer=True,
            include_marks_bounds=False,
        )
        left, bottom, right, top = job.compute_raw_bounds()

        m_size = max(1.0, settings.mark_size_mm)
        ox = max(0.0, settings.mark_offset_x_mm)
        oy = max(0.0, settings.mark_offset_y_mm)
        thick = max(0.5, settings.mark_thickness_mm)

        x1 = left - ox
        x2 = right + ox
        y1 = bottom - oy
        y2 = top + oy

        _ensure_bounds_in_viewbox(root, x1, y1, x2, y2)
        scale_to_mm, _, view_h = get_svg_dimensions(root)
        stroke_w = thick / scale_to_mm

        if settings.clear_existing_marks:
            _remove_layer_groups(root, "MarkLayer")

        g = ET.SubElement(root, f"{{{SVG_NS}}}g", {"id": "MarkLayer", "data-name": "MarkLayer"})

        def add_l_mark(name: str, cx: float, cy: float, dx: float, dy: float) -> None:
            p0 = _mm_to_svg(cx + dx, cy, scale_to_mm, view_h)
            p1 = _mm_to_svg(cx, cy, scale_to_mm, view_h)
            p2 = _mm_to_svg(cx, cy + dy, scale_to_mm, view_h)
            d = f"M {p0[0]:.4f} {p0[1]:.4f} L {p1[0]:.4f} {p1[1]:.4f} L {p2[0]:.4f} {p2[1]:.4f}"
            ET.SubElement(g, f"{{{SVG_NS}}}path", {
                "id": name,
                "d": d,
                "fill": "none",
                "stroke": "#000000",
                "stroke-width": f"{stroke_w:.4f}",
                "stroke-linecap": "square",
            })

        def add_t_mark(name: str, cx: float, cy: float, length: float, horiz: bool) -> None:
            half = abs(length) * 0.5
            if horiz:
                a0 = _mm_to_svg(cx - half, cy, scale_to_mm, view_h)
                a1 = _mm_to_svg(cx + half, cy, scale_to_mm, view_h)
                b0 = _mm_to_svg(cx, cy, scale_to_mm, view_h)
                b1 = _mm_to_svg(cx, cy + length, scale_to_mm, view_h)
            else:
                a0 = _mm_to_svg(cx, cy - half, scale_to_mm, view_h)
                a1 = _mm_to_svg(cx, cy + half, scale_to_mm, view_h)
                b0 = _mm_to_svg(cx, cy, scale_to_mm, view_h)
                b1 = _mm_to_svg(cx + length, cy, scale_to_mm, view_h)
            d = f"M {a0[0]:.4f} {a0[1]:.4f} L {a1[0]:.4f} {a1[1]:.4f} M {b0[0]:.4f} {b0[1]:.4f} L {b1[0]:.4f} {b1[1]:.4f}"
            ET.SubElement(g, f"{{{SVG_NS}}}path", {
                "id": name,
                "d": d,
                "fill": "none",
                "stroke": "#000000",
                "stroke-width": f"{stroke_w:.4f}",
            })

        add_l_mark("MarkLine1", x1, y1, m_size, m_size)
        add_l_mark("MarkLine2", x2, y1, -m_size, m_size)
        add_l_mark("MarkLine3", x1, y2, m_size, -m_size)
        add_l_mark("MarkLine4", x2, y2, -m_size, -m_size)

        extra = 0
        if settings.use_multi_marks:
            nx = max(2, settings.multi_mark_x_count)
            ny = max(2, settings.multi_mark_y_count)
            for ix in range(1, nx - 1):
                xm = x1 + (x2 - x1) * ix / (nx - 1)
                add_t_mark(f"TMarkB_{ix}", xm, y1, m_size, True)
                add_t_mark(f"TMarkT_{ix}", xm, y2, -m_size, True)
                extra += 2
            for iy in range(1, ny - 1):
                ym = y1 + (y2 - y1) * iy / (ny - 1)
                add_t_mark(f"TMarkL_{iy}", x1, ym, m_size, False)
                add_t_mark(f"TMarkR_{iy}", x2, ym, -m_size, False)
                extra += 2

        out_path = _save_svg_tree_back(tree, p, tmp_svg)
        extra_txt = f" + {extra} T-marks" if extra > 0 else ""
        msg = f"Added 4 L-marks{extra_txt} on MarkLayer ({x2 - x1:.1f} x {y2 - y1:.1f} mm) in {out_path.name}."
        return msg, out_path


def delete_layer_in_document(doc_path: str | Path, layer_name: str) -> Tuple[str, Path]:
    p = Path(doc_path)
    if not p.exists():
        raise FileNotFoundError(f"Document not found: {p}")

    with tempfile.TemporaryDirectory(prefix="universalcut_del_") as td:
        tmp_dir = Path(td)
        tree, tmp_svg = _open_as_svg_tree(p, tmp_dir)
        root = tree.getroot()
        removed = _remove_layer_groups(root, layer_name)
        if removed == 0:
            return f"{layer_name} does not exist in {p.name}.", p
        out_path = _save_svg_tree_back(tree, p, tmp_svg)
        return f"Deleted {layer_name} from {out_path.name}.", out_path


def process_svg_clipboard_contour_and_marks(
    svg_text: str, settings: AppSettings
) -> Tuple[str, CutJob, str]:
    """
    Given SVG text copied from TraceDraw:
    1. Computes shape-hugging offset contours (TraceLayer) and 4 corner L-marks (MarkLayer).
    2. Returns (output_svg_for_paste, cut_job_for_preview, status_message).
    """
    with tempfile.TemporaryDirectory(prefix="universalcut_clip_") as td:
        tmp_in = Path(td) / "clip_in.svg"
        tmp_in.write_text(svg_text, encoding="utf-8")

        tree = ET.parse(tmp_in)
        src_root = tree.getroot()

        job = load_svg(
            tmp_in,
            flatness_mm=settings.curve_flatness_mm,
            contour_mode=False,
            auto_trace_layer=False,
            include_marks_bounds=False,
        )
        offset = max(0.0, settings.contour_offset_mm)
        contours = generate_offset_contours(
            job.paths,
            offset_mm=offset,
            round_corners=settings.contour_round_corners,
            simplify_mm=max(0.05, settings.curve_flatness_mm),
        )

        c_job = CutJob(paths=contours)
        left, bottom, right, top = c_job.compute_raw_bounds()

        m_size = max(1.0, settings.mark_size_mm)
        ox = max(0.0, settings.mark_offset_x_mm)
        oy = max(0.0, settings.mark_offset_y_mm)
        thick = max(0.5, settings.mark_thickness_mm)

        x1 = left - ox
        x2 = right + ox
        y1 = bottom - oy
        y2 = top + oy

        _ensure_bounds_in_viewbox(src_root, x1, y1, x2, y2)
        scale_to_mm, _, view_h = get_svg_dimensions(src_root)

        # Build a clean SVG containing only TraceLayer + MarkLayer at the exact same scale/viewBox
        out_attrs = {}
        for k in ("width", "height", "viewBox"):
            if k in src_root.attrib:
                out_attrs[k] = src_root.attrib[k]
        out_root = ET.Element(f"{{{SVG_NS}}}svg", out_attrs)

        # TraceLayer
        g_trace = ET.SubElement(out_root, f"{{{SVG_NS}}}g", {"id": "TraceLayer", "data-name": "TraceLayer"})
        trace_stroke_w = max(0.1 / scale_to_mm, 0.25)
        for idx, cp in enumerate(contours, start=1):
            svg_pts = [_mm_to_svg(pt.x, pt.y, scale_to_mm, view_h) for pt in cp.points]
            d_parts = [f"M {svg_pts[0][0]:.3f} {svg_pts[0][1]:.3f}"]
            for sx, sy in svg_pts[1:]:
                d_parts.append(f"L {sx:.3f} {sy:.3f}")
            d_parts.append("Z")
            ET.SubElement(g_trace, f"{{{SVG_NS}}}path", {
                "id": f"TraceLine_{idx}",
                "data-name": f"TraceLine_{idx}",
                "d": " ".join(d_parts),
                "fill": "none",
                "stroke": "#ff0000",
                "stroke-width": f"{trace_stroke_w:.4f}",
            })

        # MarkLayer
        g_mark = ET.SubElement(out_root, f"{{{SVG_NS}}}g", {"id": "MarkLayer", "data-name": "MarkLayer"})
        mark_stroke_w = thick / scale_to_mm

        def add_l_mark(name: str, cx: float, cy: float, dx: float, dy: float) -> None:
            p0 = _mm_to_svg(cx + dx, cy, scale_to_mm, view_h)
            p1 = _mm_to_svg(cx, cy, scale_to_mm, view_h)
            p2 = _mm_to_svg(cx, cy + dy, scale_to_mm, view_h)
            d = f"M {p0[0]:.4f} {p0[1]:.4f} L {p1[0]:.4f} {p1[1]:.4f} L {p2[0]:.4f} {p2[1]:.4f}"
            ET.SubElement(g_mark, f"{{{SVG_NS}}}path", {
                "id": name,
                "data-name": name,
                "d": d,
                "fill": "none",
                "stroke": "#000000",
                "stroke-width": f"{mark_stroke_w:.4f}",
                "stroke-linecap": "square",
            })

        add_l_mark("MarkLine1", x1, y1, m_size, m_size)
        add_l_mark("MarkLine2", x2, y1, -m_size, m_size)
        add_l_mark("MarkLine3", x1, y2, m_size, -m_size)
        add_l_mark("MarkLine4", x2, y2, -m_size, -m_size)

        out_svg = ET.tostring(out_root, encoding="unicode", xml_declaration=True)

        preview_job = CutJob(
            source_name="Clipboard [TraceLayer]",
            paths=contours,
            has_bounds_override=True,
            bound_min_x=x1,
            bound_min_y=y1,
            bound_max_x=x2,
            bound_max_y=y2,
        )
        msg = (
            f"Generated {len(contours)} contour(s) + 4 marks ({x2 - x1:.1f} × {y2 - y1:.1f} mm) "
            f"and copied to clipboard — press Ctrl+V in TraceDraw!"
        )
        return out_svg, preview_job, msg
