using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

// Ten seconds of synthetic stereo PCM. One 512 KiB response spans ~2.97 s.
// Use a real RIFF header so WebView2 must derive the duration from the media.
internal sealed class HistoryFixture
{
    private const int Block=512*1024;
    internal readonly byte[] Audio;
    internal readonly ConcurrentQueue<long> Starts=new();
    internal TaskCompletionSource? Hold;
    internal bool Fail;
    internal const string Detail="55555555-3333-4333-8333-000000000002";
    internal const string Title="春季植物的叶片观察20180304";
    internal const string Original="合成音轨 · 植物观察";
    internal static readonly string Transcript=string.Concat(Enumerable.Repeat("观察记录，叶片逐渐舒展。\n",5000))+"合成转写末行";
    internal int DetailReads;
    internal bool Legacy;
    internal bool FailDetail;

    internal HistoryFixture()
    {
        const int rate=44100, frames=rate*10;
        using var file=new MemoryStream();
        using var writer=new BinaryWriter(file);
        writer.Write("RIFF"u8);writer.Write(36+frames*4);writer.Write("WAVEfmt "u8);
        writer.Write(16);writer.Write((short)1);writer.Write((short)2);writer.Write(rate);
        writer.Write(rate*4);writer.Write((short)4);writer.Write((short)16);
        writer.Write("data"u8);writer.Write(frames*4);
        for(int i=0;i<frames;i++){
            short sample=(short)(800*Math.Sin(2*Math.PI*440*i/rate));
            writer.Write(sample);writer.Write(sample);
        }
        Audio=file.ToArray();
    }

    internal async Task<HttpResponseMessage> Part(HttpRequestMessage request,CancellationToken cancel)
    {
        var range=request.Headers.Range!.Ranges.Single();
        long start=range.From??Math.Max(0,Audio.Length-range.To!.Value);
        long end=Math.Min(start+Block-1,Audio.Length-1);
        if(range.From.HasValue && range.To.HasValue)end=Math.Min(end,range.To.Value);
        Starts.Enqueue(start);
        if(start>0 && Hold is {} wait)await wait.Task.WaitAsync(cancel);
        if(Fail && start>0)return new(HttpStatusCode.ServiceUnavailable);
        var content=new ByteArrayContent(Audio,(int)start,(int)(end-start+1));
        content.Headers.ContentType=new MediaTypeHeaderValue("audio/wav");
        content.Headers.ContentRange=new ContentRangeHeaderValue(start,end,Audio.Length);
        return new(HttpStatusCode.PartialContent){Content=content};
    }
}
