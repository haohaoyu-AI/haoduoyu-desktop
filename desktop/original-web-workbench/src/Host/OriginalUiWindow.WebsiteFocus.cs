#if DESKTOP_NATIVE_STICKY_CANDIDATE && DESKTOP_PRODUCTION
using System.Text.Json;
using Haoduoyu.NativeSticky;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private sealed record LocalFocusRecord(Guid Id,DateTimeOffset StartedAt,string? Label,string? TodoId,string? TodoText,
        DateTimeOffset? EndedAt=null,int FocusedSeconds=0);
    private sealed record LocalFocusState(FocusSession Timer,LocalFocusRecord? Recording,List<LocalFocusRecord> Pending);
    private LocalFocusRecord? localFocusRecord;
    private List<LocalFocusRecord> pendingFocus=[];
    private readonly SemaphoreSlim websiteFocusGate=new(1);
    private JsonElement websiteFocusSession;
    private DateTimeOffset nextFocusRead,focusReadAt,focusServerTime;
    private int websiteTodaySeconds;
    private bool websiteFocusKnown;
    private string websiteDay="";
    private bool HasWebsiteFocus=>websiteFocusSession.ValueKind==JsonValueKind.Object;

    private async Task ReadWebsiteFocus()
    {
        var data=await WebsiteCallAsync("focusCurrent",null);
        var today=data.GetProperty("today");
        websiteTodaySeconds=today.GetProperty("total_seconds").GetInt32();
        websiteDay=today.GetProperty("date").GetString()!;
        focusServerTime=data.GetProperty("server_time").GetDateTimeOffset();
        focusReadAt=FocusClock.GetUtcNow();
        websiteFocusSession=data.GetProperty("session").Clone();
        websiteFocusKnown=true;
    }

    private async Task PollWebsiteFocus()
    {
        if(!LiveWebsite || !websiteReady || !await websiteFocusGate.WaitAsync(0))return;
        try {
            await ReadWebsiteFocus();
            foreach(var record in pendingFocus.ToArray()){
                var saved=await WebsiteCallAsync("focusRecord",new {id=record.Id,startedAt=record.StartedAt,endedAt=record.EndedAt,
                    focusedSeconds=record.FocusedSeconds,label=record.Label,todoId=record.TodoId,todoText=record.TodoText});
                if(saved.GetProperty("id").GetGuid()!=record.Id)break;
                pendingFocus.Remove(record);SaveFocus();
            }
            if(!focus.Active && HasWebsiteFocus && websiteFocusSession.GetProperty("status").GetString()=="running" &&
                websiteFocusSession.GetProperty("planned_seconds") is {ValueKind:JsonValueKind.Number} planned){
                int excess=websiteFocusSession.GetProperty("focused_seconds").GetInt32()-planned.GetInt32();
                if(excess>=0){
                    await WebsiteCallAsync("focusFinish",new {id=websiteFocusSession.GetProperty("id"),
                        version=websiteFocusSession.GetProperty("version"),endAt=focusServerTime.AddSeconds(-excess)});
                    focusFinished=true;NotifyFocusEnded(planned.GetInt32()/60);
                    await ReadWebsiteFocus();
                }
            }
        } catch(Exception){websiteFocusKnown=false;}
        finally {websiteFocusGate.Release();}
        if(stickyWindow?.Content is GlassTodoView view)PaintFocus(view,FocusClock.GetUtcNow());
    }

    private void PaintFocus(GlassTodoView view,DateTimeOffset now)
    {
        if(focus.Active || !websiteFocusKnown && !HasWebsiteFocus){
            view.DisplayFocus(Snapshot(now),now,focusFinished);return;
        }
        var session=focus with {Remaining=TimeSpan.Zero,Started=null,Banked=TimeSpan.Zero};
        bool running=false;
        if(HasWebsiteFocus){
            running=websiteFocusSession.GetProperty("status").GetString()=="running";
            int planned=websiteFocusSession.GetProperty("planned_seconds").ValueKind==JsonValueKind.Number?
                websiteFocusSession.GetProperty("planned_seconds").GetInt32():86400;
            var left=Math.Max(1,planned-websiteFocusSession.GetProperty("focused_seconds").GetInt32());
            session=session with {Length=Math.Max(1,planned/60),Remaining=TimeSpan.FromSeconds(left),Started=running?focusReadAt:null};
        }
        view.DisplayFocus(session,now,focusFinished && !HasWebsiteFocus);
        var seconds=websiteDay==now.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd")?websiteTodaySeconds:0;
        if(running)seconds+=(int)Math.Max(0,(now-focusReadAt).TotalSeconds);
        view.ShowWebsiteFocusTotal(seconds,websiteFocusKnown);
    }

    private async Task FocusAction(string action,GlassTodoView view,NativeTodo? row=null)
    {
        var expected=websiteFocusSession;
        if(!await websiteFocusGate.WaitAsync(TimeSpan.FromSeconds(8)))return;
        try {
            if(LiveWebsite && websiteReady && !focus.Active){
                try {await ReadWebsiteFocus();}catch(Exception){websiteFocusKnown=false;}
            }
            if(!focus.Active && (websiteFocusKnown || HasWebsiteFocus)){
                if(action is "start" or "again"){
                    if(HasWebsiteFocus)return;
                    await WebsiteCallAsync("focusStart",new {id=Guid.NewGuid(),plannedMinutes=action=="again"?5:focus.Minutes,
                        label=view.Model.SelectedTag=="全部"?null:view.Model.SelectedTag,todoId=row?.Id,todoText=row?.Text});
                    focusFinished=false;
                } else {
                    if(!HasWebsiteFocus || expected.ValueKind!=JsonValueKind.Object ||
                        expected.GetProperty("id").GetString()!=websiteFocusSession.GetProperty("id").GetString() ||
                        expected.GetProperty("version").GetInt64()!=websiteFocusSession.GetProperty("version").GetInt64())return;
                    string method=action=="end"?"focusFinish":websiteFocusSession.GetProperty("status").GetString()=="running"?"focusPause":"focusResume";
                    await WebsiteCallAsync(method,new {id=expected.GetProperty("id"),version=expected.GetProperty("version")});
                }
                await ReadWebsiteFocus();
            } else {
                if(!focus.Active && action is ("start" or "again") && LiveWebsite)
                    localFocusRecord=new(Guid.NewGuid(),FocusClock.GetUtcNow(),view.Model.SelectedTag=="全部"?null:view.Model.SelectedTag,row?.Id,row?.Text);
                ChangeFocus((state,now)=>action switch {
                    "start"=>state.Start(now),"again"=>state.Again(now),"end"=>state.End(now),
                    _=>state.Started.HasValue?state.Pause(now):state.Resume(now)});
            }
        } catch(Exception){SetWebsiteSyncStatus("专注操作等待网站确认，请核对当前状态。");}
        finally {websiteFocusGate.Release();nextFocusRead=default;RefreshFocus();}
    }

    private void QueueFinishedFocus(FocusSession before,DateTimeOffset now)
    {
        if(localFocusRecord is not {} record || !before.Active || focus.Active)return;
        var elapsed=TimeSpan.FromMinutes(before.Planned)-before.Left(now);
        var end=before.Started is {} start && before.Expired(now)?start+before.Remaining:now;
        if(elapsed.TotalSeconds>=1)pendingFocus.Add(record with {EndedAt=end,FocusedSeconds=(int)elapsed.TotalSeconds});
        localFocusRecord=null;
    }
}
#endif
