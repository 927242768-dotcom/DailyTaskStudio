using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace DailyTaskStudio;

public static class SyncClient
{
    public const string DefaultServerUrl = "https://laptop-m4o3b2hb.tail692923.ts.net";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static Task<AuthResponse> RegisterAsync(string serverUrl, string userName, string password)
    {
        return PostAsync<AuthRequest, AuthResponse>(serverUrl, "api/register", new AuthRequest(userName, password), token: null);
    }

    public static Task<AuthResponse> LoginAsync(string serverUrl, string userName, string password)
    {
        return PostAsync<AuthRequest, AuthResponse>(serverUrl, "api/login", new AuthRequest(userName, password), token: null);
    }

    public static Task<BasicResponse> ChangePasswordAsync(string serverUrl, string token, string oldPassword, string newPassword)
    {
        return PostAsync<ChangePasswordRequest, BasicResponse>(serverUrl, "api/change-password", new ChangePasswordRequest(oldPassword, newPassword), token);
    }

    public static async Task<UserProfileInfo> GetProfileAsync(string serverUrl, string token)
    {
        using var client = CreateClient(serverUrl, token);
        using var response = await client.GetAsync("api/profile");
        return await ReadResponseAsync<UserProfileInfo>(response);
    }

    public static Task<UserProfileInfo> UpdateProfileAsync(string serverUrl, string token, string nickname, string avatarData)
    {
        return PostAsync<UserProfileUpdateRequest, UserProfileInfo>(serverUrl, "api/profile", new UserProfileUpdateRequest(nickname, avatarData), token);
    }

    public static Task<SyncResponse> MergeAsync(string serverUrl, string token, AppState state)
    {
        return PostAsync<SyncRequest, SyncResponse>(serverUrl, "api/sync", new SyncRequest(state), token);
    }

    public static Task<SyncResponse> UploadAsync(string serverUrl, string token, AppState state)
    {
        return PostAsync<SyncRequest, SyncResponse>(serverUrl, "api/state", new SyncRequest(state), token);
    }

    public static async Task<SyncResponse> DownloadAsync(string serverUrl, string token)
    {
        using var client = CreateClient(serverUrl, token);
        using var response = await client.GetAsync("api/state");
        return await ReadResponseAsync<SyncResponse>(response);
    }

    public static async Task<List<UserSearchResult>> SearchUsersAsync(string serverUrl, string token, string query)
    {
        using var client = CreateClient(serverUrl, token);
        using var response = await client.GetAsync($"api/friends/search?query={Uri.EscapeDataString(query ?? string.Empty)}");
        return await ReadResponseAsync<List<UserSearchResult>>(response);
    }

    public static async Task<List<FriendInfo>> GetFriendsAsync(string serverUrl, string token)
    {
        using var client = CreateClient(serverUrl, token);
        using var response = await client.GetAsync("api/friends");
        return await ReadResponseAsync<List<FriendInfo>>(response);
    }

    public static Task<FriendInfo> AddFriendAsync(string serverUrl, string token, string userName)
    {
        return PostAsync<FriendRequest, FriendInfo>(serverUrl, "api/friends", new FriendRequest(userName), token);
    }

    public static async Task<List<FriendRequestInfo>> GetFriendRequestsAsync(string serverUrl, string token)
    {
        using var client = CreateClient(serverUrl, token);
        using var response = await client.GetAsync("api/friend-requests");
        return await ReadResponseAsync<List<FriendRequestInfo>>(response);
    }

    public static Task<BasicResponse> RespondFriendRequestAsync(string serverUrl, string token, string requestId, bool accept)
    {
        return PostAsync<FriendRequestDecision, BasicResponse>(serverUrl, "api/friend-requests/respond", new FriendRequestDecision(requestId, accept), token);
    }

    public static Task<FriendInfo> UpdateFriendProfileAsync(string serverUrl, string token, string friendUserName, string remark, bool? specialAttention)
    {
        return PostAsync<FriendProfileUpdateRequest, FriendInfo>(serverUrl, $"api/friends/{Uri.EscapeDataString(friendUserName)}/profile", new FriendProfileUpdateRequest(remark, specialAttention), token);
    }

    public static async Task<BasicResponse> DeleteFriendAsync(string serverUrl, string token, string friendUserName)
    {
        using var client = CreateClient(serverUrl, token);
        using var response = await client.DeleteAsync($"api/friends/{Uri.EscapeDataString(friendUserName)}");
        return await ReadResponseAsync<BasicResponse>(response);
    }

    public static async Task<List<ChatMessageDto>> GetMessagesAsync(string serverUrl, string token, string friendUserName)
    {
        using var client = CreateClient(serverUrl, token);
        using var response = await client.GetAsync($"api/messages/{Uri.EscapeDataString(friendUserName ?? string.Empty)}?limit=120");
        return await ReadResponseAsync<List<ChatMessageDto>>(response);
    }

    public static async Task<LastMessageInfo> GetLatestMessageAsync(string serverUrl, string token, string friendUserName)
    {
        using var client = CreateClient(serverUrl, token);
        using var response = await client.GetAsync($"api/messages/{Uri.EscapeDataString(friendUserName ?? string.Empty)}/latest");
        return await ReadResponseAsync<LastMessageInfo>(response);
    }

    public static Task<ChatMessageDto> SendMessageAsync(string serverUrl, string token, string friendUserName, string text, string messageType = "text", string imageData = "", string fileName = "")
    {
        return PostAsync<ChatSendRequest, ChatMessageDto>(serverUrl, "api/messages", new ChatSendRequest(friendUserName, text, messageType, imageData, fileName), token);
    }

    public static async Task<MediaUploadResponse> UploadMediaAsync(string serverUrl, string token, string path, string mediaType)
    {
        using var client = CreateClient(serverUrl, token, TimeSpan.FromMinutes(15));
        await using var stream = File.OpenRead(path);
        using var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue(GetContentType(path, mediaType));
        content.Headers.ContentLength = stream.Length;
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/media")
        {
            Content = content
        };
        request.Headers.TryAddWithoutValidation("X-Media-Type", mediaType);
        request.Headers.TryAddWithoutValidation("X-File-Name", Uri.EscapeDataString(Path.GetFileName(path)));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        return await ReadResponseAsync<MediaUploadResponse>(response);
    }

    public static Task<BasicResponse> ApplyMessageActionAsync(string serverUrl, string token, string friendUserName, string messageId, string action)
    {
        return PostAsync<ChatMessageActionRequest, BasicResponse>(serverUrl, $"api/messages/{Uri.EscapeDataString(friendUserName)}/actions", new ChatMessageActionRequest(messageId, action), token);
    }

    public static async Task<List<GroupInfo>> GetGroupsAsync(string serverUrl, string token)
    {
        using var client = CreateClient(serverUrl, token);
        using var response = await client.GetAsync("api/groups");
        return await ReadResponseAsync<List<GroupInfo>>(response);
    }

    public static Task<GroupInfo> CreateGroupAsync(string serverUrl, string token, string name, List<string> memberUserNames)
    {
        return PostAsync<GroupCreateRequest, GroupInfo>(serverUrl, "api/groups", new GroupCreateRequest(name, memberUserNames), token);
    }

    public static Task<GroupInfo> InviteGroupMembersAsync(string serverUrl, string token, string groupId, List<string> memberUserNames)
    {
        return PostAsync<GroupInviteRequest, GroupInfo>(serverUrl, $"api/groups/{Uri.EscapeDataString(groupId)}/members", new GroupInviteRequest(memberUserNames), token);
    }

    public static async Task<List<GroupInvitationInfo>> GetGroupInvitationsAsync(string serverUrl, string token)
    {
        using var client = CreateClient(serverUrl, token);
        using var response = await client.GetAsync("api/group-invitations");
        return await ReadResponseAsync<List<GroupInvitationInfo>>(response);
    }

    public static Task<GroupInfo> RespondGroupInvitationAsync(string serverUrl, string token, string invitationId, bool accept)
    {
        return PostAsync<GroupInvitationDecision, GroupInfo>(serverUrl, "api/group-invitations/respond", new GroupInvitationDecision(invitationId, accept), token);
    }

    public static async Task<List<ChatMessageDto>> GetGroupMessagesAsync(string serverUrl, string token, string groupId)
    {
        using var client = CreateClient(serverUrl, token);
        using var response = await client.GetAsync($"api/groups/{Uri.EscapeDataString(groupId)}/messages?limit=120");
        return await ReadResponseAsync<List<ChatMessageDto>>(response);
    }

    public static async Task<LastMessageInfo> GetLatestGroupMessageAsync(string serverUrl, string token, string groupId)
    {
        using var client = CreateClient(serverUrl, token);
        using var response = await client.GetAsync($"api/groups/{Uri.EscapeDataString(groupId)}/messages/latest");
        return await ReadResponseAsync<LastMessageInfo>(response);
    }

    public static Task<ChatMessageDto> SendGroupMessageAsync(string serverUrl, string token, string groupId, string text, string messageType = "text", string imageData = "", string fileName = "")
    {
        return PostAsync<GroupMessageRequest, ChatMessageDto>(serverUrl, $"api/groups/{Uri.EscapeDataString(groupId)}/messages", new GroupMessageRequest(text, messageType, imageData, fileName), token);
    }

    public static Task<BasicResponse> ApplyGroupMessageActionAsync(string serverUrl, string token, string groupId, string messageId, string action)
    {
        return PostAsync<ChatMessageActionRequest, BasicResponse>(serverUrl, $"api/groups/{Uri.EscapeDataString(groupId)}/messages/actions", new ChatMessageActionRequest(messageId, action), token);
    }

    public static async Task<UpdateInfo> CheckUpdateAsync(string serverUrl, string currentVersion)
    {
        using var client = CreateClient(serverUrl, token: null);
        using var response = await client.GetAsync($"api/update?currentVersion={Uri.EscapeDataString(currentVersion)}");
        return await ReadResponseAsync<UpdateInfo>(response);
    }

    public static async Task<string> DownloadUpdateInstallerAsync(UpdateInfo updateInfo, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(updateInfo.DownloadUrl))
        {
            throw new InvalidOperationException("服务器没有提供更新下载地址。");
        }

        progress?.Report(0);
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        using var response = await client.GetAsync(updateInfo.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var folder = Path.Combine(Path.GetTempPath(), "DailyTaskStudioUpdate");
        Directory.CreateDirectory(folder);
        var version = string.IsNullOrWhiteSpace(updateInfo.LatestVersion) ? DateTime.Now.ToString("yyyyMMddHHmmss") : updateInfo.LatestVersion;
        var safeVersion = string.Concat(version.Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_'));
        var path = Path.Combine(folder, $"DailyTaskStudio_Setup_{safeVersion}_{Guid.NewGuid():N}.exe");
        var tempPath = path + ".download";

        var totalBytes = response.Content.Headers.ContentLength;
        var buffer = new byte[1024 * 128];
        long downloaded = 0;
        var lastPercent = 0;

        await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 128, useAsync: true))
        {
            while (true)
            {
                var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                if (read <= 0)
                {
                    break;
                }

                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                downloaded += read;
                if (totalBytes is > 0)
                {
                    var percent = (int)Math.Clamp(downloaded * 100 / totalBytes.Value, 0, 100);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress?.Report(percent);
                    }
                }
            }

            await output.FlushAsync(cancellationToken);
        }

        File.Move(tempPath, path);
        progress?.Report(100);
        return path;
    }

    private static async Task<TResponse> PostAsync<TRequest, TResponse>(string serverUrl, string route, TRequest request, string? token)
    {
        using var client = CreateClient(serverUrl, token);
        using var response = await client.PostAsJsonAsync(route, request, JsonOptions);
        return await ReadResponseAsync<TResponse>(response);
    }

    private static HttpClient CreateClient(string serverUrl, string? token, TimeSpan? timeout = null)
    {
        var normalizedUrl = NormalizeServerUrl(serverUrl);
        var client = new HttpClient
        {
            BaseAddress = new Uri(normalizedUrl + "/"),
            Timeout = timeout ?? TimeSpan.FromSeconds(90)
        };

        if (!string.IsNullOrWhiteSpace(token))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    private static string GetContentType(string path, string mediaType)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            _ => mediaType == "video" ? "application/octet-stream" : "image/png"
        };
    }

    private static async Task<T> ReadResponseAsync<T>(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            var result = await response.Content.ReadFromJsonAsync<T>(JsonOptions);
            if (result is not null)
            {
                return result;
            }

            throw new InvalidOperationException("服务器返回了空数据。");
        }

        var body = await response.Content.ReadAsStringAsync();
        var message = TryReadErrorMessage(body);
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            message = "登录已失效，请重新登录。";
        }

        throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
            ? $"服务器请求失败：{(int)response.StatusCode}"
            : message);
    }

    private static string TryReadErrorMessage(string body)
    {
        try
        {
            return JsonSerializer.Deserialize<ApiError>(body, JsonOptions)?.Message ?? string.Empty;
        }
        catch
        {
            return body;
        }
    }

    public static string NormalizeServerUrl(string serverUrl)
    {
        var url = (serverUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            return DefaultServerUrl;
        }

        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "http://" + url;
        }

        url = url.TrimEnd('/');
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("::1", StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith(".ngrok-free.dev", StringComparison.OrdinalIgnoreCase)))
        {
            return DefaultServerUrl;
        }

        return url;
    }
}

public sealed record AuthRequest(string UserName, string Password);
public sealed record AuthResponse(string UserName, string Token);
public sealed record ChangePasswordRequest(string OldPassword, string NewPassword);
public sealed record UserProfileUpdateRequest(string Nickname, string AvatarData);
public sealed record UserProfileInfo(string UserName, string Nickname, string AvatarData);
public sealed record SyncRequest(AppState State);
public sealed record SyncResponse(AppState State, DateTimeOffset SyncedAt);
public sealed record FriendRequest(string UserName);
public sealed record FriendRequestDecision(string RequestId, bool Accept);
public sealed record FriendProfileUpdateRequest(string Remark, bool? SpecialAttention);
public sealed record UserSearchResult(string UserName, bool IsFriend, bool HasPendingRequest = false, string Nickname = "", string AvatarData = "");
public sealed record FriendInfo(string UserName, string Remark = "", bool SpecialAttention = false, string Nickname = "", string AvatarData = "");
public sealed record FriendRequestInfo(string Id, string FromUserName, DateTimeOffset CreatedAt);
public sealed record ChatSendRequest(string FriendUserName, string Text, string MessageType, string ImageData, string FileName);
public sealed record ChatMessageActionRequest(string MessageId, string Action);
public sealed record ChatMessageDto(string Id, string FromUserName, string ToUserName, string Text, DateTimeOffset SentAt, string MessageType, string ImageData, string FileName, string FromDisplayName = "", string FromAvatarData = "", bool IsRevoked = false);
public sealed record LastMessageInfo(bool HasMessage, string Id = "", string FromUserName = "", DateTimeOffset? SentAt = null);
public sealed record MediaUploadResponse(string Id, string Url, string FileName, string MediaType);
public sealed record GroupCreateRequest(string Name, List<string> MemberUserNames);
public sealed record GroupInviteRequest(List<string> MemberUserNames);
public sealed record GroupInvitationDecision(string InvitationId, bool Accept);
public sealed record GroupMessageRequest(string Text, string MessageType, string ImageData, string FileName);
public sealed record GroupInfo(string Id, string Name, List<string> Members);
public sealed record GroupInvitationInfo(string Id, string GroupId, string GroupName, string FromUserName, DateTimeOffset CreatedAt);
public sealed record UpdateInfo(bool HasUpdate, string LatestVersion, string Notes, string DownloadUrl, DateTimeOffset PublishedAt);
public sealed record BasicResponse(bool Ok);
public sealed record ApiError(string Message);
