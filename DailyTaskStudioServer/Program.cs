using DailyTaskStudio;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var listenUrl = Environment.GetEnvironmentVariable("DAILY_TASK_STUDIO_URL") ?? "http://0.0.0.0:5088";
builder.WebHost.UseUrls(listenUrl);
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 80 * 1024 * 1024;
});

var app = builder.Build();
app.UseWebSockets();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/mobile", () => Results.Redirect("/mobile/index.html"));

app.MapGet("/", () => Results.Ok(new { ok = true, name = "每日任务助手同步服务器" }));
app.MapGet("/health", () => Results.Ok(new { ok = true, time = DateTimeOffset.UtcNow }));

app.MapGet("/api/update", (HttpContext context, string? currentVersion, string? platform) =>
{
    return Results.Ok(UpdateStore.GetUpdateInfo(context.Request, currentVersion, platform));
});

app.MapGet("/downloads/DailyTaskStudio_Setup.exe", () =>
{
    var installerPath = UpdateStore.InstallerPath;
    if (!File.Exists(installerPath))
    {
        return Results.NotFound(new ApiError("服务器上还没有可下载的安装包。"));
    }

    return Results.File(installerPath, "application/octet-stream", "DailyTaskStudio_Setup.exe");
});

app.MapGet("/downloads/DailyTaskStudio-Android.apk", () =>
{
    var apkPath = UpdateStore.AndroidApkPath;
    if (!File.Exists(apkPath))
    {
        return Results.NotFound(new ApiError("服务器上还没有可下载的 Android APK。"));
    }

    return Results.File(apkPath, "application/vnd.android.package-archive", "DailyTaskStudio-Android.apk");
});

app.MapPost("/api/media", async (HttpContext context) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        var saved = await AccountStore.SaveMediaAsync(user, context.Request);
        var url = $"{UpdateStore.GetRequestBaseUrl(context.Request)}/media/{Uri.EscapeDataString(saved.Id)}";
        return Results.Ok(saved with { Url = url });
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapGet("/media/{id}", (string id) =>
{
    if (!AccountStore.TryGetMediaPath(id, out var path, out var contentType))
    {
        return Results.NotFound(new ApiError("没有找到这个媒体文件。"));
    }

    return Results.File(path, contentType);
});

app.MapPost("/api/register", (AuthRequest request) =>
{
    try
    {
        var auth = AccountStore.Register(request);
        return Results.Ok(auth);
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapPost("/api/login", (AuthRequest request) =>
{
    try
    {
        var auth = AccountStore.Login(request);
        return Results.Ok(auth);
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapPost("/api/change-password", (HttpContext context, ChangePasswordRequest request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        AccountStore.ChangePassword(user, request);
        return Results.Ok(new { ok = true });
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapGet("/api/profile", (HttpContext context) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    return Results.Ok(AccountStore.GetProfile(user));
});

app.MapPost("/api/profile", (HttpContext context, UserProfileUpdateRequest request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.UpdateProfile(user, request));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapGet("/api/state", (HttpContext context) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    var state = AccountStore.LoadState(user);
    return Results.Ok(new SyncResponse(state, DateTimeOffset.UtcNow));
});

app.MapPost("/api/state", (HttpContext context, SyncRequest request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    var state = request.State ?? new AppState();
    AccountStore.Normalize(state);
    AccountStore.SaveState(user, state);
    return Results.Ok(new SyncResponse(state, DateTimeOffset.UtcNow));
});

app.MapPost("/api/sync", (HttpContext context, SyncRequest request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    var localState = request.State ?? new AppState();
    AccountStore.Normalize(localState);
    var cloudState = AccountStore.LoadState(user);
    var merged = AccountStore.MergeStates(cloudState, localState);
    AccountStore.SaveState(user, merged);
    return Results.Ok(new SyncResponse(merged, DateTimeOffset.UtcNow));
});

app.MapGet("/api/friends/search", (HttpContext context, string query) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.SearchUsers(user, query));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapGet("/api/friends", (HttpContext context) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    return Results.Ok(AccountStore.GetFriends(user));
});

app.MapGet("/api/friend-requests", (HttpContext context) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    return Results.Ok(AccountStore.GetIncomingFriendRequests(user));
});

app.MapPost("/api/friends", (HttpContext context, FriendRequest request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.SendFriendRequest(user, request));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapPost("/api/friend-requests/respond", (HttpContext context, FriendRequestDecision request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.RespondFriendRequest(user, request));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapPost("/api/friends/{friendUserName}/profile", (HttpContext context, string friendUserName, FriendProfileUpdateRequest request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.UpdateFriendProfile(user, friendUserName, request));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapDelete("/api/friends/{friendUserName}", (HttpContext context, string friendUserName) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        AccountStore.DeleteFriend(user, friendUserName);
        return Results.Ok(new { ok = true });
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapGet("/api/messages/{friendUserName}", (HttpContext context, string friendUserName, int? limit) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.GetMessages(user, friendUserName, limit));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapGet("/api/messages/{friendUserName}/latest", (HttpContext context, string friendUserName) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.GetLatestMessage(user, friendUserName));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapPost("/api/messages", (HttpContext context, ChatSendRequest request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.SendMessage(user, request));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapPost("/api/messages/{friendUserName}/actions", (HttpContext context, string friendUserName, ChatMessageActionRequest request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.ApplyMessageAction(user, friendUserName, request));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapGet("/api/groups", (HttpContext context) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    return Results.Ok(AccountStore.GetGroups(user));
});

app.MapPost("/api/groups", (HttpContext context, GroupCreateRequest request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.CreateGroup(user, request));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapPost("/api/groups/{groupId}/members", (HttpContext context, string groupId, GroupInviteRequest request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.InviteGroupMembers(user, groupId, request));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapGet("/api/group-invitations", (HttpContext context) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    return Results.Ok(AccountStore.GetIncomingGroupInvitations(user));
});

app.MapPost("/api/group-invitations/respond", (HttpContext context, GroupInvitationDecision request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.RespondGroupInvitation(user, request));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapGet("/api/groups/{groupId}/messages", (HttpContext context, string groupId, int? limit) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.GetGroupMessages(user, groupId, limit));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapGet("/api/groups/{groupId}/messages/latest", (HttpContext context, string groupId) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.GetLatestGroupMessage(user, groupId));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapPost("/api/groups/{groupId}/messages", (HttpContext context, string groupId, GroupMessageRequest request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.SendGroupMessage(user, groupId, request));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapPost("/api/groups/{groupId}/messages/actions", (HttpContext context, string groupId, ChatMessageActionRequest request) =>
{
    if (!AccountStore.TryAuthenticate(context, out var user, out var error))
    {
        return Results.Unauthorized();
    }

    try
    {
        return Results.Ok(AccountStore.ApplyGroupMessageAction(user, groupId, request));
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new ApiError(ex.Message));
    }
});

app.MapGet("/call/{roomId}", (string roomId, string? mode) =>
{
    return Results.Content(CallPageStore.Build(roomId, mode), "text/html; charset=utf-8");
});

app.Map("/ws/call/{roomId}", async context =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    var roomId = context.Request.RouteValues["roomId"]?.ToString() ?? "default";
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    await CallSocketHub.JoinAsync(roomId, socket, context.RequestAborted);
});

app.Run();

internal sealed record AuthRequest(string UserName, string Password);
internal sealed record AuthResponse(string UserName, string Token);
internal sealed record ChangePasswordRequest(string OldPassword, string NewPassword);
internal sealed record UserProfileUpdateRequest(string Nickname, string AvatarData);
internal sealed record UserProfileInfo(string UserName, string Nickname, string AvatarData);
internal sealed record SyncRequest(AppState? State);
internal sealed record SyncResponse(AppState State, DateTimeOffset SyncedAt);
internal sealed record FriendRequest(string UserName);
internal sealed record FriendRequestDecision(string RequestId, bool Accept);
internal sealed record FriendProfileUpdateRequest(string Remark, bool? SpecialAttention);
internal sealed record UserSearchResult(string UserName, bool IsFriend, bool HasPendingRequest, string Nickname, string AvatarData);
internal sealed record FriendInfo(string UserName, string Remark, bool SpecialAttention, string Nickname, string AvatarData);
internal sealed record FriendRequestInfo(string Id, string FromUserName, DateTimeOffset CreatedAt);
internal sealed record ChatSendRequest(string FriendUserName, string Text, string MessageType, string ImageData, string FileName);
internal sealed record ChatMessageActionRequest(string MessageId, string Action);
internal sealed record ChatMessageResponse(string Id, string FromUserName, string ToUserName, string Text, DateTimeOffset SentAt, string MessageType, string ImageData, string FileName, string FromDisplayName, string FromAvatarData, bool IsRevoked);
internal sealed record LastMessageInfo(bool HasMessage, string Id = "", string FromUserName = "", DateTimeOffset? SentAt = null);
internal sealed record GroupCreateRequest(string Name, List<string> MemberUserNames);
internal sealed record GroupInviteRequest(List<string> MemberUserNames);
internal sealed record GroupInvitationDecision(string InvitationId, bool Accept);
internal sealed record GroupMessageRequest(string Text, string MessageType, string ImageData, string FileName);
internal sealed record GroupInfo(string Id, string Name, List<string> Members);
internal sealed record GroupInvitationInfo(string Id, string GroupId, string GroupName, string FromUserName, DateTimeOffset CreatedAt);
internal sealed record UpdateInfo(bool HasUpdate, string LatestVersion, string Notes, string DownloadUrl, DateTimeOffset PublishedAt);
internal sealed record MediaUploadResponse(string Id, string Url, string FileName, string MediaType);
internal sealed record BasicResponse(bool Ok);
internal sealed record ApiError(string Message);

internal sealed class ServerData
{
    public List<ServerUser> Users { get; set; } = new();
    public List<ServerGroup> Groups { get; set; } = new();
    public List<ServerFriendRequest> FriendRequests { get; set; } = new();
    public List<ServerGroupInvitation> GroupInvitations { get; set; } = new();
}

internal sealed class ServerUser
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string UserName { get; set; } = string.Empty;
    public string PasswordSalt { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public List<string> TokenHashes { get; set; } = new();
    public List<string> FriendIds { get; set; } = new();
    public List<ServerFriendProfile> FriendProfiles { get; set; } = new();
    public string Nickname { get; set; } = string.Empty;
    public string AvatarData { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastLoginAt { get; set; } = DateTimeOffset.UtcNow;
}

internal sealed class ServerFriendProfile
{
    public string FriendId { get; set; } = string.Empty;
    public string Remark { get; set; } = string.Empty;
    public bool SpecialAttention { get; set; }
}

internal sealed class ServerFriendRequest
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FromUserId { get; set; } = string.Empty;
    public string ToUserId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

internal sealed class ChatThread
{
    public List<ChatMessageItem> Messages { get; set; } = new();
}

internal sealed class ChatMessageItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FromUserId { get; set; } = string.Empty;
    public string ToUserId { get; set; } = string.Empty;
    public string FromUserName { get; set; } = string.Empty;
    public string ToUserName { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string MessageType { get; set; } = "text";
    public string ImageData { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public bool IsRevoked { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset SentAt { get; set; } = DateTimeOffset.UtcNow;
}

internal sealed class ServerGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "群聊";
    public List<string> MemberIds { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

internal sealed class ServerGroupInvitation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string GroupId { get; set; } = string.Empty;
    public string FromUserId { get; set; } = string.Empty;
    public string ToUserId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

internal static class UpdateStore
{
    private const string LatestClientVersion = "1.1.27";
    private const string UpdateNotes = "修复任务点击“完成”后几秒又回到未完成的问题：同步时不再因服务器反序列化刷新任务更新时间，完成状态会稳定保留并同步到手机和电脑。";
    private static readonly DateTimeOffset PublishedAt = new(2026, 5, 19, 0, 0, 0, TimeSpan.Zero);

    public static string InstallerPath => Path.Combine(AppContext.BaseDirectory, "updates", "DailyTaskStudio_Setup.exe");
    public static string AndroidApkPath => Path.Combine(AppContext.BaseDirectory, "updates", "DailyTaskStudio-Android.apk");

    public static UpdateInfo GetUpdateInfo(HttpRequest request, string? currentVersion, string? platform)
    {
        var isAndroid = string.Equals(platform, "android", StringComparison.OrdinalIgnoreCase);
        var packagePath = isAndroid ? AndroidApkPath : InstallerPath;
        var hasPackage = File.Exists(packagePath);
        var hasUpdate = hasPackage && IsNewer(LatestClientVersion, currentVersion);
        var fileName = isAndroid ? "DailyTaskStudio-Android.apk" : "DailyTaskStudio_Setup.exe";
        var downloadUrl = $"{GetRequestBaseUrl(request)}/downloads/{fileName}";
        return new UpdateInfo(hasUpdate, LatestClientVersion, UpdateNotes, downloadUrl, PublishedAt);
    }

    public static string GetRequestBaseUrl(HttpRequest request)
    {
        var scheme = request.Headers["X-Forwarded-Proto"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(scheme))
        {
            scheme = request.Host.Host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase)
                ? "https"
                : request.Scheme;
        }

        return $"{scheme}://{request.Host}";
    }

    private static bool IsNewer(string latestVersion, string? currentVersion)
    {
        if (!Version.TryParse(latestVersion, out var latest))
        {
            return false;
        }

        if (!Version.TryParse(currentVersion, out var current))
        {
            return true;
        }

        return latest > current;
    }
}

internal static class CallPageStore
{
    public static string Build(string roomId, string? mode)
    {
        var roomJson = JsonSerializer.Serialize(string.IsNullOrWhiteSpace(roomId) ? "default" : roomId.Trim());
        var modeJson = JsonSerializer.Serialize(string.Equals(mode, "video", StringComparison.OrdinalIgnoreCase) ? "video" : "audio");
        return """
<!doctype html>
<html lang="zh-CN">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <title>每日任务助手通话</title>
  <style>
    :root { color-scheme: light; font-family: "Microsoft YaHei UI", system-ui, sans-serif; }
    body { margin: 0; background: #f4f7f6; color: #21312f; }
    main { max-width: 960px; margin: 0 auto; padding: 24px; }
    header { display: flex; align-items: center; justify-content: space-between; gap: 16px; margin-bottom: 18px; }
    h1 { margin: 0; font-size: 28px; }
    .status { color: #5d706b; font-weight: 600; }
    .stage { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; }
    video { width: 100%; min-height: 260px; background: #162522; border-radius: 8px; object-fit: cover; }
    .tile { background: white; border: 1px solid #dbe8e4; border-radius: 8px; padding: 12px; box-shadow: 0 8px 24px rgba(44,64,60,.08); }
    .label { margin-bottom: 8px; color: #5d706b; font-weight: 700; }
    .controls { display: flex; flex-wrap: wrap; gap: 10px; margin-top: 16px; }
    button { border: 0; border-radius: 8px; padding: 11px 16px; font-weight: 700; cursor: pointer; background: #e8f1ee; color: #253b37; }
    button.primary { background: #2f8a7c; color: white; }
    button.danger { background: #c76657; color: white; }
    .hint { margin-top: 14px; line-height: 1.7; color: #5d706b; }
    @media (max-width: 720px) { .stage { grid-template-columns: 1fr; } video { min-height: 200px; } }
  </style>
</head>
<body>
<main>
  <header>
    <div>
      <h1 id="title">每日任务助手通话</h1>
      <div class="status" id="status">正在准备摄像头和麦克风...</div>
    </div>
    <button class="danger" id="hangup">挂断</button>
  </header>
  <section class="stage">
    <div class="tile">
      <div class="label">我</div>
      <video id="localVideo" autoplay playsinline muted></video>
    </div>
    <div class="tile">
      <div class="label">对方</div>
      <video id="remoteVideo" autoplay playsinline></video>
    </div>
  </section>
  <div class="controls">
    <button id="muteAudio">静音</button>
    <button id="toggleVideo">关闭摄像头</button>
    <button class="primary" id="copyLink">复制邀请链接</button>
  </div>
  <div class="hint">首次使用时，请允许浏览器访问麦克风和摄像头。语音通话不会打开摄像头；视频通话可以随时关闭摄像头。</div>
</main>
<script>
const room = %%ROOM%%;
const mode = %%MODE%%;
const params = new URLSearchParams(location.search);
const isCaller = params.get("caller") === "1";
const statusEl = document.getElementById("status");
const titleEl = document.getElementById("title");
const localVideo = document.getElementById("localVideo");
const remoteVideo = document.getElementById("remoteVideo");
const muteAudio = document.getElementById("muteAudio");
const toggleVideo = document.getElementById("toggleVideo");
const hangup = document.getElementById("hangup");
const copyLink = document.getElementById("copyLink");
let localStream;
let peer;
let socket;
let audioMuted = false;
let videoOff = false;
titleEl.textContent = mode === "video" ? "视频通话" : "语音通话";
toggleVideo.style.display = mode === "video" ? "inline-block" : "none";

function setStatus(text) { statusEl.textContent = text; }
function send(data) {
  if (socket && socket.readyState === WebSocket.OPEN) {
    socket.send(JSON.stringify(data));
  }
}
async function createPeer() {
  peer = new RTCPeerConnection({ iceServers: [{ urls: "stun:stun.l.google.com:19302" }] });
  peer.onicecandidate = event => {
    if (event.candidate) send({ type: "ice", candidate: event.candidate });
  };
  peer.ontrack = event => {
    remoteVideo.srcObject = event.streams[0];
    setStatus("通话已连接");
  };
  peer.onconnectionstatechange = () => {
    if (peer.connectionState === "connected") setStatus("通话已连接");
    if (["failed", "disconnected"].includes(peer.connectionState)) setStatus("连接中断，可重新打开邀请链接再试。");
  };
  localStream.getTracks().forEach(track => peer.addTrack(track, localStream));
}
async function makeOffer() {
  if (!peer) await createPeer();
  const offer = await peer.createOffer();
  await peer.setLocalDescription(offer);
  send({ type: "offer", sdp: offer.sdp });
  setStatus("已发起通话，等待对方加入...");
}
async function start() {
  try {
    localStream = await navigator.mediaDevices.getUserMedia({ audio: true, video: mode === "video" });
    localVideo.srcObject = localStream;
    await createPeer();
    const protocol = location.protocol === "https:" ? "wss" : "ws";
    socket = new WebSocket(`${protocol}://${location.host}/ws/call/${encodeURIComponent(room)}`);
    socket.onopen = () => setStatus("通话房间已打开，等待对方加入...");
    socket.onmessage = async event => {
      const data = JSON.parse(event.data);
      if (data.type === "peer-joined" && isCaller) {
        await makeOffer();
      } else if (data.type === "offer") {
        await peer.setRemoteDescription({ type: "offer", sdp: data.sdp });
        const answer = await peer.createAnswer();
        await peer.setLocalDescription(answer);
        send({ type: "answer", sdp: answer.sdp });
        setStatus("正在连接...");
      } else if (data.type === "answer") {
        await peer.setRemoteDescription({ type: "answer", sdp: data.sdp });
        setStatus("正在连接...");
      } else if (data.type === "ice" && data.candidate) {
        await peer.addIceCandidate(data.candidate);
      } else if (data.type === "peer-left") {
        setStatus("对方已离开通话。");
      }
    };
    socket.onclose = () => setStatus("通话信令已断开。");
  } catch (error) {
    setStatus("无法启动通话：" + error.message);
  }
}
muteAudio.onclick = () => {
  audioMuted = !audioMuted;
  localStream?.getAudioTracks().forEach(track => track.enabled = !audioMuted);
  muteAudio.textContent = audioMuted ? "取消静音" : "静音";
};
toggleVideo.onclick = () => {
  videoOff = !videoOff;
  localStream?.getVideoTracks().forEach(track => track.enabled = !videoOff);
  toggleVideo.textContent = videoOff ? "打开摄像头" : "关闭摄像头";
};
hangup.onclick = () => {
  socket?.close();
  peer?.close();
  localStream?.getTracks().forEach(track => track.stop());
  setStatus("已挂断。");
};
copyLink.onclick = async () => {
  const link = `${location.origin}/call/${encodeURIComponent(room)}?mode=${mode}&caller=0`;
  await navigator.clipboard.writeText(link);
  setStatus("邀请链接已复制。");
};
start();
</script>
</body>
</html>
""".Replace("%%ROOM%%", roomJson).Replace("%%MODE%%", modeJson);
    }
}

internal sealed class CallPeer
{
    public WebSocket Socket { get; }
    public SemaphoreSlim SendLock { get; } = new(1, 1);

    public CallPeer(WebSocket socket)
    {
        Socket = socket;
    }
}

internal static class CallSocketHub
{
    private static readonly ConcurrentDictionary<string, List<CallPeer>> Rooms = new(StringComparer.OrdinalIgnoreCase);

    public static async Task JoinAsync(string roomId, WebSocket socket, CancellationToken cancellationToken)
    {
        var peer = new CallPeer(socket);
        var peers = Rooms.GetOrAdd(roomId, _ => new List<CallPeer>());
        lock (peers)
        {
            peers.RemoveAll(item => item.Socket.State != WebSocketState.Open);
            peers.Add(peer);
        }

        await BroadcastAsync(roomId, peer, """{"type":"peer-joined"}""", cancellationToken);
        var buffer = new byte[64 * 1024];
        var builder = new StringBuilder();
        try
        {
            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer, cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    continue;
                }

                builder.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                if (!result.EndOfMessage)
                {
                    continue;
                }

                var message = builder.ToString();
                builder.Clear();
                await BroadcastAsync(roomId, peer, message, cancellationToken);
            }
        }
        catch
        {
            // 通话信令断开时只清理房间，不影响同步服务器其它功能。
        }
        finally
        {
            RemovePeer(roomId, peer);
            await BroadcastAsync(roomId, peer, """{"type":"peer-left"}""", CancellationToken.None);
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "closed", CancellationToken.None);
                }
                catch
                {
                    // 已断开的连接无需再处理。
                }
            }
        }
    }

    private static async Task BroadcastAsync(string roomId, CallPeer sender, string message, CancellationToken cancellationToken)
    {
        if (!Rooms.TryGetValue(roomId, out var peers))
        {
            return;
        }

        CallPeer[] snapshot;
        lock (peers)
        {
            peers.RemoveAll(item => item.Socket.State != WebSocketState.Open);
            snapshot = peers.Where(item => !ReferenceEquals(item, sender)).ToArray();
        }

        var bytes = Encoding.UTF8.GetBytes(message);
        foreach (var peer in snapshot)
        {
            if (peer.Socket.State != WebSocketState.Open)
            {
                continue;
            }

            await peer.SendLock.WaitAsync(cancellationToken);
            try
            {
                await peer.Socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
            }
            catch
            {
                RemovePeer(roomId, peer);
            }
            finally
            {
                peer.SendLock.Release();
            }
        }
    }

    private static void RemovePeer(string roomId, CallPeer peer)
    {
        if (!Rooms.TryGetValue(roomId, out var peers))
        {
            return;
        }

        lock (peers)
        {
            peers.Remove(peer);
            if (peers.Count == 0)
            {
                Rooms.TryRemove(roomId, out _);
            }
        }
    }
}

internal static class AccountStore
{
    private const int PasswordHashIterations = 180_000;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static string DataFolder => Path.Combine(AppContext.BaseDirectory, "server-data");
    private static string UsersFile => Path.Combine(DataFolder, "users.json");
    private static string MediaFolder => Path.Combine(DataFolder, "media");

    public static async Task<MediaUploadResponse> SaveMediaAsync(ServerUser authenticatedUser, HttpRequest request)
    {
        _ = authenticatedUser;
        var mediaType = (request.Headers["X-Media-Type"].FirstOrDefault() ?? string.Empty).Trim().ToLowerInvariant();
        if (mediaType is not ("image" or "video"))
        {
            throw new InvalidOperationException("不支持的媒体类型。");
        }

        var maxBytes = mediaType == "video" ? 80 * 1024 * 1024 : 12 * 1024 * 1024;
        if (request.ContentLength is null or <= 0)
        {
            throw new InvalidOperationException("媒体文件为空。");
        }

        if (request.ContentLength > maxBytes)
        {
            throw new InvalidOperationException(mediaType == "video"
                ? "单个视频不能超过 80MB。"
                : "单张图片不能超过 12MB。");
        }

        var rawName = request.Headers["X-File-Name"].FirstOrDefault() ?? string.Empty;
        var fileName = NormalizeMediaFileName(Uri.UnescapeDataString(rawName));
        var extension = NormalizeMediaExtension(fileName, mediaType);
        var id = Guid.NewGuid().ToString("N") + extension;
        Directory.CreateDirectory(MediaFolder);
        var path = Path.Combine(MediaFolder, id);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1024 * 256, useAsync: true);
        await request.Body.CopyToAsync(output);
        return new MediaUploadResponse(id, string.Empty, fileName, mediaType);
    }

    public static bool TryGetMediaPath(string id, out string path, out string contentType)
    {
        var safeId = Path.GetFileName(id ?? string.Empty);
        path = Path.Combine(MediaFolder, safeId);
        contentType = GetMediaContentType(path);
        return !string.IsNullOrWhiteSpace(safeId)
            && safeId.All(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_')
            && File.Exists(path);
    }

    public static AuthResponse Register(AuthRequest request)
    {
        var userName = NormalizeUserName(request.UserName);
        ValidatePassword(request.Password);

        lock (Gate)
        {
            var data = LoadServerData();
            if (data.Users.Any(user => string.Equals(user.UserName, userName, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("账号已存在。");
            }

            var salt = RandomNumberGenerator.GetBytes(16);
            var user = new ServerUser
            {
                UserName = userName,
                PasswordSalt = Convert.ToBase64String(salt),
                PasswordHash = Convert.ToBase64String(HashPassword(request.Password, salt))
            };

            var token = CreateToken();
            AddToken(user, token);
            user.LastLoginAt = DateTimeOffset.UtcNow;
            data.Users.Add(user);
            SaveServerData(data);
            SaveState(user, new AppState());
            return new AuthResponse(user.UserName, token);
        }
    }

    public static AuthResponse Login(AuthRequest request)
    {
        var userName = NormalizeUserName(request.UserName);

        lock (Gate)
        {
            var data = LoadServerData();
            var user = data.Users.FirstOrDefault(item => string.Equals(item.UserName, userName, StringComparison.OrdinalIgnoreCase));
            if (user is null || !VerifyPassword(request.Password, user))
            {
                throw new InvalidOperationException("账号或密码不正确。");
            }

            var token = CreateToken();
            AddToken(user, token);
            user.LastLoginAt = DateTimeOffset.UtcNow;
            SaveServerData(data);
            return new AuthResponse(user.UserName, token);
        }
    }

    public static void ChangePassword(ServerUser authenticatedUser, ChangePasswordRequest request)
    {
        ValidatePassword(request.NewPassword);

        lock (Gate)
        {
            var data = LoadServerData();
            var user = data.Users.FirstOrDefault(item => item.Id == authenticatedUser.Id);
            if (user is null || !VerifyPassword(request.OldPassword, user))
            {
                throw new InvalidOperationException("原密码不正确。");
            }

            var salt = RandomNumberGenerator.GetBytes(16);
            user.PasswordSalt = Convert.ToBase64String(salt);
            user.PasswordHash = Convert.ToBase64String(HashPassword(request.NewPassword, salt));
            SaveServerData(data);
        }
    }

    public static UserProfileInfo GetProfile(ServerUser authenticatedUser)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            return ToProfileInfo(current);
        }
    }

    public static UserProfileInfo UpdateProfile(ServerUser authenticatedUser, UserProfileUpdateRequest request)
    {
        var nickname = (request.Nickname ?? string.Empty).Trim();
        if (nickname.Length > 30)
        {
            throw new InvalidOperationException("昵称不能超过 30 个字符。");
        }

        var avatarData = (request.AvatarData ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(avatarData) && !avatarData.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("头像必须是图片。");
        }

        if (avatarData.Length > 2_800_000)
        {
            throw new InvalidOperationException("头像图片太大，请选择 2MB 以内的图片。");
        }

        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            current.Nickname = nickname;
            current.AvatarData = avatarData;
            SaveServerData(data);
            return ToProfileInfo(current);
        }
    }

    public static List<UserSearchResult> SearchUsers(ServerUser authenticatedUser, string query)
    {
        var keyword = (query ?? string.Empty).Trim();
        if (keyword.Length < 1)
        {
            throw new InvalidOperationException("请输入要搜索的账号。");
        }

        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            var friendIds = current.FriendIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pendingUserIds = data.FriendRequests
                .Where(request => request.FromUserId == current.Id || request.ToUserId == current.Id)
                .Select(request => request.FromUserId == current.Id ? request.ToUserId : request.FromUserId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return data.Users
                .Where(user => user.Id != current.Id)
                .Where(user => user.UserName.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                .OrderBy(user => user.UserName)
                .Take(20)
                .Select(user => new UserSearchResult(user.UserName, friendIds.Contains(user.Id), pendingUserIds.Contains(user.Id), string.IsNullOrWhiteSpace(user.Nickname) ? user.UserName : user.Nickname, user.AvatarData ?? string.Empty))
                .ToList();
        }
    }

    public static List<FriendInfo> GetFriends(ServerUser authenticatedUser)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            var friendIds = current.FriendIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return data.Users
                .Where(user => friendIds.Contains(user.Id))
                .Select(user => ToFriendInfo(current, user))
                .OrderByDescending(friend => friend.SpecialAttention)
                .ThenBy(friend => string.IsNullOrWhiteSpace(friend.Remark) ? friend.UserName : friend.Remark)
                .ToList();
        }
    }

    public static FriendInfo SendFriendRequest(ServerUser authenticatedUser, FriendRequest request)
    {
        var targetUserName = NormalizeUserName(request.UserName);

        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            var target = data.Users.FirstOrDefault(user => string.Equals(user.UserName, targetUserName, StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                throw new InvalidOperationException("没有找到这个账号。");
            }

            if (target.Id == current.Id)
            {
                throw new InvalidOperationException("不能添加自己为好友。");
            }

            current.FriendIds ??= new List<string>();
            target.FriendIds ??= new List<string>();
            if (current.FriendIds.Contains(target.Id, StringComparer.OrdinalIgnoreCase))
            {
                return ToFriendInfo(current, target);
            }

            var reverseRequest = data.FriendRequests.FirstOrDefault(item =>
                string.Equals(item.FromUserId, target.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.ToUserId, current.Id, StringComparison.OrdinalIgnoreCase));
            if (reverseRequest is not null)
            {
                AddFriendPair(current, target);
                data.FriendRequests.Remove(reverseRequest);
                SaveServerData(data);
                return ToFriendInfo(current, target);
            }

            var exists = data.FriendRequests.Any(item =>
                string.Equals(item.FromUserId, current.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.ToUserId, target.Id, StringComparison.OrdinalIgnoreCase));
            if (!exists)
            {
                data.FriendRequests.Add(new ServerFriendRequest
                {
                    FromUserId = current.Id,
                    ToUserId = target.Id
                });
            }

            SaveServerData(data);
            return ToFriendInfo(current, target);
        }
    }

    public static List<FriendRequestInfo> GetIncomingFriendRequests(ServerUser authenticatedUser)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            return data.FriendRequests
                .Where(request => string.Equals(request.ToUserId, current.Id, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(request => request.CreatedAt)
                .Select(request =>
                {
                    var from = data.Users.FirstOrDefault(user => user.Id == request.FromUserId);
                    return from is null ? null : new FriendRequestInfo(request.Id, from.UserName, request.CreatedAt);
                })
                .Where(item => item is not null)
                .Select(item => item!)
                .ToList();
        }
    }

    public static BasicResponse RespondFriendRequest(ServerUser authenticatedUser, FriendRequestDecision request)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            var pending = data.FriendRequests.FirstOrDefault(item =>
                string.Equals(item.Id, request.RequestId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.ToUserId, current.Id, StringComparison.OrdinalIgnoreCase));
            if (pending is null)
            {
                throw new InvalidOperationException("没有找到这条好友申请。");
            }

            var from = data.Users.FirstOrDefault(user => user.Id == pending.FromUserId)
                ?? throw new InvalidOperationException("申请人账号不存在。");
            data.FriendRequests.Remove(pending);
            if (request.Accept)
            {
                AddFriendPair(current, from);
            }

            SaveServerData(data);
            return new BasicResponse(true);
        }
    }

    public static FriendInfo UpdateFriendProfile(ServerUser authenticatedUser, string friendUserName, FriendProfileUpdateRequest request)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var (current, friend) = FindFriendPair(data, authenticatedUser, friendUserName);
            var profile = GetOrCreateFriendProfile(current, friend.Id);
            var remark = (request.Remark ?? string.Empty).Trim();
            if (remark.Length > 40)
            {
                throw new InvalidOperationException("好友备注不能超过 40 个字符。");
            }

            profile.Remark = remark;
            if (request.SpecialAttention.HasValue)
            {
                profile.SpecialAttention = request.SpecialAttention.Value;
            }

            SaveServerData(data);
            return ToFriendInfo(current, friend);
        }
    }

    public static void DeleteFriend(ServerUser authenticatedUser, string friendUserName)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var (current, friend) = FindFriendPair(data, authenticatedUser, friendUserName);
            RemoveFriendPair(current, friend);
            data.FriendRequests.RemoveAll(request =>
                (request.FromUserId == current.Id && request.ToUserId == friend.Id)
                || (request.FromUserId == friend.Id && request.ToUserId == current.Id));
            SaveServerData(data);
        }
    }

    public static List<ChatMessageResponse> GetMessages(ServerUser authenticatedUser, string friendUserName, int? limit)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var (current, friend) = FindFriendPair(data, authenticatedUser, friendUserName);
            var thread = LoadChatThread(current, friend);
            var take = NormalizeMessageLimit(limit);
            return thread.Messages
                .OrderBy(message => message.SentAt)
                .TakeLast(take)
                .Select(message => ToChatResponse(data, message))
                .ToList();
        }
    }

    public static LastMessageInfo GetLatestMessage(ServerUser authenticatedUser, string friendUserName)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var (current, friend) = FindFriendPair(data, authenticatedUser, friendUserName);
            var thread = LoadChatThread(current, friend);
            var last = thread.Messages.OrderBy(message => message.SentAt).LastOrDefault();
            return ToLastMessageInfo(last);
        }
    }

    public static ChatMessageResponse SendMessage(ServerUser authenticatedUser, ChatSendRequest request)
    {
        var messageContent = NormalizeMessage(request.Text, request.MessageType, request.ImageData, request.FileName);

        lock (Gate)
        {
            var data = LoadServerData();
            var (current, friend) = FindFriendPair(data, authenticatedUser, request.FriendUserName);
            var thread = LoadChatThread(current, friend);
            var message = new ChatMessageItem
            {
                FromUserId = current.Id,
                ToUserId = friend.Id,
                FromUserName = current.UserName,
                ToUserName = friend.UserName,
                Text = messageContent.Text,
                MessageType = messageContent.MessageType,
                ImageData = messageContent.ImageData,
                FileName = messageContent.FileName,
                SentAt = DateTimeOffset.UtcNow
            };

            thread.Messages.Add(message);
            SaveChatThread(current, friend, thread);
            return ToChatResponse(data, message);
        }
    }

    public static BasicResponse ApplyMessageAction(ServerUser authenticatedUser, string friendUserName, ChatMessageActionRequest request)
    {
        var action = NormalizeMessageAction(request.Action);
        lock (Gate)
        {
            var data = LoadServerData();
            var (current, friend) = FindFriendPair(data, authenticatedUser, friendUserName);
            var thread = LoadChatThread(current, friend);
            ApplyMessageActionCore(thread, current, request.MessageId, action);
            SaveChatThread(current, friend, thread);
            return new BasicResponse(true);
        }
    }

    public static List<GroupInfo> GetGroups(ServerUser authenticatedUser)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            return data.Groups
                .Where(group => group.MemberIds.Contains(current.Id, StringComparer.OrdinalIgnoreCase))
                .OrderBy(group => group.Name)
                .Select(group => ToGroupInfo(data, group))
                .ToList();
        }
    }

    public static GroupInfo CreateGroup(ServerUser authenticatedUser, GroupCreateRequest request)
    {
        var name = string.IsNullOrWhiteSpace(request.Name) ? "群聊" : request.Name.Trim();
        if (name.Length > 40)
        {
            throw new InvalidOperationException("群聊名称不能超过 40 个字符。");
        }

        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            var memberIds = ResolveFriendMemberIds(data, current, request.MemberUserNames);
            var group = new ServerGroup
            {
                Name = name,
                MemberIds = new List<string> { current.Id }
            };

            if (memberIds.Count == 0)
            {
                throw new InvalidOperationException("群聊至少需要邀请一位好友。");
            }

            data.Groups.Add(group);
            AddGroupInvitations(data, current, group, memberIds);
            SaveServerData(data);
            return ToGroupInfo(data, group);
        }
    }

    public static GroupInfo InviteGroupMembers(ServerUser authenticatedUser, string groupId, GroupInviteRequest request)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            var group = FindGroupForMember(data, current, groupId);
            var memberIds = ResolveFriendMemberIds(data, current, request.MemberUserNames);
            AddGroupInvitations(data, current, group, memberIds);
            SaveServerData(data);
            return ToGroupInfo(data, group);
        }
    }

    public static List<GroupInvitationInfo> GetIncomingGroupInvitations(ServerUser authenticatedUser)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            return data.GroupInvitations
                .Where(invitation => string.Equals(invitation.ToUserId, current.Id, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(invitation => invitation.CreatedAt)
                .Select(invitation =>
                {
                    var group = data.Groups.FirstOrDefault(item => item.Id == invitation.GroupId);
                    var from = data.Users.FirstOrDefault(user => user.Id == invitation.FromUserId);
                    return group is null || from is null
                        ? null
                        : new GroupInvitationInfo(invitation.Id, group.Id, group.Name, from.UserName, invitation.CreatedAt);
                })
                .Where(item => item is not null)
                .Select(item => item!)
                .ToList();
        }
    }

    public static GroupInfo RespondGroupInvitation(ServerUser authenticatedUser, GroupInvitationDecision request)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            var invitation = data.GroupInvitations.FirstOrDefault(item =>
                string.Equals(item.Id, request.InvitationId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.ToUserId, current.Id, StringComparison.OrdinalIgnoreCase));
            if (invitation is null)
            {
                throw new InvalidOperationException("没有找到这条群聊邀请。");
            }

            var group = data.Groups.FirstOrDefault(item => item.Id == invitation.GroupId)
                ?? throw new InvalidOperationException("群聊已经不存在。");
            data.GroupInvitations.Remove(invitation);
            if (request.Accept && !group.MemberIds.Contains(current.Id, StringComparer.OrdinalIgnoreCase))
            {
                group.MemberIds.Add(current.Id);
            }

            SaveServerData(data);
            return ToGroupInfo(data, group);
        }
    }

    public static List<ChatMessageResponse> GetGroupMessages(ServerUser authenticatedUser, string groupId, int? limit)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            var group = FindGroupForMember(data, current, groupId);
            var thread = LoadGroupChatThread(group);
            var take = NormalizeMessageLimit(limit);
            return thread.Messages
                .OrderBy(message => message.SentAt)
                .TakeLast(take)
                .Select(message => ToChatResponse(data, message))
                .ToList();
        }
    }

    public static LastMessageInfo GetLatestGroupMessage(ServerUser authenticatedUser, string groupId)
    {
        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            var group = FindGroupForMember(data, current, groupId);
            var thread = LoadGroupChatThread(group);
            var last = thread.Messages.OrderBy(message => message.SentAt).LastOrDefault();
            return ToLastMessageInfo(last);
        }
    }

    public static ChatMessageResponse SendGroupMessage(ServerUser authenticatedUser, string groupId, GroupMessageRequest request)
    {
        var messageContent = NormalizeMessage(request.Text, request.MessageType, request.ImageData, request.FileName);

        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            var group = FindGroupForMember(data, current, groupId);
            var thread = LoadGroupChatThread(group);
            var message = new ChatMessageItem
            {
                FromUserId = current.Id,
                ToUserId = group.Id,
                FromUserName = current.UserName,
                ToUserName = group.Name,
                Text = messageContent.Text,
                MessageType = messageContent.MessageType,
                ImageData = messageContent.ImageData,
                FileName = messageContent.FileName,
                SentAt = DateTimeOffset.UtcNow
            };

            thread.Messages.Add(message);
            SaveGroupChatThread(group, thread);
            return ToChatResponse(data, message);
        }
    }

    public static BasicResponse ApplyGroupMessageAction(ServerUser authenticatedUser, string groupId, ChatMessageActionRequest request)
    {
        var action = NormalizeMessageAction(request.Action);
        lock (Gate)
        {
            var data = LoadServerData();
            var current = FindCurrentUser(data, authenticatedUser);
            var group = FindGroupForMember(data, current, groupId);
            var thread = LoadGroupChatThread(group);
            ApplyMessageActionCore(thread, current, request.MessageId, action);
            SaveGroupChatThread(group, thread);
            return new BasicResponse(true);
        }
    }

    public static bool TryAuthenticate(HttpContext context, out ServerUser user, out string error)
    {
        user = new ServerUser();
        error = string.Empty;
        var header = context.Request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        if (string.IsNullOrWhiteSpace(header) || !header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            error = "未登录。";
            return false;
        }

        var tokenHash = HashToken(header[prefix.Length..].Trim());
        lock (Gate)
        {
            var data = LoadServerData();
            var matched = data.Users.FirstOrDefault(item => HasToken(item, tokenHash));
            if (matched is null)
            {
                error = "登录已失效。";
                return false;
            }

            user = matched;
            return true;
        }
    }

    public static AppState LoadState(ServerUser user)
    {
        lock (Gate)
        {
            var path = StateFile(user);
            if (!File.Exists(path))
            {
                return new AppState();
            }

            var state = JsonSerializer.Deserialize<AppState>(File.ReadAllText(path, Encoding.UTF8), JsonOptions) ?? new AppState();
            Normalize(state);
            return state;
        }
    }

    public static void SaveState(ServerUser user, AppState state)
    {
        lock (Gate)
        {
            Normalize(state);
            Directory.CreateDirectory(UserDataFolder(user));
            SaveJsonAtomic(StateFile(user), state);
        }
    }

    public static AppState MergeStates(AppState cloudState, AppState localState)
    {
        Normalize(cloudState);
        Normalize(localState);

        var days = cloudState.Days.ToDictionary(day => day.DateKey, StringComparer.OrdinalIgnoreCase);
        foreach (var incoming in localState.Days)
        {
            if (!days.TryGetValue(incoming.DateKey, out var existing))
            {
                days[incoming.DateKey] = incoming;
                continue;
            }

            MergeDay(existing, incoming);
        }

        return new AppState
        {
            SchemaVersion = Math.Max(cloudState.SchemaVersion, localState.SchemaVersion),
            Days = days.Values.OrderByDescending(day => day.Date).ToList(),
            Memos = MergeMemos(cloudState.Memos, localState.Memos)
        };
    }

    public static void Normalize(AppState state)
    {
        state.Days ??= new List<DailyRecord>();
        state.Memos ??= new ObservableCollection<MemoItem>();

        foreach (var day in state.Days)
        {
            if (string.IsNullOrWhiteSpace(day.DateKey))
            {
                day.DateKey = DateTime.Today.ToString("yyyy-MM-dd");
            }

            day.Tasks ??= new ObservableCollection<TaskItem>();
            day.Plans ??= new ObservableCollection<PlanItem>();
            day.FocusSessions ??= new ObservableCollection<FocusSession>();

            foreach (var task in day.Tasks)
            {
                if (string.IsNullOrWhiteSpace(task.Id))
                {
                    task.Id = Guid.NewGuid().ToString("N");
                }
            }

            foreach (var plan in day.Plans)
            {
                if (string.IsNullOrWhiteSpace(plan.Id))
                {
                    plan.Id = Guid.NewGuid().ToString("N");
                }
            }
        }

        state.Days = state.Days
            .GroupBy(day => day.DateKey, StringComparer.OrdinalIgnoreCase)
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

        state.Memos = new ObservableCollection<MemoItem>(
            state.Memos
                .GroupBy(memo => memo.Id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderByDescending(memo => memo.UpdatedAt));
    }

    private static ObservableCollection<MemoItem> MergeMemos(ObservableCollection<MemoItem> cloudMemos, ObservableCollection<MemoItem> localMemos)
    {
        var memos = cloudMemos.ToDictionary(memo => memo.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var incoming in localMemos)
        {
            if (!memos.TryGetValue(incoming.Id, out var existing))
            {
                memos[incoming.Id] = incoming;
                continue;
            }

            if (incoming.UpdatedAt >= existing.UpdatedAt)
            {
                existing.Title = incoming.Title;
                existing.Content = incoming.Content;
                existing.UpdatedAt = incoming.UpdatedAt;
            }
        }

        return new ObservableCollection<MemoItem>(memos.Values.OrderByDescending(memo => memo.UpdatedAt));
    }

    private static void MergeDay(DailyRecord existing, DailyRecord incoming)
    {
        if (!string.IsNullOrWhiteSpace(incoming.DailyNote) && incoming.UpdatedAt >= existing.UpdatedAt)
        {
            existing.DailyNote = incoming.DailyNote;
        }

        if (!string.IsNullOrWhiteSpace(incoming.FocusGoal) && incoming.UpdatedAt >= existing.UpdatedAt)
        {
            existing.FocusGoal = incoming.FocusGoal;
        }

        if (!string.IsNullOrWhiteSpace(incoming.Mood) && incoming.UpdatedAt >= existing.UpdatedAt)
        {
            existing.Mood = incoming.Mood;
        }

        MergeTasks(existing, incoming);
        MergePlans(existing, incoming);
        MergeSessions(existing, incoming);
    }

    private static void MergeTasks(DailyRecord existing, DailyRecord incoming)
    {
        var tasks = existing.Tasks.ToDictionary(task => task.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var task in incoming.Tasks)
        {
            if (!tasks.TryGetValue(task.Id, out var current))
            {
                existing.Tasks.Add(task);
                continue;
            }

            if (task.UpdatedAt >= current.UpdatedAt)
            {
                current.Completed = task.Completed;
                current.Title = task.Title;
                current.Priority = task.Priority;
                current.Note = task.Note;
                current.Pomodoros = task.Pomodoros;
                current.UpdatedAt = task.UpdatedAt;
            }
        }
    }

    private static void MergePlans(DailyRecord existing, DailyRecord incoming)
    {
        var plans = existing.Plans.ToDictionary(plan => plan.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var plan in incoming.Plans)
        {
            if (!plans.TryGetValue(plan.Id, out var current))
            {
                existing.Plans.Add(plan);
                continue;
            }

            if (plan.UpdatedAt >= current.UpdatedAt)
            {
                current.TimeRange = plan.TimeRange;
                current.Content = plan.Content;
                current.Status = plan.Status;
                current.Note = plan.Note;
                current.LinkedTaskId = plan.LinkedTaskId;
                current.UpdatedAt = plan.UpdatedAt;
            }
        }
    }

    private static void MergeSessions(DailyRecord existing, DailyRecord incoming)
    {
        var keys = existing.FocusSessions.Select(SessionKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var session in incoming.FocusSessions)
        {
            if (keys.Add(SessionKey(session)))
            {
                existing.FocusSessions.Add(session);
            }
        }
    }

    private static string SessionKey(FocusSession session)
    {
        return $"{session.StartedAt:O}|{session.EndedAt:O}|{session.TaskId}|{session.Kind}|{session.Minutes}";
    }

    private static string NormalizeUserName(string value)
    {
        var userName = (value ?? string.Empty).Trim();
        if (userName.Length is < 3 or > 32)
        {
            throw new InvalidOperationException("账号长度需要在 3 到 32 个字符之间。");
        }

        if (!userName.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.'))
        {
            throw new InvalidOperationException("账号只能包含字母、数字、下划线、横线和点。");
        }

        return userName;
    }

    private static void ValidatePassword(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 6)
        {
            throw new InvalidOperationException("密码至少需要 6 位。");
        }
    }

    private static byte[] HashPassword(string password, byte[] salt)
    {
        return Rfc2898DeriveBytes.Pbkdf2(password, salt, PasswordHashIterations, HashAlgorithmName.SHA256, 32);
    }

    private static bool VerifyPassword(string password, ServerUser user)
    {
        var salt = Convert.FromBase64String(user.PasswordSalt);
        var expected = Convert.FromBase64String(user.PasswordHash);
        var actual = HashPassword(password, salt);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static string CreateToken()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    }

    private static string HashToken(string token)
    {
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    private static void AddToken(ServerUser user, string token)
    {
        var tokenHash = HashToken(token);
        user.TokenHash = tokenHash;
        user.TokenHashes.RemoveAll(item => FixedEquals(item, tokenHash));
        user.TokenHashes.Add(tokenHash);
        if (user.TokenHashes.Count > 20)
        {
            user.TokenHashes = user.TokenHashes.Skip(user.TokenHashes.Count - 20).ToList();
        }
    }

    private static bool HasToken(ServerUser user, string tokenHash)
    {
        return FixedEquals(user.TokenHash, tokenHash)
            || user.TokenHashes.Any(item => FixedEquals(item, tokenHash));
    }

    private static ServerUser FindCurrentUser(ServerData data, ServerUser authenticatedUser)
    {
        var current = data.Users.FirstOrDefault(user => user.Id == authenticatedUser.Id);
        if (current is null)
        {
            throw new InvalidOperationException("账号不存在，请重新登录。");
        }

        current.FriendIds ??= new List<string>();
        current.FriendProfiles ??= new List<ServerFriendProfile>();
        return current;
    }

    private static FriendInfo ToFriendInfo(ServerUser current, ServerUser friend)
    {
        var profile = GetOrCreateFriendProfile(current, friend.Id);
        return new FriendInfo(friend.UserName, profile.Remark, profile.SpecialAttention, friend.Nickname ?? string.Empty, friend.AvatarData ?? string.Empty);
    }

    private static UserProfileInfo ToProfileInfo(ServerUser user)
    {
        return new UserProfileInfo(user.UserName, user.Nickname ?? string.Empty, user.AvatarData ?? string.Empty);
    }

    private static ServerFriendProfile GetOrCreateFriendProfile(ServerUser user, string friendId)
    {
        user.FriendProfiles ??= new List<ServerFriendProfile>();
        var profile = user.FriendProfiles.FirstOrDefault(item => string.Equals(item.FriendId, friendId, StringComparison.OrdinalIgnoreCase));
        if (profile is not null)
        {
            profile.Remark ??= string.Empty;
            return profile;
        }

        profile = new ServerFriendProfile { FriendId = friendId };
        user.FriendProfiles.Add(profile);
        return profile;
    }

    private static void AddFriendPair(ServerUser left, ServerUser right)
    {
        left.FriendIds ??= new List<string>();
        right.FriendIds ??= new List<string>();
        if (!left.FriendIds.Contains(right.Id, StringComparer.OrdinalIgnoreCase))
        {
            left.FriendIds.Add(right.Id);
        }

        if (!right.FriendIds.Contains(left.Id, StringComparer.OrdinalIgnoreCase))
        {
            right.FriendIds.Add(left.Id);
        }

        GetOrCreateFriendProfile(left, right.Id);
        GetOrCreateFriendProfile(right, left.Id);
    }

    private static void RemoveFriendPair(ServerUser left, ServerUser right)
    {
        left.FriendIds?.RemoveAll(id => string.Equals(id, right.Id, StringComparison.OrdinalIgnoreCase));
        right.FriendIds?.RemoveAll(id => string.Equals(id, left.Id, StringComparison.OrdinalIgnoreCase));
        left.FriendProfiles?.RemoveAll(profile => string.Equals(profile.FriendId, right.Id, StringComparison.OrdinalIgnoreCase));
        right.FriendProfiles?.RemoveAll(profile => string.Equals(profile.FriendId, left.Id, StringComparison.OrdinalIgnoreCase));
    }

    private static (ServerUser Current, ServerUser Friend) FindFriendPair(ServerData data, ServerUser authenticatedUser, string friendUserName)
    {
        var current = FindCurrentUser(data, authenticatedUser);
        var normalizedFriendName = NormalizeUserName(friendUserName);
        var friend = data.Users.FirstOrDefault(user => string.Equals(user.UserName, normalizedFriendName, StringComparison.OrdinalIgnoreCase));
        if (friend is null)
        {
            throw new InvalidOperationException("好友账号不存在。");
        }

        friend.FriendIds ??= new List<string>();
        if (!current.FriendIds.Contains(friend.Id, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("请先添加对方为好友。");
        }

        return (current, friend);
    }

    private static ServerGroup FindGroupForMember(ServerData data, ServerUser current, string groupId)
    {
        var group = data.Groups.FirstOrDefault(item => string.Equals(item.Id, groupId, StringComparison.OrdinalIgnoreCase));
        if (group is null || !group.MemberIds.Contains(current.Id, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("没有找到这个群聊，或你不在群聊中。");
        }

        group.MemberIds ??= new List<string>();
        return group;
    }

    private static HashSet<string> ResolveFriendMemberIds(ServerData data, ServerUser current, List<string>? memberUserNames)
    {
        var friendIds = current.FriendIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var memberIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawName in memberUserNames ?? new List<string>())
        {
            var name = (rawName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var user = data.Users.FirstOrDefault(item => string.Equals(item.UserName, name, StringComparison.OrdinalIgnoreCase));
            if (user is null)
            {
                throw new InvalidOperationException($"没有找到账号：{name}");
            }

            if (!friendIds.Contains(user.Id))
            {
                throw new InvalidOperationException($"{user.UserName} 还不是你的好友，不能拉入群聊。");
            }

            memberIds.Add(user.Id);
        }

        return memberIds;
    }

    private static void AddGroupInvitations(ServerData data, ServerUser current, ServerGroup group, HashSet<string> memberIds)
    {
        foreach (var memberId in memberIds)
        {
            if (string.Equals(memberId, current.Id, StringComparison.OrdinalIgnoreCase)
                || group.MemberIds.Contains(memberId, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var exists = data.GroupInvitations.Any(invitation =>
                string.Equals(invitation.GroupId, group.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(invitation.ToUserId, memberId, StringComparison.OrdinalIgnoreCase));
            if (exists)
            {
                continue;
            }

            data.GroupInvitations.Add(new ServerGroupInvitation
            {
                GroupId = group.Id,
                FromUserId = current.Id,
                ToUserId = memberId
            });
        }
    }

    private static GroupInfo ToGroupInfo(ServerData data, ServerGroup group)
    {
        group.MemberIds ??= new List<string>();
        var members = data.Users
            .Where(user => group.MemberIds.Contains(user.Id, StringComparer.OrdinalIgnoreCase))
            .OrderBy(user => user.UserName)
            .Select(user => user.UserName)
            .ToList();
        return new GroupInfo(group.Id, group.Name, members);
    }

    private static (string Text, string MessageType, string ImageData, string FileName) NormalizeMessage(string? text, string? messageType, string? imageData, string? fileName)
    {
        var type = string.IsNullOrWhiteSpace(messageType) ? "text" : messageType.Trim().ToLowerInvariant();
        var normalizedText = (text ?? string.Empty).Trim();
        var normalizedImage = (imageData ?? string.Empty).Trim();
        var normalizedFileName = (fileName ?? string.Empty).Trim();

        if (type is not ("text" or "sticker" or "image" or "video" or "call"))
        {
            throw new InvalidOperationException("不支持的消息类型。");
        }

        if (type is "image" or "video")
        {
            if (string.IsNullOrWhiteSpace(normalizedImage))
            {
                throw new InvalidOperationException("媒体文件数据为空。");
            }

            var maxLength = type == "video" ? 45_000_000 : 8_000_000;
            if (normalizedImage.Length > maxLength)
            {
                throw new InvalidOperationException(type == "video"
                    ? "单个视频太大，请选择 30MB 以内的视频。"
                    : "单张图片太大，请选择 6MB 以内的图片。");
            }
        }
        else if (string.IsNullOrWhiteSpace(normalizedText))
        {
            throw new InvalidOperationException("不能发送空消息。");
        }

        if (normalizedText.Length > 2000)
        {
            throw new InvalidOperationException("单条消息不能超过 2000 个字符。");
        }

        return (normalizedText, type, normalizedImage, normalizedFileName);
    }

    private static string NormalizeMessageAction(string? action)
    {
        var normalized = (action ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized is "delete" or "revoke")
        {
            return normalized;
        }

        throw new InvalidOperationException("不支持的消息操作。");
    }

    private static void ApplyMessageActionCore(ChatThread thread, ServerUser current, string messageId, string action)
    {
        var message = thread.Messages.FirstOrDefault(item => string.Equals(item.Id, messageId, StringComparison.OrdinalIgnoreCase));
        if (message is null)
        {
            throw new InvalidOperationException("没有找到这条聊天记录。");
        }

        if (action == "delete")
        {
            thread.Messages.Remove(message);
            return;
        }

        if (!string.Equals(message.FromUserId, current.Id, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("只能撤回自己发送的消息。");
        }

        message.IsRevoked = true;
        message.RevokedAt = DateTimeOffset.UtcNow;
        message.Text = "撤回了一条消息";
        message.MessageType = "text";
        message.ImageData = string.Empty;
        message.FileName = string.Empty;
    }

    private static ChatThread LoadChatThread(ServerUser left, ServerUser right)
    {
        var path = ChatFile(left, right);
        if (!File.Exists(path))
        {
            return new ChatThread();
        }

        return JsonSerializer.Deserialize<ChatThread>(File.ReadAllText(path, Encoding.UTF8), JsonOptions) ?? new ChatThread();
    }

    private static void SaveChatThread(ServerUser left, ServerUser right, ChatThread thread)
    {
        thread.Messages ??= new List<ChatMessageItem>();
        SaveJsonAtomic(ChatFile(left, right), thread);
    }

    private static ChatThread LoadGroupChatThread(ServerGroup group)
    {
        var path = GroupChatFile(group);
        if (!File.Exists(path))
        {
            return new ChatThread();
        }

        return JsonSerializer.Deserialize<ChatThread>(File.ReadAllText(path, Encoding.UTF8), JsonOptions) ?? new ChatThread();
    }

    private static void SaveGroupChatThread(ServerGroup group, ChatThread thread)
    {
        thread.Messages ??= new List<ChatMessageItem>();
        SaveJsonAtomic(GroupChatFile(group), thread);
    }

    private static ChatMessageResponse ToChatResponse(ServerData data, ChatMessageItem message)
    {
        var from = data.Users.FirstOrDefault(user => user.Id == message.FromUserId);
        var displayName = string.IsNullOrWhiteSpace(from?.Nickname) ? message.FromUserName : from.Nickname;
        var avatarData = from?.AvatarData ?? string.Empty;
        return new ChatMessageResponse(message.Id, message.FromUserName, message.ToUserName, message.Text, message.SentAt, message.MessageType, message.ImageData, message.FileName, displayName, avatarData, message.IsRevoked);
    }

    private static LastMessageInfo ToLastMessageInfo(ChatMessageItem? message)
    {
        return message is null
            ? new LastMessageInfo(false)
            : new LastMessageInfo(true, message.Id, message.FromUserName, message.SentAt);
    }

    private static int NormalizeMessageLimit(int? limit)
    {
        return Math.Clamp(limit ?? 120, 20, 300);
    }

    private static string ChatFile(ServerUser left, ServerUser right)
    {
        var ids = new[] { left.Id, right.Id }.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        return Path.Combine(ChatsFolder, $"{ids[0]}-{ids[1]}.json");
    }

    private static string GroupChatFile(ServerGroup group)
    {
        return Path.Combine(ChatsFolder, $"group-{group.Id}.json");
    }

    private static bool FixedEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length && CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static ServerData LoadServerData()
    {
        Directory.CreateDirectory(DataFolder);
        if (!File.Exists(UsersFile))
        {
            return new ServerData();
        }

        var data = JsonSerializer.Deserialize<ServerData>(File.ReadAllText(UsersFile, Encoding.UTF8), JsonOptions) ?? new ServerData();
        data.Groups ??= new List<ServerGroup>();
        data.FriendRequests ??= new List<ServerFriendRequest>();
        data.GroupInvitations ??= new List<ServerGroupInvitation>();
        foreach (var user in data.Users)
        {
            user.TokenHashes ??= new List<string>();
            user.FriendIds ??= new List<string>();
            user.FriendProfiles ??= new List<ServerFriendProfile>();
            user.Nickname ??= string.Empty;
            user.AvatarData ??= string.Empty;
            user.FriendProfiles.RemoveAll(profile => string.IsNullOrWhiteSpace(profile.FriendId));
            foreach (var profile in user.FriendProfiles)
            {
                profile.Remark ??= string.Empty;
            }
        }

        foreach (var group in data.Groups)
        {
            group.MemberIds ??= new List<string>();
        }

        data.FriendRequests.RemoveAll(request =>
            string.IsNullOrWhiteSpace(request.Id)
            || string.IsNullOrWhiteSpace(request.FromUserId)
            || string.IsNullOrWhiteSpace(request.ToUserId));
        data.GroupInvitations.RemoveAll(invitation =>
            string.IsNullOrWhiteSpace(invitation.Id)
            || string.IsNullOrWhiteSpace(invitation.GroupId)
            || string.IsNullOrWhiteSpace(invitation.FromUserId)
            || string.IsNullOrWhiteSpace(invitation.ToUserId));

        return data;
    }

    private static void SaveServerData(ServerData data)
    {
        Directory.CreateDirectory(DataFolder);
        SaveJsonAtomic(UsersFile, data);
    }

    private static string UserDataFolder(ServerUser user)
    {
        return Path.Combine(DataFolder, "users", user.Id);
    }

    private static string ChatsFolder => Path.Combine(DataFolder, "chats");

    private static string StateFile(ServerUser user)
    {
        return Path.Combine(UserDataFolder(user), "records.json");
    }

    private static void SaveJsonAtomic<T>(string path, T value)
    {
        var folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            Directory.CreateDirectory(folder);
        }

        var tempFile = path + ".tmp";
        var json = JsonSerializer.Serialize(value, JsonOptions);
        File.WriteAllText(tempFile, json, Encoding.UTF8);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        File.Move(tempFile, path);
    }

    private static string NormalizeMediaFileName(string value)
    {
        var fileName = Path.GetFileName(string.IsNullOrWhiteSpace(value) ? "media" : value.Trim());
        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            fileName = fileName.Replace(ch, '_');
        }

        return string.IsNullOrWhiteSpace(fileName) ? "media" : fileName;
    }

    private static string NormalizeMediaExtension(string fileName, string mediaType)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var allowed = mediaType == "video"
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mp4", ".webm", ".mov" }
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp" };

        if (allowed.Contains(extension))
        {
            return extension;
        }

        return mediaType == "video" ? ".mp4" : ".png";
    }

    private static string GetMediaContentType(string path)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            _ => "image/png"
        };
    }
}
