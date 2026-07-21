using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using System.IO;
using System.Windows.Media;
using TextBox = System.Windows.Controls.TextBox;

namespace DailyTaskStudio;

public partial class AccountWindow : Window
{
    private bool _busy;

    public AccountWindow(AppSettings settings, AppState state)
    {
        InitializeComponent();
        Settings = settings;
        State = state;

        ServerUrlBox.Text = SyncClient.NormalizeServerUrl(Settings.ServerUrl);
        UserNameBox.Text = Settings.UserName;
        PasswordNoteText.Text = "出于安全考虑，软件不会保存明文密码，因此不能查看已保存的历史密码；可以显示当前输入内容，并在这里修改密码。";
        StatusText.Text = "账号信息已载入。";
        RefreshAccountState();
    }

    public AppSettings Settings { get; }
    public AppState State { get; private set; }

    private async void RegisterButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadLoginInputs(out var serverUrl, out var userName, out var password))
        {
            return;
        }

        await RunAccountActionAsync("正在注册...", async () =>
        {
            var auth = await SyncClient.RegisterAsync(serverUrl, userName, password);
            ApplyAuth(serverUrl, auth);
            await MergeCloudInternalAsync();
            StatusText.Text = "注册完成，已自动登录并合并同步。";
        });
    }

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadLoginInputs(out var serverUrl, out var userName, out var password))
        {
            return;
        }

        await RunAccountActionAsync("正在登录...", async () =>
        {
            var auth = await SyncClient.LoginAsync(serverUrl, userName, password);
            ApplyAuth(serverUrl, auth);
            await MergeCloudInternalAsync();
            StatusText.Text = "登录完成，已合并同步。";
        });
    }

    private void LogoutButton_Click(object sender, RoutedEventArgs e)
    {
        Settings.ServerUrl = SyncClient.NormalizeServerUrl(ServerUrlBox.Text);
        Settings.UserName = string.Empty;
        Settings.AuthToken = string.Empty;
        Settings.LastSyncAt = null;
        Settings.HasSeenLoginPrompt = true;
        AppStorage.SaveSettings(Settings);
        UserNameBox.Clear();
        ClearLoginPassword();
        RefreshAccountState();
        StatusText.Text = "已退出登录。";
    }

    private void GuestButton_Click(object sender, RoutedEventArgs e)
    {
        Settings.ServerUrl = SyncClient.NormalizeServerUrl(ServerUrlBox.Text);
        Settings.UserName = string.Empty;
        Settings.AuthToken = string.Empty;
        Settings.HasSeenLoginPrompt = true;
        AppStorage.SaveSettings(Settings);
        RefreshAccountState();
        StatusText.Text = "当前为游客使用。";
    }

    private async void ChangePasswordButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedIn())
        {
            return;
        }

        var oldPassword = GetPassword(OldPasswordBox, OldPasswordTextBox, ShowChangePasswordBox.IsChecked == true);
        var newPassword = GetPassword(NewPasswordBox, NewPasswordTextBox, ShowChangePasswordBox.IsChecked == true);
        var confirmPassword = GetPassword(ConfirmPasswordBox, ConfirmPasswordTextBox, ShowChangePasswordBox.IsChecked == true);

        if (string.IsNullOrWhiteSpace(oldPassword) || string.IsNullOrWhiteSpace(newPassword))
        {
            StatusText.Text = "请填写原密码和新密码。";
            return;
        }

        if (newPassword.Length < 6)
        {
            StatusText.Text = "新密码至少需要 6 位。";
            return;
        }

        if (newPassword != confirmPassword)
        {
            StatusText.Text = "两次输入的新密码不一致。";
            return;
        }

        await RunAccountActionAsync("正在修改密码...", async () =>
        {
            await SyncClient.ChangePasswordAsync(Settings.ServerUrl, Settings.AuthToken, oldPassword, newPassword);
            ClearChangePassword();
            StatusText.Text = "密码已修改。";
        });
    }

    private async void EditProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedIn())
        {
            return;
        }

        await RunAccountActionAsync("正在打开个人信息...", async () =>
        {
            var profile = await SyncClient.GetProfileAsync(Settings.ServerUrl, Settings.AuthToken);
            var result = await ShowProfileEditorAsync(profile);
            if (result is null)
            {
                StatusText.Text = "已取消修改个人信息。";
                return;
            }

            await SyncClient.UpdateProfileAsync(Settings.ServerUrl, Settings.AuthToken, result.Value.Nickname, result.Value.AvatarData);
            Settings.HasSeenProfilePrompt = true;
            AppStorage.SaveSettings(Settings);
            StatusText.Text = "个人信息已更新。";
        });
    }

    private async Task<ProfileEditResult?> ShowProfileEditorAsync(UserProfileInfo profile)
    {
        var window = new Window
        {
            Title = "更改个人信息",
            Owner = this,
            Width = 440,
            Height = 390,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)new BrushConverter().ConvertFromString("#F4F7F6")!
        };

        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(new TextBlock { Text = "头像与昵称", FontSize = 22, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("InkBrush") });
        root.Children.Add(new TextBlock { Text = "这些资料会显示在好友聊天里。", Foreground = (Brush)FindResource("MutedBrush"), Margin = new Thickness(0, 8, 0, 16) });

        var avatarData = profile.AvatarData ?? string.Empty;
        var avatarImage = new Image { Width = 82, Height = 82, Stretch = Stretch.UniformToFill, Source = ChatMessageView.TryCreateImage(avatarData) };
        var avatarFrame = new Border { Width = 88, Height = 88, CornerRadius = new CornerRadius(44), Background = (Brush)new BrushConverter().ConvertFromString("#DDEBE6")!, Child = avatarImage, Margin = new Thickness(0, 0, 0, 12) };
        root.Children.Add(avatarFrame);

        var chooseButton = new Button { Content = "选择头像", Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 16) };
        chooseButton.Click += async (_, _) =>
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择头像",
                Filter = "图片文件 (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg"
            };

            if (dialog.ShowDialog(window) == true)
            {
                avatarData = await BuildProfileImageDataUrlAsync(dialog.FileName);
                avatarImage.Source = ChatMessageView.TryCreateImage(avatarData);
            }
        };
        root.Children.Add(chooseButton);

        root.Children.Add(new TextBlock { Text = "昵称", Foreground = (Brush)FindResource("MutedBrush"), Margin = new Thickness(0, 0, 0, 6) });
        var nicknameBox = new TextBox { Text = profile.Nickname, Height = 38, MaxLength = 30, VerticalContentAlignment = VerticalAlignment.Center };
        root.Children.Add(nicknameBox);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var saveButton = new Button { Content = "保存", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(16, 7, 16, 7) };
        var cancelButton = new Button { Content = "取消", Style = (Style)FindResource("QuietButton"), Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(10, 0, 0, 0) };
        buttons.Children.Add(saveButton);
        buttons.Children.Add(cancelButton);
        root.Children.Add(buttons);

        ProfileEditResult? result = null;
        saveButton.Click += (_, _) =>
        {
            result = new ProfileEditResult(nicknameBox.Text.Trim(), avatarData);
            window.DialogResult = true;
        };
        cancelButton.Click += (_, _) => window.DialogResult = false;
        window.Content = root;
        window.ShowDialog();
        return result;
    }

    private static async Task<string> BuildProfileImageDataUrlAsync(string path)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        if (bytes.Length > 2 * 1024 * 1024)
        {
            throw new InvalidOperationException("头像图片不能超过 2MB。");
        }

        var extension = Path.GetExtension(path).ToLowerInvariant();
        var mime = extension is ".jpg" or ".jpeg" ? "image/jpeg" : "image/png";
        return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
    }

    private readonly record struct ProfileEditResult(string Nickname, string AvatarData);

    private async void MergeButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedIn())
        {
            return;
        }

        await RunAccountActionAsync("正在合并同步...", async () =>
        {
            await MergeCloudInternalAsync();
            StatusText.Text = "合并同步完成。";
        });
    }

    private async void UploadButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedIn())
        {
            return;
        }

        var result = MessageBox.Show("上传会用本机数据覆盖云端数据，是否继续？", "上传本机", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await RunAccountActionAsync("正在上传本机数据...", async () =>
        {
            AppStorage.Save(State);
            var response = await SyncClient.UploadAsync(Settings.ServerUrl, Settings.AuthToken, State);
            ApplySyncedState(response);
            StatusText.Text = "本机数据已上传到云端。";
        });
    }

    private async void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureLoggedIn())
        {
            return;
        }

        var result = MessageBox.Show("下载会用云端数据覆盖本机当前数据，是否继续？", "下载云端", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await RunAccountActionAsync("正在下载云端数据...", async () =>
        {
            var response = await SyncClient.DownloadAsync(Settings.ServerUrl, Settings.AuthToken);
            ApplySyncedState(response);
            StatusText.Text = "云端数据已下载到本机。";
        });
    }

    private async Task RunAccountActionAsync(string busyText, Func<Task> action)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        SetControlsEnabled(false);
        StatusText.Text = busyText;
        try
        {
            await action();
            RefreshAccountState();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            MessageBox.Show(ex.Message, "账号", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;
            SetControlsEnabled(true);
        }
    }

    private async Task MergeCloudInternalAsync()
    {
        AppStorage.Save(State);
        var response = await SyncClient.MergeAsync(Settings.ServerUrl, Settings.AuthToken, State);
        ApplySyncedState(response);
    }

    private void ApplySyncedState(SyncResponse response)
    {
        State = response.State ?? new AppState();
        AppStorage.Normalize(State);
        Settings.LastSyncAt = response.SyncedAt.ToLocalTime();
        Settings.HasSeenLoginPrompt = true;
        AppStorage.SaveSettings(Settings);
        AppStorage.Save(State);
    }

    private void ApplyAuth(string serverUrl, AuthResponse auth)
    {
        var changedUser = !string.Equals(Settings.UserName, auth.UserName, StringComparison.OrdinalIgnoreCase);
        Settings.ServerUrl = SyncClient.NormalizeServerUrl(serverUrl);
        Settings.UserName = auth.UserName;
        Settings.AuthToken = auth.Token;
        Settings.HasSeenLoginPrompt = true;
        if (changedUser)
        {
            Settings.HasSeenProfilePrompt = false;
        }

        AppStorage.SaveSettings(Settings);
        ServerUrlBox.Text = Settings.ServerUrl;
        UserNameBox.Text = Settings.UserName;
        ClearLoginPassword();
    }

    private bool TryReadLoginInputs(out string serverUrl, out string userName, out string password)
    {
        serverUrl = SyncClient.NormalizeServerUrl(ServerUrlBox.Text);
        userName = UserNameBox.Text.Trim();
        password = GetPassword(PasswordBox, PasswordTextBox, ShowPasswordBox.IsChecked == true);

        if (string.IsNullOrWhiteSpace(userName))
        {
            StatusText.Text = "请先输入账号。";
            UserNameBox.Focus();
            return false;
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            StatusText.Text = "请先输入密码。";
            PasswordBox.Focus();
            return false;
        }

        ServerUrlBox.Text = serverUrl;
        return true;
    }

    private bool EnsureLoggedIn()
    {
        Settings.ServerUrl = SyncClient.NormalizeServerUrl(ServerUrlBox.Text);
        AppStorage.SaveSettings(Settings);
        if (!string.IsNullOrWhiteSpace(Settings.AuthToken))
        {
            return true;
        }

        StatusText.Text = "请先登录账号。";
        return false;
    }

    private void RefreshAccountState()
    {
        var accountText = string.IsNullOrWhiteSpace(Settings.AuthToken) ? "未登录 / 游客使用" : $"已登录：{Settings.UserName}";
        var syncText = Settings.LastSyncAt is null ? "最后同步：暂无" : $"最后同步：{Settings.LastSyncAt.Value:yyyy-MM-dd HH:mm:ss}";
        AccountStateText.Text = $"{accountText}\n服务器：{SyncClient.NormalizeServerUrl(ServerUrlBox.Text)}\n{syncText}";
    }

    private void SetControlsEnabled(bool enabled)
    {
        RegisterButton.IsEnabled = enabled;
        LoginButton.IsEnabled = enabled;
        LogoutButton.IsEnabled = enabled;
        EditProfileButton.IsEnabled = enabled;
        ChangePasswordButton.IsEnabled = enabled;
        MergeButton.IsEnabled = enabled;
        UploadButton.IsEnabled = enabled;
        DownloadButton.IsEnabled = enabled;
    }

    private void ShowPasswordBox_Changed(object sender, RoutedEventArgs e)
    {
        TogglePasswordVisibility(PasswordBox, PasswordTextBox, ShowPasswordBox.IsChecked == true);
    }

    private void ShowChangePasswordBox_Changed(object sender, RoutedEventArgs e)
    {
        var visible = ShowChangePasswordBox.IsChecked == true;
        TogglePasswordVisibility(OldPasswordBox, OldPasswordTextBox, visible);
        TogglePasswordVisibility(NewPasswordBox, NewPasswordTextBox, visible);
        TogglePasswordVisibility(ConfirmPasswordBox, ConfirmPasswordTextBox, visible);
    }

    private static void TogglePasswordVisibility(PasswordBox passwordBox, TextBox textBox, bool visible)
    {
        if (visible)
        {
            textBox.Text = passwordBox.Password;
            textBox.Visibility = Visibility.Visible;
            passwordBox.Visibility = Visibility.Collapsed;
            return;
        }

        passwordBox.Password = textBox.Text;
        passwordBox.Visibility = Visibility.Visible;
        textBox.Visibility = Visibility.Collapsed;
    }

    private static string GetPassword(PasswordBox passwordBox, TextBox textBox, bool visible)
    {
        return visible ? textBox.Text : passwordBox.Password;
    }

    private void ClearLoginPassword()
    {
        PasswordBox.Clear();
        PasswordTextBox.Clear();
    }

    private void ClearChangePassword()
    {
        OldPasswordBox.Clear();
        OldPasswordTextBox.Clear();
        NewPasswordBox.Clear();
        NewPasswordTextBox.Clear();
        ConfirmPasswordBox.Clear();
        ConfirmPasswordTextBox.Clear();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
