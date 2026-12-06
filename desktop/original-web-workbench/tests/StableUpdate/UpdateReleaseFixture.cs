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
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel){
        var version=Newer?next:current;
        var name="Haoduoyu.Desktop-"+version+"-win-x64.msi";
        if(request.RequestUri!.Host=="api.github.com"){
            using var file=File.OpenRead(msi);
            var digest="sha256:"+(RejectDigest?new string('0',64):Convert.ToHexString(SHA256.HashData(file)));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{
                draft=false,prerelease=false,tag_name="v"+version,assets=new[]{new{name,digest}}
            }))});
        }
        if(request.RequestUri.AbsoluteUri!="https://github.com/haohaoyu-AI/haoduoyu-desktop/releases/download/v"+version+"/"+name)
            throw new InvalidDataException("Unexpected update URL");
        Downloads++;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(File.OpenRead(msi))});
    }
}
