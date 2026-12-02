using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Haoduoyu.NativeSticky;

/// <summary>A blurred, quarter-size map of the wallpaper in physical virtual-screen coordinates.
/// Only the viewbox changes during a move. Wallpaper paths and pixels stay in this process.</summary>
internal sealed class DesktopWallpaper
{
    private enum Fit { Center, Tile, Stretch, Fit, Fill, Span }
    private sealed record Screen(Rect Bounds, string File, long Modified);
    private sealed record Layout(Fit Fit, Color Background, Screen[] Screens);
    private readonly Layout layout;
    private readonly double dpiScale;
    private readonly Rect bounds;
    private readonly BitmapSource pixels;

    private DesktopWallpaper(Layout layout, double dpiScale)
    {
        this.layout=layout;
        this.dpiScale=dpiScale;
        bounds=layout.Screens.Select(s=>s.Bounds).Aggregate(Rect.Union);
        var scale=Math.Min(.25,2048/Math.Max(bounds.Width,bounds.Height));
        int width=Math.Max(1,(int)Math.Ceiling(bounds.Width*scale)), height=Math.Max(1,(int)Math.Ceiling(bounds.Height*scale));
        var background=layout.Background;
        var canvas=new int[width*height];
        Array.Fill(canvas,background.B | background.G<<8 | background.R<<16);
        var images=new Dictionary<string,ImageData?>(StringComparer.OrdinalIgnoreCase);
        foreach(var screen in layout.Screens){
            if(screen.File.Length==0)continue;
            if(!images.TryGetValue(screen.File,out var image)){
                image=ReadImage(screen.File);
                if(image==null && layout.Screens.Length==1){
                    var fallback=FallbackFile();
                    if(fallback.Length>0 && fallback!=screen.File)image=ReadImage(fallback);
                }
                images[screen.File]=image;
            }
            if(image==null)continue;
            var area=layout.Fit is Fit.Span or Fit.Tile ? bounds : screen.Bounds;
            double sx=area.Width/image.Width, sy=area.Height/image.Height;
            (sx,sy)=layout.Fit switch {
                Fit.Center or Fit.Tile => (1d,1d),
                Fit.Fit => (Math.Min(sx,sy),Math.Min(sx,sy)),
                Fit.Stretch => (sx,sy),
                _ => (Math.Max(sx,sy),Math.Max(sx,sy))
            };
            double left=area.Left+(area.Width-image.Width*sx)/2, top=area.Top+(area.Height-image.Height*sy)/2;
            var tile=layout.Fit==Fit.Tile;
            for(int y=Math.Max(0,(int)((screen.Bounds.Top-bounds.Top)*scale)); y<height; y++){
                var py=bounds.Top+(y+.5)/scale;
                if(py>=screen.Bounds.Bottom)break;
                var v=tile ? (py-area.Top)%image.Height/image.Height : (py-top)/(image.Height*sy);
                if(v<0 || v>=1)continue;
                for(int x=Math.Max(0,(int)((screen.Bounds.Left-bounds.Left)*scale)); x<width; x++){
                    var px=bounds.Left+(x+.5)/scale;
                    if(px>=screen.Bounds.Right)break;
                    var u=tile ? (px-area.Left)%image.Width/image.Width : (px-left)/(image.Width*sx);
                    if(u>=0 && u<1)canvas[y*width+x]=image.Pixels[(int)(v*image.Rows)*image.Columns+(int)(u*image.Columns)];
                }
            }
        }
        // Three separable box passes approximate a Gaussian, with replicated edge pixels.
        var scratch=new int[canvas.Length];
        int radius=Math.Clamp((int)Math.Round(15*dpiScale*scale),1,48);
        for(int pass=0; pass<3; pass++){
            BlurLines(canvas,scratch,width,height,1,width,radius);
            BlurLines(scratch,canvas,height,width,width,1,radius);
        }
        for(int i=0;i<canvas.Length;i++){
            var c=canvas[i];
            int r=c>>16&255,g=c>>8&255,b=c&255,luma=(54*r+183*g+19*b)>>8;
            int Vibrant(int channel)=>Math.Clamp(channel+(channel-luma)/8,0,255);
            canvas[i]=Vibrant(r)<<16 | Vibrant(g)<<8 | Vibrant(b);
        }
        pixels=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,canvas,width*4);
        pixels.Freeze();
    }

    public ImageBrush Crop(Rect window)
    {
        var crop=new Rect((window.Left-bounds.Left)/bounds.Width,(window.Top-bounds.Top)/bounds.Height,
            window.Width/bounds.Width,window.Height/bounds.Height);
        var brush=new ImageBrush(pixels){Viewbox=crop, ViewboxUnits=BrushMappingMode.RelativeToBoundingBox,Stretch=Stretch.Fill};
        brush.Freeze();
        return brush;
    }

    public static DesktopWallpaper Read(DesktopWallpaper? previous,double dpiScale)
    {
        var layout=ReadLayout();
        if(previous!=null && previous.dpiScale==dpiScale && previous.layout.Fit==layout.Fit &&
            previous.layout.Background==layout.Background && previous.layout.Screens.SequenceEqual(layout.Screens))return previous;
        return new DesktopWallpaper(layout,dpiScale);
    }

    private static void BlurLines(int[] input,int[] output,int length,int count,int step,int lineStep,int radius)
    {
        int divisor=radius*2+1;
        for(int line=0;line<count;line++){
            int start=line*lineStep,r=0,g=0,b=0;
            void Accumulate(int pos,int sign){
                int color=input[start+Math.Clamp(pos,0,length-1)*step];
                r+=sign*(color>>16&255); g+=sign*(color>>8&255); b+=sign*(color&255);
            }
            for(int j=-radius;j<=radius;j++)Accumulate(j,1);
            for(int i=0;i<length;i++){
                output[start+i*step]=(r/divisor)<<16 | (g/divisor)<<8 | b/divisor;
                Accumulate(i-radius,-1);
                Accumulate(i+radius+1,1);
            }
        }
    }

    private sealed record ImageData(int Width,int Height,int Columns,int Rows,int[] Pixels);
    private static ImageData? ReadImage(string path)
    {
        try {
            using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None).Frames[0];
            var width=frame.PixelWidth;
            var height=frame.PixelHeight;
            stream.Position=0;
            var image=new BitmapImage();
            image.BeginInit();
            image.StreamSource=stream;
            image.CacheOption=BitmapCacheOption.OnLoad;
            if(width>=height)image.DecodePixelWidth=Math.Min(width,1536);
            else image.DecodePixelHeight=Math.Min(height,1536);
            image.EndInit();
            var rgb=new FormatConvertedBitmap(image,PixelFormats.Bgr32,null,0);
            var data=new int[rgb.PixelWidth*rgb.PixelHeight];
            rgb.CopyPixels(data,rgb.PixelWidth*4,0);
            return new ImageData(width,height,rgb.PixelWidth,rgb.PixelHeight,data);
        } catch(Exception e) when(e is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException or COMException) {
            return null;
        }
    }

    private static Screen Describe(Rect bounds,string file) =>
        new(bounds,file,file.Length>0 && File.Exists(file)?File.GetLastWriteTimeUtc(file).Ticks:0);

    private static Layout ReadLayout()
    {
        IDesktopWallpaper? desktop=null;
        var background=SystemColors.DesktopColor;
        try {
            desktop=(IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"),true)!)!;
            var color=desktop.GetBackgroundColor();
            background=Color.FromRgb((byte)color,(byte)(color>>8),(byte)(color>>16));
            var screens=new List<Screen>();
            uint count=desktop.GetMonitorDevicePathCount();
            for(uint i=0;i<count;i++){
                var id=desktop.GetMonitorDevicePathAt(i);
                if(desktop.GetMonitorRECT(id,out var rect)!=0 || rect.Right<=rect.Left || rect.Bottom<=rect.Top)continue;
                screens.Add(Describe(new Rect(rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top),desktop.GetWallpaper(id)??""));
            }
            if(screens.Count>0)return new Layout(desktop.GetPosition(),background,screens.ToArray());
        } catch(COMException) { /* Older shells can still provide the current wallpaper through SPI. */ }
        finally {if(desktop!=null)Marshal.ReleaseComObject(desktop);}
        var path=FallbackFile();
        const string key=@"HKEY_CURRENT_USER\Control Panel\Desktop";
        var fit=(Registry.GetValue(key,"TileWallpaper","0") as string)=="1" ? Fit.Tile :
            (Registry.GetValue(key,"WallpaperStyle","10") as string) switch {"0"=>Fit.Center,"2"=>Fit.Stretch,"6"=>Fit.Fit,"22"=>Fit.Span,_=>Fit.Fill};
        var fallback=new List<Screen>();
        EnumDisplayMonitors(0,0,(nint monitor,nint dc,ref NativeRect rect,nint data)=>{
            fallback.Add(Describe(new Rect(rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top),path));
            return true;
        },0);
        return new Layout(fit,background,fallback.ToArray());
    }

    private static string FallbackFile()
    {
        var file=new StringBuilder(32768);
        SystemParametersInfo(0x73,(uint)file.Capacity,file,0); // SPI_GETDESKWALLPAPER
        string path=file.ToString();
        if(!File.Exists(path)){
            path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Microsoft","Windows","Themes","TranscodedWallpaper");
            if(!File.Exists(path))path="";
        }
        return path;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect {public int Left,Top,Right,Bottom;}
    private delegate bool MonitorProc(nint monitor,nint dc,ref NativeRect rect,nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc,nint clip,MonitorProc callback,nint data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool SystemParametersInfo(uint action,uint size,StringBuilder text,uint flags);
    [ComImport,Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)]string monitor,[MarshalAs(UnmanagedType.LPWStr)]string file);
        [return:MarshalAs(UnmanagedType.LPWStr)]string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)]string monitor);
        [return:MarshalAs(UnmanagedType.LPWStr)]string GetMonitorDevicePathAt(uint index);
        uint GetMonitorDevicePathCount();
        [PreserveSig]int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)]string monitor,out NativeRect rect);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(Fit position);
        Fit GetPosition();
    }
}
