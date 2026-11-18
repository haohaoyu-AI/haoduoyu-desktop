using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using Haoduoyu.OriginalUi.Policy;
using Path = System.Windows.Shapes.Path;

namespace Haoduoyu.OriginalUi;

// There is no caption row. Null-background Canvas leaves every other point to the web view.
internal sealed class HeaderlessWindowControls : Canvas
{
    private const string MaximizeIcon = "M 4.5,3 H 11.5 Q 13,3 13,4.5 V 11.5 Q 13,13 11.5,13 H 4.5 Q 3,13 3,11.5 V 4.5 Q 3,3 4.5,3 Z";
    private const string RestoreIcon = "M 5.5,3 H 11.5 Q 13,3 13,4.5 V 10.5 M 4,5.5 H 9.5 Q 11,5.5 11,7 V 12 Q 11,13.5 9.5,13.5 H 4 Q 2.5,13.5 2.5,12 V 7 Q 2.5,5.5 4,5.5 Z";
    private readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal };
    private readonly Border drag = new() { Background = Brushes.Transparent, Cursor = Cursors.Arrow };
    private readonly Button maximize;
    internal event Action? MinimizeRequested;
    internal event Action? ToggleMaximizeRequested;
    internal event Action? CloseRequested;
    internal event Action<MouseButtonEventArgs>? DragRequested;
    internal event Action<MouseButtonEventArgs>? MenuRequested;

    internal HeaderlessWindowControls()
    {
        Focusable = false;
        IsHitTestVisible = true;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri($"/{typeof(HeaderlessWindowControls).Assembly.GetName().Name};component/CaptionControlsTheme.xaml", UriKind.Relative)
        });
        drag.ToolTip = Hint("拖动窗口；双击最大化或还原；右键打开窗口菜单");
        buttons.Children.Add(MakeButton("最小化", "M 3,8 L 13,8", () => MinimizeRequested?.Invoke()));
        maximize = MakeButton("最大化", MaximizeIcon, () => ToggleMaximizeRequested?.Invoke());
        buttons.Children.Add(maximize);
        buttons.Children.Add(MakeButton("关闭", "M 3.5,3.5 L 12.5,12.5 M 12.5,3.5 L 3.5,12.5", () => CloseRequested?.Invoke(), true));
        WindowChrome.SetIsHitTestVisibleInChrome(buttons, true);
        WindowChrome.SetIsHitTestVisibleInChrome(drag, true);
        drag.MouseLeftButtonDown += (_, args) => DragRequested?.Invoke(args);
        drag.MouseRightButtonUp += (_, args) => MenuRequested?.Invoke(args);
        Children.Add(drag); Children.Add(buttons);
        Apply(default);
    }

    internal void SetMaximized(bool maximized)
    {
        var name = maximized ? "还原" : "最大化";
        ((ToolTip)maximize.ToolTip).Content = name;
        AutomationProperties.SetName(maximize, name);
        ((Path)maximize.Content).Data = Geometry.Parse(maximized ? RestoreIcon : MaximizeIcon);
    }

    internal void Apply(HeaderlessChromeLayout layout)
    {
        buttons.Visibility = layout.Controls.HasValue ? Visibility.Visible : Visibility.Collapsed;
        SetRight(buttons, HeaderlessChromeLayout.RightInset);
        SetTop(buttons, HeaderlessChromeLayout.Edge);
        Place(drag, layout.Drag);
    }

    private static void Place(FrameworkElement element, ChromeRect? rect)
    {
        element.Visibility = rect.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (rect is not { } value) return;
        SetLeft(element, value.X); SetTop(element, value.Y);
        element.Width = value.Width; element.Height = value.Height;
    }

    private ToolTip Hint(string text) => new() { Content = text, Style = (Style)Resources["CaptionHint"] };

    private Button MakeButton(string name, string icon, Action action, bool close = false)
    {
        var glyph = new Path
        {
            Data = Geometry.Parse(icon), Width = 16, Height = 16, Stretch = Stretch.None,
            StrokeThickness = 1.35, StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false
        };
        var button = new Button
        {
            Width = HeaderlessChromeLayout.ButtonWidth, Height = HeaderlessChromeLayout.ButtonHeight,
            Content = glyph, ToolTip = Hint(name), Focusable = true,
            Style = (Style)Resources[close ? "CaptionClose" : "CaptionButton"]
        };
        glyph.SetBinding(Shape.StrokeProperty, new Binding(nameof(Control.Foreground)) { Source = button });
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => action();
        return button;
    }
}
