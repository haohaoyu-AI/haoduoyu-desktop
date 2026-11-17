using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Haoduoyu.OriginalUi;

internal static class TodoImportCrashScenario
{
    internal static bool IsPhase(string phase) => phase is
        "import-crash-pending" or "import-crash-applied" or "import-reopen-empty" or "import-reopen-committed";

    internal static async Task Run(OriginalUiWindow window, string phase, string root)
    {
        await WaitFor(window, result => IsTrue(result, "ready"));
        var receipt = ReadPriorReceipt(phase, root);
        var script = "window.todoImportCrashStart(" + JsonSerializer.Serialize(phase) + "," +
            JsonSerializer.Serialize(receipt) + ")";
        if (await window.Core.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(3)) != "true")
            throw new InvalidOperationException("Crash fixture declined the requested phase.");

        var (result, observedTicks) = await WaitFor(window, probe => probe.TryGetProperty("checkpoint", out var checkpoint) &&
            checkpoint.ValueKind == JsonValueKind.Object);
        var checkpoint = result.GetProperty("checkpoint");
        if (checkpoint.GetProperty("phase").GetString() != phase)
            throw new InvalidOperationException("Crash fixture reported an unexpected phase.");
        if (phase.StartsWith("import-reopen-", StringComparison.Ordinal))
        {
            if (!IsTrue(checkpoint, "verified")) throw new InvalidOperationException("Reopen verification was not proven.");
            File.WriteAllText(Path.Combine(root, phase + "-checkpoint.json"), checkpoint.GetRawText());
            Console.WriteLine("PASS forced-crash IndexedDB " + phase + " " + checkpoint.GetRawText());
            return;
        }

        if (phase == "import-crash-pending" &&
            (checkpoint.GetProperty("requests").GetInt32() != 5 || checkpoint.GetProperty("transactionAgeMs").GetDouble() > 3500))
            throw new InvalidOperationException("No timely checkpoint after the five successful uncommitted requests.");
        if (phase == "import-crash-applied" && (!IsTrue(checkpoint, "committed") || !IsTrue(checkpoint, "verified")))
            throw new InvalidOperationException("The completed import was not independently verified before the kill fence.");

        var marker = Path.Combine(root, phase + "-kill-fence.json");
        var temporary = marker + ".pending";
        File.WriteAllText(temporary, JsonSerializer.Serialize(new {
            phase, processId = Environment.ProcessId, browserProcessId = window.Core.BrowserProcessId,
            observedTicks, stopwatchFrequency = Stopwatch.Frequency, checkpoint,
        }));
        File.Move(temporary, marker);
        // The external runner owns the exact host process and terminates the tree.
        // A child that can finish normally has not passed this phase.
        await Task.Delay(TimeSpan.FromSeconds(12));
        throw new TimeoutException("The synthetic runner did not terminate the fixture process after its kill fence.");
    }

    private static string? ReadPriorReceipt(string phase, string root)
    {
        if (phase != "import-reopen-committed") return null;
        using var prior = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "import-crash-applied-kill-fence.json")));
        var receipt = prior.RootElement.GetProperty("checkpoint").GetProperty("receiptId").GetString();
        if (!Guid.TryParseExact(receipt, "D", out _)) throw new InvalidOperationException("Prior commit receipt is unavailable.");
        return receipt;
    }

    private static bool IsTrue(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static async Task<(JsonElement Value, long Ticks)> WaitFor(OriginalUiWindow window, Func<JsonElement, bool> done)
    {
        var deadline = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(deadline) < TimeSpan.FromSeconds(10))
        {
            var ticks = Stopwatch.GetTimestamp();
            var json = await window.Core.ExecuteScriptAsync("window.todoImportCrashProbe?.() ?? null")
                .WaitAsync(TimeSpan.FromSeconds(3));
            using var document = JsonDocument.Parse(json);
            var probe = document.RootElement;
            if (probe.ValueKind == JsonValueKind.Object)
            {
                if (probe.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
                    throw new InvalidOperationException("Crash fixture failed: " + error.GetString());
                if (done(probe)) return (probe.Clone(), ticks);
            }
            await Task.Delay(25);
        }
        throw new TimeoutException("The isolated crash fixture did not reach its required IndexedDB state.");
    }
}
