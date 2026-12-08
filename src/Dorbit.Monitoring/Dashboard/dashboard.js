"use strict";
const $ = id => document.getElementById(id);
const esc = value => String(value ?? "").replace(/[&<>"']/g, c => ({"&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;"}[c]));
const numbers = new Intl.NumberFormat("fa-IR");
const fmt = value => numbers.format(value ?? 0);
const when = value => value ? new Date(value).toLocaleString("fa-IR", {month:"short",day:"numeric",hour:"2-digit",minute:"2-digit",second:"2-digit"}) : "—";
const labels = {Queued:"منتظر ارسال",Processing:"در حال ارسال",Delivered:"موفق",Failed:"ناموفق",PartialFailure:"موفقیت جزئی",Interrupted:"متوقف‌شده",Pending:"در انتظار",Sending:"در حال ارسال",RetryScheduled:"در انتظار تلاش مجدد",Skipped:"غیرفعال؛ رد شد",Running:"در حال بررسی",Success:"بررسی موفق",Timeout:"پایان مهلت",Stopped:"متوقف",Healthy:"اعتبار کافی",Suppressed:"مهار هشدار تکراری"};
const tone = status => ["Delivered","Success","Healthy"].includes(status) ? "good" : ["Failed","PartialFailure","Interrupted","Timeout"].includes(status) ? "bad" : ["Processing","Sending","Running"].includes(status) ? "working" : ["Queued","RetryScheduled","Suppressed"].includes(status) ? "pending" : "neutral";
const badge = status => `<span class="chip ${tone(status)}">${esc(labels[status] || status)}</span>`;
const names = {http:"HTTP",slack:"Slack",email:"Email"};
let csrf = "", snapshot = null, page = 1, tab = "overview", poll = null, loading = false, currentDetail = null, lastDetail = "";
let optionsInitialized = false, resultIds = {};
const tabs = {overview:["نمای کلی","وضعیت ارسال پیام‌ها و سرویس‌های شما، همین حالا."],tests:["آزمایش ارسال","مسیر ارسال را با ورودی دلخواه و مقصدهای واقعی بررسی کنید."],queue:["صف و تاریخچه","هر پیام، هر مقصد و تمام تلاش‌های ارسال در یک جا."],services:["سرویس‌های پس‌زمینه","زمان‌بندی و نتیجهٔ آخرین اجرای بررسی‌های خودکار."]};

tabs.keys = ["کلیدهای API", "ساخت، مشاهده و لغو دسترسی سرویس‌ها."];
async function renderKeys() {
  const keys = await api("/api-keys");
  if ($("app-view").hidden) return;
  $("keys-list").innerHTML = `<table><thead><tr><th>نام</th><th>مجوزها</th><th>ساخت</th><th>انقضا</th><th>وضعیت</th><th class="key-actions"><span class="sr-only">عملیات</span></th></tr></thead><tbody>${keys.map(k => `<tr><td>${esc(k.name)}</td><td>${esc(k.permissions.join(", "))}</td><td>${when(k.createdAt)}</td><td>${when(k.expiresAt)}</td><td>${k.revokedAt ? "لغوشده" : new Date(k.expiresAt) <= new Date() ? "منقضی" : "فعال"}</td><td class="key-actions">${!k.revokedAt && new Date(k.expiresAt) > new Date() ? `<button class="revoke-button" data-revoke="${esc(k.id)}">لغو دسترسی</button>` : ""}</td></tr>`).join("")}</tbody></table>`;
}
$("key-form").addEventListener("submit", async event => {
  event.preventDefault();
  const button = event.submitter;
  button.disabled = true;
  $("key-token").value = "";
  $("key-token-row").hidden = true;
  try {
    const result = await api("/api-keys", {name:$("key-name").value, permissions:$("key-permissions").value.split(",").map(x => x.trim()).filter(Boolean), days:Number($("key-days").value)});
    $("key-token").value = result.token;
    $("key-token-row").hidden = false;
    $("key-result").textContent = "کلید ساخته شد؛ توکن را کپی و در محل امن نگهداری کنید.";
    await renderKeys();
  } catch (error) { $("key-result").textContent = error.message; }
  finally { button.disabled = false; }
});
$("copy-key-token").addEventListener("click", async () => {
  const input = $("key-token");
  if (!input.value) return;
  try {
    if (navigator.clipboard?.writeText) await navigator.clipboard.writeText(input.value);
    else {
      input.focus();
      input.select();
      if (!document.execCommand("copy")) throw new Error("Copy failed");
    }
    $("key-result").textContent = "توکن کپی شد؛ آن را در محل امن نگهداری کنید.";
  } catch {
    input.focus();
    input.select();
    $("key-result").textContent = "کپی خودکار انجام نشد؛ توکن انتخاب شده را با Ctrl+C کپی کنید.";
  }
});
$("keys-list").addEventListener("click", async event => {
  const button = event.target.closest("[data-revoke]");
  if (!button || !confirm("دسترسی این کلید لغو شود؟")) return;
  button.disabled = true;
  try { await api(`/api-keys/${encodeURIComponent(button.dataset.revoke)}/revoke`, {}); await renderKeys(); }
  catch (error) { $("key-result").textContent = error.message; button.disabled = false; }
});
async function api(path, body) {
  const response = await fetch(`/api/dashboard${path}`, {method:body === undefined ? "GET" : "POST",credentials:"same-origin",cache:"no-store",headers:body === undefined ? {} : {"Content-Type":"application/json","X-CSRF-TOKEN":csrf},body:body === undefined ? undefined : JSON.stringify(body)});
  let data = null;
  const text = await response.text();
  try { data = text ? JSON.parse(text) : null; } catch { /* Proxy/framework errors may be plain text. */ }
  if (!response.ok) {
    if (response.status === 401 && path !== "/login") showLogin();
    throw new Error(data?.error || (response.status === 401 ? "جلسهٔ ورود پایان یافته؛ دوباره وارد شوید." : response.status === 429 ? "تعداد تلاش‌های ورود زیاد است؛ یک دقیقه صبر کنید." : `درخواست انجام نشد (${response.status}).`));
  }
  return data;
}
async function session() {
  const state = await api("/session");
  csrf = state.csrfToken;
  return state;
}
function showLogin() {
  $("key-token").value = "";
  $("key-token-row").hidden = true;
  $("keys-list").replaceChildren();
  if (poll) clearInterval(poll);
  poll = null;
  snapshot = null;
  optionsInitialized = false;
  resultIds = {};
  currentDetail = null;
  if ($("detail-dialog").open) $("detail-dialog").close();
  $("app-view").hidden = true;
  $("login-view").hidden = false;
}
async function showApp(user) {
  $("login-view").hidden = true;
  $("app-view").hidden = false;
  $("current-user").textContent = user;
  await refresh();
  if (poll) clearInterval(poll);
  poll = setInterval(() => { if (!document.hidden) refresh(); }, 3000);
}
function openTab(name) {
  if (!tabs[name]) return;
  tab = name;
  document.querySelectorAll(".tab-panel").forEach(panel => panel.hidden = panel.id !== `tab-${name}`);
  document.querySelectorAll("[data-tab]").forEach(button => button.classList.toggle("active", button.dataset.tab === name));
  $("page-title").textContent = tabs[name][0];
  $("page-description").textContent = tabs[name][1];
  $("breadcrumb").textContent = tabs[name][0];
}
async function refresh() {
  if (loading || $("app-view").hidden) return;
  loading = true;
  try {
    const state = await api("/state");
    if ($("app-view").hidden) return;
    snapshot = state;
    await renderKeys();
    render();
    $("connection").textContent = "متصل و به‌روز";
    $("connection").classList.remove("offline");
    $("global-error").hidden = true;
    $("updated-at").textContent = `آخرین دریافت: ${when(new Date())}`;
  } catch (error) {
    $("connection").textContent = "ارتباط برقرار نشد";
    $("connection").classList.add("offline");
    $("global-error").textContent = error.message;
    $("global-error").hidden = false;
  } finally { loading = false; }
}
function render() {
  const q = snapshot.queue;
  const stats = [["منتظر ارسال",q.waiting,"پیام در صف انتظار","☷",""],["در حال ارسال",q.processing,"پیام در حال پردازش","◌",""],["ارسال موفق",q.delivered,"تمام مقصدها موفق","✓","good"],["ارسال ناموفق",q.failed,"شامل موفقیت جزئی","!","bad"]];
  $("stats").innerHTML = stats.map(([title,count,note,icon,color]) => `<div class="stat ${color}"><div class="stat-top"><span>${title}</span><span class="stat-symbol">${icon}</span></div><strong>${fmt(count)}</strong><small>${note}</small></div>`).join("");
  $("nav-count").textContent = fmt(q.waiting + q.processing);
  $("flow").innerHTML = `<div class="flow-steps"><div class="flow-step"><b>${fmt(q.accepted)}</b><span>پذیرفته‌شده</span></div><div class="flow-step"><b>${fmt(q.delivered + q.failed)}</b><span>پایان‌یافته</span></div><div class="flow-step"><b>${fmt(q.rejected)}</b><span>ردشده؛ صف پر</span></div></div>`;
  $("capacity-value").textContent = `${fmt(q.waiting)} / ${fmt(q.capacity)}`;
  $("capacity-bar").max = q.capacity;
  $("capacity-bar").value = q.waiting;
  $("queue-note").textContent = `شروع این اجرا: ${when(q.startedAt)} · پردازش پیام‌ها به ترتیب صف`;
  $("provider-overview").innerHTML = snapshot.providers.map(p => `<div class="provider-row"><div class="provider-name"><span class="provider-logo">${esc((names[p.type] || p.type).slice(0,2))}</span><div><b>${esc(names[p.type] || p.type)}</b><small>${fmt(p.maxAttempts)} تلاش · مهلت ${esc(p.timeout)}</small></div></div><div><span class="chip ${p.enabled ? "good" : "neutral"}">${p.enabled ? "فعال" : "غیرفعال"}</span><button class="text-button" data-provider="${esc(p.type)}">تست</button></div></div>`).join("") || empty("هیچ providerی تعریف نشده است.");
  $("recent-table").innerHTML = table(q.items.slice(0,7));
  $("history-note").textContent = `تمام پیام‌های فعال و حداکثر ${fmt(q.historyLimit)} پیام پایان‌یافته؛ اطلاعات با ری‌استارت پاک می‌شود.`;
  renderQueue();
  if (!optionsInitialized) initOptions();
  renderServices();
  $("log-targets").textContent = `کنسول: ${snapshot.logging.consoleEnabled ? "فعال" : "غیرفعال"} · فایل: ${snapshot.logging.fileEnabled ? "فعال" : "غیرفعال"} · Seq: ${snapshot.logging.seqEnabled ? "فعال" : "غیرفعال"}`;
  for (const [resultId, id] of Object.entries(resultIds)) renderSendResult(resultId, id);
  renderDetail();
}
function empty(message) { return `<div class="empty-state"><div class="empty-icon">☷</div>${esc(message)}</div>`; }
function table(items) {
  if (!items.length) return empty("پیامی با این شرایط وجود ندارد. از بخش آزمایش ارسال، یک پیام تست بسازید.");
  return `<table><thead><tr><th>پیام / منبع</th><th>مقصدها</th><th>وضعیت</th><th>زمان ورود</th><th></th></tr></thead><tbody>${items.map(item => `<tr><td><div class="message-title" title="${esc(item.title)}">${esc(item.title)}${item.isTest ? '<span class="chip test-chip">تست</span>' : ""}</div><div class="source">${esc(item.source)}</div></td><td>${item.deliveries.map(d => `<span title="${esc(labels[d.status] || d.status)}">${esc(names[d.type] || d.type)}</span>`).join(" · ")}</td><td>${badge(item.status)}</td><td>${esc(when(item.createdAt))}</td><td><button class="detail-button" data-detail="${esc(item.id)}">جزئیات</button></td></tr>`).join("")}</tbody></table>`;
}
function renderQueue() {
  if (!snapshot) return;
  const query = $("queue-search").value.trim().toLowerCase();
  const filter = $("queue-filter").value;
  const items = snapshot.queue.items.filter(item => (filter === "all" || item.status === filter) && `${item.id} ${item.title} ${item.source} ${item.message}`.toLowerCase().includes(query));
  const pages = Math.max(1,Math.ceil(items.length / 25));
  page = Math.min(page,pages);
  $("queue-table").innerHTML = table(items.slice((page-1)*25,page*25));
  $("visible-count").textContent = `${fmt(items.length)} پیام`;
  $("page-indicator").textContent = `صفحهٔ ${fmt(page)} از ${fmt(pages)}`;
  $("previous-page").disabled = page <= 1;
  $("next-page").disabled = page >= pages;
}
function initOptions() {
  $("provider-options").innerHTML = snapshot.providers.map(p => `<label class="provider-option"><input type="checkbox" name="provider" value="${esc(p.type)}" ${p.enabled ? "checked" : ""}><span>${esc(names[p.type] || p.type)}${!p.enabled ? " <small>غیرفعال</small>" : ""}</span></label>`).join("");
  $("grafana-targets").textContent = `مقصدها طبق تنظیمات Grafana: ${(snapshot.grafanaTypes || []).map(x => names[x] || x).join("، ") || "providerهای فعال"}`;
  const checks = snapshot.checks.filter(x => x.canSimulate);
  $("credit-check").innerHTML = checks.map(c => `<option value="${c.index}">${esc(c.type)} · ${fmt(c.index+1)}${c.enabled ? "" : " (غیرفعال)"}</option>`).join("");
  $("credit-form").querySelector("button[type=submit]").disabled = !checks.length;
  optionsInitialized = true;
  creditSettings();
}
function creditSettings() {
  const check = snapshot?.checks.find(c => c.index === Number($("credit-check").value) && c.canSimulate);
  $("credit-settings").textContent = check ? `آستانه: ${fmt(Number(check.threshold))} پیامک · یادآوری: ${check.reminderInterval} · مقصدها: ${(check.types || []).map(x => names[x] || x).join("، ")} · ساعت تست مستقل از سرویس اصلی است.` : "بررسی MeliPayamakCredit در تنظیمات تعریف نشده است.";
}
function renderServices() {
  $("services-list").innerHTML = snapshot.checks.map(c => `<section class="card service-card"><div class="service-top"><h2>${esc(c.type)}</h2><span class="chip ${c.enabled ? "good" : "neutral"}">${c.enabled ? "فعال" : "غیرفعال"}</span></div><dl class="service-details"><div><dt>فاصلهٔ بررسی</dt><dd dir="ltr">${esc(c.interval)}</dd></div><div><dt>مهلت اجرا</dt><dd dir="ltr">${esc(c.timeout)}</dd></div><div><dt>آستانه</dt><dd>${c.threshold ? `${fmt(Number(c.threshold))} پیامک` : "—"}</dd></div><div><dt>فاصلهٔ یادآوری</dt><dd dir="ltr">${esc(c.reminderInterval || "—")}</dd></div><div><dt>مقصدها</dt><dd>${esc((c.types || []).map(x => names[x] || x).join("، "))}</dd></div><div><dt>اجرای بعدی</dt><dd>${esc(when(c.run?.nextRun))}</dd></div></dl><div class="service-result">${c.run ? `${badge(c.run.running ? "Running" : c.run.outcome)}<p>آخرین شروع: ${esc(when(c.run.lastStarted))}</p><p>آخرین پایان: ${esc(when(c.run.lastCompleted))}</p>${c.run.error ? `<p class="error-text">${esc(c.run.error)}</p>` : ""}` : `<p class="muted">${c.enabled ? "هنوز اجرایی ثبت نشده است." : "زمان‌بندی غیرفعال است؛ تست دستی در دسترس است."}</p>`}</div>${c.canSimulate ? `<button class="secondary" data-credit-check="${c.index}">آزمایش با اعتبار دلخواه</button>` : ""}</section>`).join("") || empty("سرویس پس‌زمینه‌ای تعریف نشده است.");
}
function renderSendResult(target, id) {
  const item = snapshot?.queue.items.find(x => x.id === id);
  $(target).className = "form-result";
  $(target).innerHTML = `<div class="result-box"><b>پیام در صف پذیرفته شد ${item ? badge(item.status) : ""}</b><span dir="ltr">${esc(id)}</span><br><span>${item ? item.deliveries.map(d => `${esc(names[d.type] || d.type)}: ${esc(labels[d.status] || d.status)}`).join(" · ") : "نتیجه در صف و تاریخچه قابل پیگیری است."}</span><br><button class="text-button" data-detail="${esc(id)}">مشاهدهٔ تلاش‌های ارسال</button></div>`;
}
function renderDetail() {
  if (!currentDetail || !snapshot) return;
  const item = snapshot.queue.items.find(x => x.id === currentDetail);
  if (!item) {
    if (!lastDetail) $("detail-content").innerHTML = empty("این پیام دیگر در تاریخچهٔ محدود نگهداری نمی‌شود.");
    return;
  }
  const serial = JSON.stringify(item);
  if (serial === lastDetail) return;
  lastDetail = serial;
  $("detail-content").innerHTML = `<h3>${esc(item.title)} ${badge(item.status)}${item.isTest ? '<span class="chip test-chip">تست</span>' : ""}</h3><div class="detail-meta"><div><b>شناسه</b><span dir="ltr">${esc(item.id)}</span></div><div><b>منبع</b><span dir="ltr">${esc(item.source)}</span></div><div><b>ورود به صف</b>${esc(when(item.createdAt))}</div><div><b>شروع ارسال</b>${esc(when(item.startedAt))}</div><div><b>پایان پردازش</b>${esc(when(item.completedAt))}</div></div><p class="detail-message">${esc(item.message)}</p>${item.previewTruncated ? '<p class="helper">برای محدود کردن حجم داشبورد، بخشی از محتوای طولانی کوتاه شده است؛ پیام اصلی کامل ارسال می‌شود.</p>' : ""}${item.error ? `<p class="error-text">${esc(item.error)}</p>` : ""}<h3>نتیجهٔ مقصدها</h3>${item.deliveries.map(d => `<div class="delivery-detail"><div class="delivery-top"><b>${esc(names[d.type] || d.type)}</b>${badge(d.status)}</div>${d.attempts.map(a => `<div class="attempt"><span>تلاش ${fmt(a.number)} · ${esc(when(a.startedAt))}</span> ${badge(a.status)}${a.error ? `<span class="chip bad" dir="ltr">${esc(a.error)}</span>` : ""}${a.completedAt ? `<div>پایان: ${esc(when(a.completedAt))}</div>` : ""}${a.nextRetryAt ? `<div>تلاش بعدی: ${esc(when(a.nextRetryAt))}</div>` : ""}</div>`).join("") || '<p class="helper">هنوز تلاشی ثبت نشده است.</p>'}</div>`).join("")}${item.dataPreview ? `<h3>دادهٔ پیام</h3><pre class="detail-data">${esc(prettyJson(item.dataPreview))}</pre>` : ""}`;
}
function prettyJson(text) { try { return JSON.stringify(JSON.parse(text),null,2); } catch { return text; } }
function showResultError(id,error) { delete resultIds[id]; $(id).className = "form-result error"; $(id).textContent = error.message; }
function toast(message) { $("toast").textContent = message; $("toast").hidden = false; setTimeout(() => $("toast").hidden = true,4500); }
function submit(formId, resultId, handler) {
  $(formId).addEventListener("submit", async event => {
    event.preventDefault();
    const button = event.currentTarget.querySelector("button[type=submit]");
    if (button.disabled) return;
    button.disabled = true;
    delete resultIds[resultId];
    $(resultId).className = "form-result";
    $(resultId).textContent = "در حال پردازش درخواست…";
    try { await handler(); } catch(error) { showResultError(resultId,error); }
    finally { button.disabled = false; }
  });
}
$("login-form").addEventListener("submit", async event => {
  event.preventDefault();
  const button = event.currentTarget.querySelector("button");
  if (button.disabled) return;
  button.disabled = true;
  $("login-error").textContent = "";
  try {
    await session();
    await api("/login",{username:$("username").value,password:$("password").value});
    $("password").value = "";
    const state = await session();
    await showApp(state.username);
  } catch(error) { $("login-error").textContent = error.message; }
  finally { button.disabled = false; }
});
$("logout").addEventListener("click",async () => {
  try { await api("/logout",{}); showLogin(); await session(); } catch(error) { toast(error.message); }
});
$("refresh").addEventListener("click",refresh);
$("queue-search").addEventListener("input",() => { page = 1; renderQueue(); });
$("queue-filter").addEventListener("change",() => { page = 1; renderQueue(); });
$("previous-page").addEventListener("click",() => { page--; renderQueue(); });
$("next-page").addEventListener("click",() => { page++; renderQueue(); });
$("credit-check").addEventListener("change",creditSettings);
$("close-detail").addEventListener("click",() => $("detail-dialog").close());
$("detail-dialog").addEventListener("close",() => { currentDetail = null; lastDetail = ""; });
document.addEventListener("visibilitychange",() => { if (!document.hidden) refresh(); });
document.addEventListener("click",event => {
  const button = event.target.closest("button");
  if (!button) return;
  if (button.dataset.tab || button.dataset.openTab) openTab(button.dataset.tab || button.dataset.openTab);
  if (button.dataset.detail) {
    currentDetail = button.dataset.detail; lastDetail = ""; renderDetail();
    if (!$("detail-dialog").open) $("detail-dialog").showModal();
  }
  if (button.dataset.provider) {
    openTab("tests");
    document.querySelectorAll('input[name="provider"]').forEach(input => input.checked = input.value === button.dataset.provider);
    $("provider-form").scrollIntoView({behavior:"smooth",block:"center"});
  }
  if (button.dataset.creditCheck !== undefined) {
    $("credit-check").value = button.dataset.creditCheck; creditSettings(); openTab("tests");
    $("credit-form").scrollIntoView({behavior:"smooth",block:"center"});
  }
});
submit("provider-form","provider-result",async () => {
  const types = [...document.querySelectorAll('input[name="provider"]:checked')].map(x => x.value);
  if (!types.length) throw new Error("حداقل یک مقصد را انتخاب کنید.");
  let data;
  try { data = $("test-data").value.trim() ? JSON.parse($("test-data").value) : null; } catch { throw new Error("دادهٔ JSON معتبر نیست."); }
  const result = await api("/test/providers",{title:$("test-title").value,message:$("test-message").value,types,data});
  resultIds["provider-result"] = result.id; renderSendResult("provider-result",result.id); await refresh();
});
$("grafana-payload").value = JSON.stringify({title:"Grafana test alert",status:"firing",commonAnnotations:{summary:"این یک هشدار آزمایشی از داشبورد Dorbit است."},alerts:[{status:"firing",labels:{alertname:"DashboardTest",instance:"test-node"},annotations:{summary:"Sample alert"}}]},null,2);
submit("grafana-form","grafana-result",async () => {
  let payload;
  try { payload = JSON.parse($("grafana-payload").value); } catch { throw new Error("payload باید JSON معتبر باشد."); }
  const result = await api("/test/grafana",{payload});
  resultIds["grafana-result"] = result.id; renderSendResult("grafana-result",result.id); await refresh();
});
submit("credit-form","credit-result",async () => {
  const result = await api("/test/credit",{checkIndex:Number($("credit-check").value),credit:Number($("credit-value").value),advanceMinutes:Number($("credit-advance").value),reset:$("credit-reset").checked});
  $("credit-reset").checked = false;
  $("credit-advance").value = "0";
  const description = {Healthy:"اعتبار کافی است؛ پیامی تولید نشد و وضعیت یادآوری تست بازنشانی شد.",Suppressed:"هنوز زمان یادآوری نرسیده است؛ هشدار تکراری ارسال نشد.",Queued:"اعتبار کمتر از آستانه است؛ هشدار برای ارسال واقعی وارد صف شد."};
  $("credit-result").className = "form-result";
  $("credit-result").innerHTML = `<div class="result-box"><b>${badge(result.status)} ${esc(description[result.status] || result.status)}</b><dl><dt>ساعت سناریو</dt><dd>${esc(when(result.evaluatedAt))}</dd><dt>اعتبار / آستانه</dt><dd>${fmt(result.credit)} / ${fmt(result.threshold)} پیامک</dd><dt>موعد یادآوری بعدی</dt><dd>${esc(when(result.nextReminderAt))}</dd></dl>${result.notificationId ? `<button class="text-button" data-detail="${esc(result.notificationId)}">مشاهدهٔ نتیجهٔ ارسال</button>` : ""}</div>`;
  await refresh();
});
submit("log-form","log-result",async () => {
  const result = await api("/test/log",{level:$("log-level").value});
  $("log-result").className = "form-result";
  $("log-result").innerHTML = `<div class="result-box"><b>${result.enabled ? "رویداد آزمایشی به مسیر لاگ فرستاده شد." : "این سطح رویداد طبق تنظیمات فعلی فیلتر می‌شود."}</b><span dir="ltr">${esc(result.id)}</span><p class="helper">دریافت نهایی را با جستجوی این شناسه در فایل یا Seq بررسی کنید.</p></div>`;
});
(async () => {
  try { const state = await session(); if (state.authenticated) await showApp(state.username); }
  catch(error) { $("login-error").textContent = error.message; }
})();
