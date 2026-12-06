using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

// Loaded against the installed 3.6 MSI, before the 3.7 upgrade. No production transport.
internal static class WebsiteLegacySeed
{
    internal static int Run(Application app, AssetCatalog assets,string evidence)
    {
        var profile=FileSystemTrust.PrepareProfile(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!,"live-website-profile"));
        var window=new OriginalUiWindow(assets,profile);
        var code=1;
        window.Loaded+=async (_,_)=>{
            try {
                await window.Ready.WaitAsync(TimeSpan.FromSeconds(40));
                if(new Uri(window.Core.Source).Host!="haoduoyu.original-ui.invalid")throw new IOException("Wrong legacy origin");
                var expression="""
                    (async()=>{
                      for(let n=0;n<100;n++){
                        if((await indexedDB.databases()).some(row=>row.name==='haoduoyu-standalone-local-v1'))break;
                        await new Promise(resolve=>setTimeout(resolve,100));
                      }
                      const db=await new Promise((resolve,reject)=>{
                        const req=indexedDB.open('haoduoyu-standalone-local-v1');
                        req.onsuccess=()=>resolve(req.result);req.onerror=()=>reject(req.error);
                      });
                      const tx=db.transaction(['entities','meta','outbox','conflicts'],'readwrite');
                      const scope='local:v1:00000000-0000-4000-8000-000000000001';
                      const id='dada0000-0000-4000-8000-000000000001';
                      tx.objectStore('entities').put({key:JSON.stringify([scope,'note_entry',id]),kind:'note_entry',scope,id,
                        value:{id,version:1,date:'2026-12-02',category:'life',text:'synthetic-old-note',labels:['生活'],deleted_at:null}});
                      const second='dada0000-0000-4000-8000-000000000002';
                      tx.objectStore('entities').put({key:JSON.stringify([scope,'note_entry',second]),kind:'note_entry',scope,id:second,
                        value:{id:second,version:1,date:'2026-12-03',category:'life',text:'合成挂件记录',labels:['生活'],deleted_at:null}});
                      tx.objectStore('meta').put({key:JSON.stringify([scope,'widget-note-review-index']),notes:[{id,date:'2026-12-02'},{id:second,date:'2026-12-03'}]});
                      tx.objectStore('outbox').put({key:'synthetic-uncertain',status:'sending',attempted:true});
                      tx.objectStore('conflicts').put({key:'synthetic-conflict',local:'preserve local',remote:'preserve website'});
                      await new Promise((resolve,reject)=>{tx.oncomplete=resolve;tx.onerror=()=>reject(tx.error)});
                      localStorage.setItem('haoduoyu:todo-note:synthetic','synthetic-editor-text');
                      db.close();return true;
                    })()
                    """;
                var raw=await window.Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",JsonSerializer.Serialize(new {expression,awaitPromise=true,returnByValue=true}));
                using var doc=JsonDocument.Parse(raw);
                if(!doc.RootElement.GetProperty("result").GetProperty("value").GetBoolean())throw new IOException("Seed failed");
                File.WriteAllText(Path.Combine(evidence,"before-36.txt"),"3.6 已写入合成旧日碎碎念、未确认队列、冲突双方及编辑草稿。");
                code=0;
            }catch(Exception ex){Console.Error.WriteLine(ex);}
            typeof(OriginalUiWindow).GetField("closeAuthorized",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(window,true);
            window.Close();app.Shutdown(code);
        };
        window.Show();app.Run();return code;
    }
}
