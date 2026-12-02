using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Haoduoyu.NativeSticky;

public sealed class StickyViewModel(LocalTodoClient client, DateOnly date, bool syntheticPreview = false) : INotifyPropertyChanged
{
    private TodoDay? day;
    private bool busy, writing, showCompleted;
    private string draft = "", status = "尚未读取本机待办";
    /// <summary>A hint for a click that gave up waiting; the running operation shows it again when it ends.</summary>
    private string? deferredNotice;
    public event PropertyChangedEventHandler? PropertyChanged;
    public DateOnly Date { get; private set; } = date;
    public bool Busy => busy;
    /// <summary>A user write is waiting for its local receipt. A background read never blocks closing.</summary>
    public bool Writing => writing;
    public bool CanWrite => day is not null && !busy && !client.WriteOutcomeUnknown;
    /// <summary>Controls stay usable during a background refresh; user actions queue behind it.</summary>
    public bool CanInteract => day is not null && !client.WriteOutcomeUnknown;
    public bool HasDraft => draft.Length != 0;
    public string Draft { get => draft; set { draft = value; Changed(); } }
    public string Status => syntheticPreview ? "" : day?.NotesForReview > 0
        ? (status.Length > 0 ? status + " · " : "") + ReviewHint : status;
    /// <summary>Widget notes stay on this computer until the main window writes them back; the website
    /// only accepts a note on its own day, so older ones need the owner's look in the main window.</summary>
    public const string ReviewHint = "昨天及以前在挂件记的碎碎念还没写回网站，请到主窗口确认";
    public int PendingCount => day?.Items.Count(row => !row.Completed) ?? 0;
    public int CompletedCount => day?.Items.Count(row => row.Completed) ?? 0;
    public string PendingLabel => "未完成  " + PendingCount;
    public string CompletedLabel => "已完成  " + CompletedCount;
    public string RemainingLabel => day is null ? "等待本机资料" : PendingCount == 0 ? "今天的待办已完成" : "还剩 " + PendingCount + " 件";
    public string DateLabel => Date.ToString("M月d日") + " " + new[] { "周日", "周一", "周二", "周三", "周四", "周五", "周六" }[(int)Date.DayOfWeek];
    public bool ShowCompleted { get => showCompleted; set { showCompleted = value; NotifyAll(); } }
    public IReadOnlyList<NativeTodo> VisibleItems => day?.Items.Where(row => row.Completed == showCompleted).ToArray() ?? [];

    public bool TryClose()
    {
        if (client.WriteOutcomeUnknown)
        {
            status = "保存结果尚未确认，挂件先不关闭。请在主窗口核对。";
            NotifyAll(); return false;
        }
        if (!writing && !HasDraft) return true;
        status = writing ? "正在确认本机操作，请稍候。" : "输入尚未添加，请先添加或清空后关闭。";
        NotifyAll(); return false;
    }

    public Task<bool> ChangeDateAsync(DateOnly date) => RunAsync(async () => {
        var next = await client.ReadAsync(date);
        day=next; Date=date; status="";
    });
    public Task<bool> RefreshAsync() => RunAsync(async () => { day = await client.ReadAsync(Date); status = ""; }, preserveDraft: true);
    public Task AddAsync() => day is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var originalDraft = draft;
        var saved = await client.CreateAsync(Date, originalDraft);
        if (draft == originalDraft) draft = "";
        Merge(saved); status = "已保存到本机";
    }, queue: true);
    public Task<string[]> AvailableLabelsAsync() => client.AvailableLabelsAsync();
    public Task AddNoteAsync(string category, string[] selectedLabels) => !CanInteract ? Task.CompletedTask : RunAsync(async () => {
        var original = draft;
        await client.CreateNoteAsync(Date, original, category, selectedLabels);
        if (draft == original) draft="";
        status="碎碎念已存到本机。写回网站：在主窗口按 Ctrl+K 选「与网站核对并写回」";
    }, queue: true);
    public Task IncrementAsync(NativeTodo row) => RunAsync(async () => {
        // A refresh may have landed while this click waited; count the newest version of the same row.
        var current = Current(row);
        if (!current.CanCount) return;
        Merge(await client.IncrementAsync(current)); status="已记录一次";
    }, queue: true);
    public Task CompleteAsync(NativeTodo row, bool completed) => day is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var current = Current(row);
        if (current.Completed == completed) return;
        var saved = await client.SetCompletedAsync(current, completed);
        if (completed) await Task.Delay(CompletionPause); // let the check mark settle before the row moves tabs
        Merge(saved); status = completed ? "已完成，已保存到本机" : "已恢复未完成，已保存到本机";
    }, queue: true);
    public static TimeSpan CompletionPause { get; set; } = TimeSpan.FromMilliseconds(180);
    private NativeTodo Current(NativeTodo row) => day?.Items.FirstOrDefault(item => item.Id == row.Id) ?? row;

    private void Merge(NativeTodo saved)
    {
        if (day is null) throw new InvalidOperationException("Load before editing.");
        day = day with { Items = day.Items.Where(row => row.Id != saved.Id).Append(saved).ToArray() };
    }
    private async Task<bool> RunAsync(Func<Task> work, bool preserveDraft = false, bool queue = false)
    {
        void Notify()
        {
            if (!preserveDraft) { NotifyAll(); return; }
            foreach (var property in new[] { nameof(Date), nameof(DateLabel), nameof(Busy), nameof(CanWrite), nameof(CanInteract), nameof(Status), nameof(PendingCount),
                nameof(CompletedCount), nameof(PendingLabel), nameof(CompletedLabel), nameof(RemainingLabel), nameof(VisibleItems) })
                Changed(property);
        }
        // Only the UI thread starts work, so the first resumed waiter claims the slot before others look.
        for (var waited = 0; busy && queue && waited < 200; waited++) await Task.Delay(25);
        if (busy)
        {
            if (!queue) return false;
            // Say so instead of silently dropping the click; repainting also resets a ticked box.
            const string busyNotice = "主窗口正忙，这次没有保存，请再点一次。";
            status = busyNotice; deferredNotice = busyNotice;
            Notify(); return false;
        }
        var reload = false;
        DateOnly? moveTo = null;
        busy = true; writing = queue; Notify();
        try { await work(); return true; }
        catch (LocalTodoApiException error)
        {
            // Every code except WRITE_OUTCOME_UNKNOWN is a definite "nothing was written": writing stays open.
            reload = queue && error.Code is "VERSION_CONFLICT" or "RECORD_DELETED" or "NOT_FOUND" or "NOTES_TODAY_ONLY";
            if (error.Code == "NOTES_TODAY_ONLY") moveTo = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
            status = error.Code switch {
                "VERSION_CONFLICT" or "RECORD_DELETED" => "这项待办在别处改过，已更新，请再点一次。",
                "NOT_FOUND" => "这项待办已不在本机，列表已更新。",
                "NOTES_TODAY_ONLY" => "日期刚变，请再按一次回车，记到今天。",
                "NOTES_LIMIT" => "今天的碎碎念或自建标签已到上限，这条没有保存。",
                "LABEL_UNAVAILABLE" => "选中的标签已归档或删除，请换一个标签再保存。",
                "NOT_SENT" or "IMPORT_BUSY" => "主窗口正忙或在重新载入，这次没有保存，请再试一次。",
                "WORKSPACE_CHANGED" => "主窗口已重新载入或出错，请从主窗口重新打开挂件。",
                "WRITE_OUTCOME_UNKNOWN" => "保存结果尚未确认，请在主窗口核对。输入仍保留。",
                _ => "这次没有保存，输入仍保留。"
            };
        }
        catch (ArgumentException error) { status = error.Message; }
        catch { status = "未能读取或确认本机资料，输入仍保留。"; }
        finally
        {
            busy = false; writing = false;
            // Keep a waiting click's hint visible: the operation it waited for must not overwrite it.
            if (deferredNotice is not null) { status = deferredNotice; deferredNotice = null; }
            Notify();
        }
        // Show the newest local state; the message above stays so the owner knows what to do next.
        if (reload) _ = RunAsync(async () => {
            var target = moveTo ?? Date;
            day = await client.ReadAsync(target); Date = target;
        }, preserveDraft: true);
        return false;
    }
    private void NotifyAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class BackdropPolicy
{
    public static bool CanRequestAcrylic(bool supportedWindows, bool highContrast, bool compositionEnabled, bool allowedByHost)
        => supportedWindows && !highContrast && compositionEnabled && allowedByHost;
}
