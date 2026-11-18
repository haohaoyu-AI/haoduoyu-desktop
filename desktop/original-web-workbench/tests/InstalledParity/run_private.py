"""Run the installed candidate on a Windows desktop separate from the user's screen."""

import argparse
from contextlib import ExitStack
import ctypes
from ctypes import wintypes
import json
import msvcrt
import os
from pathlib import Path
import subprocess
import time
import uuid
import winreg


class StartupInfo(ctypes.Structure):
    _fields_ = [
        ("size", wintypes.DWORD), ("reserved", wintypes.LPWSTR),
        ("desktop", wintypes.LPWSTR), ("title", wintypes.LPWSTR),
        *[(name, wintypes.DWORD) for name in
          ("x", "y", "width", "height", "columns", "rows", "colors", "flags")],
        ("show", wintypes.WORD), ("reserved_size", wintypes.WORD),
        ("reserved_bytes", ctypes.c_void_p), ("stdin", wintypes.HANDLE),
        ("stdout", wintypes.HANDLE), ("stderr", wintypes.HANDLE),
    ]


class ProcessInfo(ctypes.Structure):
    _fields_ = [("handle", wintypes.HANDLE), ("thread", wintypes.HANDLE),
                ("pid", wintypes.DWORD), ("tid", wintypes.DWORD)]


def bind(library, name, result, *arguments):
    api = getattr(library, name)
    api.restype = result
    api.argtypes = arguments
    return api


class ProcessEntry(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("usage", wintypes.DWORD), ("pid", wintypes.DWORD),
                ("heap", ctypes.c_size_t), ("module", wintypes.DWORD), ("threads", wintypes.DWORD),
                ("parent", wintypes.DWORD), ("priority", wintypes.LONG), ("flags", wintypes.DWORD),
                ("exe", wintypes.WCHAR * 260)]


user = ctypes.WinDLL("user32", use_last_error=True)
kernel = ctypes.WinDLL("kernel32", use_last_error=True)
handle, text, pointer = wintypes.HANDLE, wintypes.LPCWSTR, ctypes.c_void_p
number, flag = wintypes.DWORD, wintypes.BOOL
callback = ctypes.WINFUNCTYPE(flag, wintypes.HWND, wintypes.LPARAM)
create_desktop = bind(user, "CreateDesktopW", handle, text, text, pointer, number, number, pointer)
close_desktop = bind(user, "CloseDesktop", flag, handle)
create_process = bind(kernel, "CreateProcessW", flag, text, wintypes.LPWSTR, pointer, pointer,
                      flag, number, pointer, text, ctypes.POINTER(StartupInfo), ctypes.POINTER(ProcessInfo))
wait_process = bind(kernel, "WaitForSingleObject", number, handle, number)
exit_code = bind(kernel, "GetExitCodeProcess", flag, handle, ctypes.POINTER(number))
close_handle = bind(kernel, "CloseHandle", flag, handle)
enumerate_windows = bind(user, "EnumDesktopWindows", flag, handle, callback, wintypes.LPARAM)
window_title = bind(user, "GetWindowTextW", ctypes.c_int, wintypes.HWND, wintypes.LPWSTR, ctypes.c_int)
window_pid = bind(user, "GetWindowThreadProcessId", number, wintypes.HWND, ctypes.POINTER(number))
open_process = bind(kernel, "OpenProcess", handle, number, flag, number)
process_image = bind(kernel, "QueryFullProcessImageNameW", flag, handle, number,
                     wintypes.LPWSTR, ctypes.POINTER(number))
post = bind(user, "PostMessageW", flag, wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM)
snapshot_processes = bind(kernel, "CreateToolhelp32Snapshot", handle, number, number)
first_process = bind(kernel, "Process32FirstW", flag, handle, ctypes.POINTER(ProcessEntry))
next_process = bind(kernel, "Process32NextW", flag, handle, ctypes.POINTER(ProcessEntry))


def webviews_of_host(pid, handles):
    """Keep waitable handles to only this test host's direct WebView2 children."""
    snapshot = snapshot_processes(2, 0)  # TH32CS_SNAPPROCESS
    if snapshot == ctypes.c_void_p(-1).value:
        raise ctypes.WinError(ctypes.get_last_error())
    children = []
    try:
        entry = ProcessEntry()
        entry.size = ctypes.sizeof(entry)
        more = first_process(snapshot, ctypes.byref(entry))
        while more:
            if entry.parent == pid and entry.exe.lower() == "msedgewebview2.exe":
                child = open_process(0x100000, False, entry.pid)  # SYNCHRONIZE
                if child:
                    handles.callback(close_handle, child)
                    children.append((entry.pid, child))
                elif ctypes.get_last_error() != 87:  # The child may already have exited.
                    raise ctypes.WinError(ctypes.get_last_error())
            more = next_process(snapshot, ctypes.byref(entry))
        if ctypes.get_last_error() != 18:  # ERROR_NO_MORE_FILES
            raise ctypes.WinError(ctypes.get_last_error())
    finally:
        close_handle(snapshot)
    return children


def check_exit(process, seconds):
    if wait_process(process, seconds * 1000) != 0:
        raise TimeoutError("Candidate process did not exit within its test deadline.")
    code = number()
    if not exit_code(process, ctypes.byref(code)):
        raise ctypes.WinError(ctypes.get_last_error())
    if code.value:
        raise RuntimeError(f"Candidate exited with code {code.value}. See the evidence directory.")


def wait_for_exit(process, seconds):
    try:
        check_exit(process, seconds)
    finally:
        close_handle(process)


def start(arguments, name, app, log):
    startup = StartupInfo()
    startup.size = ctypes.sizeof(startup)
    startup.desktop = "WinSta0\\" + name
    startup.flags = 0x100  # STARTF_USESTDHANDLES
    proc = ProcessInfo()
    command = ctypes.create_unicode_buffer(subprocess.list2cmdline([str(value) for value in arguments]))
    with log.open("ab") as output, open(os.devnull, "rb") as empty_input:
        startup.stdin = msvcrt.get_osfhandle(empty_input.fileno())
        startup.stdout = startup.stderr = msvcrt.get_osfhandle(output.fileno())
        for stream in (startup.stdin, startup.stdout):
            os.set_handle_inheritable(stream, True)
        if not create_process(str(arguments[0]), command, None, None, True, 0x08000000,
                              None, str(app), ctypes.byref(startup), ctypes.byref(proc)):
            raise ctypes.WinError(ctypes.get_last_error())
    close_handle(proc.thread)
    return proc


def verify_launcher(desktop, app, evidence, phase):
    matches = []

    @callback
    def identify(hwnd, unused):
        caption = ctypes.create_unicode_buffer(400)
        window_title(hwnd, caption, len(caption))
        if caption.value.startswith("好多鱼 · 本机网页工作台"):
            pid = number()
            window_pid(hwnd, ctypes.byref(pid))
            proc_handle = open_process(0x1000 | 0x100000, False, pid.value)
            if proc_handle:
                path = ctypes.create_unicode_buffer(32768)
                length = number(len(path))
                if (process_image(proc_handle, 0, path, ctypes.byref(length)) and
                        Path(path.value) == app / "Haoduoyu.OriginalUi.exe"):
                    matches.append((hwnd, proc_handle, caption.value, pid.value))
                else:
                    close_handle(proc_handle)
        return True

    until = time.monotonic() + 45
    while not matches and time.monotonic() < until:
        enumerate_windows(desktop, identify, 0)
        time.sleep(0.2)
    if len(matches) != 1:
        for _, process, _, _ in matches:
            close_handle(process)
        raise RuntimeError("Could not identify one main window owned by the installed candidate.")
    hwnd, process, caption, pid = matches[0]
    with ExitStack() as handles:
        handles.callback(close_handle, process)
        time.sleep(5)
        children = webviews_of_host(pid, handles)
        until = time.monotonic() + 45
        while not children and time.monotonic() < until:
            time.sleep(0.2)
            children = webviews_of_host(pid, handles)
        if not children:
            raise RuntimeError("The candidate window appeared without a WebView2 child process.")
        owner = number()
        if not window_pid(hwnd, ctypes.byref(owner)) or owner.value != pid or wait_process(process, 0) != 258:
            raise RuntimeError("The candidate's original window exited before the close check.")
        if not post(hwnd, 0x10, 0, 0):  # WM_CLOSE; the actual application flushes and exits.
            raise ctypes.WinError(ctypes.get_last_error())
        check_exit(process, 35)
        # The host can exit before its browser releases the exclusive profile.
        start_drain = time.monotonic()
        for child_pid, child in children:
            remaining_ms = max(0, int((start_drain + 90 - time.monotonic()) * 1000))
            status = wait_process(child, remaining_ms)
            if status == 258:
                raise TimeoutError(f"WebView2 PID {child_pid} still active 90 seconds after host {pid} exited.")
            if status != 0:
                raise ctypes.WinError(ctypes.get_last_error())
        drain_seconds = round(time.monotonic() - start_drain, 3)
    # Only the native window and process exit are observable to this launcher check.
    # The in-process harness times local navigation and verifies the usable workbench.
    report = {"caption": caption, "exe": "App/Haoduoyu.OriginalUi.exe", "closed": True,
              "native_window_observed": True, "workbench_checked": False, "pid": pid,
              "webview_pids_exited": [child_pid for child_pid, _ in children], "drain_seconds": drain_seconds}
    (evidence / f"{phase}.json").write_text(json.dumps(report, ensure_ascii=False), encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path, help="installer-input.json for the installed candidate")
    parser.add_argument("harness", type=Path, help="compiled Haoduoyu.OriginalUi.IntegrationTests.dll")
    parser.add_argument("evidence", type=Path, help="directory for synthetic test logs and captures")
    parser.add_argument("phases", nargs="+", choices=("launcher", "launcher-host", "chrome", "seed", "reopen"))
    args = parser.parse_args()
    meta = json.loads(args.manifest.read_text(encoding="utf-8-sig"))
    root = Path(os.environ["LOCALAPPDATA"]).resolve()
    install = Path(os.path.expandvars(meta["install_directory"])).resolve()
    profile = Path(os.path.expandvars(meta["data_directory"])).resolve()
    if (install.parent != root / "Programs/Haoduoyu/WindowsPreview20261118R3.1" or
            install.name != meta["identity"] or profile != root / "HaoduoyuWindowsPreview20261118R3.1/v1" or
            not meta["side_by_side"] or meta["automatic_sync"] or not args.harness.is_file()):
        raise ValueError("Expected the isolated candidate installation and a compiled test harness.")
    app = install / "App"
    evidence = args.evidence.resolve()
    evidence.mkdir(parents=True, exist_ok=True)
    os.environ["DOTNET_ROOT"] = os.environ["DOTNET_ROOT_X64"] = str(install / "Runtime")
    inherited_modules = os.environ.get("PSModulePath", "")
    # Every launch in this run reopens the same WebView2 profile. Browser
    # processes can outlive their native host. Keep the same private desktop
    # available across that handoff, just as when reopening the app at home.
    name = f"HaoduoyuCandidate_{uuid.uuid4().hex}"
    desktop = create_desktop(name, None, None, 0, 0x01FF, None)
    if not desktop:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        for phase in args.phases:
            if phase in ("launcher", "launcher-host"):
                os.environ["PSModulePath"] = inherited_modules
                if phase == "launcher":
                    key = r"SYSTEM\CurrentControlSet\Control\Session Manager\Environment"
                    with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key) as system:
                        os.environ["PSModulePath"] = os.path.expandvars(winreg.QueryValueEx(system, "PSModulePath")[0])
                cmd = Path(os.environ["SystemRoot"]) / "System32/cmd.exe"
                proc = start([cmd, "/d", "/c", install / "Open-Settings-Candidate.cmd"],
                             name, app, evidence / "private-desktop.log")
                wait_for_exit(proc.handle, 45)
                verify_launcher(desktop, app, evidence, phase)
            else:
                proc = start([install / "Runtime/dotnet.exe", args.harness.resolve(), phase, app, evidence],
                             name, app, evidence / "private-desktop.log")
                wait_for_exit(proc.handle, 300)
            print(f"Passed {phase}", flush=True)
    finally:
        close_desktop(desktop)


if __name__ == "__main__":
    main()
