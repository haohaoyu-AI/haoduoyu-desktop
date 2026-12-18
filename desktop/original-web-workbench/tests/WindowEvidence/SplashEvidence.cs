#if LOGIN_ACCEPTANCE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Drawing=System.Drawing;
using Haoduoyu.OriginalUi;

internal static class SplashEvidence
{
    // Copy real installed-window pixels at their measured times. No production clock override.
    internal static async Task Record(OriginalUiWindow window,Border splash,string mode,Func<bool> loginVisible)
    {
        bool reduced=mode=="reduced";
        if(SystemParameters.ClientAreaAnimation==reduced)throw new IOException("Incorrect Windows motion setting");
        var root=Environment.GetEnvironmentVariable("RUNNER_TEMP")!;
        var output=Directory.CreateDirectory(Path.Combine(root,"splash-evidence")).FullName;
        var frames=Directory.CreateDirectory(Path.Combine(root,"splash-"+mode)).FullName;
        var fish=(PencilFish)((StackPanel)splash.Child).Children[0];
        var scale=VisualTreeHelper.GetDpi(window);
        var origin=window.PointToScreen(new Point());
        var corner=window.PointToScreen(new Point(window.ActualWidth,window.ActualHeight));
        var pos=fish.PointToScreen(new Point());
        var screen=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        var crop=Drawing.Rectangle.Intersect(screen,Drawing.Rectangle.FromLTRB(
            (int)origin.X,(int)origin.Y,(int)corner.X,(int)corner.Y));
        int x0=(int)pos.X-crop.X,y0=(int)pos.Y-crop.Y;
        var times=new List<long>();
        var changed=new List<int>();
        var samples=new HashSet<int>();
        var clock=Stopwatch.StartNew();
        long ready=-1;
        while(clock.ElapsedMilliseconds<13000){
            await Task.Delay(32);
            long now=clock.ElapsedMilliseconds;
            if(loginVisible() && ready<0){
                if(((Grid)window.Content).Children.Contains(splash) && splash.IsHitTestVisible)
                    throw new IOException("Splash blocked login");
                ready=now;
            }
            using var frame=new Drawing.Bitmap(crop.Width,crop.Height,Drawing.Imaging.PixelFormat.Format24bppRgb);
            using(var g=Drawing.Graphics.FromImage(frame))g.CopyFromScreen(crop.Location,Drawing.Point.Empty,crop.Size);
            if(ready<0){
                int ink=0,hash=0;
                for(int y=y0+15;y<y0+(int)(140*scale.DpiScaleY);y+=2)
                    for(int x=x0+15;x<x0+(int)(282*scale.DpiScaleX);x+=2){
                        int v=frame.GetPixel(x,y).G;
                        if(v<175)ink++;
                        hash=unchecked(hash*31+v);
                    }
                if(ink>10 && ink<1500 && Math.Abs(frame.GetPixel(x0+5,y0+5).G-246)<4){
                    if(samples.Add(hash))changed.Add(times.Count);
                    if(times.Count==0)frame.Save(Path.Combine(output,mode+"-first.png"));
                }else if(times.Count==0)continue;
            }
            // Exclude the caption. Both the sketch and the login fixture have visible ink here.
            if(ready>=0){
                bool visible=false;
                for(int y=y0;y<y0+(int)(180*scale.DpiScaleY) && !visible;y+=2)
                    for(int x=x0;x<x0+(int)(300*scale.DpiScaleX);x+=2)
                        if(frame.GetPixel(x,y).G<214){visible=true;break;}
                if(!visible){
                    frame.Save(Path.Combine(output,mode+"-blank.png"));
                    throw new IOException($"Blank frame between splash and login at {now-ready}ms after reveal");
                }
            }
            await Task.Run(()=>frame.Save(Path.Combine(frames,$"{times.Count}.png"),Drawing.Imaging.ImageFormat.Png));
            times.Add(now);
            if(ready>=0 && now-ready>=600)break;
        }
        if(((Grid)window.Content).Children.Contains(splash))throw new IOException("Splash remained after login");
        var summary=$"{mode} first={times.FirstOrDefault()}ms login={ready}ms frames={times.Count} fishVariants={samples.Count}";
        File.AppendAllText(Path.Combine(output,"timing.txt"),summary+Environment.NewLine);
        Console.WriteLine(summary);
        if(ready<0 || times.Count<3 || (mode=="slow" && (ready<3200 || samples.Count<8)) ||
           (reduced && samples.Count!=1) || (mode=="fast" && ready>5000))
            throw new IOException("Unexpected startup frames: "+summary);
        using var list=File.CreateText(Path.Combine(frames,"list.txt"));
        for(int i=0;i<times.Count;i++){
            list.WriteLine($"file '{i}.png'");
            if(i+1<times.Count)list.WriteLine(FormattableString.Invariant($"duration {(times[i+1]-times[i])*.001:F3}"));
        }
        void Save(string name,long when){
            int index=Enumerable.Range(0,times.Count).MinBy(i=>Math.Abs(times[i]-when));
            File.Copy(Path.Combine(frames,$"{index}.png"),Path.Combine(output,mode+"-"+name+".png"),true);
        }
        Save("login",ready+500);
        if(mode!="slow")return;
        Save("line",times[changed[1]]);
        Save("eye",times[changed[4]]);
        Save("detail",times[0]+950);
        Save("tail",times[0]+1900);
        Save("water",times[0]+2900);
    }
}
#endif
