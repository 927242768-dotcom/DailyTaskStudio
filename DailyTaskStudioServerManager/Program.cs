using Microsoft.Win32;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace DailyTaskStudioServerManager;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Any(arg => string.Equals(arg, "--start-server", StringComparison.OrdinalIgnoreCase)))
        {
            ServerRuntime.StartServerHidden();
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new ServerManagerForm());
    }
}

internal static class ServerRuntime
{
    public const string StartupValueName = "DailyTaskStudioSyncServer";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string ServerExe => Path.Combine(AppContext.BaseDirectory, "每日任务助手同步服务器.exe");
    public static string ManagerExe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "同步服务器开机自启设置.exe");

    public static bool ServerExists => File.Exists(ServerExe);

    public static void InstallStartup()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        key.SetValue(StartupValueName, $"\"{ManagerExe}\" --start-server");
    }

    public static void UninstallStartup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        key?.DeleteValue(StartupValueName, throwOnMissingValue: false);
    }

    public static bool HasStartup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(StartupValueName) is not null;
    }

    public static bool IsServerRunning()
    {
        return GetServerProcesses().Any();
    }

    public static void StartServerHidden()
    {
        if (!ServerExists || IsServerRunning())
        {
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = ServerExe,
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    public static void StopServer()
    {
        foreach (var process in GetServerProcesses())
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // 进程可能已经退出，忽略即可。
            }
        }
    }

    private static IEnumerable<Process> GetServerProcesses()
    {
        var processName = Path.GetFileNameWithoutExtension(ServerExe);
        foreach (var process in Process.GetProcessesByName(processName))
        {
            yield return process;
        }
    }
}

internal sealed class ServerManagerForm : Form
{
    private readonly Label _statusLabel = new();

    public ServerManagerForm()
    {
        Text = "同步服务器开机自启设置";
        Width = 560;
        Height = 330;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        Font = new Font("Microsoft YaHei UI", 10F);

        var title = new Label
        {
            Text = "每日任务助手同步服务器",
            Font = new Font(Font, FontStyle.Bold),
            AutoSize = false,
            Left = 24,
            Top = 22,
            Width = 490,
            Height = 30
        };

        _statusLabel.Left = 24;
        _statusLabel.Top = 60;
        _statusLabel.Width = 500;
        _statusLabel.Height = 92;

        var installButton = CreateButton("安装/更新开机自启", 24, 170, InstallStartup);
        var startButton = CreateButton("立即后台启动", 210, 170, StartServer);
        var stopButton = CreateButton("停止服务器", 370, 170, StopServer);
        var uninstallButton = CreateButton("取消开机自启", 24, 225, UninstallStartup);
        var refreshButton = CreateButton("刷新状态", 210, 225, RefreshStatus);

        Controls.AddRange([title, _statusLabel, installButton, startButton, stopButton, uninstallButton, refreshButton]);
        RefreshStatus();
    }

    private Button CreateButton(string text, int left, int top, Action action)
    {
        var button = new Button
        {
            Text = text,
            Left = left,
            Top = top,
            Width = 150,
            Height = 36
        };
        button.Click += (_, _) => action();
        return button;
    }

    private void InstallStartup()
    {
        if (!ServerRuntime.ServerExists)
        {
            MessageBox.Show("没有找到 每日任务助手同步服务器.exe，请把本工具放在同步服务器同一目录下。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            ServerRuntime.InstallStartup();
            ServerRuntime.StartServerHidden();
            MessageBox.Show("已安装开机自启，并已尝试立即后台启动服务器。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        RefreshStatus();
    }

    private void UninstallStartup()
    {
        try
        {
            ServerRuntime.UninstallStartup();
            MessageBox.Show("已取消开机自启。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        RefreshStatus();
    }

    private void StartServer()
    {
        if (!ServerRuntime.ServerExists)
        {
            MessageBox.Show("没有找到 每日任务助手同步服务器.exe。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        ServerRuntime.StartServerHidden();
        RefreshStatus();
    }

    private void StopServer()
    {
        ServerRuntime.StopServer();
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        var serverText = ServerRuntime.ServerExists ? $"服务器程序：{ServerRuntime.ServerExe}" : "服务器程序：未找到";
        var runningText = ServerRuntime.IsServerRunning() ? "运行状态：正在后台运行" : "运行状态：未运行";
        var startupText = ServerRuntime.HasStartup() ? "开机自启：已安装（当前用户启动项）" : "开机自启：未安装";
        _statusLabel.Text = $"{serverText}\n{runningText}\n{startupText}\n默认地址：http://本机IP:5088";
    }
}
