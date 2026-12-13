"use strict";
const currentTab=()=>app.tabs.get(app.active);
const tabStatus={pending:"正在连接",closed:"已断开",connected:"已连接"};
function renderTabs(){
  const nav=$("tabs"),active=app.active;
  const add=(id,title,status)=>{
    const tab=el("div","tab"+(active===id?" active":""),id?el("i","dot "+status):icon("grid"),el("span","truncate",title));
    tab.role="tab";tab.tabIndex=0;tab.setAttribute("aria-selected",active===id);
    tab.title=id?title+" · "+tabStatus[status]:title;
    tab.onclick=()=>{if(!id)app.group=null;activate(id);};
    tab.onkeydown=e=>{if(e.key==="Enter"&&e.target===tab) tab.click();};
    if(id){
      const close=hint(btn("",e=>{e.stopPropagation();return closeTab(id);},"icon","x"),"关闭 "+title);
      close.setAttribute("aria-label",close.title);tab.append(close);
      tab.onauxclick=guard(e=>e.button===1&&closeTab(id));
      tab.oncontextmenu=e=>menu(e,[["plus","复制标签",()=>connect(app.tabs.get(id).server)],
        status==="closed"?["refresh","重新连接",()=>reconnect(id)]:["stop","断开",()=>disconnect(id)],
        null,["x","关闭标签",()=>closeTab(id)]]);
    }
    nav.append(tab);
  };
  nav.replaceChildren();add(null,"连接");
  for(const t of app.tabs.values())add(t.id,t.server.name,t.stage);
  nav.querySelector(".active")?.scrollIntoView({block:"nearest",inline:"nearest"});
  $("sessionCount").textContent=[...app.tabs.values()].filter(t=>t.stage==="connected").length+" 个在线会话";
}
function dimensions(t){
  return {sessionId:t.id,cols:t.term.cols,rows:t.term.rows,width:t.pane.clientWidth,height:t.pane.clientHeight};
}
function fitActive(){
  const t=currentTab();
  if(!t||!t.pane.clientWidth||!t.pane.clientHeight)return;
  t.fit.fit();
}
function activate(id){
  if(id&&!app.tabs.has(id))return;
  app.active=id;
  $("home").hidden=!!id;$("work").hidden=!id;
  for(const tab of app.tabs.values())tab.pane.classList.toggle("inactive",tab.id!==id);
  renderTabs();renderTree();
  if(id){
    fitActive();
    if(!$("modal").open)currentTab().term.focus();
  }else renderHome();
  tabDetails();
}
function tabDetails(){
  const t=currentTab(),live=t?.stage==="connected";
  $("retry").hidden=t?.stage!=="closed";$("interrupt").disabled=!live;
  if(!app.transfer)status(t?tabStatus[t.stage]+"　"+t.server.username+"@"+endpoint(t.server)+"　"+t.summary:"工作区　"+app.state.name);
  drawMonitor();
  if(t)renderFiles();
}
function base64(text){
  const data=new TextEncoder().encode(text);
  let raw="";
  for(let i=0;i<data.length;i+=16384)raw+=String.fromCharCode(...data.subarray(i,i+16384));
  return btoa(raw);
}
function send(t,text){
  if(t?.stage!=="connected"){notify("请选择已连接的 SSH 会话。");return;}
  return api("session.input",{sessionId:t.id,data:base64(text)}).catch(e=>notify(e.message));
}
function verifiedServer(server){
  const saved=app.state.servers.find(item=>item.id===server.id);
  if(!saved)throw new Error("此连接已删除。");
  if(["host","port","username","protocol","authentication","managedKeyId","requiresProxy","route","version"].some(k=>saved[k]!==server[k]))
    throw new Error("连接目标或登录方式已更改，请从连接列表重新打开。");
  return saved;
}
function batchPrompt(batch){
  return batch?{valid:()=>!batch.cancelled,cancelText:"取消本批",onCancel:()=>batch.cancelled=true}:{};
}
async function openSelection(servers){
  if(app.batchOpening)throw new Error("已有一批连接正在打开。");
  const rows=servers.map(verifiedServer),ssh=rows.filter(s=>s.protocol==="ssh"),rdp=rows.filter(s=>s.protocol==="rdp");
  const summary=rows.map(s=>s.name+"　"+endpoint(s)+"　"+connectionSummary(s)).join("\n");
  if(!await modal("打开 "+rows.length+" 条连接",[paragraph(summary,""),
    paragraph("最多同时连接 4 个 SSH 会话。取消本批会停止后续登录，已连接的会话保持在线。"+(rdp.length?"远程桌面会逐个确认，在外部客户端登录。":""))],"打开",()=>true,{wide:true}))return;
  const batch=app.batchOpening={cancelled:false};
  const stop=$("stopOpening");
  let index=0,done=0;
  const progress=()=>{stop.textContent="停止排队 ("+done+"/"+rows.length+")";};
  const errors=[];
  async function worker(list){
    while(index<list.length&&!batch.cancelled){
      const s=list[index++];
      try{await connect(s,null,batch);}catch(error){if(!batch.cancelled)errors.push(s.name+" · "+error.message);}
      done++;progress();
    }
  }
  progress();stop.hidden=false;
  try{
    await Promise.all(Array.from({length:Math.min(4,ssh.length)},()=>worker(ssh)));
    index=0;
    await worker(rdp);
  }finally{
    app.batchOpening=null;stop.hidden=true;
  }
  if(errors.length)await modal("部分连接未打开",[paragraph(errors.join("\n"),"")],"关闭",()=>true,{only:true});
  else if(batch.cancelled)notify("已停止排队，已打开的会话保持连接。");
}
async function connect(server,replaceId,batch){
  if(!server)return;
  server=verifiedServer(server);
  let via=await routeLogin(server,batch);
  if(!via||batch?.cancelled)return;
  if(server.protocol==="rdp")return launchDesktop(server,batch);
  let secretText;
  if(!server.hasPassword&&server.authentication==="password"){
    const pwd=secret();
    secretText=await modal("SSH 登录",[paragraph(server.username+"@"+server.host+":"+server.port,""),
      label("登录密码",pwd),paragraph("本次输入只用于当前会话。需要保存时可编辑连接。")],"连接",()=>pwd.value,batchPrompt(batch));
    if(secretText===null||batch?.cancelled)return;
  }
  if(replaceId)await closeTab(replaceId);
  server=verifiedServer(server);
  const pane=el("div","pane"),id=crypto.randomUUID();
  const term=new Terminal({cursorBlink:true,fontFamily:'"Apex Mono", monospace',fontSize:14,lineHeight:1.13,scrollback:5000,
    macOptionIsMeta:true,theme:{background:"#0e1011",foreground:"#9aadbf",cursor:"#b3c5c5",selectionBackground:"#204365",
      black:"#002831",red:"#ef5356",green:"#75bd54",yellow:"#bb9224",blue:"#53a7f8",cyan:"#41b9c0",magenta:"#df65eb",white:"#dedede"}});
  const fit=new FitAddon.FitAddon();term.loadAddon(fit);
  const t={id,server,batch,summary:connectionSummary(server),pane,term,fit,stage:"pending",dir:null,listed:null,snapshot:null};
  app.tabs.set(id,t);$("panes").append(pane);
  term.open(pane);
  term.parser.registerOscHandler(52,()=>true);
  term.attachCustomKeyEventHandler(e=>{
    if(e.type!=="keydown")return true;
    const k=e.key.toLowerCase();
    if(e.ctrlKey&&!e.shiftKey&&!e.metaKey&&k==="c"){
      e.preventDefault();send(t,"\x03");return false;
    }
    if((e.metaKey||e.ctrlKey&&e.shiftKey)&&["c","v"].includes(k)){
      return false;
    }
    if((e.ctrlKey||e.metaKey)&&e.shiftKey&&["k","w","t"].includes(k))return false;
    return true;
  });
  term.onData(text=>{
    if(t.stage==="closed"&&text==="\r")guard(()=>reconnect(id))();
    else if(t.stage==="connected")send(t,text);
  });
  term.onResize(()=>{if(t.stage==="connected") api("session.resize",dimensions(t)).catch(()=>{});});
  activate(id);
  term.writeln("正在连接 "+server.host+"…");
  try{
    const opening=api("session.open",{...dimensions(t),serverId:server.id,expectedVersion:server.version,secret:secretText,...via});
    secretText=via=undefined;
    await opening;
    if(!app.tabs.has(id)||t.stage!=="pending")return;
    t.stage="connected";
    await api("session.resize",dimensions(t));
    if(t.stage!=="connected")return;
    renderTabs();
    if(currentTab()===t){tabDetails();pollMonitor();if(!$("modal").open)term.focus();}
  }catch(e){
    if(app.tabs.has(id)){
      ended(t,e.message);
      if(batch)throw e;
    }
  }finally{t.batch=null;}
}
function ended(t,error){
  if(t.stage==="closed")return;
  t.stage="closed";t.listed=null;t.snapshot=null;
  t.term.writeln("\r\n"+(error||"连接断开")+"  按 Enter 重新连接。");
  renderTabs();if(currentTab()===t)tabDetails();
}
async function disconnect(id){
  const t=app.tabs.get(id);if(!t)return;
  await api("session.close",{sessionId:id});
  if(app.tabs.has(id))ended(t);
}
async function closeTab(id){
  const t=app.tabs.get(id);if(!t||t.closing)return;
  t.closing=true;
  try {await api("session.close",{sessionId:id});}
  finally{
    app.tabs.delete(id);t.term.dispose();t.pane.remove();
    activate(app.active===id?([...app.tabs.keys()].at(-1)||null):app.active);
  }
}
async function reconnect(id){
  const s=app.tabs.get(id)?.server;
  if(!s)throw new Error("这个连接已被删除。");
  await connect(s,id);
}
async function onBridge(message){
  if(message.event==="sftp.progress"){
    if(app.transfer===message.operationId)status("多机上传　已处理 "+message.completed+" / "+message.total+"　成功 "+message.uploaded+"　跳过 "+message.skipped);
    return;
  }
  if(message.event==="offline"){
    for(const t of app.tabs.values())ended(t,message.error);
    notify(message.error);return;
  }
  const t=app.tabs.get(message.sessionId);if(!t)return;
  const sessionId=t.id;
  if(message.event==="session.output"){
    const bytes=Uint8Array.from(atob(message.data),c=>c.charCodeAt(0));
    t.term.write(bytes,()=>api("session.ack",{sessionId,seq:message.seq}).catch(()=>{}));
  }else if(message.event==="session.closed")ended(t,message.error);
  else if(message.event==="session.hostKey"){
    const changed=!!message.previousFingerprint;
    const result=await modal(changed?"主机密钥已更改":"确认 SSH 主机指纹",[
      el("b","",message.host+":"+message.port+"　"+message.algorithm),
      changed?paragraph("旧指纹"):null,changed?el("code","",message.previousFingerprint):null,
      paragraph("本次连接的指纹"),el("code","",message.fingerprint),
      paragraph(changed?"请先从可信渠道核对新指纹。无法确认时请取消连接。":"请与服务器控制台显示的指纹核对，确认一致后再接受。")
    ],"接受并保存",mode=>mode==="alt"?"once":"save",{...batchPrompt(t.batch),alternative:"只接受本次",safe:true,valid:()=>t.stage==="pending"&&!t.batch?.cancelled});
    if(t.stage==="pending")await api("session.trust",{sessionId,requestId:message.requestId,decision:result||"cancel"});
  }
}
function drawMonitor(){
  const view=$("monitor"),t=currentTab();
  view.hidden=t?.stage!=="connected"||!t.server.enableExecChannel;view.replaceChildren();
  if(view.hidden)return;
  const s=t.snapshot;
  view.append(el("h2","truncate","系统信息 · "+t.server.name));
  if(!s){view.append(paragraph(t.monitorError||"正在读取系统信息…"));return;}
  const prev=t.previous;
  const cpu=prev&&s.total>prev.total?100-100*(s.idle-prev.idle)/(s.total-prev.total):null;
  function meter(name,value,color){
    const percent=value==null?null:Math.max(0,Math.min(100,value));
    const fill=el("i");fill.style.width=(percent||0)+"%";fill.style.backgroundColor=color;
    view.append(el("div","meter",fill,el("span","",name,el("span","",percent==null?"—":Math.round(percent)+"%"))));
  }
  view.append(paragraph("负载　"+s.load));
  meter("CPU",cpu,"#b0ddb6");
  meter("内存",s.memoryBytes?100*(1-s.availableBytes/s.memoryBytes):null,"#f6d2ad");
  meter("磁盘",s.diskBytes?100*s.diskUsed/s.diskBytes:null,"#bfdbef");
  if(prev&&Date.parse(s.sampled)>Date.parse(prev.sampled)){
    const rate=(n,k)=>formatSize(Math.max(0,n-k)*1000/(Date.parse(s.sampled)-Date.parse(prev.sampled)));
    view.append(paragraph("↑ "+rate(s.sent,prev.sent)+"/s　↓ "+rate(s.received,prev.received)+"/s"));
  }
}
async function pollMonitor(){
  const t=currentTab();
  if(document.hidden||t?.stage!=="connected"||!t.server.enableExecChannel||t.sampling||Date.now()<t.retryAfter)return;
  t.sampling=true;
  try{
    const sample=await api("session.monitor",{sessionId:t.id});
    t.previous=t.snapshot;t.snapshot=sample;t.monitorError=null;t.retryAfter=0;
  }catch(e){t.monitorError=e.message;t.snapshot=null;t.retryAfter=Date.now()+15000;}
  finally{t.sampling=false;if(currentTab()===t)drawMonitor();}
}
