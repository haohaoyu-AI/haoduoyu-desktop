#if DESKTOP_PRODUCTION
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Data;
using Microsoft.Win32;
using System.Windows.Media;

namespace Haoduoyu.OriginalUi;

internal sealed class QuickCaptureWindow : Window
{
    internal static readonly Key[] Keys = [Key.Space, Key.J, Key.N];
    private readonly TextBox input = new() { FontSize = 20, Margin = new Thickness(0,12,0,12), Padding = new Thickness(8) };
    private readonly ComboBox kind = new() { ItemsSource = new[]{"今日待办","碎碎念"}, SelectedIndex = 0 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Func<string,string,Guid,string,Task<bool>> save;
    private bool composing, saving, shuttingDown;
    private Guid id = Guid.NewGuid();
    private string date = Today();
    private static string Today() => DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);

    internal QuickCaptureWindow(Func<string,string,Guid,string,Task<bool>> save, Func<Key,bool> changeKey, Key current)
    {
        this.save = save;
#pragma warning disable WPF0001 // ThemeMode is available in the pinned .NET 10 desktop runtime.
        ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001
        Title = "快速记录 · 好多鱼"; Width = 500; ResizeMode = ResizeMode.NoResize; SizeToContent = SizeToContent.Height;
        Topmost = true; ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var panel = new StackPanel {Margin = new Thickness(22)};
        panel.Children.Add(new TextBlock { Text = "快速记录", FontSize = 24, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0,0,0,14) });
        kind.HorizontalAlignment = HorizontalAlignment.Left;
        kind.MinWidth = 130;
        var shortcut = new ComboBox {ItemsSource = Keys, SelectedItem = current};
        var label = new Label {Content = "全局唤起键  Ctrl + Alt +", Target = shortcut};
        var keys = new StackPanel {Orientation = Orientation.Horizontal, Margin = new Thickness(0,12,0,0)}; keys.Children.Add(label); keys.Children.Add(shortcut);
        shortcut.SelectionChanged += (_,_) => {
            if (shortcut.SelectedItem is not Key next || next == current) return;
            if (changeKey(next)) { current = next; status.Text = "快捷键已保存"; }
            else { shortcut.SelectedItem = current; status.Text = "快捷键不可用，请选择其他组合"; }
        };
        var submit = new Button {Content = "保存并关闭", Padding = new Thickness(16,7,16,7), HorizontalAlignment = HorizontalAlignment.Right};
        submit.Click += async (_,_) => await Submit();
        panel.Children.Add(kind); panel.Children.Add(input); panel.Children.Add(submit); panel.Children.Add(keys); panel.Children.Add(status);
        panel.SetBinding(Panel.BackgroundProperty,new Binding(nameof(Background)) { Source = this });
        Content = panel;
        TextCompositionManager.AddPreviewTextInputStartHandler(input, (_,_) => composing = true);
        TextCompositionManager.AddPreviewTextInputHandler(input, (_,_) => composing = false);
        input.LostKeyboardFocus += (_,_) => composing = false;
        input.PreviewKeyDown += async (_,e) => {
            if (composing || e.Key == Key.ImeProcessed) return;
            if (e.Key == Key.Enter) { e.Handled = true; if (!e.IsRepeat) await Submit(); }
            if (e.Key == Key.Escape && !saving) { e.Handled = true; Hide(); }
        };
        Closing += (_,e) => { if (!shuttingDown) { e.Cancel = true; if (!saving) Hide(); } };
    }
    internal void ShowEditor(bool? darkOverride = null)
    {
        if (input.Text.Length == 0) date = Today();
        bool dark = darkOverride ?? (Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme",1) is int light && light == 0);
        var highContrast = SystemParameters.HighContrast;
        Background = highContrast ? SystemColors.WindowBrush : new SolidColorBrush(dark
            ? Color.FromRgb(40,44,51) : Color.FromRgb(251,248,246));
        Foreground = highContrast ? SystemColors.WindowTextBrush : new SolidColorBrush(dark
            ? Color.FromRgb(249,241,237) : Color.FromRgb(36,50,63));
        var panel = (StackPanel)Content;
        foreach (var label in panel.Children.OfType<StackPanel>().Single().Children.OfType<Label>())
            label.Foreground = Foreground;
        // Standard selectors remain light, solid and legible in either backdrop.
        foreach (var control in panel.Children.OfType<Control>().Concat(
            panel.Children.OfType<StackPanel>().SelectMany(p => p.Children.OfType<ComboBox>()))) {
            if (control is TextBox) continue;
            control.Background = highContrast ? SystemColors.ControlBrush : Brushes.WhiteSmoke;
            control.Foreground = highContrast ? SystemColors.ControlTextBrush : Brushes.Black;
        }
        if (!IsVisible) Show();
        Activate(); input.Focus();
    }
    internal void Shutdown() { shuttingDown = true; Close(); }
    private async Task Submit()
    {
        if (saving || composing || string.IsNullOrWhiteSpace(input.Text)) return;
        saving = true; input.IsReadOnly = true; kind.IsEnabled = false;
        try {
            if (!await save(kind.SelectedIndex == 0 ? "todo" : "note", input.Text.Trim(), id, date)) {
                status.Text = "保存未确认，原文已保留。"; return;
            }
            input.Clear(); id = Guid.NewGuid(); date = Today(); status.Text = ""; Hide();
        } catch (Exception) { status.Text = "保存未确认，可用原记录重试。"; }
        finally { saving = false; input.IsReadOnly = false; kind.IsEnabled = true; }
    }
}
#endif
