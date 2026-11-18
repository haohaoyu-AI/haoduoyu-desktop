using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

// There is no caption row. Null-background Canvas leaves every other point to the web view.
internal sealed class HeaderlessWindowControls : Canvas
{
    private readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal };
    private readonly Border drag = new() { Background = Brushes.Transparent, Cursor = Cursors.Arrow,
        ToolTip = "拖动窗口；双击最大化或还原；右键打开窗口菜单" };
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
        buttons.Children.Add(MakeButton("最小化", "M 3,8 L 13,8", () => MinimizeRequested?.Invoke()));
        maximize = MakeButton("最大化", "M 3,3 L 13,3 L 13,13 L 3,13 Z", () => ToggleMaximizeRequested?.Invoke());
        buttons.Children.Add(maximize);
        buttons.Children.Add(MakeButton("关闭", "M 3,3 L 13,13 M 13,3 L 3,13", () => CloseRequested?.Invoke(), true));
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
        maximize.ToolTip = name; AutomationProperties.SetName(maximize, name);
        maximize.Content = Icon(maximized ? "M 5,3 L 13,3 L 13,11 M 3,5 L 11,5 L 11,13 L 3,13 Z" :
            "M 3,3 L 13,3 L 13,13 L 3,13 Z");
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

    private static System.Windows.Shapes.Path Icon(string data) => new()
    {
        Data = Geometry.Parse(data), Width = 16, Height = 16, Stretch = Stretch.None,
        Stroke = new SolidColorBrush(Color.FromRgb(72, 77, 82)), StrokeThickness = 1,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false
    };

    private static Button MakeButton(string name, string icon, Action action, bool close = false)
    {
        var button = new Button
        {
            Width = HeaderlessChromeLayout.ButtonWidth, Height = HeaderlessChromeLayout.ButtonHeight,
            Content = Icon(icon), ToolTip = name, Focusable = true,
            Background = new SolidColorBrush(Color.FromArgb(228, 248, 249, 250)), BorderThickness = new Thickness(0),
            Padding = new Thickness(0), Cursor = Cursors.Arrow
        };
        AutomationProperties.SetName(button, name);
        // A plain rectangle avoids theme-dependent raised buttons or an extra visual frame.
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter); template.VisualTree = border;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty,
            new SolidColorBrush(close ? Color.FromRgb(248, 211, 210) : Color.FromRgb(224, 228, 231))));
        template.Triggers.Add(hover);
        button.Template = template;
        // Keep WPF's press, capture, release, keyboard and UI Automation button semantics.
        button.Click += (_, _) => action();
        return button;
    }
}
