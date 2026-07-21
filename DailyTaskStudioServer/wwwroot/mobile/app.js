const API = location.origin;
const MOBILE_VERSION = new URLSearchParams(location.search).get("appVersion") || "0.0.0";
const DEFAULT_STATE = () => ({ schemaVersion: 1, days: [], memos: [] });
const store = {
  get key() { return "daily-task-mobile"; },
  load() {
    try { return JSON.parse(localStorage.getItem(this.key) || "{}"); } catch { return {}; }
  },
  save(value) { localStorage.setItem(this.key, JSON.stringify(value)); }
};

let settings = store.load();
let state = settings.state || DEFAULT_STATE();
let currentDate = todayKey();
let selectedTarget = null;
let targets = [];
let unread = settings.unread || {};
let pollTimer = null;
let cloudPullTimer = null;
let timer = { seconds: 25 * 60, base: 25 * 60, running: false, id: null, kind: "Focus" };
let deferredInstall = null;
let latestUpdate = null;

const $ = id => document.getElementById(id);
const headers = () => settings.token ? { Authorization: `Bearer ${settings.token}` } : {};
const jsonHeaders = () => ({ "Content-Type": "application/json", ...headers() });

document.addEventListener("DOMContentLoaded", init);

function init() {
  bindNavigation();
  buildTimeOptions();
  bindToday();
  bindMemos();
  bindTools();
  bindFriends();
  bindInstall();
  normalizeState();
  setDate(todayKey());
  renderAll();
  updateAuthUi();
  if (settings.token) {
    syncMerge(true);
    loadFriends(true);
    startPolling();
    startCloudPull();
  }
  checkMobileUpdate(true);
  if ("serviceWorker" in navigator) navigator.serviceWorker.register("/mobile/sw.js").catch(() => {});
}

function bindInstall() {
  window.addEventListener("beforeinstallprompt", event => {
    event.preventDefault();
    deferredInstall = event;
    $("installBtn").classList.remove("hidden");
  });
  $("installBtn").onclick = async () => {
    if (!deferredInstall) return;
    deferredInstall.prompt();
    await deferredInstall.userChoice;
    deferredInstall = null;
    $("installBtn").classList.add("hidden");
  };
}

function bindNavigation() {
  document.querySelectorAll(".bottom-nav button").forEach(button => {
    button.onclick = () => showPage(button.dataset.page);
  });
  $("dialogClose").onclick = closeDialog;
  $("dialog").onclick = event => { if (event.target.id === "dialog") closeDialog(); };
  document.querySelectorAll("[data-open-url]").forEach(button => {
    button.onclick = () => {
      location.href = button.dataset.openUrl;
    };
  });
}

function showPage(name) {
  document.querySelectorAll(".page").forEach(page => page.classList.remove("active"));
  $(`page-${name}`).classList.add("active");
  document.querySelectorAll(".bottom-nav button").forEach(button => button.classList.toggle("active", button.dataset.page === name));
  if (name === "friends") {
    unread = {};
    persist();
    updateUnreadUi();
  }
}

function bindToday() {
  $("workDate").onchange = () => setDate($("workDate").value);
  $("prevDay").onclick = () => setDate(addDays(currentDate, -1));
  $("nextDay").onclick = () => setDate(addDays(currentDate, 1));
  $("addTask").onclick = addTask;
  $("taskInput").onkeydown = event => { if (event.key === "Enter") addTask(); };
  $("carryYesterday").onclick = carryYesterday;
  $("addPlan").onclick = addPlan;
  $("planContent").onkeydown = event => { if (event.key === "Enter") addPlan(); };
  ["focusGoal", "mood"].forEach(id => $(id).onchange = () => {
    const day = getDay();
    day.focusGoal = $("focusGoal").value;
    day.mood = $("mood").value;
    touchDay(day);
    saveAndSync();
    renderToday();
  });
  $("timerStart").onclick = startTimer;
  $("timerPause").onclick = pauseTimer;
  $("timerReset").onclick = resetTimer;
}

function bindMemos() {
  $("addMemo").onclick = addMemo;
  $("memoTitle").onkeydown = event => { if (event.key === "Enter") addMemo(); };
  $("memoSearch").oninput = renderMemos;
}

function bindTools() {
  $("loginBtn").onclick = () => auth("login");
  $("registerBtn").onclick = () => auth("register");
  $("guestBtn").onclick = () => { settings.token = ""; settings.userName = ""; persist(); updateAuthUi(); stopPolling(); stopCloudPull(); };
  $("logoutBtn").onclick = () => { settings.token = ""; settings.userName = ""; persist(); updateAuthUi(); stopPolling(); stopCloudPull(); };
  $("mergeSync").onclick = () => syncMerge(false);
  $("uploadSync").onclick = () => uploadState();
  $("downloadSync").onclick = () => downloadState();
  $("saveProfile").onclick = saveProfile;
  $("makeSummary").onclick = makeSummary;
  $("historySearch").oninput = renderHistory;
  $("checkUpdateBtn").onclick = () => checkMobileUpdate(false);
  $("mobileUpdateBtn").onclick = () => latestUpdate?.hasUpdate ? downloadMobileUpdate() : checkMobileUpdate(false);
  $("focusMode").onclick = () => setTimerMode("Focus", 25);
  $("shortBreakMode").onclick = () => setTimerMode("ShortBreak", 5);
  $("longBreakMode").onclick = () => setTimerMode("LongBreak", 15);
}

function bindFriends() {
  $("refreshFriends").onclick = () => loadFriends(false);
  $("refreshChat").onclick = () => selectedTarget && loadMessages(selectedTarget);
  $("searchFriendBtn").onclick = showFriendSearch;
  $("requestsBtn").onclick = showRequests;
  $("sendMessage").onclick = sendTextMessage;
  $("messageInput").onkeydown = event => {
    if (event.key === "Enter" && !event.shiftKey) {
      event.preventDefault();
      sendTextMessage();
    }
  };
  $("sendImage").onclick = () => $("imagePicker").click();
  $("sendVideo").onclick = () => $("videoPicker").click();
  $("imagePicker").onchange = () => sendMedia("image", $("imagePicker").files[0]);
  $("videoPicker").onchange = () => sendMedia("video", $("videoPicker").files[0]);
  $("audioCall").onclick = () => startCall("audio");
  $("videoCall").onclick = () => startCall("video");
}

async function auth(mode) {
  const userName = $("authName").value.trim();
  const password = $("authPass").value;
  if (!userName || !password) return toast("请输入账号和密码。");
  try {
    const res = await api(`/api/${mode}`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ userName, password }) });
    settings.userName = res.userName;
    settings.token = res.token;
    settings.seenLogin = true;
    persist();
    updateAuthUi();
    await syncMerge(true);
    await loadFriends(true);
    startPolling();
    startCloudPull();
  } catch (error) { toast(error.message); }
}

async function saveProfile() {
  if (!settings.token) return toast("请先登录。");
  let avatarData = "";
  const file = $("avatarPicker").files[0];
  if (file) avatarData = await fileToDataUrl(file, 2 * 1024 * 1024);
  try {
    await api("/api/profile", { method: "POST", headers: jsonHeaders(), body: JSON.stringify({ nickname: $("nickname").value.trim(), avatarData }) });
    toast("个人信息已保存。");
  } catch (error) { toast(error.message); }
}

function updateAuthUi() {
  const logged = !!settings.token;
  $("accountLine").textContent = logged ? settings.userName : "游客模式";
  $("authStatus").textContent = logged ? `已登录：${settings.userName}` : "未登录";
  $("logoutBtn").classList.toggle("hidden", !logged);
}

async function api(path, options = {}) {
  const response = await fetch(API + path, options);
  if (!response.ok) {
    let message = `请求失败：${response.status}`;
    try { message = (await response.json()).message || message; } catch {}
    throw new Error(message);
  }
  return response.json();
}

function normalizeState() {
  state.days ||= [];
  state.memos ||= [];
  state.days.forEach(day => {
    day.tasks ||= [];
    day.plans ||= [];
    day.focusSessions ||= [];
    day.dailyNote ||= "";
    day.focusGoal ||= "";
    day.mood ||= "平稳";
    day.updatedAt ||= new Date().toISOString();
    day.tasks.forEach(task => {
      task.id ||= crypto.randomUUID().replaceAll("-", "");
      task.createdAt ||= new Date().toISOString();
      task.updatedAt ||= task.createdAt;
      task.priority ||= "中";
      task.note ||= "";
      task.pomodoros ||= 0;
    });
    day.plans.forEach(plan => {
      plan.id ||= crypto.randomUUID().replaceAll("-", "");
      plan.status ||= "计划";
      plan.note ||= "";
      plan.updatedAt ||= new Date().toISOString();
    });
  });
  state.memos.forEach(memo => {
    memo.id ||= crypto.randomUUID().replaceAll("-", "");
    memo.title ||= "";
    memo.content ||= "";
    memo.createdAt ||= new Date().toISOString();
    memo.updatedAt ||= memo.createdAt;
  });
}

function getDay(date = currentDate) {
  let day = state.days.find(item => item.dateKey === date);
  if (!day) {
    day = { dateKey: date, updatedAt: new Date().toISOString(), tasks: [], plans: [], focusSessions: [], dailyNote: "", focusGoal: "", mood: "平稳" };
    state.days.push(day);
    state.days.sort((a, b) => b.dateKey.localeCompare(a.dateKey));
  }
  return day;
}

function setDate(date) {
  currentDate = date || todayKey();
  $("workDate").value = currentDate;
  getDay();
  renderToday();
}

function renderAll() {
  renderToday();
  renderMemos();
  renderHistory();
  updateUnreadUi();
}

function renderToday() {
  const day = getDay();
  const done = day.tasks.filter(task => task.completed).length;
  $("dateTitle").textContent = currentDate === todayKey() ? "今天" : formatDate(currentDate);
  $("taskTotal").textContent = day.tasks.length;
  $("taskDone").textContent = done;
  $("taskRate").textContent = day.tasks.length ? Math.round(done * 100 / day.tasks.length) + "%" : "0%";
  $("focusTotal").textContent = day.focusSessions.filter(s => s.kind === "Focus").length;
  $("focusGoal").value = day.focusGoal || "";
  $("mood").value = day.mood || "平稳";
  renderTasks(day);
  renderPlans(day);
  renderSessions(day);
  renderHistory();
}

function renderTasks(day) {
  const todo = day.tasks.filter(task => !task.completed);
  const done = day.tasks.filter(task => task.completed);
  $("todoTaskCount").textContent = `${todo.length} 条`;
  $("doneTaskCount").textContent = `${done.length} 条`;
  renderTaskGroup(day, todo, "todoTaskList", "还没有未完成任务。", false);
  renderTaskGroup(day, done, "doneTaskList", "还没有已完成任务。", true);
}

function renderTaskGroup(day, tasks, listId, emptyText, completedGroup) {
  $(listId).innerHTML = tasks.length ? "" : `<div class="empty">${emptyText}</div>`;
  tasks.forEach(task => {
    const node = div("item");
    const actionText = completedGroup ? "移回未完成" : "完成";
    node.innerHTML = `
      <div class="item-title"><button data-act="toggle" class="${completedGroup ? "" : "primary"} small">${actionText}</button><span>${escapeHtml(task.title)}</span></div>
      <div class="item-meta">优先级：${escapeHtml(task.priority || "中")} · 番茄 ${task.pomodoros || 0}${task.note ? " · " + escapeHtml(task.note) : ""}</div>
      <div class="item-actions"><button data-act="note">备注</button><button data-act="focus">番茄+1</button><button data-act="del" class="danger">删除</button></div>`;
    node.querySelector('[data-act="toggle"]').onclick = () => { task.completed = !completedGroup; touchTask(task); touchDay(day); saveAndSync(); renderToday(); };
    node.querySelector('[data-act="note"]').onclick = () => editText("任务备注", task.note || "", value => { task.note = value; touchTask(task); touchDay(day); saveAndSync(); renderToday(); });
    node.querySelector('[data-act="focus"]').onclick = () => { task.pomodoros = (task.pomodoros || 0) + 1; touchTask(task); touchDay(day); saveAndSync(); renderToday(); };
    node.querySelector('[data-act="del"]').onclick = () => { day.tasks = day.tasks.filter(item => item.id !== task.id); touchDay(day); saveAndSync(); renderToday(); };
    $(listId).appendChild(node);
  });
}

function renderPlans(day) {
  $("planList").innerHTML = day.plans.length ? "" : `<div class="empty">还没有计划。</div>`;
  day.plans.forEach(plan => {
    const node = div("item");
    node.innerHTML = `<div class="item-title"><span>${escapeHtml(plan.startTime || "09:00")} - ${escapeHtml(plan.endTime || "10:00")}</span><span>${escapeHtml(plan.content)}</span></div>
      <div class="item-meta">状态：${escapeHtml(plan.status || "计划")}${plan.note ? " · " + escapeHtml(plan.note) : ""}</div>
      <div class="item-actions"><button data-act="status">切状态</button><button data-act="note">备注</button><button data-act="del" class="danger">删除</button></div>`;
    node.querySelector('[data-act="status"]').onclick = () => {
      const values = ["计划", "进行中", "完成", "调整"];
      plan.status = values[(values.indexOf(plan.status) + 1) % values.length];
      touchPlan(plan);
      touchDay(day);
      syncLinkedTask(plan);
      saveAndSync();
      renderToday();
    };
    node.querySelector('[data-act="note"]').onclick = () => editText("计划备注", plan.note || "", value => { plan.note = value; touchPlan(plan); touchDay(day); saveAndSync(); renderToday(); });
    node.querySelector('[data-act="del"]').onclick = () => { day.plans = day.plans.filter(item => item.id !== plan.id); touchDay(day); saveAndSync(); renderToday(); };
    $("planList").appendChild(node);
  });
}

function addTask() {
  const title = $("taskInput").value.trim();
  if (!title) return;
  const day = getDay();
  day.tasks.push({ id: crypto.randomUUID().replaceAll("-", ""), title, priority: $("taskPriority").value, note: "", completed: false, pomodoros: 0, createdAt: new Date().toISOString(), updatedAt: new Date().toISOString() });
  touchDay(day);
  $("taskInput").value = "";
  saveAndSync();
  renderToday();
}

function addPlan() {
  const content = $("planContent").value.trim();
  if (!content) return;
  const plan = { id: crypto.randomUUID().replaceAll("-", ""), startTime: $("planStart").value, endTime: $("planEnd").value, timeRange: `${$("planStart").value}-${$("planEnd").value}`, content, status: $("planStatus").value, note: "", linkedTaskId: "", updatedAt: new Date().toISOString() };
  const day = getDay();
  day.plans.push(plan);
  touchDay(day);
  syncLinkedTask(plan);
  $("planContent").value = "";
  saveAndSync();
  renderToday();
}

function syncLinkedTask(plan) {
  const day = getDay();
  let task = day.tasks.find(item => item.id === plan.linkedTaskId) || day.tasks.find(item => item.title === plan.content);
  if (!task) {
    task = { id: crypto.randomUUID().replaceAll("-", ""), title: plan.content, priority: "中", note: `来自一日计划表：${plan.timeRange}`, completed: plan.status === "完成", pomodoros: 0, createdAt: new Date().toISOString(), updatedAt: new Date().toISOString() };
    day.tasks.push(task);
  }
  task.completed = plan.status === "完成";
  touchTask(task);
  plan.linkedTaskId = task.id;
}

function carryYesterday() {
  const prev = getExistingDay(addDays(currentDate, -1));
  if (!prev) return toast("前一天没有记录。");
  const unfinished = prev.tasks.filter(task => !task.completed);
  if (!unfinished.length) return toast("前一天没有未完成任务。");
  const day = getDay();
  unfinished.forEach(task => day.tasks.push({ ...task, id: crypto.randomUUID().replaceAll("-", ""), completed: false, note: task.note ? `从昨日带入：${task.note}` : "从昨日带入。", updatedAt: new Date().toISOString() }));
  touchDay(day);
  saveAndSync();
  renderToday();
}

function getExistingDay(date) { return state.days.find(item => item.dateKey === date); }

function touchDay(day = getDay()) { day.updatedAt = new Date().toISOString(); }
function touchTask(task) { task.updatedAt = new Date().toISOString(); }
function touchPlan(plan) { plan.updatedAt = new Date().toISOString(); }
function touchMemo(memo) { memo.updatedAt = new Date().toISOString(); }

function addMemo() {
  const title = $("memoTitle").value.trim();
  const content = $("memoContent").value.trim();
  if (!title && !content) return toast("先输入备忘标题或内容。");
  state.memos ||= [];
  state.memos.push({
    id: crypto.randomUUID().replaceAll("-", ""),
    title: title || "未命名备忘",
    content,
    createdAt: new Date().toISOString(),
    updatedAt: new Date().toISOString()
  });
  $("memoTitle").value = "";
  $("memoContent").value = "";
  saveAndSync();
  renderMemos();
}

function renderMemos() {
  if (!$("memoList")) return;
  state.memos ||= [];
  const query = ($("memoSearch")?.value || "").trim();
  const memos = state.memos
    .filter(memo => !query || `${memo.title || ""}\n${memo.content || ""}`.includes(query))
    .sort((a, b) => String(b.updatedAt || "").localeCompare(String(a.updatedAt || "")));

  $("memoList").innerHTML = memos.length ? "" : `<div class="empty">还没有备忘。</div>`;
  memos.forEach(memo => {
    const node = div("item memo-item");
    const preview = (memo.content || "").replace(/\s+/g, " ").trim();
    node.innerHTML = `
      <div class="item-title"><span>${escapeHtml(memo.title || "未命名备忘")}</span></div>
      <div class="item-meta">${escapeHtml(preview || "没有内容")}</div>
      <div class="item-meta">更新于 ${new Date(memo.updatedAt || memo.createdAt || Date.now()).toLocaleString()}</div>
      <div class="item-actions"><button data-act="edit">编辑</button><button data-act="del" class="danger">删除</button></div>`;
    node.querySelector('[data-act="edit"]').onclick = () => editMemo(memo);
    node.querySelector('[data-act="del"]').onclick = () => {
      if (!confirm("确定删除这条备忘吗？")) return;
      state.memos = state.memos.filter(item => item.id !== memo.id);
      saveAndSync();
      renderMemos();
    };
    $("memoList").appendChild(node);
  });
}

function editMemo(memo) {
  openDialog("编辑备忘", `
    <input id="editMemoTitle" value="${escapeAttr(memo.title || "")}" placeholder="备忘标题">
    <textarea id="editMemoContent" rows="8" placeholder="备忘内容">${escapeHtml(memo.content || "")}</textarea>
    <button id="saveMemoEdit" class="wide primary">保存</button>`);
  $("saveMemoEdit").onclick = () => {
    memo.title = $("editMemoTitle").value.trim() || "未命名备忘";
    memo.content = $("editMemoContent").value;
    touchMemo(memo);
    saveAndSync();
    renderMemos();
    closeDialog();
  };
}

function buildTimeOptions() {
  const values = [];
  for (let minutes = 0; minutes < 24 * 60; minutes += 10) values.push(`${String(Math.floor(minutes / 60)).padStart(2, "0")}:${String(minutes % 60).padStart(2, "0")}`);
  ["planStart", "planEnd"].forEach(id => $(id).innerHTML = values.map(v => `<option>${v}</option>`).join(""));
  $("planStart").value = "09:00";
  $("planEnd").value = "10:00";
}

function saveAndSync() {
  persist();
  if (settings.token) debounceSync();
}

let syncHandle = null;
function debounceSync() {
  clearTimeout(syncHandle);
  syncHandle = setTimeout(() => syncMerge(true), 650);
}

function persist() {
  settings.state = state;
  settings.unread = unread;
  store.save(settings);
}

async function syncMerge(silent) {
  if (!settings.token) return;
  try {
    const result = await api("/api/sync", { method: "POST", headers: jsonHeaders(), body: JSON.stringify({ state }) });
    state = result.state || state;
    normalizeState();
    persist();
    renderAll();
    $("syncStatus").textContent = "合并同步完成：" + new Date().toLocaleTimeString();
  } catch (error) { if (!silent) toast(error.message); }
}

async function uploadState(silent) {
  if (!settings.token) return;
  try {
    await api("/api/state", { method: "POST", headers: jsonHeaders(), body: JSON.stringify({ state }) });
    $("syncStatus").textContent = "本机数据已上传。";
  } catch (error) { if (!silent) toast(error.message); }
}

async function downloadState() {
  if (!settings.token) return;
  try {
    const result = await api("/api/state", { headers: headers() });
    state = result.state || state;
    normalizeState();
    persist();
    renderAll();
  } catch (error) { toast(error.message); }
}

function startCloudPull() {
  stopCloudPull();
  cloudPullTimer = setInterval(() => syncMerge(true), 25000);
}

function stopCloudPull() {
  if (cloudPullTimer) clearInterval(cloudPullTimer);
  cloudPullTimer = null;
}

async function loadFriends(silent) {
  if (!settings.token) return;
  try {
    const [friends, groups] = await Promise.all([api("/api/friends", { headers: headers() }), api("/api/groups", { headers: headers() })]);
    targets = [
      ...groups.map(g => ({ kind: "group", id: g.id, title: g.name, detail: `${g.members.length} 位成员`, raw: g })),
      ...friends.map(f => ({ kind: "friend", id: f.userName, title: f.remark || f.nickname || f.userName, detail: f.specialAttention ? "特别关注" : "好友", raw: f }))
    ];
    renderTargets();
    $("friendStatus").textContent = `共有 ${friends.length} 位好友，${groups.length} 个群聊。`;
  } catch (error) { if (!silent) toast(error.message); $("friendStatus").textContent = "好友刷新失败：" + error.message; }
}

function renderTargets() {
  $("friendList").innerHTML = targets.length ? "" : `<div class="empty">暂无好友或群聊。</div>`;
  targets.forEach(target => {
    const key = targetKey(target);
    const node = div("target" + (selectedTarget && targetKey(selectedTarget) === key ? " active" : ""));
    const avatar = target.raw.avatarData ? `<img src="${target.raw.avatarData}" alt="">` : escapeHtml(target.title[0] || "?");
    node.innerHTML = `<div class="avatar">${avatar}</div><div class="target-main"><strong>${escapeHtml(target.title)}</strong><span>${escapeHtml(target.detail)}${unread[key] ? ` · ${unread[key]} 条新消息` : ""}</span></div><button class="small ghost" data-act="manage">管理</button>`;
    node.onclick = () => selectTarget(target);
    node.querySelector('[data-act="manage"]').onclick = event => {
      event.stopPropagation();
      manageTarget(target);
    };
    $("friendList").appendChild(node);
  });
}

async function selectTarget(target) {
  selectedTarget = target;
  delete unread[targetKey(target)];
  persist();
  updateUnreadUi();
  renderTargets();
  $("chatPanel").classList.remove("hidden");
  $("chatTitle").textContent = target.kind === "group" ? `群聊：${target.title}` : `和 ${target.title} 聊天`;
  await loadMessages(target);
}

async function loadMessages(target) {
  try {
    const path = target.kind === "group" ? `/api/groups/${encodeURIComponent(target.id)}/messages?limit=120` : `/api/messages/${encodeURIComponent(target.id)}?limit=120`;
    const messages = await api(path, { headers: headers() });
    renderMessages(messages);
  } catch (error) { toast(error.message); }
}

function renderMessages(messages) {
  const box = $("messageList");
  box.innerHTML = messages.length ? "" : `<div class="empty">暂无聊天记录。</div>`;
  messages.forEach(message => {
    const mine = message.fromUserName === settings.userName;
    const node = div("message" + (mine ? " mine" : ""));
    const name = mine ? "我" : (message.fromDisplayName || message.fromUserName);
    let body = escapeHtml(message.text || "");
    if (message.messageType === "image") body = `<img src="${message.imageData}" alt="图片" onclick="window.open('${message.imageData}','_blank')"><div><a download="${escapeAttr(message.fileName || "image.png")}" href="${message.imageData}">下载图片</a></div>`;
    if (message.messageType === "video") body = `<video src="${message.imageData}" controls></video><div><a download="${escapeAttr(message.fileName || "video.mp4")}" href="${message.imageData}">下载视频</a></div>`;
    if (message.messageType === "call") {
      const url = extractUrl(message.text || "");
      body = `${escapeHtml(message.text || "")}${url ? `<div><a href="${url}" target="_blank">加入通话</a></div>` : ""}`;
    }
    node.innerHTML = `<div class="name">${escapeHtml(name)}</div>${body}<div class="time">${new Date(message.sentAt).toLocaleString()}</div><button class="small ghost" data-act="message">操作</button>`;
    node.querySelector('[data-act="message"]').onclick = () => manageMessage(message);
    box.appendChild(node);
  });
  box.scrollTop = box.scrollHeight;
}

async function sendTextMessage() {
  if (!selectedTarget) return toast("请先选择好友或群聊。");
  const text = $("messageInput").value.trim();
  if (!text) return;
  $("messageInput").value = "";
  addPending(text);
  try {
    await sendPayload(text, "text", "", "");
    await loadMessages(selectedTarget);
  } catch (error) { toast("未发送成功：" + error.message); }
}

async function sendMedia(type, file) {
  if (!file || !selectedTarget) return;
  const limit = type === "video" ? 80 * 1024 * 1024 : 12 * 1024 * 1024;
  if (file.size > limit) return toast(type === "video" ? "视频不能超过 80MB。" : "图片不能超过 12MB。");
  addPending(`正在上传${type === "video" ? "视频" : "图片"}：${file.name}`);
  try {
    const upload = await uploadMedia(file, type);
    await sendPayload(file.name, type, upload.url, upload.fileName);
    await loadMessages(selectedTarget);
  } catch (error) { toast("媒体发送失败：" + error.message); }
}

async function uploadMedia(file, type) {
  const res = await fetch(API + "/api/media", {
    method: "POST",
    headers: { ...headers(), "X-Media-Type": type, "X-File-Name": encodeURIComponent(file.name), "Content-Type": file.type || "application/octet-stream" },
    body: file
  });
  if (!res.ok) throw new Error((await res.json().catch(() => ({}))).message || `上传失败：${res.status}`);
  return res.json();
}

async function sendPayload(text, messageType, imageData, fileName) {
  if (selectedTarget.kind === "group") {
    return api(`/api/groups/${encodeURIComponent(selectedTarget.id)}/messages`, { method: "POST", headers: jsonHeaders(), body: JSON.stringify({ text, messageType, imageData, fileName }) });
  }
  return api("/api/messages", { method: "POST", headers: jsonHeaders(), body: JSON.stringify({ friendUserName: selectedTarget.id, text, messageType, imageData, fileName }) });
}

async function startCall(mode) {
  if (!selectedTarget || selectedTarget.kind !== "friend") return toast("请先选择一位好友。");
  const room = crypto.randomUUID().replaceAll("-", "");
  const invite = `${location.origin}/call/${room}?mode=${mode}&caller=0&name=${encodeURIComponent(settings.userName || "mobile")}`;
  const caller = `${location.origin}/call/${room}?mode=${mode}&caller=1&name=${encodeURIComponent(settings.userName || "mobile")}`;
  await sendPayload(`发起了${mode === "video" ? "视频" : "语音"}通话邀请\n${invite}`, "call", "", mode);
  window.open(caller, "_blank");
  await loadMessages(selectedTarget);
}

function addPending(text) {
  const node = div("message mine");
  node.innerHTML = `<div class="name">我</div>${escapeHtml(text)}<div class="time">刚刚 · 发送中</div>`;
  $("messageList").appendChild(node);
  $("messageList").scrollTop = $("messageList").scrollHeight;
}

function startPolling() {
  stopPolling();
  pollTimer = setInterval(pollMessages, 8000);
}
function stopPolling() { if (pollTimer) clearInterval(pollTimer); }

async function pollMessages() {
  if (!settings.token || !targets.length) return;
  for (const target of targets) {
    try {
      const path = target.kind === "group" ? `/api/groups/${encodeURIComponent(target.id)}/messages/latest` : `/api/messages/${encodeURIComponent(target.id)}/latest`;
      const last = await api(path, { headers: headers() });
      if (!last.hasMessage) continue;
      const key = targetKey(target);
      if (!settings.lastIds) settings.lastIds = {};
      const old = settings.lastIds[key];
      settings.lastIds[key] = last.id;
      if (old && old !== last.id && last.fromUserName !== settings.userName) {
        if (!selectedTarget || targetKey(selectedTarget) !== key || !$("page-friends").classList.contains("active")) {
          unread[key] = (unread[key] || 0) + 1;
        } else {
          await loadMessages(target);
        }
      }
    } catch {}
  }
  persist();
  updateUnreadUi();
  renderTargets();
}

function updateUnreadUi() {
  const total = Object.values(unread).reduce((a, b) => a + b, 0);
  $("friendBadge").textContent = total;
  $("friendBadge").classList.toggle("hidden", total === 0);
  $("navFriendDot").classList.toggle("hidden", total === 0);
}

function manageTarget(target) {
  if (target.kind === "group") {
    openDialog("群聊管理", `<p>${escapeHtml(target.title)}</p><button id="inviteGroupMember" class="wide primary">邀请好友入群</button>`);
    $("inviteGroupMember").onclick = () => inviteMoreToGroup(target);
    return;
  }

  openDialog("好友管理", `
    <p><strong>${escapeHtml(target.title)}</strong></p>
    <button id="editRemark" class="wide primary">修改备注</button>
    <button id="toggleSpecial" class="wide ghost">${target.raw.specialAttention ? "取消特别关注" : "特别关注"}</button>
    <button id="createGroupWithFriend" class="wide ghost">添加群聊</button>
    <button id="deleteFriend" class="wide danger">删除好友</button>`);

  $("editRemark").onclick = () => editText("修改备注", target.raw.remark || "", async value => {
    await api(`/api/friends/${encodeURIComponent(target.id)}/profile`, { method: "POST", headers: jsonHeaders(), body: JSON.stringify({ remark: value.trim(), specialAttention: target.raw.specialAttention }) });
    await loadFriends(true);
  });

  $("toggleSpecial").onclick = async () => {
    await api(`/api/friends/${encodeURIComponent(target.id)}/profile`, { method: "POST", headers: jsonHeaders(), body: JSON.stringify({ remark: target.raw.remark || "", specialAttention: !target.raw.specialAttention }) });
    await loadFriends(true);
    closeDialog();
  };

  $("createGroupWithFriend").onclick = () => createGroupWithFriend(target);
  $("deleteFriend").onclick = async () => {
    if (!confirm("确定删除这个好友吗？")) return;
    await api(`/api/friends/${encodeURIComponent(target.id)}`, { method: "DELETE", headers: headers() });
    selectedTarget = null;
    $("chatPanel").classList.add("hidden");
    await loadFriends(true);
    closeDialog();
  };
}

function createGroupWithFriend(target) {
  const friendTargets = targets.filter(item => item.kind === "friend" && item.id !== target.id);
  const options = friendTargets.map(item => `<label class="check-line"><input type="checkbox" value="${escapeAttr(item.id)}"> ${escapeHtml(item.title)}</label>`).join("") || `<div class="empty">没有其他好友可选。</div>`;
  openDialog("添加群聊", `<input id="groupName" placeholder="群聊名称" value="${escapeAttr(target.title)}的群聊"><div class="list">${options}</div><button id="createGroupNow" class="wide primary">发送邀请</button>`);
  $("createGroupNow").onclick = async () => {
    const checked = [...document.querySelectorAll("#dialogBody input[type=checkbox]:checked")].map(input => input.value);
    await api("/api/groups", { method: "POST", headers: jsonHeaders(), body: JSON.stringify({ name: $("groupName").value.trim() || "新的群聊", memberUserNames: [target.id, ...checked] }) });
    toast("群聊邀请已发送。");
    await loadFriends(true);
    closeDialog();
  };
}

function inviteMoreToGroup(target) {
  const groupMembers = new Set(target.raw.members || []);
  const candidates = targets.filter(item => item.kind === "friend" && !groupMembers.has(item.id));
  const options = candidates.map(item => `<label class="check-line"><input type="checkbox" value="${escapeAttr(item.id)}"> ${escapeHtml(item.title)}</label>`).join("") || `<div class="empty">没有可邀请的好友。</div>`;
  openDialog("邀请好友入群", `<div class="list">${options}</div><button id="inviteGroupNow" class="wide primary">发送邀请</button>`);
  $("inviteGroupNow").onclick = async () => {
    const checked = [...document.querySelectorAll("#dialogBody input[type=checkbox]:checked")].map(input => input.value);
    if (!checked.length) return toast("请选择好友。");
    await api(`/api/groups/${encodeURIComponent(target.id)}/members`, { method: "POST", headers: jsonHeaders(), body: JSON.stringify({ memberUserNames: checked }) });
    toast("群聊邀请已发送。");
    await loadFriends(true);
    closeDialog();
  };
}

function manageMessage(message) {
  openDialog("消息操作", `
    <button id="copyMessage" class="wide primary">复制</button>
    <button id="quoteMessage" class="wide ghost">引用</button>
    <button id="deleteMessage" class="wide ghost">删除</button>
    ${message.fromUserName === settings.userName ? `<button id="revokeMessage" class="wide danger">撤回</button>` : ""}`);

  $("copyMessage").onclick = async () => {
    await navigator.clipboard?.writeText(message.text || "");
    toast("已复制。");
    closeDialog();
  };
  $("quoteMessage").onclick = () => {
    $("messageInput").value = `引用 ${message.fromDisplayName || message.fromUserName}：${message.text || ""}\n`;
    closeDialog();
    $("messageInput").focus();
  };
  $("deleteMessage").onclick = () => applyMessageAction(message, "delete");
  if ($("revokeMessage")) $("revokeMessage").onclick = () => applyMessageAction(message, "revoke");
}

async function applyMessageAction(message, action) {
  if (!selectedTarget) return;
  const route = selectedTarget.kind === "group"
    ? `/api/groups/${encodeURIComponent(selectedTarget.id)}/messages/actions`
    : `/api/messages/${encodeURIComponent(selectedTarget.id)}/actions`;
  await api(route, { method: "POST", headers: jsonHeaders(), body: JSON.stringify({ messageId: message.id, action }) });
  closeDialog();
  await loadMessages(selectedTarget);
}

async function checkMobileUpdate(silent) {
  try {
    const update = await api(`/api/update?currentVersion=${encodeURIComponent(MOBILE_VERSION)}&platform=android`);
    latestUpdate = update;
    $("mobileUpdateDot").classList.toggle("hidden", !update.hasUpdate);
    $("updateStatus").textContent = update.hasUpdate
      ? `发现新版 ${update.latestVersion}：${update.notes}`
      : `当前已是最新版 ${MOBILE_VERSION}。`;
    if (update.hasUpdate && !silent) {
      openDialog("发现更新", `<p>${escapeHtml(update.notes || "")}</p><button id="downloadApkNow" class="wide primary">下载 APK 更新</button>`);
      $("downloadApkNow").onclick = downloadMobileUpdate;
    }
  } catch (error) {
    $("updateStatus").textContent = "检查更新失败：" + error.message;
    if (!silent) toast(error.message);
  }
}

function downloadMobileUpdate() {
  if (!latestUpdate?.downloadUrl) return toast("暂时没有可下载的 APK。");
  $("updateStatus").textContent = "正在交给系统下载 APK，请在下载完成后打开安装。";
  location.href = latestUpdate.downloadUrl;
}

function showFriendSearch() {
  openDialog("搜索好友", `<input id="searchText" placeholder="输入账号"><button id="doSearch" class="wide primary">搜索</button><div id="searchResults" class="list"></div>`);
  $("doSearch").onclick = async () => {
    const query = $("searchText").value.trim();
    if (!query) return;
    const results = await api(`/api/friends/search?query=${encodeURIComponent(query)}`, { headers: headers() });
    $("searchResults").innerHTML = results.map(r => `<div class="item"><strong>${escapeHtml(r.nickname || r.userName)}</strong><div class="item-meta">${escapeHtml(r.userName)}</div><button data-user="${escapeAttr(r.userName)}" class="wide ghost">${r.isFriend ? "已是好友" : r.hasPendingRequest ? "已申请" : "添加好友"}</button></div>`).join("");
    $("searchResults").querySelectorAll("button[data-user]").forEach(button => button.onclick = async () => {
      await api("/api/friends", { method: "POST", headers: jsonHeaders(), body: JSON.stringify({ userName: button.dataset.user }) });
      toast("好友申请已发送。");
    });
  };
}

async function showRequests() {
  openDialog("好友申请", `<div id="requestList" class="list">加载中...</div>`);
  try {
    const [friends, groups] = await Promise.all([api("/api/friend-requests", { headers: headers() }), api("/api/group-invitations", { headers: headers() })]);
    const html = [
      ...friends.map(r => `<div class="item"><strong>${escapeHtml(r.fromUserName)} 请求添加好友</strong><div class="item-actions"><button data-kind="friend" data-id="${r.id}" data-accept="1">同意</button><button data-kind="friend" data-id="${r.id}" data-accept="0">拒绝</button></div></div>`),
      ...groups.map(r => `<div class="item"><strong>${escapeHtml(r.fromUserName)} 邀请你加入 ${escapeHtml(r.groupName)}</strong><div class="item-actions"><button data-kind="group" data-id="${r.id}" data-accept="1">同意</button><button data-kind="group" data-id="${r.id}" data-accept="0">拒绝</button></div></div>`)
    ].join("") || `<div class="empty">暂无申请。</div>`;
    $("requestList").innerHTML = html;
    $("requestList").querySelectorAll("button[data-id]").forEach(button => button.onclick = async () => {
      const route = button.dataset.kind === "friend" ? "/api/friend-requests/respond" : "/api/group-invitations/respond";
      await api(route, { method: "POST", headers: jsonHeaders(), body: JSON.stringify({ requestId: button.dataset.id, invitationId: button.dataset.id, accept: button.dataset.accept === "1" }) });
      toast("已处理。");
      await loadFriends(true);
      closeDialog();
    });
  } catch (error) { $("requestList").textContent = error.message; }
}

function renderHistory() {
  const query = ($("historySearch")?.value || "").trim();
  const days = state.days.filter(day => JSON.stringify(day).includes(query)).sort((a, b) => b.dateKey.localeCompare(a.dateKey));
  $("historyList").innerHTML = days.map(day => `<div class="item"><strong>${formatDate(day.dateKey)}</strong><div class="item-meta">${day.tasks.filter(t => t.completed).length}/${day.tasks.length} 已完成 · 番茄 ${day.focusSessions.length}</div></div>`).join("") || `<div class="empty">暂无历史。</div>`;
}

function makeSummary() {
  const day = getDay();
  const lines = [formatDate(day.dateKey), `状态：${day.mood || "平稳"}`, `今日重点：${day.focusGoal || "未填写"}`, "", ...day.tasks.map(t => `${t.completed ? "已完成" : "待推进"}：${t.title}`)];
  $("summaryBox").value = lines.join("\n");
}

function renderSessions(day) {
  if (!$("sessionList")) return;
  const sessions = [...(day.focusSessions || [])].reverse().slice(0, 20);
  $("sessionList").innerHTML = sessions.length ? sessions.map(session => {
    const kind = session.kind === "ShortBreak" ? "短休息" : session.kind === "LongBreak" ? "长休息" : "专注";
    return `<div class="item"><strong>${kind} · ${session.minutes || 0} 分钟</strong><div class="item-meta">${new Date(session.startedAt).toLocaleString()}${session.taskTitle ? " · " + escapeHtml(session.taskTitle) : ""}</div></div>`;
  }).join("") : `<div class="empty">今天还没有番茄记录。</div>`;
}

function setTimerMode(kind, minutes) {
  timer.kind = kind;
  timer.base = minutes * 60;
  timer.seconds = timer.base;
  pauseTimer();
  renderTimer();
  $("focusMode").className = kind === "Focus" ? "primary" : "ghost";
  $("shortBreakMode").className = kind === "ShortBreak" ? "primary" : "ghost";
  $("longBreakMode").className = kind === "LongBreak" ? "primary" : "ghost";
}

function startTimer() {
  if (timer.running) return;
  timer.running = true;
  timer.id = setInterval(() => {
    timer.seconds--;
    if (timer.seconds <= 0) {
      const day = getDay();
      day.focusSessions.push({ startedAt: new Date(Date.now() - timer.base * 1000).toISOString(), endedAt: new Date().toISOString(), minutes: Math.round(timer.base / 60), taskId: "", taskTitle: "", kind: timer.kind });
      touchDay(day);
      resetTimer();
      saveAndSync();
      renderToday();
      toast(timer.kind === "Focus" ? "一个番茄钟完成。" : "休息完成。");
    }
    renderTimer();
  }, 1000);
}
function pauseTimer() { timer.running = false; clearInterval(timer.id); renderTimer(); }
function resetTimer() { pauseTimer(); timer.seconds = timer.base; renderTimer(); }
function renderTimer() { $("timerText").textContent = `${String(Math.floor(timer.seconds / 60)).padStart(2, "0")}:${String(timer.seconds % 60).padStart(2, "0")}`; }

function todayKey() { return new Date().toISOString().slice(0, 10); }
function addDays(key, delta) { const d = new Date(key + "T00:00:00"); d.setDate(d.getDate() + delta); return d.toISOString().slice(0, 10); }
function formatDate(key) { return new Date(key + "T00:00:00").toLocaleDateString("zh-CN", { year: "numeric", month: "long", day: "numeric", weekday: "long" }); }
function targetKey(t) { return `${t.kind}:${t.id}`; }
function div(cls) { const el = document.createElement("div"); el.className = cls; return el; }
function escapeHtml(v) { return String(v ?? "").replace(/[&<>"']/g, ch => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[ch])); }
function escapeAttr(v) { return escapeHtml(v).replace(/"/g, "&quot;"); }
function extractUrl(text) { return (text.match(/https?:\/\/\S+/) || [""])[0].replace(/[，。,.]$/, ""); }
function toast(text) { alert(text); }
function openDialog(title, html) { $("dialogTitle").textContent = title; $("dialogBody").innerHTML = html; $("dialog").classList.remove("hidden"); }
function closeDialog() { $("dialog").classList.add("hidden"); }
function editText(title, value, done) {
  openDialog(title, `<textarea id="editText" rows="5">${escapeHtml(value)}</textarea><button id="editSave" class="wide primary">保存</button>`);
  $("editSave").onclick = async () => {
    try {
      await done($("editText").value);
      closeDialog();
    } catch (error) {
      toast(error.message);
    }
  };
}
function fileToDataUrl(file, max) {
  if (file.size > max) throw new Error("文件太大。");
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result);
    reader.onerror = reject;
    reader.readAsDataURL(file);
  });
}
