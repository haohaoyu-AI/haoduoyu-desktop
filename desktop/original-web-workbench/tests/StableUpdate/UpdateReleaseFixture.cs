using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

internal sealed class UpdateReleaseFixture(string msi,string current,string next):HttpMessageHandler{
    internal bool Newer {get;set;}
    internal bool RejectDigest {get;set;}
    internal int Downloads;
    /// <summary>When set, the release lookup waits so a test can photograph 「正在检查」.</summary>
    internal TaskCompletionSource<bool>? HoldApi {get;set;}
    /// <summary>When set, the installer body pauses after 30% so a test can photograph download progress.</summary>
    internal TaskCompletionSource<bool>? StallDownload {get;set;}
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel){
        if(HoldApi is {} hold && request.RequestUri!.Host=="api.github.com")await hold.Task.WaitAsync(cancel);
        var version=Newer?next:current;
        var name="Haoduoyu.Desktop-"+version+"-win-x64.msi";
        if(request.RequestUri!.Host=="api.github.com"){
            using var file=File.OpenRead(msi);
            var digest="sha256:"+(RejectDigest?new string('0',64):Convert.ToHexString(SHA256.HashData(file)));
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{
                draft=false,prerelease=false,tag_name="v"+version,assets=new[]{new{name,digest}}
            }))};
        }
        if(request.RequestUri.AbsoluteUri!="https://github.com/haohaoyu-AI/haoduoyu-desktop/releases/download/v"+version+"/"+name)
            throw new InvalidDataException("Unexpected update URL");
        Downloads++;
        Stream body=File.OpenRead(msi);
        if(StallDownload is {} stall)body=new StallStream(body,stall);
        return new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(body)};
    }
    private sealed class StallStream(Stream inner,TaskCompletionSource<bool> stall):Stream{
        private long read;
        private bool released;
        private long StallAt=>Math.Max(1,(long)(inner.Length*0.30));
        public override bool CanRead=>true;
        public override bool CanSeek=>true;
        public override bool CanWrite=>false;
        public override long Length=>inner.Length;
        public override long Position{get=>inner.Position;set=>inner.Position=value;}
        public override void Flush()=>inner.Flush();
        public override long Seek(long offset,SeekOrigin origin)=>inner.Seek(offset,origin);
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancel){
            if(!released && read>=StallAt){await stall.Task.WaitAsync(cancel);released=true;}
            int n=await inner.ReadAsync(buffer,cancel);
            read+=n;
            return n;
        }
        protected override void Dispose(bool disposing){if(disposing)inner.Dispose();base.Dispose(disposing);}
    }
}
