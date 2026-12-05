#if DESKTOP_NATIVE_STICKY_CANDIDATE && DESKTOP_PRODUCTION
using System.Text.Json;
using Haoduoyu.NativeSticky;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private sealed record LocalFocusRecord(Guid Id,DateTimeOffset StartedAt,string? Label,string? TodoId,string? TodoText,
        DateTimeOffset? EndedAt=null,int FocusedSeconds=0,DateTimeOffset RetryAt=default);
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
        var data=await WebsiteCallAsync("focusCurrent",null);
        var today=data.GetProperty("today");
        websiteTodaySeconds=today.GetProperty("total_seconds").GetInt32();
        websiteDay=today.GetProperty("date").GetString()!;
        focusReadAt=FocusClock.GetUtcNow();
        websiteFocusSession=data.GetProperty("session").Clone();
        websiteFocusKnown=true;
    }

    private async Task PollWebsiteFocus()
    {
        if(!LiveWebsite || !websiteReady || !await websiteFocusGate.WaitAsync(0))return;
        try {
            await ReadWebsiteFocus();
            bool uploaded=false;
            foreach(var record in pendingFocus.ToArray()){
                if(record.RetryAt>DateTimeOffset.UtcNow)continue;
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
        finally {websiteFocusGate.Release();}
        if(stickyWindow?.Content is GlassTodoView view)PaintFocus(view,FocusClock.GetUtcNow());
    }

    private void PaintFocus(GlassTodoView view,DateTimeOffset now)
    {
        var local=Snapshot(now);
        if(focusReadAt==default){
            view.DisplayFocus(local,now,focusFinished);return;
        }
        var beijing=now.ToOffset(TimeSpan.FromHours(8));
        var midnight=new DateTimeOffset(beijing.Date,beijing.Offset);
        int SinceMidnight(DateTimeOffset end,int amount)=>
            Math.Clamp((int)Math.Max(0,(end-midnight).TotalSeconds),0,amount);
        int total=websiteDay==beijing.ToString("yyyy-MM-dd")?websiteTodaySeconds:0;
        foreach(var pending in pendingFocus)
            if(pending.EndedAt is {} end)total+=SinceMidnight(end,pending.FocusedSeconds);
        bool running=HasWebsiteFocus && websiteFocusSession.GetProperty("status").GetString()=="running";
        var elapsed=running?(int)Math.Clamp((now-focusReadAt).TotalSeconds,0,86400):0;
        if(running)total+=SinceMidnight(now,elapsed);
        if(local.Active){
            view.DisplayFocus(local,now,focusFinished);
            if(localFocusRecord!=null)total+=SinceMidnight(now,(int)(TimeSpan.FromMinutes(local.Planned)-local.Left(now)).TotalSeconds);
            view.ShowWebsiteFocusTotal(total,websiteFocusKnown);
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
        view.DisplayFocus(session,now,focusFinished && !HasWebsiteFocus,unplanned?focused+elapsed:null);
        view.ShowWebsiteFocusTotal(total,websiteFocusKnown);
    }

    private async Task FocusAction(string action,GlassTodoView view,NativeTodo? row=null)
    {
        var label=row!=null && row.Original.TryGetProperty("tag",out var tag) && tag.ValueKind==JsonValueKind.String?
            tag.GetString():view.Model.SelectedTag=="全部"?null:view.Model.SelectedTag;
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
                        label,todoId=row?.Id,todoText=row?.Text});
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
                    localFocusRecord=new(Guid.NewGuid(),FocusClock.GetUtcNow(),label,row?.Id,row?.Text);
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
        if(elapsed.TotalSeconds>=1){
            int seconds=(int)elapsed.TotalSeconds;
            if(end<record.StartedAt.AddSeconds(seconds))end=record.StartedAt.AddSeconds(seconds);
            pendingFocus.Add(record with {EndedAt=end,FocusedSeconds=seconds});
        }
        localFocusRecord=null;
    }
}
#endif
