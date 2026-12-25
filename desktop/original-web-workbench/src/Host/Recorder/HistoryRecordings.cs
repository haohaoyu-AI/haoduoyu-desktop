using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Haoduoyu.OriginalUi.Recorder;

// Only the website can resolve a play number. No Drive IDs, paths or local recording
// jobs enter the history catalog. SiteLoginHandler verifies the owner for each GET.
internal sealed class HistoryRecordings(HttpClient http,string owner)
{
    internal sealed record Entry(string Title,string? Date,string Status,string? Review,
        [property:JsonPropertyName("raw_date_hint")]string? Hint,
        [property:JsonPropertyName("duration_ms")]long? Duration,
        string? Play,string? Extension);
    internal sealed record Page(Entry[] Items,int? Next);
    internal sealed record Chunk(byte[] Bytes,string Type,long Start,long Total)
    {
        internal long End=>Start+Bytes.Length-1;
    }
    private const int Block=512*1024;
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static readonly string[] Extensions=[".mp3",".m4a",".mp4",".webm",".ogg",".opus",".wav",".aac",".amr",".flac"];

    private HttpRequestMessage Get(string path)
    {
        var request=RecordingWebsite.Request(HttpMethod.Get,path,owner);
        request.Headers.Add("X-Diary-Owner",owner);
        return request;
    }

    private async Task<JsonElement> Read(string path,CancellationToken cancel)
    {
        using var request=Get(path);
        using var response=await http.SendAsync(request,cancel);
        if(response.StatusCode!=HttpStatusCode.OK)throw new HttpRequestException(null,null,response.StatusCode);
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
        return doc.RootElement.GetProperty("data").Clone();
    }

    internal async Task<bool> Enabled(CancellationToken cancel)
    {
        JsonElement flag;
        try{flag=await Read("recordings/enabled",cancel);}
        catch(HttpRequestException ex) when(ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound){
            return false;
        }
        bool On(string key)=>flag.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.True;
        return owner.Length==64 && On("enabled") && On("diaryPage") && On("historyRecordings") &&
            flag.TryGetProperty("diaryScope",out var scope) && scope.GetString()==owner;
    }

    internal async Task<Page> List(string q,string from,string to,bool pending,int offset,CancellationToken cancel)
    {
        if(q.Length>200 || offset<0)throw new InvalidDataException();
        string path="history-recordings?offset="+offset;
        if(q.Length>0)path+="&q="+Uri.EscapeDataString(q);
        if(pending)path+="&pending=1";
        else{
            if(from.Length>0)path+="&from="+Uri.EscapeDataString(from);
            if(to.Length>0)path+="&to="+Uri.EscapeDataString(to);
        }
        var page=(await Read(path,cancel)).Deserialize<Page>(Json)??throw new InvalidDataException();
        if(page.Items.Length>25 || page.Next is int next && next<=offset)throw new InvalidDataException();
        for(int i=0;i<page.Items.Length;i++){
            var row=page.Items[i];
            if(row.Status=="missing_audio" || !Guid.TryParseExact(row.Play,"D",out _) ||
                !Extensions.Contains(row.Extension,StringComparer.OrdinalIgnoreCase))
                page.Items[i]=row with { Play=null,Extension=null };
        }
        return page;
    }

    internal async Task<Chunk> Audio(string play,string range,CancellationToken cancel)
    {
        if(!Guid.TryParseExact(play,"D",out _) || !RangeHeaderValue.TryParse(range,out var requested) ||
            requested.Unit!="bytes" || requested.Ranges.Count!=1)throw new InvalidDataException();
        var part=requested.Ranges.Single();
        using var request=Get("history-recordings/audio/"+play);
        request.Headers.Range=requested;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        var headers=response.Content.Headers;
        if(response.StatusCode!=HttpStatusCode.PartialContent ||
            headers.ContentRange is not {Unit:"bytes",From:long start,To:long end,Length:long total} ||
            headers.ContentType?.MediaType is not string type || !type.StartsWith("audio/",StringComparison.OrdinalIgnoreCase) ||
            end<start || end>=total || end-start>=Block ||
            start!=(part.From??Math.Max(0,total-part.To!.Value)) ||
            part.From.HasValue && part.To.HasValue && end>part.To.Value ||
            headers.ContentLength is long length && length!=end-start+1)throw new InvalidDataException();
        using var stream=await response.Content.ReadAsStreamAsync(timeout.Token);
        var bytes=new byte[(int)(end-start+1)];
        await stream.ReadExactlyAsync(bytes,timeout.Token);
        if(!headers.ContentLength.HasValue && await stream.ReadAsync(new byte[1],timeout.Token)!=0)
            throw new InvalidDataException();
        return new(bytes,type,start,total);
    }

    internal async Task Save(string play,string path,CancellationToken cancel)
    {
        string temp=Path.Combine(Path.GetDirectoryName(path)!,Guid.NewGuid().ToString("N")+".part");
        try{
            await using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true)){
                long? total=null;
                do{
                    var chunk=await Audio(play,$"bytes={file.Position}-",cancel);
                    total??=chunk.Total;
                    if(chunk.Total!=total)throw new InvalidDataException();
                    await file.WriteAsync(chunk.Bytes,cancel);
                }while(file.Position<total);
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(temp,path,true);
        }finally{File.Delete(temp);}
    }
}
