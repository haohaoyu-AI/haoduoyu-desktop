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
    public void SetSurface(bool acrylic, bool highContrast)
    {
        Resources["SurfaceBrush"] = highContrast ? SystemColors.WindowBrush : Brush(acrylic ? "#BDEEEDE8" : "#F4F2ED");
        Resources["InkBrush"] = highContrast ? SystemColors.WindowTextBrush : Brush("#292E2B");
        Resources["MutedBrush"] = highContrast ? SystemColors.WindowTextBrush : Brush("#68716B");
        Resources["StrokeBrush"] = highContrast ? SystemColors.WindowTextBrush : Brush("#C8CFCA");
        Resources["InputBrush"] = highContrast ? SystemColors.WindowBrush : Brush("#94FFFFFF");
        Resources["SelectionBrush"] = highContrast ? SystemColors.HighlightBrush : Brush("#D8D5C9");
        Resources["SelectedInkBrush"] = highContrast ? SystemColors.HighlightTextBrush : Brush("#292E2B");
        Surface.BorderBrush = highContrast ? SystemColors.WindowTextBrush : Brush("#C8FFFFFF");
    }
    private static SolidColorBrush Brush(string value) => new((Color)ColorConverter.ConvertFromString(value));
}
