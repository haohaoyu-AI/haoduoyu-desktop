namespace Haoduoyu.OriginalUi.Recorder;

/// <summary>录音的几个时长限制，以及快到限制时提前说的话。暂停的时间不算在内。</summary>
internal static class RecordingLimits
{
    internal static readonly TimeSpan Whole=TimeSpan.FromMinutes(60), Speech=TimeSpan.FromSeconds(50);
    internal const string WholeReached="录满 60 分钟，已自动停止并保存";
    internal const string SpeechReached="一次最多说 50 秒，已停下，正在保存…";

    /// <summary>录到了哪个阶段。数字变大时提醒一次。</summary>
    internal static int Stage(TimeSpan elapsed)=>elapsed.TotalMinutes switch{>=59=>4,>=55=>3,>=30=>2,>=28=>1,_=>0};

    internal static string Hint(TimeSpan elapsed)=>Stage(elapsed) switch{
        1=>"满 30 分钟就不能存成日记，只能存成长录音",
        2=>"超过 30 分钟，只能存成长录音",
        3=>$"再录 {(int)Math.Ceiling((Whole-elapsed).TotalMinutes)} 分钟会自动停止并保存",
        4=>"不到 1 分钟就会自动停止并保存",
        _=>""};

    /// <summary>按住说话时显示的话，最后 10 秒倒数。</summary>
    internal static string SpeechHint(TimeSpan held)
    {
        int left=(int)Math.Ceiling((Speech-held).TotalSeconds);
        return left>10?"正在听 · 松开保存文字":$"正在听 · 还能说 {Math.Max(0,left)} 秒";
    }

    /// <summary>音量峰值（0 到 1）换成音量条的长度。按分贝显示，平常说话也看得出起伏。</summary>
    internal static double Meter(double peak)=>peak<=0?0:Math.Clamp((20*Math.Log10(peak)+50)/50,0,1);
}
