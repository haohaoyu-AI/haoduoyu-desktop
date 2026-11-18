"""Run the installed candidate on a Windows desktop separate from the user's screen."""

import argparse
import ctypes
from ctypes import wintypes
import json
import msvcrt
import os
from pathlib import Path
import subprocess
import time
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


def wait_for_exit(process, seconds):
    try:
        if wait_process(process, seconds * 1000) != 0:
            raise TimeoutError("Candidate process did not exit within its test deadline.")
        code = number()
        if not exit_code(process, ctypes.byref(code)):
            raise ctypes.WinError(ctypes.get_last_error())
        if code.value:
            raise RuntimeError(f"Candidate exited with code {code.value}. See the evidence directory.")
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
                    matches.append((hwnd, proc_handle, caption.value))
                else:
                    close_handle(proc_handle)
        return True

    until = time.monotonic() + 45
    while not matches and time.monotonic() < until:
        enumerate_windows(desktop, identify, 0)
        time.sleep(0.2)
    if len(matches) != 1:
        raise RuntimeError("Could not identify one main window owned by the installed candidate.")
    hwnd, process, caption = matches[0]
    time.sleep(5)
    if not post(hwnd, 0x10, 0, 0):  # WM_CLOSE; the actual application flushes and exits.
        raise ctypes.WinError(ctypes.get_last_error())
    wait_for_exit(process, 35)
    report = {"caption": caption, "exe": "App/Haoduoyu.OriginalUi.exe", "closed": True}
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
    for phase in args.phases:
        name = f"HaoduoyuCandidateAcceptance18_{os.getpid()}_{phase}"
        desktop = create_desktop(name, None, None, 0, 0x01FF, None)
        if not desktop:
            raise ctypes.WinError(ctypes.get_last_error())
        try:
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
