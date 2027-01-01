using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Haoduoyu.NativeSticky;

/// <summary>What the small icon beside the date shows. Nothing is written out in the widget; the detail is a tooltip.</summary>
public enum WidgetNotice { None, Review, Offline, Problem }

public sealed class StickyViewModel(LocalTodoClient client, DateOnly date, bool syntheticPreview = false) : INotifyPropertyChanged
{
    private static readonly string[] Observable = typeof(StickyViewModel).GetProperties()
        .Select(property => property.Name).Where(name => name != nameof(Draft)).ToArray();
    private TodoDay? day;
    private IReadOnlyList<NativeNote> notes = [];
    private string[] labels = [];
    private readonly List<string> selectedNoteLabels = [];
    private readonly Dictionary<string, int> serverLabelFrequencies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> localLabelFrequencies = new(StringComparer.Ordinal);
    private bool busy, writing, notesTab, completedExpanded, noteWork, offline;
    private string todoDraft="", noteDraft="";
    private string draft {get=>notesTab?noteDraft:todoDraft;set{if(notesTab)noteDraft=value;else todoDraft=value;}}
    private string status = "", offlineDetail = OfflineHint;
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
    public Func<string,bool>? PersistNote {private get;set;}
    public bool SavedNoteDraft {get;private set;}
    public void RestoreNote(string text){noteDraft=text;SavedNoteDraft=true;if(notesTab)Changed(nameof(Draft));}
    public Func<string,bool>? PersistTodo {private get;set;}
    private bool savedTodoDraft;
    public void SaveTodoDraft(){if(todoDraft.Length>0)savedTodoDraft=PersistTodo?.Invoke(todoDraft)==true;}
    public bool HasDraft => todoDraft.Length!=0 && !savedTodoDraft || noteDraft.Length!=0 && !SavedNoteDraft;
    public string Draft { get => draft; set { draft = value; if(!notesTab && savedTodoDraft)savedTodoDraft=PersistTodo?.Invoke(value)==true; if(notesTab)SavedNoteDraft=PersistNote?.Invoke(value)==true; Changed(); Changed(nameof(HasDraft)); } }

    /// <summary>The 待办 | 碎碎念 tabs: the list and the box below follow the tab.</summary>
    public bool NotesTab { get => notesTab; set { if (notesTab == value) return; notesTab = value; Changed(nameof(Draft)); NotifyAll(); } }
    /// <summary>Completed todos fold into one quiet line at the end of the list.</summary>
    public bool CompletedExpanded { get => completedExpanded; set { completedExpanded = value; Changed(); } }
    /// <summary>The 生活 / 工作 switch inside the note box.</summary>
    public bool NoteWork { get => noteWork; set { CategoryLabel=value?"工作":"生活"; } }
    private string category="生活";
    public string CategoryLabel {get=>category;set{category=value;noteWork=value=="工作";Changed();Changed(nameof(NoteWork));}}
    public string Placeholder => notesTab ? "记一句…" : "待办…";

    private string selectedTag="全部";
    public string SelectedTag {get=>selectedTag;set { if(value!=selectedTag){selectedTag=value;NotifyAll();} }}
    private bool MatchesTag(NativeTodo row)=>selectedTag=="全部" || row.Original.TryGetProperty("tag",out var tag) && tag.ToString()==selectedTag;
    public IReadOnlyList<NativeTodo> PendingItems => day?.Items.Where(row => !row.Completed && MatchesTag(row)).ToArray() ?? [];
    public IReadOnlyList<NativeTodo> CompletedItems => day?.Items.Where(row => row.Completed && MatchesTag(row)).ToArray() ?? [];
    public IReadOnlyList<NativeNote> Notes => notes;
    /// <summary>Existing, unarchived labels offered in the note box.</summary>
    public IReadOnlyList<string> Labels => labels;
    /// <summary>Labels explicitly chosen for the current note draft.</summary>
    public IReadOnlyList<string> SelectedNoteLabels => selectedNoteLabels.ToArray();
    public bool HasSelectedNoteLabels => selectedNoteLabels.Count > 0;
    public IReadOnlyDictionary<string, int> LabelFrequencies
    {
        get
        {
            var counts = new Dictionary<string, int>(serverLabelFrequencies, StringComparer.Ordinal);
            foreach (var note in notes)
            {
                if (note.Labels is null) continue;
                foreach (var tag in note.Labels)
                    if (tag is not ("生活" or "工作")) counts[tag] = counts.GetValueOrDefault(tag) + 1;
            }
            foreach (var (tag, count) in localLabelFrequencies)
                counts[tag] = counts.GetValueOrDefault(tag) + count;
            return counts;
        }
    }
    public void SelectNoteLabel(string label)
    {
        if (string.IsNullOrWhiteSpace(label) || label is "生活" or "工作") return;
        if (selectedNoteLabels.Contains(label, StringComparer.Ordinal)) return;
        selectedNoteLabels.Add(label);
        Changed(nameof(SelectedNoteLabels));
        Changed(nameof(HasSelectedNoteLabels));
    }
    public void ToggleNoteLabel(string label)
    {
        if (string.IsNullOrWhiteSpace(label) || label is "生活" or "工作") return;
        if (!selectedNoteLabels.Remove(label)) selectedNoteLabels.Add(label);
        Changed(nameof(SelectedNoteLabels));
        Changed(nameof(HasSelectedNoteLabels));
    }
    public void RemoveNoteLabel(string label)
    {
        if (!selectedNoteLabels.Remove(label)) return;
        Changed(nameof(SelectedNoteLabels));
        Changed(nameof(HasSelectedNoteLabels));
    }
    public void ClearSelectedNoteLabels()
    {
        if (selectedNoteLabels.Count == 0) return;
        selectedNoteLabels.Clear();
        Changed(nameof(SelectedNoteLabels));
        Changed(nameof(HasSelectedNoteLabels));
    }
    public int PendingCount => day?.Items.Count(row => !row.Completed && MatchesTag(row)) ?? 0;
    public int CompletedCount => day?.Items.Count(row => row.Completed && MatchesTag(row)) ?? 0;
    public int NoteCount => notes.Count;
    public bool HasCompleted => CompletedCount > 0;
    public bool TodosEmpty => day is not null && PendingCount + CompletedCount == 0;
    public bool NotesEmpty => day is not null && notes.Count == 0;
    public string DateLabel => Date.ToString("M月d日") + " " + new[] { "周日", "周一", "周二", "周三", "周四", "周五", "周六" }[(int)Date.DayOfWeek];
    public string ShortDate => Date.Month + "/" + Date.Day;
    /// <summary>The collapsed capsule: "12/2 · 3".</summary>
    public string CapsuleLabel => ShortDate + " · " + PendingCount;

    /// <summary>The problem the icon reports, or "" when there is none.</summary>
    public string Status => status;
    public WidgetNotice Notice => !offline && (day?.NotesForReview>0 || notes.Any(note=>note.PendingWebsite)) && !syntheticPreview ? WidgetNotice.Review : status.Length > 0 ? WidgetNotice.Problem : offline ? WidgetNotice.Offline
        : WidgetNotice.None;
    public string NoticeText => Notice switch {
        WidgetNotice.Problem => status, WidgetNotice.Offline => offlineDetail, WidgetNotice.Review => ReviewHint, _ => "" };
    public const string OfflineHint = "离线：改动先存在本机，联网后自动同步";
    public const string ReviewHint = "碎碎念同步失败，原文已保留。点击重试。";
    public const string UnknownHint = "保存结果尚未确认，请在主窗口核对。输入仍保留。";
    public const string TagNotSavedHint = "待办已保存，标签未保存。可在「全部」查看这条待办。";

    /// <summary>The host reports the website connection; the widget itself always writes to this computer first.</summary>
    public void SetOffline(bool value, string? detail = null)
    {
        offline = value;
        offlineDetail = string.IsNullOrWhiteSpace(detail) ? OfflineHint : detail;
        Changed(nameof(Notice)); Changed(nameof(NoticeText));
    }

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
        if (Date != date) notes = [];
        day=next; Date=date; status=Settled();
        await ReadNotesQuietly(date);
    });
    public Task<bool> RefreshAsync() => RunAsync(async () => {
        day = await client.ReadAsync(Date); status = Settled();
        await ReadNotesQuietly(Date);
    });
    /// <summary>Labels are optional: a failed read leaves "#" without suggestions and keeps the typed text.</summary>
    public async Task LoadLabelsAsync()
    {
        try
        {
            var (loaded, frequencies) = await client.ReadLabelsAsync();
            labels = loaded;
            serverLabelFrequencies.Clear();
            foreach (var (name, count) in frequencies) serverLabelFrequencies[name] = count;
        }
        catch (Exception error) when (error is LocalTodoApiException or InvalidDataException or KeyNotFoundException or
            InvalidOperationException or JsonException) { return; }
        Changed(nameof(Labels));
        Changed(nameof(LabelFrequencies));
    }
    public async Task<string?> CreateNoteLabelAsync(string rawName)
    {
        var name = (rawName ?? "").Trim();
        if (name.Length is 0 or > 64 || name is "生活" or "工作") return null;
        var existing = labels.FirstOrDefault(label => string.Equals(label, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        string? created = null;
        var ok = await RunAsync(async () =>
        {
            created = await client.CreateLabelAsync(name);
            if (!labels.Contains(created, StringComparer.Ordinal))
                labels = labels.Append(created).ToArray();
            status = "";
        }, queue: true);
        if (ok && created is not null) Changed(nameof(Labels));
        return ok ? created : null;
    }
    public async Task<bool> CreateAndSelectNoteLabelAsync(string rawName)
    {
        var created = await CreateNoteLabelAsync(rawName);
        if (created is null) return false;
        SelectNoteLabel(created);
        return true;
    }
    public Task AddAsync() => day is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var originalDraft = todoDraft;
        var saved = await client.CreateAsync(Date, originalDraft,tag:selectedTag=="全部"?null:selectedTag);
        if (todoDraft == originalDraft){if(savedTodoDraft)PersistTodo?.Invoke("");savedTodoDraft=false;todoDraft="";Changed(nameof(Draft));Changed(nameof(HasDraft));}
        Merge(saved);
        status = saved.Original.TryGetProperty("tag_error", out var error) && error.ValueKind == JsonValueKind.String
            ? TagNotSavedHint : "";
    }, queue: true);
    /// <summary>Saves the box as a note in the chosen category; recognised "#标签" and selected chips become labels.</summary>
    public async Task AddNoteAsync()
    {
        if (!CanInteract) return;
        var original=noteDraft;
        var selectedCategory=category;
        var chosen = selectedNoteLabels.ToArray();
        if (labels.Length == 0 && original.IndexOfAny(['#', '＃']) >= 0) await LoadLabelsAsync();
        await RunAsync(async () => {
            var (text, extracted) = NoteTags.Extract(original, labels);
            var tags = chosen.Concat(extracted).Distinct(StringComparer.Ordinal).ToArray();
            if(selectedCategory is not ("工作" or "生活"))tags=tags.Append(selectedCategory).Distinct(StringComparer.Ordinal).ToArray();
            var saved = await client.CreateNoteAsync(Date, text, selectedCategory=="工作" ? "work" : "life", tags);
            foreach (var tag in tags)
                if (tag is not ("生活" or "工作")) localLabelFrequencies[tag] = localLabelFrequencies.GetValueOrDefault(tag) + 1;
            if (noteDraft == original){
                noteDraft="";SavedNoteDraft=PersistNote?.Invoke("")==true;
                selectedNoteLabels.Clear();
                Changed(nameof(Draft));Changed(nameof(HasDraft));
                Changed(nameof(SelectedNoteLabels));Changed(nameof(HasSelectedNoteLabels));
            }
            notes = notes.Where(note => note.Id != saved.Id).Append(saved)
                .OrderBy(note => note.CreatedAt ?? DateTimeOffset.MaxValue).ThenBy(note => note.Id, StringComparer.Ordinal).ToArray();
            status = saved.PendingWebsite ? "已存本机，网站尚未确认。将自动重试。" : "";
        }, queue: true);
    }
    public Task IncrementAsync(NativeTodo row) => RunAsync(async () => {
        // A refresh may have landed while this click waited; count the newest version of the same row.
        var current = Current(row);
        if (!current.CanCount) return;
        Merge(await client.IncrementAsync(current)); status = "";
    }, queue: true);
    public Task CompleteAsync(NativeTodo row, bool completed) => day is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var current = Current(row);
        if (current.Completed == completed) return;
        var saved = await client.SetCompletedAsync(current, completed);
        if (completed) await Task.Delay(CompletionPause); // let the check mark settle before the row folds away
        Merge(saved); status = "";
    }, queue: true);
    public static TimeSpan CompletionPause { get; set; } = TimeSpan.FromMilliseconds(180);
    private NativeTodo Current(NativeTodo row) => day?.Items.FirstOrDefault(item => item.Id == row.Id) ?? row;
    private string Settled() => client.WriteOutcomeUnknown ? UnknownHint : "";

    private async Task ReadNotesQuietly(DateOnly target)
    {
        // Notes are a second list on the same day; a failed note read keeps the last list and never hides the todos.
        try { notes = await client.ReadNotesAsync(target); }
        catch (Exception error) when (error is LocalTodoApiException { Code: not "WORKSPACE_CHANGED" } or InvalidDataException or
            KeyNotFoundException or InvalidOperationException or JsonException) { }
    }

    private void Merge(NativeTodo saved)
    {
        if (day is null) throw new InvalidOperationException("Load before editing.");
        var index = day.Items.ToList().FindIndex(row => row.Id == saved.Id);
        var items = day.Items.ToList();
        if (index < 0) items.Add(saved); else items[index] = saved; // keep the row where the owner saw it
        day = day with { Items = items };
    }
    private async Task<bool> RunAsync(Func<Task> work, bool queue = false)
    {
        // Only the UI thread starts work, so the first resumed waiter claims the slot before others look.
        for (var waited = 0; busy && queue && waited < 200; waited++) await Task.Delay(25);
        if (busy)
        {
            if (!queue) return false;
            // Say so instead of silently dropping the click; repainting also resets a ticked box.
            const string busyNotice = "主窗口正忙，这次没有保存，请再点一次。";
            status = busyNotice; deferredNotice = busyNotice;
            NotifyAll(); return false;
        }
        var reload = false;
        DateOnly? moveTo = null;
        busy = true; writing = queue; NotifyAll();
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
                "LOGIN_REQUIRED" => "请到主窗口重新登录，输入已保留。",
                "NOT_SENT" or "IMPORT_BUSY" => "主窗口正忙或在重新载入，这次没有保存，请再试一次。",
                "WORKSPACE_CHANGED" => "主窗口已重新载入或出错，请从主窗口重新打开挂件。",
                "WRITE_OUTCOME_UNKNOWN" => UnknownHint,
                _ => "这次没有保存，输入仍保留。"
            };
        }
        catch (ArgumentException error) { status = error.Message; }
        catch { status = "未能读取或确认本机资料，输入仍保留。"; }
        finally
        {
            busy = false; writing = false;
            // Keep a waiting click's hint visible: the operation it waited for must not overwrite it.
            // An unknown write outcome outranks it: that message must stay until the owner checks.
            if (deferredNotice is not null && !client.WriteOutcomeUnknown) status = deferredNotice;
            deferredNotice = null;
            NotifyAll();
        }
        // Show the newest local state; the message above stays so the owner knows what to do next.
        if (reload) _ = RunAsync(async () => {
            var target = moveTo ?? Date;
            day = await client.ReadAsync(target);
            if (Date != target) notes = [];
            Date = target;
            await ReadNotesQuietly(target);
        });
        return false;
    }
    /// <summary>Everything but the draft: re-reading the draft would move the caret while the owner types.</summary>
    private void NotifyAll() { foreach (var name in Observable) Changed(name); }
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class BackdropPolicy
{
    public static bool CanRequestAcrylic(bool supportedWindows, bool highContrast, bool compositionEnabled, bool allowedByHost)
        => supportedWindows && !highContrast && compositionEnabled && allowedByHost;
}
