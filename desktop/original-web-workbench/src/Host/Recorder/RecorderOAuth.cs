using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;

namespace Haoduoyu.OriginalUi.Recorder;

internal sealed record DriveGrant(string Client, string Secret, string Refresh);
internal static class RecorderOAuth
{
    // 不自己存 cookie：网站登录只从窗口借（SiteLoginHandler），网站退回公开模式后就不会再带着旧登录。
    private static readonly HttpClientHandler Handler=new(){AllowAutoRedirect=false,UseCookies=false};
    // 录音整理、录音库、AI 密钥都走这一个；网站打开登录以后借窗口里的登录。
    internal static readonly HttpClient Http=new(new SiteLoginHandler(Handler),false){Timeout=TimeSpan.FromMinutes(3)};
    // The Drive uploader applies a deadline based on the byte length of each request.
    internal static readonly HttpClient UploadHttp=new(Handler,false){Timeout=Timeout.InfiniteTimeSpan};
    private const string Scope="https://www.googleapis.com/auth/drive.file";
    private static string Base64Url(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
    internal static DriveGrant? Grant()
    {
        string raw=RecorderSecrets.Read("Drive");
        return raw.Length==0 ? null : JsonSerializer.Deserialize<DriveGrant>(raw);
    }
    internal static async Task Connect(string clientFile,CancellationToken cancel)
    {
        using var doc=JsonDocument.Parse(await File.ReadAllTextAsync(clientFile,cancel));
        var installed=doc.RootElement.GetProperty("installed");
        var id=installed.GetProperty("client_id").GetString()!;
        var secret=installed.GetProperty("client_secret").GetString()!;
        string state=Base64Url(RandomNumberGenerator.GetBytes(32));
        string verifier=Base64Url(RandomNumberGenerator.GetBytes(48));
        using var server=new TcpListener(IPAddress.Loopback,0);
        server.Start(2);
        var redirect=$"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/";
        var parameters=new Dictionary<string,string>{
            ["client_id"]=id,["response_type"]="code",["redirect_uri"]=redirect,["scope"]=Scope,
            ["access_type"]="offline",["prompt"]="consent select_account",["state"]=state,
            ["code_challenge_method"]="S256",["code_challenge"]=Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))};
        using var encoded=new FormUrlEncodedContent(parameters);
        Process.Start(new ProcessStartInfo("https://accounts.google.com/o/oauth2/v2/auth?"+await encoded.ReadAsStringAsync(cancel)){UseShellExecute=true});
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        using var socket=await server.AcceptTcpClientAsync(timeout.Token);
        using var stream=socket.GetStream();
        // Limit the unauthenticated loopback request before parsing.
        var buffer=new byte[8192];
        int used=0;
        while(used<buffer.Length && Array.IndexOf(buffer,(byte)10,0,used)<0)
        {
            int count=await stream.ReadAsync(buffer.AsMemory(used),timeout.Token);
            if(count==0) break;
            used+=count;
        }
        var request=Encoding.ASCII.GetString(buffer,0,used).Split('\n')[0].Trim().Split(' ');
        if(request.Length!=3 || request[0]!="GET" || !request[1].StartsWith("/?",StringComparison.Ordinal))
            throw new RecordingIssue("授权回调无效");
        var query=HttpUtility.ParseQueryString(request[1][2..]);
        if(query["state"]!=state || string.IsNullOrEmpty(query["code"])) throw new RecordingIssue("授权取消或校验失败");
        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nConnection: close\r\n\r\nReturn to the desktop app."u8.ToArray(),timeout.Token);
        var token=await Token(new(){["code"]=query["code"]!,["client_id"]=id,["client_secret"]=secret,
            ["redirect_uri"]=redirect,["code_verifier"]=verifier,["grant_type"]="authorization_code"},cancel);
        var grant=new DriveGrant(id,secret,token.GetProperty("refresh_token").GetString()!);
        RecorderSecrets.Write("Drive",JsonSerializer.Serialize(grant));
    }
    internal static async Task<string> Access(DriveGrant grant,CancellationToken cancel)
    {
        var token=await Token(new(){["client_id"]=grant.Client,["client_secret"]=grant.Secret,
            ["grant_type"]="refresh_token",["refresh_token"]=grant.Refresh},cancel);
        return token.GetProperty("access_token").GetString()!;
    }
    internal static async Task Disconnect(CancellationToken cancel)
    {
        if(Grant() is {} grant)
        {
            using var form=new FormUrlEncodedContent(new Dictionary<string,string>{["token"]=grant.Refresh});
            using var response=await Http.PostAsync("https://oauth2.googleapis.com/revoke",form,cancel);
            if(!response.IsSuccessStatusCode && response.StatusCode!=HttpStatusCode.BadRequest) throw new RecordingIssue("暂时无法撤销 Drive 授权");
        }
        RecorderSecrets.Delete("Drive");
    }
    private static async Task<JsonElement> Token(Dictionary<string,string> parameters,CancellationToken cancel)
    {
        using var form=new FormUrlEncodedContent(parameters);
        using var response=await Http.PostAsync("https://oauth2.googleapis.com/token",form,cancel);
        if(!response.IsSuccessStatusCode)
            throw new RecordingIssue("Drive 授权失效或暂不可用",(int)response.StatusCode>=500 || (int)response.StatusCode==429,credential:(int)response.StatusCode is 400 or 401 or 403?"Drive":"");
        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(cancel));
    }
}
