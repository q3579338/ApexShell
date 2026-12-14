"use strict";

// These preferences are specific to the current computer, never to an imported workspace.
function localPage(){
  const path=paragraph("…","localDirectory"),issue=paragraph("","inlineError");
  const startup=check(tr("登录系统时启动 ApexShell","Open ApexShell at login","登入系統時啟動 ApexShell"));
  const controls=el("div","bar",
    btn(tr("选择目录…","Choose folder…","選擇目錄…"),()=>apply("choose"),"","folder"),
    btn(uiText("打开下载目录"),()=>apply("open")),
    btn(tr("恢复默认","Reset","恢復預設"),()=>apply("default")));
  let saved=false;
  async function apply(action){
    const inputs=[...controls.children,startup.firstChild];
    inputs.forEach(n=>n.disabled=true);issue.textContent="";
    try{
      const prefs=await api("app.local",{action,enabled:startup.firstChild.checked});
      path.textContent=prefs.downloads;
      startup.hidden=prefs.startup==null;
      saved=startup.firstChild.checked=prefs.startup===true;
    }catch(e){startup.firstChild.checked=saved;issue.textContent=e.message;}
    finally{inputs.forEach(n=>n.disabled=false);}
  }
  startup.firstChild.onchange=()=>apply("startup");startup.hidden=true;
  void apply();
  return el("div","formPage",el("b","",tr("默认下载目录","Download folder","預設下載目錄")),path,controls,startup,
    paragraph(tr("更改立即生效，只保存在这台电脑上。","Changes apply immediately on this computer only.","變更立即生效，只儲存在這部電腦上。")),issue);
}

async function externalEdit(t,item){
  const sessionId=t.id,path=item.path;
  const doc=await api("app.editOpen",{sessionId,path});
  if(!doc)return;
  rememberFile(t,path,false);
  const reveal=btn(tr("显示本机文件","Show local copy","顯示本機檔案"),()=>api("app.editFinish",{token:doc.token,action:"reveal"}),"","folder");
  const saved=await modal(tr("外部编辑器","External editor","外部編輯器"),[
    paragraph(t.server.name+"  ·  "+path,""),el("code","",doc.file),reveal,
    paragraph(tr("在编辑器中保存并关闭文件，再点上传。取消会保留本机副本。","Save and close the file before uploading. Cancel keeps the local copy.","在編輯器中儲存並關閉檔案，再按上傳。取消會保留本機副本。"))
  ],uiText("上传"),()=>api("app.editFinish",{token:doc.token,action:"upload"}),{safe:true});
  if(!saved){await api("app.editFinish",{token:doc.token,action:"keep"}).catch(()=>{});return;}
  if(saved.retained)notify(tr("已上传，更新的本机副本已保留。","Uploaded. Newer local copy kept.","已上傳，較新的本機副本已保留。"));
  if(app.tabs.get(sessionId)===t&&t.dir&&!t.listing)await listFiles(t,t.dir);
}
async function traceConnection(){
  const t=currentTab();
  if(t?.stage!=="connected")throw new Error(uiText("请选择已连接的 SSH 会话。"));
  const sessionId=t.id;
  const heading=paragraph(t.server.name,""),output=el("pre","traceOutput",tr("正在追踪…","Tracing…","正在追蹤…"));
  let waiting=true;
  try{
    await modal(uiText("当前连接路由"),[heading,
      paragraph(tr("仅追踪本机到当前连接入口的线路。使用代理或跳板机时只显示到入口的路径。","Shows the path to this session’s entry point only, including for proxies and jump hosts.","僅追蹤本機到目前連線入口的路線。使用代理或跳板機時只顯示到入口的路徑。")),output],
      uiText("关闭"),()=>true,{only:true,wide:true,ready:()=>{
        api("app.diagnose",{sessionId}).then(result=>{
          heading.textContent=t.server.name+" · "+result.entry;
          output.textContent=result.report;
        }).catch(e=>output.textContent=e.message).finally(()=>waiting=false);
      }});
  }finally{if(waiting)await api("app.stopTrace",{sessionId}).catch(()=>{});}
}

async function openFreeDesktop(s,batch,client){
  client??=await api("rdp.client");
  if(!client.available)throw new Error(uiText("未找到 FreeRDP 3。可双击连接，使用默认的远程桌面客户端。"));
  if(!s.username)throw new Error(tr("请先在连接设置里填写用户名。","Set a username in the connection first.","請先在連線設定中填寫使用者名稱。"));
  const pwd=s.hasPassword?null:secret();
  const title=client.bundled?tr("内置 FreeRDP","Bundled FreeRDP","內建 FreeRDP"):tr("本机 FreeRDP","Local FreeRDP","本機 FreeRDP");
  try{
    const ok=await modal(title,[
      paragraph(s.name+"　"+s.username+"@"+endpoint(s),""),
      pwd?label("登录密码",pwd):paragraph(tr("使用工作区中保存的密码。","Use the password saved in this workspace.","使用工作區中儲存的密碼。")),
      paragraph(tr("只接受受信任的服务器证书。","Only trusted server certificates are accepted.","僅接受受信任的伺服器憑證。"))
    ],uiText("连接"),()=>{
      if(pwd&&!pwd.value)throw new Error(tr("请输入登录密码。","Enter your password.","請輸入登入密碼。"));
      return true;
    },{...batchPrompt(batch),safe:true});
    if(!ok||batch?.cancelled)return;
    await api(pwd?"rdp.manual":"rdp.saved",{serverId:verifiedServer(s).id,expectedVersion:s.version,
      confirmed:true,...(pwd?{password:pwd.value}:{})});
    rememberVisit(s);
  }finally{if(pwd)pwd.value="";}
}

async function startTool(){
  document.documentElement.classList.add("auxiliary");
  const info=await api("app.info"),{kind,sessionId,serverId}=info.tool;
  app.aux=true;app.platform=info.platform;app.version=info.version;
  app.state={settings:{...defaults,uiLanguage:info.uiLanguage||"system"},servers:info.servers};
  syncLanguage();
  document.title=uiText({dashboard:"会话总览",monitor:"资源监控与进程",processes:"进程明细",ping:"多地点 Ping"}[kind])+" — ApexShell";
  $("dismiss").append(icon("x"));
  let busy=false;
  async function sync(){
    if(busy)return;
    busy=true;
    try{
      const online=await api("app.liveTargets");
      const previous=app.tabs;
      app.tabs=new Map(online.map(t=>{
        const known=previous.get(t.id);
        return [t.id,known?.stamp===t.stamp?Object.assign(known,t):t];
      }));
      syncMonitorTabs();
    }finally{busy=false;}
  }
  if(kind==="ping")await showPing(serverId);
  else{
    await sync();
    const timer=setInterval(()=>sync().catch(e=>notify(e.message)),3000);
    try{
      const tab=app.tabs.get(sessionId);
      if(tab)await showMonitor(tab,kind==="processes");
      else await showDashboard();
    }finally{clearInterval(timer);}
  }
  window.close();
}
