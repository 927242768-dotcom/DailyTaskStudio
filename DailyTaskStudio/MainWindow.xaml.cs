using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace DailyTaskStudio;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _friendPollTimer;
    private readonly DispatcherTimer _autoSyncDebounceTimer;
    private readonly DispatcherTimer _autoSyncPullTimer;
    private AppState _state;
    private AppSettings _settings = new();
    private DailyRecord _currentRecord = new();
    private bool _loadingUi;
    private bool _refreshingMemoUi;
    private bool _syncBusy;
    private bool _autoSyncBusy;
    private bool _autoSyncPending;
    private bool _friendBusy;
    private bool _friendPollBusy;
    private string _selectedFriendUserName = string.Empty;
    private ChatTargetView? _selectedChatTarget;
    private List<FriendInfo> _cachedFriends = new();
    private ObservableCollection<ChatMessageView> _messageViews = new();
    private ListCollectionView? _unfinishedTasksView;
    private ListCollectionView? _completedTasksView;
    private readonly Dictionary<string, string> _lastMessageIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _unreadCounts = new(StringComparer.OrdinalIgnoreCase);
    private UpdateInfo? _latestUpdate;
    private const string DouyinHomeUrl = "https://www.douyin.com/";
    private const string BilibiliHomeUrl = "https://www.bilibili.com/";
    private const string WeChatHomeUrl = "https://weixin.qq.com/";
    private const string QQHomeUrl = "https://im.qq.com/";
    private const string AiGeminiUrl = "https://gemini.google.com/";
    private const string AiGptUrl = "https://chatgpt.com/";
    private const string AiQwenUrl = "https://chat.qwen.ai/";
    private const string AiDoubaoUrl = "https://www.doubao.com/chat/";
    private const string AiDeepSeekUrl = "https://chat.deepseek.com/";
    private bool _douyinInitialized;
    private bool _douyinInitializing;
    private bool _bilibiliInitialized;
    private bool _bilibiliInitializing;
    private CoreWebView2Environment? _chatAppsEnvironment;
    private readonly HashSet<string> _chatAppsInitialized = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _chatAppsInitializing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IntPtr> _embeddedChatWindows = new(StringComparer.OrdinalIgnoreCase);
    private IntPtr _activeEmbeddedChatWindow = IntPtr.Zero;
    private string _chatAppCurrentName = "微信";
    private string _chatAppCurrentUrl = WeChatHomeUrl;
    private bool _bilibiliFullScreen;
    private Grid? _bilibiliFullScreenMainGrid;
    private Grid? _bilibiliFullScreenTabGrid;
    private GridLength? _sidebarWidthBeforeBilibiliFullScreen;
    private GridLength? _headerHeightBeforeBilibiliFullScreen;
    private GridLength? _bilibiliToolbarHeightBeforeFullScreen;
    private Thickness? _mainMarginBeforeBilibiliFullScreen;
    private Thickness? _bilibiliContentMarginBeforeFullScreen;
    private WindowState _windowStateBeforeBilibiliFullScreen;
    private WindowStyle _windowStyleBeforeBilibiliFullScreen;
    private ResizeMode _resizeModeBeforeBilibiliFullScreen;
    private bool _topmostBeforeBilibiliFullScreen;
    private CoreWebView2Environment? _aiEnvironment;
    private readonly HashSet<string> _aiInitializedProviders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _aiInitializingProviders = new(StringComparer.OrdinalIgnoreCase);
    private string _aiCurrentName = "GPT";
    private string _aiCurrentUrl = AiGptUrl;
    private DateTime _currentDate = DateTime.Today;
    private TimeSpan _remaining;
    private TimeSpan _duration;
    private DateTime _sessionStartedAt;
    private FocusSessionKind _timerKind = FocusSessionKind.Focus;

    public IReadOnlyList<string> TimeOptions { get; } = BuildTimeOptions();
    public IReadOnlyList<string> PlanStatusOptions { get; } = ["计划", "进行中", "完成", "调整"];

    public MainWindow()
    {
        InitializeComponent();

        _settings = AppStorage.LoadSettings();
        _state = AppStorage.Load();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += Timer_Tick;
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => RefreshBeijingTime();
        _friendPollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _friendPollTimer.Tick += async (_, _) => await PollFriendMessagesAsync();
        _autoSyncDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _autoSyncDebounceTimer.Tick += async (_, _) =>
        {
            _autoSyncDebounceTimer.Stop();
            await AutoMergeCloudAsync();
        };
        _autoSyncPullTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(25) };
        _autoSyncPullTimer.Tick += async (_, _) => await AutoMergeCloudAsync();

        StoragePathText.Text = AppStorage.DataFile;
        NewTaskTextBox.Text = "输入任务，例如：完成项目方案";
        NewPlanStartTimeBox.ItemsSource = TimeOptions;
        NewPlanEndTimeBox.ItemsSource = TimeOptions;
        NewPlanStartTimeBox.SelectedItem = "09:00";
        NewPlanEndTimeBox.SelectedItem = "10:00";
        _settings.ServerUrl = SyncClient.NormalizeServerUrl(_settings.ServerUrl);
        ServerUrlBox.Text = _settings.ServerUrl;
        SyncUserNameBox.Text = _settings.UserName;
        RefreshSyncStatus();
        RefreshFriendAccountStatus();
        RefreshCustomStickerPanel();
        RefreshMemoList();

        SetCurrentDate(DateTime.Today);
        ResetTimerForMode(FocusSessionKind.Focus);
        RefreshBeijingTime();
        _clockTimer.Start();
        StartAutoSyncIfNeeded();
        ChatAppsNativeHost.SizeChanged += (_, _) => ResizeEmbeddedChatWindow();
        Closed += (_, _) => DetachEmbeddedChatWindows();
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= MainWindow_Loaded;
        if (_settings.HasSeenLoginPrompt)
        {
            await PromptProfileIfNeededAsync();
            _ = LoadFriendsAsync(silent: true);
            StartFriendPollingIfNeeded();
            _ = CheckForUpdateAsync(showPrompt: true);
            return;
        }

        var authWindow = new StartupAuthWindow(_settings, _state)
        {
            Owner = this
        };

        if (authWindow.ShowDialog() != true)
        {
            return;
        }

        _settings = authWindow.Settings;
        AppStorage.SaveSettings(_settings);
        if (authWindow.SyncedState is not null)
        {
            _state = authWindow.SyncedState;
            AppStorage.Normalize(_state);
            AppStorage.Save(_state);
            SetCurrentDate(_currentDate);
        }

        ServerUrlBox.Text = _settings.ServerUrl;
        SyncUserNameBox.Text = _settings.UserName;
        RefreshSyncStatus();
        RefreshFriendAccountStatus();
        await PromptProfileIfNeededAsync();
        _ = LoadFriendsAsync(silent: true);
        StartFriendPollingIfNeeded();
        StartAutoSyncIfNeeded();
        _ = CheckForUpdateAsync(showPrompt: true);
    }

    private void RefreshBeijingTime()
    {
        var beijingNow = GetBeijingNow();
        BeijingTimeText.Text = beijingNow.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        BeijingDateText.Text = beijingNow.ToString("yyyy年M月d日 dddd", CultureInfo.GetCultureInfo("zh-CN"));
    }

    private static DateTime GetBeijingNow()
    {
        try
        {
            var timeZone = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
            return TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, timeZone).DateTime;
        }
        catch
        {
            return DateTime.UtcNow.AddHours(8);
        }
    }

    private static IReadOnlyList<string> BuildTimeOptions()
    {
        var times = new List<string>(144);
        for (var minutes = 0; minutes < 24 * 60; minutes += 10)
        {
            times.Add($"{minutes / 60:00}:{minutes % 60:00}");
        }

        return times;
    }

    private void SetCurrentDate(DateTime date)
    {
        _currentDate = date.Date;
        _currentRecord = AppStorage.GetOrCreate(_state, _currentDate);
        AttachRecordEvents();

        _loadingUi = true;
        WorkDatePicker.SelectedDate = _currentDate;
        ConfigureTaskViews();
        TasksGrid.ItemsSource = _unfinishedTasksView;
        CompletedTasksGrid.ItemsSource = _completedTasksView;
        HistoryTasksGrid.ItemsSource = _currentRecord.Tasks;
        PlanGrid.ItemsSource = _currentRecord.Plans;
        FocusTaskComboBox.ItemsSource = _currentRecord.Tasks;
        DailyNoteBox.Text = _currentRecord.DailyNote;
        HistoryNoteBox.Text = _currentRecord.DailyNote;
        FocusGoalBox.Text = _currentRecord.FocusGoal;
        SelectMood(_currentRecord.Mood);
        _loadingUi = false;

        RefreshAll();
    }

    private void AttachRecordEvents()
    {
        foreach (var day in _state.Days)
        {
            day.Tasks.CollectionChanged -= Tasks_CollectionChanged;
            day.Plans.CollectionChanged -= Plans_CollectionChanged;
            day.FocusSessions.CollectionChanged -= Sessions_CollectionChanged;
            foreach (var task in day.Tasks)
            {
                task.PropertyChanged -= Task_PropertyChanged;
            }

            foreach (var plan in day.Plans)
            {
                plan.PropertyChanged -= Plan_PropertyChanged;
            }
        }

        _currentRecord.Tasks.CollectionChanged += Tasks_CollectionChanged;
        _currentRecord.Plans.CollectionChanged += Plans_CollectionChanged;
        _currentRecord.FocusSessions.CollectionChanged += Sessions_CollectionChanged;
        foreach (var task in _currentRecord.Tasks)
        {
            task.PropertyChanged += Task_PropertyChanged;
        }

        foreach (var plan in _currentRecord.Plans)
        {
            plan.PropertyChanged += Plan_PropertyChanged;
        }

        _state.Memos.CollectionChanged -= Memos_CollectionChanged;
        foreach (var memo in _state.Memos)
        {
            memo.PropertyChanged -= Memo_PropertyChanged;
        }

        _state.Memos.CollectionChanged += Memos_CollectionChanged;
        foreach (var memo in _state.Memos)
        {
            memo.PropertyChanged += Memo_PropertyChanged;
        }
    }

    private void RefreshAll()
    {
        RefreshTaskViews();
        RefreshHeader();
        RefreshSummary();
        RefreshHistoryList();
        RefreshFocusList();
        RefreshMemoList();
    }

    private void ConfigureTaskViews()
    {
        _unfinishedTasksView = new ListCollectionView(_currentRecord.Tasks)
        {
            Filter = item => item is TaskItem task && !task.Completed
        };
        _completedTasksView = new ListCollectionView(_currentRecord.Tasks)
        {
            Filter = item => item is TaskItem task && task.Completed
        };
    }

    private void RefreshTaskViews()
    {
        _unfinishedTasksView?.Refresh();
        _completedTasksView?.Refresh();
    }

    private void RefreshHeader()
    {
        HeaderTitleText.Text = _currentDate.Date == DateTime.Today ? "今天" : _currentRecord.DisplayTitle;
        SidebarDateText.Text = _currentRecord.DisplayTitle;
        SidebarGoalText.Text = string.IsNullOrWhiteSpace(_currentRecord.FocusGoal) ? "还没有写今日重点。" : _currentRecord.FocusGoal;
        HistoryTitleText.Text = _currentRecord.DisplayTitle;
        StoragePathText.Text = AppStorage.DataFile;
    }

    private void RefreshSummary()
    {
        var total = _currentRecord.TotalTasks;
        var done = _currentRecord.CompletedTasks;
        var percent = total == 0 ? 0 : (int)Math.Round(done * 100.0 / total);

        TotalTasksText.Text = total.ToString(CultureInfo.InvariantCulture);
        DoneTasksText.Text = done.ToString(CultureInfo.InvariantCulture);
        UnfinishedTasksCountText.Text = $"{total - done} 条";
        CompletedTasksCountText.Text = $"{done} 条";
        CompletionRateText.Text = $"{percent}%";
        PomodoroCountText.Text = _currentRecord.FocusCount.ToString(CultureInfo.InvariantCulture);
        SidebarSummaryText.Text = $"{done}/{total} 个任务完成，番茄 {_currentRecord.FocusCount} 个，状态：{_currentRecord.Mood}";
        HistorySummaryText.Text = _currentRecord.DisplaySummary;
        FocusStatsText.Text = $"今天已完成 {_currentRecord.FocusCount} 个专注番茄。任务完成 {done}/{total}。";

        RefreshPlanSummary();
    }

    private void RefreshPlanSummary()
    {
        var planDone = _currentRecord.Plans.Count(plan => plan.Status == "完成");
        PlanSummaryText.Text = _currentRecord.Plans.Count == 0
            ? "还没有计划。可以按时间段添加今天的安排。"
            : $"共有 {_currentRecord.Plans.Count} 条计划，已完成 {planDone} 条。";
    }

    private void RefreshHistoryList()
    {
        var query = HistorySearchBox.Text?.Trim() ?? string.Empty;
        var records = _state.Days
            .Where(HasVisibleContent)
            .Where(day => MatchesSearch(day, query))
            .OrderByDescending(day => day.Date)
            .Select(day => new HistoryRecordView(day))
            .ToList();

        HistoryList.ItemsSource = records;
        HistoryList.SelectedItem = records.FirstOrDefault(item => item.Record.DateKey == _currentRecord.DateKey);
    }

    private void RefreshFocusList()
    {
        FocusSessionList.ItemsSource = _currentRecord.FocusSessions
            .Where(session => session.Kind == FocusSessionKind.Focus)
            .OrderByDescending(session => session.EndedAt)
            .ToList();
    }

    private static bool HasVisibleContent(DailyRecord day)
    {
        return day.Tasks.Count > 0
            || day.Plans.Count > 0
            || day.FocusSessions.Count > 0
            || !string.IsNullOrWhiteSpace(day.DailyNote)
            || !string.IsNullOrWhiteSpace(day.FocusGoal);
    }

    private static bool MatchesSearch(DailyRecord day, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        var haystack = new StringBuilder();
        haystack.Append(day.DisplayTitle).Append(' ');
        haystack.Append(day.DailyNote).Append(' ');
        haystack.Append(day.FocusGoal).Append(' ');

        foreach (var task in day.Tasks)
        {
            haystack.Append(task.Title).Append(' ');
            haystack.Append(task.Note).Append(' ');
            haystack.Append(task.Priority).Append(' ');
        }

        foreach (var plan in day.Plans)
        {
            haystack.Append(plan.TimeRange).Append(' ');
            haystack.Append(plan.Content).Append(' ');
            haystack.Append(plan.Status).Append(' ');
            haystack.Append(plan.Note).Append(' ');
        }

        return haystack.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        var pageScroller = FindPageScroller(source);
        if (pageScroller is null)
        {
            return;
        }

        pageScroller.ScrollToVerticalOffset(pageScroller.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    private static ScrollViewer? FindPageScroller(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ScrollViewer scrollViewer && Equals(scrollViewer.Tag, "PageScroller"))
            {
                return scrollViewer;
            }

            source = VisualTreeHelper.GetParent(source) ?? LogicalTreeHelper.GetParent(source);
        }

        return null;
    }

    private void SaveAndRefresh()
    {
        if (_loadingUi)
        {
            return;
        }

        AppStorage.Save(_state);
        AttachRecordEvents();
        RefreshAll();
        ScheduleAutoSync();
    }

    private void SavePlanChanges()
    {
        if (_loadingUi)
        {
            return;
        }

        AppStorage.Save(_state);
        AttachRecordEvents();
        RefreshPlanSummary();
        RefreshHistoryList();
        RefreshMemoList();
        ScheduleAutoSync();
    }

    private void RefreshMemoList()
    {
        if (MemoGrid is null)
        {
            return;
        }

        var query = MemoSearchBox?.Text?.Trim() ?? string.Empty;
        var memos = _state.Memos
            .Where(memo => string.IsNullOrWhiteSpace(query)
                || (memo.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || (memo.Content?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderByDescending(memo => memo.UpdatedAt)
            .ToList();

        _refreshingMemoUi = true;
        MemoGrid.ItemsSource = memos;
        _refreshingMemoUi = false;
        if (MemoSummaryText is not null)
        {
            MemoSummaryText.Text = _state.Memos.Count == 0
                ? "还没有备忘。可以记录临时想法、待办补充或重要信息。"
                : $"共有 {_state.Memos.Count} 条备忘，当前显示 {memos.Count} 条。";
        }
    }

    private void SaveMemosAndRefresh()
    {
        if (_loadingUi || _refreshingMemoUi)
        {
            return;
        }

        AppStorage.Save(_state);
        AttachRecordEvents();
        RefreshMemoList();
        ScheduleAutoSync();
    }

    private void AddTask_Click(object sender, RoutedEventArgs e)
    {
        AddTaskFromInput();
    }

    private void NewTaskTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddTaskFromInput();
            e.Handled = true;
        }
    }

    private void AddTaskFromInput()
    {
        var title = NewTaskTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(title) || title == "输入任务，例如：完成项目方案")
        {
            MessageBox.Show("先输入一个任务名称。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            NewTaskTextBox.Focus();
            return;
        }

        var priority = (NewTaskPriorityBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "中";
        var task = new TaskItem
        {
            Title = title,
            Priority = priority
        };

        _currentRecord.Tasks.Add(task);
        NewTaskTextBox.Clear();
        NewTaskTextBox.Focus();
        SaveAndRefresh();
    }

    private void DeleteTask_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TaskItem task)
        {
            return;
        }

        var result = MessageBox.Show($"确认删除任务“{task.Title}”吗？", "删除任务", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        task.PropertyChanged -= Task_PropertyChanged;
        _currentRecord.Tasks.Remove(task);
        SaveAndRefresh();
    }

    private void CompleteTask_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TaskItem task)
        {
            return;
        }

        task.Completed = true;
        SaveAndRefresh();
    }

    private void ReopenTask_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TaskItem task)
        {
            return;
        }

        task.Completed = false;
        SaveAndRefresh();
    }

    private void AddMemo_Click(object sender, RoutedEventArgs e)
    {
        AddMemoFromInput();
    }

    private void NewMemoTitleBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddMemoFromInput();
            e.Handled = true;
        }
    }

    private void NewMemoContentBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers != ModifierKeys.Shift)
        {
            AddMemoFromInput();
            e.Handled = true;
        }
    }

    private void AddMemoFromInput()
    {
        var title = NewMemoTitleBox.Text.Trim();
        var content = NewMemoContentBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(content))
        {
            MessageBox.Show("先输入备忘标题或内容。", "备忘录", MessageBoxButton.OK, MessageBoxImage.Information);
            NewMemoTitleBox.Focus();
            return;
        }

        var memo = new MemoItem
        {
            Title = string.IsNullOrWhiteSpace(title) ? "未命名备忘" : title,
            Content = content
        };

        _state.Memos.Add(memo);
        NewMemoTitleBox.Clear();
        NewMemoContentBox.Clear();
        NewMemoTitleBox.Focus();
        SaveMemosAndRefresh();
    }

    private void DeleteMemo_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not MemoItem memo)
        {
            return;
        }

        var result = MessageBox.Show($"确认删除备忘“{memo.Title}”吗？", "删除备忘", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        memo.PropertyChanged -= Memo_PropertyChanged;
        _state.Memos.Remove(memo);
        SaveMemosAndRefresh();
    }

    private void MemoSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshMemoList();
    }

    private void MemoGrid_CurrentCellChanged(object? sender, EventArgs e)
    {
        SaveMemosAndRefresh();
    }

    private void AddPlan_Click(object sender, RoutedEventArgs e)
    {
        AddPlanFromInput();
    }

    private void NewPlanContentBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddPlanFromInput();
            e.Handled = true;
        }
    }

    private void AddPlanFromInput()
    {
        var startTime = NewPlanStartTimeBox.SelectedItem?.ToString() ?? "09:00";
        var endTime = NewPlanEndTimeBox.SelectedItem?.ToString() ?? "10:00";
        var content = NewPlanContentBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(content))
        {
            MessageBox.Show("先输入计划内容。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            NewPlanContentBox.Focus();
            return;
        }

        if (!IsValidTimeRange(startTime, endTime))
        {
            MessageBox.Show("结束时间需要晚于开始时间。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            NewPlanEndTimeBox.Focus();
            return;
        }

        var status = (NewPlanStatusBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "计划";
        var plan = new PlanItem
        {
            StartTime = startTime,
            EndTime = endTime,
            Content = content,
            Status = status
        };

        _currentRecord.Plans.Add(plan);
        EnsureTaskForPlan(plan, updateLinkedTitle: false);
        NewPlanContentBox.Clear();
        NewPlanContentBox.Focus();
        SaveAndRefresh();
    }

    private static bool IsValidTimeRange(string startTime, string endTime)
    {
        return TimeSpan.TryParse(startTime, out var start)
            && TimeSpan.TryParse(endTime, out var end)
            && end > start;
    }

    private TaskItem? EnsureTaskForPlan(PlanItem plan, bool updateLinkedTitle)
    {
        var title = plan.Content.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var linkedTask = string.IsNullOrWhiteSpace(plan.LinkedTaskId)
            ? null
            : _currentRecord.Tasks.FirstOrDefault(task => task.Id == plan.LinkedTaskId);

        linkedTask ??= _currentRecord.Tasks.FirstOrDefault(task =>
            string.Equals(task.Title.Trim(), title, StringComparison.OrdinalIgnoreCase));

        if (linkedTask is null)
        {
            linkedTask = new TaskItem
            {
                Title = title,
                Priority = "中",
                Completed = plan.Status == "完成",
                Note = $"来自一日计划表：{plan.TimeRange}"
            };

            _currentRecord.Tasks.Add(linkedTask);
        }
        else if (updateLinkedTitle && !string.Equals(linkedTask.Title, title, StringComparison.Ordinal))
        {
            linkedTask.Title = title;
        }

        plan.LinkedTaskId = linkedTask.Id;
        return linkedTask;
    }

    private void DeletePlan_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PlanItem plan)
        {
            return;
        }

        var result = MessageBox.Show($"确认删除计划“{plan.Content}”吗？", "删除计划", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        plan.PropertyChanged -= Plan_PropertyChanged;
        _currentRecord.Plans.Remove(plan);
        SavePlanChanges();
    }

    private void WorkDatePicker_SelectedDateChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi || WorkDatePicker.SelectedDate is null)
        {
            return;
        }

        SetCurrentDate(WorkDatePicker.SelectedDate.Value);
    }

    private void PreviousDay_Click(object sender, RoutedEventArgs e)
    {
        SetCurrentDate(_currentDate.AddDays(-1));
    }

    private void NextDay_Click(object sender, RoutedEventArgs e)
    {
        SetCurrentDate(_currentDate.AddDays(1));
    }

    private void Today_Click(object sender, RoutedEventArgs e)
    {
        SetCurrentDate(DateTime.Today);
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_latestUpdate is null || !_latestUpdate.HasUpdate)
        {
            await CheckForUpdateAsync(showPrompt: false);
        }

        if (_latestUpdate is null || !_latestUpdate.HasUpdate)
        {
            MessageBox.Show("当前已经是最新版本。", "软件更新", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await DownloadAndOpenUpdateAsync(_latestUpdate);
    }

    private async Task CheckForUpdateAsync(bool showPrompt)
    {
        try
        {
            var currentVersion = GetCurrentVersion();
            var serverUrl = SyncClient.NormalizeServerUrl(ServerUrlBox?.Text ?? _settings.ServerUrl);
            var update = await SyncClient.CheckUpdateAsync(serverUrl, currentVersion);
            _latestUpdate = update;
            RefreshUpdateButton();

            if (showPrompt && update.HasUpdate)
            {
                var result = MessageBox.Show(
                    $"发现新版本 {update.LatestVersion}。\n\n{update.Notes}\n\n是否现在更新？",
                    "软件更新",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);
                if (result == MessageBoxResult.Yes)
                {
                    await DownloadAndOpenUpdateAsync(update);
                }
            }
        }
        catch
        {
            _latestUpdate = null;
            RefreshUpdateButton();
        }
    }

    private async Task DownloadAndOpenUpdateAsync(UpdateInfo update)
    {
        try
        {
            UpdateButton.IsEnabled = false;
            UpdateButton.Content = "下载 0%";
            var progress = new Progress<int>(percent =>
            {
                UpdateButton.Content = $"下载 {percent}%";
            });
            var installerPath = await SyncClient.DownloadUpdateInstallerAsync(update, progress);
            UpdateButton.Content = "打开安装器";
            Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
            MessageBox.Show("安装器已打开。安装前请先关闭当前正在运行的每日任务助手。", "软件更新", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"更新下载失败：{ex.Message}", "软件更新", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            UpdateButton.IsEnabled = true;
            UpdateButton.Content = "更新";
            RefreshUpdateButton();
        }
    }

    private void RefreshUpdateButton()
    {
        if (UpdateDot is null)
        {
            return;
        }

        UpdateDot.Visibility = _latestUpdate?.HasUpdate == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string GetCurrentVersion()
    {
        return Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
    }

    private void OpenHistory_Click(object sender, RoutedEventArgs e)
    {
        HistoryTab.Visibility = Visibility.Visible;
        MainTabs.SelectedItem = HistoryTab;
    }

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != MainTabs)
        {
            return;
        }

        if (HistoryTab is not null && MainTabs.SelectedItem != HistoryTab)
        {
            HistoryTab.Visibility = Visibility.Collapsed;
        }

        if (DouyinTab is not null && MainTabs.SelectedItem == DouyinTab)
        {
            _ = EnsureDouyinWebViewAsync();
        }

        if (BilibiliTab is not null && MainTabs.SelectedItem == BilibiliTab)
        {
            _ = EnsureBilibiliWebViewAsync();
        }

        if (ChatAppsTab is not null && MainTabs.SelectedItem == ChatAppsTab)
        {
            if (_embeddedChatWindows.TryGetValue(_chatAppCurrentName, out var handle) && IsWindow(handle))
            {
                ShowEmbeddedChatWindow(_chatAppCurrentName, handle);
            }
        }

        if (AiTab is not null && MainTabs.SelectedItem == AiTab)
        {
            _ = OpenAiProviderAsync(_aiCurrentName, _aiCurrentUrl);
        }
    }

    private void ToolboxScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer scrollViewer)
        {
            return;
        }

        scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    private async void OpenDouyin_Click(object sender, RoutedEventArgs e)
    {
        await EnsureDouyinWebViewAsync();
    }

    private async void DouyinHome_Click(object sender, RoutedEventArgs e)
    {
        await EnsureDouyinWebViewAsync();
        NavigateDouyin(DouyinHomeUrl);
    }

    private async void DouyinRefresh_Click(object sender, RoutedEventArgs e)
    {
        await EnsureDouyinWebViewAsync();
        DouyinWebView.CoreWebView2?.Reload();
    }

    private async void DouyinBack_Click(object sender, RoutedEventArgs e)
    {
        await EnsureDouyinWebViewAsync();
        if (DouyinWebView.CoreWebView2?.CanGoBack == true)
        {
            DouyinWebView.CoreWebView2.GoBack();
        }
    }

    private async void DouyinForward_Click(object sender, RoutedEventArgs e)
    {
        await EnsureDouyinWebViewAsync();
        if (DouyinWebView.CoreWebView2?.CanGoForward == true)
        {
            DouyinWebView.CoreWebView2.GoForward();
        }
    }

    private async void ClearDouyinLogin_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "清除后需要重新登录抖音。确定清除本机保存的抖音登录状态吗？",
            "清除抖音登录",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await EnsureDouyinWebViewAsync();
        try
        {
            DouyinWebView.CoreWebView2?.CookieManager.DeleteAllCookies();
            if (DouyinWebView.CoreWebView2 is not null)
            {
                await DouyinWebView.CoreWebView2.ExecuteScriptAsync("try{localStorage.clear();sessionStorage.clear();}catch(e){}");
            }

            DouyinStatusText.Text = "已清除抖音登录状态，请重新登录。";
            NavigateDouyin(DouyinHomeUrl);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"清除抖音登录状态失败：{ex.Message}", "抖音放松", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task EnsureDouyinWebViewAsync()
    {
        if (_douyinInitialized || _douyinInitializing)
        {
            return;
        }

        _douyinInitializing = true;
        DouyinStatusText.Text = "正在初始化抖音浏览器环境...";

        try
        {
            var userDataFolder = Path.Combine(AppStorage.SettingsFolder, "DouyinWebView");
            Directory.CreateDirectory(userDataFolder);

            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder);
            await DouyinWebView.EnsureCoreWebView2Async(environment);
            DouyinWebView.ZoomFactor = 0.86;

            ConfigureDouyinWebView();
            _douyinInitialized = true;
            DouyinPlaceholder.Visibility = Visibility.Collapsed;
            DouyinWebView.Visibility = Visibility.Visible;
            DouyinStatusText.Text = "正在打开抖音。第一次使用请按页面提示登录。";
            NavigateDouyin(DouyinHomeUrl);
        }
        catch (Exception ex)
        {
            DouyinStatusText.Text = "抖音浏览器初始化失败。";
            MessageBox.Show(
                $"无法打开抖音：{ex.Message}\n\n如果这台电脑没有 WebView2 Runtime，请先安装 Microsoft Edge WebView2 Runtime。",
                "抖音放松",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _douyinInitializing = false;
        }
    }

    private void ConfigureDouyinWebView()
    {
        if (DouyinWebView.CoreWebView2 is not { } core)
        {
            return;
        }

        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = true;
        core.Settings.IsZoomControlEnabled = true;
        core.Settings.AreDefaultScriptDialogsEnabled = true;

        core.NavigationStarting += (_, _) =>
        {
            DouyinStatusText.Text = "抖音正在加载...";
        };

        core.NavigationCompleted += (_, args) =>
        {
            DouyinStatusText.Text = args.IsSuccess
                ? "抖音已打开。登录状态会自动保存在本机，更新后仍会保留。"
                : $"抖音加载失败：{args.WebErrorStatus}";
        };

        core.ProcessFailed += (_, args) =>
        {
            DouyinStatusText.Text = $"抖音浏览器进程异常：{args.ProcessFailedKind}";
        };
    }

    private void NavigateDouyin(string url)
    {
        if (DouyinWebView.CoreWebView2 is null)
        {
            return;
        }

        DouyinWebView.CoreWebView2.Navigate(url);
    }

    private async void OpenBilibili_Click(object sender, RoutedEventArgs e)
    {
        await EnsureBilibiliWebViewAsync();
    }

    private async void BilibiliHome_Click(object sender, RoutedEventArgs e)
    {
        await EnsureBilibiliWebViewAsync();
        NavigateBilibili(BilibiliHomeUrl);
    }

    private async void BilibiliRefresh_Click(object sender, RoutedEventArgs e)
    {
        await EnsureBilibiliWebViewAsync();
        BilibiliWebView.CoreWebView2?.Reload();
    }

    private async void BilibiliBack_Click(object sender, RoutedEventArgs e)
    {
        await EnsureBilibiliWebViewAsync();
        if (BilibiliWebView.CoreWebView2?.CanGoBack == true)
        {
            BilibiliWebView.CoreWebView2.GoBack();
        }
    }

    private async void BilibiliForward_Click(object sender, RoutedEventArgs e)
    {
        await EnsureBilibiliWebViewAsync();
        if (BilibiliWebView.CoreWebView2?.CanGoForward == true)
        {
            BilibiliWebView.CoreWebView2.GoForward();
        }
    }

    private async void ClearBilibiliLogin_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "清除后需要重新登录 B 站。确定清除本机保存的 B 站登录状态吗？",
            "清除 B 站登录",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await EnsureBilibiliWebViewAsync();
        try
        {
            BilibiliWebView.CoreWebView2?.CookieManager.DeleteAllCookies();
            if (BilibiliWebView.CoreWebView2 is not null)
            {
                await BilibiliWebView.CoreWebView2.ExecuteScriptAsync("try{localStorage.clear();sessionStorage.clear();}catch(e){}");
            }

            BilibiliStatusText.Text = "已清除 B 站登录状态，请重新登录。";
            NavigateBilibili(BilibiliHomeUrl);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"清除 B 站登录状态失败：{ex.Message}", "网课学习", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task EnsureBilibiliWebViewAsync()
    {
        if (_bilibiliInitialized || _bilibiliInitializing)
        {
            return;
        }

        _bilibiliInitializing = true;
        BilibiliStatusText.Text = "正在初始化 B 站浏览器环境...";

        try
        {
            var userDataFolder = Path.Combine(AppStorage.SettingsFolder, "BilibiliWebView");
            Directory.CreateDirectory(userDataFolder);

            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder);
            await BilibiliWebView.EnsureCoreWebView2Async(environment);
            BilibiliWebView.ZoomFactor = 0.92;

            ConfigureBilibiliWebView();
            _bilibiliInitialized = true;
            BilibiliPlaceholder.Visibility = Visibility.Collapsed;
            BilibiliWebView.Visibility = Visibility.Visible;
            BilibiliStatusText.Text = "正在打开 B 站。第一次使用请按页面提示登录。";
            NavigateBilibili(BilibiliHomeUrl);
        }
        catch (Exception ex)
        {
            BilibiliStatusText.Text = "B 站浏览器初始化失败。";
            MessageBox.Show(
                $"无法打开 B 站：{ex.Message}\n\n如果这台电脑没有 WebView2 Runtime，请先安装 Microsoft Edge WebView2 Runtime。",
                "网课学习",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _bilibiliInitializing = false;
        }
    }

    private void ConfigureBilibiliWebView()
    {
        if (BilibiliWebView.CoreWebView2 is not { } core)
        {
            return;
        }

        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = true;
        core.Settings.IsZoomControlEnabled = true;
        core.Settings.AreDefaultScriptDialogsEnabled = true;

        core.NavigationStarting += (_, _) =>
        {
            BilibiliStatusText.Text = "B 站正在加载...";
        };

        core.NavigationCompleted += (_, args) =>
        {
            BilibiliStatusText.Text = args.IsSuccess
                ? "B 站已打开。登录状态会自动保存在本机，更新后仍会保留。"
                : $"B 站加载失败：{args.WebErrorStatus}";
        };

        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            if (string.IsNullOrWhiteSpace(args.Uri))
            {
                return;
            }

            BilibiliStatusText.Text = "正在软件内打开 B 站新页面...";
            NavigateBilibili(args.Uri);
        };

        core.ContainsFullScreenElementChanged += (_, _) =>
        {
            SetBilibiliFullScreen(core.ContainsFullScreenElement);
        };

        core.ProcessFailed += (_, args) =>
        {
            BilibiliStatusText.Text = $"B 站浏览器进程异常：{args.ProcessFailedKind}";
        };
    }

    private void NavigateBilibili(string url)
    {
        if (BilibiliWebView.CoreWebView2 is null)
        {
            return;
        }

        BilibiliWebView.CoreWebView2.Navigate(url);
    }

    private void SetBilibiliFullScreen(bool enabled)
    {
        if (_bilibiliFullScreen == enabled)
        {
            return;
        }

        if (enabled)
        {
            _bilibiliFullScreen = true;
            _windowStateBeforeBilibiliFullScreen = WindowState;
            _windowStyleBeforeBilibiliFullScreen = WindowStyle;
            _resizeModeBeforeBilibiliFullScreen = ResizeMode;
            _topmostBeforeBilibiliFullScreen = Topmost;

            if (Content is Grid rootGrid && rootGrid.ColumnDefinitions.Count > 0)
            {
                _sidebarWidthBeforeBilibiliFullScreen = rootGrid.ColumnDefinitions[0].Width;
                rootGrid.ColumnDefinitions[0].Width = new GridLength(0);

                _bilibiliFullScreenMainGrid = rootGrid.Children
                    .OfType<Grid>()
                    .FirstOrDefault(child => Grid.GetColumn(child) == 1);

                if (_bilibiliFullScreenMainGrid is not null)
                {
                    _mainMarginBeforeBilibiliFullScreen = _bilibiliFullScreenMainGrid.Margin;
                    Grid.SetColumn(_bilibiliFullScreenMainGrid, 0);
                    Grid.SetColumnSpan(_bilibiliFullScreenMainGrid, Math.Max(1, rootGrid.ColumnDefinitions.Count));
                    _bilibiliFullScreenMainGrid.Margin = new Thickness(0);

                    if (_bilibiliFullScreenMainGrid.RowDefinitions.Count > 0)
                    {
                        _headerHeightBeforeBilibiliFullScreen = _bilibiliFullScreenMainGrid.RowDefinitions[0].Height;
                        _bilibiliFullScreenMainGrid.RowDefinitions[0].Height = new GridLength(0);
                    }
                }
            }

            _bilibiliFullScreenTabGrid = BilibiliTab?.Content as Grid;
            if (_bilibiliFullScreenTabGrid is not null)
            {
                _bilibiliContentMarginBeforeFullScreen = _bilibiliFullScreenTabGrid.Margin;
                _bilibiliFullScreenTabGrid.Margin = new Thickness(0);
                if (_bilibiliFullScreenTabGrid.RowDefinitions.Count > 0)
                {
                    _bilibiliToolbarHeightBeforeFullScreen = _bilibiliFullScreenTabGrid.RowDefinitions[0].Height;
                    _bilibiliFullScreenTabGrid.RowDefinitions[0].Height = new GridLength(0);
                }
            }

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            // 不置顶，避免 B 站全屏播放时压住其他应用，影响 Alt+Tab 或任务栏切换。
            Topmost = false;
            return;
        }

        if (Content is Grid restoreRootGrid && _sidebarWidthBeforeBilibiliFullScreen is { } sidebarWidth)
        {
            restoreRootGrid.ColumnDefinitions[0].Width = sidebarWidth;
        }

        if (_bilibiliFullScreenMainGrid is not null)
        {
            Grid.SetColumn(_bilibiliFullScreenMainGrid, 1);
            Grid.SetColumnSpan(_bilibiliFullScreenMainGrid, 1);
            if (_mainMarginBeforeBilibiliFullScreen is { } mainMargin)
            {
                _bilibiliFullScreenMainGrid.Margin = mainMargin;
            }

            if (_headerHeightBeforeBilibiliFullScreen is { } headerHeight && _bilibiliFullScreenMainGrid.RowDefinitions.Count > 0)
            {
                _bilibiliFullScreenMainGrid.RowDefinitions[0].Height = headerHeight;
            }
        }

        if (_bilibiliFullScreenTabGrid is not null)
        {
            if (_bilibiliContentMarginBeforeFullScreen is { } contentMargin)
            {
                _bilibiliFullScreenTabGrid.Margin = contentMargin;
            }

            if (_bilibiliToolbarHeightBeforeFullScreen is { } toolbarHeight && _bilibiliFullScreenTabGrid.RowDefinitions.Count > 0)
            {
                _bilibiliFullScreenTabGrid.RowDefinitions[0].Height = toolbarHeight;
            }
        }

        Topmost = _topmostBeforeBilibiliFullScreen;
        ResizeMode = _resizeModeBeforeBilibiliFullScreen;
        WindowStyle = _windowStyleBeforeBilibiliFullScreen;
        WindowState = _windowStateBeforeBilibiliFullScreen;

        _bilibiliFullScreen = false;
        _bilibiliFullScreenMainGrid = null;
        _bilibiliFullScreenTabGrid = null;
        _sidebarWidthBeforeBilibiliFullScreen = null;
        _headerHeightBeforeBilibiliFullScreen = null;
        _bilibiliToolbarHeightBeforeFullScreen = null;
        _mainMarginBeforeBilibiliFullScreen = null;
        _bilibiliContentMarginBeforeFullScreen = null;
    }

    private async void OpenWeChat_Click(object sender, RoutedEventArgs e)
    {
        await LaunchChatClientAsync("微信");
    }

    private async void OpenQQ_Click(object sender, RoutedEventArgs e)
    {
        await LaunchChatClientAsync("QQ");
    }

    private void OpenWeChatDownload_Click(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl(WeChatHomeUrl);
    }

    private void OpenQQDownload_Click(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl(QQHomeUrl);
    }

    private async Task LaunchChatClientAsync(string name)
    {
        var isQQ = string.Equals(name, "QQ", StringComparison.OrdinalIgnoreCase);
        var downloadUrl = isQQ ? QQHomeUrl : WeChatHomeUrl;

        var path = FindChatClientExecutable(name);
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            _chatAppCurrentName = name;
            _chatAppCurrentUrl = downloadUrl;
            ChatAppsPlaceholder.Visibility = Visibility.Collapsed;
            ChatAppsNativeHost.Visibility = Visibility.Visible;
            ChatAppsNativeHost.UpdateLayout();

            if (_embeddedChatWindows.TryGetValue(name, out var existingHandle) && IsWindow(existingHandle))
            {
                ShowEmbeddedChatWindow(name, existingHandle);
                return;
            }

            var process = StartChatClient(path);
            var handle = await WaitForChatClientWindowAsync(name, path, process?.Id);
            if (handle == IntPtr.Zero)
            {
                ChatAppsPlaceholder.Visibility = Visibility.Visible;
                ChatAppsNativeHost.Visibility = Visibility.Collapsed;
                return;
            }

            EmbedChatWindow(name, handle);
            return;
        }

        OpenExternalUrl(downloadUrl);
    }

    private static Process? StartChatClient(string path)
    {
        try
        {
            return Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            return null;
        }
    }

    private async Task<IntPtr> WaitForChatClientWindowAsync(string appName, string path, int? startedProcessId)
    {
        for (var i = 0; i < 40; i++)
        {
            var handle = FindChatClientWindow(appName, path, startedProcessId);
            if (handle != IntPtr.Zero)
            {
                return handle;
            }

            await Task.Delay(150);
        }

        return IntPtr.Zero;
    }

    private static IntPtr FindChatClientWindow(string appName, string path, int? startedProcessId)
    {
        var expectedNames = GetPreferredChatExecutableNames(appName)
            .Select(name => Path.GetFileNameWithoutExtension(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var expectedPath = Path.GetFullPath(path);
        var candidates = new List<IntPtr>();

        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle))
            {
                return true;
            }

            GetWindowThreadProcessId(handle, out var processId);
            if (processId == 0)
            {
                return true;
            }

            if (IsExpectedChatProcess(processId, startedProcessId, expectedNames, expectedPath))
            {
                candidates.Add(handle);
            }

            return true;
        }, IntPtr.Zero);

        return candidates
            .OrderByDescending(GetWindowTextLength)
            .FirstOrDefault();
    }

    private static bool IsExpectedChatProcess(
        uint processId,
        int? startedProcessId,
        HashSet<string> expectedNames,
        string expectedPath)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            if (startedProcessId is { } id && process.Id == id)
            {
                return true;
            }

            if (!expectedNames.Contains(process.ProcessName))
            {
                return false;
            }

            try
            {
                var processPath = process.MainModule?.FileName;
                return string.IsNullOrWhiteSpace(processPath)
                    || string.Equals(Path.GetFullPath(processPath), expectedPath, StringComparison.OrdinalIgnoreCase)
                    || processPath.Contains("Tencent", StringComparison.OrdinalIgnoreCase)
                    || processPath.Contains("微信", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return true;
            }
        }
        catch
        {
            return false;
        }
    }

    private void EmbedChatWindow(string name, IntPtr handle)
    {
        ChatAppsPlaceholder.Visibility = Visibility.Collapsed;
        ChatAppsNativeHost.Visibility = Visibility.Visible;
        ChatAppsNativeHost.UpdateLayout();
        var parentHandle = ChatAppsNativeHost.WindowHandle;
        if (parentHandle == IntPtr.Zero)
        {
            ChatAppsPlaceholder.Visibility = Visibility.Visible;
            ChatAppsNativeHost.Visibility = Visibility.Collapsed;
            return;
        }

        var style = GetWindowLong(handle, GwlStyle);
        style &= ~WsCaption;
        style &= ~WsThickFrame;
        style &= ~WsPopup;
        style |= WsChild | WsVisible;
        ShowWindow(handle, SwRestore);
        SetWindowLong(handle, GwlStyle, style);
        SetParent(handle, parentHandle);
        SetWindowPos(handle, IntPtr.Zero, 0, 0, 1, 1, SwpNoZOrder | SwpNoActivate | SwpFrameChanged);

        _embeddedChatWindows[name] = handle;
        ShowEmbeddedChatWindow(name, handle);
    }

    private void ShowEmbeddedChatWindow(string name, IntPtr handle)
    {
        foreach (var (otherName, otherHandle) in _embeddedChatWindows.ToArray())
        {
            if (!IsWindow(otherHandle))
            {
                _embeddedChatWindows.Remove(otherName);
                continue;
            }

            ShowWindow(otherHandle, string.Equals(otherName, name, StringComparison.OrdinalIgnoreCase) ? SwShow : SwHide);
        }

        _activeEmbeddedChatWindow = handle;
        ShowWindow(handle, SwShow);
        ResizeEmbeddedChatWindow();
    }

    private void ResizeEmbeddedChatWindow()
    {
        if (_activeEmbeddedChatWindow == IntPtr.Zero || !IsWindow(_activeEmbeddedChatWindow))
        {
            return;
        }

        var parentHandle = ChatAppsNativeHost.WindowHandle;
        var width = 0;
        var height = 0;
        if (parentHandle != IntPtr.Zero && GetClientRect(parentHandle, out var clientRect))
        {
            width = clientRect.Right - clientRect.Left;
            height = clientRect.Bottom - clientRect.Top;
        }

        if (width <= 0 || height <= 0)
        {
            var source = PresentationSource.FromVisual(this);
            var transform = source?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            width = Math.Max(1, (int)Math.Round(ChatAppsNativeHost.ActualWidth * transform.M11));
            height = Math.Max(1, (int)Math.Round(ChatAppsNativeHost.ActualHeight * transform.M22));
        }

        SetWindowPos(
            _activeEmbeddedChatWindow,
            IntPtr.Zero,
            0,
            0,
            Math.Max(1, width),
            Math.Max(1, height),
            SwpNoZOrder | SwpNoActivate | SwpShowWindow);
    }

    private void DetachEmbeddedChatWindows()
    {
        foreach (var handle in _embeddedChatWindows.Values)
        {
            if (!IsWindow(handle))
            {
                continue;
            }

            SetParent(handle, IntPtr.Zero);
            ShowWindow(handle, SwShow);
        }

        _embeddedChatWindows.Clear();
        _activeEmbeddedChatWindow = IntPtr.Zero;
    }

    private static string? FindChatClientExecutable(string appName)
    {
        foreach (var executableName in GetPreferredChatExecutableNames(appName))
        {
            foreach (var candidate in GetChatClientExecutableCandidates(appName, executableName))
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                var normalized = NormalizeExecutablePath(candidate);
                var fileName = Path.GetFileName(normalized);
                var isExpectedLauncher = GetPreferredChatExecutableNames(appName)
                    .Any(name => string.Equals(fileName, name, StringComparison.OrdinalIgnoreCase));

                if (File.Exists(normalized) && isExpectedLauncher)
                {
                    return normalized;
                }
            }
        }

        return null;
    }

    private static IReadOnlyList<string> GetPreferredChatExecutableNames(string appName)
    {
        return string.Equals(appName, "QQ", StringComparison.OrdinalIgnoreCase)
            ? ["QQ.exe", "QQScLauncher.exe"]
            : ["Weixin.exe", "WeChat.exe"];
    }

    private static IEnumerable<string> GetChatClientExecutableCandidates(string appName, string executableName)
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        if (string.Equals(appName, "QQ", StringComparison.OrdinalIgnoreCase))
        {
            yield return Path.Combine(programFiles, "Tencent", "QQNT", executableName);
            yield return Path.Combine(programFilesX86, "Tencent", "QQNT", executableName);
            yield return Path.Combine(localAppData, "Programs", "Tencent", "QQNT", executableName);
            yield return Path.Combine(localAppData, "Tencent", "QQNT", executableName);
            yield return Path.Combine(programFiles, "Tencent", "QQ", "Bin", executableName);
            yield return Path.Combine(programFilesX86, "Tencent", "QQ", "Bin", executableName);
            yield return Path.Combine(programFiles, "Tencent", "QQ", "Bin", "QQScLauncher.exe");
            yield return Path.Combine(programFilesX86, "Tencent", "QQ", "Bin", "QQScLauncher.exe");
        }
        else
        {
            yield return Path.Combine("D:\\", "微信", "Weixin", executableName);
            yield return Path.Combine("D:\\", "微信", "WeChat", executableName);
            yield return Path.Combine(programFiles, "Tencent", "WeChat", executableName);
            yield return Path.Combine(programFilesX86, "Tencent", "WeChat", executableName);
            yield return Path.Combine(programFiles, "Tencent", "Weixin", executableName);
            yield return Path.Combine(programFilesX86, "Tencent", "Weixin", executableName);
            yield return Path.Combine(localAppData, "Tencent", "WeChat", executableName);
            yield return Path.Combine(localAppData, "Programs", "Tencent", "WeChat", executableName);
            yield return Path.Combine(localAppData, "Tencent", "Weixin", executableName);
            yield return Path.Combine(localAppData, "Programs", "Tencent", "Weixin", executableName);
        }

        foreach (var registryPath in FindExecutablesFromUninstallRegistry(appName, executableName))
        {
            yield return registryPath;
        }

        foreach (var pathCandidate in FindExecutablesFromPath(executableName))
        {
            yield return pathCandidate;
        }
    }

    private static IEnumerable<string> FindExecutablesFromPath(string executableName)
    {
        var pathValue = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathValue))
        {
            yield break;
        }

        foreach (var folder in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            yield return Path.Combine(folder.Trim(), executableName);
        }
    }

    private static IEnumerable<string> FindExecutablesFromUninstallRegistry(string appName, string executableName)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var uninstallKey = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstallKey is null)
                {
                    continue;
                }

                foreach (var subKeyName in uninstallKey.GetSubKeyNames())
                {
                    using var appKey = uninstallKey.OpenSubKey(subKeyName);
                    var displayName = appKey?.GetValue("DisplayName")?.ToString() ?? string.Empty;
                    if (!IsChatClientDisplayName(displayName, appName))
                    {
                        continue;
                    }

                    var installLocation = appKey?.GetValue("InstallLocation")?.ToString();
                    if (!string.IsNullOrWhiteSpace(installLocation))
                    {
                        yield return Path.Combine(installLocation, executableName);
                        yield return Path.Combine(installLocation, "Bin", executableName);
                    }

                    var displayIcon = appKey?.GetValue("DisplayIcon")?.ToString();
                    if (!string.IsNullOrWhiteSpace(displayIcon))
                    {
                        yield return displayIcon;
                    }
                }
            }
        }
    }

    private static bool IsChatClientDisplayName(string displayName, string appName)
    {
        if (string.Equals(appName, "QQ", StringComparison.OrdinalIgnoreCase))
        {
            return displayName.Contains("QQ", StringComparison.OrdinalIgnoreCase)
                && !displayName.Contains("浏览器", StringComparison.OrdinalIgnoreCase)
                && !displayName.Contains("Browser", StringComparison.OrdinalIgnoreCase);
        }

        return displayName.Contains("WeChat", StringComparison.OrdinalIgnoreCase)
            || displayName.Contains("微信", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeExecutablePath(string path)
    {
        var trimmed = path.Trim().Trim('"');
        var exeIndex = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIndex >= 0)
        {
            trimmed = trimmed[..(exeIndex + 4)];
        }

        return Environment.ExpandEnvironmentVariables(trimmed);
    }

    private async Task OpenChatAppAsync(string name, string url)
    {
        _chatAppCurrentName = name;
        _chatAppCurrentUrl = url;

        ShowChatAppWebView(name);
        await EnsureChatAppWebViewAsync(name, url);
    }

    private async void ChatAppsHome_Click(object sender, RoutedEventArgs e)
    {
        await EnsureCurrentChatAppWebViewAsync();
        NavigateChatApp(_chatAppCurrentUrl);
    }

    private async void ChatAppsRefresh_Click(object sender, RoutedEventArgs e)
    {
        await EnsureCurrentChatAppWebViewAsync();
        GetChatAppWebView(_chatAppCurrentName).CoreWebView2?.Reload();
    }

    private async void ChatAppsBack_Click(object sender, RoutedEventArgs e)
    {
        await EnsureCurrentChatAppWebViewAsync();
        var webView = GetChatAppWebView(_chatAppCurrentName);
        if (webView.CoreWebView2?.CanGoBack == true)
        {
            webView.CoreWebView2.GoBack();
        }
    }

    private async void ChatAppsForward_Click(object sender, RoutedEventArgs e)
    {
        await EnsureCurrentChatAppWebViewAsync();
        var webView = GetChatAppWebView(_chatAppCurrentName);
        if (webView.CoreWebView2?.CanGoForward == true)
        {
            webView.CoreWebView2.GoForward();
        }
    }

    private async void ClearChatAppsLogin_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "清除后需要重新登录微信和 QQ。确定清除本机保存的微信/QQ登录状态吗？",
            "清除微信/QQ登录",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await EnsureCurrentChatAppWebViewAsync();
        try
        {
            foreach (var (name, url, webView) in GetChatAppProviders())
            {
                if (!_chatAppsInitialized.Contains(name) || webView.CoreWebView2 is null)
                {
                    continue;
                }

                webView.CoreWebView2.CookieManager.DeleteAllCookies();
                await webView.CoreWebView2.ExecuteScriptAsync("try{localStorage.clear();sessionStorage.clear();}catch(e){}");
                webView.CoreWebView2.Navigate(url);
            }

            ChatAppsStatusText.Text = "已清除微信/QQ登录状态，请重新登录。";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"清除微信/QQ登录状态失败：{ex.Message}", "微信/QQ", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task EnsureCurrentChatAppWebViewAsync()
    {
        await EnsureChatAppWebViewAsync(_chatAppCurrentName, _chatAppCurrentUrl);
    }

    private async Task EnsureChatAppWebViewAsync(string name, string url)
    {
        if (_chatAppsInitialized.Contains(name) || _chatAppsInitializing.Contains(name))
        {
            return;
        }

        _chatAppsInitializing.Add(name);
        SetChatAppsStatusFor(name, $"正在初始化{name}浏览器环境...");

        try
        {
            var webView = GetChatAppWebView(name);
            var environment = await GetChatAppsEnvironmentAsync();
            await webView.EnsureCoreWebView2Async(environment);
            webView.ZoomFactor = string.Equals(name, "QQ", StringComparison.OrdinalIgnoreCase) ? 0.92 : 0.95;

            ConfigureChatAppWebView(name, url, webView);
            _chatAppsInitialized.Add(name);
            ChatAppsPlaceholder.Visibility = Visibility.Collapsed;
            ShowChatAppWebView(name);
            SetChatAppsStatusFor(name, $"正在打开{name}。第一次使用请按页面提示登录。");
            webView.CoreWebView2?.Navigate(url);
        }
        catch (Exception ex)
        {
            SetChatAppsStatusFor(name, $"{name}浏览器初始化失败。");
            MessageBox.Show(
                $"无法打开{name}：{ex.Message}\n\n如果这台电脑没有 WebView2 Runtime，请先安装 Microsoft Edge WebView2 Runtime。",
                "微信/QQ",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _chatAppsInitializing.Remove(name);
        }
    }

    private async Task<CoreWebView2Environment> GetChatAppsEnvironmentAsync()
    {
        if (_chatAppsEnvironment is not null)
        {
            return _chatAppsEnvironment;
        }

        var userDataFolder = Path.Combine(AppStorage.SettingsFolder, "ChatAppsWebView");
        Directory.CreateDirectory(userDataFolder);
        _chatAppsEnvironment = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder);
        return _chatAppsEnvironment;
    }

    private void ConfigureChatAppWebView(string name, string homeUrl, WebView2 webView)
    {
        if (webView.CoreWebView2 is not { } core)
        {
            return;
        }

        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = true;
        core.Settings.IsZoomControlEnabled = true;
        core.Settings.AreDefaultScriptDialogsEnabled = true;

        core.NavigationStarting += (_, _) =>
        {
            SetChatAppsStatusFor(name, $"{name}正在加载...");
        };

        core.NavigationCompleted += (_, args) =>
        {
            SetChatAppsStatusFor(name, args.IsSuccess
                ? $"{name}已打开。登录状态会自动保存在本机，软件更新后仍会保留。"
                : $"{name}加载失败：{args.WebErrorStatus}");
        };

        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            if (string.IsNullOrWhiteSpace(args.Uri))
            {
                return;
            }

            SetChatAppsStatusFor(name, $"正在软件内打开{name}新页面...");
            webView.CoreWebView2?.Navigate(args.Uri);
        };

        core.ProcessFailed += (_, args) =>
        {
            SetChatAppsStatusFor(name, $"{name}浏览器进程异常：{args.ProcessFailedKind}");
        };
    }

    private void NavigateChatApp(string url)
    {
        var webView = GetChatAppWebView(_chatAppCurrentName);
        if (webView.CoreWebView2 is null)
        {
            return;
        }

        webView.CoreWebView2.Navigate(url);
    }

    private void ShowChatAppWebView(string name)
    {
        ChatAppsPlaceholder.Visibility = Visibility.Collapsed;
        foreach (var (_, _, webView) in GetChatAppProviders())
        {
            webView.Visibility = Visibility.Collapsed;
        }

        GetChatAppWebView(name).Visibility = Visibility.Visible;
    }

    private void SetChatAppsStatusFor(string name, string message)
    {
        if (string.Equals(_chatAppCurrentName, name, StringComparison.OrdinalIgnoreCase))
        {
            ChatAppsStatusText.Text = message;
        }
    }

    private WebView2 GetChatAppWebView(string name)
    {
        return string.Equals(name, "QQ", StringComparison.OrdinalIgnoreCase)
            ? QQWebView
            : WeChatWebView;
    }

    private IEnumerable<(string Name, string Url, WebView2 WebView)> GetChatAppProviders()
    {
        yield return ("微信", WeChatHomeUrl, WeChatWebView);
        yield return ("QQ", QQHomeUrl, QQWebView);
    }

    private const int GwlStyle = -16;
    private const int WsChild = 0x40000000;
    private const int WsVisible = 0x10000000;
    private const int WsCaption = 0x00C00000;
    private const int WsThickFrame = 0x00040000;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int SwHide = 0;
    private const int SwShow = 5;
    private const int SwRestore = 9;
    private const int SwpNoZOrder = 0x0004;
    private const int SwpNoActivate = 0x0010;
    private const int SwpFrameChanged = 0x0020;
    private const int SwpShowWindow = 0x0040;

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr handle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr handle, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr handle, int index, int newLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr childHandle, IntPtr newParentHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveWindow(IntPtr handle, int x, int y, int width, int height, bool repaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfterHandle, int x, int y, int width, int height, int flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr handle, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr handle, int command);

    private async void AiGemini_Click(object sender, RoutedEventArgs e)
    {
        await OpenAiProviderAsync("Gemini", AiGeminiUrl);
    }

    private async void AiGpt_Click(object sender, RoutedEventArgs e)
    {
        await OpenAiProviderAsync("GPT", AiGptUrl);
    }

    private async void AiQwen_Click(object sender, RoutedEventArgs e)
    {
        await OpenAiProviderAsync("Qwen", AiQwenUrl);
    }

    private async void AiDoubao_Click(object sender, RoutedEventArgs e)
    {
        await OpenAiProviderAsync("豆包", AiDoubaoUrl);
    }

    private async void AiDeepSeek_Click(object sender, RoutedEventArgs e)
    {
        await OpenAiProviderAsync("DeepSeek", AiDeepSeekUrl);
    }

    private async Task OpenAiProviderAsync(string name, string url)
    {
        _aiCurrentName = name;
        _aiCurrentUrl = url;

        ShowAiWebView(name);
        await EnsureAiWebViewAsync(name, url);
    }

    private async void AiRefresh_Click(object sender, RoutedEventArgs e)
    {
        await EnsureCurrentAiWebViewAsync();
        GetAiWebView(_aiCurrentName).CoreWebView2?.Reload();
    }

    private async void AiBack_Click(object sender, RoutedEventArgs e)
    {
        await EnsureCurrentAiWebViewAsync();
        var webView = GetAiWebView(_aiCurrentName);
        if (webView.CoreWebView2?.CanGoBack == true)
        {
            webView.CoreWebView2.GoBack();
        }
    }

    private async void AiForward_Click(object sender, RoutedEventArgs e)
    {
        await EnsureCurrentAiWebViewAsync();
        var webView = GetAiWebView(_aiCurrentName);
        if (webView.CoreWebView2?.CanGoForward == true)
        {
            webView.CoreWebView2.GoForward();
        }
    }

    private async void ClearAiLogin_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            "清除后需要重新登录 Gemini、GPT、Qwen、豆包和 DeepSeek。确定清除本机保存的 AI 登录状态吗？",
            "清除 AI 登录",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await EnsureCurrentAiWebViewAsync();
        try
        {
            foreach (var (name, url, webView) in GetAiProviders())
            {
                if (!_aiInitializedProviders.Contains(name) || webView.CoreWebView2 is null)
                {
                    continue;
                }

                webView.CoreWebView2.CookieManager.DeleteAllCookies();
                await webView.CoreWebView2.ExecuteScriptAsync("try{localStorage.clear();sessionStorage.clear();}catch(e){}");
                webView.CoreWebView2.Navigate(url);
            }

            AiStatusText.Text = "已清除 AI 登录状态，请重新登录需要使用的网站。";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"清除 AI 登录状态失败：{ex.Message}", "AI", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task EnsureCurrentAiWebViewAsync()
    {
        await EnsureAiWebViewAsync(_aiCurrentName, _aiCurrentUrl);
    }

    private async Task EnsureAiWebViewAsync(string name, string url)
    {
        if (_aiInitializedProviders.Contains(name) || _aiInitializingProviders.Contains(name))
        {
            return;
        }

        _aiInitializingProviders.Add(name);
        SetAiStatusFor(name, $"正在初始化{name}浏览器环境...");

        try
        {
            var webView = GetAiWebView(name);
            var environment = await GetAiEnvironmentAsync();
            await webView.EnsureCoreWebView2Async(environment);
            webView.ZoomFactor = 0.95;

            ConfigureAiWebView(name, webView);
            _aiInitializedProviders.Add(name);
            AiPlaceholder.Visibility = Visibility.Collapsed;
            ShowAiWebView(name);
            SetAiStatusFor(name, $"正在打开{name}。第一次使用请按页面提示登录。");
            webView.CoreWebView2?.Navigate(url);
        }
        catch (Exception ex)
        {
            SetAiStatusFor(name, $"{name}浏览器初始化失败。");
            MessageBox.Show(
                $"无法打开{name}：{ex.Message}\n\n如果这台电脑没有 WebView2 Runtime，请先安装 Microsoft Edge WebView2 Runtime。",
                "AI",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _aiInitializingProviders.Remove(name);
        }
    }

    private async Task<CoreWebView2Environment> GetAiEnvironmentAsync()
    {
        if (_aiEnvironment is not null)
        {
            return _aiEnvironment;
        }

        var userDataFolder = Path.Combine(AppStorage.SettingsFolder, "AiWebView");
        Directory.CreateDirectory(userDataFolder);
        _aiEnvironment = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder);
        return _aiEnvironment;
    }

    private void ConfigureAiWebView(string name, WebView2 webView)
    {
        if (webView.CoreWebView2 is not { } core)
        {
            return;
        }

        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = true;
        core.Settings.IsZoomControlEnabled = true;
        core.Settings.AreDefaultScriptDialogsEnabled = true;

        core.NavigationStarting += (_, _) =>
        {
            SetAiStatusFor(name, $"{name}正在加载...");
        };

        core.NavigationCompleted += (_, args) =>
        {
            SetAiStatusFor(name, args.IsSuccess
                ? $"{name}已打开。切换到其他 AI 再切回来时，本页状态会保留到关闭软件为止。"
                : $"{name}加载失败：{args.WebErrorStatus}");
        };

        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            if (string.IsNullOrWhiteSpace(args.Uri))
            {
                return;
            }

            SetAiStatusFor(name, $"正在软件内打开{name}新页面...");
            webView.CoreWebView2?.Navigate(args.Uri);
        };

        core.ProcessFailed += (_, args) =>
        {
            SetAiStatusFor(name, $"{name}浏览器进程异常：{args.ProcessFailedKind}");
        };
    }

    private void ShowAiWebView(string name)
    {
        AiPlaceholder.Visibility = Visibility.Collapsed;
        foreach (var (_, _, webView) in GetAiProviders())
        {
            webView.Visibility = Visibility.Collapsed;
        }

        GetAiWebView(name).Visibility = Visibility.Visible;
    }

    private void SetAiStatusFor(string name, string message)
    {
        if (string.Equals(_aiCurrentName, name, StringComparison.OrdinalIgnoreCase))
        {
            AiStatusText.Text = message;
        }
    }

    private WebView2 GetAiWebView(string name)
    {
        return name switch
        {
            "Gemini" => AiGeminiWebView,
            "Qwen" => AiQwenWebView,
            "豆包" => AiDoubaoWebView,
            "DeepSeek" => AiDeepSeekWebView,
            _ => AiGptWebView
        };
    }

    private IEnumerable<(string Name, string Url, WebView2 WebView)> GetAiProviders()
    {
        yield return ("Gemini", AiGeminiUrl, AiGeminiWebView);
        yield return ("GPT", AiGptUrl, AiGptWebView);
        yield return ("Qwen", AiQwenUrl, AiQwenWebView);
        yield return ("豆包", AiDoubaoUrl, AiDoubaoWebView);
        yield return ("DeepSeek", AiDeepSeekUrl, AiDeepSeekWebView);
    }

    private async void OpenAccount_Click(object sender, RoutedEventArgs e)
    {
        var accountWindow = new AccountWindow(_settings, _state)
        {
            Owner = this
        };

        if (accountWindow.ShowDialog() == true)
        {
            _settings = accountWindow.Settings;
            _state = accountWindow.State;
            AppStorage.Normalize(_state);
            AppStorage.SaveSettings(_settings);
            AppStorage.Save(_state);
            ServerUrlBox.Text = _settings.ServerUrl;
            SyncUserNameBox.Text = _settings.UserName;
            SetCurrentDate(_currentDate);
            RefreshSyncStatus();
            RefreshFriendAccountStatus();
            await PromptProfileIfNeededAsync();
            _ = LoadFriendsAsync(silent: true);
            StartFriendPollingIfNeeded();
        }
    }

    private async Task PromptProfileIfNeededAsync()
    {
        if (_settings.HasSeenProfilePrompt || string.IsNullOrWhiteSpace(_settings.AuthToken))
        {
            return;
        }

        try
        {
            var profile = await SyncClient.GetProfileAsync(_settings.ServerUrl, _settings.AuthToken);
            if (!string.IsNullOrWhiteSpace(profile.Nickname) || !string.IsNullOrWhiteSpace(profile.AvatarData))
            {
                _settings.HasSeenProfilePrompt = true;
                AppStorage.SaveSettings(_settings);
                return;
            }

            var result = await ShowProfileSetupWindowAsync(profile);
            _settings.HasSeenProfilePrompt = true;
            AppStorage.SaveSettings(_settings);
            if (result is not null)
            {
                await SyncClient.UpdateProfileAsync(_settings.ServerUrl, _settings.AuthToken, result.Value.Nickname, result.Value.AvatarData);
            }
        }
        catch
        {
            // 资料弹窗不阻断主程序使用，网络恢复后还可以继续聊天和同步。
        }
    }

    private async Task<ProfileSetupResult?> ShowProfileSetupWindowAsync(UserProfileInfo profile)
    {
        var window = new Window
        {
            Title = "设置个人资料",
            Owner = this,
            Width = 460,
            Height = 430,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)new BrushConverter().ConvertFromString("#F4F7F6")!
        };

        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = "设置头像和昵称", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("InkBrush") });
        root.Children.Add(new TextBlock { Text = "好友聊天时会显示这些资料，也可以先跳过。", Foreground = (Brush)FindResource("MutedBrush"), Margin = new Thickness(0, 8, 0, 18), TextWrapping = TextWrapping.Wrap });

        var avatarData = profile.AvatarData ?? string.Empty;
        var avatarBorder = new Border
        {
            Width = 86,
            Height = 86,
            CornerRadius = new CornerRadius(43),
            Background = (Brush)new BrushConverter().ConvertFromString("#DDEBE6")!,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 12)
        };
        var avatarImage = new Image { Stretch = Stretch.UniformToFill, Source = ChatMessageView.TryCreateImage(avatarData) };
        var avatarInitial = new TextBlock { Text = "我", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("InkBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        avatarBorder.Child = new Grid { Children = { avatarImage, avatarInitial } };
        root.Children.Add(avatarBorder);

        var chooseButton = new Button { Content = "选择头像", Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 0, 16) };
        chooseButton.Click += async (_, _) =>
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择头像",
                Filter = "图片文件 (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg"
            };

            if (dialog.ShowDialog(window) == true)
            {
                avatarData = await BuildImageDataUrlAsync(dialog.FileName);
                avatarImage.Source = ChatMessageView.TryCreateImage(avatarData);
            }
        };
        root.Children.Add(chooseButton);

        root.Children.Add(new TextBlock { Text = "昵称", Foreground = (Brush)FindResource("MutedBrush"), Margin = new Thickness(0, 0, 0, 6) });
        var nicknameBox = new TextBox { Text = profile.Nickname, Height = 38, MaxLength = 30, VerticalContentAlignment = VerticalAlignment.Center };
        root.Children.Add(nicknameBox);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
        var skipButton = new Button { Content = "跳过", Style = (Style)FindResource("QuietButton"), Padding = new Thickness(16, 7, 16, 7) };
        var saveButton = new Button { Content = "保存", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(10, 0, 0, 0) };
        buttons.Children.Add(skipButton);
        buttons.Children.Add(saveButton);
        root.Children.Add(buttons);

        ProfileSetupResult? result = null;
        skipButton.Click += (_, _) => window.DialogResult = false;
        saveButton.Click += (_, _) =>
        {
            result = new ProfileSetupResult(nicknameBox.Text.Trim(), avatarData);
            window.DialogResult = true;
        };

        window.Content = root;
        window.ShowDialog();
        return result;
    }

    private readonly record struct ProfileSetupResult(string Nickname, string AvatarData);

    private void DailyNoteBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingUi)
        {
            return;
        }

        _currentRecord.DailyNote = DailyNoteBox.Text;
        if (HistoryNoteBox.Text != DailyNoteBox.Text)
        {
            HistoryNoteBox.Text = DailyNoteBox.Text;
        }

        SaveAndRefresh();
    }

    private void HistoryNoteBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingUi)
        {
            return;
        }

        _currentRecord.DailyNote = HistoryNoteBox.Text;
        if (DailyNoteBox.Text != HistoryNoteBox.Text)
        {
            DailyNoteBox.Text = HistoryNoteBox.Text;
        }

        SaveAndRefresh();
    }

    private void FocusGoalBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingUi)
        {
            return;
        }

        _currentRecord.FocusGoal = FocusGoalBox.Text;
        SaveAndRefresh();
    }

    private void MoodBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi)
        {
            return;
        }

        _currentRecord.Mood = (MoodBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "平稳";
        SaveAndRefresh();
    }

    private void SelectMood(string mood)
    {
        foreach (ComboBoxItem item in MoodBox.Items)
        {
            if (item.Content?.ToString() == mood)
            {
                MoodBox.SelectedItem = item;
                return;
            }
        }

        MoodBox.SelectedIndex = 1;
    }

    private void HistorySearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshHistoryList();
    }

    private void HistoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi || HistoryList.SelectedItem is not HistoryRecordView item)
        {
            return;
        }

        if (item.Record.DateKey != _currentRecord.DateKey)
        {
            SetCurrentDate(item.Record.Date);
        }
    }

    private void TasksGrid_CurrentCellChanged(object sender, EventArgs e)
    {
        SaveAndRefresh();
    }

    private void PlanGrid_CurrentCellChanged(object sender, EventArgs e)
    {
        SavePlanChanges();
    }

    private void Tasks_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (TaskItem task in e.NewItems)
            {
                task.PropertyChanged += Task_PropertyChanged;
            }
        }

        if (e.OldItems is not null)
        {
            foreach (TaskItem task in e.OldItems)
            {
                task.PropertyChanged -= Task_PropertyChanged;
            }
        }

        SaveAndRefresh();
    }

    private void Sessions_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        SaveAndRefresh();
    }

    private void Task_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is TaskItem task)
        {
            task.UpdatedAt = DateTime.Now;
        }

        SaveAndRefresh();
    }

    private void Plans_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (PlanItem plan in e.NewItems)
            {
                plan.PropertyChanged += Plan_PropertyChanged;
            }
        }

        if (e.OldItems is not null)
        {
            foreach (PlanItem plan in e.OldItems)
            {
                plan.PropertyChanged -= Plan_PropertyChanged;
            }
        }

        SavePlanChanges();
    }

    private void Plan_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is PlanItem plan && e.PropertyName == nameof(PlanItem.Content))
        {
            EnsureTaskForPlan(plan, updateLinkedTitle: true);
            SaveAndRefresh();
            return;
        }

        SavePlanChanges();
    }

    private void Memos_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (MemoItem memo in e.NewItems)
            {
                memo.PropertyChanged += Memo_PropertyChanged;
            }
        }

        if (e.OldItems is not null)
        {
            foreach (MemoItem memo in e.OldItems)
            {
                memo.PropertyChanged -= Memo_PropertyChanged;
            }
        }

        SaveMemosAndRefresh();
    }

    private void Memo_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        SaveMemosAndRefresh();
    }

    private void FocusMode_Click(object sender, RoutedEventArgs e)
    {
        ResetTimerForMode(FocusSessionKind.Focus);
    }

    private void ShortBreakMode_Click(object sender, RoutedEventArgs e)
    {
        ResetTimerForMode(FocusSessionKind.ShortBreak);
    }

    private void LongBreakMode_Click(object sender, RoutedEventArgs e)
    {
        ResetTimerForMode(FocusSessionKind.LongBreak);
    }

    private void StartPause_Click(object sender, RoutedEventArgs e)
    {
        if (_timer.IsEnabled)
        {
            _timer.Stop();
            StartPauseButton.Content = "继续";
            TimerStatusText.Text = "已暂停";
            return;
        }

        if (_remaining <= TimeSpan.Zero)
        {
            ResetTimerForMode(_timerKind);
        }

        _sessionStartedAt = DateTime.Now;
        _timer.Start();
        StartPauseButton.Content = "暂停";
        TimerStatusText.Text = _timerKind == FocusSessionKind.Focus ? "正在专注" : "正在休息";
    }

    private void ResetTimer_Click(object sender, RoutedEventArgs e)
    {
        ResetTimerForMode(_timerKind);
    }

    private void CompleteFocusNow_Click(object sender, RoutedEventArgs e)
    {
        CompleteCurrentTimer(manual: true);
    }

    private void DurationBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingUi || _timer is null || _timer.IsEnabled || FocusMinutesBox is null)
        {
            return;
        }

        ResetTimerForMode(_timerKind);
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        _remaining = _remaining.Subtract(TimeSpan.FromSeconds(1));
        if (_remaining <= TimeSpan.Zero)
        {
            _remaining = TimeSpan.Zero;
            UpdateTimerDisplay();
            CompleteCurrentTimer(manual: false);
            return;
        }

        UpdateTimerDisplay();
    }

    private void ResetTimerForMode(FocusSessionKind kind)
    {
        _timer.Stop();
        _timerKind = kind;
        _duration = TimeSpan.FromMinutes(GetDurationMinutes(kind));
        _remaining = _duration;
        StartPauseButton.Content = "开始";
        TimerStatusText.Text = kind == FocusSessionKind.Focus ? "选择任务后开始专注" : "休息一下再回来";
        UpdateModeButtons();
        UpdateTimerDisplay();
    }

    private int GetDurationMinutes(FocusSessionKind kind)
    {
        var source = kind switch
        {
            FocusSessionKind.ShortBreak => ShortBreakMinutesBox.Text,
            FocusSessionKind.LongBreak => LongBreakMinutesBox.Text,
            _ => FocusMinutesBox.Text
        };

        if (int.TryParse(source, out var minutes))
        {
            return Math.Clamp(minutes, 1, 180);
        }

        return kind switch
        {
            FocusSessionKind.ShortBreak => 5,
            FocusSessionKind.LongBreak => 15,
            _ => 25
        };
    }

    private void UpdateModeButtons()
    {
        FocusModeButton.Style = (Style)FindResource(_timerKind == FocusSessionKind.Focus ? "PrimaryButton" : "QuietButton");
        ShortBreakModeButton.Style = (Style)FindResource(_timerKind == FocusSessionKind.ShortBreak ? "PrimaryButton" : "QuietButton");
        LongBreakModeButton.Style = (Style)FindResource(_timerKind == FocusSessionKind.LongBreak ? "PrimaryButton" : "QuietButton");
        TimerModeText.Text = _timerKind switch
        {
            FocusSessionKind.ShortBreak => "短休息",
            FocusSessionKind.LongBreak => "长休息",
            _ => "专注时间"
        };
    }

    private void UpdateTimerDisplay()
    {
        TimerText.Text = $"{(int)_remaining.TotalMinutes:00}:{_remaining.Seconds:00}";
        var ratio = _duration.TotalSeconds <= 0 ? 0 : _remaining.TotalSeconds / _duration.TotalSeconds;
        const double dashUnits = 60.8;
        TimerProgressRing.StrokeDashArray = new DoubleCollection
        {
            Math.Max(0.01, ratio * dashUnits),
            Math.Max(0.01, (1 - ratio) * dashUnits)
        };
    }

    private void CompleteCurrentTimer(bool manual)
    {
        _timer.Stop();
        StartPauseButton.Content = "开始";

        var finishedKind = _timerKind;
        var minutes = Math.Max(1, (int)Math.Round(_duration.TotalMinutes));
        var selectedTask = FocusTaskComboBox.SelectedItem as TaskItem;
        var taskTitle = selectedTask?.Title ?? (finishedKind == FocusSessionKind.Focus ? "未绑定任务" : "休息");

        _currentRecord.FocusSessions.Add(new FocusSession
        {
            StartedAt = _sessionStartedAt == default ? DateTime.Now.AddMinutes(-minutes) : _sessionStartedAt,
            EndedAt = DateTime.Now,
            Minutes = minutes,
            TaskId = selectedTask?.Id ?? string.Empty,
            TaskTitle = taskTitle,
            Kind = finishedKind
        });

        if (finishedKind == FocusSessionKind.Focus && selectedTask is not null)
        {
            selectedTask.Pomodoros += 1;
        }

        SystemSounds.Asterisk.Play();
        var nextKind = finishedKind == FocusSessionKind.Focus
            ? (_currentRecord.FocusCount % 4 == 0 ? FocusSessionKind.LongBreak : FocusSessionKind.ShortBreak)
            : FocusSessionKind.Focus;

        SaveAndRefresh();
        ResetTimerForMode(nextKind);

        if (!manual)
        {
            var message = finishedKind == FocusSessionKind.Focus ? "专注完成，记得休息。" : "休息结束，回到专注吧。";
            MessageBox.Show(message, "番茄钟", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void RegisterAccount_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadAccountInputs(requirePassword: true, out var serverUrl, out var userName, out var password))
        {
            return;
        }

        await RunSyncActionAsync("正在注册账号...", async () =>
        {
            var auth = await SyncClient.RegisterAsync(serverUrl, userName, password);
            ApplyAuth(serverUrl, auth);
            await MergeCloudInternalAsync();
            await PromptProfileIfNeededAsync();
            MessageBox.Show("注册完成，已自动登录并同步本机数据。", "账号同步", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    private async void LoginAccount_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadAccountInputs(requirePassword: true, out var serverUrl, out var userName, out var password))
        {
            return;
        }

        await RunSyncActionAsync("正在登录...", async () =>
        {
            var auth = await SyncClient.LoginAsync(serverUrl, userName, password);
            ApplyAuth(serverUrl, auth);
            await MergeCloudInternalAsync();
            await PromptProfileIfNeededAsync();
            MessageBox.Show("登录完成，已合并同步云端数据。", "账号同步", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    private void LogoutAccount_Click(object sender, RoutedEventArgs e)
    {
        _settings.ServerUrl = SyncClient.NormalizeServerUrl(ServerUrlBox.Text);
        _settings.UserName = string.Empty;
        _settings.AuthToken = string.Empty;
        _settings.LastSyncAt = null;
        AppStorage.SaveSettings(_settings);
        _friendPollTimer.Stop();
        StopAutoSync();
        SyncUserNameBox.Clear();
        SyncPasswordBox.Clear();
        RefreshSyncStatus();
        ClearFriendUi();
        RefreshFriendAccountStatus();
    }

    private async void MergeSync_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedIn())
        {
            return;
        }

        await RunSyncActionAsync("正在合并同步...", async () =>
        {
            await MergeCloudInternalAsync();
            MessageBox.Show("合并同步完成。", "账号同步", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    private async void UploadCloud_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedIn())
        {
            return;
        }

        var result = MessageBox.Show("上传会用本机数据覆盖云端数据，是否继续？", "上传本机数据", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await RunSyncActionAsync("正在上传本机数据...", async () =>
        {
            AppStorage.Save(_state);
            var response = await SyncClient.UploadAsync(_settings.ServerUrl, _settings.AuthToken, _state);
            ApplySyncedState(response);
            MessageBox.Show("本机数据已上传到云端。", "账号同步", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    private async void DownloadCloud_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedIn())
        {
            return;
        }

        var result = MessageBox.Show("下载会用云端数据覆盖本机当前数据，是否继续？", "下载云端数据", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await RunSyncActionAsync("正在下载云端数据...", async () =>
        {
            var response = await SyncClient.DownloadAsync(_settings.ServerUrl, _settings.AuthToken);
            ApplySyncedState(response);
            MessageBox.Show("云端数据已下载到本机。", "账号同步", MessageBoxButton.OK, MessageBoxImage.Information);
        });
    }

    private async Task RunSyncActionAsync(string busyText, Func<Task> action)
    {
        if (_syncBusy)
        {
            return;
        }

        _syncBusy = true;
        SyncStatusText.Text = busyText;
        try
        {
            await action();
            RefreshSyncStatus();
        }
        catch (Exception ex)
        {
            SyncStatusText.Text = $"同步失败：{ex.Message}";
            MessageBox.Show(ex.Message, "账号同步", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _syncBusy = false;
        }
    }

    private async Task MergeCloudInternalAsync()
    {
        AppStorage.Save(_state);
        var response = await SyncClient.MergeAsync(_settings.ServerUrl, _settings.AuthToken, _state);
        ApplySyncedState(response);
    }

    private void ApplySyncedState(SyncResponse response)
    {
        _state = response.State ?? new AppState();
        AppStorage.Normalize(_state);
        _settings.LastSyncAt = response.SyncedAt.ToLocalTime();
        AppStorage.SaveSettings(_settings);
        AppStorage.Save(_state);
        SetCurrentDate(_currentDate);
    }

    private void ApplyAuth(string serverUrl, AuthResponse auth)
    {
        var changedUser = !string.Equals(_settings.UserName, auth.UserName, StringComparison.OrdinalIgnoreCase);
        _settings.ServerUrl = SyncClient.NormalizeServerUrl(serverUrl);
        _settings.UserName = auth.UserName;
        _settings.AuthToken = auth.Token;
        _settings.HasSeenLoginPrompt = true;
        if (changedUser)
        {
            _settings.HasSeenProfilePrompt = false;
        }

        AppStorage.SaveSettings(_settings);
        ServerUrlBox.Text = _settings.ServerUrl;
        SyncUserNameBox.Text = _settings.UserName;
        SyncPasswordBox.Clear();
        RefreshFriendAccountStatus();
        StartFriendPollingIfNeeded();
        StartAutoSyncIfNeeded();
        _ = LoadFriendsAsync(silent: true);
    }

    private void StartAutoSyncIfNeeded()
    {
        if (string.IsNullOrWhiteSpace(_settings.AuthToken))
        {
            StopAutoSync();
            return;
        }

        if (!_autoSyncPullTimer.IsEnabled)
        {
            _autoSyncPullTimer.Start();
        }
    }

    private void StopAutoSync()
    {
        _autoSyncDebounceTimer.Stop();
        _autoSyncPullTimer.Stop();
        _autoSyncPending = false;
    }

    private void ScheduleAutoSync()
    {
        if (_loadingUi || string.IsNullOrWhiteSpace(_settings.AuthToken))
        {
            return;
        }

        _autoSyncPending = true;
        _autoSyncDebounceTimer.Stop();
        _autoSyncDebounceTimer.Start();
        StartAutoSyncIfNeeded();
    }

    private async Task AutoMergeCloudAsync()
    {
        if (string.IsNullOrWhiteSpace(_settings.AuthToken) || _syncBusy)
        {
            return;
        }

        if (_autoSyncBusy)
        {
            _autoSyncPending = true;
            return;
        }

        _autoSyncBusy = true;
        try
        {
            _autoSyncPending = false;
            AppStorage.Save(_state);
            var response = await SyncClient.MergeAsync(_settings.ServerUrl, _settings.AuthToken, _state);
            ApplySyncedState(response);
            if (SyncStatusText is not null)
            {
                SyncStatusText.Text = $"已自动同步：{response.SyncedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
            }
        }
        catch (Exception ex)
        {
            if (SyncStatusText is not null)
            {
                SyncStatusText.Text = $"自动同步失败：{ex.Message}";
            }
        }
        finally
        {
            _autoSyncBusy = false;
            if (_autoSyncPending)
            {
                _autoSyncDebounceTimer.Stop();
                _autoSyncDebounceTimer.Start();
            }
        }
    }

    private bool TryReadAccountInputs(bool requirePassword, out string serverUrl, out string userName, out string password)
    {
        serverUrl = SyncClient.NormalizeServerUrl(ServerUrlBox.Text);
        userName = SyncUserNameBox.Text.Trim();
        password = SyncPasswordBox.Password;

        if (string.IsNullOrWhiteSpace(userName))
        {
            MessageBox.Show("请先输入账号。", "账号同步", MessageBoxButton.OK, MessageBoxImage.Information);
            SyncUserNameBox.Focus();
            return false;
        }

        if (requirePassword && string.IsNullOrWhiteSpace(password))
        {
            MessageBox.Show("请先输入密码。", "账号同步", MessageBoxButton.OK, MessageBoxImage.Information);
            SyncPasswordBox.Focus();
            return false;
        }

        ServerUrlBox.Text = serverUrl;
        return true;
    }

    private bool EnsureLoggedIn()
    {
        _settings.ServerUrl = SyncClient.NormalizeServerUrl(ServerUrlBox.Text);
        AppStorage.SaveSettings(_settings);

        if (!string.IsNullOrWhiteSpace(_settings.AuthToken))
        {
            return true;
        }

        MessageBox.Show("请先注册或登录账号。", "账号同步", MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    private void RefreshSyncStatus()
    {
        if (SyncStatusText is null)
        {
            return;
        }

        var accountText = string.IsNullOrWhiteSpace(_settings.AuthToken)
            ? "未登录"
            : $"已登录：{_settings.UserName}";
        var syncText = _settings.LastSyncAt is null
            ? "最后同步：暂无"
            : $"最后同步：{_settings.LastSyncAt.Value:yyyy-MM-dd HH:mm:ss}";
        SyncStatusText.Text = $"{accountText}\n服务器：{SyncClient.NormalizeServerUrl(ServerUrlBox?.Text ?? _settings.ServerUrl)}\n{syncText}";
    }

    private async void SearchFriend_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedInForFriends())
        {
            return;
        }

        var query = FriendSearchBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            MessageBox.Show("请先输入要搜索的账号。", "好友", MessageBoxButton.OK, MessageBoxImage.Information);
            FriendSearchBox.Focus();
            return;
        }

        await RunFriendActionAsync("正在搜索账号...", async () =>
        {
            var results = await SyncClient.SearchUsersAsync(_settings.ServerUrl, _settings.AuthToken, query);
            FriendSearchResultsList.ItemsSource = results;
            FriendStatusText.Text = results.Count == 0 ? "没有找到账号。" : $"找到 {results.Count} 个账号。";
        });
    }

    private void OpenFriendSearch_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedInForFriends())
        {
            return;
        }

        ShowFriendSearchWindow();
    }

    private void ShowFriendSearchWindow()
    {
        var window = new Window
        {
            Title = "搜索好友",
            Owner = this,
            Width = 520,
            Height = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)new BrushConverter().ConvertFromString("#F4F7F6")!
        };

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var searchGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var input = new TextBox { Height = 40, VerticalContentAlignment = VerticalAlignment.Center };
        var searchButton = new Button { Content = "搜索", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(10, 0, 0, 0) };
        Grid.SetColumn(searchButton, 1);
        searchGrid.Children.Add(input);
        searchGrid.Children.Add(searchButton);
        root.Children.Add(searchGrid);

        var list = new ListBox { BorderThickness = new Thickness(0) };
        list.ItemTemplate = (DataTemplate)FriendSearchResultsList.ItemTemplate;
        Grid.SetRow(list, 1);
        root.Children.Add(list);

        var status = new TextBlock { Foreground = (Brush)FindResource("MutedBrush"), Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap };
        Grid.SetRow(status, 2);
        root.Children.Add(status);

        async Task SearchAsync()
        {
            var query = input.Text.Trim();
            if (string.IsNullOrWhiteSpace(query))
            {
                status.Text = "请先输入账号或昵称。";
                input.Focus();
                return;
            }

            try
            {
                status.Text = "正在搜索...";
                var results = await SyncClient.SearchUsersAsync(_settings.ServerUrl, _settings.AuthToken, query);
                list.ItemsSource = results;
                status.Text = results.Count == 0 ? "没有找到账号。" : $"找到 {results.Count} 个账号。";
            }
            catch (Exception ex)
            {
                status.Text = ex.Message;
            }
        }

        searchButton.Click += async (_, _) => await SearchAsync();
        input.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SearchAsync();
            }
        };

        window.Content = root;
        window.ShowDialog();
    }

    private async void AddFriend_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedInForFriends() || sender is not Button button || button.DataContext is not UserSearchResult result)
        {
            return;
        }

        await RunFriendActionAsync("正在发送好友申请...", async () =>
        {
            var friend = await SyncClient.AddFriendAsync(_settings.ServerUrl, _settings.AuthToken, result.UserName);
            FriendStatusText.Text = $"已向 {friend.UserName} 发送好友申请，等待对方同意。";
            await LoadFriendsCoreAsync();

            var query = FriendSearchBox.Text.Trim();
            if (!string.IsNullOrWhiteSpace(query))
            {
                FriendSearchResultsList.ItemsSource = await SyncClient.SearchUsersAsync(_settings.ServerUrl, _settings.AuthToken, query);
            }
        });
    }

    private async void CreateGroup_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedInForFriends())
        {
            return;
        }

        if (FriendsList.SelectedItem is ChatTargetView target && target.IsFriend)
        {
            await CreateGroupFromFriendAsync(target);
            return;
        }

        MessageBox.Show("请先在列表里选择一位好友。", "好友", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void InviteToGroup_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedInForFriends())
        {
            return;
        }

        if (_selectedChatTarget is null || !_selectedChatTarget.IsGroup)
        {
            MessageBox.Show("请先在列表里选择一个群聊。", "好友", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var chosen = ShowFriendPickerDialog("拉入群聊", "选择要邀请进群的好友", _cachedFriends, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        if (chosen is null)
        {
            return;
        }

        if (chosen.MemberUserNames.Count == 0)
        {
            MessageBox.Show("请至少选择一位好友。", "好友", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await RunFriendActionAsync("正在发送群聊邀请...", async () =>
        {
            var group = await SyncClient.InviteGroupMembersAsync(_settings.ServerUrl, _settings.AuthToken, _selectedChatTarget.Id, chosen.MemberUserNames);
            _selectedChatTarget = ChatTargetView.Group(group);
            FriendStatusText.Text = "群聊邀请已发送，等待好友同意。";
            await LoadFriendsCoreAsync();
        });
    }

    private List<string> ParseGroupMembers()
    {
        return GroupMembersBox.Text
            .Split(new[] { ',', '，', ';', '；', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async void OpenFriendRequests_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedInForFriends())
        {
            return;
        }

        try
        {
            FriendStatusText.Text = "正在加载申请...";
            var friendRequests = await SyncClient.GetFriendRequestsAsync(_settings.ServerUrl, _settings.AuthToken);
            var groupInvitations = await SyncClient.GetGroupInvitationsAsync(_settings.ServerUrl, _settings.AuthToken);
            ShowRequestsWindow(friendRequests, groupInvitations);
            FriendStatusText.Text = $"好友申请 {friendRequests.Count} 条，群聊邀请 {groupInvitations.Count} 条。";
        }
        catch (Exception ex)
        {
            FriendStatusText.Text = $"申请加载失败：{ex.Message}";
            MessageBox.Show(ex.Message, "好友申请", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ShowRequestsWindow(List<FriendRequestInfo> friendRequests, List<GroupInvitationInfo> groupInvitations)
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        var window = new Window
        {
            Title = "好友申请",
            Owner = this,
            Width = 540,
            Height = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };

        panel.Children.Add(new TextBlock
        {
            Text = "好友申请",
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("InkBrush"),
            Margin = new Thickness(0, 0, 0, 12)
        });

        if (friendRequests.Count == 0)
        {
            panel.Children.Add(BuildMutedText("暂无好友申请。"));
        }
        else
        {
            foreach (var request in friendRequests)
            {
                panel.Children.Add(BuildDecisionRow(
                    $"{request.FromUserName} 请求添加你为好友",
                    request.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                    async accept =>
                    {
                        await SyncClient.RespondFriendRequestAsync(_settings.ServerUrl, _settings.AuthToken, request.Id, accept);
                        await LoadFriendsCoreAsync();
                    }));
            }
        }

        panel.Children.Add(new TextBlock
        {
            Text = "群聊邀请",
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("InkBrush"),
            Margin = new Thickness(0, 18, 0, 12)
        });

        if (groupInvitations.Count == 0)
        {
            panel.Children.Add(BuildMutedText("暂无群聊邀请。"));
        }
        else
        {
            foreach (var invitation in groupInvitations)
            {
                panel.Children.Add(BuildDecisionRow(
                    $"{invitation.FromUserName} 邀请你加入群聊：{invitation.GroupName}",
                    invitation.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                    async accept =>
                    {
                        var group = await SyncClient.RespondGroupInvitationAsync(_settings.ServerUrl, _settings.AuthToken, invitation.Id, accept);
                        if (accept)
                        {
                            _selectedChatTarget = ChatTargetView.Group(group);
                        }

                        await LoadFriendsCoreAsync();
                    }));
            }
        }

        var closeButton = new Button
        {
            Content = "关闭",
            Style = (Style)FindResource("QuietButton"),
            Padding = new Thickness(14, 7, 14, 7),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        closeButton.Click += (_, _) => window.Close();
        panel.Children.Add(closeButton);

        window.ShowDialog();

        Border BuildDecisionRow(string title, string detail, Func<bool, Task> action)
        {
            var border = new Border
            {
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 8),
                BorderBrush = (Brush)new BrushConverter().ConvertFromString("#E1ECE8")!,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textPanel = new StackPanel();
            textPanel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            textPanel.Children.Add(new TextBlock { Text = detail, Foreground = (Brush)FindResource("MutedBrush"), FontSize = 12, Margin = new Thickness(0, 4, 0, 0) });
            grid.Children.Add(textPanel);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
            Grid.SetColumn(buttons, 1);
            var acceptButton = new Button { Content = "同意", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(12, 5, 12, 5) };
            var rejectButton = new Button { Content = "拒绝", Style = (Style)FindResource("QuietButton"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0) };
            acceptButton.Click += async (_, _) => await HandleDecisionAsync(true);
            rejectButton.Click += async (_, _) => await HandleDecisionAsync(false);
            buttons.Children.Add(acceptButton);
            buttons.Children.Add(rejectButton);
            grid.Children.Add(buttons);

            border.Child = grid;
            return border;

            async Task HandleDecisionAsync(bool accept)
            {
                acceptButton.IsEnabled = false;
                rejectButton.IsEnabled = false;
                try
                {
                    await action(accept);
                    border.Visibility = Visibility.Collapsed;
                    FriendStatusText.Text = accept ? "已同意申请。" : "已拒绝申请。";
                }
                catch (Exception ex)
                {
                    acceptButton.IsEnabled = true;
                    rejectButton.IsEnabled = true;
                    MessageBox.Show(ex.Message, "好友申请", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        TextBlock BuildMutedText(string text)
        {
            return new TextBlock
            {
                Text = text,
                Foreground = (Brush)FindResource("MutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
        }
    }

    private async void FriendRemarkMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetFriendTarget(sender, out var target))
        {
            return;
        }

        var remark = ShowTextInputDialog("好友备注", "备注名称", target.FriendData?.Remark ?? string.Empty);
        if (remark is null)
        {
            return;
        }

        await RunFriendActionAsync("正在保存备注...", async () =>
        {
            await SyncClient.UpdateFriendProfileAsync(_settings.ServerUrl, _settings.AuthToken, target.Id, remark, target.SpecialAttention);
            FriendStatusText.Text = "好友备注已保存。";
            await LoadFriendsCoreAsync();
        });
    }

    private async void FriendDeleteMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetFriendTarget(sender, out var target))
        {
            return;
        }

        var result = MessageBox.Show($"确定删除好友 {target.Title} 吗？", "删除好友", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await RunFriendActionAsync("正在删除好友...", async () =>
        {
            await SyncClient.DeleteFriendAsync(_settings.ServerUrl, _settings.AuthToken, target.Id);
            if (_selectedChatTarget?.Id == target.Id && _selectedChatTarget.IsFriend)
            {
                _selectedChatTarget = null;
            }

            FriendStatusText.Text = "好友已删除。";
            await LoadFriendsCoreAsync();
        });
    }

    private async void FriendSpecialMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetFriendTarget(sender, out var target))
        {
            return;
        }

        await RunFriendActionAsync("正在更新特别关注...", async () =>
        {
            await SyncClient.UpdateFriendProfileAsync(_settings.ServerUrl, _settings.AuthToken, target.Id, target.FriendData?.Remark ?? string.Empty, !target.SpecialAttention);
            FriendStatusText.Text = target.SpecialAttention ? "已取消特别关注。" : "已设为特别关注。";
            await LoadFriendsCoreAsync();
        });
    }

    private async void FriendCreateGroupMenu_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetFriendTarget(sender, out var target))
        {
            await CreateGroupFromFriendAsync(target);
        }
    }

    private async Task CreateGroupFromFriendAsync(ChatTargetView target)
    {
        if (!EnsureLoggedInForFriends())
        {
            return;
        }

        if (_cachedFriends.Count == 0)
        {
            await LoadFriendsCoreAsync();
        }

        var preselected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { target.Id };
        var chosen = ShowFriendPickerDialog("添加群聊", "选择要邀请进群的好友", _cachedFriends, preselected);
        if (chosen is null)
        {
            return;
        }

        if (chosen.MemberUserNames.Count == 0)
        {
            MessageBox.Show("请至少选择一位好友。", "添加群聊", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await RunFriendActionAsync("正在创建群聊并发送邀请...", async () =>
        {
            var group = await SyncClient.CreateGroupAsync(_settings.ServerUrl, _settings.AuthToken, chosen.GroupName, chosen.MemberUserNames);
            _selectedChatTarget = ChatTargetView.Group(group);
            FriendStatusText.Text = "群聊已创建，邀请已发送。";
            await LoadFriendsCoreAsync();
        });
    }

    private FriendPickerResult? ShowFriendPickerDialog(string title, string subtitle, List<FriendInfo> friends, HashSet<string> preselected)
    {
        var window = new Window
        {
            Title = title,
            Owner = this,
            Width = 480,
            Height = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var titleBlock = new TextBlock { Text = subtitle, FontSize = 18, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("InkBrush") };
        root.Children.Add(titleBlock);

        var nameBox = new TextBox { Text = "新的群聊", Height = 36, Margin = new Thickness(0, 12, 0, 12), VerticalContentAlignment = VerticalAlignment.Center };
        Grid.SetRow(nameBox, 1);
        root.Children.Add(nameBox);

        var checksPanel = new StackPanel();
        foreach (var friend in friends)
        {
            var check = new CheckBox
            {
                Content = FormatFriendDisplay(friend),
                Tag = friend.UserName,
                IsChecked = preselected.Contains(friend.UserName),
                Margin = new Thickness(0, 0, 0, 10),
                FontSize = 14
            };
            checksPanel.Children.Add(check);
        }

        var scroll = new ScrollViewer { Content = checksPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var okButton = new Button { Content = "发送邀请", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(16, 7, 16, 7) };
        var cancelButton = new Button { Content = "取消", Style = (Style)FindResource("QuietButton"), Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(10, 0, 0, 0) };
        buttons.Children.Add(okButton);
        buttons.Children.Add(cancelButton);
        Grid.SetRow(buttons, 3);
        root.Children.Add(buttons);

        FriendPickerResult? result = null;
        okButton.Click += (_, _) =>
        {
            var selected = checksPanel.Children
                .OfType<CheckBox>()
                .Where(check => check.IsChecked == true && check.Tag is string)
                .Select(check => (string)check.Tag)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            result = new FriendPickerResult(string.IsNullOrWhiteSpace(nameBox.Text) ? "新的群聊" : nameBox.Text.Trim(), selected);
            window.DialogResult = true;
        };
        cancelButton.Click += (_, _) => window.DialogResult = false;
        window.Content = root;
        window.ShowDialog();
        return result;
    }

    private string? ShowTextInputDialog(string title, string label, string value)
    {
        var window = new Window
        {
            Title = title,
            Owner = this,
            Width = 420,
            Height = 210,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        var textBox = new TextBox { Text = value, Height = 36, VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 40 };
        root.Children.Add(textBox);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var okButton = new Button { Content = "保存", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(16, 7, 16, 7) };
        var cancelButton = new Button { Content = "取消", Style = (Style)FindResource("QuietButton"), Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(10, 0, 0, 0) };
        buttons.Children.Add(okButton);
        buttons.Children.Add(cancelButton);
        root.Children.Add(buttons);

        string? result = null;
        okButton.Click += (_, _) =>
        {
            result = textBox.Text.Trim();
            window.DialogResult = true;
        };
        cancelButton.Click += (_, _) => window.DialogResult = false;
        window.Content = root;
        textBox.Focus();
        window.ShowDialog();
        return result;
    }

    private static string FormatFriendDisplay(FriendInfo friend)
    {
        var remark = (friend.Remark ?? string.Empty).Trim();
        var display = string.IsNullOrWhiteSpace(remark) ? friend.UserName : $"{remark}（{friend.UserName}）";
        return friend.SpecialAttention ? "★ " + display : display;
    }

    private static bool TryGetFriendTarget(object sender, out ChatTargetView target)
    {
        target = null!;
        if (sender is FrameworkElement element && element.DataContext is ChatTargetView { IsFriend: true } chatTarget)
        {
            target = chatTarget;
            return true;
        }

        return false;
    }

    private sealed record FriendPickerResult(string GroupName, List<string> MemberUserNames);

    private async void RefreshFriends_Click(object sender, RoutedEventArgs e)
    {
        await LoadFriendsAsync(silent: false);
    }

    private async void RefreshChat_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedInForFriends())
        {
            return;
        }

        if (_selectedChatTarget is null)
        {
            MessageBox.Show("请先在左侧选择一位好友或群聊。", "好友", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await LoadMessagesAsync(_selectedChatTarget);
    }

    private async void SendFriendMessage_Click(object sender, RoutedEventArgs e)
    {
        await SendFriendMessageAsync();
    }

    private async void FriendsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_friendBusy || FriendsList.SelectedItem is not ChatTargetView target)
        {
            return;
        }

        _selectedChatTarget = target;
        _selectedFriendUserName = target.IsGroup ? string.Empty : target.Id;
        await LoadMessagesAsync(target);
    }

    private void FriendsList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = FindVisualParent<ListBoxItem>((DependencyObject)e.OriginalSource);
        if (item?.DataContext is not ChatTargetView target)
        {
            return;
        }

        item.IsSelected = true;
        FriendsList.SelectedItem = target;
        var menu = new ContextMenu { DataContext = target };
        var remarkItem = new MenuItem { Header = "备注", IsEnabled = target.IsFriend, DataContext = target };
        remarkItem.Click += FriendRemarkMenu_Click;
        var deleteItem = new MenuItem { Header = "删除好友", IsEnabled = target.IsFriend, DataContext = target };
        deleteItem.Click += FriendDeleteMenu_Click;
        var specialItem = new MenuItem { Header = target.SpecialAttention ? "取消特别关注" : "特别关注", IsEnabled = target.IsFriend, DataContext = target };
        specialItem.Click += FriendSpecialMenu_Click;
        var groupItem = new MenuItem { Header = "添加群聊", IsEnabled = target.IsFriend, DataContext = target };
        groupItem.Click += FriendCreateGroupMenu_Click;
        menu.Items.Add(remarkItem);
        menu.Items.Add(deleteItem);
        menu.Items.Add(specialItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(groupItem);
        menu.PlacementTarget = item;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static T? FindVisualParent<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T matched)
            {
                return matched;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject current) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(current); i++)
        {
            var child = VisualTreeHelper.GetChild(current, i);
            if (child is T matched)
            {
                return matched;
            }

            var descendant = FindVisualChild<T>(child);
            if (descendant is not null)
            {
                return descendant;
            }
        }

        return null;
    }

    private void FriendSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SearchFriend_Click(sender, e);
        }
    }

    private async void FriendMessageBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await SendFriendMessageAsync();
        }
    }

    private void FriendMessagesList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var scrollViewer = FindVisualChild<ScrollViewer>(FriendMessagesList);
        if (scrollViewer is null)
        {
            return;
        }

        scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset - e.Delta * 0.35);
        e.Handled = true;
    }

    private void FriendMessagesList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = FindVisualParent<ListBoxItem>((DependencyObject)e.OriginalSource);
        if (item?.DataContext is not ChatMessageView message)
        {
            return;
        }

        item.IsSelected = true;
        var menu = new ContextMenu { DataContext = message };
        var copyItem = new MenuItem { Header = "复制", DataContext = message };
        copyItem.Click += ChatCopyMenu_Click;
        var quoteItem = new MenuItem { Header = "引用", DataContext = message };
        quoteItem.Click += ChatQuoteMenu_Click;
        var deleteItem = new MenuItem { Header = "删除", DataContext = message };
        deleteItem.Click += ChatDeleteMenu_Click;
        var revokeItem = new MenuItem { Header = "撤回", IsEnabled = message.IsMine && !message.Id.StartsWith("pending-", StringComparison.OrdinalIgnoreCase), DataContext = message };
        revokeItem.Click += ChatRevokeMenu_Click;
        menu.Items.Add(copyItem);
        menu.Items.Add(quoteItem);
        if (message.HasDownloadableMedia)
        {
            var saveMediaItem = new MenuItem { Header = message.MessageType == "video" ? "下载视频..." : "下载图片...", DataContext = message };
            saveMediaItem.Click += ChatSaveMediaMenu_Click;
            menu.Items.Add(saveMediaItem);
        }

        menu.Items.Add(deleteItem);
        menu.Items.Add(revokeItem);
        menu.PlacementTarget = item;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void ChatCopyMenu_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetChatMessage(sender, out var message))
        {
            Clipboard.SetText(message.CopyText);
        }
    }

    private void ChatQuoteMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetChatMessage(sender, out var message))
        {
            return;
        }

        var quote = message.CopyText.ReplaceLineEndings(" ");
        if (quote.Length > 80)
        {
            quote = quote[..80] + "...";
        }

        FriendMessageBox.Text = $"引用 {message.Header}：{quote}\n";
        FriendMessageBox.CaretIndex = FriendMessageBox.Text.Length;
        FriendMessageBox.Focus();
    }

    private async void ChatSaveMediaMenu_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetChatMessage(sender, out var message))
        {
            await SaveChatMediaAsync(message);
        }
    }

    private async void ChatDeleteMenu_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetChatMessage(sender, out var message))
        {
            return;
        }

        if (message.Id.StartsWith("pending-", StringComparison.OrdinalIgnoreCase))
        {
            _messageViews.Remove(message);
            return;
        }

        var result = MessageBox.Show("确定删除这条聊天记录吗？", "删除聊天记录", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await ApplyChatMessageActionAsync(message.Id, "delete");
    }

    private async void ChatRevokeMenu_Click(object sender, RoutedEventArgs e)
    {
        if (TryGetChatMessage(sender, out var message))
        {
            await ApplyChatMessageActionAsync(message.Id, "revoke");
        }
    }

    private async Task ApplyChatMessageActionAsync(string messageId, string action)
    {
        if (_selectedChatTarget is null || string.IsNullOrWhiteSpace(messageId))
        {
            return;
        }

        try
        {
            if (_selectedChatTarget.IsGroup)
            {
                await SyncClient.ApplyGroupMessageActionAsync(_settings.ServerUrl, _settings.AuthToken, _selectedChatTarget.Id, messageId, action);
            }
            else
            {
                await SyncClient.ApplyMessageActionAsync(_settings.ServerUrl, _settings.AuthToken, _selectedChatTarget.Id, messageId, action);
            }

            await LoadMessagesCoreAsync(_selectedChatTarget);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "聊天记录操作失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static bool TryGetChatMessage(object sender, out ChatMessageView message)
    {
        message = null!;
        if (sender is FrameworkElement element && element.DataContext is ChatMessageView view)
        {
            message = view;
            return true;
        }

        return false;
    }

    private async Task SendFriendMessageAsync()
    {
        if (!EnsureLoggedInForFriends())
        {
            return;
        }

        if (_selectedChatTarget is null)
        {
            MessageBox.Show("请先选择一位好友或群聊。", "好友", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var text = FriendMessageBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            FriendMessageBox.Focus();
            return;
        }

        FriendMessageBox.Clear();
        var pending = ChatMessageView.Pending(text, "text");
        AddPendingMessage(pending);

        try
        {
            await SendChatPayloadAsync(text, "text", string.Empty, string.Empty);
            if (_selectedChatTarget is not null)
            {
                await LoadMessagesCoreAsync(_selectedChatTarget);
            }
        }
        catch (Exception ex)
        {
            pending.MarkFailed(ex.Message);
            FriendStatusText.Text = $"未发送成功：{ex.Message}";
            MessageBox.Show(ex.Message, "消息未发送成功", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void SendBuiltInSticker_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is string sticker)
        {
            await SendStickerAsync(sticker);
        }
    }

    private void OpenStickerMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var sticker in new[] { "😀", "👍", "🎉", "💪", "😭", "👌", "🙏", "🔥" })
        {
            var item = new MenuItem { Header = sticker, FontSize = 18 };
            item.Click += async (_, _) => await SendStickerAsync(sticker);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        foreach (var path in _settings.CustomStickerFiles.Where(File.Exists).Take(24))
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            var image = new Image { Source = TryLoadStickerImage(path), Width = 28, Height = 28, Stretch = Stretch.Uniform };
            header.Children.Add(image);
            header.Children.Add(new TextBlock { Text = Path.GetFileNameWithoutExtension(path), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var item = new MenuItem { Header = header, Tag = path };
            item.Click += async (_, _) => await SendCustomStickerAsync(path);
            menu.Items.Add(item);
        }

        if (_settings.CustomStickerFiles.Any(File.Exists))
        {
            menu.Items.Add(new Separator());
        }

        var addItem = new MenuItem { Header = "添加本地表情包..." };
        addItem.Click += AddCustomSticker_Click;
        menu.Items.Add(addItem);
        menu.PlacementTarget = StickerButton;
        menu.IsOpen = true;
    }

    private async Task SendStickerAsync(string sticker)
    {
        if (!EnsureLoggedInForFriends() || _selectedChatTarget is null)
        {
            MessageBox.Show("请先选择一位好友或群聊。", "好友", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var pending = ChatMessageView.Pending(sticker, "sticker");
        AddPendingMessage(pending);
        try
        {
            await SendChatPayloadAsync(sticker, "sticker", string.Empty, string.Empty);
            await LoadMessagesCoreAsync(_selectedChatTarget);
        }
        catch (Exception ex)
        {
            pending.MarkFailed(ex.Message);
            MessageBox.Show(ex.Message, "表情包未发送成功", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void SendImage_Click(object sender, RoutedEventArgs e)
    {
        await SendMediaFileAsync("image");
    }

    private async void SendVideo_Click(object sender, RoutedEventArgs e)
    {
        await SendMediaFileAsync("video");
    }

    private async Task SendMediaFileAsync(string mediaType)
    {
        if (!EnsureLoggedInForFriends() || _selectedChatTarget is null)
        {
            MessageBox.Show("请先选择一位好友或群聊。", "好友", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var isVideo = mediaType == "video";
        var dialog = new OpenFileDialog
        {
            Title = isVideo ? "发送视频" : "发送图片",
            Filter = isVideo
                ? "视频文件 (*.mp4;*.webm;*.mov)|*.mp4;*.webm;*.mov"
                : "图片文件 (*.png;*.jpg;*.jpeg;*.gif)|*.png;*.jpg;*.jpeg;*.gif"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var maxBytes = isVideo ? 80 * 1024 * 1024 : 12 * 1024 * 1024;
        var fileName = Path.GetFileName(dialog.FileName);
        var fileInfo = new FileInfo(dialog.FileName);
        if (fileInfo.Length > maxBytes)
        {
            MessageBox.Show(isVideo ? "单个视频不能超过 80MB。" : "单张图片不能超过 12MB。", "发送媒体文件", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var pending = ChatMessageView.Pending(isVideo ? $"正在上传视频：{fileName}" : $"正在上传图片：{fileName}", "text");
        AddPendingMessage(pending);
        try
        {
            var upload = await SyncClient.UploadMediaAsync(_settings.ServerUrl, _settings.AuthToken, dialog.FileName, mediaType);
            await SendChatPayloadAsync(fileName, mediaType, upload.Url, upload.FileName);
            await LoadMessagesCoreAsync(_selectedChatTarget);
        }
        catch (Exception ex)
        {
            pending.MarkFailed(ex.Message);
            MessageBox.Show(ex.Message, "媒体文件未发送成功", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void VoiceCall_Click(object sender, RoutedEventArgs e)
    {
        await StartCallAsync("audio");
    }

    private async void VideoCall_Click(object sender, RoutedEventArgs e)
    {
        await StartCallAsync("video");
    }

    private async Task StartCallAsync(string callMode)
    {
        var isVideo = callMode == "video";
        var title = isVideo ? "视频通话" : "语音通话";
        if (!EnsureLoggedInForFriends() || _selectedChatTarget is null)
        {
            MessageBox.Show("请先选择一位好友。", title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_selectedChatTarget.IsGroup)
        {
            MessageBox.Show("当前先支持一对一通话。", title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var result = MessageBox.Show($"向 {_selectedChatTarget.Title} 发起{title}？", title, MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        var roomId = Guid.NewGuid().ToString("N");
        var mode = isVideo ? "video" : "audio";
        var serverUrl = SyncClient.NormalizeServerUrl(_settings.ServerUrl);
        var inviteUrl = $"{serverUrl}/call/{roomId}?mode={mode}&caller=0&name={Uri.EscapeDataString(_settings.UserName)}";
        var callerUrl = $"{serverUrl}/call/{roomId}?mode={mode}&caller=1&name={Uri.EscapeDataString(_settings.UserName)}";
        var messageText = $"发起了{title}邀请\n{inviteUrl}";
        var pending = ChatMessageView.Pending($"{title}邀请", "call");
        AddPendingMessage(pending);
        try
        {
            await SendChatPayloadAsync(messageText, "call", string.Empty, mode);
            await LoadMessagesCoreAsync(_selectedChatTarget);
            OpenExternalUrl(callerUrl);
        }
        catch (Exception ex)
        {
            pending.MarkFailed(ex.Message);
            MessageBox.Show(ex.Message, $"{title}邀请失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void AddCustomSticker_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "添加表情包",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.gif)|*.png;*.jpg;*.jpeg;*.gif"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var stickerFolder = Path.Combine(AppStorage.AppFolder, "stickers");
        Directory.CreateDirectory(stickerFolder);
        var extension = Path.GetExtension(dialog.FileName);
        var targetPath = Path.Combine(stickerFolder, $"{Guid.NewGuid():N}{extension}");
        File.Copy(dialog.FileName, targetPath, overwrite: true);
        _settings.CustomStickerFiles.RemoveAll(path => string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase));
        _settings.CustomStickerFiles.Add(targetPath);
        AppStorage.SaveSettings(_settings);
        RefreshCustomStickerPanel();
    }

    private async void CustomSticker_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is string path)
        {
            await SendCustomStickerAsync(path);
        }
    }

    private async Task SendCustomStickerAsync(string path)
    {
        if (!EnsureLoggedInForFriends() || _selectedChatTarget is null)
        {
            MessageBox.Show("请先选择一位好友或群聊。", "好友", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!File.Exists(path))
        {
            MessageBox.Show("这个表情包文件已经不存在。", "好友", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dataUrl = await BuildImageDataUrlAsync(path);
        var pending = ChatMessageView.Pending(Path.GetFileNameWithoutExtension(path), "sticker");
        AddPendingMessage(pending);
        try
        {
            await SendChatPayloadAsync(Path.GetFileNameWithoutExtension(path), "image", dataUrl, Path.GetFileName(path));
            await LoadMessagesCoreAsync(_selectedChatTarget);
        }
        catch (Exception ex)
        {
            pending.MarkFailed(ex.Message);
            MessageBox.Show(ex.Message, "表情包未发送成功", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenVideo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChatMessageView message }
            && !string.IsNullOrWhiteSpace(message.VideoPath)
            && (File.Exists(message.VideoPath) || message.VideoPath.StartsWith("http", StringComparison.OrdinalIgnoreCase)))
        {
            Process.Start(new ProcessStartInfo(message.VideoPath) { UseShellExecute = true });
        }
    }

    private void OpenImage_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ChatMessageView message } || message.Image is null)
        {
            return;
        }

        var image = new Image
        {
            Source = message.Image,
            Stretch = Stretch.Uniform,
            MaxWidth = 920,
            MaxHeight = 680
        };
        var saveButton = new Button
        {
            Content = "下载图片",
            Style = (Style)FindResource("PrimaryButton"),
            HorizontalAlignment = HorizontalAlignment.Right,
            Width = 100,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var window = new Window
        {
            Title = string.IsNullOrWhiteSpace(message.FileName) ? "查看图片" : message.FileName,
            Owner = this,
            Width = 980,
            Height = 760,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)new BrushConverter().ConvertFromString("#F4F7F6")!
        };
        saveButton.Click += async (_, _) => await SaveChatMediaAsync(message);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new ScrollViewer { Content = image, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(saveButton);
        window.Content = panel;
        window.ShowDialog();
    }

    private void OpenCall_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChatMessageView message }
            && !string.IsNullOrWhiteSpace(message.CallUrl))
        {
            OpenExternalUrl(message.CallUrl);
        }
    }

    private static void OpenExternalUrl(string url)
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private async Task SaveChatMediaAsync(ChatMessageView message)
    {
        if (!message.HasDownloadableMedia)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = message.MessageType == "video" ? "下载视频" : "下载图片",
            FileName = message.SuggestedDownloadName,
            Filter = message.MessageType == "video"
                ? "视频文件 (*.mp4;*.webm;*.mov)|*.mp4;*.webm;*.mov|所有文件 (*.*)|*.*"
                : "图片文件 (*.png;*.jpg;*.jpeg;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.gif;*.webp|所有文件 (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            await message.SaveMediaAsync(dialog.FileName);
            MessageBox.Show("下载完成。", "好友聊天", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "下载失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task SendChatPayloadAsync(string text, string messageType, string imageData, string fileName)
    {
        if (_selectedChatTarget is null)
        {
            return;
        }

        if (_selectedChatTarget.IsGroup)
        {
            await SyncClient.SendGroupMessageAsync(_settings.ServerUrl, _settings.AuthToken, _selectedChatTarget.Id, text, messageType, imageData, fileName);
        }
        else
        {
            await SyncClient.SendMessageAsync(_settings.ServerUrl, _settings.AuthToken, _selectedChatTarget.Id, text, messageType, imageData, fileName);
        }
    }

    private void AddPendingMessage(ChatMessageView pending)
    {
        if (FriendMessagesList.ItemsSource != _messageViews)
        {
            FriendMessagesList.ItemsSource = _messageViews;
        }

        _messageViews.Add(pending);
        FriendMessagesList.ScrollIntoView(pending);
        FriendStatusText.Text = "消息已显示，正在发送...";
    }

    private void StartFriendPollingIfNeeded()
    {
        if (string.IsNullOrWhiteSpace(_settings.AuthToken))
        {
            _friendPollTimer.Stop();
            return;
        }

        if (!_friendPollTimer.IsEnabled)
        {
            _friendPollTimer.Start();
        }
    }

    private async Task PollFriendMessagesAsync()
    {
        if (_friendPollBusy || string.IsNullOrWhiteSpace(_settings.AuthToken) || _friendBusy)
        {
            return;
        }

        _friendPollBusy = true;
        try
        {
            var friends = await SyncClient.GetFriendsAsync(_settings.ServerUrl, _settings.AuthToken);
            var groups = await SyncClient.GetGroupsAsync(_settings.ServerUrl, _settings.AuthToken);
            var targets = groups.Select(group => ChatTargetView.Group(group, GetUnread(ChatTargetKey("group", group.Id))))
                .Concat(friends.Select(friend => ChatTargetView.Friend(friend, GetUnread(ChatTargetKey("friend", friend.UserName)))))
                .ToList();

            var hasIncoming = false;
            foreach (var target in targets)
            {
                var last = target.IsGroup
                    ? await SyncClient.GetLatestGroupMessageAsync(_settings.ServerUrl, _settings.AuthToken, target.Id)
                    : await SyncClient.GetLatestMessageAsync(_settings.ServerUrl, _settings.AuthToken, target.Id);
                if (!last.HasMessage)
                {
                    continue;
                }

                var key = ChatTargetKey(target);
                var oldId = _lastMessageIds.TryGetValue(key, out var value) ? value : string.Empty;
                if (string.IsNullOrWhiteSpace(oldId))
                {
                    _lastMessageIds[key] = last.Id;
                    continue;
                }

                if (oldId == last.Id)
                {
                    continue;
                }

                _lastMessageIds[key] = last.Id;
                var isMine = string.Equals(last.FromUserName, _settings.UserName, StringComparison.OrdinalIgnoreCase);
                if (!isMine)
                {
                    hasIncoming = true;
                    if (_selectedChatTarget is not null && ChatTargetKey(_selectedChatTarget) == key && IsActive)
                    {
                        await LoadMessagesCoreAsync(target);
                    }
                    else
                    {
                        _unreadCounts[key] = GetUnread(key) + 1;
                        UpdateUnreadTitle();
                    }
                }
            }

            if (hasIncoming)
            {
                SystemSounds.Asterisk.Play();
                await LoadFriendsCoreWithoutMessagesAsync();
            }
        }
        catch
        {
            // 轮询失败不打扰用户，下一轮会继续尝试。
        }
        finally
        {
            _friendPollBusy = false;
        }
    }

    private async Task LoadFriendsCoreWithoutMessagesAsync()
    {
        var friends = await SyncClient.GetFriendsAsync(_settings.ServerUrl, _settings.AuthToken);
        var groups = await SyncClient.GetGroupsAsync(_settings.ServerUrl, _settings.AuthToken);
        _cachedFriends = friends;
        var targets = groups.Select(group => ChatTargetView.Group(group, GetUnread(ChatTargetKey("group", group.Id))))
            .Concat(friends.Select(friend => ChatTargetView.Friend(friend, GetUnread(ChatTargetKey("friend", friend.UserName)))))
            .ToList();
        FriendsList.ItemsSource = targets;
        if (_selectedChatTarget is not null)
        {
            FriendsList.SelectedItem = targets.FirstOrDefault(target => target.Kind == _selectedChatTarget.Kind && target.Id == _selectedChatTarget.Id);
        }
    }

    private int GetUnread(string key)
    {
        return _unreadCounts.TryGetValue(key, out var count) ? count : 0;
    }

    private void UpdateUnreadTitle()
    {
        var total = _unreadCounts.Values.Sum();
        Title = total > 0 ? $"每日任务助手（{total} 条新消息）" : "每日任务助手";
        if (FriendTabDot is not null)
        {
            FriendTabDot.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static string ChatTargetKey(ChatTargetView target)
    {
        return ChatTargetKey(target.Kind, target.Id);
    }

    private static string ChatTargetKey(string kind, string id)
    {
        return $"{kind}:{id}";
    }

    private void RefreshCustomStickerPanel()
    {
        if (CustomStickerPanel is null)
        {
            return;
        }

        CustomStickerPanel.Children.Clear();
        _settings.CustomStickerFiles ??= new List<string>();
        foreach (var path in _settings.CustomStickerFiles.Where(File.Exists).Take(24))
        {
            var image = new Image
            {
                Source = TryLoadStickerImage(path),
                Width = 32,
                Height = 32,
                Stretch = Stretch.Uniform
            };
            var button = new Button
            {
                Content = image,
                Tag = path,
                Padding = new Thickness(4),
                Margin = new Thickness(0, 0, 6, 6),
                Style = (Style)FindResource("QuietButton")
            };
            button.Click += CustomSticker_Click;
            CustomStickerPanel.Children.Add(button);
        }
    }

    private static BitmapImage? TryLoadStickerImage(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path);
            image.DecodePixelWidth = 64;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string> BuildImageDataUrlAsync(string path)
    {
        return await BuildMediaDataUrlAsync(path, 2 * 1024 * 1024);
    }

    private static async Task<string> BuildMediaDataUrlAsync(string path, int maxBytes)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        if (bytes.Length > maxBytes)
        {
            throw new InvalidOperationException($"文件不能超过 {maxBytes / 1024 / 1024}MB。");
        }

        var extension = Path.GetExtension(path).ToLowerInvariant();
        var mime = extension switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            ".mp4" => "video/mp4",
            _ => "image/png"
        };
        return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
    }

    private async Task LoadFriendsAsync(bool silent)
    {
        if (string.IsNullOrWhiteSpace(_settings.AuthToken))
        {
            ClearFriendUi();
            RefreshFriendAccountStatus();
            if (!silent)
            {
                EnsureLoggedInForFriends();
            }

            return;
        }

        if (_friendBusy)
        {
            return;
        }

        _friendBusy = true;
        if (!silent)
        {
            FriendStatusText.Text = "正在刷新好友...";
        }

        try
        {
            await LoadFriendsCoreAsync();
        }
        catch (Exception ex)
        {
            FriendStatusText.Text = $"好友刷新失败：{ex.Message}";
            if (!silent)
            {
                MessageBox.Show(ex.Message, "好友", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            _friendBusy = false;
            RefreshFriendAccountStatus();
        }
    }

    private async Task LoadFriendsCoreAsync()
    {
        var friends = await SyncClient.GetFriendsAsync(_settings.ServerUrl, _settings.AuthToken);
        var groups = await SyncClient.GetGroupsAsync(_settings.ServerUrl, _settings.AuthToken);
        _cachedFriends = friends;
        var targets = groups.Select(group => ChatTargetView.Group(group, GetUnread(ChatTargetKey("group", group.Id))))
            .Concat(friends.Select(friend => ChatTargetView.Friend(friend, GetUnread(ChatTargetKey("friend", friend.UserName)))))
            .ToList();
        FriendsList.ItemsSource = targets;

        if (targets.Count == 0)
        {
            _selectedFriendUserName = string.Empty;
            _selectedChatTarget = null;
            FriendMessagesList.ItemsSource = null;
            FriendChatTitleText.Text = "选择好友或群聊开始聊天";
            FriendStatusText.Text = "还没有好友或群聊，可以通过账号搜索添加好友。";
            return;
        }

        var selected = _selectedChatTarget is null
            ? targets.First()
            : targets.FirstOrDefault(target => target.Kind == _selectedChatTarget.Kind && target.Id == _selectedChatTarget.Id) ?? targets.First();
        _selectedChatTarget = selected;
        _selectedFriendUserName = selected.IsGroup ? string.Empty : selected.Id;
        FriendsList.SelectedItem = selected;
        FriendStatusText.Text = $"共有 {friends.Count} 位好友，{groups.Count} 个群聊。";
        await LoadMessagesCoreAsync(selected);
    }

    private async Task LoadMessagesAsync(ChatTargetView target)
    {
        if (_friendBusy || !EnsureLoggedInForFriends())
        {
            return;
        }

        await RunFriendActionAsync("正在刷新聊天...", async () => await LoadMessagesCoreAsync(target));
    }

    private async Task LoadMessagesCoreAsync(ChatTargetView target)
    {
        _selectedChatTarget = target;
        _selectedFriendUserName = target.IsGroup ? string.Empty : target.Id;
        FriendChatTitleText.Text = target.IsGroup ? $"群聊：{target.Title}" : $"和 {target.Title} 聊天";
        var messages = target.IsGroup
            ? await SyncClient.GetGroupMessagesAsync(_settings.ServerUrl, _settings.AuthToken, target.Id)
            : await SyncClient.GetMessagesAsync(_settings.ServerUrl, _settings.AuthToken, target.Id);
        _messageViews = new ObservableCollection<ChatMessageView>(messages.Select(message => new ChatMessageView(message, _settings.UserName)));
        FriendMessagesList.ItemsSource = _messageViews;
        var key = ChatTargetKey(target);
        _unreadCounts.Remove(key);
        UpdateUnreadTitle();
        if (messages.LastOrDefault() is { } lastMessage)
        {
            _lastMessageIds[key] = lastMessage.Id;
        }

        FriendStatusText.Text = _messageViews.Count == 0 ? "暂无聊天记录。" : $"共 {_messageViews.Count} 条聊天记录。";
        if (_messageViews.Count > 0)
        {
            FriendMessagesList.ScrollIntoView(_messageViews[^1]);
        }
    }

    private async Task RunFriendActionAsync(string busyText, Func<Task> action)
    {
        if (_friendBusy)
        {
            return;
        }

        _friendBusy = true;
        FriendStatusText.Text = busyText;
        RefreshFriendAccountStatus();
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            FriendStatusText.Text = $"好友功能失败：{ex.Message}";
            MessageBox.Show(ex.Message, "好友", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _friendBusy = false;
            RefreshFriendAccountStatus();
        }
    }

    private bool EnsureLoggedInForFriends()
    {
        _settings.ServerUrl = SyncClient.NormalizeServerUrl(ServerUrlBox?.Text ?? _settings.ServerUrl);
        if (ServerUrlBox is not null)
        {
            ServerUrlBox.Text = _settings.ServerUrl;
        }

        AppStorage.SaveSettings(_settings);
        if (!string.IsNullOrWhiteSpace(_settings.AuthToken))
        {
            return true;
        }

        MessageBox.Show("请先注册或登录账号后再使用好友聊天。", "好友", MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    private void RefreshFriendAccountStatus()
    {
        if (FriendAccountStatusText is null)
        {
            return;
        }

        var loggedIn = !string.IsNullOrWhiteSpace(_settings.AuthToken);
        FriendAccountStatusText.Text = string.Empty;
        FriendSearchBox.IsEnabled = loggedIn && !_friendBusy;
        FriendMessageBox.IsEnabled = loggedIn && !_friendBusy && _selectedChatTarget is not null;
    }

    private void ClearFriendUi()
    {
        _selectedFriendUserName = string.Empty;
        _selectedChatTarget = null;
        _cachedFriends = new List<FriendInfo>();
        _messageViews = new ObservableCollection<ChatMessageView>();
        _lastMessageIds.Clear();
        _unreadCounts.Clear();
        UpdateUnreadTitle();
        FriendSearchResultsList.ItemsSource = null;
        FriendsList.ItemsSource = null;
        FriendMessagesList.ItemsSource = null;
        FriendChatTitleText.Text = "选择好友或群聊开始聊天";
        FriendStatusText.Text = "登录后可以搜索账号、添加好友并聊天。";
    }

    private void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        AppStorage.Save(_state);
        var dialog = new SaveFileDialog
        {
            Title = "导出备份",
            Filter = "JSON 备份文件 (*.json)|*.json",
            FileName = $"每日任务助手备份-{DateTime.Now:yyyyMMdd-HHmm}.json"
        };

        if (dialog.ShowDialog(this) == true)
        {
            File.Copy(AppStorage.DataFile, dialog.FileName, overwrite: true);
            MessageBox.Show("备份已导出。", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入备份",
            Filter = "JSON 备份文件 (*.json)|*.json"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var result = MessageBox.Show("导入会覆盖当前本机数据，是否继续？", "导入备份", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        Directory.CreateDirectory(AppStorage.AppFolder);
        File.Copy(dialog.FileName, AppStorage.DataFile, overwrite: true);
        _state = AppStorage.Load();
        SetCurrentDate(DateTime.Today);
        MessageBox.Show("备份已导入。", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppStorage.AppFolder);
        Process.Start(new ProcessStartInfo(AppStorage.AppFolder) { UseShellExecute = true });
    }

    private void CarryUnfinished_Click(object sender, RoutedEventArgs e)
    {
        var previous = _state.Days.FirstOrDefault(day => day.Date == _currentDate.AddDays(-1));
        if (previous is null)
        {
            MessageBox.Show("前一天没有记录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var unfinished = previous.Tasks.Where(task => !task.Completed).ToList();
        if (unfinished.Count == 0)
        {
            MessageBox.Show("前一天没有未完成任务。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        foreach (var task in unfinished)
        {
            _currentRecord.Tasks.Add(new TaskItem
            {
                Title = task.Title,
                Priority = task.Priority,
                Note = string.IsNullOrWhiteSpace(task.Note) ? "从昨日带入。" : $"从昨日带入：{task.Note}"
            });
        }

        SaveAndRefresh();
        MessageBox.Show($"已带入 {unfinished.Count} 个未完成任务。", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void GenerateSummary_Click(object sender, RoutedEventArgs e)
    {
        SummaryOutputBox.Text = BuildDailySummary();
    }

    private void CopySummary_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SummaryOutputBox.Text))
        {
            SummaryOutputBox.Text = BuildDailySummary();
        }

        Clipboard.SetText(SummaryOutputBox.Text);
        MessageBox.Show("摘要已复制。", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private string BuildDailySummary()
    {
        var done = _currentRecord.Tasks.Where(task => task.Completed).Select(task => $"已完成：{task.Title}");
        var todo = _currentRecord.Tasks.Where(task => !task.Completed).Select(task => $"待推进：{task.Title}");
        var lines = new List<string>
        {
            _currentRecord.DisplayTitle,
            _currentRecord.DisplaySummary,
            $"今日重点：{(string.IsNullOrWhiteSpace(_currentRecord.FocusGoal) ? "未填写" : _currentRecord.FocusGoal)}",
            $"状态：{_currentRecord.Mood}",
            string.Empty
        };

        lines.AddRange(done.DefaultIfEmpty("已完成：无"));
        lines.AddRange(todo.DefaultIfEmpty("待推进：无"));

        if (!string.IsNullOrWhiteSpace(_currentRecord.DailyNote))
        {
            lines.Add(string.Empty);
            lines.Add("备注：");
            lines.Add(_currentRecord.DailyNote);
        }

        return string.Join(Environment.NewLine, lines);
    }
}
