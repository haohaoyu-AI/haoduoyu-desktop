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
    private readonly HashSet<string> historyDetailIds=new(StringComparer.Ordinal);
    private CancellationTokenSource? historyRequest;
    private int historyRevision;

    private void CancelHistoryDetail()
    {
        var pending=historyRequest;
        historyRequest=null;
        pending?.Cancel();
    }

    private void ClearHistoryPage()
    {
        ++historyRevision;
        CancelHistoryDetail();
        historyDetailIds.Clear();
        historyFiles.Clear();
    }

    private void HideHistory()
    {
        ClearHistoryPage();
        historyReader=null;
        PostRecording(new {historyRecordings=false,notice="历史录音暂未开放，请重新打开录音库。"});
    }

    private async Task CheckHistory(CancellationToken cancel)
    {
        var reader=new HistoryRecordings(widgetRecorder!.WebsiteHttp,recordingIdentity.Owner);
        try{
            if(!await reader.Enabled(cancel) || cancel.IsCancellationRequested)return;
            historyReader=reader;
            PostRecording(new {historyRecordings=true});
            ShowHistoryDownloads();
        }catch(Exception){ /* An older or offline site must not block the local library. */ }
    }

    private async Task ListHistory(JsonElement message,CancellationToken cancel)
    {
        if(historyReader is not {} reader)return;
        int serial=message.GetProperty("serial").GetInt32();
        int offset=message.GetProperty("offset").GetInt32();
        if(offset==0)ClearHistoryPage();
        int revision=++historyRevision;
        try{
            string Field(string key)=>message.GetProperty(key).GetString()??"";
            var page=await reader.List(Field("q"),Field("from"),Field("to"),message.GetProperty("pending").GetBoolean(),offset,cancel);
            if(cancel.IsCancellationRequested || revision!=historyRevision)return;
            foreach(var row in page.Items){
                if(row.Play is {} id)historyFiles[id]=row;
                if(row.DetailId is {} detail)historyDetailIds.Add(detail);
            }
            PostRecording(new {historyPage=page,serial});
        }catch(Exception ex){
            if(cancel.IsCancellationRequested || revision!=historyRevision)return;
            if(ex is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized or HttpStatusCode.NotFound }){
                HideHistory();
            }else PostRecording(new {historyFailed=true,serial});
        }
    }

    // The view can request only a ready entry in its current search. No text is held
    // by the catalog. The request identity also distinguishes A -> B -> A.
    private async Task ReadHistoryDetail(string id,int serial,CancellationToken page)
    {
        CancelHistoryDetail();
        if(historyReader is not {} reader || !historyDetailIds.Contains(id))return;
        using var request=CancellationTokenSource.CreateLinkedTokenSource(page);
        historyRequest=request;
        long epoch=Interlocked.Read(ref SiteLogin.RecordingEpoch);
        bool Current()=>historyRequest==request && !request.IsCancellationRequested && historyReader==reader &&
            epoch==Interlocked.Read(ref SiteLogin.RecordingEpoch);
        try{
            var detail=await reader.ReadDetail(id,request.Token);
            if(Current())PostRecording(new {historyDetail=detail,serial});
        }catch(Exception ex){
            if(!Current())return;
            if(ex is HttpRequestException {StatusCode:HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden}){
                HideHistory();
                return;
            }
            bool refresh=ex is HttpRequestException {StatusCode:HttpStatusCode.NotFound} or InvalidDataException;
            PostRecording(new {historyDetailError=refresh?"refresh":"retry",id,serial});
        }finally{
            if(historyRequest==request)historyRequest=null;
        }
    }

    // WebView2 may seek before the previous request returns. Each response is a
    // single bounded range, tied to this page and to the current search results.
    private async void ServeHistoryAudio(CoreWebView2Environment env,CoreWebView2WebResourceRequestedEventArgs args,CancellationToken cancel)
    {
        try{await RespondHistoryAudio(env,args,cancel);}
        catch(Exception){ /* WebView2 can disappear before the response or deferral is delivered. */ }
    }

    private async Task RespondHistoryAudio(CoreWebView2Environment env,CoreWebView2WebResourceRequestedEventArgs args,CancellationToken cancel)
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
        }finally{deferral.Complete();}
    }

    // Save operations belong to the verified login, independent of the current
    // library page, selection and search. Do not replay a result to a new owner.
    private sealed class HistoryDownload(string title)
    {
        internal readonly string Title=title;
        internal readonly CancellationTokenSource Stop=new();
        internal readonly TaskCompletionSource Done=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string Result="";
    }
    private readonly Dictionary<string,HistoryDownload> historyDownloads=new();

    private void ShowHistoryDownloads()
    {
        if(historyReader==null)return;
        try{
            PostRecording(new {historyDownloads=historyDownloads.Select(pair=>new {
                play=pair.Key,title=pair.Value.Title,result=pair.Value.Result
            }).ToArray()});
        }catch(Exception) when(surfaceClosed || recordingPage==null){}
        catch(System.Runtime.InteropServices.COMException){}
        catch(InvalidOperationException){}
    }

    private Task StopHistoryDownloads()
    {
        var current=historyDownloads.Values.ToArray();
        historyDownloads.Clear();
        foreach(var item in current)if(!item.Done.Task.IsCompleted)item.Stop.Cancel();
        return Task.WhenAll(current.Select(item=>item.Done.Task));
    }

    private void CancelOrDismissHistoryDownload(string play)
    {
        if(!historyDownloads.TryGetValue(play,out var item))return;
        if(item.Done.Task.IsCompleted)historyDownloads.Remove(play);
        else item.Stop.Cancel();
        ShowHistoryDownloads();
    }

    private async Task SaveHistory(string play,CancellationToken page)
    {
        if(historyReader is not {} reader || !historyFiles.TryGetValue(play,out var row) ||
            flushingClose || historyDownloads.TryGetValue(play,out var previous) && !previous.Done.Task.IsCompleted)return;
        var item=historyDownloads[play]=new HistoryDownload(row.Title);
        string result="已取消下载";
        bool confirmed=false;
        try{
            // Leave WebMessageReceived before starting the modal Windows dialog.
            await System.Windows.Threading.Dispatcher.Yield();
            using var prompt=CancellationTokenSource.CreateLinkedTokenSource(page,item.Stop.Token);
            await savePrompt.WaitAsync(prompt.Token);
            string path;
            try{
                prompt.Token.ThrowIfCancellationRequested();
                var extension=row.Extension!;
                var dialog=new SaveFileDialog{
                    Title="下载历史录音原件",FileName=DownloadPolicy.FileName(
                        (string.IsNullOrWhiteSpace(row.DownloadTitle)?row.Title:row.DownloadTitle)+extension),
                    InitialDirectory=DownloadsFolder(),OverwritePrompt=true,AddToRecent=false,
                    DefaultExt=extension,Filter=$"原声文件|*{extension}"
                };
                if(dialog.ShowDialog(this)!=true)return;
                path=dialog.FileName;
                if(!Path.GetExtension(path).Equals(extension,StringComparison.OrdinalIgnoreCase)){
                    result="没有下载，请保留原件的文件扩展名";
                    return;
                }
            }finally{savePrompt.Release();}
            item.Stop.Token.ThrowIfCancellationRequested();
            confirmed=true;
            ShowHistoryDownloads();
            await reader.Save(play,path,item.Stop.Token);
            result="已下载原件";
        }catch(OperationCanceledException) when(item.Stop.IsCancellationRequested || !confirmed && page.IsCancellationRequested){
            result="已取消下载";
        }catch(Exception){result="下载失败，请检查网络和保存位置后重试";}
        finally{
            item.Result=result;
            bool same=historyDownloads.GetValueOrDefault(play)==item;
            item.Done.TrySetResult();
            item.Stop.Dispose();
            if(same){
                ShowHistoryDownloads();
                // Reuse the usual idle, visibility and draft checks for a deferred update.
                if(followTarget!=null)_=FollowSoonAsync();
            }
            try{
                if(same)DownloadNotice(result,"「"+item.Title+"」");
                else DownloadNotice("历史录音下载已取消","工作台正在退出或重新核实登录，请稍后重新下载。");
            }catch(Exception) when(surfaceClosed || !websiteReady){}
        }
    }
}
#endif
