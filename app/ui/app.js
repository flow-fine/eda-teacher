"use strict";
const el = id => document.getElementById(id);
let saved = {}, token = sessionStorage.getItem("session") || "";
function statusText(text, error=false) { el("status").textContent = text; el("status").className = error ? "error" : ""; }
async function request(path, body) {
  const options = {headers: {"X-Eda-Session":token}};
  if (body !== undefined) {
    options.method="POST"; options.headers["Content-Type"]="application/json"; options.body=JSON.stringify(body);
  }
  const res=await fetch(path, options);
  const data=await res.json().catch(()=>({}));
  if (!res.ok) throw Error(data.error || "会话不可用，请重新双击启动入口。");
  return data;
}
function rootUrl(s) {
  try {
    const u = new URL(s);
    if (!["http:","https:"].includes(u.protocol) || /[?#@\\]/.test(s)) return "";
    return u.href.replace(/\/+$/,"");
  } catch { return ""; }
}
function refresh() {
  const root=rootUrl(el("url").value.trim());
  const keep=Boolean(saved.hasCredential && root && root===rootUrl(saved.baseUrl));
  el("mode").querySelector('[value="keep"]').disabled=!keep;
  if (el("mode").value==="keep" && !keep) el("mode").value="replace";
  const replace=el("mode").value==="replace";
  el("key").hidden=!replace; el("key").required=replace;
  if (!replace) el("key").value="";
  el("dest").textContent=root ? root+"/chat/completions" : "等待有效地址";
}
function restore(data) {
  saved=data; el("url").value=data.baseUrl || ""; el("model").value=data.model || "";
  el("key").value=""; el("mode").value=data.hasCredential ? "keep" : data.baseUrl ? "none" : "replace"; refresh();
}
el("form").addEventListener("input",()=>{ refresh(); el("reply").textContent="尚未测试"; el("meta").textContent=""; statusText(""); });
el("form").addEventListener("submit",async e=>{
  e.preventDefault();
  const save=e.submitter===el("save");
  const draft={baseUrl:el("url").value.trim(),model:el("model").value.trim(),keyMode:el("mode").value,key:el("key").value};
  el("fields").disabled=true;
  statusText(save ? "正在保存…" : "正在连接模型服务…");
  try {
    if (save) { restore(await request("/api/save",draft)); statusText("设置已保存。"); }
    else {
      el("reply").textContent="等待服务回复…"; el("meta").textContent="";
      const r=await request("/api/test",draft);
      el("reply").textContent=r.reply;
      el("meta").textContent=["请求模型　"+r.requestedModel,r.returnedModel && "服务返回模型　"+r.returnedModel,
        r.elapsedMs+" ms · "+new Date(r.time).toLocaleString()].filter(Boolean).join("\n");
      statusText("连接成功。");
    }
  } catch(err) { statusText(err.message,true); if (!save) el("reply").textContent="本次连接失败"; }
  finally { el("fields").disabled=false; }
});
el("exit").onclick=async()=>{
  try { await request("/api/exit",{}); el("fields").disabled=true; el("exit").disabled=true; el("key").value=""; sessionStorage.clear(); statusText("应用已退出，可以关闭此页。"); }
  catch(err) { statusText(err.message,true); }
};
(async()=>{
  try {
    const value=location.hash.slice(1); history.replaceState(null,"","/");
    if (value) { token=(await request("/session",{value})).token; sessionStorage.setItem("session",token); }
    if (!token) throw Error("请从 Windows 启动入口打开模型设置。");
    el("fields").disabled=false;
    restore(await request("/api/settings"));
  } catch(err) { statusText(err.message,true); }
})();
