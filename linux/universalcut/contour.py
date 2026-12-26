from __future__ import annotations

import math
from typing import Dict, List, Tuple

import cairo
import numpy as np

from .models import CutPath, PointD


def _rdp_simplify(pts: List[PointD], eps: float) -> List[PointD]:
    if len(pts) <= 3 or eps <= 0.0:
        return pts

    # Iterative Ramer-Douglas-Peucker to avoid recursion limits on large contours
    keep = [False] * len(pts)
    keep[0] = True
    keep[-1] = True
    stack: List[Tuple[int, int]] = [(0, len(pts) - 1)]

    while stack:
        start, end = stack.pop()
        if end <= start + 1:
            continue
        ax, ay = pts[start].x, pts[start].y
        bx, by = pts[end].x, pts[end].y
        dx, dy = bx - ax, by - ay
        seg_len = math.hypot(dx, dy)

        max_d = -1.0
        max_idx = -1
        for i in range(start + 1, end):
            px, py = pts[i].x, pts[i].y
            if seg_len < 1e-9:
                d = math.hypot(px - ax, py - ay)
            else:
                d = abs(dy * px - dx * py + bx * ay - by * ax) / seg_len
            if d > max_d:
                max_d = d
                max_idx = i

        if max_d > eps and max_idx != -1:
            keep[max_idx] = True
            stack.append((start, max_idx))
            stack.append((max_idx, end))

    return [p for p, k in zip(pts, keep) if k]


def _marching_squares(mask: np.ndarray) -> List[List[Tuple[float, float]]]:
    """Trace closed iso-contours from a 2D boolean numpy mask (H, W)."""
    # Pad by 1 pixel of False so every contour is guaranteed closed
    padded = np.pad(mask.astype(np.uint8), 1, mode="constant", constant_values=0)
    h, w = padded.shape

    # Compute 4-bit cell code for each 2x2 cell:
    # tl (8), tr (4), br (2), bl (1)
    tl = padded[:-1, :-1]
    tr = padded[:-1, 1:]
    br = padded[1:, 1:]
    bl = padded[1:, :-1]
    code = (tl << 3) | (tr << 2) | (br << 1) | bl

    # Edge midpoints in cell (r, c):
    # top:    (c + 0.5, r)
    # right:  (c + 1.0, r + 0.5)
    # bottom: (c + 0.5, r + 1.0)
    # left:   (c,       r + 0.5)
    # Use integer half-pixel coordinates (2*x, 2*y) as exact dictionary keys.
    segments: Dict[Tuple[int, int], List[Tuple[int, int]]] = {}

    def add_seg(p1: Tuple[int, int], p2: Tuple[int, int]) -> None:
        segments.setdefault(p1, []).append(p2)
        segments.setdefault(p2, []).append(p1)

    # Only iterate over active boundary cells (code not 0 and not 15)
    active_r, active_c = np.nonzero((code != 0) & (code != 15))
    for r, c in zip(active_r.tolist(), active_c.tolist()):
        v = int(code[r, c])
        top = (2 * c + 1, 2 * r)
        right = (2 * c + 2, 2 * r + 1)
        bottom = (2 * c + 1, 2 * r + 2)
        left = (2 * c, 2 * r + 1)

        if v in (1, 14):
            add_seg(left, bottom)
        elif v in (2, 13):
            add_seg(bottom, right)
        elif v in (3, 12):
            add_seg(left, right)
        elif v in (4, 11):
            add_seg(top, right)
        elif v == 5:
            add_seg(left, top)
            add_seg(bottom, right)
        elif v in (6, 9):
            add_seg(top, bottom)
        elif v in (7, 8):
            add_seg(left, top)
        elif v == 10:
            add_seg(left, bottom)
            add_seg(top, right)

    # Stitch segments into closed loops
    visited_edges = set()
    loops: List[List[Tuple[float, float]]] = []

    for start_pt, neighbors in segments.items():
        for nxt in neighbors:
            edge = (start_pt, nxt) if start_pt < nxt else (nxt, start_pt)
            if edge in visited_edges:
                continue

            loop: List[Tuple[int, int]] = [start_pt, nxt]
            visited_edges.add(edge)
            cur = nxt
            prev = start_pt

            while cur != start_pt:
                found = False
                for cand in segments.get(cur, ()):
                    if cand == prev and len(segments.get(cur, ())) > 1:
                        continue
                    e = (cur, cand) if cur < cand else (cand, cur)
                    if e not in visited_edges:
                        visited_edges.add(e)
                        loop.append(cand)
                        prev, cur = cur, cand
                        found = True
                        break
                if not found:
                    break

            if len(loop) >= 4:
                # Convert back from half-pixel padded coords to pixel coords
                loops.append([(px * 0.5 - 1.0, py * 0.5 - 1.0) for px, py in loop])

    return loops


def _polygon_area(pts: List[PointD]) -> float:
    area = 0.0
    for i in range(len(pts) - 1):
        area += pts[i].x * pts[i + 1].y - pts[i + 1].x * pts[i].y
    return abs(area) * 0.5


def generate_offset_contours(
    paths: List[CutPath],
    offset_mm: float,
    round_corners: bool = True,
    simplify_mm: float = 0.08,
) -> List[CutPath]:
    """
    Compute true shape-hugging outward offset contours (union of all shapes + offset).
    Uses Cairo A8 rasterization (fill + wide stroke) + Marching Squares + RDP simplification.
    """
    if not paths:
        raise ValueError("No artwork paths available to trace a contour.")

    min_x = min(pt.x for p in paths for pt in p.points)
    max_x = max(pt.x for p in paths for pt in p.points)
    min_y = min(pt.y for p in paths for pt in p.points)
    max_y = max(pt.y for p in paths for pt in p.points)

    offset = max(0.0, offset_mm)
    pad_mm = offset + 3.0
    span_x = max(1.0, (max_x - min_x) + 2.0 * pad_mm)
    span_y = max(1.0, (max_y - min_y) + 2.0 * pad_mm)

    # Target ~10 px/mm (0.1 mm resolution), capped at 2400 px max dimension for speed
    px_per_mm = min(10.0, 2400.0 / max(span_x, span_y))
    px_per_mm = max(2.0, px_per_mm)

    width = int(math.ceil(span_x * px_per_mm))
    height = int(math.ceil(span_y * px_per_mm))

    surface = cairo.ImageSurface(cairo.FORMAT_A8, width, height)
    cr = cairo.Context(surface)
    cr.set_antialias(cairo.ANTIALIAS_NONE)
    cr.set_source_rgba(1.0, 1.0, 1.0, 1.0)
    cr.set_line_join(cairo.LINE_JOIN_ROUND if round_corners else cairo.LINE_JOIN_BEVEL)
    cr.set_line_cap(cairo.LINE_CAP_ROUND if round_corners else cairo.LINE_CAP_SQUARE)

    ox = min_x - pad_mm
    oy = min_y - pad_mm

    # Draw filled shapes + outward offset stroke (width = 2 * offset)
    stroke_px = max(1.0, 2.0 * offset * px_per_mm)
    cr.set_line_width(stroke_px)

    for p in paths:
        if len(p.points) < 2:
            continue
        cr.new_path()
        cr.move_to((p.points[0].x - ox) * px_per_mm, (p.points[0].y - oy) * px_per_mm)
        for pt in p.points[1:]:
            cr.line_to((pt.x - ox) * px_per_mm, (pt.y - oy) * px_per_mm)
        if p.closed:
            cr.close_path()
            cr.fill_preserve()
        cr.stroke()

    surface.flush()
    stride = surface.get_stride()
    buf = np.frombuffer(surface.get_data(), dtype=np.uint8).reshape((height, stride))
    mask = buf[:, :width] > 0

    loops = _marching_squares(mask)
    if not loops:
        raise ValueError("Could not extract any contour from the artwork.")

    result: List[CutPath] = []
    min_area_mm2 = 0.5  # Ignore tiny 1-pixel noise specks

    for loop in loops:
        pts_mm = [PointD(ox + x / px_per_mm, oy + y / px_per_mm) for x, y in loop]
        if _polygon_area(pts_mm) < min_area_mm2:
            continue
        simp = _rdp_simplify(pts_mm, max(0.02, simplify_mm))
        if len(simp) >= 3:
            if math.hypot(simp[0].x - simp[-1].x, simp[0].y - simp[-1].y) > 1e-4:
                simp.append(PointD(simp[0].x, simp[0].y))
            result.append(CutPath(points=simp, closed=True))

    if not result:
        raise ValueError("No valid contour polygons were generated.")

    return result
