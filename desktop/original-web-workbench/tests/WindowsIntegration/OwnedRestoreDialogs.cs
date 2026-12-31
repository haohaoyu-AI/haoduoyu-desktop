using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

internal static class OwnedRestoreDialogs
{
    private const uint CloseMessage = 0x0010;
    private const uint ButtonClickMessage = 0x00F5;
    private const uint SetEditSelection = 0x00B1;
    private const uint ReplaceEditSelection = 0x00C2;
    private const uint OwnerWindow = 4;
    private const int FileNameCombo = 0x047c;
    private const int FileNameEdit = 0x0480;

    internal static Task Pick(Window owner, string title, string? syntheticFile) =>
        ChoosePath(owner, "RecoveryChoose", title, syntheticFile);

    internal static Task Save(Window owner, string title, string? syntheticFile, bool privateDesktop = false) =>
        ChoosePath(owner, "BackupSave", title, syntheticFile, saveDefaultPrefix: "Haoduoyu-local-backup-", privateDesktop: privateDesktop);

    internal static Task PickTodoExport(Window owner, string? syntheticFile) =>
        ChoosePath(owner, "选择待办导出并预览", "选择本地待办导出", syntheticFile, byCaption: true);

    internal static Task SaveTodoImportBackup(Window owner, string? syntheticFile, bool privateDesktop = false) =>
        ChoosePath(owner, "保存并校验本机备份", "将导入前备份保存到独立的本地位置", syntheticFile,
            saveDefaultPrefix: "Haoduoyu-import-backup-", byCaption: true, privateDesktop: privateDesktop);

    internal static Task SaveLocalRecording(Window owner, Func<Task> click, string syntheticFile) =>
        ChoosePath(owner, "", "下载音频", syntheticFile, saveDefaultPrefix: "录音 ",
            privateDesktop: true, click: click, extension: ".mp3");

    internal static Task SaveRecordingBlob(Window owner, Func<Task> click, string syntheticFile) =>
        ChoosePath(owner, "", "另存为", syntheticFile, saveDefaultPrefix: "合成手机长录音 2026-12-15",
            privateDesktop: true, click: click, extension: ".wav");

    // overwrite: null = the target is new and no confirmation may be needed; true / false = the target exists,
    // Windows must ask, and the test answers Yes / No on that question. No leaves the picker open, then cancels it.
    internal static Task SaveHistory(Window owner, Func<Task> click, string? syntheticFile, bool? overwrite = null,
        Action? onConfirmation = null)
    {
        if (overwrite.HasValue && (System.IO.Path.GetFileName(syntheticFile) != "history-original.wav" || !System.IO.File.Exists(syntheticFile)))
            throw new InvalidOperationException("Overwrite requires the existing synthetic history file.");
        return ChoosePath(owner, "", "下载历史录音原件", syntheticFile, saveDefaultPrefix: "合成音轨",
            privateDesktop: true, click: click, extension: ".wav", overwrite: overwrite, onConfirmation: onConfirmation);
    }

    private static Task ChoosePath(Window owner, string selector, string title, string? syntheticFile,
        string? saveDefaultPrefix = null, bool byCaption = false, bool privateDesktop = false, Func<Task>? click = null,
        string extension = ".json", bool? overwrite = null, Action? onConfirmation = null)
    {
        nint selectedEdit = 0;
        nint saveButton = 0;
        nint verifiedPicker = 0;
        nint confirmation = 0;
        var confirmationTicks = 0;
        var saveStage = 0;
        var diagnostic = "no owned dialog inspected";
        return Act(owner, selector, title, handle =>
        {
            if (syntheticFile is null) return PostMessage(handle, CloseMessage, 0, 0);
            if (saveDefaultPrefix is not null) return ActOnSave(handle);
            if (selectedEdit == 0 || !IsChild(handle, selectedEdit))
                selectedEdit = FindFileNameEdit(handle);
            if (selectedEdit == 0)
            {
                diagnostic = "no uniquely identified filename editor";
                return false;
            }
            if (WindowText(selectedEdit) != syntheticFile && !SetWindowText(selectedEdit, syntheticFile))
            {
                diagnostic = "filename editor refused the synthetic path";
                return false;
            }
            if (!IsChild(handle, selectedEdit) || WindowText(selectedEdit) != syntheticFile)
            {
                diagnostic = "filename editor did not retain the exact synthetic path; Open was not clicked";
                return false;
            }
            var accept = GetDlgItem(handle, 1);
            if (!IsNativeButton(accept))
            {
                diagnostic = "no uniquely identified enabled accept button";
                return false;
            }
            var posted = PostMessage(accept, ButtonClickMessage, 0, 0);
            diagnostic = posted ? "accept click posted" : "accept click could not be posted";
            return posted;
        }, () => diagnostic, byCaption, click);

        bool ActOnSave(nint handle)
        {
            if (saveStage == 3)
            {
                // Only the confirmation opened by the exact picker whose path we verified. Its caption is not
                // fixed: Windows reuses the picker's own title. Identify it by owner, full target path and Yes/No.
                if (handle != verifiedPicker || IsWindowEnabled(handle)) return false;
                var thread = GetCurrentThreadId();
                var windows = new List<nint>();
                EnumThreadWindows(thread, (candidate, _) => { windows.Add(candidate); return true; }, 0);
                var dialogs = windows.Where(w => GetWindow(w, OwnerWindow) == handle && IsWindowVisible(w) &&
                    GetWindowThreadProcessId(w, out var process) == thread && process == Environment.ProcessId &&
                    ClassName(w) == "#32770").ToArray();
                if (dialogs.Length != 1) return false;
                var target = System.IO.Path.GetFullPath(syntheticFile!);
                var children = ChildWindows(dialogs[0]);
                if (!children.Any(child => ClassName(child) == "Static" && IsWindowVisible(child) &&
                    WindowText(child).Contains(target, StringComparison.OrdinalIgnoreCase)))
                {
                    diagnostic = "the picker's owned dialog does not name the exact existing target";
                    return false;
                }
                var buttons = children.Where(IsNativeButton).ToArray();
                var yes = buttons.Where(b => GetDlgCtrlID(b) == 6).ToArray();
                var no = buttons.Where(b => GetDlgCtrlID(b) == 7).ToArray();
                if (yes.Length != 1 || no.Length != 1)
                {
                    diagnostic = "the overwrite confirmation does not offer exactly one Yes and one No";
                    return false;
                }
                // Let the dialog paint before the caller captures it.
                if (confirmationTicks++ < 10) return false;
                confirmation = dialogs[0];
                onConfirmation?.Invoke();
                if (!PostMessage(overwrite == true ? yes[0] : no[0], ButtonClickMessage, 0, 0))
                    throw new InvalidOperationException("The overwrite confirmation refused the click.");
                if (overwrite == true) return true;
                saveStage = 4;
                diagnostic = "No clicked; waiting for the picker to become usable again";
                return false;
            }
            if (saveStage == 4)
            {
                // Declining returns to the same picker with the same path. Cancel it like the owner would.
                if (handle != verifiedPicker || IsWindow(confirmation) || !IsWindowEnabled(handle)) return false;
                var cancel = GetDlgItem(handle, 2); // documented common dialog IDCANCEL
                if (!IsNativeButton(cancel))
                {
                    diagnostic = "the picker has no enabled Cancel button after No";
                    return false;
                }
                return PostMessage(cancel, ButtonClickMessage, 0, 0);
            }
            // A dedicated non-input desktop has no global foreground window.
            // Act has already checked the exact owner, process, thread, title and visibility.
            if (!privateDesktop && GetForegroundWindow() != handle)
            {
                diagnostic = "the owned Save dialog is not foreground";
                return false;
            }
            if (saveStage == 0)
            {
                selectedEdit = FindSaveFileNameEdit(handle, saveDefaultPrefix!, extension);
                if (selectedEdit == 0 || !IsChild(handle, selectedEdit))
                {
                    diagnostic = "no uniquely identified owned filename editor";
                    return false;
                }
                SetFocus(selectedEdit);
                if (GetFocus() != selectedEdit)
                {
                    diagnostic = "the filename editor did not receive focus";
                    return false;
                }
                SendEditCommand(selectedEdit, SetEditSelection, 0, -1);
                SendEditText(selectedEdit, ReplaceEditSelection, 1, syntheticFile!);
                saveStage = 1;
                diagnostic = "filename replaced; waiting for separate dispatcher verification";
                return false;
            }
            if (!IsChild(handle, selectedEdit) || WindowText(selectedEdit) != syntheticFile)
            {
                diagnostic = "the filename editor does not contain the exact requested synthetic path; Save was not clicked";
                return false;
            }
            if (saveStage == 1)
            {
                saveButton = FindSaveButton(handle);
                if (!IsNativeButton(saveButton) || !IsChild(handle, saveButton))
                {
                    diagnostic = "no uniquely identified owned Save button is enabled";
                    return false;
                }
                // Commit the filename edit's normal focus-loss notification before
                // clicking the actual button. Check the filename again next tick.
                SetFocus(saveButton);
                if (GetFocus() != saveButton)
                {
                    diagnostic = "the owned Save button did not receive focus";
                    return false;
                }
                saveStage = 2;
                diagnostic = "filename verified before focus left the editor; awaiting final check";
                return false;
            }
            if (!IsChild(handle, saveButton) || !IsNativeButton(saveButton) || GetFocus() != saveButton)
            {
                diagnostic = "the owned Save button lost focus; Save was not clicked";
                return false;
            }
            var posted = PostMessage(saveButton, ButtonClickMessage, 0, 0);
            if (posted && overwrite.HasValue)
            {
                saveStage = 3;
                verifiedPicker = handle;
                diagnostic = "waiting for the owned overwrite confirmation";
                return false;
            }
            diagnostic = posted ? "Save click posted after final verified path" : "Save click could not be posted";
            return posted;
        }
    }

    internal static Task Confirm(Window owner, string title, string bodyPrefix, bool yes) =>
        ConfirmOwned(owner, "RecoveryConfirm", title, bodyPrefix, yes, byCaption: false);

    internal static Task ConfirmTodoImport(Window owner, string bodyPrefix, bool yes) =>
        ConfirmOwned(owner, "确认导入", "确认写入本机待办", bodyPrefix, yes, byCaption: true);

    private static Task ConfirmOwned(Window owner, string selector, string title, string bodyPrefix, bool yes, bool byCaption) =>
        Act(owner, selector, title, handle =>
        {
            var body = ChildWindows(handle).Any(child =>
                ClassName(child) == "Static" && WindowText(child).StartsWith(bodyPrefix, StringComparison.Ordinal));
            if (!body) return false;
            var button = GetDlgItem(handle, yes ? 6 : 7); // standard MessageBox IDYES / IDNO
            return IsNativeButton(button) && PostMessage(button, ButtonClickMessage, 0, 0);
        }, byCaption: byCaption);

    private static async Task Act(Window owner, string selector, string title, Func<nint, bool> action,
        Func<string>? actionDiagnostic = null, bool byCaption = false, Func<Task>? click = null)
    {
        if (click == null)
        {
            var button = FindButton(owner, selector, byCaption) ??
                throw new InvalidOperationException("No matching native test control: " + selector);
            if (new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke)
                throw new InvalidOperationException("The test control does not support a native click: " + selector);
            click = () => { invoke.Invoke(); return Task.CompletedTask; };
        }
        var ownerHandle = new WindowInteropHelper(owner).Handle;
        var thread = GetCurrentThreadId();
        if (ownerHandle == 0 || GetWindowThreadProcessId(ownerHandle, out var process) != thread ||
            process != Environment.ProcessId)
            throw new InvalidOperationException("Restore window is not owned by the synthetic test process.");

        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        nint seen = 0;
        var requested = false;
        timer.Tick += (_, _) =>
        {
            try
            {
                if (requested && !IsWindow(seen))
                {
                    completed.TrySetResult();
                    return;
                }
                if (requested) return;
                var dialogs = new List<nint>();
                EnumThreadWindows(thread, (candidate, _) =>
                {
                    dialogs.Add(candidate);
                    return true;
                }, 0);
                var owned = dialogs.Where(IsOwnedDialog).Take(2).ToArray();
                if (owned.Length != 1) return;
                seen = owned[0];
                // Run the action in managed code, so failures reach the task rather than
                // escaping through EnumThreadWindows' unmanaged callback.
                requested = action(seen);
            }
            catch (Exception error) { completed.TrySetException(error); }
        };

        timer.Start();
        try
        {
            await click();
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(25));
        }
        catch (TimeoutException ex)
        {
            var controls = "none";
            if (seen != 0 && IsOwnedDialog(seen))
            {
                controls = string.Join(",", ChildWindows(seen)
                    .Where(child => IsWindowVisible(child) && ClassName(child) is "Edit" or "Button" or "ComboBox" or "ComboBoxEx32")
                    .Take(16).Select(child => $"{ClassName(child)}:{GetDlgCtrlID(child)}:{IsWindowEnabled(child)}"));
            }
            var windows = new List<string>();
            EnumThreadWindows(thread,(candidate,_) => {
                if (IsWindowVisible(candidate) && GetWindowThreadProcessId(candidate,out var candidateProcess)==thread && candidateProcess==Environment.ProcessId)
                    windows.Add($"{ClassName(candidate)}:{WindowText(candidate)}:owned={GetWindow(candidate,OwnerWindow)==ownerHandle}");
                return true;
            },0);
            throw new TimeoutException($"Owned data dialog did not complete: {title}; seen={seen != 0}; " +
                $"actionPosted={requested}; step={actionDiagnostic?.Invoke() ?? "native confirmation"}; controls={controls}; windows={string.Join("|",windows)}.", ex);
        }
        finally
        {
            timer.Stop();
            if (!completed.Task.IsCompletedSuccessfully && seen != 0 && IsOwnedDialog(seen))
                PostMessage(seen, CloseMessage, 0, 0);
        }

        bool IsOwnedDialog(nint candidate) =>
            GetWindowThreadProcessId(candidate, out var processId) == thread &&
            processId == Environment.ProcessId && GetWindow(candidate, OwnerWindow) == ownerHandle &&
            IsWindowVisible(candidate) && ClassName(candidate) == "#32770" && WindowText(candidate) == title;
    }

    private static Button? FindButton(DependencyObject root, string selector, bool byCaption)
    {
        if (root is Button button && (byCaption ? button.Content as string : AutomationProperties.GetAutomationId(button)) == selector)
            return button;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var result = FindButton(VisualTreeHelper.GetChild(root, i), selector, byCaption);
            if (result is not null) return result;
        }
        return null;
    }

    private static nint FindFileNameEdit(nint dialog)
    {
        var candidates = ChildWindows(dialog);
        var combo = candidates.FirstOrDefault(child =>
            ClassName(child) == "ComboBoxEx32" && GetDlgCtrlID(child) == FileNameCombo);
        if (combo != 0)
        {
            var edit = ChildWindows(combo).FirstOrDefault(child => ClassName(child) == "Edit" && IsWindowVisible(child));
            if (edit != 0) return edit;
        }
        return candidates.FirstOrDefault(child =>
            ClassName(child) == "Edit" && GetDlgCtrlID(child) == FileNameEdit && IsWindowVisible(child));
    }

    private static nint FindSaveFileNameEdit(nint dialog, string defaultPrefix, string extension)
    {
        // The product supplies this exact synthetic-test default filename prefix.
        // Do not select a search field, address bar or an ambiguous edit control.
        var defaults = ChildWindows(dialog).Where(child =>
        {
            if (ClassName(child) != "Edit" || !IsWindowVisible(child) || !IsWindowEnabled(child)) return false;
            var name = WindowText(child);
            return name.StartsWith(defaultPrefix, StringComparison.Ordinal) &&
                name.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
        }).Take(2).ToArray();
        if (defaults.Length != 0) return defaults.Length == 1 ? defaults[0] : 0;
        // The Windows Save picker exposes its filename edit as 1001 in the modern layout.
        var modern = ChildWindows(dialog).Where(child => ClassName(child) == "Edit" &&
            GetDlgCtrlID(child) == 1001 && IsWindowVisible(child) && IsWindowEnabled(child)).Take(2).ToArray();
        return modern.Length == 1 ? modern[0] : modern.Length == 0 ? FindFileNameEdit(dialog) : 0;
    }

    private static nint FindSaveButton(nint dialog)
    {
        var standard = GetDlgItem(dialog, 1); // documented common dialog IDOK
        if (IsNativeButton(standard)) return standard;
        var candidates = ChildWindows(dialog).Where(child =>
        {
            if (!IsNativeButton(child)) return false;
            var caption = WindowText(child).Replace("&", "", StringComparison.Ordinal).Trim();
            var shortcut = caption.IndexOf('(');
            if (shortcut >= 0) caption = caption[..shortcut].TrimEnd();
            return GetDlgCtrlID(child) == 1 || caption is "保存" or "Save";
        }).Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : 0;
    }

    private static List<nint> ChildWindows(nint parent)
    {
        var children = new List<nint>();
        EnumChildWindows(parent, (child, _) => { children.Add(child); return true; }, 0);
        return children;
    }

    private static bool IsNativeButton(nint handle) =>
        handle != 0 && ClassName(handle) == "Button" && IsWindowVisible(handle) && IsWindowEnabled(handle);

    private static string ClassName(nint handle)
    {
        var buffer = new StringBuilder(128);
        GetClassName(handle, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private static string WindowText(nint handle)
    {
        var buffer = new StringBuilder(2048);
        GetWindowText(handle, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private delegate bool EnumWindow(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumWindow callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumWindow callback, nint parameter);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll")] private static extern nint SetFocus(nint window);
    [DllImport("user32.dll")] private static extern bool IsChild(nint parent, nint window);
    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendEditCommand(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint SendEditText(nint window, uint message, nint wParam, string lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowText(nint window, string text);
    [DllImport("user32.dll")] private static extern nint GetDlgItem(nint window, int item);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
}
