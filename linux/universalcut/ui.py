from __future__ import annotations

import datetime
import os
import threading
from pathlib import Path
from typing import List, Optional

import gi

gi.require_version("Gdk", "4.0")
gi.require_version("Gtk", "4.0")
from gi.repository import Gdk, Gio, GLib, Gtk  # noqa: E402

from .cut_processor import build_test_square_hpgl, process_job
from .importers import load_file
from .models import AppSettings, CutJob, MarkProfileStore, ProcessedJob
from .preview import PreviewWidget
from .tracedraw_bridge import (
    add_marks_to_document,
    delete_layer_in_document,
    detect_tracedraw,
    find_tracedraw_active_document,
    launch_tracedraw,
    process_svg_clipboard_contour_and_marks,
    trace_contour_in_document,
)
from .transport import (
    UsbDeviceInfo,
    list_printers,
    list_serial_ports,
    list_usb_plotters,
    send_hpgl,
)


class MainWindow(Gtk.ApplicationWindow):
    def __init__(self, app: Gtk.Application) -> None:
        super().__init__(application=app)
        self.set_title("UniversalCut — TraceDraw Cut & Plot Studio (Linux)")
        self.set_default_size(940, 620)

        self._apply_compact_css()
        self._settings = AppSettings.load()
        self._active_doc: Optional[Path] = Path(self._settings.last_document) if self._settings.last_document else None
        self._quick_folder: Optional[Path] = Path(self._settings.quick_folder) if self._settings.quick_folder else None
        self._quick_files: List[Path] = []
        self._active_doc_mtime: float = 0.0
        self._raw_job: Optional[CutJob] = None
        self._processed: Optional[ProcessedJob] = None
        self._usb_devices: List[UsbDeviceInfo] = []
        self._serial_ports: List[str] = []
        self._printers: List[str] = []
        self._cancel_event: Optional[threading.Event] = None
        self._suppress_preview = True

        self._build_ui()
        self._apply_settings_to_ui()
        self._refresh_tracedraw_status()
        self._refresh_devices()
        self._refresh_quick_folder()
        self._suppress_preview = False

        if self._active_doc and self._active_doc.exists():
            self._set_active_document(self._active_doc, load_now=True)

        # Poll active document mtime every 1.5s for TraceDraw auto-reload
        GLib.timeout_add(1500, self._poll_active_document)
        self.connect("close-request", self._on_close_request)

    def _apply_compact_css(self) -> None:
        css = b"""
        button { min-height: 24px; padding: 2px 8px; }
        entry, spinbutton, dropdown > button { min-height: 24px; padding: 1px 6px; }
        notebook > header > tabs > tab { padding: 3px 8px; min-height: 24px; }
        checkbutton { min-height: 22px; }
        frame > label { font-size: 0.9em; font-weight: 600; }
        list row { padding: 2px 6px; min-height: 22px; }
        """
        provider = Gtk.CssProvider()
        provider.load_from_data(css)
        display = Gdk.Display.get_default()
        if display is not None:
            Gtk.StyleContext.add_provider_for_display(
                display, provider, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION
            )

    def _build_ui(self) -> None:
        root = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0)
        self.set_child(root)

        # Header
        header = Gtk.HeaderBar()
        title_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=0)
        lbl_t = Gtk.Label(label="UniversalCut (Linux)")
        lbl_t.add_css_class("title")
        lbl_s = Gtk.Label(label="TraceDraw • TDRAW / CDR / SVG / PLT")
        lbl_s.add_css_class("subtitle")
        title_box.append(lbl_t)
        title_box.append(lbl_s)
        header.set_title_widget(title_box)
        self.set_titlebar(header)

        body = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        body.set_margin_top(6)
        body.set_margin_bottom(6)
        body.set_margin_start(8)
        body.set_margin_end(8)
        body.set_vexpand(True)
        root.append(body)

        # Left column: Preview + Stats + Activity Log
        left = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4)
        left.set_hexpand(True)
        left.set_vexpand(True)
        body.append(left)

        self._preview = PreviewWidget()
        left.append(self._preview)

        self._lbl_stats = Gtk.Label(label="No job loaded", xalign=0.0)
        left.append(self._lbl_stats)

        lbl_log = Gtk.Label(label="Activity Log", xalign=0.0)
        lbl_log.add_css_class("heading")
        left.append(lbl_log)

        log_scroll = Gtk.ScrolledWindow()
        log_scroll.set_min_content_height(90)
        log_scroll.set_policy(Gtk.PolicyType.AUTOMATIC, Gtk.PolicyType.AUTOMATIC)
        self._log_view = Gtk.TextView(editable=False, cursor_visible=False, monospace=True)
        self._log_buf = self._log_view.get_buffer()
        log_scroll.set_child(self._log_view)
        left.append(log_scroll)

        # Right column: TraceDraw status + Notebook tabs + Output footer
        right = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
        right.set_size_request(430, -1)
        body.append(right)

        # TraceDraw Connection Frame
        conn_frame = Gtk.Frame(label="TraceDraw Connection")
        conn_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4)
        conn_box.set_margin_top(4)
        conn_box.set_margin_bottom(5)
        conn_box.set_margin_start(6)
        conn_box.set_margin_end(6)
        conn_frame.set_child(conn_box)

        self._lbl_td_status = Gtk.Label(label="Checking TraceDraw...", xalign=0.0)
        self._lbl_doc_info = Gtk.Label(label="Doc: (none selected)", xalign=0.0)
        self._lbl_doc_info.set_ellipsize(2)  # PANGO_ELLIPSIZE_MIDDLE
        conn_box.append(self._lbl_td_status)
        conn_box.append(self._lbl_doc_info)

        conn_btn_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=4)
        self._chk_auto_reload = Gtk.CheckButton(label="Auto-reload")
        self._chk_auto_reload.set_hexpand(True)
        btn_refresh_td = Gtk.Button(label="Refresh")
        btn_refresh_td.connect("clicked", lambda *_: self._refresh_tracedraw_status())
        btn_launch_td = Gtk.Button(label="Open TraceDraw")
        btn_launch_td.add_css_class("suggested-action")
        btn_launch_td.connect("clicked", lambda *_: self._on_launch_tracedraw())
        conn_btn_row.append(self._chk_auto_reload)
        conn_btn_row.append(btn_refresh_td)
        conn_btn_row.append(btn_launch_td)
        conn_box.append(conn_btn_row)
        right.append(conn_frame)

        # Tabs
        nb = Gtk.Notebook()
        nb.set_vexpand(True)
        nb.append_page(self._build_source_tab(), Gtk.Label(label="Source"))
        nb.append_page(self._build_cut_tab(), Gtk.Label(label="Cut & Blade"))
        nb.append_page(self._build_calib_tab(), Gtk.Label(label="Calib"))
        nb.append_page(self._build_marks_tab(), Gtk.Label(label="Marks"))
        nb.append_page(self._build_output_tab(), Gtk.Label(label="Plotter"))
        right.append(nb)

        # Footer: Progress + Send / Cancel / Save .PLT
        self._progress = Gtk.ProgressBar()
        right.append(self._progress)

        footer = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=6)
        self._btn_send = Gtk.Button(label="Send to Plotter")
        self._btn_send.add_css_class("suggested-action")
        self._btn_send.set_hexpand(True)
        self._btn_send.connect("clicked", lambda *_: self._on_send_to_plotter())

        self._btn_cancel = Gtk.Button(label="Cancel")
        self._btn_cancel.set_sensitive(False)
        self._btn_cancel.connect("clicked", lambda *_: self._on_cancel_send())

        btn_save_plt = Gtk.Button(label="Save .PLT...")
        btn_save_plt.connect("clicked", lambda *_: self._on_save_plt())

        footer.append(self._btn_send)
        footer.append(self._btn_cancel)
        footer.append(btn_save_plt)
        right.append(footer)

    def _make_spin(self, val: float, lo: float, hi: float, step: float, digits: int = 2) -> Gtk.SpinButton:
        adj = Gtk.Adjustment(value=val, lower=lo, upper=hi, step_increment=step, page_increment=step * 5)
        spin = Gtk.SpinButton(adjustment=adj, climb_rate=step, digits=digits)
        spin.set_width_chars(6)
        return spin

    def _build_source_tab(self) -> Gtk.Widget:
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=5)
        box.set_margin_top(6)
        box.set_margin_bottom(6)
        box.set_margin_start(6)
        box.set_margin_end(6)

        row_top = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=5)
        btn_open = Gtk.Button(label="Open File...")
        btn_open.add_css_class("suggested-action")
        btn_open.connect("clicked", lambda *_: self._on_open_file())
        btn_clip = Gtk.Button(label="Clipboard: Contour + Marks")
        btn_clip.set_hexpand(True)
        btn_clip.connect("clicked", lambda *_: self._on_clipboard_contour_and_marks())
        row_top.append(btn_open)
        row_top.append(btn_clip)
        box.append(row_top)

        row1 = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=5)
        b_contour = Gtk.Button(label="1. Trace Contour")
        b_contour.set_hexpand(True)
        b_contour.connect("clicked", lambda *_: self._on_trace_contour())
        b_marks = Gtk.Button(label="2. Add Marks")
        b_marks.set_hexpand(True)
        b_marks.connect("clicked", lambda *_: self._on_add_marks())
        row1.append(b_contour)
        row1.append(b_marks)
        box.append(row1)

        row2 = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=5)
        b_load_contour = Gtk.Button(label="3. Load Contour")
        b_load_contour.set_hexpand(True)
        b_load_contour.connect("clicked", lambda *_: self._reload_active_doc(contour_mode=True))
        b_load_all = Gtk.Button(label="Load All Paths")
        b_load_all.set_hexpand(True)
        b_load_all.connect("clicked", lambda *_: self._reload_active_doc(contour_mode=False))
        row2.append(b_load_contour)
        row2.append(b_load_all)
        box.append(row2)

        row3 = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=5)
        b_del_trace = Gtk.Button(label="Del TraceLayer")
        b_del_trace.set_hexpand(True)
        b_del_trace.connect("clicked", lambda *_: self._on_delete_layer("TraceLayer"))
        b_del_marks = Gtk.Button(label="Del MarkLayer")
        b_del_marks.set_hexpand(True)
        b_del_marks.connect("clicked", lambda *_: self._on_delete_layer("MarkLayer"))
        row3.append(b_del_trace)
        row3.append(b_del_marks)
        box.append(row3)

        # Quick-Access Folder (.svg / .plt)
        qf_frame = Gtk.Frame(label="Quick Access (.svg / .plt)")
        qf_frame.set_vexpand(True)
        qf_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4)
        qf_box.set_margin_top(4)
        qf_box.set_margin_bottom(4)
        qf_box.set_margin_start(6)
        qf_box.set_margin_end(6)
        qf_frame.set_child(qf_box)

        qf_bar = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=4)
        self._lbl_quick_folder = Gtk.Label(label="(No folder selected)", xalign=0.0)
        self._lbl_quick_folder.set_ellipsize(2)  # PANGO_ELLIPSIZE_MIDDLE
        self._lbl_quick_folder.set_hexpand(True)
        btn_pick_folder = Gtk.Button(label="Folder...")
        btn_pick_folder.connect("clicked", lambda *_: self._on_pick_quick_folder())
        btn_ref_folder = Gtk.Button(label="↻")
        btn_ref_folder.set_tooltip_text("Refresh file list")
        btn_ref_folder.connect("clicked", lambda *_: self._refresh_quick_folder())
        qf_bar.append(self._lbl_quick_folder)
        qf_bar.append(btn_pick_folder)
        qf_bar.append(btn_ref_folder)
        qf_box.append(qf_bar)

        qf_scroll = Gtk.ScrolledWindow()
        qf_scroll.set_vexpand(True)
        qf_scroll.set_min_content_height(130)
        qf_scroll.set_policy(Gtk.PolicyType.NEVER, Gtk.PolicyType.AUTOMATIC)
        self._quick_list = Gtk.ListBox()
        self._quick_list.set_selection_mode(Gtk.SelectionMode.SINGLE)
        self._quick_list.connect("row-activated", self._on_quick_file_activated)
        self._quick_list.connect("row-selected", self._on_quick_file_selected)
        qf_scroll.set_child(self._quick_list)
        qf_box.append(qf_scroll)

        box.append(qf_frame)
        return box

    def _on_pick_quick_folder(self) -> None:
        dialog = Gtk.FileDialog(title="Select Quick-Access Folder (.svg / .plt)")
        if self._quick_folder and self._quick_folder.is_dir():
            dialog.set_initial_folder(Gio.File.new_for_path(str(self._quick_folder)))

        def on_done(dlg, res):
            try:
                f = dlg.select_folder_finish(res)
                if f and f.get_path():
                    self._quick_folder = Path(f.get_path())
                    self._settings.quick_folder = str(self._quick_folder)
                    self._refresh_quick_folder()
            except GLib.Error:
                pass

        dialog.select_folder(self, None, on_done)

    def _refresh_quick_folder(self) -> None:
        while True:
            row = self._quick_list.get_row_at_index(0)
            if row is None:
                break
            self._quick_list.remove(row)
        self._quick_files = []

        if not self._quick_folder or not self._quick_folder.is_dir():
            self._lbl_quick_folder.set_text("(No folder selected)")
            return

        self._lbl_quick_folder.set_text(str(self._quick_folder))
        try:
            files = sorted(
                (
                    p for p in self._quick_folder.iterdir()
                    if p.is_file() and p.suffix.lower() in (".svg", ".plt", ".hpgl")
                ),
                key=lambda p: p.name.lower(),
            )
        except OSError as exc:
            self._log(f"Folder read error: {exc}")
            return

        self._quick_files = files
        for p in files:
            lbl = Gtk.Label(label=p.name, xalign=0.0)
            lbl.set_ellipsize(2)
            row = Gtk.ListBoxRow()
            row.set_child(lbl)
            self._quick_list.append(row)

    def _on_quick_file_selected(self, _lb: Gtk.ListBox, row: Optional[Gtk.ListBoxRow]) -> None:
        if row is None:
            return
        idx = row.get_index()
        if 0 <= idx < len(self._quick_files):
            self._set_active_document(self._quick_files[idx], load_now=True)

    def _on_quick_file_activated(self, _lb: Gtk.ListBox, row: Gtk.ListBoxRow) -> None:
        self._on_quick_file_selected(_lb, row)

    def _build_cut_tab(self) -> Gtk.Widget:
        grid = Gtk.Grid(column_spacing=6, row_spacing=4)
        grid.set_margin_top(6)
        grid.set_margin_bottom(6)
        grid.set_margin_start(6)
        grid.set_margin_end(6)

        self._chk_rotate90 = Gtk.CheckButton(label="Rotate 90°")
        self._chk_mirror_x = Gtk.CheckButton(label="Mirror X (HTV)")
        self._chk_mirror_y = Gtk.CheckButton(label="Mirror Y")
        self._chk_show_travel = Gtk.CheckButton(label="Travel lines")
        grid.attach(self._chk_rotate90, 0, 0, 1, 1)
        grid.attach(self._chk_mirror_x, 1, 0, 1, 1)
        grid.attach(self._chk_mirror_y, 2, 0, 1, 1)
        grid.attach(self._chk_show_travel, 3, 0, 1, 1)

        self._chk_auto_trace = Gtk.CheckButton(label="Contour mode uses TraceLayer automatically")
        self._chk_include_marks = Gtk.CheckButton(label="Include MarkLayer bounds when loading Contour")
        grid.attach(self._chk_auto_trace, 0, 1, 4, 1)
        grid.attach(self._chk_include_marks, 0, 2, 4, 1)

        grid.attach(Gtk.Label(label="Origin X (mm):", xalign=0.0), 0, 3, 1, 1)
        self._sp_off_x = self._make_spin(0.0, -200, 500, 0.5, 2)
        grid.attach(self._sp_off_x, 1, 3, 1, 1)
        grid.attach(Gtk.Label(label="Origin Y (mm):", xalign=0.0), 2, 3, 1, 1)
        self._sp_off_y = self._make_spin(0.0, -200, 500, 0.5, 2)
        grid.attach(self._sp_off_y, 3, 3, 1, 1)

        grid.attach(Gtk.Label(label="Margin (mm):", xalign=0.0), 0, 4, 1, 1)
        self._sp_margin = self._make_spin(0.0, 0, 50, 0.5, 1)
        grid.attach(self._sp_margin, 1, 4, 1, 1)
        grid.attach(Gtk.Label(label="Flatness (mm):", xalign=0.0), 2, 4, 1, 1)
        self._sp_flatness = self._make_spin(0.08, 0.01, 0.50, 0.01, 2)
        grid.attach(self._sp_flatness, 3, 4, 1, 1)

        self._chk_blade = Gtk.CheckButton(label="Drag-knife blade offset (mm):")
        self._sp_blade = self._make_spin(0.25, 0.05, 1.50, 0.05, 2)
        grid.attach(self._chk_blade, 0, 5, 2, 1)
        grid.attach(self._sp_blade, 2, 5, 2, 1)

        self._chk_overcut = Gtk.CheckButton(label="Closed-path overcut (mm):")
        self._sp_overcut = self._make_spin(0.40, 0.05, 3.00, 0.05, 2)
        grid.attach(self._chk_overcut, 0, 6, 2, 1)
        grid.attach(self._sp_overcut, 2, 6, 2, 1)

        self._chk_speed_force = Gtk.CheckButton(label="Send HPGL VS/FS (speed / force):")
        self._sp_speed = self._make_spin(30, 1, 100, 1, 0)
        self._sp_force = self._make_spin(80, 1, 500, 5, 0)
        grid.attach(self._chk_speed_force, 0, 7, 2, 1)
        grid.attach(self._sp_speed, 2, 7, 1, 1)
        grid.attach(self._sp_force, 3, 7, 1, 1)

        self._chk_tb_header = Gtk.CheckButton(label="Laser Mark Scan (Jinka TB25,W,H;CT1; before cut)")
        grid.attach(self._chk_tb_header, 0, 8, 4, 1)

        for chk in (
            self._chk_rotate90, self._chk_mirror_x, self._chk_mirror_y,
            self._chk_show_travel, self._chk_blade, self._chk_overcut,
            self._chk_speed_force, self._chk_tb_header,
        ):
            chk.connect("toggled", self._on_setting_changed)
        for sp in (
            self._sp_off_x, self._sp_off_y, self._sp_margin,
            self._sp_blade, self._sp_overcut, self._sp_speed, self._sp_force,
        ):
            sp.connect("value-changed", self._on_setting_changed)

        return grid

    def _build_calib_tab(self) -> Gtk.Widget:
        grid = Gtk.Grid(column_spacing=6, row_spacing=5)
        grid.set_margin_top(6)
        grid.set_margin_bottom(6)
        grid.set_margin_start(6)
        grid.set_margin_end(6)

        grid.attach(Gtk.Label(label="Calib Offset X (mm):", xalign=0.0), 0, 0, 1, 1)
        self._sp_cal_ox = self._make_spin(0.0, -50, 50, 0.1, 2)
        grid.attach(self._sp_cal_ox, 1, 0, 1, 1)
        grid.attach(Gtk.Label(label="Calib Offset Y (mm):", xalign=0.0), 2, 0, 1, 1)
        self._sp_cal_oy = self._make_spin(0.0, -50, 50, 0.1, 2)
        grid.attach(self._sp_cal_oy, 3, 0, 1, 1)

        grid.attach(Gtk.Label(label="Scale X (%):", xalign=0.0), 0, 1, 1, 1)
        self._sp_cal_sx = self._make_spin(100.0, 50.0, 150.0, 0.1, 3)
        grid.attach(self._sp_cal_sx, 1, 1, 1, 1)
        grid.attach(Gtk.Label(label="Scale Y (%):", xalign=0.0), 2, 1, 1, 1)
        self._sp_cal_sy = self._make_spin(100.0, 50.0, 150.0, 0.1, 3)
        grid.attach(self._sp_cal_sy, 3, 1, 1, 1)

        grid.attach(Gtk.Label(label="Target (mm):", xalign=0.0), 0, 2, 1, 1)
        self._sp_calc_target = self._make_spin(100.0, 1.0, 2000.0, 1.0, 2)
        grid.attach(self._sp_calc_target, 1, 2, 1, 1)
        grid.attach(Gtk.Label(label="Actual (mm):", xalign=0.0), 2, 2, 1, 1)
        self._sp_calc_actual = self._make_spin(100.0, 1.0, 2000.0, 0.1, 2)
        grid.attach(self._sp_calc_actual, 3, 2, 1, 1)

        btn_apply_x = Gtk.Button(label="Apply to Scale X")
        btn_apply_x.connect("clicked", lambda *_: self._apply_scale_calc(True))
        btn_apply_y = Gtk.Button(label="Apply to Scale Y")
        btn_apply_y.connect("clicked", lambda *_: self._apply_scale_calc(False))
        grid.attach(btn_apply_x, 0, 3, 2, 1)
        grid.attach(btn_apply_y, 2, 3, 2, 1)

        for sp in (self._sp_cal_ox, self._sp_cal_oy, self._sp_cal_sx, self._sp_cal_sy):
            sp.connect("value-changed", self._on_setting_changed)

        return grid

    def _build_marks_tab(self) -> Gtk.Widget:
        outer = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=5)
        outer.set_margin_top(6)
        outer.set_margin_bottom(6)
        outer.set_margin_start(6)
        outer.set_margin_end(6)

        # Profile bar
        prof_frame = Gtk.Frame(label="Mark & Contour Profiles")
        prof_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
        prof_box.set_margin_top(6)
        prof_box.set_margin_bottom(6)
        prof_box.set_margin_start(6)
        prof_box.set_margin_end(6)
        prof_frame.set_child(prof_box)

        row_load = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=6)
        self._mark_profiles = MarkProfileStore.load_all()
        self._mark_profile_names: List[str] = sorted(self._mark_profiles.keys())
        self._dd_mark_profile = Gtk.DropDown.new_from_strings(self._mark_profile_names or ["(None)"])
        self._dd_mark_profile.set_hexpand(True)
        btn_load_prof = Gtk.Button(label="Load")
        btn_load_prof.connect("clicked", lambda *_: self._on_load_mark_profile())
        btn_del_prof = Gtk.Button(label="Delete")
        btn_del_prof.connect("clicked", lambda *_: self._on_delete_mark_profile())
        row_load.append(self._dd_mark_profile)
        row_load.append(btn_load_prof)
        row_load.append(btn_del_prof)
        prof_box.append(row_load)

        row_save = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=6)
        self._ent_profile_name = Gtk.Entry()
        self._ent_profile_name.set_placeholder_text("New profile name (e.g. Sticker 8mm)")
        self._ent_profile_name.set_hexpand(True)
        btn_save_prof = Gtk.Button(label="Save Profile")
        btn_save_prof.add_css_class("suggested-action")
        btn_save_prof.connect("clicked", lambda *_: self._on_save_mark_profile())
        row_save.append(self._ent_profile_name)
        row_save.append(btn_save_prof)
        prof_box.append(row_save)
        outer.append(prof_frame)

        grid = Gtk.Grid(column_spacing=8, row_spacing=6)
        outer.append(grid)

        grid.attach(Gtk.Label(label="Mark size (mm):", xalign=0.0), 0, 0, 1, 1)
        self._sp_mark_size = self._make_spin(5.0, 1.0, 25.0, 0.5, 1)
        grid.attach(self._sp_mark_size, 1, 0, 1, 1)
        grid.attach(Gtk.Label(label="Thickness (mm):", xalign=0.0), 2, 0, 1, 1)
        self._sp_mark_thick = self._make_spin(0.6, 0.2, 3.0, 0.1, 2)
        grid.attach(self._sp_mark_thick, 3, 0, 1, 1)

        grid.attach(Gtk.Label(label="Mark Offset X (mm):", xalign=0.0), 0, 1, 1, 1)
        self._sp_mark_ox = self._make_spin(5.0, 0.0, 50.0, 0.5, 1)
        grid.attach(self._sp_mark_ox, 1, 1, 1, 1)
        grid.attach(Gtk.Label(label="Mark Offset Y (mm):", xalign=0.0), 2, 1, 1, 1)
        self._sp_mark_oy = self._make_spin(5.0, 0.0, 50.0, 0.5, 1)
        grid.attach(self._sp_mark_oy, 3, 1, 1, 1)

        self._chk_clear_marks = Gtk.CheckButton(label="Clear existing MarkLayer")
        self._chk_multi_marks = Gtk.CheckButton(label="Multi-sheet T-marks")
        grid.attach(self._chk_clear_marks, 0, 2, 2, 1)
        grid.attach(self._chk_multi_marks, 2, 2, 2, 1)

        grid.attach(Gtk.Label(label="Multi X count:", xalign=0.0), 0, 3, 1, 1)
        self._sp_multi_x = self._make_spin(2, 2, 10, 1, 0)
        grid.attach(self._sp_multi_x, 1, 3, 1, 1)
        grid.attach(Gtk.Label(label="Multi Y count:", xalign=0.0), 2, 3, 1, 1)
        self._sp_multi_y = self._make_spin(2, 2, 10, 1, 0)
        grid.attach(self._sp_multi_y, 3, 3, 1, 1)

        grid.attach(Gtk.Label(label="Contour offset (mm):", xalign=0.0), 0, 4, 2, 1)
        self._sp_contour_off = self._make_spin(2.0, 0.0, 30.0, 0.25, 2)
        grid.attach(self._sp_contour_off, 2, 4, 2, 1)

        self._chk_contour_round = Gtk.CheckButton(label="Round contour corners")
        self._chk_clear_contour = Gtk.CheckButton(label="Clear existing TraceLayer")
        grid.attach(self._chk_contour_round, 0, 5, 2, 1)
        grid.attach(self._chk_clear_contour, 2, 5, 2, 1)

        return outer

    def _refresh_mark_profile_dropdown(self, select_name: Optional[str] = None) -> None:
        self._mark_profile_names = sorted(self._mark_profiles.keys())
        labels = self._mark_profile_names or ["(No profiles)"]
        self._dd_mark_profile.set_model(Gtk.StringList.new(labels))
        if select_name and select_name in self._mark_profile_names:
            self._dd_mark_profile.set_selected(self._mark_profile_names.index(select_name))

    def _on_load_mark_profile(self) -> None:
        idx = self._dd_mark_profile.get_selected()
        if not (0 <= idx < len(self._mark_profile_names)):
            return
        name = self._mark_profile_names[idx]
        prof = self._mark_profiles.get(name)
        if not prof:
            return
        MarkProfileStore.apply_to_settings(prof, self._settings)
        self._suppress_preview = True
        self._apply_settings_to_ui()
        self._suppress_preview = False
        self._ent_profile_name.set_text(name)
        self._log(f"Loaded mark profile: {name}")

    def _on_save_mark_profile(self) -> None:
        name = self._ent_profile_name.get_text().strip()
        if not name:
            idx = self._dd_mark_profile.get_selected()
            if 0 <= idx < len(self._mark_profile_names):
                name = self._mark_profile_names[idx]
        if not name:
            self._log("Enter a profile name to save.")
            return
        s = self._sync_ui_to_settings()
        self._mark_profiles[name] = MarkProfileStore.extract_from_settings(s)
        MarkProfileStore.save_all(self._mark_profiles)
        self._refresh_mark_profile_dropdown(select_name=name)
        self._log(f"Saved mark profile: {name}")

    def _on_delete_mark_profile(self) -> None:
        idx = self._dd_mark_profile.get_selected()
        if not (0 <= idx < len(self._mark_profile_names)):
            return
        name = self._mark_profile_names[idx]
        self._mark_profiles.pop(name, None)
        MarkProfileStore.save_all(self._mark_profiles)
        self._refresh_mark_profile_dropdown()
        self._log(f"Deleted mark profile: {name}")

    def _build_output_tab(self) -> Gtk.Widget:
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=5)
        box.set_margin_top(6)
        box.set_margin_bottom(6)
        box.set_margin_start(6)
        box.set_margin_end(6)

        self._rb_usb = Gtk.CheckButton(label="USB Direct (/dev/usb/lp*)")
        self._rb_serial = Gtk.CheckButton(label="Serial / Virtual COM (/dev/ttyUSB*, ttyACM*)", group=self._rb_usb)
        self._rb_tcp = Gtk.CheckButton(label="TCP/IP Raw Socket (IP:9100)", group=self._rb_usb)
        self._rb_printer = Gtk.CheckButton(label="CUPS Raw Printer Queue (lp -o raw)", group=self._rb_usb)

        # USB row
        box.append(self._rb_usb)
        self._dd_usb = Gtk.DropDown.new_from_strings(["(No USB plotters found)"])
        box.append(self._dd_usb)

        # Serial row
        box.append(self._rb_serial)
        ser_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=6)
        self._dd_serial = Gtk.DropDown.new_from_strings(["/dev/ttyUSB0"])
        self._dd_serial.set_hexpand(True)
        self._dd_baud = Gtk.DropDown.new_from_strings(["9600", "19200", "38400", "57600", "115200"])
        self._dd_hs = Gtk.DropDown.new_from_strings(["None", "RequestToSend", "XOnXOff"])
        ser_row.append(self._dd_serial)
        ser_row.append(self._dd_baud)
        ser_row.append(self._dd_hs)
        box.append(ser_row)

        # TCP row
        box.append(self._rb_tcp)
        tcp_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=6)
        self._ent_tcp_ip = Gtk.Entry()
        self._ent_tcp_ip.set_hexpand(True)
        self._sp_tcp_port = self._make_spin(9100, 1, 65535, 1, 0)
        tcp_row.append(self._ent_tcp_ip)
        tcp_row.append(self._sp_tcp_port)
        box.append(tcp_row)

        # CUPS row
        box.append(self._rb_printer)
        self._dd_printer = Gtk.DropDown.new_from_strings(["(No CUPS queues found)"])
        box.append(self._dd_printer)

        # Action row
        act_row = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8)
        act_row.set_margin_top(6)
        btn_ref = Gtk.Button(label="Refresh Devices")
        btn_ref.connect("clicked", lambda *_: self._refresh_devices())
        btn_test = Gtk.Button(label="20 mm Test Square")
        btn_test.connect("clicked", lambda *_: self._on_test_square())
        act_row.append(btn_ref)
        act_row.append(btn_test)
        box.append(act_row)

        return box

    def _log(self, msg: str) -> None:
        ts = datetime.datetime.now().strftime("%H:%M:%S")
        end = self._log_buf.get_end_iter()
        self._log_buf.insert(end, f"[{ts}] {msg}\n")

    def _apply_settings_to_ui(self) -> None:
        s = self._settings
        self._chk_auto_reload.set_active(s.auto_reload)
        self._chk_rotate90.set_active(s.rotate_90)
        self._chk_mirror_x.set_active(s.mirror_x)
        self._chk_mirror_y.set_active(s.mirror_y)
        self._chk_show_travel.set_active(s.show_travel_moves)
        self._chk_auto_trace.set_active(s.auto_cut_trace_layer)
        self._chk_include_marks.set_active(s.include_marks_bounds)
        self._sp_off_x.set_value(s.offset_x_mm)
        self._sp_off_y.set_value(s.offset_y_mm)
        self._sp_margin.set_value(s.margin_mm)
        self._sp_flatness.set_value(s.curve_flatness_mm)
        self._chk_blade.set_active(s.enable_blade_offset)
        self._sp_blade.set_value(s.blade_offset_mm)
        self._chk_overcut.set_active(s.enable_closed_overcut)
        self._sp_overcut.set_value(s.closed_overcut_mm)
        self._chk_speed_force.set_active(s.include_speed_force)
        self._sp_speed.set_value(s.cut_speed)
        self._sp_force.set_value(s.cut_force)
        self._chk_tb_header.set_active(s.include_tb_header)

        self._sp_cal_ox.set_value(s.calib_offset_x_mm)
        self._sp_cal_oy.set_value(s.calib_offset_y_mm)
        self._sp_cal_sx.set_value(s.calib_scale_x_pct)
        self._sp_cal_sy.set_value(s.calib_scale_y_pct)

        self._sp_mark_size.set_value(s.mark_size_mm)
        self._sp_mark_thick.set_value(s.mark_thickness_mm)
        self._sp_mark_ox.set_value(s.mark_offset_x_mm)
        self._sp_mark_oy.set_value(s.mark_offset_y_mm)
        self._chk_clear_marks.set_active(s.clear_existing_marks)
        self._chk_multi_marks.set_active(s.use_multi_marks)
        self._sp_multi_x.set_value(s.multi_mark_x_count)
        self._sp_multi_y.set_value(s.multi_mark_y_count)
        self._sp_contour_off.set_value(s.contour_offset_mm)
        self._chk_contour_round.set_active(s.contour_round_corners)
        self._chk_clear_contour.set_active(s.clear_existing_contour)

        mode = (s.transport_type or "Usb").lower()
        if mode == "serial":
            self._rb_serial.set_active(True)
        elif mode == "tcp":
            self._rb_tcp.set_active(True)
        elif mode == "printer":
            self._rb_printer.set_active(True)
        else:
            self._rb_usb.set_active(True)

        self._ent_tcp_ip.set_text(s.tcp_ip)
        self._sp_tcp_port.set_value(s.tcp_port)

        bauds = [9600, 19200, 38400, 57600, 115200]
        if s.baud_rate in bauds:
            self._dd_baud.set_selected(bauds.index(s.baud_rate))
        hs_list = ["None", "RequestToSend", "XOnXOff"]
        if s.handshake in hs_list:
            self._dd_hs.set_selected(hs_list.index(s.handshake))

    def _sync_ui_to_settings(self) -> AppSettings:
        s = self._settings
        s.last_document = str(self._active_doc) if self._active_doc else ""
        s.quick_folder = str(self._quick_folder) if self._quick_folder else ""
        s.auto_reload = self._chk_auto_reload.get_active()
        s.rotate_90 = self._chk_rotate90.get_active()
        s.mirror_x = self._chk_mirror_x.get_active()
        s.mirror_y = self._chk_mirror_y.get_active()
        s.show_travel_moves = self._chk_show_travel.get_active()
        s.auto_cut_trace_layer = self._chk_auto_trace.get_active()
        s.include_marks_bounds = self._chk_include_marks.get_active()
        s.offset_x_mm = self._sp_off_x.get_value()
        s.offset_y_mm = self._sp_off_y.get_value()
        s.margin_mm = self._sp_margin.get_value()
        s.curve_flatness_mm = self._sp_flatness.get_value()
        s.enable_blade_offset = self._chk_blade.get_active()
        s.blade_offset_mm = self._sp_blade.get_value()
        s.enable_closed_overcut = self._chk_overcut.get_active()
        s.closed_overcut_mm = self._sp_overcut.get_value()
        s.include_speed_force = self._chk_speed_force.get_active()
        s.cut_speed = int(self._sp_speed.get_value())
        s.cut_force = int(self._sp_force.get_value())
        s.include_tb_header = self._chk_tb_header.get_active()

        s.calib_offset_x_mm = self._sp_cal_ox.get_value()
        s.calib_offset_y_mm = self._sp_cal_oy.get_value()
        s.calib_scale_x_pct = self._sp_cal_sx.get_value()
        s.calib_scale_y_pct = self._sp_cal_sy.get_value()

        s.mark_size_mm = self._sp_mark_size.get_value()
        s.mark_thickness_mm = self._sp_mark_thick.get_value()
        s.mark_offset_x_mm = self._sp_mark_ox.get_value()
        s.mark_offset_y_mm = self._sp_mark_oy.get_value()
        s.clear_existing_marks = self._chk_clear_marks.get_active()
        s.use_multi_marks = self._chk_multi_marks.get_active()
        s.multi_mark_x_count = int(self._sp_multi_x.get_value())
        s.multi_mark_y_count = int(self._sp_multi_y.get_value())
        s.contour_offset_mm = self._sp_contour_off.get_value()
        s.contour_round_corners = self._chk_contour_round.get_active()
        s.clear_existing_contour = self._chk_clear_contour.get_active()

        if self._rb_serial.get_active():
            s.transport_type = "Serial"
        elif self._rb_tcp.get_active():
            s.transport_type = "Tcp"
        elif self._rb_printer.get_active():
            s.transport_type = "Printer"
        else:
            s.transport_type = "Usb"

        u_idx = self._dd_usb.get_selected()
        if 0 <= u_idx < len(self._usb_devices):
            s.usb_device_path = self._usb_devices[u_idx].device_path

        s_idx = self._dd_serial.get_selected()
        if 0 <= s_idx < len(self._serial_ports):
            s.com_port = self._serial_ports[s_idx]

        bauds = [9600, 19200, 38400, 57600, 115200]
        b_idx = self._dd_baud.get_selected()
        if 0 <= b_idx < len(bauds):
            s.baud_rate = bauds[b_idx]

        hs_list = ["None", "RequestToSend", "XOnXOff"]
        h_idx = self._dd_hs.get_selected()
        if 0 <= h_idx < len(hs_list):
            s.handshake = hs_list[h_idx]

        s.tcp_ip = self._ent_tcp_ip.get_text().strip()
        s.tcp_port = int(self._sp_tcp_port.get_value())

        p_idx = self._dd_printer.get_selected()
        if 0 <= p_idx < len(self._printers):
            s.printer_name = self._printers[p_idx]

        return s

    def _on_setting_changed(self, *_) -> None:
        if self._suppress_preview:
            return
        self._sync_ui_to_settings()
        self._rebuild_preview()

    def _apply_scale_calc(self, is_x: bool) -> None:
        target = self._sp_calc_target.get_value()
        actual = self._sp_calc_actual.get_value()
        if actual <= 0.01:
            return
        cur = self._sp_cal_sx.get_value() if is_x else self._sp_cal_sy.get_value()
        new_pct = max(50.0, min(150.0, cur * (target / actual)))
        if is_x:
            self._sp_cal_sx.set_value(new_pct)
            self._log(f"Updated Scale X to {new_pct:.3f}%")
        else:
            self._sp_cal_sy.set_value(new_pct)
            self._log(f"Updated Scale Y to {new_pct:.3f}%")

    def _refresh_tracedraw_status(self) -> None:
        st = detect_tracedraw()
        icon = "●" if st.cli_bin else "○"
        self._lbl_td_status.set_text(f"{icon} {st.summary}")
        self._log(f"TraceDraw status: {st.summary}")
        if not self._active_doc or not self._active_doc.exists():
            detected = find_tracedraw_active_document()
            if detected:
                self._log(f"Auto-detected open TraceDraw document: {detected.name}")
                self._set_active_document(detected, load_now=True)

    def _refresh_devices(self) -> None:
        self._usb_devices = list_usb_plotters()
        usb_labels = [d.display_name for d in self._usb_devices] or ["(No /dev/usb/lp* plotters found)"]
        self._dd_usb.set_model(Gtk.StringList.new(usb_labels))

        self._serial_ports = list_serial_ports()
        ser_labels = self._serial_ports or ["(No /dev/ttyUSB* / ttyACM* found)"]
        self._dd_serial.set_model(Gtk.StringList.new(ser_labels))

        self._printers = list_printers()
        prn_labels = self._printers or ["(No CUPS queues found)"]
        self._dd_printer.set_model(Gtk.StringList.new(prn_labels))

        self._log(
            f"Devices refreshed: {len(self._usb_devices)} USB, "
            f"{len(self._serial_ports)} Serial, {len(self._printers)} CUPS queues."
        )

    def _set_active_document(self, path: Path, load_now: bool = True) -> None:
        self._active_doc = path
        self._lbl_doc_info.set_text(f"Doc: {path.name}")
        try:
            self._active_doc_mtime = path.stat().st_mtime
        except OSError:
            self._active_doc_mtime = 0.0
        if load_now:
            self._reload_active_doc(contour_mode=True)

    def _reload_active_doc(self, contour_mode: bool = True) -> None:
        if not self._active_doc or not self._active_doc.exists():
            self._log("No active document selected. Click Open to choose a file.")
            return
        try:
            s = self._sync_ui_to_settings()
            self._raw_job = load_file(self._active_doc, s, contour_mode=contour_mode)
            self._active_doc_mtime = self._active_doc.stat().st_mtime
            self._rebuild_preview()
            self._log(f"Loaded {self._raw_job.source_name} ({len(self._raw_job.paths)} paths).")
        except Exception as exc:
            self._log(f"Load error: {exc}")

    def _poll_active_document(self) -> bool:
        if self._chk_auto_reload.get_active() and self._active_doc and self._active_doc.exists():
            try:
                mt = self._active_doc.stat().st_mtime
                if mt > self._active_doc_mtime + 0.05:
                    self._active_doc_mtime = mt
                    self._log(f"Detected save in {self._active_doc.name} — reloading...")
                    self._reload_active_doc(contour_mode=True)
            except OSError:
                pass
        return True

    def _rebuild_preview(self) -> None:
        if self._raw_job is None:
            self._processed = None
            self._preview.set_job(None, self._settings.show_travel_moves)
            self._lbl_stats.set_text("No job loaded")
            return
        try:
            s = self._sync_ui_to_settings()
            self._processed = process_job(self._raw_job, s)
            self._preview.set_job(self._processed, s.show_travel_moves)
            self._lbl_stats.set_text(
                f"{self._raw_job.source_name}  |  {self._processed.width_mm:.1f} × {self._processed.height_mm:.1f} mm  |  "
                f"{len(self._processed.paths)} paths  |  {self._processed.point_count} pts  |  "
                f"HPGL: {len(self._processed.hpgl):,} bytes"
            )
        except Exception as exc:
            self._log(f"Preview error: {exc}")

    def _on_launch_tracedraw(self) -> None:
        try:
            launch_tracedraw(self._active_doc if (self._active_doc and self._active_doc.exists()) else None)
            self._log("Launched TraceDraw.")
        except Exception as exc:
            self._log(f"Launch error: {exc}")

    def _on_open_file(self, then=None) -> None:
        dialog = Gtk.FileDialog(title="Open Vector / TraceDraw Document")
        filt = Gtk.FileFilter()
        filt.set_name("TraceDraw & Cut Files (*.tdraw, *.cdr, *.svg, *.plt, *.hpgl, *.pdf, *.ai, *.dxf)")
        for pat in ("*.tdraw", "*.cdr", "*.cmx", "*.svg", "*.plt", "*.hpgl", "*.pdf", "*.ai", "*.eps", "*.dxf"):
            filt.add_pattern(pat)
        store = Gio.ListStore.new(Gtk.FileFilter)
        store.append(filt)
        dialog.set_filters(store)

        def on_done(dlg, res):
            try:
                f = dlg.open_finish(res)
                if f and f.get_path():
                    self._set_active_document(Path(f.get_path()), load_now=(then is None))
                    if then is not None:
                        then()
            except GLib.Error:
                pass

        dialog.open(self, None, on_done)

    def _ensure_doc_and_run(self, action) -> None:
        if not self._active_doc or not self._active_doc.exists():
            detected = find_tracedraw_active_document()
            if detected:
                self._log(f"Auto-detected open TraceDraw document: {detected.name}")
                self._set_active_document(detected, load_now=False)
            else:
                self._log("Select a .tdraw / .cdr / .svg file to continue...")
                self._on_open_file(then=action)
                return
        action()

    def _on_clipboard_contour_and_marks(self) -> None:
        cb = self.get_clipboard()
        mime_types = ["image/svg+xml", "text/plain;charset=utf-8", "text/plain"]

        def on_read(clipboard, res):
            try:
                stream, _mime = clipboard.read_finish(res)
            except GLib.Error as exc:
                self._log(f"Clipboard read failed: {exc.message}")
                return
            try:
                chunks = []
                while True:
                    b = stream.read_bytes(65536, None)
                    data = b.get_data()
                    if not data:
                        break
                    chunks.append(data)
                svg_text = b"".join(chunks).decode("utf-8", errors="ignore").strip()
            except Exception as exc:
                self._log(f"Clipboard decode error: {exc}")
                return

            if "<svg" not in svg_text.lower():
                self._log("Clipboard does not contain SVG. Select vector object(s) in TraceDraw and press Ctrl+C first.")
                return

            try:
                out_svg, preview_job, msg = process_svg_clipboard_contour_and_marks(
                    svg_text, self._sync_ui_to_settings()
                )
                out_bytes = out_svg.encode("utf-8")
                provider = Gdk.ContentProvider.new_union([
                    Gdk.ContentProvider.new_for_bytes("image/svg+xml", GLib.Bytes.new(out_bytes)),
                    Gdk.ContentProvider.new_for_bytes("text/plain;charset=utf-8", GLib.Bytes.new(out_bytes)),
                ])
                cb.set_content(provider)
                self._raw_job = preview_job
                self._rebuild_preview()
                self._log(msg)
            except Exception as exc:
                self._log(f"Clipboard contour error: {exc}")

        cb.read_async(mime_types, GLib.PRIORITY_DEFAULT, None, on_read)

    def _on_trace_contour(self) -> None:
        def run() -> None:
            try:
                msg, out_path = trace_contour_in_document(self._active_doc, self._sync_ui_to_settings())
                self._log(msg)
                self._set_active_document(out_path, load_now=True)
            except Exception as exc:
                self._log(f"Trace Contour error: {exc}")

        self._ensure_doc_and_run(run)

    def _on_add_marks(self) -> None:
        def run() -> None:
            try:
                msg, out_path = add_marks_to_document(self._active_doc, self._sync_ui_to_settings())
                self._log(msg)
                self._set_active_document(out_path, load_now=True)
            except Exception as exc:
                self._log(f"Add Marks error: {exc}")

        self._ensure_doc_and_run(run)

    def _on_delete_layer(self, layer_name: str) -> None:
        def run() -> None:
            try:
                msg, out_path = delete_layer_in_document(self._active_doc, layer_name)
                self._log(msg)
                self._set_active_document(out_path, load_now=True)
            except Exception as exc:
                self._log(f"Delete layer error: {exc}")

        self._ensure_doc_and_run(run)

    def _on_save_plt(self) -> None:
        if not self._processed:
            self._log("No processed job to save.")
            return
        dialog = Gtk.FileDialog(title="Save HPGL .PLT File")
        dialog.set_initial_name("cut_job.plt")

        def on_done(dlg, res):
            try:
                f = dlg.save_finish(res)
                if f and f.get_path():
                    Path(f.get_path()).write_text(self._processed.hpgl, encoding="ascii", errors="ignore")
                    self._log(f"Saved HPGL to {f.get_path()}")
            except GLib.Error:
                pass

        dialog.save(self, None, on_done)

    def _start_send(self, hpgl: str, label: str) -> None:
        if self._cancel_event is not None:
            return
        s = self._sync_ui_to_settings()
        self._cancel_event = threading.Event()
        self._btn_send.set_sensitive(False)
        self._btn_cancel.set_sensitive(True)
        self._progress.set_fraction(0.0)
        self._log(f"Sending {label} via {s.transport_type} ({len(hpgl):,} bytes)...")

        def worker() -> None:
            try:
                send_hpgl(
                    s,
                    hpgl,
                    on_progress=lambda pct: GLib.idle_add(self._progress.set_fraction, pct / 100.0),
                    cancel_event=self._cancel_event,
                )
                GLib.idle_add(self._on_send_finished, f"Sent {label} successfully.", None)
            except Exception as exc:
                GLib.idle_add(self._on_send_finished, None, str(exc))

        threading.Thread(target=worker, daemon=True).start()

    def _on_send_finished(self, ok_msg: Optional[str], err_msg: Optional[str]) -> None:
        self._cancel_event = None
        self._btn_send.set_sensitive(True)
        self._btn_cancel.set_sensitive(False)
        if ok_msg:
            self._progress.set_fraction(1.0)
            self._log(ok_msg)
        else:
            self._log(f"Send failed: {err_msg}")

    def _on_send_to_plotter(self) -> None:
        if not self._processed:
            self._log("Load a cut job first.")
            return
        self._start_send(self._processed.hpgl, self._raw_job.source_name if self._raw_job else "job")

    def _on_test_square(self) -> None:
        self._start_send(build_test_square_hpgl(20.0), "20 mm Test Square")

    def _on_cancel_send(self) -> None:
        if self._cancel_event is not None:
            self._cancel_event.set()
            self._log("Cancelling transfer...")

    def _on_close_request(self, *_) -> bool:
        if self._cancel_event is not None:
            self._cancel_event.set()
        try:
            self._sync_ui_to_settings().save()
        except Exception:
            pass
        return False


class UniversalCutApp(Gtk.Application):
    def __init__(self) -> None:
        super().__init__(application_id="org.universalcut.linux", flags=Gio.ApplicationFlags.FLAGS_NONE)

    def do_activate(self) -> None:
        win = self.props.active_window
        if not win:
            win = MainWindow(self)
        win.present()


def main() -> int:
    app = UniversalCutApp()
    return app.run(None)
