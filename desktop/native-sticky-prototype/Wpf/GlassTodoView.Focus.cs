using System.Windows;

namespace Haoduoyu.NativeSticky;

public partial class GlassTodoView
{
    public Action<NativeTodo>? RowFocusRequested {get;set;}
    public void ShowLocalFocus()
    {
        FocusToday.Text="仅本机";
        FocusToday.ToolTip="本次专注只在这台电脑计时，结束后联网补记。";
    }
    public void ShowWebsiteFocusTotal(int seconds,bool confirmed)
    {
        int minutes=seconds/60;
        FocusToday.Text=minutes<60?$"今天 {minutes} 分":$"今天 {minutes/60} 小时 {minutes%60} 分";
        if(!confirmed)FocusToday.Text="上次同步";
        FocusToday.ToolTip=confirmed?"网站多设备合计":"上次读取的网站合计";
    }

    public void EnableFocus(Action<int> adjust, Action start, Action again, Action togglePause, Action end, Action<bool> sound,Action? toggleUnlimited=null)
    {
        FocusBar.Visibility = FocusSound.Visibility = Visibility.Visible;
        FocusUnlimited.Click+=(_,_)=>toggleUnlimited?.Invoke();
        FocusLess.Click += (_, _) => adjust(-1);
        FocusMore.Click += (_, _) => adjust(1);
        FocusStart.Click += (_, _) => start();
        FocusAgain.Click += (_, _) => again();
        FocusPause.Click += (_, _) => togglePause();
        FocusEnd.Click += (_, _) => end();
        FocusSound.Click += (_, _) => sound(FocusSound.IsChecked == true);
    }

    public void DisplayFocus(FocusSession session, DateTimeOffset now, bool finished,int? elapsedSeconds=null)
    {
        if(session.CountingUp)elapsedSeconds=(int)(TimeSpan.FromDays(1)-session.Left(now)).TotalSeconds;
        FocusProgress.Visibility=elapsedSeconds.HasValue?Visibility.Collapsed:Visibility.Visible;
        var minutes = (int)session.Today(now).TotalMinutes;
        FocusToday.Text = minutes < 60 ? $"今天 {minutes} 分" : $"今天 {minutes / 60} 小时 {minutes % 60} 分";
        FocusHeading.Text = finished ? "专注结束" : "专注";
        FocusAgain.Visibility = finished && !session.Active ? Visibility.Visible : Visibility.Collapsed;
        FocusSound.IsChecked = session.Sound;
        FocusMinuteControls.Visibility = session.Unlimited ? Visibility.Collapsed : Visibility.Visible;
        FocusDuration.Text = $"{session.Minutes} 分钟";
        FocusUnlimited.Content = session.Unlimited ? "不限时 ✓" : "不限时";
        System.Windows.Automation.AutomationProperties.SetName(FocusUnlimited,
            session.Unlimited ? "不限时已选中，切换为定时专注" : "切换不限时专注");
        FocusLess.IsEnabled = !session.Unlimited && session.Minutes > 5;
        FocusMore.IsEnabled = !session.Unlimited && session.Minutes < 240;
        if (session.Unlimited) {
            FocusUnlimited.SetResourceReference(BackgroundProperty, "AccentBrush");
            FocusUnlimited.SetResourceReference(ForegroundProperty, "SelectedFocusTextBrush");
        } else {
            FocusUnlimited.ClearValue(BackgroundProperty);
            FocusUnlimited.ClearValue(ForegroundProperty);
        }
        FocusIdle.Visibility = session.Active ? Visibility.Collapsed : Visibility.Visible;
        FocusActive.Visibility = session.Active ? Visibility.Visible : Visibility.Collapsed;
        var left = session.Left(now);
        int seconds = elapsedSeconds ?? (int)Math.Ceiling(left.TotalSeconds);
        string clock = elapsedSeconds.HasValue?$"{seconds/3600:D2}:{seconds/60%60:D2}:{seconds%60:D2}":$"{seconds / 60:D2}:{seconds % 60:D2}";
        FocusClock.Text = elapsedSeconds.HasValue?"已专注 "+clock:clock;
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
