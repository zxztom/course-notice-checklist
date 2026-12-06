"use strict";

const byId = id => document.getElementById(id);
const sourceName = {wechat: "微信", chaoxing: "学习通"};
const sections = ["需复核", "今天", "已逾期或已过时间", "未来 7 天", "之后安排", "时间待确认", "需知", "已取消"];
let page = "tasks", view = "open", index = 1, pageCount = 1, overview;
let requestId = 0, queryTimer;
let providerEdited = false, groupsEdited = false, stopped = false;
let undoId, undoTimer, reminderEditing = false;

function node(tag, text = "", css = "") {
  const el = document.createElement(tag);
  el.textContent = text;
  if (css) el.className = css;
  return el;
}

async function api(path, data) {
  const response = await fetch(path, {
    method: data === undefined ? "GET" : "POST",
    headers: {"X-Inbox-UI": "1", "Content-Type": "application/json"},
    body: data === undefined ? undefined : JSON.stringify(data),
  });
  const result = await response.json();
  if (!response.ok) {
    const error = new Error(result.error || "操作暂时无法完成，请重试。");
    error.status = response.status;
    throw error;
  }
  return result;
}

function feedback(id, message, error = false) {
  const element = byId(id);
  element.textContent = message;
  element.classList.toggle("error", error);
}

function timeText(value) {
  if (!value) return "";
  const stamp=new Date(value);
  if (Number.isNaN(stamp.getTime())) return "";
  return new Intl.DateTimeFormat("zh-CN", {month:"numeric",day:"numeric",hour:"2-digit",minute:"2-digit",hourCycle:"h23", timeZone:"Asia/Shanghai"}).format(stamp);
}

function refreshSoon() {
  for (const delay of [1200, 4000, 12000, 40000]) setTimeout(refresh, delay);
}

function go(next) {
  if (next !== page) {
    page = next;
    index = 1;
    byId("query").value = "";
    byId("source").value = "all";
    byId("group").value = "";
  }
  document.querySelectorAll(".nav [data-page]").forEach(button => {
    if (button.dataset.page === page) button.setAttribute("aria-current", "page");
    else button.removeAttribute("aria-current");
  });
  byId("heading").textContent = {tasks:"我的清单",archive:"原始通知",settings:"来源与设置"}[page];
  byId("lists").hidden = page === "settings";
  byId("settings").hidden = page !== "settings";
  byId("states").hidden = page !== "tasks";
  refresh();
}

function meta(source, group, when) {
  return [sourceName[source], group, when].filter(Boolean).join(" · ");
}

function renderEvidence(row) {
  const details = node("details");
  details.append(node("summary", "查看来源" + (row.evidence.length > 1 ? `（${row.evidence.length} 条）` : "")));
  for (const e of row.evidence) {
    const entry = node("div", "", "evidence");
    entry.append(node("div", meta(e.source,e.group,e.shown),"meta"),node("p",e.body || e.title));
    if (/^https:\/\//i.test(e.link || "")) {
      const link = node("a","打开来源页面");
      link.href = e.link;
      link.target = "_blank";
      link.rel = "noreferrer";
      entry.append(link);
    }
    details.append(entry);
  }
  return details;
}

function showUndo(message, id) {
  clearTimeout(undoTimer);
  undoId=id;
  byId("undo-message").textContent=message;
  byId("undo-done").hidden=id===undefined;
  byId("undo-bar").hidden=false;
  undoTimer=setTimeout(()=>{byId("undo-bar").hidden=true;undoId=undefined;},12000);
}

async function toggleDone(id,done,revision) {
  await api("/api/checklist/done",{id,done,revision});
  showUndo(done ? "已移到「已完成」，可以恢复。" : "已恢复到待处理。",done ? id : undefined);
  await refresh();
}

function card(row, archive) {
  const article=node("article","",archive ? "card archive" : "card" + (row.done ? " done" : ""));
  if (archive) {
    article.append(node("h3",row.title),node("div",meta(row.source,row.group_name,row.shown || timeText(row.received)),"meta"));
    if (row.body && row.body !== row.title) article.append(node("p",row.body));
    return article;
  }
  const info = row.kind === "info" || row.cancelled;
  const controlButton = row.done || info;
  const toggle = node(controlButton ? "button" : "input", row.done ? "恢复待处理" : info ? "知道了" : "", controlButton ? "link restore" : "");
  if (!controlButton) {
    toggle.type = "checkbox";
  } else toggle.type = "button";
  toggle.setAttribute("aria-label", (row.done ? "恢复 " : info ? "知道了 " : "完成 ") + row.title);
  toggle.addEventListener(controlButton ? "click" : "change",async () => {
    toggle.disabled = true;
    try { await toggleDone(row.id,!row.done,row.done ? undefined : row.revision); }
    catch (error) { if(error.status===409) await refresh(); toggle.checked = row.done; feedback("connection",error.message,true); byId("connection").hidden=false; }
    finally { toggle.disabled = false; }
  });
  const content=node("div");
  content.append(node("h3",row.title));
  const chips=node("div","","chips");
  if (row.needsReview) chips.append(node("span","需复核","chip changed"));
  if (row.cancelled) chips.append(node("span","已取消","chip changed"));
  else if (row.change) chips.append(node("span","安排有变","chip changed"));
  if (row.when) chips.append(node("span",row.when,"chip time"));
  if (row.condition) chips.append(node("span",row.condition,"chip"));
  if (chips.childNodes.length) content.append(chips);
  if (row.previousSchedule) content.append(node("p","原安排 · "+row.previousSchedule,"prior-schedule"));
  if (row.detail) content.append(node("p",row.detail));
  if (row.location) content.append(node("p","地点或入口 · "+row.location,"task-location"));
  if (row.nextReminder) content.append(node("p","下次弹窗 · "+timeText(row.nextReminder),"task-reminder"));
  content.append(node("div",meta(row.source,row.group,""),"meta"));
  if (row.needsReview) {
    const confirm=node("button","确认已看过变更","link");
    confirm.type="button";
    confirm.onclick=async()=>{
      confirm.disabled=true;
      try {await api("/api/checklist/acknowledge",{id:row.id,revision:row.revision});await refresh();}
      catch(error) {await refresh();feedback("connection",error.message,true);byId("connection").hidden=false;}
      finally {confirm.disabled=false;}
    };
    content.append(confirm);
  }
  if (row.evidence?.length) content.append(renderEvidence(row));
  article.append(toggle,content);
  return article;
}

function renderRows(result) {
  const feed=byId("feed"), archive=page === "archive";
  const rows=archive ? result.entries : result.items;
  if (!rows.length) {
    let title="没有匹配的事项", detail="换一个来源或关键词试试。", buttonText="";
    if (!byId("query").value && byId("source").value==="all" && !byId("group").value) {
      if (!archive && view === "done") { title="还没有完成记录"; detail="勾选后的事项会留在这里，随时可以恢复到待处理。"; }
      else if (!overview.groups.length && !overview.channels.some(c=>c.channel==="study" && c.status==="ok")) {
        title="添加你的第一个来源";
        detail="先填写微信群名，或者登录学习通。设置自己的 AI 接口后，新通知就能整理成清单。";
        buttonText="打开设置";
      } else if (!archive && overview.aiReview.pending) {
        title="通知已收录";
        detail=overview.provider.enabled ? "AI 整理完成后，事项会出现在这里。" : "启用 AI 接口后，就能把已收录的通知整理成清单。";
        buttonText=overview.provider.enabled ? "" : "设置 AI 接口";
      } else {
        title=archive ? "暂无原始通知" : "当前没有待处理事项";
        detail="收件箱每小时检查已连接的来源。";
      }
    }
    const empty=node("div","","empty");
    empty.append(node("h2",title),node("p",detail));
    if (buttonText) {
      const button=node("button",buttonText,"button primary");
      button.onclick=()=>go("settings");
      empty.append(button);
    }
    feed.replaceChildren(empty);
  } else if (archive) {
    feed.replaceChildren(...rows.map(row=>card(row,true)));
  } else if (view==="done") {
    feed.replaceChildren(...rows.map(row=>card(row,false)));
  } else {
    const fragment=document.createDocumentFragment();
    for (const [bucket,label] of sections.entries()) {
      const group=rows.filter(row=>row.bucket===bucket);
      if (!group.length) continue;
      const section=node("section","","feed-section");
      const title=node("h2",label,bucket===2 ? "overdue" : "");
      section.append(title,...group.map(row=>card(row,false)));
      fragment.append(section);
    }
    feed.replaceChildren(fragment);
  }
  byId("pages").hidden=pageCount===1;
  byId("previous").disabled=index===1;
  byId("next").disabled=index>=pageCount;
  byId("page-label").textContent=`${index} / ${pageCount}`;
}

function sourceHealth(prefix, title, lastGood, issue="", fix=false) {
  byId(prefix+"-summary").textContent=title;
  const last=timeText(lastGood);
  byId(prefix+"-sync").textContent=last ? "上次成功 · "+last : "暂无成功记录";
  byId(prefix+"-issue").textContent=issue;
  byId(prefix+"-issue").hidden=!issue;
  byId(prefix+"-fix").hidden=!fix;
}

function showOverview(data, result) {
  overview=data;
  byId("today").textContent=new Intl.DateTimeFormat("zh-CN",{month:"long",day:"numeric",weekday:"long",timeZone:"Asia/Shanghai"}).format(new Date(data.time));
  const channel = Object.fromEntries(data.channels.map(row=>[row.channel,row]));
  const provider = data.provider;
  const aiMessage = channel.ai?.status === "working" ? "整理中" : channel.ai?.status === "error" ? "需检查接口" : provider.enabled ? "已启用" : provider.model ? "已暂停" : "待配置";
  const wxReady=[channel.capture,channel.toast].some(c=>["ok","empty"].includes(c?.status));
  const wxIssue=data.groups.length && (channel.toast?.status==="permission_required" ? "Windows 通知读取待授权。" :
    !wxReady ? channel.capture?.detail || channel.toast?.detail || "等待第一次微信检查。" : "");
  const wxLast=[channel.capture?.last_ok,channel.toast?.last_ok].filter(Boolean).sort().at(-1);
  sourceHealth("wx",data.groups.length ? `${data.groups.length} 个群` : "未添加",wxLast,wxIssue || "",Boolean(wxIssue));
  const studyReady=["ok","empty"].includes(channel.study?.status);
  const login=channel.study?.status==="login_required";
  const recovering=channel.study?.status==="reconnecting";
  sourceHealth("study",studyReady ? "已连接" : login ? "需重新登录" : recovering ? "正在恢复" : "待连接",channel.study?.last_ok,
    studyReady ? "" : channel.study?.detail || "",!studyReady&&!recovering);
  const aiIssue=channel.ai?.status==="error" ? channel.ai.detail : data.aiReview.pending ? `${data.aiReview.pending} 条通知等 AI 整理。` : "";
  sourceHealth("ai",aiMessage,channel.ai?.last_ok || data.aiReview.lastCheck,aiIssue,!provider.enabled || channel.ai?.status==="error");
  byId("study-detail").textContent=channel.study?.detail || "用学习通手机 App 扫码登录，看到收件箱后点「转入后台」。";
  byId("capture-detail").textContent=channel.capture?.detail || "可把要识别的群窗口留在最新消息处。";
  byId("toast-access").hidden=channel.toast?.status!=="permission_required";
  byId("autostart").checked=data.autostart;
  if (!reminderEditing) byId("desktop-reminders").checked=data.desktopReminders;
  byId("study-connect").disabled=!data.studyAvailable;
  byId("forget-api").hidden=!provider.model;
  if (!providerEdited) {
    byId("base-url").value=provider.baseUrl;
    byId("model-id").value=provider.model;
    byId("api-key").value="";
    byId("api-key").placeholder=provider.hasKey ? "密钥已保存，留空继续使用" : "粘贴你自己的 API 密钥";
    byId("enable-ai").checked=provider.enabled;
  }
  const names=data.groups.map(g=>g.name);
  if (!groupsEdited) byId("group-names").value=names.join("\n");
  const select=byId("group");
  const selected=select.value;
  select.replaceChildren(new Option("全部群",""),...names.map(n=>new Option(n,n)));
  if (names.includes(selected)) select.value=selected;
  select.hidden=!names.length || byId("source").value==="chaoxing";
  const pending=data.aiReview.pending;
  let summary=page==="tasks" ? (view==="open" ? `待处理 ${result.total} 项` : `已完成 ${result.total} 项 · 可恢复`) : page==="archive" ? `已收录 ${result.total} 条通知` : "管理 AI 接口、消息来源和提醒";
  if (page!=="settings") summary += pending ? ` · ${pending} 条待 AI 整理` : ` · ${provider.enabled ? "每小时更新" : "AI "+aiMessage}`;
  byId("summary").textContent=summary;
  if (channel.ai?.status==="error" && !byId("api-feedback").textContent) feedback("api-feedback",channel.ai.detail,true);
}

async function refresh() {
  if (stopped) return;
  const latest=++requestId;
  const options=new URLSearchParams({page:String(index),source:byId("source").value,group:byId("group").value,q:byId("query").value});
  try {
    const overviewURL="/api/overview?" + (page==="archive" ? options : "");
    options.set("view",view);
    const [data,tasks]=await Promise.all([api(overviewURL),page==="tasks" ? api("/api/checklist?"+options) : Promise.resolve(null)]);
    if (latest!==requestId || stopped) return;
    const result=tasks || data;
    pageCount=Math.max(1,Math.ceil(result.total/(result.pageSize || 40)));
    if (index>pageCount) { index=pageCount; return refresh(); }
    showOverview(data,result);
    if (page!=="settings") renderRows(result);
    byId("workspace").hidden=false;
    byId("unlock").hidden=true;
    byId("connection").hidden=true;
  } catch (error) {
    if (latest!==requestId) return;
    if ([401,403].includes(error.status)) {
      byId("unlock").hidden=false;
      byId("workspace").hidden=true;
      byId("connection").hidden=true;
    } else {
      byId("connection").hidden=false;
      feedback("connection","无法连接本机服务。请再次打开「课讯清单.exe」。",true);
    }
  }
}

function providerData() {
  return {baseUrl:byId("base-url").value,model:byId("model-id").value,key:byId("api-key").value,enabled:byId("enable-ai").checked};
}

async function modelAction(action) {
  if (!byId("provider-form").reportValidity()) return;
  const data=providerData();
  const ids=["save-api","test-api","forget-api"];
  ids.forEach(id=>byId(id).disabled=true);
  feedback("api-feedback",action==="test" ? "正在用一条模拟通知测试…" : "正在保存…");
  try {
    await api("/api/provider/"+action,data);
    if (action==="save") {
      providerEdited=false;
      byId("api-key").value="";
      feedback("api-feedback",data.enabled ? "已保存，每小时整理已开启。" : "已保存，自动整理暂未开启。");
      await refresh();
    } else feedback("api-feedback","连接通过，模型已成功整理示例。");
  } catch (error) { feedback("api-feedback",error.message,true); }
  finally { ids.forEach(id=>byId(id).disabled=false); }
}

document.querySelectorAll("[data-page]").forEach(button=>button.onclick=()=>go(button.dataset.page));
document.querySelectorAll("[data-setting]").forEach(button=>button.onclick=()=>{
  go("settings");
  const heading=byId(button.dataset.setting);
  heading.tabIndex=-1;
  heading.focus({preventScroll:true});
  heading.closest(".box").scrollIntoView({block:"start"});
});
document.querySelectorAll("[data-state]").forEach(button=>button.onclick=()=>{
  view=button.dataset.state;
  index=1;
  document.querySelectorAll("[data-state]").forEach(tab=>tab.setAttribute("aria-pressed",String(tab===button)));
  refresh();
});
byId("source").onchange=()=>{if (byId("source").value==="chaoxing") byId("group").value="";index=1;refresh();};
byId("group").onchange=()=>{index=1;refresh();};
byId("query").oninput=()=>{clearTimeout(queryTimer);index=1;queryTimer=setTimeout(refresh,180);};
byId("previous").onclick=()=>{index=Math.max(1,index-1);refresh();};
byId("next").onclick=()=>{index=Math.min(pageCount,index+1);refresh();};
byId("provider-form").oninput=()=>{providerEdited=true;};
byId("ecnu-preset").onclick=()=>{
  providerEdited=true;
  const url="https://chat.ecnu.edu.cn/open/api/v1";
  const key=byId("api-key");
  if (byId("base-url").value!==url) key.value="";
  key.placeholder=overview?.provider.baseUrl===url && overview.provider.hasKey ? "密钥已保存，留空继续使用" : "粘贴自己的 ChatECNU 令牌";
  byId("base-url").value=url;
  byId("model-id").value="ecnu-max";
  feedback("api-feedback","已填入华师大接口地址和模型。请粘贴个人令牌，再点测试连接。");
  key.focus();
};
byId("provider-form").onsubmit=event=>{event.preventDefault();modelAction("save");};
byId("test-api").onclick=()=>modelAction("test");
byId("forget-api").onclick=async()=>{
  try {await api("/api/provider/forget",{});providerEdited=false;feedback("api-feedback","已清除接口和密钥。");await refresh();}
  catch (error) {feedback("api-feedback",error.message,true);}
};
byId("group-names").oninput=()=>{groupsEdited=true;};
byId("groups-form").onsubmit=async event=>{
  event.preventDefault();
  try {await api("/api/groups",{groups:byId("group-names").value.split(/\r?\n/)});groupsEdited=false;feedback("groups-feedback","已保存群聊。");await refresh();}
  catch(error) {feedback("groups-feedback",error.message,true);}
};
for (const [button,path,message,output] of [
  ["study-connect","study-connect","请在学习通窗口扫码登录。","study-feedback"],
  ["study-stop","study-disconnect","已请求停止学习通同步。","study-feedback"],
  ["toast-access","toast-access","请查看 Windows 的授权提示。","groups-feedback"],
]) {
  byId(button).onclick=async()=>{
    try {await api("/api/"+path,{});feedback(output,message);refreshSoon();}
    catch(error) {feedback(output,error.message,true);}
  };
}
byId("autostart").onchange=async event=>{
  const enabled=event.target.checked;
  try {await api("/api/autostart",{enabled});feedback("background-feedback","已保存启动设置。");}
  catch(error) {event.target.checked=!enabled;feedback("background-feedback",error.message,true);}
};
byId("desktop-reminders").onchange=async event=>{
  const input=event.target;
  reminderEditing=true;
  input.disabled=true;
  try {
    await api("/api/reminders",{enabled:input.checked});
    feedback("reminder-feedback",input.checked ? "电脑弹窗提醒已开启。" : "电脑弹窗提醒已关闭。");
  } catch(error) {input.checked=!input.checked;feedback("reminder-feedback",error.message,true);}
  finally {reminderEditing=false;input.disabled=false;}
  await refresh();
};
byId("test-reminder").onclick=async event=>{
  const button=event.currentTarget;
  button.disabled=true;
  feedback("reminder-feedback","正在测试。请看桌面右下角。");
  try {await api("/api/reminders/test",{});feedback("reminder-feedback","已显示测试提醒。");}
  catch(error) {feedback("reminder-feedback",error.message,true);}
  finally {button.disabled=false;}
};
byId("undo-done").onclick=async event=>{
  const button=event.currentTarget;
  const id=undoId;
  if (id===undefined) return;
  button.disabled=true;
  try {await toggleDone(id,false);}
  catch(error) {feedback("connection",error.message,true);byId("connection").hidden=false;}
  finally {button.disabled=false;}
};
byId("run").onclick=async()=>{
  try {await api("/api/check",{});byId("summary").textContent="正在检查已连接的来源…";refreshSoon();}
  catch(error) {byId("summary").textContent=error.message;}
};
byId("stop").onclick=async()=>{
  try {await api("/api/stop",{});stopped=true;byId("workspace").hidden=true;byId("connection").hidden=false;feedback("connection","后台已退出。再次双击「课讯清单.exe」即可打开。");}
  catch(error) {feedback("background-feedback",error.message,true);}
};

async function start() {
  const ticket=new URLSearchParams(location.hash.slice(1)).get("open");
  if (ticket) {
    history.replaceState(null,"",location.pathname);
    try {await api("/api/open",{ticket});} catch {/* A browser session may already be valid. */}
  }
  await refresh();
}

start();
setInterval(()=>{if (!document.hidden) refresh();},3600000);
document.addEventListener("visibilitychange",()=>{if (!document.hidden) refresh();});
