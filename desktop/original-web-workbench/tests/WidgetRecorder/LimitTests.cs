using Haoduoyu.OriginalUi.Policy;
using Haoduoyu.OriginalUi.Recorder;

/// <summary>时长提醒在事情发生之前说；下载只放行网站自己的文件，名字安全。</summary>
internal static class LimitTests
{
    private static void Expect(bool ok,string what){if(!ok)throw new Exception(what);}

    internal static void Run()
    {
        static TimeSpan At(double minutes)=>TimeSpan.FromMinutes(minutes);
        Expect(RecordingLimits.Hint(At(27.9))=="" && RecordingLimits.Stage(At(0))==0,"Reminder too early");
        Expect(RecordingLimits.Hint(At(28)).Contains("满 30 分钟就不能存成日记"),"The diary limit must be announced before it passes");
        Expect(RecordingLimits.Hint(At(30.1))=="超过 30 分钟，只能存成长录音","Diary no longer possible");
        Expect(RecordingLimits.Hint(At(55))=="再录 5 分钟会自动停止并保存" && RecordingLimits.Hint(At(56.5))=="再录 4 分钟会自动停止并保存",
            "Unexpected countdown: "+RecordingLimits.Hint(At(55)));
        Expect(RecordingLimits.Hint(At(59.5))=="不到 1 分钟就会自动停止并保存","Last minute");
        var stages=Enumerable.Range(0,600).Select(n=>RecordingLimits.Stage(At(n/10.0))).ToArray();
        Expect(stages.SequenceEqual(stages.Order()) && stages.Distinct().SequenceEqual(new[]{0,1,2,3,4}),"Reminder stages must only move forward");
        Expect(RecordingLimits.Whole==At(RecordingModes.Minutes("long")) && At(30)==At(RecordingModes.Minutes("diary")),"Limits differ from the recording modes");

        static string Held(double seconds)=>RecordingLimits.SpeechHint(TimeSpan.FromSeconds(seconds));
        Expect(Held(0)=="正在听 · 松开保存文字" && Held(39.9)=="正在听 · 松开保存文字" && Held(40)=="正在听 · 还能说 10 秒" &&
            Held(49.5)=="正在听 · 还能说 1 秒" && Held(51)=="正在听 · 还能说 0 秒","Hold-to-talk countdown");
        Expect(RecordingLimits.Meter(0)==0 && RecordingLimits.Meter(double.NaN)==0 && RecordingLimits.Meter(1)==1 && RecordingLimits.Meter(.001)==0 &&
            RecordingLimits.Meter(.03) is >.3 and <.5,"Level bar scale");

        const string page="https://haoduoyu.xyz/?page=notes";
        foreach(var file in new[]{"https://haoduoyu.xyz/api/v1/export","blob:https://haoduoyu.xyz/11111111-2222-4333-8444-555555555555"})
            Expect(DownloadPolicy.Allowed(page,file),"Site file refused: "+file);
        foreach(var (source,file) in new[]{
            (page,"https://example.com/a.txt"),(page,"http://haoduoyu.xyz/a.txt"),(page,"https://haoduoyu.xyz:444/a.txt"),
            (page,"https://me@haoduoyu.xyz/a.txt"),(page,"https://haoduoyu.xyz.example.com/a"),(page,"blob:https://example.com/1"),
            (page,"blob:https://haoduoyu.xyz.example.com/1"),(page,"data:text/plain,x"),(page,""),
            ("https://example.com/","https://haoduoyu.xyz/a.txt"),("https://haoduoyu.original-ui.invalid/","blob:https://haoduoyu.xyz/1")})
            Expect(!DownloadPolicy.Allowed(source,file),"Foreign download allowed: "+file);
        foreach(var (given,expected) in new[]{
            (@"C:\Users\me\Downloads\读书会 第 3 期.mp3","读书会 第 3 期.mp3"),("../../a:b*c?.txt","a_b_c_.txt"),("con.txt","_con.txt"),
            ("照片\u202Egpj.exe","照片gpj.exe"),("名字. . ","名字"),("","好多鱼下载"),(".mp3","好多鱼下载.mp3"),("..","好多鱼下载"),
            (new string('长',300)+".mp3",new string('长',100)+".mp3")})
            Expect(DownloadPolicy.FileName(given)==expected,$"Unsafe file name for {given}: {DownloadPolicy.FileName(given)}");
        Console.WriteLine("Recording limits, hold-to-talk countdown and website download rules verified.");
    }
}
