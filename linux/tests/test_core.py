from __future__ import annotations

import socket
import tempfile
import threading
import unittest
from pathlib import Path

from universalcut.contour import generate_offset_contours
from universalcut.cut_processor import UNITS_PER_MM, build_test_square_hpgl, process_job
from universalcut.importers import load_file, load_plt, load_svg
from universalcut.models import AppSettings, CutJob, CutPath, PointD
from universalcut.tracedraw_bridge import (
    add_marks_to_document,
    convert_with_tracedraw,
    delete_layer_in_document,
    detect_tracedraw,
    load_via_tracedraw,
    trace_contour_in_document,
)
from universalcut.transport import send_tcp


class TestModelsAndSettings(unittest.TestCase):
    def test_settings_roundtrip(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            p = Path(td) / "settings.ini"
            s = AppSettings(
                last_document="/tmp/demo.tdraw",
                mark_size_mm=6.5,
                rotate_90=False,
                mirror_x=True,
                calib_scale_x_pct=101.25,
                transport_type="Tcp",
                tcp_ip="10.0.0.5",
                tcp_port=9101,
            )
            s.save(p)
            loaded = AppSettings.load(p)
            self.assertEqual(loaded.last_document, "/tmp/demo.tdraw")
            self.assertAlmostEqual(loaded.mark_size_mm, 6.5)
            self.assertFalse(loaded.rotate_90)
            self.assertTrue(loaded.mirror_x)
            self.assertAlmostEqual(loaded.calib_scale_x_pct, 101.25)
            self.assertEqual(loaded.transport_type, "Tcp")
            self.assertEqual(loaded.tcp_ip, "10.0.0.5")
            self.assertEqual(loaded.tcp_port, 9101)


class TestCutProcessor(unittest.TestCase):
    def test_square_standard_and_tb25_hpgl(self) -> None:
        sq = CutPath(
            points=[
                PointD(0, 0),
                PointD(50, 0),
                PointD(50, 30),
                PointD(0, 30),
                PointD(0, 0),
            ],
            closed=True,
        )
        job = CutJob(source_name="sq", paths=[sq])
        s = AppSettings(
            rotate_90=True,
            enable_blade_offset=True,
            blade_offset_mm=0.25,
            enable_closed_overcut=True,
            closed_overcut_mm=0.40,
            include_tb_header=True,
            include_speed_force=True,
            cut_speed=25,
            cut_force=90,
        )
        proc = process_job(job, s)
        # Rotate 90 swaps 50x30 -> 30x50 mm (1200x2000 units)
        self.assertTrue(proc.hpgl.startswith("TB25,1200,2000;CT1;IN;PA;VS25;FS90;PU0,0;"))
        self.assertTrue(proc.hpgl.endswith("PU1200,0;!PG;\r\n"))
        self.assertGreater(proc.cut_length_mm, 160.0)

        s.include_tb_header = False
        proc_std = process_job(job, s)
        self.assertTrue(proc_std.hpgl.startswith("IN;PA;VS25;FS90;PU0,0;"))
        self.assertTrue(proc_std.hpgl.endswith("PU0,0;!PG;\r\n"))

    def test_square_helper(self) -> None:
        hpgl = build_test_square_hpgl(20.0)
        u = int(round(20.0 * UNITS_PER_MM))
        self.assertIn(f"PD{u},{u};", hpgl)


class TestImportersAndTraceDraw(unittest.TestCase):
    SAMPLE_SVG = """<?xml version="1.0" encoding="UTF-8"?>
<svg xmlns="http://www.w3.org/2000/svg" width="100mm" height="100mm" viewBox="0 0 100 100">
  <rect x="20" y="20" width="40" height="30" fill="none" stroke="#000000" stroke-width="0.5"/>
</svg>
"""

    def test_plt_importer(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            p = Path(td) / "test.plt"
            p.write_text(build_test_square_hpgl(20.0), encoding="ascii")
            job = load_plt(p)
            self.assertEqual(len(job.paths), 1)
            mnx, mny, mxx, mxy = job.compute_raw_bounds()
            self.assertAlmostEqual(mxx - mnx, 20.0, places=2)
            self.assertAlmostEqual(mxy - mny, 20.0, places=2)

    def test_svg_contour_marks_and_cleanup(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            svg_path = Path(td) / "sticker.svg"
            svg_path.write_text(self.SAMPLE_SVG, encoding="utf-8")
            s = AppSettings(contour_offset_mm=2.0, mark_size_mm=5.0, mark_offset_x_mm=5.0, mark_offset_y_mm=5.0)

            msg_c, out_c = trace_contour_in_document(svg_path, s)
            self.assertIn("TraceLayer", msg_c)
            self.assertEqual(out_c, svg_path)

            msg_m, out_m = add_marks_to_document(svg_path, s)
            self.assertIn("MarkLayer", msg_m)
            self.assertEqual(out_m, svg_path)

            job = load_svg(svg_path, contour_mode=True, auto_trace_layer=True, include_marks_bounds=True)
            self.assertIn("[TraceLayer]", job.source_name)
            self.assertTrue(job.has_bounds_override)
            # Original 40x30 + 2mm offset each side = 44x34; + 5mm mark offset each side = 54x44
            self.assertAlmostEqual(job.bound_max_x - job.bound_min_x, 54.0, places=1)
            self.assertAlmostEqual(job.bound_max_y - job.bound_min_y, 44.0, places=1)

            msg_d, _ = delete_layer_in_document(svg_path, "TraceLayer")
            self.assertIn("Deleted TraceLayer", msg_d)

    def test_tracedraw_cli_tdraw_roundtrip(self) -> None:
        st = detect_tracedraw()
        self.assertIsNotNone(st.cli_bin, "tracedraw-cli should be installed")
        with tempfile.TemporaryDirectory() as td:
            svg_in = Path(td) / "input.svg"
            tdraw_file = Path(td) / "design.tdraw"
            svg_in.write_text(self.SAMPLE_SVG, encoding="utf-8")

            convert_with_tracedraw(svg_in, tdraw_file)
            self.assertTrue(tdraw_file.exists())
            self.assertGreater(tdraw_file.stat().st_size, 0)

            s = AppSettings()
            job = load_via_tracedraw(tdraw_file, s, contour_mode=False)
            self.assertGreaterEqual(len(job.paths), 1)

            # Also verify load_file dispatches .tdraw automatically
            job2 = load_file(tdraw_file, s, contour_mode=True)
            self.assertGreaterEqual(len(job2.paths), 1)

    def test_shape_hugging_offset_contour(self) -> None:
        import math
        # Two separated circles (radius 10 mm at x=20 and x=60)
        def make_circle(cx: float, cy: float, r: float) -> CutPath:
            pts = [
                PointD(cx + r * math.cos(2 * math.pi * i / 36), cy + r * math.sin(2 * math.pi * i / 36))
                for i in range(37)
            ]
            return CutPath(points=pts, closed=True)

        contours = generate_offset_contours([make_circle(20, 20, 10), make_circle(60, 20, 10)], offset_mm=2.0)
        # Should produce 2 distinct shape-hugging contours (not 1 big bounding box)
        self.assertEqual(len(contours), 2)
        for c in contours:
            self.assertTrue(c.closed)
            self.assertGreater(len(c.points), 8)
            xs = [p.x for p in c.points]
            ys = [p.y for p in c.points]
            # Diameter should be ~24 mm (radius 10 + offset 2)
            self.assertAlmostEqual(max(xs) - min(xs), 24.0, delta=0.6)
            self.assertAlmostEqual(max(ys) - min(ys), 24.0, delta=0.6)


class TestTransportTcp(unittest.TestCase):
    def test_tcp_loopback_streaming(self) -> None:
        received = bytearray()
        srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        srv.bind(("127.0.0.1", 0))
        port = srv.getsockname()[1]
        srv.listen(1)

        def accept_one() -> None:
            conn, _ = srv.accept()
            with conn:
                while True:
                    chunk = conn.recv(4096)
                    if not chunk:
                        break
                    received.extend(chunk)
            srv.close()

        t = threading.Thread(target=accept_one, daemon=True)
        t.start()

        payload = build_test_square_hpgl(20.0).encode("ascii") * 20
        progress: list[int] = []
        send_tcp("127.0.0.1", port, payload, on_progress=progress.append)
        t.join(timeout=3.0)

        self.assertEqual(bytes(received), payload)
        self.assertTrue(progress)
        self.assertEqual(progress[-1], 100)


if __name__ == "__main__":
    unittest.main()
