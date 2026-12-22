#if DESKTOP_PRODUCTION
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Haoduoyu.OriginalUi;

internal sealed partial class QuickCaptureWindow : Window
{
    // N 是旧版的选择，现在归挂件碎碎念用，设置里不再给出。
    internal static readonly Key[] Keys = [Key.Space, Key.J, Key.K, Key.N];
    private readonly Func<string,string,Guid,string,Task<bool>> save;
    private bool composing, saving, shuttingDown, note;
    private Guid id = Guid.NewGuid();
    private string date = Today();
    private static string Today() => DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal QuickCaptureWindow(Func<string,string,Guid,string,Task<bool>> save)
    {
        this.save = save;
        InitializeComponent();
        Input.TextChanged += (_, _) => Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        TextCompositionManager.AddPreviewTextInputStartHandler(Input, (_,_) => composing = true);
        TextCompositionManager.AddPreviewTextInputHandler(Input, (_,_) => composing = false);
        Input.LostKeyboardFocus += (_,_) => composing = false;
        Kind.Click += (_,_) => ToggleKind();
        PreviewKeyDown += async (_,e) => {
            if (composing || e.Key == Key.ImeProcessed || saving) return;
            if (e.Key == Key.Tab) { e.Handled = true; if (!e.IsRepeat) ToggleKind(); }
            if (e.Key == Key.Enter) { e.Handled = true; if (!e.IsRepeat) await Submit(); }
            if (e.Key == Key.Escape) { e.Handled = true; Hide(); }
        };
        Closing += (_,e) => { if (!shuttingDown) { e.Cancel = true; if (!saving) Hide(); } };
    }
    private void ToggleKind()
    {
        if (saving || composing) return;
        note = !note;
        KindLabel.Text = note ? "碎碎念" : "待办";
        Placeholder.Text = note ? "记下此刻的想法…" : "添加一条待办…";
        Input.Focus();
    }
    internal void ShowEditor()
    {
        if (Input.Text.Length == 0) date = Today();
        Brush Tone(string color, Brush contrast) => SystemParameters.HighContrast ? contrast :
            new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        // Mirror the website surface, text, secondary text and focus colors in the native input.
        Plate.Background = Tone("#fffaf7",SystemColors.WindowBrush);
        Foreground = Kind.Foreground = Input.Foreground = Tone("#24323f",SystemColors.WindowTextBrush);
        Input.Background = Tone("#ffffff",SystemColors.WindowBrush);
        Hint.Foreground = Placeholder.Foreground = Tone("#62646b",SystemColors.GrayTextBrush);
        Input.CaretBrush = Tone("#86503d",SystemColors.HighlightBrush);
        if (!IsVisible) Show();
        Activate(); Input.Focus();
    }
    internal void Shutdown() { shuttingDown = true; Close(); }
    private async Task Submit()
    {
        if (saving || composing || string.IsNullOrWhiteSpace(Input.Text)) return;
        saving = true; Input.IsReadOnly = true; Kind.IsEnabled = false;
        try {
            if (!await save(note ? "note" : "todo", Input.Text.Trim(), id, date)) {
                Status.Text = "保存未确认，原文已保留。"; Status.Visibility = Visibility.Visible; return;
            }
            Input.Clear(); id = Guid.NewGuid(); date = Today(); Status.Visibility = Visibility.Collapsed; Hide();
        } catch (Exception) { Status.Text = "保存未确认，可用原记录重试。"; Status.Visibility = Visibility.Visible; }
        finally { saving = false; Input.IsReadOnly = false; Kind.IsEnabled = true; }
    }
}
#endif
