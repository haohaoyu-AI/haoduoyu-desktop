using System.Windows;

namespace Haoduoyu.NativeSticky;

public partial class GlassTodoView
{
    public Action<NativeTodo>? RowFocusRequested {get;set;}
    public void ShowElapsedFocus(int seconds,bool running)
    {
        var clock=$"{seconds/60:D2}:{seconds%60:D2}";
        FocusClock.Text="已专注 "+clock;
        FocusProgress.Visibility=Visibility.Collapsed;
        SetFocusLabel((running?"  专注 ":"  暂停 ")+clock);
    }
    public void ShowWebsiteFocusTotal(int seconds,bool confirmed)
    {
        int minutes=seconds/60;
        FocusToday.Text=minutes<60?$"今天 {minutes} 分":$"今天 {minutes/60} 小时 {minutes%60} 分";
        FocusToday.ToolTip=confirmed?"网站多设备合计":"上次读取的网站合计";
    }

    public void EnableFocus(Action<int> adjust, Action start, Action again, Action togglePause, Action end, Action<bool> sound)
    {
        FocusBar.Visibility = FocusSound.Visibility = Visibility.Visible;
        FocusLess.Click += (_, _) => adjust(-1);
        FocusMore.Click += (_, _) => adjust(1);
        FocusStart.Click += (_, _) => start();
        FocusAgain.Click += (_, _) => again();
        FocusPause.Click += (_, _) => togglePause();
        FocusEnd.Click += (_, _) => end();
        FocusSound.Click += (_, _) => sound(FocusSound.IsChecked == true);
    }

    public void DisplayFocus(FocusSession session, DateTimeOffset now, bool finished)
    {
        FocusProgress.Visibility=Visibility.Visible;
        var minutes = (int)session.Today(now).TotalMinutes;
        FocusToday.Text = minutes < 60 ? $"今天 {minutes} 分" : $"今天 {minutes / 60} 小时 {minutes % 60} 分";
        FocusHeading.Text = finished ? "专注结束" : "专注";
        FocusAgain.Visibility = finished && !session.Active ? Visibility.Visible : Visibility.Collapsed;
        FocusSound.IsChecked = session.Sound;
        FocusDuration.Text = $"{session.Minutes} 分钟";
        FocusLess.IsEnabled = session.Minutes > 5;
        FocusMore.IsEnabled = session.Minutes < 240;
        FocusIdle.Visibility = session.Active ? Visibility.Collapsed : Visibility.Visible;
        FocusActive.Visibility = session.Active ? Visibility.Visible : Visibility.Collapsed;
        var left = session.Left(now);
        int seconds = (int)Math.Ceiling(left.TotalSeconds);
        string clock = $"{seconds / 60:D2}:{seconds % 60:D2}";
        FocusClock.Text = clock;
        FocusPause.Content = session.Started.HasValue ? "暂停" : "继续";
        FocusProgress.Value = 1 - left.TotalMinutes / session.Planned;
        var label = session.Active ? (session.Started.HasValue ? "  专注 " : "  暂停 ") + clock : "";
        SetFocusLabel(label);
    }
    private void SetFocusLabel(string label)
    {
        if (CapsuleFocus.Text != label) {
            CapsuleFocus.Text = label;
            if (Window.GetWindow(this) is GlassTodoWindow window) {
                window.Title = label.Length == 0 ? "好多鱼 · 桌面挂件" : label.Trim() + " · 好多鱼挂件";
                if (Collapsed) window.FitCapsule();
            }
        }
    }
}
