using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Shell;
using Path = System.Windows.Shapes.Path;

namespace Haoduoyu.OriginalUi;

internal enum CaptionConnection { Online, Syncing, Offline }

/// <summary>
/// The workbench draws the title, widget toggle and window commands in a single caption row.
/// </summary>
internal sealed class WorkbenchCaption : Grid
{
    internal const double RowHeight = 32;
    private const string WidgetGlyph =
        "M 3.5,1.75 H 10.5 Q 12.25,1.75 12.25,3.5 V 10.5 Q 12.25,12.25 10.5,12.25 H 3.5 Q 1.75,12.25 1.75,10.5 V 3.5 Q 1.75,1.75 3.5,1.75 Z " +
        "M 4.5,5.25 H 9.5 M 4.5,8.25 H 7.5";
    private static readonly FontFamily CaptionFont = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
    private readonly Image icon = new() { Width = 16, Height = 16, Margin = new Thickness(12, 0, 8, 0),
        VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    private readonly Run name = new(), version = new(), queue = new();
    private string fullVersion="";
    internal string QueueNotice {get=>queue.Text;set=>queue.Text=value;}
    private readonly TextBlock title = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12,
        TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false };
    private readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly Border status = new() { Visibility = Visibility.Collapsed, Background = Brushes.Transparent,
        Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Ellipse statusDot = new() { Width = 7, Height = 7, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock statusText = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    private readonly Button retry;
    private Popup? tip;
    internal ToggleButton Widget { get; }
    internal event Action? WidgetToggleRequested;
    internal event Action? RetryRequested;
    internal CaptionConnection Connection { get; private set; } = CaptionConnection.Online;
    internal bool Dark { get; private set; }
    internal Popup? FirstRunTip => tip;

    internal WorkbenchCaption()
    {
        Height = RowHeight;
        Focusable = false;
        TextElement.SetFontFamily(this, CaptionFont);
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri($"/{typeof(WorkbenchCaption).Assembly.GetName().Name};component/WorkbenchCaption.xaml", UriKind.Relative)
        });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        name.SetResourceReference(TextElement.ForegroundProperty, "CaptionInk");
        version.SetResourceReference(TextElement.ForegroundProperty, "CaptionQuietInk");
        queue.SetResourceReference(TextElement.ForegroundProperty, "CaptionQuietInk");
        title.Inlines.Add(name); title.Inlines.Add(version); title.Inlines.Add(queue);
        // A horizontal StackPanel measures the text at infinite width, under the widget button.
        var heading = new DockPanel { IsHitTestVisible = false };
        title.SizeChanged+=(_,e)=>{if(e.WidthChanged)FitVersion();};
        heading.Children.Add(icon); heading.Children.Add(title);
        Children.Add(heading);

        statusText.SetResourceReference(TextBlock.ForegroundProperty, "CaptionQuietInk");
        AutomationProperties.SetLiveSetting(statusText, AutomationLiveSetting.Polite);
        retry = new Button { Content = "重试", FontSize = 12, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        retry.SetResourceReference(StyleProperty, "CaptionLink");
        AutomationProperties.SetName(retry, "重试连接网站");
        retry.Click += (_, _) => RetryRequested?.Invoke();
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal };
        statusRow.Children.Add(statusDot); statusRow.Children.Add(statusText); statusRow.Children.Add(retry);
        status.Child = statusRow;
        status.ToolTip = Hint("");
        WindowChrome.SetIsHitTestVisibleInChrome(status, true);
        actions.Children.Add(status);

        var glyph = new Path { Data = Geometry.Parse(WidgetGlyph), Width = 14, Height = 14, Stretch = Stretch.None,
            StrokeThickness = 1.3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var label = new TextBlock { Text = "挂件", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(5, 0, 0, 1),
            VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(glyph); content.Children.Add(label);
        Widget = new ToggleButton { Content = content, Height = RowHeight, Margin = new Thickness(0, 0, 6, 0), ToolTip = Hint("打开或关闭桌面挂件") };
        Widget.SetResourceReference(StyleProperty, "CaptionPill");
        glyph.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = Widget });
        AutomationProperties.SetName(Widget, "挂件");
        AutomationProperties.SetHelpText(Widget, "打开或关闭桌面挂件");
        // A click (or a screen reader's Toggle) asks for the change; the window then sets the real state.
        Widget.Checked += (_, _) => RequestWidgetToggle();
        Widget.Unchecked += (_, _) => RequestWidgetToggle();
        WindowChrome.SetIsHitTestVisibleInChrome(Widget, true);
        Widget.Visibility = Visibility.Collapsed;
        actions.Children.Add(Widget);
        AddWindowButton("最小化", "\uE921", SystemCommands.MinimizeWindow);
        maximizeButton = AddWindowButton("最大化", "\uE922", window =>
        {
            if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
            else SystemCommands.MaximizeWindow(window);
        });
        AddWindowButton("关闭", "\uE8BB", SystemCommands.CloseWindow);
        SetColumn(actions, 1);
        Children.Add(actions);
        ApplyPalette(Color.FromRgb(0xEE, 0xE7, 0xE2), false);
    }

    internal Button AddDesktopCommand(string label, Action show)
    {
        var button = new Button { Content = label, Focusable = false, FontSize = 12, Margin = new Thickness(4, 0, 6, 0) };
        button.SetResourceReference(StyleProperty, "CaptionLink");
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        button.Click += (_, _) => show();
        actions.Children.Insert(0, button);
        return button;
    }

    internal static string ProductVersion
    {
        get
        {
            var assembly = typeof(WorkbenchCaption).Assembly;
            var text = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version?.ToString(3) ?? "";
            var build = text.IndexOf('+');
            return build >= 0 ? text[..build] : text;
        }
    }

    internal static string VersionLabel
    {
        get
        {
            var stamp = typeof(WorkbenchCaption).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(item => item.Key == "BeijingBuildMinute")?.Value;
            return stamp?.Length == 12 ? $"{ProductVersion} · {stamp[..4]}-{stamp[4..6]}-{stamp[6..8]} {stamp[8..10]}:{stamp[10..]}" : ProductVersion;
        }
    }

    internal string TitleText => name.Text + version.Text;

    internal void SetTitle(string text, string versionText)
    {
        name.Text = text;
        fullVersion = versionText;
        FitVersion();
    }

    private void FitVersion()
    {
        // 体验版 is already in the name. Preserve the full label for accessibility.
        bool compact=title.ActualWidth is >0 and <280;
        title.FontSize=title.ActualWidth is >0 and <185?11:12;
        var label=compact?fullVersion.Split(' ')[0].Replace("-preview",""):fullVersion;
        version.Text=string.IsNullOrEmpty(label)?"":" · "+label;
        AutomationProperties.SetName(version,fullVersion);
    }

    internal void SetIcon(ImageSource? source)
    {
        icon.Source = source;
        icon.Visibility = source is null ? Visibility.Collapsed : Visibility.Visible;
        title.Margin = source is null ? new Thickness(14, 0, 0, 0) : new Thickness();
    }

    internal void SetActive(bool active) => title.Opacity = active ? 1 : 0.62;

    /// <summary>Leave room for the system caption buttons on the right.</summary>
    private readonly Button maximizeButton;

    private Button AddWindowButton(string label, string glyph, Action<Window> command)
    {
        var button = new Button { Content = glyph, ToolTip = label };
        button.SetResourceReference(StyleProperty, "WindowCommand");
        AutomationProperties.SetName(button, label);
        WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        button.Click += (_, _) => { if (Window.GetWindow(this) is { } window) command(window); };
        actions.Children.Add(button);
        return button;
    }

    internal void SetMaximized(bool maximized)
    {
        maximizeButton.Content = maximized ? "\uE923" : "\uE922";
        var label = maximized ? "还原" : "最大化";
        maximizeButton.ToolTip = label;
        AutomationProperties.SetName(maximizeButton, label);
    }


    internal void ShowWidgetButton(bool available) => Widget.Visibility = available ? Visibility.Visible : Visibility.Collapsed;

    private bool settingWidget;
    private void RequestWidgetToggle()
    {
        if (settingWidget) return;
        HideTip();
        WidgetToggleRequested?.Invoke();
    }

    internal void SetWidgetOpen(bool open)
    {
        settingWidget = true;
        try { Widget.IsChecked = open; }
        finally { settingWidget = false; }
        AutomationProperties.SetItemStatus(Widget, open ? "已打开" : "已关闭");
    }

    internal void ApplyPalette(Color background, bool highContrast)
    {
        Background = highContrast ? SystemColors.WindowBrush : Frozen(background);
        Dark = !highContrast && background.R * 299 + background.G * 587 + background.B * 114 < 128000;
        if (highContrast)
        {
            foreach (var key in new[] { "CaptionInk", "CaptionQuietInk", "CaptionPillInk", "CaptionPillOnInk", "CaptionAccent", "CaptionWarning", "CaptionWarningDot" })
                Resources[key] = SystemColors.WindowTextBrush;
            foreach (var key in new[] { "CaptionPillFill", "CaptionPillHover", "CaptionTipFill" }) Resources[key] = SystemColors.WindowBrush;
            Resources["CaptionPillOnFill"] = Resources["CaptionPillOnHover"] = SystemColors.HighlightBrush;
            Resources["CaptionPillOnInk"] = SystemColors.HighlightTextBrush;
            Resources["CaptionPillEdge"] = Resources["CaptionPillOnEdge"] = Resources["CaptionTipEdge"] = SystemColors.WindowTextBrush;
        }
        else if (Dark)
        {
            Set("CaptionInk", 0xFF, 0xEC, 0xE6, 0xE1); Set("CaptionQuietInk", 0xFF, 0xA8, 0x9F, 0x9A);
            Set("CaptionPillInk", 0xFF, 0xEC, 0xE6, 0xE1); Set("CaptionPillFill", 0x1F, 0xFF, 0xFF, 0xFF);
            Set("CaptionPillEdge", 0x38, 0xFF, 0xFF, 0xFF); Set("CaptionPillHover", 0x33, 0xFF, 0xFF, 0xFF);
            Set("CaptionPillOnInk", 0xFF, 0xF6, 0xBF, 0xA8); Set("CaptionPillOnFill", 0xFF, 0x5C, 0x33, 0x27);
            Set("CaptionPillOnEdge", 0xFF, 0xA0, 0x5E, 0x47); Set("CaptionPillOnHover", 0xFF, 0x6C, 0x3C, 0x2E);
            Set("CaptionAccent", 0xFF, 0xF6, 0xBF, 0xA8); Set("CaptionWarning", 0xFF, 0xEE, 0xC8, 0x8C);
            Set("CaptionWarningDot", 0xFF, 0xE5, 0xA4, 0x4E); Set("CaptionTipFill", 0xFF, 0x2E, 0x2A, 0x28);
            Set("CaptionTipEdge", 0x66, 0xF6, 0xBF, 0xA8);
        }
        else
        {
            Set("CaptionInk", 0xFF, 0x24, 0x32, 0x3F); Set("CaptionQuietInk", 0xFF, 0x73, 0x70, 0x79);
            Set("CaptionPillInk", 0xFF, 0x24, 0x32, 0x3F); Set("CaptionPillFill", 0x12, 0x24, 0x32, 0x3F);
            Set("CaptionPillEdge", 0x29, 0x24, 0x32, 0x3F); Set("CaptionPillHover", 0x20, 0x24, 0x32, 0x3F);
            Set("CaptionPillOnInk", 0xFF, 0xA4, 0x4E, 0x38); Set("CaptionPillOnFill", 0xFF, 0xF7, 0xE2, 0xD7);
            Set("CaptionPillOnEdge", 0xFF, 0xE0, 0xAE, 0x98); Set("CaptionPillOnHover", 0xFF, 0xF2, 0xD3, 0xC3);
            Set("CaptionAccent", 0xFF, 0xA4, 0x4E, 0x38); Set("CaptionWarning", 0xFF, 0x80, 0x55, 0x1E);
            Set("CaptionWarningDot", 0xFF, 0xC2, 0x7C, 0x1E); Set("CaptionTipFill", 0xFF, 0xFF, 0xFA, 0xF7);
            Set("CaptionTipEdge", 0x40, 0xA4, 0x4E, 0x38);
        }
        foreach (var hint in hints)
        {
            hint.Foreground = (Brush)Resources["CaptionInk"];
            hint.Background = (Brush)Resources["CaptionTipFill"];
            hint.BorderBrush = (Brush)Resources["CaptionPillEdge"];
        }
        UpdateStatusColors();
    }

    private void Set(string key, byte a, byte r, byte g, byte b) => Resources[key] = Frozen(Color.FromArgb(a, r, g, b));
    private static SolidColorBrush Frozen(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }

    /// <summary>Online shows nothing. Syncing is a quiet word; offline offers 「重试」.</summary>
    internal void SetConnection(CaptionConnection state, string detail, bool retrying = false)
    {
        var changed = state != Connection;
        Connection = state;
        status.Visibility = state == CaptionConnection.Online ? Visibility.Collapsed : Visibility.Visible;
        statusText.Text = state switch { CaptionConnection.Syncing => "同步中", CaptionConnection.Offline => "离线", _ => "" };
        retry.Visibility = state == CaptionConnection.Offline ? Visibility.Visible : Visibility.Collapsed;
        retry.Content = retrying ? "重试中…" : "重试";
        retry.IsEnabled = !retrying;
        ((ToolTip)status.ToolTip).Content = detail;
        AutomationProperties.SetName(status, state == CaptionConnection.Online ? "" : statusText.Text + "：" + detail);
        UpdateStatusColors();
        statusDot.BeginAnimation(OpacityProperty, state == CaptionConnection.Syncing && SystemParameters.ClientAreaAnimation
            ? new DoubleAnimation(1, 0.3, TimeSpan.FromMilliseconds(800)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }
            : null);
        if (changed && state != CaptionConnection.Online)
            UIElementAutomationPeer.FromElement(statusText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void UpdateStatusColors()
    {
        var offline = Connection == CaptionConnection.Offline;
        statusDot.SetResourceReference(Shape.FillProperty, offline ? "CaptionWarningDot" : "CaptionQuietInk");
        statusText.SetResourceReference(TextBlock.ForegroundProperty, offline ? "CaptionWarning" : "CaptionQuietInk");
    }

    /// <summary>A one-time pointer to the widget button, shown under it.</summary>
    internal void ShowTip(TimeSpan duration)
    {
        if (tip is not null || Widget.Visibility != Visibility.Visible || !Widget.IsVisible) return;
        var heading = new TextBlock { Text = "新增桌面挂件", FontSize = 13, FontWeight = FontWeights.SemiBold };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "CaptionInk");
        var body = new TextBlock { Text = "点右上角的「挂件」打开或关闭", FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
        body.SetResourceReference(TextBlock.ForegroundProperty, "CaptionQuietInk");
        var ok = new Button { Content = "知道了", FontSize = 12, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        ok.SetResourceReference(StyleProperty, "CaptionTipButton");
        var text = new StackPanel();
        text.Children.Add(heading); text.Children.Add(body);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(text); row.Children.Add(ok);
        var card = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(14, 10, 12, 10),
            Margin = new Thickness(12, 4, 12, 16), Child = row,
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = Dark ? 0.45 : 0.16, Color = Colors.Black } };
        card.SetResourceReference(Border.BackgroundProperty, "CaptionTipFill");
        card.SetResourceReference(Border.BorderBrushProperty, "CaptionTipEdge");
        TextElement.SetFontFamily(card, CaptionFont);
        // A popup is its own window: copy the caption's current brushes to it.
        foreach (var key in Resources.Keys) card.Resources[key] = Resources[key];
        foreach (var dictionary in Resources.MergedDictionaries) card.Resources.MergedDictionaries.Add(dictionary);
        AutomationProperties.SetName(card, "新增桌面挂件，点右上角的「挂件」打开或关闭");
        tip = new Popup
        {
            Child = card, PlacementTarget = Widget, Placement = PlacementMode.Custom, AllowsTransparency = true,
            StaysOpen = true, PopupAnimation = SystemParameters.ClientAreaAnimation ? PopupAnimation.Fade : PopupAnimation.None,
            CustomPopupPlacementCallback = (popup, target, _) =>
                [new CustomPopupPlacement(new Point(target.Width - popup.Width + 12, target.Height - 2), PopupPrimaryAxis.Horizontal)],
        };
        ok.Click += (_, _) => HideTip();
        tip.IsOpen = true;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); HideTip(); };
        timer.Start();
    }

    internal void HideTip()
    {
        if (tip is null) return;
        tip.IsOpen = false;
        tip = null;
    }

    private readonly List<ToolTip> hints = [];
    private ToolTip Hint(string text)
    {
        // A tooltip opens in its own popup window: give it explicit colours rather than resource lookups.
        var hint = new ToolTip { Content = text, Style = (Style)FindResource("CaptionHintTip") };
        hints.Add(hint);
        return hint;
    }
}
