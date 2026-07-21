using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace DailyTaskStudio;

public sealed class AppState
{
    public int SchemaVersion { get; set; } = 1;
    public List<DailyRecord> Days { get; set; } = new();
    public ObservableCollection<MemoItem> Memos { get; set; } = new();
}

public sealed class DailyRecord : INotifyPropertyChanged
{
    private string _dailyNote = string.Empty;
    private string _focusGoal = string.Empty;
    private string _mood = "平稳";

    public string DateKey { get; set; } = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public ObservableCollection<TaskItem> Tasks { get; set; } = new();
    public ObservableCollection<PlanItem> Plans { get; set; } = new();
    public ObservableCollection<FocusSession> FocusSessions { get; set; } = new();

    public string DailyNote
    {
        get => _dailyNote;
        set => SetField(ref _dailyNote, value ?? string.Empty);
    }

    public string FocusGoal
    {
        get => _focusGoal;
        set => SetField(ref _focusGoal, value ?? string.Empty);
    }

    public string Mood
    {
        get => _mood;
        set => SetField(ref _mood, string.IsNullOrWhiteSpace(value) ? "平稳" : value);
    }

    [JsonIgnore]
    public DateTime Date => DateTime.TryParseExact(DateKey, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
        ? date
        : DateTime.Today;

    [JsonIgnore]
    public int TotalTasks => Tasks.Count;

    [JsonIgnore]
    public int CompletedTasks => Tasks.Count(task => task.Completed);

    [JsonIgnore]
    public int FocusCount => FocusSessions.Count(session => session.Kind == FocusSessionKind.Focus);

    [JsonIgnore]
    public string DisplayTitle => Date.ToString("yyyy年M月d日 dddd", CultureInfo.GetCultureInfo("zh-CN"));

    [JsonIgnore]
    public string DisplaySummary
    {
        get
        {
            var percent = TotalTasks == 0 ? 0 : (int)Math.Round(CompletedTasks * 100.0 / TotalTasks);
            return $"{CompletedTasks}/{TotalTasks} 已完成 · {percent}% · 番茄 {FocusCount}";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class TaskItem : INotifyPropertyChanged
{
    private bool _completed;
    private string _title = string.Empty;
    private string _priority = "中";
    private string _note = string.Empty;
    private int _pomodoros;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public bool Completed
    {
        get => _completed;
        set => SetField(ref _completed, value);
    }

    public string Title
    {
        get => _title;
        set => SetField(ref _title, value ?? string.Empty);
    }

    public string Priority
    {
        get => _priority;
        set => SetField(ref _priority, string.IsNullOrWhiteSpace(value) ? "中" : value);
    }

    public string Note
    {
        get => _note;
        set => SetField(ref _note, value ?? string.Empty);
    }

    public int Pomodoros
    {
        get => _pomodoros;
        set => SetField(ref _pomodoros, Math.Max(0, value));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class FocusSession
{
    public DateTime StartedAt { get; set; } = DateTime.Now;
    public DateTime EndedAt { get; set; } = DateTime.Now;
    public int Minutes { get; set; } = 25;
    public string TaskId { get; set; } = string.Empty;
    public string TaskTitle { get; set; } = string.Empty;
    public FocusSessionKind Kind { get; set; } = FocusSessionKind.Focus;
}

public sealed class PlanItem : INotifyPropertyChanged
{
    private string _timeRange = string.Empty;
    private string _startTime = "09:00";
    private string _endTime = "10:00";
    private string _content = string.Empty;
    private string _status = "计划";
    private string _note = string.Empty;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string LinkedTaskId { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public string TimeRange
    {
        get => string.IsNullOrWhiteSpace(_timeRange) ? BuildTimeRange(_startTime, _endTime) : _timeRange;
        set
        {
            var range = (value ?? string.Empty).Trim();
            if (TryParseRange(range, out var start, out var end))
            {
                var normalizedRange = BuildTimeRange(start, end);
                var startChanged = _startTime != start;
                var endChanged = _endTime != end;
                var rangeChanged = _timeRange != normalizedRange;
                if (!startChanged && !endChanged && !rangeChanged)
                {
                    return;
                }

                _startTime = start;
                _endTime = end;
                _timeRange = normalizedRange;
                UpdatedAt = DateTime.Now;
                OnPropertyChanged(nameof(TimeRange));
                if (startChanged)
                {
                    OnPropertyChanged(nameof(StartTime));
                }

                if (endChanged)
                {
                    OnPropertyChanged(nameof(EndTime));
                }

                return;
            }

            if (_timeRange == range)
            {
                return;
            }

            _timeRange = range;
            UpdatedAt = DateTime.Now;
            OnPropertyChanged(nameof(TimeRange));
        }
    }

    public string StartTime
    {
        get => _startTime;
        set
        {
            var normalized = NormalizeTime(value, _startTime);
            if (_startTime == normalized)
            {
                return;
            }

            _startTime = normalized;
            _timeRange = BuildTimeRange(_startTime, _endTime);
            UpdatedAt = DateTime.Now;
            OnPropertyChanged(nameof(StartTime));
            OnPropertyChanged(nameof(TimeRange));
        }
    }

    public string EndTime
    {
        get => _endTime;
        set
        {
            var normalized = NormalizeTime(value, _endTime);
            if (_endTime == normalized)
            {
                return;
            }

            _endTime = normalized;
            _timeRange = BuildTimeRange(_startTime, _endTime);
            UpdatedAt = DateTime.Now;
            OnPropertyChanged(nameof(EndTime));
            OnPropertyChanged(nameof(TimeRange));
        }
    }

    public string Content
    {
        get => _content;
        set => SetField(ref _content, value ?? string.Empty);
    }

    public string Status
    {
        get => _status;
        set => SetField(ref _status, string.IsNullOrWhiteSpace(value) ? "计划" : value);
    }

    public string Note
    {
        get => _note;
        set => SetField(ref _note, value ?? string.Empty);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        UpdatedAt = DateTime.Now;
        OnPropertyChanged(propertyName);
    }

    private void OnPropertyChanged(string? propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private static string BuildTimeRange(string start, string end)
    {
        return $"{NormalizeTime(start, "09:00")}-{NormalizeTime(end, "10:00")}";
    }

    private static bool TryParseRange(string range, out string start, out string end)
    {
        start = "09:00";
        end = "10:00";
        var parts = range.Split('-', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            return false;
        }

        start = NormalizeTime(parts[0], start);
        end = NormalizeTime(parts[1], end);
        return true;
    }

    private static string NormalizeTime(string? value, string fallback)
    {
        if (TimeSpan.TryParse(value, out var time))
        {
            var minutes = Math.Clamp((int)Math.Round(time.TotalMinutes / 10.0) * 10, 0, 23 * 60 + 50);
            return $"{minutes / 60:00}:{minutes % 60:00}";
        }

        return fallback;
    }
}

public sealed class MemoItem : INotifyPropertyChanged
{
    private string _title = string.Empty;
    private string _content = string.Empty;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public string Title
    {
        get => _title;
        set => SetField(ref _title, value ?? string.Empty);
    }

    public string Content
    {
        get => _content;
        set => SetField(ref _content, value ?? string.Empty);
    }

    [JsonIgnore]
    public string Preview
    {
        get
        {
            var text = (Content ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
            return text.Length > 80 ? text[..80] + "..." : text;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        UpdatedAt = DateTime.Now;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        if (propertyName == nameof(Content))
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Preview)));
        }
    }
}

public enum FocusSessionKind
{
    Focus,
    ShortBreak,
    LongBreak
}

public sealed class HistoryRecordView
{
    public HistoryRecordView(DailyRecord record)
    {
        Record = record;
    }

    public DailyRecord Record { get; }
    public string Title => Record.DisplayTitle;
    public string Detail => Record.DisplaySummary;
}
