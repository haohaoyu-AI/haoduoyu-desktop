#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Haoduoyu.OriginalUi.Policy;
using Haoduoyu.OriginalUi.Recorder;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private const string HistoryAudioPrefix="https://audio.recordings.invalid/history/";
    private HistoryRecordings? historyReader;
    private readonly Dictionary<string,HistoryRecordings.Entry> historyFiles=new();
    private int historyRevision;

    private async Task CheckHistory(CancellationToken cancel)
    {
        var reader=new HistoryRecordings(widgetRecorder!.WebsiteHttp,recordingIdentity.Owner);
        try{
            if(!await reader.Enabled(cancel) || cancel.IsCancellationRequested)return;
            historyReader=reader;
            PostRecording(new {historyRecordings=true});
        }catch(Exception){ /* An older or offline site must not block the local library. */ }
    }

    private async Task ListHistory(JsonElement message,CancellationToken cancel)
    {
        if(historyReader is not {} reader)return;
        int revision=++historyRevision;
        int serial=message.GetProperty("serial").GetInt32();
        int offset=message.GetProperty("offset").GetInt32();
        if(offset==0)historyFiles.Clear();
        try{
            string Field(string key)=>message.GetProperty(key).GetString()??"";
            var page=await reader.List(Field("q"),Field("from"),Field("to"),message.GetProperty("pending").GetBoolean(),offset,cancel);
            if(cancel.IsCancellationRequested || revision!=historyRevision)return;
            foreach(var row in page.Items)if(row.Play is {} id)historyFiles[id]=row;
            PostRecording(new {historyPage=page,serial});
        }catch(Exception ex){
            if(cancel.IsCancellationRequested || revision!=historyRevision)return;
            if(ex is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.NotFound }){
                historyFiles.Clear();
                historyReader=null;
                PostRecording(new {historyRecordings=false,notice="历史录音暂未开放，请重新打开录音库。"});
            }else PostRecording(new {historyFailed=true,serial});
        }
    }

    // WebView2 may seek before the previous request returns. Each response is a
    // single bounded range, tied to this page and to the current search results.
    private async void ServeHistoryAudio(CoreWebView2Environment env,CoreWebView2WebResourceRequestedEventArgs args,CancellationToken cancel)
    {
        var request=args.Request;
        var play=request.Uri[HistoryAudioPrefix.Length..];
        if(request.Method!="GET" || historyReader is not {} reader || !historyFiles.TryGetValue(play,out var row)){
            args.Response=DeniedAudio(env);
            return;
        }
        var deferral=args.GetDeferral();
        try{
            var range=request.Headers.Contains("Range")?request.Headers.GetHeader("Range"):"bytes=0-";
            var chunk=await reader.Audio(play,range,cancel);
            cancel.ThrowIfCancellationRequested();
            if(!historyFiles.TryGetValue(play,out var current) || current!=row)throw new InvalidDataException();
            var headers=$"Content-Type: {chunk.Type}\r\nCache-Control: private, no-store\r\nAccept-Ranges: bytes\r\n"+
                $"Content-Length: {chunk.Bytes.Length}\r\nContent-Range: bytes {chunk.Start}-{chunk.End}/{chunk.Total}";
            args.Response=env.CreateWebResourceResponse(new MemoryStream(chunk.Bytes,false),206,"Partial Content",headers);
        }catch(Exception){
            if(!cancel.IsCancellationRequested)args.Response=DeniedAudio(env);
        }finally{
            try{deferral.Complete();}
            catch(Exception) when(cancel.IsCancellationRequested){}
        }
    }

    private async Task SaveHistory(string play,CancellationToken cancel)
    {
        if(historyReader is not {} reader || !historyFiles.TryGetValue(play,out var row))return;
        string result="";
        try{
            // Leave WebMessageReceived before starting the modal Windows dialog.
            await System.Windows.Threading.Dispatcher.Yield();
            await savePrompt.WaitAsync(cancel);
            string path;
            try{
                cancel.ThrowIfCancellationRequested();
                var extension=row.Extension!;
                var dialog=new SaveFileDialog{
                    Title="下载历史录音原件",FileName=DownloadPolicy.FileName(row.Title+extension),
                    InitialDirectory=DownloadsFolder(),OverwritePrompt=true,AddToRecent=false,
                    DefaultExt=extension,Filter=$"原声文件|*{extension}"
                };
                if(dialog.ShowDialog(this)!=true)return;
                path=dialog.FileName;
                if(!Path.GetExtension(path).Equals(extension,StringComparison.OrdinalIgnoreCase)){
                    result="请保留原件的文件扩展名。";
                    return;
                }
            }finally{savePrompt.Release();}
            await reader.Save(play,path,cancel);
            result="已下载原件";
        }catch(Exception){result="原声没有下载完，请检查网络和保存位置后重试。";}
        finally{if(!cancel.IsCancellationRequested)PostRecording(new {historySaved=play,result});}
    }
}
#endif
