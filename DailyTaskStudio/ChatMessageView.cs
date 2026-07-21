using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace DailyTaskStudio;

public sealed class ChatMessageView : INotifyPropertyChanged
{
    private string _sentAtText = string.Empty;

    public ChatMessageView(ChatMessageDto message, string currentUserName)
    {
        Id = message.Id;
        FromUserName = message.FromUserName;
        IsMine = string.Equals(message.FromUserName, currentUserName, StringComparison.OrdinalIgnoreCase);
        Header = IsMine
            ? "我"
            : string.IsNullOrWhiteSpace(message.FromDisplayName) ? message.FromUserName : message.FromDisplayName;
        Text = message.IsRevoked ? "已撤回一条消息" : message.Text;
        MessageType = message.IsRevoked ? "text" : string.IsNullOrWhiteSpace(message.MessageType) ? "text" : message.MessageType;
        FileName = message.FileName ?? string.Empty;
        MediaData = message.ImageData ?? string.Empty;
        SentAtText = message.SentAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        AvatarImage = TryCreateImage(message.FromAvatarData);
        Initial = string.IsNullOrWhiteSpace(Header) ? "?" : Header.Trim()[0].ToString();
        TextVisibility = MessageType is "image" or "video" ? Visibility.Collapsed : Visibility.Visible;
        ImageVisibility = MessageType == "image" ? Visibility.Visible : Visibility.Collapsed;
        VideoVisibility = MessageType == "video" ? Visibility.Visible : Visibility.Collapsed;
        CallUrl = MessageType == "call" ? ExtractFirstUrl(Text) : string.Empty;
        CallVisibility = string.IsNullOrWhiteSpace(CallUrl) ? Visibility.Collapsed : Visibility.Visible;
        CallButtonText = FileName.Contains("video", StringComparison.OrdinalIgnoreCase) || Text.Contains("视频", StringComparison.OrdinalIgnoreCase)
            ? "加入视频通话"
            : "加入语音通话";
        AvatarVisibility = AvatarImage is null ? Visibility.Collapsed : Visibility.Visible;
        InitialVisibility = AvatarImage is null ? Visibility.Visible : Visibility.Collapsed;
        CopyText = MessageType switch
        {
            "image" => string.IsNullOrWhiteSpace(FileName) ? "[图片]" : "[图片] " + FileName,
            "video" => string.IsNullOrWhiteSpace(FileName) ? "[视频]" : "[视频] " + FileName,
            _ => Text
        };

        if (MessageType == "image" && !string.IsNullOrWhiteSpace(MediaData))
        {
            Image = TryCreateImage(MediaData);
        }

        if (MessageType == "video" && !string.IsNullOrWhiteSpace(MediaData))
        {
            VideoPath = TryCreateMediaFile(MediaData, message.FileName ?? string.Empty, "mp4");
        }
    }

    private ChatMessageView(string text, string messageType)
    {
        Id = "pending-" + Guid.NewGuid().ToString("N");
        FromUserName = string.Empty;
        IsMine = true;
        Header = "我";
        Text = text;
        CopyText = text;
        MessageType = messageType;
        MediaData = string.Empty;
        SentAtText = "刚刚 · 发送中";
        Initial = "我";
        FileName = string.Empty;
        TextVisibility = messageType is "image" or "video" ? Visibility.Collapsed : Visibility.Visible;
        ImageVisibility = messageType == "image" ? Visibility.Visible : Visibility.Collapsed;
        VideoVisibility = messageType == "video" ? Visibility.Visible : Visibility.Collapsed;
        CallVisibility = Visibility.Collapsed;
        CallUrl = string.Empty;
        CallButtonText = "加入通话";
        AvatarVisibility = Visibility.Collapsed;
        InitialVisibility = Visibility.Visible;
    }

    public string Id { get; }
    public string FromUserName { get; }
    public bool IsMine { get; }
    public string Header { get; }
    public string Text { get; }
    public string CopyText { get; }
    public string MessageType { get; }
    public string FileName { get; }
    public string MediaData { get; }
    public string Initial { get; }
    public Visibility TextVisibility { get; }
    public Visibility ImageVisibility { get; }
    public Visibility VideoVisibility { get; }
    public Visibility CallVisibility { get; }
    public Visibility AvatarVisibility { get; }
    public Visibility InitialVisibility { get; }
    public BitmapImage? Image { get; }
    public BitmapImage? AvatarImage { get; }
    public string VideoPath { get; } = string.Empty;
    public string CallUrl { get; }
    public string CallButtonText { get; }
    public bool HasDownloadableMedia => MessageType is "image" or "video" && !string.IsNullOrWhiteSpace(MediaData);
    public string SuggestedDownloadName => string.IsNullOrWhiteSpace(FileName)
        ? (MessageType == "video" ? "video.mp4" : "image.png")
        : FileName;

    public string SentAtText
    {
        get => _sentAtText;
        private set
        {
            if (_sentAtText == value)
            {
                return;
            }

            _sentAtText = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static ChatMessageView Pending(string text, string messageType)
    {
        return new ChatMessageView(text, messageType);
    }

    public void MarkFailed(string reason)
    {
        SentAtText = "未发送成功：" + reason;
    }

    public static BitmapImage? TryCreateImage(string? dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl))
        {
            return null;
        }

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            if (IsHttpUrl(dataUrl))
            {
                image.CacheOption = BitmapCacheOption.OnDemand;
                image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                image.UriSource = new Uri(dataUrl);
            }
            else
            {
                var bytes = DecodeDataUrl(dataUrl);
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new MemoryStream(bytes);
            }

            image.DecodePixelWidth = 240;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static string TryCreateMediaFile(string dataUrl, string fileName, string fallbackExtension)
    {
        try
        {
            if (IsHttpUrl(dataUrl))
            {
                return dataUrl;
            }

            var bytes = DecodeDataUrl(dataUrl);
            var folder = Path.Combine(Path.GetTempPath(), "DailyTaskStudioMedia");
            Directory.CreateDirectory(folder);
            var extension = Path.GetExtension(fileName);
            if (string.IsNullOrWhiteSpace(extension))
            {
                extension = "." + fallbackExtension.TrimStart('.');
            }

            var path = Path.Combine(folder, $"{Guid.NewGuid():N}{extension}");
            File.WriteAllBytes(path, bytes);
            return path;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static byte[] DecodeDataUrl(string dataUrl)
    {
        var commaIndex = dataUrl.IndexOf(',');
        var payload = commaIndex >= 0 ? dataUrl[(commaIndex + 1)..] : dataUrl;
        return Convert.FromBase64String(payload);
    }

    public async Task SaveMediaAsync(string path)
    {
        if (IsHttpUrl(MediaData))
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            await using var input = await client.GetStreamAsync(MediaData);
            await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 128, useAsync: true);
            await input.CopyToAsync(output);
            return;
        }

        var bytes = DecodeDataUrl(MediaData);
        await File.WriteAllBytesAsync(path, bytes);
    }

    private static bool IsHttpUrl(string value)
    {
        return value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractFirstUrl(string text)
    {
        foreach (var part in text.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var value = part.Trim().TrimEnd('.', '。', ',', '，', ';', '；');
            if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return string.Empty;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
