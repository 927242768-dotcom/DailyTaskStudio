using System.Globalization;
using System.IO;
using System.Text.Json;

namespace DailyTaskStudio;

public static class AppStorage
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string SettingsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DailyTaskStudio");

    public static string SettingsFile => Path.Combine(SettingsFolder, "settings.json");

    public static string DefaultDataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DailyTaskStudio");

    public static string AppFolder => ResolveDataFolder();

    public static string DataFile => Path.Combine(AppFolder, "records.json");

    public static AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                var json = File.ReadAllText(SettingsFile);
                return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
        }
        catch
        {
            // 设置损坏时回退到默认值，避免影响启动。
        }

        return new AppSettings();
    }

    public static void SaveSettings(AppSettings settings)
    {
        Directory.CreateDirectory(SettingsFolder);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(SettingsFile, json);
    }

    public static AppState Load()
    {
        Directory.CreateDirectory(AppFolder);

        if (!File.Exists(DataFile))
        {
            return CreateInitialState();
        }

        try
        {
            var json = File.ReadAllText(DataFile);
            var state = JsonSerializer.Deserialize<AppState>(json, JsonOptions) ?? CreateInitialState();
            Normalize(state);
            return state;
        }
        catch
        {
            var backupPath = Path.Combine(AppFolder, $"records-broken-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Copy(DataFile, backupPath, overwrite: true);
            return CreateInitialState();
        }
    }

    public static void Save(AppState state)
    {
        Directory.CreateDirectory(AppFolder);
        Normalize(state);

        var tempFile = DataFile + ".tmp";
        var json = JsonSerializer.Serialize(state, JsonOptions);
        File.WriteAllText(tempFile, json);

        if (File.Exists(DataFile))
        {
            File.Delete(DataFile);
        }

        File.Move(tempFile, DataFile);
    }

    public static DailyRecord GetOrCreate(AppState state, DateTime date)
    {
        var key = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var record = state.Days.FirstOrDefault(day => day.DateKey == key);
        if (record is not null)
        {
            return record;
        }

        record = new DailyRecord { DateKey = key };
        state.Days.Add(record);
        state.Days = state.Days.OrderByDescending(day => day.Date).ToList();
        Save(state);
        return record;
    }

    public static void Normalize(AppState state)
    {
        state.Days ??= new List<DailyRecord>();
        state.Memos ??= new System.Collections.ObjectModel.ObservableCollection<MemoItem>();

        foreach (var day in state.Days)
        {
            if (string.IsNullOrWhiteSpace(day.DateKey))
            {
                day.DateKey = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            day.Tasks ??= new System.Collections.ObjectModel.ObservableCollection<TaskItem>();
            day.Plans ??= new System.Collections.ObjectModel.ObservableCollection<PlanItem>();
            day.FocusSessions ??= new System.Collections.ObjectModel.ObservableCollection<FocusSession>();

            foreach (var task in day.Tasks)
            {
                if (string.IsNullOrWhiteSpace(task.Id))
                {
                    task.Id = Guid.NewGuid().ToString("N");
                }

                task.Title = task.Title?.Trim() ?? string.Empty;
                task.Priority = string.IsNullOrWhiteSpace(task.Priority) ? "中" : task.Priority;
                task.Note ??= string.Empty;
            }

            foreach (var plan in day.Plans)
            {
                if (string.IsNullOrWhiteSpace(plan.Id))
                {
                    plan.Id = Guid.NewGuid().ToString("N");
                }

                var trimmedRange = plan.TimeRange?.Trim() ?? string.Empty;
                if (plan.TimeRange != trimmedRange)
                {
                    plan.TimeRange = trimmedRange;
                }

                plan.Content = plan.Content?.Trim() ?? string.Empty;
                plan.Status = string.IsNullOrWhiteSpace(plan.Status) ? "计划" : plan.Status;
                plan.Note ??= string.Empty;
            }
        }

        state.Days = state.Days
            .GroupBy(day => day.DateKey)
            .Select(group => group.First())
            .OrderByDescending(day => day.Date)
            .ToList();

        foreach (var memo in state.Memos)
        {
            if (string.IsNullOrWhiteSpace(memo.Id))
            {
                memo.Id = Guid.NewGuid().ToString("N");
            }

            memo.Title = memo.Title?.Trim() ?? string.Empty;
            memo.Content ??= string.Empty;
        }

        state.Memos = new System.Collections.ObjectModel.ObservableCollection<MemoItem>(
            state.Memos
                .GroupBy(memo => memo.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderByDescending(memo => memo.UpdatedAt));
    }

    private static string ResolveDataFolder()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                var settings = LoadSettings();
                if (!string.IsNullOrWhiteSpace(settings?.DataFolder))
                {
                    return Path.GetFullPath(Environment.ExpandEnvironmentVariables(settings.DataFolder));
                }
            }
        }
        catch
        {
            // 设置损坏时回退到默认目录，避免影响启动。
        }

        return DefaultDataFolder;
    }

    private static AppState CreateInitialState()
    {
        var today = new DailyRecord
        {
            DateKey = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            FocusGoal = "先写下今天最重要的一件事。",
            Mood = "平稳"
        };

        today.Tasks.Add(new TaskItem
        {
            Title = "整理今天的任务清单",
            Priority = "高",
            Note = "可以把任务拆小一点，完成后打勾。"
        });

        return new AppState { Days = new List<DailyRecord> { today } };
    }

}

public sealed class AppSettings
{
    public string DataFolder { get; set; } = string.Empty;
    public string ServerUrl { get; set; } = SyncClient.DefaultServerUrl;
    public string UserName { get; set; } = string.Empty;
    public string AuthToken { get; set; } = string.Empty;
    public DateTimeOffset? LastSyncAt { get; set; }
    public bool HasSeenLoginPrompt { get; set; }
    public bool HasSeenProfilePrompt { get; set; }
    public List<string> CustomStickerFiles { get; set; } = new();
}
