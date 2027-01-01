using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Haoduoyu.NativeSticky;

/// <summary>
/// An adapter must invoke the EXISTING createLocalApi transaction service for one bound host
/// workspace. Never create a second database, fall back to memory, call the website, or resolve
/// a write before its existing transaction has settled. The workspace token must also include
/// the host/profile identity so two recovery profiles with the same owner cannot be confused.
/// No real adapter is supplied by this prototype.
/// </summary>
public interface ILocalTodoTransport
{
    string WorkspaceToken { get; }
    Task<JsonElement> CallAsync(string path, string method, JsonElement? body, CancellationToken cancellation);
}

public sealed class LocalTodoApiException(string code, bool localNotSaved) : Exception(code)
{
    public string Code { get; } = code;
    public bool LocalNotSaved { get; } = localNotSaved;
}

public sealed record NativeTodo(string Id, DateOnly Date, string Text, bool Completed, long Version,
    string? Note, JsonElement Original)
{
    private Match Tally => Regex.Match(Note ?? "", @"^\s*([0-9]{1,3})/([0-9]{1,3}|∞) ?次");
    public bool Counted => Tally.Success;
    /// <summary>The tally alone ("2/∞"), shown in the count column; any other note text stays in the main window.</summary>
    public string TallyLabel => Tally is { Success: true } tally ? tally.Groups[1].Value + "/" + tally.Groups[2].Value : "";
    /// <summary>Mirrors the website's todoCountChange("add"): open tallies stop at 999, targets (1–99) at their limit.</summary>
    public bool CanCount
    {
        get
        {
            var tally = Tally;
            if (!tally.Success) return false;
            var done = int.Parse(tally.Groups[1].Value, CultureInfo.InvariantCulture);
            if (tally.Groups[2].Value == "∞") return done < 999;
            var target = int.Parse(tally.Groups[2].Value, CultureInfo.InvariantCulture);
            return target is >= 1 and <= 99 && done < target;
        }
    }
}
public sealed record TodoDay(DateOnly Date, DateOnly Today, IReadOnlyList<NativeTodo> Items, int NotesForReview = 0);

/// <summary>One of today's notes (碎碎念) as the main window stores it; the widget only lists and creates them.</summary>
public sealed record NativeNote(string Id, string Category, string Text, DateTimeOffset? CreatedAt, IReadOnlyList<string>? Labels = null)
{
    public bool PendingWebsite { get; init; }
    public bool Work => Category == "work";
    /// <summary>Beijing time of day, as the website shows it.</summary>
    public string Time => CreatedAt is { } at ? at.ToOffset(TimeSpan.FromHours(8)).ToString("HH:mm", CultureInfo.InvariantCulture) : "";
}

public sealed class LocalTodoClient(ILocalTodoTransport transport)
{
    private readonly string workspace = string.IsNullOrWhiteSpace(transport.WorkspaceToken)
        ? throw new ArgumentException("A bound workspace token is required.") : transport.WorkspaceToken;
    private readonly SemaphoreSlim serial = new(1, 1);
    public bool WriteOutcomeUnknown { get; private set; }
    public string WorkspaceToken => workspace;

    public async Task<TodoDay> ReadAsync(DateOnly date, CancellationToken cancellation = default)
    {
        await serial.WaitAsync(cancellation);
        try
        {
            RequireWorkspace();
            var json = await transport.CallAsync("/todos?date=" + Day(date), "GET", null, cancellation);
            RequireWorkspace();
            if (ParseDay(json.GetProperty("date").GetString()) != date ||
                json.GetProperty("items").ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Unexpected local todo response.");
            var rows = json.GetProperty("items").EnumerateArray().Select(ParseRow).ToArray();
            if (rows.Any(row => row.Date != date) || rows.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() != rows.Length)
                throw new InvalidDataException("Mixed dates or duplicate todo identities.");
            return new TodoDay(date, ParseDay(json.GetProperty("today").GetString()), rows, json.TryGetProperty("widgetNotesForReview",out var review) ? review.GetInt32() : 0);
        }
        finally { serial.Release(); }
    }

    public Task<NativeTodo> CreateAsync(DateOnly date, string text, CancellationToken cancellation = default,string? tag=null)
    {
        text = ValidateText(text);
        var id = Guid.NewGuid().ToString("D");
        return WriteAsync("/todos", "POST", tag==null?JsonSerializer.SerializeToElement(new { id, date = Day(date), text }):JsonSerializer.SerializeToElement(new {id,date=Day(date),text,tag}),
            row => row.Id == id && row.Date == date && row.Text == text && !row.Completed && row.Version == 1, cancellation);
    }

    public Task<NativeTodo> SetCompletedAsync(NativeTodo row, bool completed, CancellationToken cancellation = default)
    {
        ValidateId(row.Id); ValidateVersion(row.Version);
        return WriteAsync("/todos/" + row.Id, "PATCH",
            JsonSerializer.SerializeToElement(new { completed, version = row.Version }),
            saved => saved.Id == row.Id && saved.Date == row.Date && saved.Completed == completed && saved.Version == row.Version + 1,
            cancellation);
    }

    public Task<NativeTodo> IncrementAsync(NativeTodo row) =>
        WriteAsync("/todos/" + row.Id + "/count", "POST", JsonSerializer.SerializeToElement(new {version=row.Version}),
            saved => saved.Id == row.Id && saved.Version == row.Version+1, default);

    /// <summary>Today's notes in both categories, oldest first, read through the same local API as the main window.</summary>
    public async Task<IReadOnlyList<NativeNote>> ReadNotesAsync(DateOnly date, CancellationToken cancellation = default)
    {
        await serial.WaitAsync(cancellation);
        try
        {
            var notes = new List<NativeNote>();
            foreach (var category in new[] { "life", "work" })
            {
                RequireWorkspace();
                var json = await transport.CallAsync("/note-entries?date=" + Day(date) + "&category=" + category, "GET", null, cancellation);
                RequireWorkspace();
                if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("entries", out var entries) ||
                    entries.ValueKind != JsonValueKind.Array || json.GetProperty("date").GetString() != Day(date) ||
                    json.GetProperty("category").GetString() != category)
                    throw new InvalidDataException("Unexpected local note response.");
                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.TryGetProperty("deleted_at", out var deleted) && deleted.ValueKind != JsonValueKind.Null) continue;
                    var note = ParseNote(entry, category, null);
                    if (entry.TryGetProperty("date", out var day) && day.GetString() != Day(date))
                        throw new InvalidDataException("A note from another day.");
                    notes.Add(note);
                }
            }
            return notes.OrderBy(note => note.CreatedAt ?? DateTimeOffset.MaxValue).ThenBy(note => note.Id, StringComparer.Ordinal).ToArray();
        }
        finally { serial.Release(); }
    }

    public async Task<string[]> AvailableLabelsAsync() => (await ReadLabelsAsync()).Labels;

    public async Task<(string[] Labels, Dictionary<string, int> Frequencies)> ReadLabelsAsync()
    {
        RequireWorkspace();
        var data = await transport.CallAsync("/note-entries/labels", "GET", null, default);
        RequireWorkspace();
        var archived = data.TryGetProperty("archived_labels", out var archivedEl) && archivedEl.ValueKind == JsonValueKind.Array
            ? archivedEl.EnumerateArray().Select(row => row.GetProperty("name").GetString()).ToHashSet()
            : new HashSet<string?>();
        var list = new List<string>();
        var freq = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in data.GetProperty("labels").EnumerateArray())
        {
            var name = row.GetProperty("name").GetString();
            if (string.IsNullOrEmpty(name) || archived.Contains(name)) continue;
            list.Add(name);
            if ((row.TryGetProperty("count", out var countEl) || row.TryGetProperty("usage_count", out countEl)) &&
                countEl.ValueKind == JsonValueKind.Number && countEl.TryGetInt32(out var count) && count > 0)
                freq[name] = count;
        }
        return (list.ToArray(), freq);
    }

    public async Task<string> CreateLabelAsync(string name, CancellationToken cancellation = default)
    {
        name = ValidateText(name, "标签");
        if (name.Length > 64) throw new ArgumentException("标签须为 1–64 个字符。");
        var saveId = Guid.NewGuid().ToString("D");
        var payload = JsonSerializer.SerializeToElement(new { name, save_id = saveId });
        return await ConfirmWrite("/note-entries/labels", "POST", payload, json =>
            json.TryGetProperty("name", out var savedName) && savedName.ValueKind == JsonValueKind.String
                ? savedName.GetString()! : name, cancellation);
    }
    public async Task<NativeNote> CreateNoteAsync(DateOnly date, string text, string category, string[] selectedLabels)
    {
        var id=Guid.NewGuid().ToString("D");
        var builtin=category=="work" ? "工作" : "生活";
        var labels=new[]{builtin}.Concat(selectedLabels).Distinct().ToArray();
        text=ValidateText(text, "碎碎念");
        var payload=JsonSerializer.SerializeToElement(new {version=0,save_id=id,date=Day(date),text,category,labels});
        return await ConfirmWrite("/note-entries/"+id,"PUT",payload,json =>
        {
            if (json.GetProperty("id").GetString()!=id || json.GetProperty("version").GetInt64()!=1 ||
                json.GetProperty("text").GetString()!=text || json.GetProperty("category").GetString()!=category)
                throw new InvalidDataException("Unexpected note receipt.");
            return ParseNote(json, category, DateTimeOffset.UtcNow) with {PendingWebsite = json.TryGetProperty("pendingWebsite", out var pending) && pending.ValueKind == JsonValueKind.True};
        }, default);
    }

    private static NativeNote ParseNote(JsonElement row, string category, DateTimeOffset? fallbackTime)
    {
        var id = row.GetProperty("id").GetString();
        if (string.IsNullOrEmpty(id) || row.GetProperty("category").GetString() != category)
            throw new InvalidDataException("Unexpected local note.");
        DateTimeOffset? created = row.TryGetProperty("created_at", out var stamp) && stamp.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(stamp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : fallbackTime;
        IReadOnlyList<string>? labels = row.TryGetProperty("labels", out var labelList) && labelList.ValueKind == JsonValueKind.Array
            ? labelList.EnumerateArray().Where(el => el.ValueKind == JsonValueKind.String).Select(el => el.GetString()!).ToArray()
            : null;
        return new NativeNote(id.ToLowerInvariant(), category, row.GetProperty("text").GetString() ?? "", created, labels){PendingWebsite=row.TryGetProperty("pendingWebsite",out var pending) && pending.ValueKind==JsonValueKind.True};
    }
    private Task<NativeTodo> WriteAsync(string path, string method, JsonElement body,
        Func<NativeTodo, bool> matches, CancellationToken cancellation) =>
        ConfirmWrite(path, method, body, json => {
            var saved=ParseRow(json);
            if (!matches(saved)) throw new InvalidDataException("Unexpected todo receipt.");
            return saved;
        }, cancellation);

    private async Task<T> ConfirmWrite<T>(string path, string method, JsonElement body, Func<JsonElement,T> confirm, CancellationToken cancellation)
    {
        await serial.WaitAsync(cancellation);
        try
        {
            RequireWorkspace();
            if (WriteOutcomeUnknown) throw new LocalTodoApiException("WRITE_OUTCOME_UNKNOWN", true);
            cancellation.ThrowIfCancellationRequested();
            try
            {
                var json = await transport.CallAsync(path, method, body, cancellation);
                RequireWorkspace(mayHaveWritten: true);
                return confirm(json);
            }
            catch (LocalTodoApiException error) when (error.LocalNotSaved) { throw; }
            catch
            {
                // A timeout/cancel/malformed reply may follow an already committed transaction.
                // Keep the draft and block retries; never invent a replacement ID or overwrite.
                WriteOutcomeUnknown = true;
                throw new LocalTodoApiException("WRITE_OUTCOME_UNKNOWN", false);
            }
        }
        finally { serial.Release(); }
    }

    private void RequireWorkspace(bool mayHaveWritten = false)
    {
        if (!StringComparer.Ordinal.Equals(workspace, transport.WorkspaceToken))
            throw new LocalTodoApiException("WORKSPACE_CHANGED", !mayHaveWritten);
    }

    private static NativeTodo ParseRow(JsonElement row)
    {
        var id = row.GetProperty("id").GetString()!; ValidateId(id);
        var text = row.GetProperty("text").GetString()!; ValidateText(text);
        var version = row.GetProperty("version").GetInt64(); ValidateVersion(version);
        if (row.GetProperty("deleted_at").ValueKind != JsonValueKind.Null)
            throw new InvalidDataException("A deleted row cannot be projected as an active todo.");
        return new NativeTodo(id.ToLowerInvariant(), ParseDay(row.GetProperty("date").GetString()), text,
            row.GetProperty("completed").GetBoolean(), version,
            row.TryGetProperty("note", out var note) && note.ValueKind == JsonValueKind.String ? note.GetString() : null,
            row.Clone());
    }

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateOnly ParseDay(string? value) => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
        DateTimeStyles.None, out var date) ? date : throw new InvalidDataException("Invalid todo date.");
    private static void ValidateId(string id)
    {
        if (id is null || !Regex.IsMatch(id, "\\A[a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[1-8][a-fA-F0-9]{3}-[89abAB][a-fA-F0-9]{3}-[a-fA-F0-9]{12}\\z"))
            throw new ArgumentException("Invalid todo UUID.");
    }
    private static void ValidateVersion(long version)
    {
        if (version is < 1 or >= 9007199254740991) throw new ArgumentOutOfRangeException(nameof(version));
    }
    public static string ValidateText(string text, string kind = "待办")
    {
        if (text is null || text.Length is 0 or > 500) throw new ArgumentException(kind + "须为 1–500 个字符。");
        for (var index = 0; index < text.Length; index++)
        {
            var value = text[index];
            if (value is <= '\u0008' or '\u000b' or '\u000c' or >= '\u000e' and <= '\u001f' or '\u007f')
                throw new ArgumentException(kind + "包含无效控制字符。");
            if (char.IsHighSurrogate(value))
            {
                if (index + 1 >= text.Length || !char.IsLowSurrogate(text[++index])) throw new ArgumentException(kind + "文字编码无效。");
            }
            else if (char.IsLowSurrogate(value)) throw new ArgumentException(kind + "文字编码无效。");
        }
        // ECMAScript trim agrees with the existing local API, including BOM but excluding NEL.
        // .NET string.Trim has different Unicode whitespace semantics.
        static bool TrimCharacter(char value) => value is '\u0009' or '\u000a' or '\u000b' or '\u000c' or '\u000d' or
            '\u0020' or '\u00a0' or '\u1680' or >= '\u2000' and <= '\u200a' or '\u2028' or '\u2029' or
            '\u202f' or '\u205f' or '\u3000' or '\ufeff';
        var start = 0; var end = text.Length;
        while (start < end && TrimCharacter(text[start])) start++;
        while (end > start && TrimCharacter(text[end - 1])) end--;
        if (start == end) throw new ArgumentException(kind + "须为 1–500 个字符。");
        return text[start..end];
    }
}
