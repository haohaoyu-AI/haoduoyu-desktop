using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Haoduoyu.OriginalUi;

internal static class WebsiteMigrationEvidence
{
    internal static async Task Verify(OriginalUiWindow window,Func<string,Task<JsonElement>> evaluate)
    {
        var scope=(await evaluate("fetch('/api/v1/workbench-snapshot/scope').then(r=>r.json()).then(r=>r.data.scope_id)")).GetString();
        var id=Guid.Parse("babe0000-0000-4000-8000-000000000002");
        var date=DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd");
        var op=JsonSerializer.SerializeToElement(new {protocol="desktop-auto-todos-v1",scope,status="pending",attempted=false,
            operation=new {id,method="POST",path="/todos",operationId=id+":1",body=new {id,date,text="迁移待办 · 合成原文"}}});
        var method=typeof(OriginalUiWindow).GetMethod("TransferLegacyTodo",BindingFlags.Instance|BindingFlags.NonPublic)!;
        for(int n=0;n<2;n++) {
            var result=await (Task<string>)method.Invoke(window,new object?[]{op,null})!;
            if(result!="已交给网站页面。")throw new IOException("Migration did not confirm: "+result);
        }
        var day=await evaluate("haoduoyuDesktop.readTodos("+JsonSerializer.Serialize(date)+")");
        var rows=day.GetProperty("items").EnumerateArray().Where(row=>row.GetProperty("id").GetGuid()==id).ToArray();
        if(rows.Length!=1 || rows[0].GetProperty("text").GetString()!="迁移待办 · 合成原文")throw new IOException("Incorrect migrated text or count");
    }
}
