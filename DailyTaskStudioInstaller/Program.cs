using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;

namespace DailyTaskStudioInstaller;

internal static class Program
{
    private const string AppName = "每日任务助手";
    private const string InstallFolderName = "DailyTaskStudioApp";
    private const string SettingsFolderName = "DailyTaskStudio";
    private const string InstalledExeName = "DailyTaskStudio.exe";

    [STAThread]
    private static int Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        try
        {
            using var form = new InstallerForm(GetDefaultDataDir());
            if (form.ShowDialog() != DialogResult.OK)
            {
                return 0;
            }

            var dataDir = form.SelectedDataPath;
            var installDir = Path.Combine(dataDir, InstallFolderName);
            var targetExe = Path.Combine(installDir, InstalledExeName);

            using var progressForm = new InstallProgressForm();
            progressForm.Show();
            progressForm.UpdateProgress(3, "正在准备安装目录...");
            Application.DoEvents();

            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(installDir);

            ExtractApp(targetExe, progressForm);
            progressForm.UpdateProgress(74, "正在写入数据保存设置...");
            Application.DoEvents();
            WriteSettings(dataDir);
            progressForm.UpdateProgress(82, "正在迁移旧数据...");
            Application.DoEvents();
            CopyOldDataIfNeeded(dataDir);
            progressForm.UpdateProgress(90, "正在创建快捷方式...");
            Application.DoEvents();
            CreateShortcuts(installDir, targetExe, dataDir);
            progressForm.UpdateProgress(100, "安装完成。");
            Application.DoEvents();

            MessageBox.Show(
                $"安装完成。\n\n桌面只会保留快捷方式。\n程序文件夹位置：\n{installDir}\n\n程序即将启动。",
                "每日任务助手安装器",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(targetExe) { UseShellExecute = true });
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "安装失败：\n" + ex.Message,
                "每日任务助手安装器",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return 1;
        }
    }

    private static string GetDefaultDataDir()
    {
        var lastDataDir = TryGetLastDataDirFromSettings();
        if (!string.IsNullOrWhiteSpace(lastDataDir))
        {
            return lastDataDir;
        }

        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return string.IsNullOrWhiteSpace(documents)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), SettingsFolderName)
            : Path.Combine(documents, "每日任务助手数据");
    }

    private static string TryGetLastDataDirFromSettings()
    {
        try
        {
            var settingsFile = Path.Combine(GetSettingsFolder(), "settings.json");
            if (!File.Exists(settingsFile))
            {
                return string.Empty;
            }

            var settings = JsonNode.Parse(File.ReadAllText(settingsFile))?.AsObject();
            var dataFolder = settings?["DataFolder"]?.GetValue<string>() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(dataFolder))
            {
                return string.Empty;
            }

            var fullPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(dataFolder));
            var root = Path.GetPathRoot(fullPath);
            return string.Equals(fullPath.TrimEnd(Path.DirectorySeparatorChar), root?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : fullPath;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string GetSettingsFolder()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), SettingsFolderName);
    }

    private static string GetOldDefaultDataDir()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), SettingsFolderName);
    }

    private static void ExtractApp(string targetExe, InstallProgressForm progressForm)
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("DailyTaskStudio.exe")
            ?? throw new InvalidOperationException("安装器中没有找到应用程序资源。");

        using var output = File.Create(targetExe);
        var totalBytes = resource.Length;
        var buffer = new byte[1024 * 256];
        long copied = 0;
        int read;
        while ((read = resource.Read(buffer, 0, buffer.Length)) > 0)
        {
            output.Write(buffer, 0, read);
            copied += read;
            var percent = totalBytes <= 0
                ? 20
                : 5 + (int)Math.Clamp(copied * 68 / totalBytes, 0, 68);
            progressForm.UpdateProgress(percent, "正在解包主程序...");
            Application.DoEvents();
        }
    }

    private static void WriteSettings(string dataDir)
    {
        var settingsFolder = GetSettingsFolder();
        Directory.CreateDirectory(settingsFolder);
        var settingsFile = Path.Combine(settingsFolder, "settings.json");
        JsonObject settings;
        try
        {
            settings = File.Exists(settingsFile)
                ? JsonNode.Parse(File.ReadAllText(settingsFile))?.AsObject() ?? new JsonObject()
                : new JsonObject();
        }
        catch
        {
            settings = new JsonObject();
        }

        settings["DataFolder"] = dataDir;
        var json = settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(settingsFile, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void CopyOldDataIfNeeded(string dataDir)
    {
        var oldFile = Path.Combine(GetOldDefaultDataDir(), "records.json");
        var newFile = Path.Combine(dataDir, "records.json");
        if (File.Exists(oldFile) && !File.Exists(newFile))
        {
            File.Copy(oldFile, newFile);
        }
    }

    private static void CreateShortcuts(string installDir, string targetExe, string dataDir)
    {
        var desktopShortcut = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            AppName + ".lnk");

        var startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName);
        Directory.CreateDirectory(startMenuDir);
        var startMenuShortcut = Path.Combine(startMenuDir, AppName + ".lnk");

        CreateShortcut(desktopShortcut, targetExe, string.Empty, installDir, "记录每日任务、历史备注与番茄钟");
        CreateShortcut(startMenuShortcut, targetExe, string.Empty, installDir, "记录每日任务、历史备注与番茄钟");

        var uninstallScript = Path.Combine(installDir, "UninstallDailyTaskStudio.ps1");
        File.WriteAllText(uninstallScript, BuildUninstallScript(installDir, dataDir), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var uninstallShortcut = Path.Combine(startMenuDir, "卸载 " + AppName + ".lnk");
        CreateShortcut(
            uninstallShortcut,
            "powershell.exe",
            $"-NoProfile -ExecutionPolicy Bypass -File \"{uninstallScript}\"",
            installDir,
            "卸载每日任务助手");
    }

    private static string BuildUninstallScript(string installDir, string dataDir)
    {
        var escapedInstallDir = installDir.Replace("'", "''");
        var escapedDataDir = dataDir.Replace("'", "''");
        return $$"""
        $ErrorActionPreference = 'SilentlyContinue'
        Add-Type -AssemblyName System.Windows.Forms
        $appName = '每日任务助手'
        $installDir = '{{escapedInstallDir}}'
        $dataDir = '{{escapedDataDir}}'
        $settingsDir = Join-Path $env:LOCALAPPDATA 'DailyTaskStudio'
        Remove-Item -LiteralPath (Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) "$appName.lnk") -Force
        Remove-Item -LiteralPath (Join-Path ([Environment]::GetFolderPath('Programs')) $appName) -Recurse -Force
        Remove-Item -LiteralPath (Join-Path $settingsDir 'settings.json') -Force
        Remove-Item -LiteralPath $installDir -Recurse -Force
        [System.Windows.Forms.MessageBox]::Show("卸载完成。任务数据仍保留在：`n$dataDir", '每日任务助手')
        """;
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string arguments, string workingDirectory, string description)
    {
        var link = (IShellLinkW)(object)new ShellLink();
        link.SetPath(targetPath);
        link.SetArguments(arguments);
        link.SetWorkingDirectory(workingDirectory);
        link.SetDescription(description);
        link.SetIconLocation(targetPath, 0);

        var file = (IPersistFile)link;
        file.Save(shortcutPath, true);
    }

    private sealed class InstallerSettings
    {
        public string DataFolder { get; set; } = string.Empty;
    }
}

internal sealed class InstallerForm : Form
{
    private readonly TextBox _dataPathBox;

    public InstallerForm(string defaultDataPath)
    {
        Text = "每日任务助手安装器";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new System.Drawing.Size(620, 280);
        Font = new System.Drawing.Font("Microsoft YaHei UI", 9F);

        var title = new Label
        {
            Text = "安装 每日任务助手",
            AutoSize = false,
            Left = 24,
            Top = 22,
            Width = 540,
            Height = 32,
            Font = new System.Drawing.Font(Font.FontFamily, 14F, System.Drawing.FontStyle.Bold)
        };

        var description = new Label
        {
            Text = "请选择每日任务数据的自动保存位置。程序文件夹会自动放在该位置下，桌面只创建快捷方式。",
            AutoSize = false,
            Left = 24,
            Top = 62,
            Width = 560,
            Height = 42
        };

        var dataPathLabel = new Label
        {
            Text = "数据保存路径",
            AutoSize = false,
            Left = 24,
            Top = 122,
            Width = 150,
            Height = 24
        };

        _dataPathBox = new TextBox
        {
            Left = 24,
            Top = 148,
            Width = 460,
            Height = 28,
            Text = defaultDataPath
        };

        var dataBrowseButton = new Button
        {
            Text = "浏览...",
            Left = 494,
            Top = 146,
            Width = 90,
            Height = 31
        };
        dataBrowseButton.Click += (_, _) => BrowseForFolder(_dataPathBox, "选择每日任务数据的保存路径");

        var hint = new Label
        {
            Text = "安装后：records.json 和程序文件夹 DailyTaskStudioApp 都会在这个数据目录下。桌面不会出现额外文件夹。",
            AutoSize = false,
            Left = 24,
            Top = 188,
            Width = 560,
            Height = 36,
            ForeColor = System.Drawing.Color.FromArgb(88, 104, 100)
        };

        var installButton = new Button
        {
            Text = "安装",
            Left = 408,
            Top = 232,
            Width = 84,
            Height = 32,
            DialogResult = DialogResult.OK
        };
        installButton.Click += InstallButton_Click;

        var cancelButton = new Button
        {
            Text = "取消",
            Left = 500,
            Top = 232,
            Width = 84,
            Height = 32,
            DialogResult = DialogResult.Cancel
        };

        Controls.AddRange(new Control[]
        {
            title,
            description,
            dataPathLabel,
            _dataPathBox,
            dataBrowseButton,
            hint,
            installButton,
            cancelButton
        });

        AcceptButton = installButton;
        CancelButton = cancelButton;

        try
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch
        {
            // 图标提取失败不影响安装。
        }
    }

    public string SelectedDataPath => NormalizePath(_dataPathBox.Text);

    private static string NormalizePath(string path)
    {
        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim()));
    }

    private void BrowseForFolder(TextBox target, string description)
    {
        var current = TryNormalizePath(target.Text);
        using var dialog = new FolderBrowserDialog
        {
            Description = description,
            UseDescriptionForTitle = true,
            SelectedPath = current is not null && Directory.Exists(current)
                ? current
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            target.Text = dialog.SelectedPath;
        }
    }

    private static string? TryNormalizePath(string path)
    {
        try
        {
            return string.IsNullOrWhiteSpace(path) ? null : NormalizePath(path);
        }
        catch
        {
            return null;
        }
    }

    private void InstallButton_Click(object? sender, EventArgs e)
    {
        try
        {
            ValidateWritableFolder(SelectedDataPath, "数据保存路径");
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex)
        {
            DialogResult = DialogResult.None;
            MessageBox.Show(this, ex.Message, "路径不可用", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static void ValidateWritableFolder(string path, string label)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException($"请先选择{label}。");
        }

        var root = Path.GetPathRoot(path);
        if (string.Equals(path.TrimEnd(Path.DirectorySeparatorChar), root?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{label}不能直接使用磁盘根目录，请选择一个具体文件夹。");
        }

        Directory.CreateDirectory(path);
        var testFile = Path.Combine(path, ".write-test");
        File.WriteAllText(testFile, "ok");
        File.Delete(testFile);
    }
}

internal sealed class InstallProgressForm : Form
{
    private readonly ProgressBar _progressBar;
    private readonly Label _percentLabel;
    private readonly Label _statusLabel;

    public InstallProgressForm()
    {
        Text = "每日任务助手安装器";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ControlBox = false;
        ClientSize = new System.Drawing.Size(520, 170);
        Font = new System.Drawing.Font("Microsoft YaHei UI", 9F);

        var title = new Label
        {
            Text = "正在安装 每日任务助手",
            AutoSize = false,
            Left = 24,
            Top = 22,
            Width = 420,
            Height = 28,
            Font = new System.Drawing.Font(Font.FontFamily, 13F, System.Drawing.FontStyle.Bold)
        };

        _statusLabel = new Label
        {
            Text = "正在准备...",
            AutoSize = false,
            Left = 24,
            Top = 62,
            Width = 430,
            Height = 24
        };

        _percentLabel = new Label
        {
            Text = "0%",
            AutoSize = false,
            Left = 448,
            Top = 62,
            Width = 48,
            Height = 24,
            TextAlign = System.Drawing.ContentAlignment.MiddleRight
        };

        _progressBar = new ProgressBar
        {
            Left = 24,
            Top = 98,
            Width = 472,
            Height = 24,
            Minimum = 0,
            Maximum = 100,
            Value = 0
        };

        Controls.AddRange(new Control[] { title, _statusLabel, _percentLabel, _progressBar });

        try
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch
        {
            // 图标提取失败不影响进度显示。
        }
    }

    public void UpdateProgress(int percent, string status)
    {
        percent = Math.Clamp(percent, 0, 100);
        _progressBar.Value = percent;
        _percentLabel.Text = percent + "%";
        _statusLabel.Text = status;
        Refresh();
    }
}

[ComImport]
[Guid("00021401-0000-0000-C000-000000000046")]
internal sealed class ShellLink
{
}

[ComImport]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("000214F9-0000-0000-C000-000000000046")]
internal interface IShellLinkW
{
    void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
    void GetIDList(out IntPtr ppidl);
    void SetIDList(IntPtr pidl);
    void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
    void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
    void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
    void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
    void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
    void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
    void GetHotkey(out short pwHotkey);
    void SetHotkey(short wHotkey);
    void GetShowCmd(out int piShowCmd);
    void SetShowCmd(int iShowCmd);
    void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
    void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
    void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
    void Resolve(IntPtr hwnd, uint fFlags);
    void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
}

[ComImport]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("0000010B-0000-0000-C000-000000000046")]
internal interface IPersistFile
{
    void GetClassID(out Guid pClassID);
    void IsDirty();
    void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
    void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, bool fRemember);
    void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
    void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
}
