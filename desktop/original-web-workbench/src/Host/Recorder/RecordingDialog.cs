#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Haoduoyu.NativeSticky;
using Microsoft.Win32;

namespace Haoduoyu.OriginalUi.Recorder;

internal class RecordingDialog : Window
{
    protected readonly CancellationTokenSource DialogLifetime=new();
    protected RecordingDialog(){
        Closed+=(_,_)=>DialogLifetime.Cancel();
        var widget=Application.Current.Windows.OfType<GlassTodoWindow>().FirstOrDefault()?.Content as GlassTodoView;
        var dark=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0;
        Brush ColorOf(string resource,string light,string night)=>widget?.TryFindResource(resource) as Brush ??
            new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark?night:light));
        Background=ColorOf("MenuBrush","#FBF9F7","#24292C");Foreground=ColorOf("InkBrush","#24323F","#FAFCFB");
        var accent=ColorOf("AccentBrush","#A44E38","#E8A08A");
        var soft=ColorOf("AccentSoftBrush","#17A44E38","#24E8A08A");
        Resources["RecorderAccent"]=accent;
        var border=new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty,new CornerRadius(5));
        border.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
        var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        border.AppendChild(presenter);
        var style=new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.TemplateProperty,new ControlTemplate(typeof(Button)){VisualTree=border}));
        style.Setters.Add(new Setter(Control.ForegroundProperty,accent));
        style.Setters.Add(new Setter(Control.BackgroundProperty,soft));
        style.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(10,6,10,6)));
        style.Setters.Add(new Setter(MarginProperty,new Thickness(2)));
        var hover=new Trigger{Property=IsMouseOverProperty,Value=true};
        hover.Setters.Add(new Setter(Control.BackgroundProperty,ColorOf("TrackBrush","#20514944","#30FFFFFF")));
        style.Triggers.Add(hover);
        var disabled=new Trigger{Property=IsEnabledProperty,Value=false};
        disabled.Setters.Add(new Setter(Control.ForegroundProperty,ColorOf("MutedBrush","#716F70","#A5A5A5")));
        disabled.Setters.Add(new Setter(Control.BackgroundProperty,ColorOf("TrackBrush","#16514944","#18FFFFFF")));style.Triggers.Add(disabled);
        Resources[typeof(Button)]=style;
        foreach(var type in new[]{typeof(PasswordBox),typeof(TextBox)}){
            var field=new Style(type);
            field.Setters.Add(new Setter(Control.BackgroundProperty,ColorOf("FieldBrush","#FFFFFF","#32383B")));
            field.Setters.Add(new Setter(Control.ForegroundProperty,Foreground));
            field.Setters.Add(new Setter(Control.BorderBrushProperty,ColorOf("FieldStrokeBrush","#C8BEBA","#66716D")));
            field.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(8,5,8,5)));
            Resources[type]=field;
        }
    }
}
#endif
