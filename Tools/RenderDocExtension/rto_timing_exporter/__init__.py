# -*- coding: utf-8 -*-
"""
QRenderDoc 拡張機能: RTO GPU Timing Exporter

Tools メニューへの「Export RTO GPU Timings (CSV / TXT)」追加、および
ProfileWithRenderDoc.ps1 からの自動エクスポート (RTO_RDOC_AUTO_EXPORT_DIR) を提供します。
"""

import importlib.util
import os
import traceback

import qrenderdoc as qrd

try:
    from PySide2 import QtCore
except ImportError:
    QtCore = None


_ctx = None
_viewer_listener = None


def _resolve_exporter_script_path():
    env_path = os.environ.get("RTO_RDOC_SCRIPT_PATH")
    if env_path and os.path.isfile(env_path):
        return env_path

    hint_file = os.path.join(os.path.dirname(__file__), "tools_path.txt")
    if os.path.isfile(hint_file):
        with open(hint_file, "r", encoding="utf-8-sig") as f:
            candidate = f.read().strip()
        if candidate and os.path.isfile(candidate):
            return candidate

    local_fallback = os.path.join(os.path.dirname(__file__), "ExportRenderDocTimings.py")
    if os.path.isfile(local_fallback):
        return local_fallback

    raise FileNotFoundError(
        "ExportRenderDocTimings.py が見つかりません。"
        "ProfileWithRenderDoc.ps1 -Action InstallExtension を再実行してください。"
    )


def _load_exporter_module():
    script_path = _resolve_exporter_script_path()
    spec = importlib.util.spec_from_file_location("rto_export_renderdoc_timings", script_path)
    if spec is None or spec.loader is None:
        raise ImportError(f"モジュールのロードに失敗しました: {script_path}")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def _menu_export_callback(ctx, data):
    try:
        if not ctx.IsCaptureLoaded():
            ctx.Extensions().MessageDialog(
                "先に .rdc キャプチャファイルを開いてください。",
                "RTO GPU Timing Exporter",
            )
            return

        mod = _load_exporter_module()
        res = mod.export_active_capture(ctx)
        msg = (
            "GPU 時間の抽出が完了しました。\n\n"
            f"Summary TXT: {res['report_txt_path']}\n"
            f"Summary CSV: {res['summary_csv_path']}\n"
            f"Event CSV 数: {len(res['event_csv_paths'])}"
        )
        ctx.Extensions().MessageDialog(msg, "RTO GPU Timing Exporter")
    except Exception as ex:
        ctx.Extensions().MessageDialog(
            f"エクスポート中にエラーが発生しました:\n{ex}",
            "RTO GPU Timing Exporter - Error",
        )


class _RtoAutoExportViewer(qrd.CaptureViewer):
    def __init__(self, ctx):
        super().__init__()
        self._ctx = ctx
        self._handled = False

    def OnCaptureLoaded(self):
        if self._handled:
            return
        auto_dir = os.environ.get("RTO_RDOC_AUTO_EXPORT_DIR")
        if not auto_dir:
            return
        self._handled = True

        if QtCore is not None:
            QtCore.QTimer.singleShot(200, lambda: self._run_auto_export(auto_dir))
        else:
            self._run_auto_export(auto_dir)

    def OnCaptureClosed(self):
        pass

    def OnSelectedEventChanged(self, eventId):
        pass

    def OnEventChanged(self, eventId):
        pass

    def _run_auto_export(self, auto_dir):
        input_dir = os.environ.get("RTO_RDOC_INPUT_DIR") or None
        auto_quit = os.environ.get("RTO_RDOC_AUTO_QUIT", "0") == "1"
        os.makedirs(auto_dir, exist_ok=True)
        try:
            mod = _load_exporter_module()
            mod.export_active_capture(self._ctx, output_dir=auto_dir, input_dir=input_dir)
            flag_path = os.path.join(auto_dir, "export_done.flag")
            with open(flag_path, "w", encoding="utf-8") as f:
                f.write("OK\n")
        except Exception:
            err_path = os.path.join(auto_dir, "export_error.txt")
            with open(err_path, "w", encoding="utf-8-sig") as f:
                f.write(traceback.format_exc())
        finally:
            if auto_quit:
                try:
                    mw = self._ctx.GetMainWindow()
                    if mw is not None:
                        mw.Widget().close()
                except Exception:
                    pass


def register(version, pyrenderdoc):
    global _ctx, _viewer_listener
    _ctx = pyrenderdoc
    pyrenderdoc.Extensions().RegisterWindowMenu(
        qrd.WindowMenu.Tools,
        ["Export RTO GPU Timings (CSV / TXT)"],
        _menu_export_callback,
    )
    _viewer_listener = _RtoAutoExportViewer(pyrenderdoc)
    pyrenderdoc.AddCaptureViewer(_viewer_listener)


def unregister():
    global _ctx, _viewer_listener
    if _ctx is not None and _viewer_listener is not None:
        try:
            _ctx.RemoveCaptureViewer(_viewer_listener)
        except Exception:
            pass
    _viewer_listener = None
    _ctx = None

