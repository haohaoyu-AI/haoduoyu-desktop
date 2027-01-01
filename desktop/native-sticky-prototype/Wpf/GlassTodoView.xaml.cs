using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Haoduoyu.NativeSticky;

public sealed record TagSuggestionItem(string Name, bool Selected, bool IsCreate = false)
{
    public string Display => IsCreate ? "+ 新建 #" + Name : "#" + Name;
}

public partial class GlassTodoView : UserControl
{
    private bool imeComposing;
    private bool strippingHashToken;
    private bool tagPickerDismissed;
    private long noteDraftEpoch;
    private long draftEditRevision;
    private readonly HashSet<string> creatingLabels = new(StringComparer.OrdinalIgnoreCase);
    private Window? hostWindow;
    public StickyViewModel Model { get; }
    /// <summary>「隐藏挂件」 in the ⋯ menu.</summary>
    public event EventHandler? CloseRequested;
    /// <summary>The "—" button: fold into the capsule in place.</summary>
    public event EventHandler? CollapseRequested;
    /// <summary>A mouse press on the capsule: the window decides between a drag and a click.</summary>
    public event EventHandler<MouseButtonEventArgs>? CapsulePressed;
    /// <summary>Enter or Space on the capsule.</summary>
    public event EventHandler? ExpandRequested;
    public event EventHandler<NativeTodo?>? OpenRequested;
    public string AnimationTag => SystemParameters.ClientAreaAnimation ? "animate" : "";
    public bool Collapsed { get; private set; }
    /// <summary>没被「请到主窗口登录」盖住，按钮和提示看得见。</summary>
    public bool TakesInput => LoginPrompt.Visibility != Visibility.Visible;

    public GlassTodoView(StickyViewModel model)
    {
        Model = model;
        InitializeComponent();
        DataContext = model;
        LoginPrompt.Click+=(_,_)=>OpenRequested?.Invoke(this,null);
        Loaded += (_, _) => {
            model.PropertyChanged += ModelChanged;
            hostWindow = Window.GetWindow(this);
            if (hostWindow is not null)
            {
                hostWindow.Deactivated += HostDeactivated;
                hostWindow.PreviewMouseDown += HostPreviewMouseDown;
            }
            UpdateHints();
        };
        feedbackTimer.Tick+=(_,_)=>Feedback("");
        Unloaded += (_, _) => {
            model.PropertyChanged -= ModelChanged;
            if (hostWindow is not null)
            {
                hostWindow.Deactivated -= HostDeactivated;
                hostWindow.PreviewMouseDown -= HostPreviewMouseDown;
                hostWindow = null;
            }
            feedbackTimer.Stop();
        };
        TextCompositionManager.AddPreviewTextInputStartHandler(DraftBox, (_, _) => imeComposing = true);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(DraftBox, (_, e) => imeComposing = !string.IsNullOrEmpty(e.TextComposition?.CompositionText));
        TextCompositionManager.AddPreviewTextInputHandler(DraftBox, (_, _) => imeComposing = false);
        DraftBox.TextChanged += (_, _) => {
            UpdateHints();
            if (!strippingHashToken)
            {
                draftEditRevision++;
                if (Model.NotesTab && string.IsNullOrEmpty(DraftBox.Text))
                    noteDraftEpoch++;
            }
            if (!imeComposing)
            {
                var hasHash = NoteTags.ActiveQuery(DraftBox.Text, DraftBox.CaretIndex) is not null;
                if (hasHash) tagPickerDismissed = false;
                if (TagPopup.IsOpen || hasHash) UpdateTagSuggestions();
            }
        };
        DraftBox.SelectionChanged += (_, _) => { if (!imeComposing && TagPopup.IsOpen) UpdateTagSuggestions(); };
        DraftBox.GotKeyboardFocus += (_, _) => { if (Model.NotesTab) { tagPickerDismissed = false; OpenTagPicker(); } };
        DraftBox.PreviewMouseLeftButtonDown += (_, _) => { if (Model.NotesTab) { tagPickerDismissed = false; OpenTagPicker(); } };
        DraftBox.PreviewKeyDown += DraftKeyDown;
        DraftBox.LostKeyboardFocus += (_, e) => {
            imeComposing = false;
            if (e.NewFocus is DependencyObject next && (TagPanel.IsAncestorOf(next) || Composer.IsAncestorOf(next) || SelectedTagsBar.IsAncestorOf(next)))
                return;
            TagPopup.IsOpen = false;
        };
        Capsule.MouseLeftButtonDown += (_, e) => { e.Handled = true; CapsulePressed?.Invoke(this, e); };
        Capsule.KeyDown += (_, e) => {
            if (e.Key is not (Key.Return or Key.Space)) return;
            e.Handled = true; ExpandRequested?.Invoke(this, EventArgs.Empty);
        };
        MoreMenuPanel.KeyDown += (_, e) => { if (e.Key == Key.Escape) { MoreMenu.IsOpen = false; More.Focus(); e.Handled = true; } };
        UpdateMode();
        UpdateHints();
    }

    private void HostDeactivated(object? sender, EventArgs e) => TagPopup.IsOpen = false;
    private void HostPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!TagPopup.IsOpen) return;
        if (e.OriginalSource is DependencyObject source &&
            (Composer.IsAncestorOf(source) || TagPanel.IsAncestorOf(source) || SelectedTagsBar.IsAncestorOf(source)))
            return;
        tagPickerDismissed = true;
        TagPopup.IsOpen = false;
    }

    public event EventHandler? ReviewRequested;
    private void NoticeClicked(object sender, RoutedEventArgs e)
    {
        if (Model.Notice == WidgetNotice.Review) ReviewRequested?.Invoke(this, EventArgs.Empty);
        else OpenRequested?.Invoke(this, null);
    }

    private NativeTodo? editing;
    private Func<NativeTodo,string,Task<long?>>? saveRemark;
    private readonly SemaphoreSlim remarkGate=new(1);
    private bool confirmingRemarkClose;
    private readonly System.Windows.Threading.DispatcherTimer feedbackTimer=new(){Interval=TimeSpan.FromSeconds(5)};
    public bool UnsavedRemark=>editing!=null && TodoRemark.Text!=(editing.Note??"");
    public bool UnsavedQuickNote {get;private set;}

    private void PlaceEditor(ContentControl slot)
    {
        if(slot.Content==InlineEditor)return;
        if(InlineEditor.Parent is Panel panel)panel.Children.Remove(InlineEditor);
        if(InlineEditor.Parent is ContentControl previous)previous.Content=null;
        slot.Content=InlineEditor;
    }
    /// <summary>Closing the editor gives the row back its green note line.</summary>
    private void CloseEditor()
    {
        InlineEditor.Visibility=Visibility.Collapsed;
        if(InlineEditor.Parent is ContentControl slot)slot.Content=null;
        editing=null;
    }
    private void DetailLoaded(object sender,RoutedEventArgs e)
    {
        if(sender is ContentControl {DataContext:NativeTodo row} slot && editing?.Id==row.Id)PlaceEditor(slot);
    }
    internal bool ConfirmRemarkClose(Window owner)
    {
        if(confirmingRemarkClose)return false;
        var panel=new StackPanel {Margin=new Thickness(18)};
        var status=new TextBlock {Text="这条待办备注有未保存的修改。",TextWrapping=TextWrapping.Wrap};
        panel.Children.Add(status);
        var actions=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
        panel.Children.Add(actions);
        var dialog=new Window {Owner=owner,Title="待办备注尚未保存",Content=panel,Width=340,SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false};
        Button Add(string label){
            var button=new Button {Content=label,MinWidth=68,Padding=new Thickness(8,4,8,4),Margin=new Thickness(4,0,0,0)};
            actions.Children.Add(button);
            return button;
        }
        var save=Add("保存");
        var discard=Add("放弃");
        var cancel=Add("取消");
        cancel.IsCancel=true;
        dialog.ContentRendered+=(_,_)=>cancel.Focus();
        save.Click+=async (_,_)=>{
            actions.IsEnabled=false;
            status.Text="正在保存备注…";
            bool saved=await CommitRemark(fromCloseDialog:true);
            if(!dialog.IsVisible)return;
            if(saved && !UnsavedRemark){dialog.DialogResult=true;return;}
            status.Text="网站未确认保存。可重试、放弃本次修改，或取消关闭以保留原文。";
            actions.IsEnabled=true;
            cancel.Focus();
        };
        discard.Click+=(_,_)=>{
            CloseEditor();
            dialog.DialogResult=true;
        };
        confirmingRemarkClose=true;
        try {return dialog.ShowDialog()==true;}
        finally {confirmingRemarkClose=false;}
    }

    private async Task<bool> CommitRemark(bool fromCloseDialog=false)
    {
        await remarkGate.WaitAsync();
        try {
            if(confirmingRemarkClose && !fromCloseDialog)return false;
            if(editing==null || !UnsavedRemark || saveRemark==null)return true;
            var row=editing;
            var text=TodoRemark.Text;
            var version=await saveRemark(row,text);
            if(editing?.Id!=row.Id)return false;
            if(version==null){RemarkStatus.Text="网站尚未确认，备注原文保留。";return false;}
            editing=row with {Note=text,Version=version.Value};
            RemarkStatus.Text="";
            return true;
        } catch(Exception){RemarkStatus.Text="网站暂不可用，备注原文保留。";return false;}
        finally {remarkGate.Release();}
    }
    private async void OpenClicked(object sender,RoutedEventArgs e)
    {
        if((sender as FrameworkElement)?.DataContext is NativeTodo row && saveRemark!=null){
            if(!await CommitRemark())return;
            if(editing?.Id==row.Id && InlineEditor.IsVisible){CloseEditor();return;}
            if(sender is not Button {Parent:Grid grid} || grid.Children.OfType<ContentControl>().FirstOrDefault(x=>x.Name=="Details") is not {} slot)return;
            editing=row;RemarkStatus.Text="";PlaceEditor(slot);TodoRemark.Text=row.Note??"";
            InlineEditor.Visibility=Visibility.Visible;TodoRemark.Focus();
        } else OpenRequested?.Invoke(this,(sender as FrameworkElement)?.DataContext as NativeTodo);
    }
    public void Feedback(string text,bool transient=false)
    {
        feedbackTimer.Stop();
        WidgetFeedback.Text=text;
        WidgetFeedback.Visibility=text.Length==0?Visibility.Collapsed:Visibility.Visible;
        if(transient)feedbackTimer.Start();
    }
    public void FocusNote(){ShowNotes(true);DraftBox.Focus();Keyboard.Focus(DraftBox);}
    private Func<string,Task<bool>>? offlineNote;
    public void EnableInlineNotes(string draft,Func<string,bool> persist,Func<string,Task<bool>> submit,Func<NativeTodo,string,Task<long?>> remark)
    {
        saveRemark=remark;offlineNote=submit;
        Model.RestoreNote(draft);
        Model.PersistNote=text=>{
            bool saved=persist(text);UnsavedQuickNote=!saved;return saved;
        };
        // A website refresh can recreate a row between focus and input. Also settle a
        // changed editor which has already lost keyboard focus during reattachment.
        var deferredSave=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(350)};
        deferredSave.Tick+=async (_,_)=>{
            deferredSave.Stop();
            if(!TodoRemark.IsKeyboardFocusWithin)await CommitRemark();
        };
        TodoRemark.TextChanged+=(_,_)=>{deferredSave.Stop();deferredSave.Start();};
        TodoRemark.LostKeyboardFocus+=async (_,_)=>await CommitRemark();
        RowFocus.Click+=(_,_)=>{if(FocusIdle.IsVisible && editing!=null)RowFocusRequested?.Invoke(editing);};
    }
    private string[] categories=["生活","工作"];
    private Action<string>? saveCategory;
    public void ConfigureTags(string[] tags,string selected,Action<string> persist)
    {
        categories=new[]{"生活"}.Concat(tags.Where(t=>t!="全部")).Distinct().ToArray();
        Model.CategoryLabel=categories.Contains(selected)?selected:"生活";
        saveCategory=persist;
    }
    private void CollapseClicked(object sender, RoutedEventArgs e) => CollapseRequested?.Invoke(this, EventArgs.Empty);
    private void PinClicked(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is GlassTodoWindow window && window.SetDesktopLayer(false)) window.Topmost = !window.Topmost;
    }
    /// <summary>A pinned widget shows a filled pin in the brand accent, so the state is visible at a glance.</summary>
    public void SyncPin(bool pinned)
    {
        Pin.Content = pinned ? "" : "";
        Pin.ToolTip = pinned ? "取消置顶" : "置顶";
        AutomationProperties.SetName(Pin, pinned ? "取消置顶" : "置顶");
        if (pinned) Pin.SetResourceReference(ForegroundProperty, "PinBrush");
        else Pin.ClearValue(ForegroundProperty);
    }

    public void EnableRecorder(Func<Task> toggle,Action settings,Func<Task,Task> speak,Func<string,Task> retry,Func<Task> pause)
    {
        PauseRecording.Click+=async (_,_)=>await pause();
        foreach(var button in new[]{ChooseDiary,ChooseLong,ChooseMore,ChooseLater})
            button.Click+=async (_,_)=>await ChooseRecording((string)button.Tag);
        RecordButton.Visibility=RecordingSettings.Visibility=Visibility.Visible;
        HoldSpeech.Visibility=Visibility.Visible;
        TaskCompletionSource<bool>? release=null;
        HoldSpeech.PreviewMouseLeftButtonDown+=async (_,e)=>{
            e.Handled=true;
            if(release!=null || !HoldSpeech.CaptureMouse())return;
            var held=release=new(TaskCreationOptions.RunContinuationsAsynchronously);
            try{await speak(held.Task);}
            finally{release=null;HoldSpeech.ReleaseMouseCapture();}
        };
        HoldSpeech.PreviewMouseLeftButtonUp+=(_,e)=>{e.Handled=true;HoldSpeech.ReleaseMouseCapture();};
        HoldSpeech.LostMouseCapture+=(_,_)=>release?.TrySetResult(true);
        RetrySpeech.Click+=async (_,_)=>{
            if(speechChoices.Length==1){await retry(speechChoices[0].Id);return;}
            if(speechChoices.Length==0)return;
            var menu=new ContextMenu{PlacementTarget=RetrySpeech,Placement=System.Windows.Controls.Primitives.PlacementMode.Top};
            RetrySpeech.ContextMenu=menu;
            int index=0;
            foreach(var choice in speechChoices){
                var item=new MenuItem{Header=$"{++index}. {choice.Caption}",Tag=choice.Id};
                item.Click+=async (_,_)=>{menu.IsOpen=false;await retry(choice.Id);};
                menu.Items.Add(item);
            }
            menu.IsOpen=true;
        };
        RecordButton.Click+=async (_,_)=>await toggle();
        RecordingSettings.Click+=(_,_)=>{MoreMenu.IsOpen=false;settings();};
    }

    private (string Id,string Caption)[] speechChoices=[];
    public void ShowSpeechRetry((string Id,string Caption)[] choices)
    {
        if(RetrySpeech.ContextMenu is {} menu)menu.IsOpen=false;
        RetrySpeech.ContextMenu=null;
        speechChoices=choices;
        RetrySpeech.Content=choices.Length>1?$"重试 {choices.Length}":"重试";
        RetrySpeech.Visibility=choices.Length>0?Visibility.Visible:Visibility.Collapsed;
    }

    private string lastRecordingStatus="";
    private DateTimeOffset showRecordingStatusUntil;
    /// <summary>recording 包括暂停中。hint 是录音中要一直看得到的时长提醒，没有就是空的。</summary>
    public void RecorderState(bool recording,bool changing,TimeSpan elapsed,string status,bool paused=false,string hint="")
    {
        PauseRecording.Visibility=recording?Visibility.Visible:Visibility.Collapsed;
        PauseRecording.IsEnabled=!changing;
        PauseRecording.Content=paused?"\uE768":"\uE769";
        PauseRecording.ToolTip=paused?"继续录音":"暂停录音";
        AutomationProperties.SetName(PauseRecording,paused?"继续录音":"暂停录音");
        if(!recording || paused)RecorderLevel(null);
        RecordingHint.Text=hint;
        RecordingHint.Visibility=hint.Length>0?Visibility.Visible:Visibility.Collapsed;
        if(recording)HideRecordingChoice();
        RecordButton.IsEnabled=!changing;
        RecordButton.Content=recording?"\uE71A":"\uE720";
        string action=recording?"停止并保存录音":"开始录音";
        AutomationProperties.SetName(RecordButton,action);
        RecordButton.ToolTip=action+" · "+status;
        if(lastRecordingStatus!=status){
            lastRecordingStatus=status;
            showRecordingStatusUntil=DateTimeOffset.UtcNow.AddSeconds(15);
        }
        bool show=recording || status is "上传中" or "转写中" or "正在保存整理结果" ||
            status.Length>0 && status!="可以录音" && DateTimeOffset.UtcNow<showRecordingStatusUntil;
        RecordingClock.Text=recording?$"{(paused?"暂停":"●")} {(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}":status;
        RecordingClock.MaxWidth=110;
        RecordingClock.TextTrimming=TextTrimming.CharacterEllipsis;
        RecordingClock.ToolTip=status;
        RecordingClock.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        DateText.Visibility=show?Visibility.Collapsed:Visibility.Visible;
        CollapseButton.IsEnabled=!recording && !changing;
        if(recording)RecordButton.SetResourceReference(ForegroundProperty,"AccentBrush");
        else RecordButton.ClearValue(ForegroundProperty);
    }

    /// <summary>0 到 1 的音量条，null 时收起。</summary>
    public void RecorderLevel(double? level)
    {
        RecordingMeter.Visibility=level is null?Visibility.Collapsed:Visibility.Visible;
        RecordingLevelScale.ScaleX=Math.Clamp(level??0,0,1);
    }

    private Func<string,Task<(bool Done,string Text)>>? chooseRecording;
    /// <summary>录音停下后在挂件里问存到哪里。没存成时按钮留着，可以再选。</summary>
    public void OfferRecordingChoice(bool diaryAllowed,Func<string,Task<(bool Done,string Text)>> choose)
    {
        chooseRecording=choose;
        ChooseDiary.IsEnabled=diaryAllowed;
        RecordingChoiceText.Text=diaryAllowed?"录音已存本机，存到哪里？":"录音已存本机。超过 30 分钟，只能存成长录音。";
        RecordingChoice.IsEnabled=true;
        RecordingChoice.Visibility=Visibility.Visible;
    }
    public void HideRecordingChoice()
    {
        chooseRecording=null;
        RecordingChoice.Visibility=Visibility.Collapsed;
    }
    private async Task ChooseRecording(string choice)
    {
        if(chooseRecording is not {} choose)return;
        RecordingChoice.IsEnabled=false;
        try{
            var (done,text)=await choose(choice);
            if(chooseRecording!=choose)return;
            if(done)HideRecordingChoice();
            if(text.Length>0)Feedback(text,transient:done);
        }
        finally{RecordingChoice.IsEnabled=true;}
    }

    public void SetVersion(string label) => VersionInfo.Text = label;

    // ⋯ menu
    private void MoreClicked(object sender, RoutedEventArgs e)
    {
        var current = Window.GetWindow(this) is GlassTodoWindow window ? window.Appearance : WidgetAppearance.System;
        CheckSystem.Visibility = current == WidgetAppearance.System ? Visibility.Visible : Visibility.Hidden;
        CheckLight.Visibility = current == WidgetAppearance.Light ? Visibility.Visible : Visibility.Hidden;
        CheckDark.Visibility = current == WidgetAppearance.Dark ? Visibility.Visible : Visibility.Hidden;
        if (Window.GetWindow(this) is GlassTodoWindow placed) {
            syncingCorner=true;
            try { CornerChoice.SelectedIndex=placed.CornerLocked ? (int)placed.Corner : 0; }
            finally { syncingCorner=false; }
            DesktopChoice.IsChecked=placed.DesktopLayer;
        }
        MoreMenu.IsOpen = true;
        _ = Dispatcher.InvokeAsync(() => AppearanceSystem.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }
    private bool syncingCorner;
    private void CornerChanged(object sender, SelectionChangedEventArgs e)
    {
        if(!syncingCorner && CornerChoice.SelectedIndex>=0 && Window.GetWindow(this) is GlassTodoWindow window)window.ChooseCorner((WidgetCorner)CornerChoice.SelectedIndex);
    }
    private void DesktopClicked(object sender, RoutedEventArgs e)
    {
        MoreMenu.IsOpen=false;
        if(Window.GetWindow(this) is GlassTodoWindow window && !window.SetDesktopLayer(DesktopChoice.IsChecked==true))
            MessageBox.Show(window,"Windows 桌面层暂时不可用。","桌面挂件");
    }

    private void ChooseAppearance(WidgetAppearance appearance)
    {
        MoreMenu.IsOpen = false;
        if (Window.GetWindow(this) is GlassTodoWindow window) window.SetAppearance(appearance);
    }
    private void AppearanceSystemClicked(object sender, RoutedEventArgs e) => ChooseAppearance(WidgetAppearance.System);
    private void AppearanceLightClicked(object sender, RoutedEventArgs e) => ChooseAppearance(WidgetAppearance.Light);
    private void AppearanceDarkClicked(object sender, RoutedEventArgs e) => ChooseAppearance(WidgetAppearance.Dark);
    private void HideClicked(object sender, RoutedEventArgs e)
    {
        MoreMenu.IsOpen = false;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    // Tabs, fold and category
    private void TodoTabChecked(object sender, RoutedEventArgs e) { if (Model is not null) { Model.NotesTab = false; UpdateMode(); } }
    private void NoteTabChecked(object sender, RoutedEventArgs e)
    {
        if (Model is null) return;
        Model.NotesTab = true; UpdateMode();
        _ = Model.LoadLabelsAsync(); // fresh labels for "#"
    }
    /// <summary>Switches tabs the way a click does (also used by keyboard shortcuts and tests).</summary>
    public void ShowNotes(bool notes) { if (notes) NoteTab.IsChecked = true; else TodoTab.IsChecked = true; }
    private void UpdateMode()
    {
        if (NoteScroll is null) return;
        var notes = Model.NotesTab;

        TodoScroll.Visibility = notes ? Visibility.Collapsed : Visibility.Visible;
        NoteScroll.Visibility = notes ? Visibility.Visible : Visibility.Collapsed;
        CategoryChip.Visibility = notes ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelectedTagsBar();
        if (feedbackTimer.IsEnabled) Feedback("");
        if (!notes) { noteDraftEpoch++; TagPopup.IsOpen = false; }
    }
    private void UpdateSelectedTagsBar()
    {
        if (SelectedTagsBar is null) return;
        SelectedTagsBar.Visibility = Model.NotesTab && Model.HasSelectedNoteLabels ? Visibility.Visible : Visibility.Collapsed;
    }
    private void RemoveSelectedTagClicked(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is string label)
        {
            Model.RemoveNoteLabel(label);
            UpdateSelectedTagsBar();
            if (TagPopup.IsOpen) UpdateTagSuggestions();
        }
    }
    private void CompletedToggleClicked(object sender, RoutedEventArgs e) => Model.CompletedExpanded = !Model.CompletedExpanded;
    private void CategoryClicked(object sender, RoutedEventArgs e) {
        Model.CategoryLabel=categories[(Array.IndexOf(categories,Model.CategoryLabel)+1)%categories.Length];
        saveCategory?.Invoke(Model.CategoryLabel);
    }

    // The box
    private async void AddClicked(object sender, RoutedEventArgs e) => await SaveDraftAsync();
    private async Task SaveDraftAsync()
    {
        if(!Model.CanInteract && Model.NotesTab && offlineNote!=null && !DraftBox.IsReadOnly && !string.IsNullOrWhiteSpace(Model.Draft)){
            string text=Model.Draft;
            DraftBox.IsReadOnly=true;
            try{if(await offlineNote(text) && Model.NotesTab && Model.Draft==text)Model.Draft="";}
            finally{DraftBox.IsReadOnly=false;}
            return;
        }
        if (!Model.CanInteract || string.IsNullOrWhiteSpace(Model.Draft)) return; // an empty Enter does nothing
        TagPopup.IsOpen = false;
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        if (Model.Date != today && !await Model.ChangeDateAsync(today)) return;
        if (Model.NotesTab) {
            await Model.AddNoteAsync();
            if(Model.Draft.Length==0){
                noteDraftEpoch++;
                NoteScroll.UpdateLayout();
                NoteScroll.ScrollToEnd();
            }
        }
        else {
            await Model.AddAsync();
            if (Model.Status == StickyViewModel.TagNotSavedHint) Feedback(Model.Status,transient:true);
        }
    }
    private async void DraftKeyDown(object sender, KeyEventArgs e)
    {
        if (imeComposing || e.Key == Key.ImeProcessed) return;
        if (TagPopup.IsOpen && TagList.Items.Count > 0)
        {
            var activeHash = NoteTags.ActiveQuery(DraftBox.Text, DraftBox.CaretIndex) is not null;
            switch (e.Key)
            {
                case Key.Down: TagList.SelectedIndex = (TagList.SelectedIndex + 1) % TagList.Items.Count; TagList.ScrollIntoView(TagList.SelectedItem); e.Handled = true; return;
                case Key.Up: TagList.SelectedIndex = (TagList.SelectedIndex + TagList.Items.Count - 1) % TagList.Items.Count; TagList.ScrollIntoView(TagList.SelectedItem); e.Handled = true; return;
                case Key.Tab:
                    e.Handled = true;
                    if (TagList.SelectedItem is TagSuggestionItem tabItem) await PickTagItemAsync(tabItem);
                    else if (TagList.Items[0] is TagSuggestionItem firstTab) await PickTagItemAsync(firstTab);
                    return;
                case Key.Return when activeHash:
                    e.Handled = true;
                    if (TagList.SelectedItem is TagSuggestionItem enterItem) await PickTagItemAsync(enterItem);
                    else if (TagList.Items[0] is TagSuggestionItem firstEnter) await PickTagItemAsync(firstEnter);
                    return;
                case Key.Escape: tagPickerDismissed = true; TagPopup.IsOpen = false; e.Handled = true; return;
            }
        }
        else if (TagPopup.IsOpen && e.Key == Key.Escape)
        {
            tagPickerDismissed = true; TagPopup.IsOpen = false; e.Handled = true; return;
        }
        if (e.Key != Key.Return) return;
        e.Handled = true;
        await SaveDraftAsync();
    }
    /// <summary>Opens the tag picker below the note box, showing all common labels sorted by frequency.</summary>
    public void OpenTagPicker()
    {
        if (!Model.NotesTab || Collapsed || !TakesInput) return;
        if (Model.Labels.Count == 0) _ = Model.LoadLabelsAsync();
        UpdateTagSuggestions(openWhenEmpty: true);
    }
    /// <summary>Offers all common labels sorted by frequency, filtered by "#…" when typing a hash query, plus a create option.</summary>
    public void UpdateTagSuggestions(bool openWhenEmpty = false)
    {
        if (!Model.NotesTab || Collapsed || !TakesInput)
        {
            TagPopup.IsOpen = false; return;
        }
        var active = NoteTags.ActiveQuery(DraftBox.Text, DraftBox.CaretIndex);
        if (active is null && !openWhenEmpty && !TagPopup.IsOpen)
        {
            TagPopup.IsOpen = false; return;
        }
        var query = active?.Query ?? "";
        var matches = NoteTags.Suggest(query, Model.Labels, Model.LabelFrequencies, max: null);
        var selectedSet = Model.SelectedNoteLabels.ToHashSet(StringComparer.Ordinal);
        var items = matches.Select(name => new TagSuggestionItem(name, selectedSet.Contains(name))).ToList();
        if (active is not null && NoteTags.CanCreateLabel(query, Model.Labels))
            items.Add(new TagSuggestionItem(query.Trim(), Selected: false, IsCreate: true));
        if (items.Count == 0) { TagPopup.IsOpen = false; return; }
        var keep = (TagList.SelectedItem as TagSuggestionItem)?.Name;
        TagList.ItemsSource = items;
        var keepIndex = keep is not null ? items.FindIndex(item => item.Name == keep) : -1;
        TagList.SelectedIndex = keepIndex >= 0 ? keepIndex : 0;
        TagPopup.IsOpen = true;
    }
    public async Task PickTagItemAsync(TagSuggestionItem item)
    {
        var epoch = noteDraftEpoch;
        var revision = draftEditRevision;
        var hash = NoteTags.ActiveQuery(DraftBox.Text, DraftBox.CaretIndex);
        var hashStart = hash?.Start ?? -1;
        var hashEnd = hash is not null ? DraftBox.CaretIndex : -1;
        var expectedToken = hash is not null && hashStart >= 0 && hashEnd >= hashStart && hashEnd <= DraftBox.Text.Length
            ? DraftBox.Text[hashStart..hashEnd] : null;
        if (item.IsCreate)
        {
            if (!creatingLabels.Add(item.Name)) return;
            string? created;
            try { created = await Model.CreateNoteLabelAsync(item.Name); }
            finally { creatingLabels.Remove(item.Name); }
            if (created is null)
            {
                if (Model.Status.Length > 0) Feedback(Model.Status, transient: true);
                return;
            }
            // Any text edit (typing, paste, undo, expand, replace) or draft/tab change while awaiting
            // forbids the stale callback from altering text, selection, focus, or popup state.
            if (epoch != noteDraftEpoch || revision != draftEditRevision || !Model.NotesTab) return;
            if (expectedToken is not null && !MatchesOriginalHashToken(hashStart, hashEnd, expectedToken)) return;
            Model.SelectNoteLabel(created);
            StripOriginalHashToken(hashStart, hashEnd, expectedToken);
            UpdateSelectedTagsBar();
            if (TagPopup.IsOpen && DraftBox.IsKeyboardFocusWithin)
                UpdateTagSuggestions(openWhenEmpty: true);
            return;
        }
        Model.ToggleNoteLabel(item.Name);
        StripOriginalHashToken(hashStart, hashEnd, expectedToken);
        UpdateSelectedTagsBar();
        if (DraftBox.IsKeyboardFocusWithin)
            UpdateTagSuggestions(openWhenEmpty: TagPopup.IsOpen);
    }
    private bool MatchesOriginalHashToken(int hashStart, int hashEnd, string expectedToken)
    {
        var current = DraftBox.Text;
        return hashStart >= 0 && hashEnd >= hashStart && hashEnd <= current.Length &&
            string.Equals(current[hashStart..hashEnd], expectedToken, StringComparison.Ordinal);
    }
    private void StripOriginalHashToken(int hashStart, int hashEnd, string? expectedToken)
    {
        if (expectedToken is null || !MatchesOriginalHashToken(hashStart, hashEnd, expectedToken))
            return;
        var current = DraftBox.Text;
        var currentCaret = DraftBox.CaretIndex;
        var (nextText, _) = NoteTags.RemoveActiveQuery(current, hashStart, hashEnd);
        var removed = current.Length - nextText.Length;
        var nextCaret = currentCaret >= hashEnd ? Math.Max(hashStart, currentCaret - removed)
            : currentCaret > hashStart ? hashStart : currentCaret;
        strippingHashToken = true;
        try
        {
            DraftBox.Text = nextText;
            DraftBox.CaretIndex = Math.Clamp(nextCaret, 0, nextText.Length);
        }
        finally { strippingHashToken = false; }
    }
    public void AcceptTag(string label)
    {
        if (NoteTags.ActiveQuery(DraftBox.Text, DraftBox.CaretIndex) is { } active)
        {
            var (text, caret) = NoteTags.RemoveActiveQuery(DraftBox.Text, active.Start, DraftBox.CaretIndex);
            DraftBox.Text = text;
            DraftBox.CaretIndex = caret;
        }
        Model.ToggleNoteLabel(label);
        UpdateSelectedTagsBar();
        DraftBox.Focus();
        UpdateTagSuggestions(openWhenEmpty: true);
    }
    private void TagListPressed(object sender, MouseButtonEventArgs e)
    {
        // Let ScrollBar / Thumb handle mouse presses so the user can drag the scrollbar.
        for (var current = e.OriginalSource as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is System.Windows.Controls.Primitives.ScrollBar) return;
        // Keep keyboard focus in DraftBox so clicking a tag never triggers LostKeyboardFocus dismissal.
        e.Handled = true;
    }
    private async void TagListClicked(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is TagSuggestionItem item)
        {
            e.Handled = true;
            await PickTagItemAsync(item);
        }
    }

    private async void IncrementClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: NativeTodo row }) await Model.IncrementAsync(row);
    }
    private async void CompletionClicked(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: NativeTodo row } check)
            await Model.CompleteAsync(row, check.IsChecked == true);
    }
    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdateHints();
        UpdateSelectedTagsBar();
        if (e.PropertyName is nameof(StickyViewModel.Labels) or nameof(StickyViewModel.LabelFrequencies) or nameof(StickyViewModel.SelectedNoteLabels)
            && TagPopup.IsOpen && !tagPickerDismissed)
            UpdateTagSuggestions(openWhenEmpty: true);
    }
    private void UpdateHints()
    {
        if (InputHint is null) return;
        InputHint.Visibility = string.IsNullOrEmpty(DraftBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (TodoTab.IsChecked == Model.NotesTab) ShowNotes(Model.NotesTab);
    }

    public void RequireLogin(bool required)
    {
        if(required){Model.SaveTodoDraft();HideRecordingChoice();}
        LoginPrompt.Visibility=required ? Visibility.Visible : Visibility.Collapsed;
        LoginPrompt.Content=Collapsed ? "登录" : "请到主窗口登录 · 输入已保留";
        MoreMenu.IsOpen=TagPopup.IsOpen=false;
        Surface.Visibility=required || Collapsed ? Visibility.Collapsed : Visibility.Visible;
        Capsule.Visibility=required || !Collapsed ? Visibility.Collapsed : Visibility.Visible;
    }

    // Capsule
    public void SetCollapsed(bool collapsed)
    {
        Collapsed = collapsed;
        MoreMenu.IsOpen = false; TagPopup.IsOpen = false;
        if(LoginPrompt.Visibility==Visibility.Visible){RequireLogin(true);return;}
        Surface.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        Capsule.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        if (collapsed && IsKeyboardFocusWithin) Capsule.Focus();
    }
    /// <summary>The capsule's natural size in device-independent pixels.</summary>
    public Size CapsuleSize()
    {
        Capsule.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new Size(Math.Ceiling(Math.Max(Capsule.DesiredSize.Width, Capsule.MinWidth)), Capsule.Height);
    }

    public void SetSurface(bool acrylic, bool highContrast, bool dark = false)
    {
        void Set(string key, Brush brush) => Resources[key] = brush;
        Set("PinBrush", highContrast ? SystemColors.HighlightBrush : Brush("#CE6742"));
        if (highContrast)
        {
            Set("SurfaceBrush", SystemColors.WindowBrush); Set("EdgeBrush", SystemColors.WindowTextBrush);
            Set("InkBrush", SystemColors.WindowTextBrush); Set("MutedBrush", SystemColors.WindowTextBrush);
            Set("PlaceholderBrush", SystemColors.GrayTextBrush); Set("IconBrush", SystemColors.WindowTextBrush);
            Set("SelectedFocusTextBrush", SystemColors.HighlightTextBrush); Set("AccentBrush", SystemColors.HighlightBrush); Set("AccentSoftBrush", SystemColors.WindowBrush);
            Set("TrackBrush", SystemColors.WindowBrush); Set("SegmentBrush", SystemColors.HighlightBrush);
            Set("FieldBrush", SystemColors.WindowBrush); Set("FieldStrokeBrush", SystemColors.WindowTextBrush);
            Set("FocusStrokeBrush", SystemColors.HighlightBrush); Set("DividerBrush", SystemColors.WindowTextBrush);
            Set("BoxStrokeBrush", SystemColors.WindowTextBrush); Set("CheckBrush", SystemColors.HighlightBrush);
            Set("CheckMarkBrush", SystemColors.HighlightTextBrush); Set("HoverBrush", SystemColors.WindowBrush);
            Set("LifeBrush", SystemColors.WindowTextBrush); Set("MenuBrush", SystemColors.WindowBrush);
            Set("TipBrush", SystemColors.InfoBrush); Set("TipEdgeBrush", SystemColors.WindowTextBrush);
            return;
        }
        var palette = dark ? Dark : Light;
        foreach (var (key, value) in palette) Set(key, Brush(value));
        // Desktop Acrylic shows the wallpaper through a light tint; without it the surface is solid.
        Set("SurfaceBrush", Brush(dark ? (acrylic ? "#201A2124" : "#1F2528") : (acrylic ? "#16FFFBF8" : "#F4F1EC")));
    }
    private static readonly (string Key, string Value)[] Light =
    [
        ("EdgeBrush", "#8CFFFFFF"), ("InkBrush", "#24323F"), ("MutedBrush", "#6F6D75"), ("PlaceholderBrush", "#8E8B93"),
        ("IconBrush", "#4E5860"), ("SelectedFocusTextBrush", "#FFFFFF"), ("AccentBrush", "#A44E38"), ("AccentSoftBrush", "#17A44E38"), ("TrackBrush", "#12514944"),
        ("SegmentBrush", "#E6FFFFFF"), ("FieldBrush", "#80FFFFFF"), ("FieldStrokeBrush", "#17514944"), ("FocusStrokeBrush", "#8CA44E38"),
        ("DividerBrush", "#1C514944"), ("BoxStrokeBrush", "#8A8C92"), ("CheckBrush", "#A44E38"), ("CheckMarkBrush", "#FFFFFF"),
        ("HoverBrush", "#99FFFFFF"), ("LifeBrush", "#6E9A80"), ("MenuBrush", "#F7FBF9F7"), ("TipBrush", "#FBFAF9"), ("TipEdgeBrush", "#1F514944"),
    ];
    private static readonly (string Key, string Value)[] Dark =
    [
        ("EdgeBrush", "#24FFFFFF"), ("InkBrush", "#FAFCFB"), ("MutedBrush", "#CCD5D0"), ("PlaceholderBrush", "#808A85"),
        ("IconBrush", "#C6CDC9"), ("SelectedFocusTextBrush", "#30221E"), ("AccentBrush", "#E8A08A"), ("AccentSoftBrush", "#24E8A08A"), ("TrackBrush", "#14FFFFFF"),
        ("SegmentBrush", "#2BFFFFFF"), ("FieldBrush", "#10FFFFFF"), ("FieldStrokeBrush", "#1AFFFFFF"), ("FocusStrokeBrush", "#8CE8A08A"),
        ("DividerBrush", "#17FFFFFF"), ("BoxStrokeBrush", "#94A09A"), ("CheckBrush", "#D98B73"), ("CheckMarkBrush", "#1B2124"),
        ("HoverBrush", "#14FFFFFF"), ("LifeBrush", "#8DBA9F"), ("MenuBrush", "#F724292C"), ("TipBrush", "#2B3033"), ("TipEdgeBrush", "#24FFFFFF"),
    ];
    private static SolidColorBrush Brush(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }
}
