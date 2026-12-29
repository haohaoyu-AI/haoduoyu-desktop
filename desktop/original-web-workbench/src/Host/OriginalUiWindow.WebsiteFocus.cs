#if DESKTOP_NATIVE_STICKY_CANDIDATE && DESKTOP_PRODUCTION
using System.Text.Json;
using Haoduoyu.NativeSticky;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private sealed record LocalFocusRecord(Guid Id,DateTimeOffset StartedAt,string? Label,string? TodoId,string? TodoText,
        DateTimeOffset? EndedAt=null,int FocusedSeconds=0,DateTimeOffset RetryAt=default,string? Scope=null);
    private sealed record FocusUploadLog(Guid Id,DateTimeOffset At,string Code);
    private sealed record LocalFocusState(FocusSession Timer,LocalFocusRecord? Recording,List<LocalFocusRecord> Pending,
        List<FocusUploadLog>? Skipped=null);
    private LocalFocusRecord? localFocusRecord;
    private List<LocalFocusRecord> pendingFocus=[];
    private List<FocusUploadLog> skippedFocus=[];
    private readonly SemaphoreSlim websiteFocusGate=new(1);
    private JsonElement websiteFocusSession;
    private DateTimeOffset nextFocusRead,focusReadAt;
    private int websiteTodaySeconds;
    private bool websiteFocusKnown;
    private string websiteDay="";
    private bool HasWebsiteFocus=>websiteFocusSession.ValueKind==JsonValueKind.Object;

    private async Task ReadWebsiteFocus()
    {
        // The browser may serve a cached response, or keep a request pending during network loss.
        // An offline start must not depend on either response.
        var generation=websiteGeneration;
        if(await Core.ExecuteScriptAsync("navigator.onLine")=="false" || generation!=websiteGeneration)
            throw new InvalidOperationException("当前离线");
        var data=await WebsiteCallAsync("focusCurrent",null);
        var today=data.GetProperty("today");
        websiteTodaySeconds=today.GetProperty("total_seconds").GetInt32();
        websiteDay=today.GetProperty("date").GetString()!;
        focusReadAt=FocusClock.GetUtcNow();
        websiteFocusSession=data.GetProperty("session").Clone();
        websiteFocusKnown=true;
    }

    private bool focusRefreshScheduled;
    private async void ScheduleFocusRefresh()
    {
        if(focusRefreshScheduled)return;
        focusRefreshScheduled=true;
        var generation=websiteGeneration;
        await Task.Delay(750);
        focusRefreshScheduled=false;
        if(generation!=websiteGeneration || surfaceClosed || loginPage)return;
        var now=FocusClock.GetUtcNow();
        if(now-focusReadAt<TimeSpan.FromMilliseconds(750))return;
        nextFocusRead=now.AddSeconds(10);
        await PollWebsiteFocus();
    }

    private async Task PollWebsiteFocus()
    {
        if(!LiveWebsite || !websiteReady || !nativeQueuesReady || !await websiteFocusGate.WaitAsync(0))return;
        try {
            await ReadWebsiteFocus();
            bool uploaded=false;
            foreach(var record in pendingFocus.ToArray()){
                if(!nativeQueuesReady)return;
                if(!Owns(record.Scope) || record.RetryAt>DateTimeOffset.UtcNow)continue;
                try {
                    var saved=await WebsiteCallAsync("focusRecord",new {id=record.Id,startedAt=record.StartedAt,endedAt=record.EndedAt,
                        focusedSeconds=record.FocusedSeconds,label=record.Label,todoId=record.TodoId,todoText=record.TodoText});
                    if(saved.GetProperty("id").GetGuid()!=record.Id)continue;
                    pendingFocus.Remove(record);SaveFocus();uploaded=true;
                }catch(WebsiteRequestException error) when(error.Status==409 && error.Code=="FOCUS_OVERLAP"){
                    pendingFocus.Remove(record);
                    skippedFocus.Add(new(record.Id,DateTimeOffset.UtcNow,"FOCUS_OVERLAP"));
                    SaveFocus();
                }catch(Exception){
                    int index=pendingFocus.IndexOf(record);
                    if(index>=0){pendingFocus[index]=record with {RetryAt=DateTimeOffset.UtcNow.AddMinutes(5)};SaveFocus();}
                }
            }
            if(uploaded)await ReadWebsiteFocus();
            if(!focus.Active && HasWebsiteFocus && websiteFocusSession.GetProperty("status").GetString()=="running" &&
                websiteFocusSession.GetProperty("planned_seconds") is {ValueKind:JsonValueKind.Number} planned){
                if(websiteFocusSession.GetProperty("focused_seconds").GetInt32()>=planned.GetInt32()){
                    await WebsiteCallAsync("focusFinish",new {id=websiteFocusSession.GetProperty("id"),
                        version=websiteFocusSession.GetProperty("version")});
                    focusFinished=true;NotifyFocusEnded(planned.GetInt32()/60);
                    await ReadWebsiteFocus();
                }
            }
        } catch(Exception){websiteFocusKnown=false;}
        finally {
            websiteFocusGate.Release();
            var seconds=Policy.FocusPolling.Seconds(websiteFocusKnown,focus.Active,HasWebsiteFocus,
                pendingFocus.Count!=0,stickyWindow?.IsVisible==true);
            nextFocusRead=FocusClock.GetUtcNow().AddSeconds(seconds);
        }
        if(stickyWindow?.Content is GlassTodoView view)PaintFocus(view,FocusClock.GetUtcNow());
    }

    private void PaintFocus(GlassTodoView view,DateTimeOffset now)
    {
        var local=Snapshot(now);
        if(focusReadAt==default){
            view.DisplayFocus(local,now,focusFinished);
            if(local.Active)view.ShowLocalFocus();
            return;
        }
        var beijing=now.ToOffset(TimeSpan.FromHours(8));
        var midnight=new DateTimeOffset(beijing.Date,beijing.Offset);
        int SinceMidnight(DateTimeOffset end,int amount)=>
            Math.Clamp((int)Math.Max(0,(end-midnight).TotalSeconds),0,amount);
        int total=websiteDay==beijing.ToString("yyyy-MM-dd")?websiteTodaySeconds:0;
        foreach(var pending in pendingFocus)
            if(Owns(pending.Scope) && pending.EndedAt is {} end)total+=SinceMidnight(end,pending.FocusedSeconds);
        bool running=HasWebsiteFocus && websiteFocusSession.GetProperty("status").GetString()=="running";
        var elapsed=running?(int)Math.Clamp((now-focusReadAt).TotalSeconds,0,86400):0;
        if(running)total+=SinceMidnight(now,elapsed);
        if(local.Active){
            view.DisplayFocus(local,now,focusFinished);
            if(localFocusRecord!=null)total+=SinceMidnight(now,(int)(TimeSpan.FromMinutes(local.Planned)-local.Left(now)).TotalSeconds);
            view.ShowLocalFocus();
            return;
        }
        var session=focus with {Remaining=TimeSpan.Zero,Started=null,Banked=TimeSpan.Zero};
        var unplanned=false;
        int focused=0;
        if(HasWebsiteFocus){
            unplanned=websiteFocusSession.GetProperty("planned_seconds").ValueKind!=JsonValueKind.Number;
            int planned=unplanned?86400:websiteFocusSession.GetProperty("planned_seconds").GetInt32();
            focused=websiteFocusSession.GetProperty("focused_seconds").GetInt32();
            var left=Math.Max(1,planned-focused);
            session=session with {Length=Math.Max(1,planned/60),Remaining=TimeSpan.FromSeconds(left),Started=running?focusReadAt:null};
        }
        view.DisplayFocus(session,now,focusFinished && !HasWebsiteFocus,unplanned?Math.Min(86400,focused+elapsed):null);
        view.ShowWebsiteFocusTotal(total,websiteFocusKnown);
    }

    private async Task FocusAction(string action,GlassTodoView view,NativeTodo? row=null)
    {

        var generation=websiteGeneration;
        var expected=websiteFocusSession;
        if(!await websiteFocusGate.WaitAsync(TimeSpan.FromSeconds(8)))return;
        try {
            if(generation!=websiteGeneration || loginPage)return;
            if(LiveWebsite && websiteReady && !focus.Active){
                try {await ReadWebsiteFocus();}catch(Exception){websiteFocusKnown=false;}
            }
            if(generation!=websiteGeneration || loginPage)return;
            if(!focus.Active && !websiteFocusKnown && HasWebsiteFocus){
                view.Feedback("离线中，联网后可继续操作共享专注",true);
                return;
            }
            if(!focus.Active && websiteFocusKnown){
                if(action is "start" or "again"){
                    if(HasWebsiteFocus)return;
                    await WebsiteCallAsync("focusStart",new {id=Guid.NewGuid(),plannedMinutes=action=="again"?5:focus.Unlimited?(int?)null:focus.Minutes,
                        todoId=row?.Id,todoText=row?.Text});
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
                    localFocusRecord=new(Guid.NewGuid(),FocusClock.GetUtcNow(),null,row?.Id,row?.Text,Scope:nativeScope);
                ChangeFocus((state,now)=>action switch {
                    "start"=>state.Start(now),"again"=>state.Again(now),"end"=>state.End(now),
                    _=>state.Started.HasValue?state.Pause(now):state.Resume(now)});
            }
        } catch(Exception){websiteFocusKnown=false;SetWebsiteSyncStatus("专注操作等待网站确认，请核对当前状态。");}
        finally {websiteFocusGate.Release();nextFocusRead=FocusClock.GetUtcNow().AddSeconds(websiteFocusKnown?10:3);RefreshFocus();}
    }

    private void QueueFinishedFocus(FocusSession before,DateTimeOffset now)
    {
        if(localFocusRecord is not {} record || !before.Active || focus.Active)return;
        var elapsed=TimeSpan.FromMinutes(before.Planned)-before.Left(now);
        var end=before.Started is {} start && before.Expired(now)?start+before.Remaining:now;
        if(elapsed.TotalSeconds>=1){
            int seconds=(int)elapsed.TotalSeconds;
            if(end<record.StartedAt.AddSeconds(seconds))end=record.StartedAt.AddSeconds(seconds);
            pendingFocus.Add(record with {EndedAt=end,FocusedSeconds=seconds});
        }
        localFocusRecord=null;
    }
}
#endif
