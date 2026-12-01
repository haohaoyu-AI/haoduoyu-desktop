using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Haoduoyu.NativeSticky;

public partial class GlassTodoView : UserControl
{
    public StickyViewModel Model { get; }
    internal bool IsDraftFocused => DraftBox.IsKeyboardFocusWithin;
    public event EventHandler? CloseRequested;
    public event EventHandler? OpenRequested;
    public bool NoteMode { get; private set; }
    private void OpenClicked(object sender, RoutedEventArgs e) => OpenRequested?.Invoke(this, EventArgs.Empty);
    private void PinClicked(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } window) {
            window.Topmost = !window.Topmost;
            Pin.ToolTip = window.Topmost ? "取消置顶" : "置顶";
        }
    }
    private void KindClicked(object sender, RoutedEventArgs e) => SetNoteMode(!NoteMode);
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
        UpdateHints();
    }
    private void ModelChanged(object? sender, PropertyChangedEventArgs e) => UpdateHints();
    private void UpdateHints()
    {
        if (InputHint is null) return;
        InputHint.Visibility = string.IsNullOrEmpty(Model.Draft) ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Visibility = Model.VisibleItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TodoRows.IsEnabled = Model.CanWrite;
    }
    private void PendingChecked(object sender, RoutedEventArgs e) { if (Model is not null) Model.ShowCompleted = false; }
    private void CompletedChecked(object sender, RoutedEventArgs e) { if (Model is not null) Model.ShowCompleted = true; }
    private async void AddClicked(object sender, RoutedEventArgs e) => await Model.AddAsync();
    private async void RefreshClicked(object sender, RoutedEventArgs e) => await Model.RefreshAsync();
    private async void CompletionClicked(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: NativeTodo row } check)
            await Model.CompleteAsync(row, check.IsChecked == true);
    }
    private void CloseClicked(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
    public void SetSurface(bool acrylic, bool highContrast, bool dark = false)
    {
        Resources["SurfaceBrush"] = highContrast ? SystemColors.WindowBrush : Brush(dark ? (acrylic ? "#CC1C302F" : "#20302F") : (acrylic ? "#BBFCFAF4" : "#F6F6F4"));
        Resources["InkBrush"] = highContrast ? SystemColors.WindowTextBrush : Brush(dark ? "#F1F5F2" : "#1D201E");
        Resources["MutedBrush"] = highContrast ? SystemColors.WindowTextBrush : Brush(dark ? "#C2D1CB" : "#505851");
        Resources["StrokeBrush"] = highContrast ? SystemColors.WindowTextBrush : Brush(dark ? "#556E68" : "#C5D3CD");
        Resources["InputBrush"] = highContrast ? SystemColors.WindowBrush : Brush(dark ? "#2658867D" : "#66FFFFFF");
        Resources["SelectionBrush"] = highContrast ? SystemColors.HighlightBrush : Brush(dark ? "#66568379" : "#C4E7F2F0");
        Resources["SelectedInkBrush"] = highContrast ? SystemColors.HighlightTextBrush : Brush(dark ? "#F1F5F2" : "#1D201E");
        Surface.BorderBrush = highContrast ? SystemColors.WindowTextBrush : Brush(dark ? "#6485A49D" : "#CAFFFFFF");
    }
    private static SolidColorBrush Brush(string value) => new((Color)ColorConverter.ConvertFromString(value));
}
