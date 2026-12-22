#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using Haoduoyu.OriginalUi.Policy;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed partial class WidgetRecorder
{
    private bool speaking;
    internal IEnumerable<(string Id,string Caption)> PendingSpeech()
    {
        if(access==null)yield break;
        var root=Path.Combine(store,"speech");
        if(!Directory.Exists(root))yield break;
        foreach(var dir in Directory.EnumerateDirectories(root)){
            (string Id,string Caption)? item=null;
            try{
                FileSystemTrust.RejectLinksInExistingPath(Path.Combine(dir,"pending.json"));
                FileSystemTrust.RejectLinksInExistingPath(Path.Combine(dir,RecordingFiles.Audio));
                var note=JsonSerializer.Deserialize<RecordingNote>(File.ReadAllText(Path.Combine(dir,"pending.json")));
                if(note!=null && Guid.TryParseExact(note.Id,"D",out _) && Reporter.Identity.Owns(note.RecordingScope) && Path.GetFileName(dir)==note.Id &&
                    new FileInfo(Path.Combine(dir,RecordingFiles.Audio)) is {Exists:true,Length:>0} audio){
                    var time=audio.LastWriteTimeUtc.AddHours(8).ToString("MM-dd HH:mm:ss");
                    var label=string.IsNullOrWhiteSpace(note.Text)?"待转文字":note.Text.Trim().ReplaceLineEndings(" ");
                    item=(note.Id,$"{time}  {label[..Math.Min(label.Length,18)]}");
                }
            }catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException){}
            if(item is {} pending)yield return pending;
        }
    }

    private void RefreshSpeechRetry()
    {
        try{view?.ShowSpeechRetry(PendingSpeech().OrderBy(x=>x.Caption).ThenBy(x=>x.Id).ToArray());}
        catch(Exception){view?.Feedback("暂存目录不可读");}
    }

    private async Task Speak(Task? release,string? retryId=null)
    {
        if(capture!=null && !speaking){view?.Feedback("正在录音，停止后才能按住说话",true);return;}
        if(speaking || changing || closing || access==null || view==null)return;
        using var work=LocalWork();
        var token=work.Token;
        speaking=true;
        bool full=false;
        try{
            if(release!=null && await Task.WhenAny(release,Task.Delay(300,token))==release){
                view.FocusNote();return;
            }
            token.ThrowIfCancellationRequested();
            Paint();
            string dir;
            RecordingNote note;
            if(release!=null){
                if(view==null || release.IsCompleted)return;
                note=new(Guid.NewGuid().ToString("D"),DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd"),
                    "",Reporter.Identity.Owner,view.Model.CategoryLabel);
                dir=Path.Combine(store,"speech",note.Id);
                Directory.CreateDirectory(dir);
                Disk.Write(Path.Combine(dir,"pending.json"),JsonSerializer.Serialize(note));
                var interrupted=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var mic=makeCapture(()=>interrupted.TrySetResult(true));
                view.Feedback("正在打开麦克风…");
                await mic.Start(dir);
                var held=Stopwatch.StartNew();
                string shown="";
                while(!release.IsCompleted && !interrupted.Task.IsCompleted && !token.IsCancellationRequested && !full){
                    var hint=RecordingLimits.SpeechHint(held.Elapsed);
                    if(hint!=shown)view?.Feedback(shown=hint);
                    await Task.WhenAny(release,interrupted.Task,Task.Delay(200,token));
                    full=held.Elapsed>=RecordingLimits.Speech;
                }
                await mic.Stop();
                if(interrupted.Task.IsCompleted)throw new IOException();
            }else{
                if(retryId==null || !PendingSpeech().Any(x=>x.Id==retryId))return;
                dir=Path.Combine(store,"speech",retryId);
                note=JsonSerializer.Deserialize<RecordingNote>(File.ReadAllText(Path.Combine(dir,"pending.json")))!;
            }
            token.ThrowIfCancellationRequested();
            if(!Reporter.Identity.Owns(note.RecordingScope) || note.Id!=Path.GetFileName(dir))return;
            var audio=Path.Combine(dir,RecordingFiles.Audio);
            var receipt=Path.Combine(dir,"pending.json");
            view?.Feedback(full?RecordingLimits.SpeechReached:"正在保存碎碎念…");
            if(string.IsNullOrWhiteSpace(note.Text)){
                using var request=RecordingWebsite.Request(HttpMethod.Post,"speech/transcribe",note.RecordingScope);
                request.Content=new ByteArrayContent(await File.ReadAllBytesAsync(audio,token));
                request.Content.Headers.ContentType=new("audio/mpeg");
                using var result=await RecordingWebsite.Send(RecorderOAuth.Http,request,token);
                var text=result.RootElement.GetProperty("data").GetProperty("text").GetString()?.Trim();
                if(string.IsNullOrEmpty(text))throw new IOException();
                note=note with {Text=text};
                Disk.Write(receipt,JsonSerializer.Serialize(note));
            }
            token.ThrowIfCancellationRequested();
            if(!Reporter.Identity.Owns(note.RecordingScope) || Reporter.SaveNote is not {} save)throw new IOException();
            try{
                if(!await save(note,token))throw new IOException();
            }catch(NoteDayRejected){
                token.ThrowIfCancellationRequested();
                if(!Reporter.Identity.Owns(note.RecordingScope))return;
                note=note with {Date=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd")};
                Disk.Write(receipt,JsonSerializer.Serialize(note));
                if(!await save(note,token))throw new IOException();
            }
            token.ThrowIfCancellationRequested();
            File.Delete(audio);
            File.Delete(receipt);
            view?.Feedback(full?"碎碎念已保存 · 说到 50 秒就停了，后面的请再说一条":"碎碎念已保存",true);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception){
            if(!token.IsCancellationRequested)view?.Feedback("未保存 · 有原音时可在本机重试");
        }
        finally{speaking=false;RefreshSpeechRetry();Paint();}
    }
}
#endif
