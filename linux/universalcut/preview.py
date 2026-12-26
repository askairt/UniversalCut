from __future__ import annotations

import math
from typing import Optional

import gi

gi.require_version("Gtk", "4.0")
from gi.repository import Gtk  # noqa: E402

from .models import ProcessedJob


class PreviewWidget(Gtk.DrawingArea):
    def __init__(self) -> None:
        super().__init__()
        self._job: Optional[ProcessedJob] = None
        self._show_travel: bool = True
        self.set_hexpand(True)
        self.set_vexpand(True)
        self.set_content_width(440)
        self.set_content_height(380)
        self.set_draw_func(self._on_draw)

    def set_job(self, job: Optional[ProcessedJob], show_travel: bool) -> None:
        self._job = job
        self._show_travel = show_travel
        self.queue_draw()

    def _on_draw(self, area: Gtk.DrawingArea, cr, width: int, height: int) -> None:
        # Dark canvas background (#12161d)
        cr.set_source_rgb(18 / 255.0, 22 / 255.0, 29 / 255.0)
        cr.paint()

        pad = 28.0
        w = max(10.0, width - pad * 2.0)
        h = max(10.0, height - pad * 2.0)

        if self._job is None or not self._job.paths:
            cr.set_source_rgb(130 / 255.0, 145 / 255.0, 165 / 255.0)
            cr.select_font_face("Sans", 0, 0)
            cr.set_font_size(13.0)
            lines = [
                "Open a .TDRAW / .CDR / .SVG / .PLT file",
                "or edit in TraceDraw and save to preview",
            ]
            for idx, text in enumerate(lines):
                ext = cr.text_extents(text)
                tx = (width - ext.width) * 0.5
                ty = height * 0.5 + (idx - 0.5) * 20.0
                cr.move_to(tx, ty)
                cr.show_text(text)
            return

        jw = max(1.0, self._job.width_mm)
        jh = max(1.0, self._job.height_mm)
        scale = min(w / jw, h / jh)
        draw_w = jw * scale
        draw_h = jh * scale
        ox = pad + (w - draw_w) * 0.5
        oy = pad + (h - draw_h) * 0.5

        # Adaptive grid
        step_mm = 10.0
        if max(jw, jh) > 400:
            step_mm = 50.0
        elif max(jw, jh) > 200:
            step_mm = 20.0

        cr.set_source_rgb(32 / 255.0, 40 / 255.0, 52 / 255.0)
        cr.set_line_width(1.0)
        gx = 0.0
        while gx <= jw + 0.01:
            sx = ox + gx * scale
            cr.move_to(sx, oy)
            cr.line_to(sx, oy + draw_h)
            gx += step_mm
        gy = 0.0
        while gy <= jh + 0.01:
            sy = oy + draw_h - gy * scale
            cr.move_to(ox, sy)
            cr.line_to(ox + draw_w, sy)
            gy += step_mm
        cr.stroke()

        # Dashed bounding box
        cr.save()
        cr.set_source_rgb(80 / 255.0, 96 / 255.0, 120 / 255.0)
        cr.set_line_width(1.0)
        cr.set_dash([5.0, 4.0])
        cr.rectangle(ox, oy, draw_w, draw_h)
        cr.stroke()
        cr.restore()

        # Travel moves (pen-up red dotted)
        if self._show_travel:
            cr.save()
            cr.set_source_rgba(239 / 255.0, 68 / 255.0, 68 / 255.0, 0.45)
            cr.set_line_width(1.0)
            cr.set_dash([2.0, 3.0])
            cur_x, cur_y = ox, oy + draw_h
            for p in self._job.paths:
                if len(p.points) < 2:
                    continue
                p0x = ox + p.points[0].x * scale
                p0y = oy + draw_h - p.points[0].y * scale
                cr.move_to(cur_x, cur_y)
                cr.line_to(p0x, p0y)
                last = p.points[-1]
                cur_x = ox + last.x * scale
                cur_y = oy + draw_h - last.y * scale
            cr.stroke()
            cr.restore()

        # Cut paths (cyan)
        cr.set_source_rgb(56 / 255.0, 189 / 255.0, 248 / 255.0)
        cr.set_line_width(1.6)
        for p in self._job.paths:
            if len(p.points) < 2:
                continue
            cr.move_to(ox + p.points[0].x * scale, oy + draw_h - p.points[0].y * scale)
            for pt in p.points[1:]:
                cr.line_to(ox + pt.x * scale, oy + draw_h - pt.y * scale)
        cr.stroke()

        # Origin (0,0) marker at bottom-left
        zx = ox
        zy = oy + draw_h
        cr.set_source_rgb(34 / 255.0, 197 / 255.0, 94 / 255.0)
        cr.set_line_width(2.0)
        cr.move_to(zx - 6, zy)
        cr.line_to(zx + 14, zy)
        cr.move_to(zx, zy + 6)
        cr.line_to(zx, zy - 14)
        cr.stroke()
        cr.arc(zx, zy, 3.2, 0, math.tau)
        cr.fill()

        # Top-left dimension overlay
        cr.set_source_rgb(180 / 255.0, 195 / 255.0, 215 / 255.0)
        cr.select_font_face("Sans", 0, 0)
        cr.set_font_size(11.5)
        dim_text = (
            f"{self._job.width_mm:.1f} mm × {self._job.height_mm:.1f} mm  |  "
            f"{len(self._job.paths)} paths  |  Cut: {self._job.cut_length_mm / 1000.0:.2f} m"
        )
        cr.move_to(10, 18)
        cr.show_text(dim_text)
