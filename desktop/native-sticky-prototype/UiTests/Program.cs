using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Haoduoyu.NativeSticky;

/// <summary>
/// Drives the real widget window with synthetic local data: tabs, the completed fold, +1, "#标签",
/// the capsule, appearance, the status icon, the ⋯ menu and hiding. No website, no persistence.
/// </summary>
internal static class Program
{
    private static int passed;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("FAIL " + label);
        passed++;
        Console.WriteLine("PASS " + label);
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out NativeRect rect);
    [DllImport("user32.dll",EntryPoint="SendMessageW")] private static extern nint Moving(nint hwnd,int message,nint param,ref NativeRect rect);
    [DllImport("user32.dll",EntryPoint="SendMessageW")] private static extern nint SendMessage(nint hwnd,int message,nint param,nint data);
    private static void FinishMove(Window window)
    {
        var handle=new WindowInteropHelper(window).Handle;
        if(!GetWindowRect(handle,out var rect))throw new InvalidOperationException("No window rect");
        Moving(handle,0x0216,0,ref rect);
        SendMessage(handle,0x0232,0,0);
    }

    [STAThread]
    private static int Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var code = 1;
        app.Startup += async (_, _) =>
        {
            try
            {
                await Run();
                code = 0;
                Console.WriteLine($"PASS widget UI checks={passed}; synthetic data, real WPF window");
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { app.Shutdown(code); }
        };
        app.Run();
        return code;
    }

    private static async Task Until(Func<bool> condition, string what)
    {
        for (var tries = 0; tries < 100; tries++)
        {
            if (condition()) return;
            await Task.Delay(50);
        }
        throw new TimeoutException("Widget did not reach: " + what);
    }

    /// <summary>The same path a mouse click takes: a radio button toggles, then Click is raised.</summary>
    private static void Click(ButtonBase button) =>
        typeof(ButtonBase).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(button, null);

    private static void Press(UIElement target, Key key)
    {
        var source = PresentationSource.FromVisual(target) ?? throw new InvalidOperationException("No presentation source.");
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static bool Inside(DependencyObject element, IEnumerable<DependencyObject> containers)
    {
        var set = containers.ToHashSet();
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (set.Contains(current)) return true;
        return false;
    }

    private static Color Ink(GlassTodoView view) => ((SolidColorBrush)view.Resources["InkBrush"]).Color;

    private static async Task Run()
    {
        StickyViewModel.CompletionPause = TimeSpan.Zero;
        var transport = new UiTransport(Today);
        var model = new StickyViewModel(new LocalTodoClient(transport), Today);
        var window = new GlassTodoWindow(model) { Left = 320, Top = 160, WindowStartupLocation = WindowStartupLocation.Manual };
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        await model.RefreshAsync();
        var view = (GlassTodoView)window.Content;
        T Find<T>(string name) where T : class => view.FindName(name) as T ?? throw new InvalidOperationException("No element " + name);
        var rows = Find<ItemsControl>("TodoRows");
        await Until(() => rows.Items.Count == 3, "three open rows");
        view.UpdateLayout();

        // 待办 | 碎碎念: the list and the box follow the tab; the 生活/工作 chip is inside the box.
        var todoScroll = Find<ScrollViewer>("TodoScroll");
        var noteScroll = Find<ScrollViewer>("NoteScroll");
        var hint = Find<TextBlock>("InputHint");
        var chip = Find<Button>("CategoryChip");
        Check(todoScroll.IsVisible && !noteScroll.IsVisible && hint.Text == "待办…" && !chip.IsVisible, "the widget opens on 待办 with a two-character hint");
        Click(Find<RadioButton>("NoteTab"));
        await Until(() => noteScroll.IsVisible, "碎碎念 tab");
        Check(model.NotesTab && !todoScroll.IsVisible && Find<ItemsControl>("NoteRows").Items.Count == 2 && hint.Text == "记一句…" && chip.IsVisible,
            "the 碎碎念 tab lists today's notes; the box records a note");
        Click(chip);
        Check(model.CategoryLabel == "工作" && model.NoteWork, "one tap on the chip switches to 工作, without opening a panel");
        Click(chip);
        Check(model.CategoryLabel == "生活", "another tap switches back to 生活");
        Click(Find<RadioButton>("TodoTab"));
        await Until(() => todoScroll.IsVisible, "back to 待办");

        // Completed todos fold into one quiet line at the end of the list.
        var fold = Find<Button>("CompletedToggle");
        var completedRows = Find<ItemsControl>("CompletedRows");
        Check(fold.IsVisible && !completedRows.IsVisible && completedRows.Items.Count == 1, "completed todos fold into one line, closed by default");
        Click(fold);
        await Until(() => completedRows.IsVisible, "fold opens");
        Click(fold);
        await Until(() => !completedRows.IsVisible, "fold closes");

        // Tallies and +1 share one right-aligned column; +1 only where the tally can grow.
        view.UpdateLayout();
        DependencyObject RowOf(string text) => rows.ItemContainerGenerator.ContainerFromItem(rows.Items.Cast<NativeTodo>().First(row => row.Text == text))
            ?? throw new InvalidOperationException("No row " + text);
        Button PlusOf(string text) => Descendants<Button>(RowOf(text)).Single(button => Equals(button.Content, "+1"));
        TextBlock TallyOf(string text, string tally) => Descendants<TextBlock>(RowOf(text)).Single(block => block.Text == tally);
        Check(PlusOf("给绿植浇水").IsVisible && !PlusOf("喝水").IsVisible && !PlusOf("整理阅读笔记").IsVisible, "+1 shows only where the tally can grow");
        double RightEdge(FrameworkElement element) => element.TransformToAncestor(view).Transform(new Point(element.ActualWidth, 0)).X;
        Check(Math.Abs(RightEdge(TallyOf("给绿植浇水", "2/∞")) - RightEdge(TallyOf("喝水", "8/8"))) < .5, "tallies line up in one column");
        Click(PlusOf("给绿植浇水"));
        await Until(() => rows.Items.Cast<NativeTodo>().Any(row => row.TallyLabel == "3/∞"), "+1 recorded");
        Check(transport.Calls.Count(call => call.Method == "POST" && call.Path.EndsWith("/count", StringComparison.Ordinal)) == 1, "+1 writes once through the shared local API");

        // Clicking/focusing the note box opens all common labels below the input, sorted by frequency, with multi-select, #search/create, and Esc dismissal.
        Click(Find<RadioButton>("NoteTab"));
        await Until(() => model.Labels.Count == 3, "labels for #");
        var box = Find<TextBox>("DraftBox");
        var tags = Find<Popup>("TagPopup");
        var tagList = Find<ListBox>("TagList");
        var selectedBar = Find<ItemsControl>("SelectedTagsBar");
        Check(tags.Placement == PlacementMode.Bottom, "tag picker opens below the composer");
        Check(!selectedBar.IsVisible, "no selected tag chips are shown before selection");
        box.Focus();
        view.OpenTagPicker();
        await Until(() => tags.IsOpen, "all common labels open on focus");
        Check(tagList.Items.Cast<TagSuggestionItem>().Select(i => i.Name).SequenceEqual(new[] { "散步", "想法", "想法池" }),
            "all common labels are listed sorted by frequency descending");
        box.Text = "#想";
        box.CaretIndex = box.Text.Length;
        view.UpdateTagSuggestions();
        await Until(() => tags.IsOpen, "tag suggestions for #想");
        Check(tagList.Items.Cast<TagSuggestionItem>().Select(i => i.Name).SequenceEqual(new[] { "想法", "想法池", "想" }) &&
            tagList.Items.Cast<TagSuggestionItem>().Last().IsCreate && tagList.SelectedIndex == 0,
            "matching existing labels and create option are offered");
        Press(box, Key.Down);
        Check(tagList.SelectedIndex == 1, "the down arrow moves the choice");
        Press(box, Key.Return);
        await Until(() => model.SelectedNoteLabels.SequenceEqual(new[] { "想法池" }), "Enter selects tag into chips");
        Check(box.Text == "" && tags.IsOpen && selectedBar.IsVisible, "selecting a tag strips #query, keeps picker open for multi-select, and shows selected chip");
        box.Text = "#新标签";
        box.CaretIndex = box.Text.Length;
        view.UpdateTagSuggestions();
        var createItem = tagList.Items.Cast<TagSuggestionItem>().Single();
        Check(createItem.IsCreate && createItem.Name == "新标签", "unknown #query offers create option");
        await view.PickTagItemAsync(createItem);
        await Until(() => model.SelectedNoteLabels.SequenceEqual(new[] { "想法池", "新标签" }), "new label created and selected");
        Press(box, Key.Escape);
        Check(!tags.IsOpen && selectedBar.IsVisible, "Esc closes tag picker while keeping selected chips");
        box.Text = "好主意";
        box.CaretIndex = box.Text.Length;
        Press(box, Key.Return);
        await Until(() => transport.Calls.Any(call => call.Method == "PUT"), "note saved");
        var put = transport.Calls.Last(call => call.Method == "PUT").Body!.Value;
        Check(put.GetProperty("text").GetString() == "好主意" && put.GetProperty("category").GetString() == "life" &&
            put.GetProperty("labels").EnumerateArray().Select(label => label.GetString()).SequenceEqual(new[] { "生活", "想法池", "新标签" }),
            "all selected tags are saved as labels and cleared after save");
        await Until(() => box.Text.Length == 0 && !model.HasSelectedNoteLabels && Find<ItemsControl>("NoteRows").Items.Count == 3, "note joins today's list");
        // Real mouse press on TagList keeps DraftBox focused and TagPopup open; clicking blank area closes TagPopup.
        box.Focus();
        view.OpenTagPicker();
        await Until(() => tags.IsOpen, "tag picker reopened for mouse/blur check");
        var downEvent = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
        tagList.RaiseEvent(downEvent);
        Check(downEvent.Handled && tags.IsOpen, "clicking inside TagList handles press without dismissing TagPopup");
        var blankDown = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent };
        Find<Border>("Surface").RaiseEvent(blankDown);
        Check(!tags.IsOpen, "clicking blank area closes TagPopup");

        // Controllable-delay async label creation (each case uses a unique non-prefix-matching name):
        // 1) continuing to type after #甲异步 & duplicate confirmation: edit revision blocks stale callback
        box.Focus();
        box.Text = "正文 #甲异步";
        box.CaretIndex = box.Text.Length;
        view.UpdateTagSuggestions();
        Check(tagList.Items.Cast<TagSuggestionItem>().Single() is { Name: "甲异步", IsCreate: true },
            "unique #甲异步 offers only IsCreate item");
        var gate1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.LabelCreateGate = gate1;
        transport.LabelCreateEntered = entered1;
        var beforeCreateCalls = transport.Calls.Count(c => c.Method == "POST" && c.Path == "/note-entries/labels");
        Press(box, Key.Return);
        await Until(() => entered1.Task.IsCompleted, "create POST for 甲异步 is in-flight");
        Press(box, Key.Return); // duplicate confirmation while in-flight
        box.Text = "正文 #甲异步 后续正文";
        box.CaretIndex = box.Text.Length;
        gate1.SetResult(true);
        await Until(() => model.Labels.Contains("甲异步"), "async label created on server");
        Check(transport.Calls.Count(c => c.Method == "POST" && c.Path == "/note-entries/labels") == beforeCreateCalls + 1,
            "duplicate Enter while create is in-flight sends only one POST");
        Check(box.Text == "正文 #甲异步 后续正文" && !model.SelectedNoteLabels.Contains("甲异步"),
            "continuing to type increments edit revision so stale callback does not alter text or selection");

        // 2) Expanding #甲扩 to #甲扩乙, same-position replacement with same token, and undo: all blocked by edit revision
        foreach (var (name, initial, mutation, label) in new (string, string, Action, string)[]
        {
            ("甲扩", "旧稿 #甲扩", () => { box.Text = "旧稿 #甲扩乙"; box.CaretIndex = box.Text.Length; }, "expanding #甲扩 to #甲扩乙"),
            ("甲同位", "旧稿 #甲同位", () => { box.SelectAll(); box.SelectedText = "新稿 #甲同位 说明"; }, "same-position same-token replacement"),
            ("甲撤销", "旧稿 #甲撤销", () => {
                box.CaretIndex = box.Text.Length;
                box.SelectedText = " 改";
                Check(box.Text == "旧稿 #甲撤销 改" && box.CanUndo, "undo test mutated text and has CanUndo");
                Check(box.Undo() && box.Text == "旧稿 #甲撤销", "Undo restored initial text before async create settled");
            }, "undo restoring text")
        })
        {
            box.Focus();
            box.Text = initial;
            box.CaretIndex = box.Text.Length;
            view.UpdateTagSuggestions();
            Check(tagList.Items.Cast<TagSuggestionItem>().Single() is { IsCreate: true } c && c.Name == name,
                $"unique #{name} offers only IsCreate item");
            var g = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var en = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            transport.LabelCreateGate = g;
            transport.LabelCreateEntered = en;
            Press(box, Key.Return);
            await Until(() => en.Task.IsCompleted, $"create POST for {name} is in-flight");
            mutation();
            var expectedText = box.Text;
            g.SetResult(true);
            await Until(() => model.Labels.Contains(name), $"{name} created on server");
            Check(box.Text == expectedText && !model.SelectedNoteLabels.Contains(name),
                $"{label} increments edit revision so stale callback does not alter text or selection");
        }

        // 3) Unmodified draft + Esc while focused: Labels update must NOT reopen popup;
        //    next normal input event (#独新) without manual UpdateTagSuggestions or CaretIndex reset reopens it with IsCreate
        box.Focus();
        box.Text = "草稿 #乙慢速";
        box.CaretIndex = box.Text.Length;
        view.UpdateTagSuggestions();
        Check(tagList.Items.Cast<TagSuggestionItem>().Single() is { Name: "乙慢速", IsCreate: true },
            "unique #乙慢速 offers only IsCreate item");
        var gate2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.LabelCreateGate = gate2;
        transport.LabelCreateEntered = entered2;
        Press(box, Key.Tab);
        await Until(() => entered2.Task.IsCompleted, "create POST for 乙慢速 is in-flight");
        Press(box, Key.Escape);
        Check(!tags.IsOpen && box.IsKeyboardFocusWithin, "Esc closes popup while keeping DraftBox focused");
        gate2.SetResult(true);
        await Until(() => model.SelectedNoteLabels.Contains("乙慢速"), "unmodified slow label settled while focused");
        Check(!tags.IsOpen && box.Text == "草稿 ",
            "Labels update after Esc does not reopen closed popup even while DraftBox stays focused");
        TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, box, "#独新"));
        await Until(() => tags.IsOpen, "normal text input event (#独新) reopens tag picker after Esc without manual refresh");
        Check(tagList.Items.Cast<TagSuggestionItem>().Single() is { Name: "独新", IsCreate: true },
            "normal text input after Esc shows visible IsCreate item for 独新");
        // Verify IME composition guard: Key.ImeProcessed is ignored while popup is open, and composition end restores normal input.
        Press(box, Key.ImeProcessed);
        Check(tags.IsOpen && !model.SelectedNoteLabels.Contains("独新"),
            "Key.ImeProcessed during composition does not prematurely trigger tag create or submit");
        Press(box, Key.Escape);

        // 4) Create failure keeps #丙失败 in draft and does not select it
        box.Focus();
        box.Text = "保留 #丙失败";
        box.CaretIndex = box.Text.Length;
        view.UpdateTagSuggestions();
        Check(tagList.Items.Cast<TagSuggestionItem>().Single() is { Name: "丙失败", IsCreate: true },
            "unique #丙失败 offers only IsCreate item");
        transport.FailNextLabelCreate = true;
        Press(box, Key.Return);
        await Until(() => !model.Writing && model.Status.Length > 0, "failed label create reported");
        Check(box.Text == "保留 #丙失败" && !model.SelectedNoteLabels.Contains("丙失败"),
            "failed label creation preserves #丙失败 in draft and does not select it");
        // Switching tabs automatically clears transient WidgetFeedback without manual Feedback(""),
        // while keeping the note draft and persistent Problem NoticeIcon intact.
        var feedback = Find<TextBlock>("WidgetFeedback");
        var noticeIcon = Find<Button>("NoticeIcon");
        Check(feedback.IsVisible, "transient feedback is visible after failed label create");
        Click(Find<RadioButton>("TodoTab"));
        await Until(() => todoScroll.IsVisible, "switched to TodoTab to verify transient feedback auto-clear");
        view.UpdateLayout();
        Check(!feedback.IsVisible && noticeIcon.IsVisible,
            "switching tabs auto-clears transient feedback without hiding persistent Problem notice");
        Click(Find<RadioButton>("NoteTab"));
        await Until(() => noteScroll.IsVisible, "returned to NoteTab to verify draft preservation");
        Check(box.Text == "保留 #丙失败", "note draft is preserved across tab switch");
        await model.RefreshAsync();

        // Long-list real WPF Popup near bottom of work area: visible bounds, mouse wheel, scrollbar press, keyboard to last item, last item click, draft kept.
        transport.ExtraLabels = Enumerable.Range(1, 15).Select(i => $"长列表{i:D2}").ToArray();
        await model.LoadLabelsAsync();
        var prevTop = window.Top;
        var popupWorkArea = SystemParameters.WorkArea;
        window.Top = Math.Max(popupWorkArea.Top, popupWorkArea.Bottom - window.Height - 8);
        box.Focus();
        box.Text = "长列表保留草稿";
        box.CaretIndex = box.Text.Length;
        view.OpenTagPicker();
        await Until(() => tags.IsOpen && tagList.Items.Count >= 15, "long-list real Popup opened");
        view.UpdateLayout();
        var panel = Find<Border>("TagPanel");
        var dpi = VisualTreeHelper.GetDpi(panel);
        var panelTopLeft = panel.PointToScreen(new Point(0, 0));
        var panelBottom = panelTopLeft.Y / dpi.DpiScaleY + panel.ActualHeight;
        var panelTop = panelTopLeft.Y / dpi.DpiScaleY;
        Check(panelTop >= popupWorkArea.Top - 2 && panelBottom <= popupWorkArea.Bottom + 2,
            $"real Popup stays within work area near bottom edge (top={panelTop:F1}, bottom={panelBottom:F1}, work={popupWorkArea.Top:F1}..{popupWorkArea.Bottom:F1})");
        var scrollViewer = Descendants<ScrollViewer>(tagList).First();
        Check(scrollViewer.ScrollableHeight > 0, "long-list TagList is scrollable");
        var wheelEvent = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.MouseWheelEvent };
        scrollViewer.RaiseEvent(wheelEvent);
        view.UpdateLayout();
        Check(scrollViewer.VerticalOffset > 0, "mouse wheel scrolls long-list TagList");
        var vBar = Descendants<ScrollBar>(tagList).First(b => b.Orientation == Orientation.Vertical);
        var vThumb = Descendants<Thumb>(vBar).First();
        var thumbReachedUnhandled = false;
        MouseButtonEventHandler onThumbPreview = (_, e) => thumbReachedUnhandled = !e.Handled;
        vThumb.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, onThumbPreview, handledEventsToo: true);
        try
        {
            vThumb.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        }
        finally { vThumb.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, onThumbPreview); }
        var beforeThumbDrag = scrollViewer.VerticalOffset;
        vThumb.RaiseEvent(new DragDeltaEventArgs(0, 40) { RoutedEvent = Thumb.DragDeltaEvent });
        tagList.UpdateLayout();
        Check(thumbReachedUnhandled && tags.IsOpen && scrollViewer.VerticalOffset > beforeThumbDrag,
            "TagListPressed does not intercept ScrollBar Thumb tunnel, Thumb drag scrolls list, and Popup stays open");
        tagList.SelectedIndex = 0;
        Press(box, Key.Up);
        var lastIndex = tagList.Items.Count - 1;
        var lastItem = (TagSuggestionItem)tagList.Items[lastIndex];
        Check(tagList.SelectedIndex == lastIndex, "keyboard Up from first item reaches last item");
        tagList.ScrollIntoView(lastItem);
        tagList.UpdateLayout();
        var lastContainer = (ListBoxItem)tagList.ItemContainerGenerator.ContainerFromIndex(lastIndex);
        Check(lastContainer is not null, "last item container is realized after scrolling into view");
        var clickLast = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseUpEvent };
        lastContainer!.RaiseEvent(clickLast);
        await Until(() => model.SelectedNoteLabels.Contains(lastItem.Name), "clicking last item container selects it");
        Check(box.Text == "长列表保留草稿",
            "clicking last item container selects it while preserving draft text");
        Press(box, Key.Escape);
        transport.ExtraLabels = [];
        window.Top = prevTop;
        await model.LoadLabelsAsync();

        box.Text = "";
        model.ClearSelectedNoteLabels();
        Click(Find<RadioButton>("TodoTab"));
        await Until(() => todoScroll.IsVisible, "back to 待办");

        // No explanatory words: outside the rows only the date, tab names, counts, the fold line and the short hint.
        view.UpdateLayout();
        var dataLists = new DependencyObject[] { rows, completedRows, Find<ItemsControl>("NoteRows") };
        var words = Descendants<TextBlock>(Find<Border>("Surface")).Where(block => block.IsVisible && block.Text.Length > 0 && !Inside(block, dataLists))
            .Select(block => block.Text).ToArray();
        var long_ = words.Where(text => text.Length > 4 && text != model.DateLabel).ToArray();
        Check(long_.Length == 0, "no sentences in the widget: " + string.Join(" | ", words));
        Check(!words.Any(text => new[] { "还剩", "添加今天", "已保存", "随手记", "主窗口" }.Any(old => text.Contains(old, StringComparison.Ordinal))),
            "none of the 3.4 guidance text is left");

        // The status icon: none when all is well; a cloud when offline, explained only on hover.
        var notice = Find<Button>("NoticeIcon");
        Check(!notice.IsVisible, "no status icon when all is well");
        window.SetOffline(true);
        view.UpdateLayout();
        Check(notice.IsVisible && Equals(notice.ToolTip, StickyViewModel.OfflineHint), "offline shows a small icon with the detail as a tooltip");
        window.SetOffline(false);
        view.UpdateLayout();
        Check(!notice.IsVisible, "the icon goes away when back online");

        // Pin.
        var pin = Find<Button>("Pin");
        Click(pin);
        Check(window.Topmost && Equals(pin.Content, ""), "pinning keeps the widget on top and fills the pin");
        Click(pin);
        Check(!window.Topmost && Equals(pin.Content, ""), "unpinning restores the outline pin");

        // "—": fold into the capsule in place, keeping the top-right corner; a click opens it again.
        view.UpdateLayout();
        var right = window.Left + window.ActualWidth;
        var top = window.Top;
        var size = new Size(window.ActualWidth, window.ActualHeight);
        Click(Find<Button>("CollapseButton"));
        await Until(() => window.Collapsed && window.ActualHeight < 40, "capsule");
        var capsule = Find<Border>("Capsule");
        Check(capsule.IsVisible && !Find<Border>("Surface").IsVisible && window.ActualWidth is >= 64 and < 160 &&
            Math.Abs(window.Left + window.ActualWidth - right) <= 1.5 && Math.Abs(window.Top - top) <= 1.5,
            $"the widget folds into a small capsule at its top-right corner ({window.Left},{window.Top} {window.ActualWidth}x{window.ActualHeight})");
        Check(model.CapsuleLabel == $"{Today.Month}/{Today.Day} · 3", "the capsule shows date · remaining");
        var scale = PresentationSource.FromVisual(window)!.CompositionTarget!.TransformToDevice.M11;
        Check(Math.Abs(window.ExpandedPixels.Width - size.Width * scale) <= 2 && Math.Abs(window.ExpandedPixels.Height - size.Height * scale) <= 2,
            "the folded widget remembers the size to open to");
        capsule.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
        await Until(() => !window.Collapsed && window.ActualHeight > 300, "expanded by a click");
        Check(Math.Abs(window.ActualWidth - size.Width) <= 1.5 && Math.Abs(window.ActualHeight - size.Height) <= 1.5 &&
            Math.Abs(window.Left + window.ActualWidth - right) <= 1.5 && Math.Abs(window.Top - top) <= 1.5 && Find<Border>("Surface").IsVisible,
            "a click on the capsule opens the widget where it was, at its size");
        Click(Find<Button>("CollapseButton"));
        await Until(() => window.Collapsed, "capsule again");
        capsule.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(capsule)!, 0, Key.Return) { RoutedEvent = Keyboard.KeyDownEvent });
        await Until(() => !window.Collapsed && window.ActualHeight > 300, "expanded by Enter");
        Check(true, "Enter on the capsule opens the widget");

        // Appearance: dark and light palettes; high contrast uses the system colours.
        window.SetAppearance(WidgetAppearance.Dark);
        Check(Ink(view) == (Color)ColorConverter.ConvertFromString("#FAFCFB"), "dark appearance uses the dark palette");
        window.SetAppearance(WidgetAppearance.Light);
        Check(Ink(view) == (Color)ColorConverter.ConvertFromString("#24323F") &&
            ((SolidColorBrush)view.Resources["SurfaceBrush"]).Color.A == (window.AcrylicRequestAccepted ? 0x16 : 0xFF),
            "light appearance uses the light palette; the surface is translucent only on real acrylic");
        view.SetSurface(acrylic: false, highContrast: true);
        Check(Ink(view) == SystemColors.WindowTextColor, "high contrast uses system colours");
        view.SetSurface(window.AcrylicRequestAccepted, highContrast: false, dark: false);

        // Recording: clock, level bar, pause and the limit reminder fit the narrowest widget; the choice stays until it is saved.
        var pauses = 0;
        view.EnableRecorder(() => Task.CompletedTask, () => { }, _ => Task.CompletedTask, _ => Task.CompletedTask, () => { pauses++; return Task.CompletedTask; });
        var clock = Find<TextBlock>("RecordingClock");
        var meter = Find<Border>("RecordingMeter");
        var pause = Find<Button>("PauseRecording");
        var reminder = Find<TextBlock>("RecordingHint");
        var choice = Find<StackPanel>("RecordingChoice");
        Check(!pause.IsVisible && !meter.IsVisible && !choice.IsVisible, "no recording controls before a recording");
        window.Width = window.MinWidth;
        view.RecorderState(true, false, TimeSpan.FromSeconds(12), "录音中", hint: "超过 30 分钟，只能存成长录音");
        view.RecorderLevel(.5);
        view.UpdateLayout();
        Check(clock.Text == "● 00:12" && pause.IsVisible && meter.IsVisible && meter.ActualWidth > 20 && reminder.IsVisible &&
            Find<ScaleTransform>("RecordingLevelScale").ScaleX == .5, "a recording shows its clock, level, pause button and limit reminder");
        Check(RightEdge(Find<Button>("More")) <= view.ActualWidth && clock.TransformToAncestor(view).Transform(new Point(0, 0)).X >= 0,
            "the recording header fits the narrowest widget");
        Click(pause);
        view.RecorderState(true, false, TimeSpan.FromSeconds(12), "已暂停", paused: true);
        view.UpdateLayout();
        Check(pauses == 1 && clock.Text == "暂停 00:12" && Equals(pause.ToolTip, "继续录音") && !meter.IsVisible && !reminder.IsVisible,
            "a paused recording says so and offers to continue");
        view.RecorderState(false, false, TimeSpan.Zero, "已存本机 · 待归类");
        var chosen = new List<string>();
        view.OfferRecordingChoice(false, kind => { chosen.Add(kind); return Task.FromResult(kind == "later" ? (false, "没存成") : (true, "已存成长录音")); });
        view.UpdateLayout();
        Check(!pause.IsVisible && choice.IsVisible && !Find<Button>("ChooseDiary").IsEnabled && Find<Button>("ChooseLong").IsEnabled,
            "over 30 minutes only 长录音 is offered");
        Click(Find<Button>("ChooseLater"));
        await Until(() => choice.IsEnabled, "failed choice settled");
        Check(choice.IsVisible && Find<TextBlock>("WidgetFeedback").Text == "没存成", "a choice that was not saved can be made again");
        Click(Find<Button>("ChooseLong"));
        await Until(() => !choice.IsVisible, "saved choice closes");
        Check(chosen.SequenceEqual(new[] { "later", "long" }), "each press asks once");
        view.RecorderState(false, false, TimeSpan.Zero, "可以录音");
        view.Feedback("");
        window.Width = size.Width;

        var work=SystemParameters.WorkArea;
        window.Left=work.Left+6; window.Top=work.Top+6; FinishMove(window);
        Check(window.Corner==WidgetCorner.TopLeft && window.AutoSnapped && !window.CornerLocked,"drag snaps without locking");
        window.Left+=70; window.Top+=70; FinishMove(window);
        Check(window.Corner==WidgetCorner.Free && !window.AutoSnapped,"drag away from the snapped corner");
        window.ChooseCorner(WidgetCorner.TopRight);
        Check(window.CornerLocked && !window.AutoSnapped,"explicit corner choice locks");
        window.ChooseCorner(WidgetCorner.Free);

        // ⋯: appearance choices and 隐藏挂件.
        var menu = Find<Popup>("MoreMenu");
        Click(Find<Button>("More"));
        await Until(() => menu.IsOpen, "⋯ menu");
        var desktopChoice=Find<CheckBox>("DesktopChoice");
        await Until(()=>Descendants<ContentPresenter>(desktopChoice).Any(label=>label.IsVisible && label.ActualWidth>20 &&
            Equals(label.Content,"待在桌面层")),"visible desktop-layer menu label");
        Check(Find<TextBlock>("CheckLight").Visibility == Visibility.Visible && Find<TextBlock>("CheckDark").Visibility != Visibility.Visible,
            "the menu marks the current appearance");
        Click(Find<Button>("AppearanceDark"));
        await Until(() => window.Appearance == WidgetAppearance.Dark && !menu.IsOpen, "dark from the menu");
        Click(Find<Button>("More"));
        await Until(() => menu.IsOpen, "⋯ menu again");
        Click(Find<Button>("HideWidget"));
        await Until(() => closed, "hidden");
        Check(closed, "隐藏挂件 closes the widget window");
        await CheckRemarkClose(false);
        await CheckRemarkClose(true);
    }
    private static async Task CheckRemarkClose(bool discard)
    {
        var model=new StickyViewModel(new LocalTodoClient(new UiTransport(Today)),Today);
        var window=new GlassTodoWindow(model);
        bool closed=false;
        window.Closed+=(_,_)=>closed=true;
        window.Show();
        await model.RefreshAsync();
        var view=(GlassTodoView)window.Content;
        bool online=false;
        string? confirmed=null;
        view.EnableInlineNotes("",_=>true,_=>Task.FromResult(true),async (row,text)=>{
            await Task.Yield();
            if(!online)return null;
            confirmed=text;
            return row.Version+1;
        });
        var rows=(ItemsControl)view.FindName("TodoRows");
        rows.UpdateLayout();
        var item=rows.Items.Cast<NativeTodo>().Single(row=>row.Text=="整理阅读笔记");
        var container=rows.ItemContainerGenerator.ContainerFromItem(item) ?? throw new InvalidOperationException("Missing synthetic todo row");
        Click(Descendants<Button>(container).Single(button=>button.Name=="Label"));
        var remark=(TextBox)view.FindName("TodoRemark");
        remark.Focus();
        remark.Text="断网时编辑的合成备注";
        async Task Attempt(string action,bool expectFailure=false)
        {
            // Closing opens a modal dispatcher loop. Drive its real buttons inside that loop.
            var interaction=window.Dispatcher.InvokeAsync<Task>(async ()=>{
                var dialog=window.OwnedWindows.OfType<Window>().Single(w=>w.Title=="待办备注尚未保存");
                try {
                    Button Choice(string label)=>Descendants<Button>(dialog).Single(b=>Equals(b.Content,label));
                    Click(Choice(action));
                    if(expectFailure){
                        await Until(()=>Choice("保存").IsEnabled && Descendants<TextBlock>(dialog).Any(t=>t.Text.StartsWith("网站未确认保存")),"failed save leaves choices open");
                        Click(Choice("取消"));
                    }
                    await Until(()=>!dialog.IsVisible,"remark close decision");
                }finally {if(dialog.IsVisible)dialog.Close();}
            },System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.Close();
            await interaction.Task.Unwrap();
        }
        await Attempt("保存",expectFailure:true);
        Check(window.IsVisible && remark.Text=="断网时编辑的合成备注" && view.UnsavedRemark,"failed save and cancel retain original text");
        if(!discard)online=true;
        await Attempt(discard?"放弃":"保存");
        await Until(()=>closed,"widget closed after "+(discard?"discard":"save"));
        Check(discard?confirmed==null:confirmed=="断网时编辑的合成备注","discard leaves website untouched and save receives confirmation");
    }

}

/// <summary>A synthetic local API: three open todos (plain, open tally, full tally), one done, two notes, three labels.</summary>
internal sealed class UiTransport(DateOnly today) : ILocalTodoTransport
{
    private readonly string day = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    private string tally = "2/∞ 次";
    private long countedVersion = 3;
    public string WorkspaceToken => "synthetic-ui-test";
    public List<(string Path, string Method, JsonElement? Body)> Calls { get; } = [];
    public TaskCompletionSource<bool>? LabelCreateGate { get; set; }
    public TaskCompletionSource<bool>? LabelCreateEntered { get; set; }
    public bool FailNextLabelCreate { get; set; }
    public string[] ExtraLabels { get; set; } = [];

    private object Row(string id, string text, bool completed, long version, string note) =>
        new { id = "81000000-0000-4000-8000-00000000000" + id, date = day, text, completed, version, deleted_at = (string?)null, note };
    private object Note(string id, string category, string text, string time) =>
        new { id = "83000000-0000-4000-8000-00000000000" + id, category, date = day, text, version = 1, created_at = day + "T" + time + ":00.000Z", deleted_at = (string?)null };

    public async Task<JsonElement> CallAsync(string path, string method, JsonElement? body, CancellationToken cancellation)
    {
        Calls.Add((path, method, body));
        if (method == "POST" && path == "/note-entries/labels")
        {
            LabelCreateEntered?.TrySetResult(true);
            LabelCreateEntered = null;
            if (LabelCreateGate is { } gate)
            {
                LabelCreateGate = null;
                await gate.Task;
            }
            if (FailNextLabelCreate)
            {
                FailNextLabelCreate = false;
                throw new LocalTodoApiException("NOTES_LIMIT", localNotSaved: true);
            }
            return JsonSerializer.SerializeToElement(new { name = body!.Value.GetProperty("name").GetString(), created_at = DateTime.UtcNow.ToString("O") });
        }
        object reply = (method, path) switch
        {
            ("GET", "/note-entries/labels") => new { labels = new[] { new { name = "想法池", count = 1 }, new { name = "想法", count = 2 }, new { name = "散步", count = 5 } }
                .Concat(ExtraLabels.Select(name => new { name, count = 0 })).ToArray(), archived_labels = Array.Empty<object>() },
            ("GET", _) when path == "/note-entries?date=" + day + "&category=life" => new { date = day, category = "life", entries = new[] { Note("1", "life", "地铁上读完那篇长文", "00:42") } },
            ("GET", _) when path == "/note-entries?date=" + day + "&category=work" => new { date = day, category = "work", entries = new[] { Note("2", "work", "选题会：下周先做城市骑行", "02:15") } },
            ("GET", _) when path == "/todos?date=" + day => new { date = day, today = day, items = new[] {
                Row("1", "整理阅读笔记", false, 1, ""), Row("2", "给绿植浇水", false, countedVersion, tally),
                Row("3", "喝水", false, 1, "8/8 次"), Row("4", "取快递", true, 2, "") } },
            ("POST", _) when path.EndsWith("/count", StringComparison.Ordinal) => Count(),
            ("PUT", _) => new { id = path["/note-entries/".Length..], version = 1, text = body!.Value.GetProperty("text").GetString(),
                category = body.Value.GetProperty("category").GetString(), created_at = DateTime.UtcNow.ToString("O") },
            _ => throw new InvalidOperationException("Unexpected widget call " + method + " " + path),
        };
        return JsonSerializer.SerializeToElement(reply);
    }

    private object Count()
    {
        tally = "3/∞ 次";
        countedVersion++;
        return Row("2", "给绿植浇水", false, countedVersion, tally);
    }
}
