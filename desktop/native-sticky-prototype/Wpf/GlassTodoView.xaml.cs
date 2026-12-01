using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Haoduoyu.NativeSticky;

public partial class GlassTodoView : UserControl
{
    public StickyViewModel Model { get; }
    public event EventHandler? CloseRequested;
    public event EventHandler<NativeTodo?>? OpenRequested;
    public string AnimationTag => SystemParameters.ClientAreaAnimation ? "animate" : "";
    public bool NoteMode { get; private set; }
    private void OpenClicked(object sender, RoutedEventArgs e) => OpenRequested?.Invoke(this, (sender as FrameworkElement)?.DataContext as NativeTodo);
    private void AppearanceClicked(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not GlassTodoWindow window) return;
        var menu=new ContextMenu { PlacementTarget=AppearanceMenu, Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (mode,label) in new[] {(WidgetAppearance.System,"跟随系统"),(WidgetAppearance.Light,"浅色"),(WidgetAppearance.Dark,"深色")})
        {
            var item=new MenuItem {Header=label,IsCheckable=true,IsChecked=window.Appearance==mode};
            item.Click+=(_,_)=>window.SetAppearance(mode);
            menu.Items.Add(item);
        }
        AppearanceMenu.ContextMenu=menu;
        menu.IsOpen=true;
    }
    private void PinClicked(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } window) window.Topmost = !window.Topmost;
    }
    /// <summary>A pinned widget shows a filled pin in the brand accent, so the state is visible at a glance.</summary>
    public void SyncPin(bool pinned)
    {
        Pin.Content = pinned ? "\uE840" : "\uE718";
        Pin.ToolTip = pinned ? "取消置顶" : "置顶";
        AutomationProperties.SetName(Pin, pinned ? "取消置顶" : "置顶");
        if (pinned) Pin.SetResourceReference(ForegroundProperty, "AccentBrush");
        else Pin.ClearValue(ForegroundProperty);
    }
    private async void KindClicked(object sender, RoutedEventArgs e)
    {
        SetNoteMode(!NoteMode);
        if (!NoteMode) return;
        Labels.ItemsSource = Array.Empty<string>();
        try { Labels.ItemsSource = await Model.AvailableLabelsAsync(); }
        catch { /* A note can be saved without an optional label. */ }
    }
    public void SetNoteMode(bool enabled)
    {
        NoteMode = enabled;
        NoteOptions.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        Kind.Content = enabled ? "碎碎念 ⌄" : "待办 ⌄";
        InputHint.Text = enabled ? "随手记一句" : "添加今天的待办";
    }
    public GlassTodoView(StickyViewModel model)
    {
        Model = model;
        InitializeComponent();
        DataContext = model;
        Loaded += (_, _) => model.PropertyChanged += ModelChanged;
        Unloaded += (_, _) => model.PropertyChanged -= ModelChanged;
        DraftBox.TextChanged += (_, _) => UpdateHints();
        DraftBox.KeyDown += async (_, e) => {
            if (e.Key != System.Windows.Input.Key.Return) return;
            e.Handled = true;
            await SaveDraftAsync();
        };
        UpdateHints();
    }
    private async Task SaveDraftAsync()
    {
        if (!Model.CanInteract || string.IsNullOrWhiteSpace(Model.Draft)) return; // an empty Enter does nothing
        var today=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        if (Model.Date!=today && !await Model.ChangeDateAsync(today)) return;
        if (NoteMode) await Model.AddNoteAsync(WorkCategory.IsChecked==true ? "work" : "life",Labels.SelectedItems.Cast<string>().ToArray());
        else await Model.AddAsync();
    }
    private async void IncrementClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: NativeTodo row }) await Model.IncrementAsync(row);
    }
    private void ModelChanged(object? sender, PropertyChangedEventArgs e) => UpdateHints();
    private void UpdateHints()
    {
        if (InputHint is null) return;
        InputHint.Visibility = string.IsNullOrEmpty(Model.Draft) ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Visibility = Model.VisibleItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TodoRows.IsEnabled = Model.CanInteract;
    }
    private void PendingChecked(object sender, RoutedEventArgs e) { if (Model is not null) Model.ShowCompleted = false; }
    private void CompletedChecked(object sender, RoutedEventArgs e) { if (Model is not null) Model.ShowCompleted = true; }
    private async void AddClicked(object sender, RoutedEventArgs e) => await SaveDraftAsync();
    private async void CompletionClicked(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: NativeTodo row } check)
            await Model.CompleteAsync(row, check.IsChecked == true);
    }
    private void CloseClicked(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
    public void SetSurface(bool acrylic, bool highContrast, bool dark = false)
    {
        Resources["AccentBrush"] = highContrast ? SystemColors.HighlightBrush : Brush(dark ? "#F1AA93" : "#A44E38");
        Resources["CheckBrush"] = highContrast ? SystemColors.HighlightBrush : Brush("#A44E38");
        Resources["CheckMarkBrush"] = highContrast ? SystemColors.HighlightTextBrush : Brushes.White;
        Resources["SurfaceBrush"] = highContrast ? SystemColors.WindowBrush : Brush(dark ? (acrylic ? "#CC1C302F" : "#20302F") : (acrylic ? "#BBFCFAF4" : "#F6F6F4"));
        Resources["InkBrush"] = highContrast ? SystemColors.WindowTextBrush : Brush(dark ? "#F1F5F2" : "#1D201E");
        Resources["MutedBrush"] = highContrast ? SystemColors.WindowTextBrush : Brush(dark ? "#C2D1CB" : "#505851");
        Resources["StrokeBrush"] = highContrast ? SystemColors.WindowTextBrush : Brush(dark ? "#556E68" : "#C5D3CD");
        Resources["InputBrush"] = highContrast ? SystemColors.WindowBrush : Brush(dark ? "#2658867D" : "#66FFFFFF");
        Resources["SelectionBrush"] = highContrast ? SystemColors.HighlightBrush : Brush(dark ? "#50889F99" : "#F8FFFEF9");
        Resources["SelectedInkBrush"] = highContrast ? SystemColors.HighlightTextBrush : Brush(dark ? "#F1F5F2" : "#1D201E");
        Surface.BorderBrush = highContrast ? SystemColors.WindowTextBrush : Brush(dark ? "#6485A49D" : "#CAFFFFFF");
    }
    private static SolidColorBrush Brush(string value) => new((Color)ColorConverter.ConvertFromString(value));
}
