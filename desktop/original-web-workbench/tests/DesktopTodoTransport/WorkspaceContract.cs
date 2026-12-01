using System.Net;
using System.Text;
using System.Text.Json;
using Haoduoyu.OriginalUi;

internal static class WorkspaceContract
{
    private static readonly string Scope=new('c',64);
    private sealed class Handler : HttpMessageHandler
    {
        internal int Writes;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation)
        {
            var path=request.RequestUri!.AbsolutePath;
            object data;
            if(path.EndsWith("/auth/me",StringComparison.Ordinal))data=new {id="public-business",username="synthetic",publicBusiness=true};
            else if(path.EndsWith("/workbench-snapshot/scope",StringComparison.Ordinal))data=new {
                scope_id=Scope,scope_only=true,complete=true,projection="current",generated_at="2026-12-01T00:00:00Z",write_scope_guard="desktop-todo-expected-scope-v1"};
            else {
                Assert(request.Method==HttpMethod.Post && request.Headers.GetValues("X-Public-Business").Single()=="1");
                using var doc=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellation));
                Assert(path=="/api/v1/desktop-sync/v1/todos" && request.Headers.GetValues("X-Expected-Workspace-Scope").Single()==Scope);
                Writes++;data=new {id="synthetic"};
            }
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new {data}),Encoding.UTF8,"application/json")};
        }
    }
    private static void Assert(bool value){if(!value)throw new InvalidOperationException("Foreground transport contract differs");}
    internal static async Task RunAsync(){
        using var handler=new Handler();using var transport=new ReadOnlySyncTransport(handler);var token=CancellationToken.None;
        var body=JsonSerializer.SerializeToElement(new {operation_id=Scope,metrics=new {reads=0}});
        Assert(ReadOnlySyncTransport.WorkspaceRoute("GET","/daily-metrics?from=2026-12-01&to=2026-12-01"));
        Assert(ReadOnlySyncTransport.WorkspaceRoute("GET","/review/ai?account=V%E5%AD%97"));
        Assert(!ReadOnlySyncTransport.WorkspaceRoute("PUT","/review/ai/settings"));
        Assert(!ReadOnlySyncTransport.WorkspaceRoute("GET","/review/ai?account=other"));
        Assert(ReadOnlySyncTransport.WorkspaceRoute("GET","/daily-scores?date=2026-12-01"));
        Assert(ReadOnlySyncTransport.WorkspaceRoute("GET","/daily-scores?month=2026-12"));
        Assert(ReadOnlySyncTransport.WorkspaceRoute("PUT","/daily-scores/2026-12-01"));
        Assert(!ReadOnlySyncTransport.WorkspaceRoute("PUT","/daily-scores?month=2026-12"));
        Assert(!ReadOnlySyncTransport.WorkspaceRoute("GET","/daily-scores?date=2026-12-01&owner=other"));
        try{await transport.WorkspaceAsync(Scope,"POST","/daily-metrics",body,token);throw new Exception("Read-only metrics accepted a write");}
        catch(WebsiteReadException e) when(e.Message=="ROUTE_DENIED"){}
        await transport.WorkspaceAsync(Scope,"POST","/todos",JsonSerializer.SerializeToElement(new {id=Guid.NewGuid().ToString(),text="合成",date="2026-12-01"}),token);
        foreach(var path in new[]{"/daily-metrics?other=1","/admin","/work-reminders?date=2026-12-01&x=1"})
            Assert(!ReadOnlySyncTransport.WorkspaceRoute("POST",path));
        try{await transport.WorkspaceAsync("different","POST","/todos",body,token);throw new Exception("Scope mismatch accepted");}
        catch(WebsiteReadException e) when(e.Status==412){}
        Assert(handler.Writes==1);
        Console.WriteLine("PASS foreground scope, dated creation and read-only daily metrics");
    }
}
