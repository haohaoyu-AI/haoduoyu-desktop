using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class WidgetEvidence
{
    private static Window? Widget => Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.GetType().Name=="GlassTodoWindow");
    private static async Task Wait(Func<bool> condition,string description)
    {
        for(int n=0;n<120;n++){if(condition())return;await Task.Delay(100);}
        throw new InvalidDataException("Widget did not reach "+description);
    }
    private static void Press(Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

    internal static async Task Run(Window main,Func<string,Task<JsonElement>> js,string directory)
    {
        const string toggle="chrome.webview.postMessage('haoduoyu-open-native-sticky')";
        await js(toggle);
        await Wait(()=>Widget!=null,"open");
        var window=Widget!;
        var view=(FrameworkElement)window.Content;
        T Find<T>(string name) where T:FrameworkElement => (T)view.FindName(name);
        var rows=Find<ItemsControl>("TodoRows");
        try { await Wait(()=>rows.Items.Count>0 && rows.IsEnabled,"loaded tasks"); }
        catch (InvalidDataException) {
            var model=view.DataContext;
            Console.Error.WriteLine($"Widget projection count={rows.Items.Count}, enabled={rows.IsEnabled}, date={model.GetType().GetProperty("Date")?.GetValue(model)}, status={model.GetType().GetProperty("Status")?.GetValue(model)}");
            var core=((Haoduoyu.OriginalUi.OriginalUiWindow)main).Core;
            using var tree=JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getFrameTree","{}"));
            var frameId=tree.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
            using var world=JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.createIsolatedWorld",
                JsonSerializer.Serialize(new{frameId,worldName="haoduoyu-native-todo-import"})));
            var contextId=world.RootElement.GetProperty("executionContextId").GetInt32();
            async Task Probe(string expression){
                var value=await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                    JsonSerializer.Serialize(new{contextId,expression,returnByValue=true}));
                Console.Error.WriteLine("Synthetic isolated bridge probe: "+value);
            }
            await Probe("({origin:location.origin,top:self===top,global:top===globalThis,controller:typeof haoduoyuDesktopImport})");
            await Probe("globalThis.haoduoyuDesktopImport.start('stickyTodo','ci-read',{method:'GET',path:'/todos?date=2026-11-10',body:null})");
            await Task.Delay(300);
            await Probe("globalThis.haoduoyuDesktopImport.poll('ci-read')");
            var bridge=main.GetType().GetMethod("GetDataBridge",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(main,null)!;
            var day=DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
            var payload=await (Task<JsonElement>)bridge.GetType().GetMethod("CallStickyTodoAsync",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(bridge,new object?[]{"/todos?date="+day,"GET",null})!;
            Console.Error.WriteLine("Synthetic bridge returned "+payload.GetProperty("items").GetArrayLength()+" rows");
            throw;
        }
        var path=Path.Combine(directory,"widget-frames");
        Directory.CreateDirectory(path);
        var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(140)};
        int frames=0;
        timer.Tick+=(_,_)=>{
            var paint=new RenderTargetBitmap(380,500,96,96,PixelFormats.Pbgra32);
            var visible=Widget?.Content as FrameworkElement;
            if(visible!=null && visible.ActualWidth>0)paint.Render(visible);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(paint));
            using var file=File.Create(Path.Combine(path,($"frame-{frames++:D4}.png")));
            encoder.Save(file);
        };
        timer.Start();
        try{
            window.Left=105;window.Top=90;window.Width=350;window.Height=430;
            Press(Find<Button>("Pin"));await Wait(()=>window.Topmost,"pinned");
            await Task.Delay(450);
            var appearance=Find<Button>("AppearanceMenu");
            Press(appearance);await Wait(()=>appearance.ContextMenu?.IsOpen==true,"appearance choices");
            var dark=appearance.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"深色"));
            ((IInvokeProvider)new MenuItemAutomationPeer(dark).GetPattern(PatternInterface.Invoke)).Invoke();
            await Wait(()=>Equals(window.GetType().GetProperty("Appearance")?.GetValue(window)?.ToString(),"Dark"),"dark theme");
            await Task.Delay(300);
            var initial=rows.Items.Count;
            var draft=Find<TextBox>("DraftBox");
            var save=Find<Button>("SaveDraft");
            main.Hide(); // the same visibility state as closing the workbench to its tray
            draft.Text="挂件录屏合成待办";Press(save);
            await Wait(()=>draft.Text=="" && rows.Items.Count==initial+1,"saved while workbench hidden");
            Press(Find<Button>("Kind"));await Wait(()=>Find<ListBox>("Labels").Items.Count>0,"labels from the main store");
            Find<RadioButton>("WorkCategory").IsChecked=true;
            Find<ListBox>("Labels").SelectedIndex=0;
            draft.Text="挂件录屏工作碎碎念";Press(save);await Wait(()=>draft.Text=="","note saved");
            await Task.Delay(500);
            main.Show();
            var seen=await js("window.widgetEvidenceRead()");
            if(seen.GetProperty("note").GetString()!="挂件录屏工作碎碎念" || !seen.GetProperty("todo").GetBoolean())
                throw new Exception("Main local API did not observe widget records.");
            await js("window.haoduoyuCapture({kind:'todo',id:crypto.randomUUID(),date:new Date(Date.now()+8*3600000).toISOString().slice(0,10),text:'主窗口合成待办'})");
            await Wait(()=>rows.Items.Count==initial+2,"reverse sync");
            var bounds=new Rect(window.Left,window.Top,window.ActualWidth,window.ActualHeight);
            window.Close(); await Wait(()=>Widget==null,"close");
            if(!main.IsVisible)throw new Exception("Closing widget hid the workbench");
            await js(toggle);await Wait(()=>Widget!=null,"reopen");
            await Task.Delay(350);
            var reopened=Widget!;
            if(!Equals(reopened.GetType().GetProperty("Appearance")?.GetValue(reopened)?.ToString(),"Dark"))throw new Exception("Widget appearance was lost.");
            if(!reopened.Topmost || Math.Abs(reopened.Left-bounds.Left)>3 || Math.Abs(reopened.Top-bounds.Top)>3 ||
                Math.Abs(reopened.ActualWidth-bounds.Width)>3 || Math.Abs(reopened.ActualHeight-bounds.Height)>3)
                throw new Exception("Widget bounds or pin did not survive reopening.");
            reopened.Close();
        }finally{timer.Stop();main.Show();}
    }
}
