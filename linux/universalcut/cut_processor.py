from __future__ import annotations

import math
from typing import List

from .models import AppSettings, CutJob, CutPath, PointD, ProcessedJob

# Standard HPGL scale: 1016 units/inch = 40 units/mm.
UNITS_PER_MM = 40.0


def dist(a: PointD, b: PointD) -> float:
    return math.hypot(b.x - a.x, b.y - a.y)


def process_job(job: CutJob, s: AppSettings) -> ProcessedJob:
    if job is None or not job.paths:
        raise ValueError("No cut paths loaded.")

    raw_min_x, raw_min_y, raw_max_x, raw_max_y = job.compute_raw_bounds()

    b_min_x = min(raw_min_x, job.bound_min_x) if job.has_bounds_override else raw_min_x
    b_max_x = max(raw_max_x, job.bound_max_x) if job.has_bounds_override else raw_max_x
    b_min_y = min(raw_min_y, job.bound_min_y) if job.has_bounds_override else raw_min_y
    b_max_y = max(raw_max_y, job.bound_max_y) if job.has_bounds_override else raw_max_y

    if not job.has_bounds_override and s.margin_mm > 0:
        b_min_x -= s.margin_mm
        b_max_x += s.margin_mm
        b_min_y -= s.margin_mm
        b_max_y += s.margin_mm

    raw_w = max(0.0, b_max_x - b_min_x)
    raw_h = max(0.0, b_max_y - b_min_y)

    # Keep uncalibrated registration mark span for TB25 so the laser always
    # finds the exact printed corner marks while calibration adjusts only cut paths.
    scan_w = raw_h if s.rotate_90 else raw_w
    scan_h = raw_w if s.rotate_90 else raw_h
    scale_x = max(0.5, min(1.5, s.calib_scale_x_pct / 100.0))
    scale_y = max(0.5, min(1.5, s.calib_scale_y_pct / 100.0))

    transformed: List[CutPath] = []
    for src in job.paths:
        if len(src.points) < 2:
            continue
        dst = CutPath(closed=src.closed)
        for pt in src.points:
            x = pt.x - b_min_x
            y = pt.y - b_min_y
            w = raw_w
            h = raw_h

            if s.mirror_x:
                x = w - x
            if s.mirror_y:
                y = h - y

            if s.rotate_90:
                x, y = y, w - x

            x = x * scale_x + s.offset_x_mm + s.calib_offset_x_mm
            y = y * scale_y + s.offset_y_mm + s.calib_offset_y_mm
            dst.points.append(PointD(x, y))

        if not dst.closed and len(dst.points) >= 3:
            if dist(dst.points[0], dst.points[-1]) <= 0.05:
                dst.closed = True

        if s.enable_closed_overcut and dst.closed and s.closed_overcut_mm > 0.001:
            _apply_closed_overcut(dst, s.closed_overcut_mm)

        if s.enable_blade_offset and s.blade_offset_mm > 0.001:
            dst = _apply_blade_offset(dst, s.blade_offset_mm)

        if len(dst.points) >= 2:
            transformed.append(dst)

    final_w = scan_w * scale_x + max(0.0, s.offset_x_mm + s.calib_offset_x_mm)
    final_h = scan_h * scale_y + max(0.0, s.offset_y_mm + s.calib_offset_y_mm)

    f_min_x, f_min_y, f_max_x, f_max_y = 0.0, 0.0, final_w, final_h
    for p in transformed:
        for pt in p.points:
            if pt.x < f_min_x:
                f_min_x = pt.x
            if pt.x > f_max_x:
                f_max_x = pt.x
            if pt.y < f_min_y:
                f_min_y = pt.y
            if pt.y > f_max_y:
                f_max_y = pt.y

    # In direct cut mode (no laser marks), shift positive so nothing cuts below (0,0).
    # In TB25 laser mark scan mode, preserve signed calibration nudges relative to Mark 1.
    if not s.include_tb_header:
        shift_x = -f_min_x if f_min_x < 0 else 0.0
        shift_y = -f_min_y if f_min_y < 0 else 0.0
        if shift_x > 0 or shift_y > 0:
            for p in transformed:
                p.points = [PointD(pt.x + shift_x, pt.y + shift_y) for pt in p.points]
            f_max_x += shift_x
            f_max_y += shift_y

    cut_len = 0.0
    travel_len = 0.0
    total_pts = 0
    cur_pen = PointD(0.0, 0.0)

    std_parts: List[str] = ["IN;PA;"]
    if s.include_speed_force:
        std_parts.append(f"VS{max(1, int(s.cut_speed))};FS{max(1, int(s.cut_force))};")
    std_parts.append("PU0,0;")

    width_u = max(1, int(round(f_max_x * UNITS_PER_MM)))
    height_u = max(1, int(round(f_max_y * UNITS_PER_MM)))
    tb_width_u = max(1, int(round(scan_w * UNITS_PER_MM)))
    tb_height_u = max(1, int(round(scan_h * UNITS_PER_MM)))
    raw_max_x_u = int(round(b_max_x * UNITS_PER_MM))
    raw_min_y_u = int(round(b_min_y * UNITS_PER_MM))

    tb_parts: List[str] = [f"TB25,{tb_width_u},{tb_height_u};CT1;IN;PA;"]
    if s.include_speed_force:
        tb_parts.append(f"VS{max(1, int(s.cut_speed))};FS{max(1, int(s.cut_force))};")
    tb_parts.append("PU0,0;")

    for p in transformed:
        p0 = p.points[0]
        travel_len += dist(cur_pen, p0)
        x0 = int(round(p0.x * UNITS_PER_MM))
        y0 = int(round(p0.y * UNITS_PER_MM))
        up = f"PU{x0},{y0};PD{x0},{y0};"
        std_parts.append(up)
        tb_parts.append(up)
        total_pts += 1

        last_x, last_y = x0, y0
        prev = p0
        for pt in p.points[1:]:
            cut_len += dist(prev, pt)
            prev = pt

            xi = int(round(pt.x * UNITS_PER_MM))
            yi = int(round(pt.y * UNITS_PER_MM))
            if xi == last_x and yi == last_y:
                continue
            dn = f"PD{xi},{yi};"
            std_parts.append(dn)
            tb_parts.append(dn)
            last_x, last_y = xi, yi
            total_pts += 1
        cur_pen = prev

    std_parts.append("PU0,0;!PG;\r\n")
    tb_parts.append(f"PU{tb_width_u},0;!PG;\r\n")

    std_hpgl = "".join(std_parts)
    tb_hpgl = "".join(tb_parts)

    return ProcessedJob(
        paths=transformed,
        width_mm=f_max_x,
        height_mm=f_max_y,
        width_units=width_u,
        height_units=height_u,
        max_x_units=raw_max_x_u,
        min_y_units=raw_min_y_u,
        point_count=total_pts,
        cut_length_mm=cut_len,
        travel_length_mm=travel_len,
        hpgl=tb_hpgl if s.include_tb_header else std_hpgl,
        tb_hpgl=tb_hpgl,
    )


def build_test_square_hpgl(size_mm: float = 20.0) -> str:
    u = int(round(size_mm * UNITS_PER_MM))
    return f"IN;PA;PU0,0;PD0,0;PD{u},0;PD{u},{u};PD0,{u};PD0,0;PU0,0;!PG;\r\n"


def _apply_closed_overcut(path: CutPath, overcut_mm: float) -> None:
    if len(path.points) < 3:
        return
    remaining = overcut_mm
    orig_len = len(path.points)
    for i in range(1, orig_len):
        if remaining <= 0.001:
            break
        a = path.points[i - 1]
        b = path.points[i]
        seg_len = dist(a, b)
        if seg_len < 1e-6:
            continue
        if seg_len <= remaining:
            path.points.append(PointD(b.x, b.y))
            remaining -= seg_len
        else:
            t = remaining / seg_len
            path.points.append(PointD(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t))
            remaining = 0.0


def _apply_blade_offset(src: CutPath, offset_mm: float) -> CutPath:
    if len(src.points) < 2:
        return src.clone()

    dst = CutPath(closed=src.closed)
    pts = src.points
    dst.points.append(PointD(pts[0].x, pts[0].y))

    for i in range(1, len(pts) - 1):
        a = pts[i - 1]
        b = pts[i]
        c = pts[i + 1]

        dx1, dy1 = b.x - a.x, b.y - a.y
        dx2, dy2 = c.x - b.x, c.y - b.y
        len1 = math.hypot(dx1, dy1)
        len2 = math.hypot(dx2, dy2)

        if len1 < 1e-5 or len2 < 1e-5:
            dst.points.append(PointD(b.x, b.y))
            continue

        ux1, uy1 = dx1 / len1, dy1 / len1
        ux2, uy2 = dx2 / len2, dy2 / len2

        dot = max(-1.0, min(1.0, ux1 * ux2 + uy1 * uy2))
        angle = math.acos(dot)

        # Only apply corner overcut/swivel on meaningful turns (> ~15 degrees)
        if angle < 0.26:
            dst.points.append(PointD(b.x, b.y))
            continue

        dst.points.append(PointD(b.x + ux1 * offset_mm, b.y + uy1 * offset_mm))
        dst.points.append(PointD(b.x + ux2 * offset_mm, b.y + uy2 * offset_mm))

    p_prev = pts[-2]
    p_last = pts[-1]
    fdx, fdy = p_last.x - p_prev.x, p_last.y - p_prev.y
    flen = math.hypot(fdx, fdy)
    if flen > 1e-5:
        dst.points.append(PointD(p_last.x + (fdx / flen) * offset_mm, p_last.y + (fdy / flen) * offset_mm))
    else:
        dst.points.append(PointD(p_last.x, p_last.y))

    return dst
