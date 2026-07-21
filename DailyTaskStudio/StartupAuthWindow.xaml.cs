using System.Windows;

namespace DailyTaskStudio;

public partial class StartupAuthWindow : Window
{
    private readonly AppState _localState;
    private bool _busy;

    public StartupAuthWindow(AppSettings settings, AppState localState)
    {
        InitializeComponent();
        Settings = settings;
        _localState = localState;
        ServerUrlBox.Text = SyncClient.NormalizeServerUrl(settings.ServerUrl);
        UserNameBox.Text = settings.UserName;
        StatusText.Text = "请选择登录、注册或游客使用。";
    }

    public AppSettings Settings { get; }
    public AppState? SyncedState { get; private set; }

    private async void RegisterButton_Click(object sender, RoutedEventArgs e)
    {
        await RunAuthAsync(register: true);
    }

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        await RunAuthAsync(register: false);
    }

    private void GuestButton_Click(object sender, RoutedEventArgs e)
    {
        Settings.ServerUrl = SyncClient.NormalizeServerUrl(ServerUrlBox.Text);
        Settings.UserName = string.Empty;
        Settings.AuthToken = string.Empty;
        Settings.HasSeenLoginPrompt = true;
        DialogResult = true;
    }

    private async Task RunAuthAsync(bool register)
    {
        if (_busy || !TryReadInputs(out var serverUrl, out var userName, out var password))
        {
            return;
        }

        SetBusy(true, register ? "正在注册并同步..." : "正在登录并同步...");
        try
        {
            var auth = register
                ? await SyncClient.RegisterAsync(serverUrl, userName, password)
                : await SyncClient.LoginAsync(serverUrl, userName, password);

            var changedUser = !string.Equals(Settings.UserName, auth.UserName, StringComparison.OrdinalIgnoreCase);
            Settings.ServerUrl = SyncClient.NormalizeServerUrl(serverUrl);
            Settings.UserName = auth.UserName;
            Settings.AuthToken = auth.Token;
            Settings.HasSeenLoginPrompt = true;
            if (changedUser)
            {
                Settings.HasSeenProfilePrompt = false;
            }

            AppStorage.Normalize(_localState);
            var response = await SyncClient.MergeAsync(Settings.ServerUrl, Settings.AuthToken, _localState);
            SyncedState = response.State;
            Settings.LastSyncAt = response.SyncedAt.ToLocalTime();
            DialogResult = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            SetBusy(false, ex.Message);
        }
    }

    private bool TryReadInputs(out string serverUrl, out string userName, out string password)
    {
        serverUrl = SyncClient.NormalizeServerUrl(ServerUrlBox.Text);
        userName = UserNameBox.Text.Trim();
        password = PasswordBox.Password;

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

    private void SetBusy(bool busy, string text)
    {
        _busy = busy;
        StatusText.Text = text;
        RegisterButton.IsEnabled = !busy;
        LoginButton.IsEnabled = !busy;
        GuestButton.IsEnabled = !busy;
        ServerUrlBox.IsEnabled = !busy;
        UserNameBox.IsEnabled = !busy;
        PasswordBox.IsEnabled = !busy;
    }
}
