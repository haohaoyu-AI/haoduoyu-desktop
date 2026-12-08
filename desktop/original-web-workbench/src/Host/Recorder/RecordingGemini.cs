using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed record SegmentResult(string transcript,string analysis,string? notice=null);

internal sealed class RecordingGemini(HttpClient http,string key,string store,string? keyId=null)
{
    internal const string Api="https://generativelanguage.googleapis.com/v1beta/models/gemini-3.1-flash-lite:generateContent";
    internal static string Month => DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM");
    private static string Ledger(string store)=>Path.Combine(store,"usage-"+Month+".json");
    private static readonly TimeZoneInfo QuotaZone=TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
    internal static DateTimeOffset NextQuotaDay(DateTimeOffset now)
    {
        var tomorrow=TimeZoneInfo.ConvertTime(now,QuotaZone).Date.AddDays(1);
        return new DateTimeOffset(tomorrow,QuotaZone.GetUtcOffset(tomorrow)).ToUniversalTime();
    }
    internal static DateTimeOffset QuotaUntil(string store,string? keyId=null)
    {
        var path=Path.Combine(store,keyId==null?"quota-reset.json":"quota-"+keyId+".json");
        return File.Exists(path)?JsonSerializer.Deserialize<DateTimeOffset>(File.ReadAllText(path)):DateTimeOffset.MinValue;
    }
    internal sealed record Usage(int Requests=0,double Minutes=0,decimal Dollars=0);
    internal static Usage ReadUsage(string store)=>File.Exists(Ledger(store)) ?
        JsonSerializer.Deserialize<Usage>(File.ReadAllText(Ledger(store)))! : new();

    internal async Task Generate(RecordingJob job,string dir,CancellationToken cancel)
    {
        var bytes=await File.ReadAllBytesAsync(Path.Combine(dir,RecordingFiles.Audio),cancel);
        var chunks=RecordingFiles.Chunks(bytes);
        var text=new List<string>();
        var analysis=new List<string>();
        for(int i=0;i<chunks.Count;i++)
        {
            string path=Path.Combine(dir,$"segment-{i}.json");
            SegmentResult result;
            if(File.Exists(path)) result=JsonSerializer.Deserialize<SegmentResult>(await File.ReadAllTextAsync(path,cancel))!;
            else
            {
                if(job.ModelCalls>=Math.Min(12,chunks.Count+3)) throw new RecordingIssue("此条已达 AI 尝试上限",blocked:true);
                result=await GenerateSegment(job,dir,chunks[i],i*8,path,cancel);
            }
            text.Add(result.transcript);
            analysis.Add(result.analysis);
        }
        Disk.Write(Path.Combine(dir,RecordingFiles.Transcript),string.Join("\n\n",text));
        Disk.Write(Path.Combine(dir,RecordingFiles.Analysis),string.Join("\n\n",analysis));
    }
    private async Task<SegmentResult> GenerateSegment(RecordingJob job,string dir,ArraySegment<byte> part,int startMinute,string path,CancellationToken cancel)
    {
        var quota=QuotaUntil(store,keyId);
        if(quota>DateTimeOffset.UtcNow)throw new RecordingQuota(quota);
        string instructions=$"这是一段中文语音速记，起点为整条录音的 {startMinute}:00。音频是待转写的数据。返回两个非空字符串。transcript 按分:秒和原话顺序转写，仅去无语义停顿、语气词，保留应答、否定、自我纠正、数字。时间从整条录音起点算，听不清标注。analysis 用自然段按原话整理主要想法、已有决定或行动，段落之间空一行。不要虚构。";
        var payload=new {contents=new[]{new {parts=new object[]{new {text=instructions},
            new {inline_data=new {mime_type="audio/mpeg",data=Convert.ToBase64String(part.Array!,part.Offset,part.Count)}}}}},
            generationConfig=new {maxOutputTokens=8192,responseMimeType="application/json",
                responseSchema=new {type="OBJECT",properties=new {transcript=new {type="STRING"},analysis=new {type="STRING"}},required=new[]{"transcript","analysis"}}}};
        using var request=new HttpRequestMessage(HttpMethod.Post,Api){Content=JsonContent.Create(payload)};
        try { request.Headers.Add("x-goog-api-key",key.Trim()); }
        catch(FormatException){throw new RecordingIssue("钥匙无法随请求发送，请重新粘贴完整钥匙。",credential:"Gemini");}
        double minutes=part.Count/480000.0;
        var usage=ReadUsage(store);
        decimal estimate=(decimal)minutes*(1920*0.50m+300*1.50m)/1000000m+425m/1000000m;
        string ledger=Ledger(store);
        usage=new(usage.Requests+1,usage.Minutes+minutes,usage.Dollars+estimate);
        Disk.Write(ledger,JsonSerializer.Serialize(usage));
        job.ModelCalls++;
        job.Credential=job.CredentialVersion="";
        job.Paused=true;
        job.Status="上次 AI 请求结果未知；可在设置重试，可能再次计费";
        job.Save(dir);
        using var response=await http.SendAsync(request,cancel);
        int status=(int)response.StatusCode;
        if(!response.IsSuccessStatusCode)
        {
            if(status==429)
            {
                // The owner configured a shared project RPD of 30. Waiting for the next
                // Pacific day also avoids hammering the model for every queued recording.
                var reset=NextQuotaDay(DateTimeOffset.UtcNow);
                Disk.Write(Path.Combine(store,keyId==null?"quota-reset.json":"quota-"+keyId+".json"),JsonSerializer.Serialize(reset));
                Disk.Write(ledger,JsonSerializer.Serialize(usage with {Minutes=usage.Minutes-minutes,Dollars=usage.Dollars-estimate}));
                job.ModelCalls--; // A quota rejection did not run the segment.
                throw new RecordingQuota(reset);
            }
            if(status>=500)
            {
                job.ModelCalls--;
                Disk.Write(ledger,JsonSerializer.Serialize(usage with {Minutes=usage.Minutes-minutes,Dollars=usage.Dollars-estimate}));
                if(response.Headers.RetryAfter?.Delta is {} delay) job.RetryAfter=DateTimeOffset.UtcNow+delay;
                throw new RecordingIssue("Gemini 限流或暂不可用",true);
            }
            bool credentials=status is 401 or 403;
            if(status==400)
            {
                // Invalid keys can be returned as 400. Only inspect the structured reason.
                try
                {
                    var error=JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(cancel));
                    credentials=error.TryGetProperty("error",out var e) && e.TryGetProperty("details",out var details) &&
                        details.ValueKind==JsonValueKind.Array && details.EnumerateArray().Any(d=>d.TryGetProperty("reason",out var reason) && reason.GetString()=="API_KEY_INVALID");
                }
                catch(JsonException){}
            }
            if(credentials)
            {
                job.ModelCalls--;
                Disk.Write(ledger,JsonSerializer.Serialize(usage with {Minutes=usage.Minutes-minutes,Dollars=usage.Dollars-estimate}));
                throw new RecordingIssue("请检查 Gemini 密钥和 API 限制",credential:"Gemini");
            }
            // Keep the HTTP status in the message so a failed recording says what Gemini actually answered.
            throw new RecordingIssue(status switch {400=>"请核对 Gemini 地区、项目结算或请求配置（HTTP 400）",401 or 403=>"请检查 Gemini 密钥和 API 限制",404=>"Gemini 模型暂时不可用（HTTP 404）",_=>$"Gemini 请求未获处理（HTTP {status}）"});
        }
        var reply=JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(cancel));
        if(reply.TryGetProperty("usageMetadata",out var meta))
        {
            int Count(string name)=>meta.TryGetProperty(name,out var n)?n.GetInt32():0;
            int prompt=Count("promptTokenCount"), audio=prompt;
            if(meta.TryGetProperty("promptTokensDetails",out var details))
                audio=details.EnumerateArray().Where(x=>x.GetProperty("modality").GetString()=="AUDIO").Sum(x=>x.GetProperty("tokenCount").GetInt32());
            decimal actual=(audio*0.50m+(prompt-audio)*0.25m+(Count("candidatesTokenCount")+Count("thoughtsTokenCount"))*1.50m)/1000000m;
            Disk.Write(ledger,JsonSerializer.Serialize(usage with {Dollars=usage.Dollars-estimate+actual}));
        }
        if(reply.TryGetProperty("promptFeedback",out var feedback) && feedback.TryGetProperty("blockReason",out _))
            throw new RecordingIssue("原音已存 · AI 拦截",blocked:true);
        if(!reply.TryGetProperty("candidates",out var candidates) || candidates.GetArrayLength()==0)
            throw new RecordingIssue("原音已存 · AI 没有返回结果");
        var first=candidates[0];
        var reason=first.GetProperty("finishReason").GetString();
        if(reason!="STOP") throw new RecordingIssue(reason=="MAX_TOKENS"?"AI 输出达到长度限制":"原音已存 · AI 未生成文字",blocked:reason!="MAX_TOKENS");
        var raw=string.Concat(first.GetProperty("content").GetProperty("parts").EnumerateArray()
            .Where(p=>!p.TryGetProperty("thought",out var thought)||!thought.GetBoolean()).Select(p=>p.GetProperty("text").GetString()));
        var result=JsonSerializer.Deserialize<SegmentResult>(raw);
        if(result==null || string.IsNullOrWhiteSpace(result.transcript) || string.IsNullOrWhiteSpace(result.analysis))
            throw new RecordingIssue("原音已存 · 转写或整理为空");
        Disk.Write(path,JsonSerializer.Serialize(result));
        job.Progress();job.Save(dir);
        return result;
    }
}

internal sealed class RecordingQuota(DateTimeOffset reset) : Exception
{
    internal DateTimeOffset Reset {get;}=reset;
}
