using System.IO;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal static class RecordingUsage
{
    // Historical on-device Gemini usage, retained for the existing recorder details.
    private static string Ledger(string store)=>Path.Combine(store,
        "usage-"+DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM")+".json");
    internal sealed record Usage(int Requests=0,double Minutes=0,decimal Dollars=0);
    internal static Usage ReadUsage(string store)=>File.Exists(Ledger(store)) ?
        JsonSerializer.Deserialize<Usage>(File.ReadAllText(Ledger(store)))! : new();

}
