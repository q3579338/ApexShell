"use strict";
const currentTab=()=>app.tabs.get(app.active);
const tabStatus={pending:"正在连接",closed:"已断开",connected:"已连接"};
function renderTabs(){
  const nav=$("tabs"),active=app.active;
  const make=(id,title,status)=>{
    const tab=el("div","tab",id?el("i","dot "+status):icon("grid"),el("span","truncate",title));
    tab.role="tab";tab.tabIndex=0;
    tab.title=id?title+" · "+tabStatus[status]:title;
    tab.onclick=()=>{if(!id)app.group=null;activate(id);};
    tab.onkeydown=e=>{if(e.key==="Enter"&&e.target===tab) tab.click();};
    if(id){
      const close=hint(btn("",e=>{e.stopPropagation();return closeTab(id);},"icon","x"),"关闭 "+title);
      close.setAttribute("aria-label",close.title);tab.append(close);
      tab.onauxclick=guard(e=>e.button===1&&closeTab(id));
      attachTabActions(tab,id);
    }
    return tab;
  };
  // Switching focus should not allocate a fresh set of controls and handlers
  // for every open session. Only replace renamed or reconnected tabs.
  let index=0;
  const place=(tab,id)=>{
    const selected=active===id;
    tab.classList.toggle("active",selected);tab.setAttribute("aria-selected",selected);
    const current=nav.children[index++];
    if(current!==tab)nav.insertBefore(tab,current||null);
  };
  place(nav.firstElementChild||make(null,"连接"),null);
  for(const t of app.tabs.values()){
    if(!t.tab||t.tabName!==t.server.name||t.tabStage!==t.stage){
      t.tab?.remove();
      t.tabName=t.server.name;t.tabStage=t.stage;
      t.tab=make(t.id,t.tabName,t.tabStage);
    }
    place(t.tab,t.id);
  }
  while(nav.children.length>index)nav.lastElementChild.remove();
  nav.querySelector(".active")?.scrollIntoView({block:"nearest",inline:"nearest"});
  $("sessionCount").textContent=[...app.tabs.values()].filter(t=>t.stage==="connected").length+" 个在线会话";
  syncMonitorTabs();scheduleLayout();
}
function dimensions(t){
  return {sessionId:t.id,cols:t.term.cols,rows:t.term.rows,width:t.pane.clientWidth,height:t.pane.clientHeight};
}
function fitActive(){
  for(const t of app.tabs.values()){
    if(!t.pane.classList.contains("inactive")&&t.pane.clientWidth>38&&t.pane.clientHeight>36)t.fit.fit();
  }
}
function activate(id){
  if(id&&!app.tabs.has(id))return;
  if(id!==app.active){
    closeFind();leaveDirectorySync(currentTab());
    // Hidden file rows and folder buttons own callbacks for the previous tab.
    if(!id){$("entries").replaceChildren();$("fileTree").replaceChildren();}
    if(id&&app.splitPair&&!app.splitPair.includes(id)&&app.splitPair.every(k=>app.tabs.has(k))){
      const side=app.splitPair.indexOf(app.active);
      app.splitPair[side<0?0:side]=id;
    }
  }
  app.active=id;
  $("home").hidden=!!id;$("work").hidden=!id;
  layoutTerminals();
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
  if(!app.transfer)status(t?uiText(tabStatus[t.stage])+"　"+t.server.username+"@"+endpoint(t.server)+"　"+t.summary:uiText("工作区")+"　"+app.state.name);
  drawMonitor();
  if(t)renderFiles();
  renderZModem(t);
}
function base64(text){
  const data=new TextEncoder().encode(text);
  let raw="";
  for(let i=0;i<data.length;i+=16384)raw+=String.fromCharCode(...data.subarray(i,i+16384));
  return btoa(raw);
}
function outputBytes(data){
  if(Uint8Array.fromBase64)return Uint8Array.fromBase64(data);
  const raw=atob(data),bytes=new Uint8Array(raw.length);
  for(let i=0;i<raw.length;i++)bytes[i]=raw.charCodeAt(i);
  return bytes;
}
function send(t,text){
  if(t?.stage!=="connected"){notify("请选择已连接的 SSH 会话。");return;}
  noteShellInput(t,text);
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
async function connect(server,replaceId,batch,saved){
  if(!server)return;
  server=verifiedServer(server);
  if(needsKey(server)){
    if(batch)throw new Error("需要先选择工作区中的私钥。");
    if(!await chooseConnectionKey(server))return;
    const updated=getServer(server.id);
    if(!updated?.managedKeyId||updated.authentication!=="privateKey")return;
    server=verifiedServer(updated);
  }
  let via=await routeLogin(server,batch);
  if(!via||batch?.cancelled)return;
  if(server.protocol==="rdp")return launchDesktop(server,batch);
  let secretText,saveAfterLogin=false;
  if(!server.hasPassword&&server.authentication==="password"){
    const pwd=secret(),save=check("登录成功后加密保存到当前工作区");
    secretText=await modal("SSH 登录",[paragraph(server.username+"@"+server.host+":"+server.port,""),
      label("登录密码",pwd),save],"连接",()=>{saveAfterLogin=save.firstChild.checked;return pwd.value;},batchPrompt(batch));
    pwd.value="";
    if(secretText===null||batch?.cancelled)return;
  }
  const detached=!!(replaceId&&app.tabs.get(replaceId)?.detached);
  if(replaceId)await closeTab(replaceId,true);
  server=verifiedServer(server);
  const prior=app.active;
  const t=createTerminal(server,crypto.randomUUID(),batch,!saved&&!!prior&&prefs().autoSelect===false),{id,term}=t;
  t.detached=detached;
  if(saved)restoreView(t,saved);
  term.writeln("正在连接 "+server.host+"…");
  try{
    const expectedRevision=app.state.revision;
    const opening=api("session.open",{...dimensions(t),previousId:replaceId,title:server.name+" · "+server.username+"@"+endpoint(server),serverId:server.id,expectedVersion:server.version,secret:secretText,...via});
    via=undefined;
    if(!saveAfterLogin)secretText=undefined;
    await opening;
    if(!app.tabs.has(id)||t.stage!=="pending")return;
    t.stage="connected";
    void restoreFileQueue(t);
    rememberVisit(server);
    if(saveAfterLogin&&secretText){
      try{
        const latest=await mutate("server.save",{id:server.id,password:secretText,expectedRevision});
        t.server=latest.servers.find(s=>s.id===server.id)||t.server;
      }catch{notify("登录成功，密码未保存。连接资料已变化或工作区不可写，请在连接编辑器中核对。");}
      finally{secretText=undefined;}
    }
    await api("session.resize",dimensions(t));
    if(t.stage!=="connected")return;
    renderTabs();
    if(currentTab()===t){tabDetails();pollMonitor();if(!$("modal").open)term.focus();}
    return t;
  }catch(e){
    if(app.tabs.has(id)){
      ended(t,e.message);
      if(batch)throw e;
    }
  }finally{secretText=undefined;t.batch=null;}
}
function ended(t,error){
  if(t.stage==="closed")return;
  clearZModem(t);
  t.stage="closed";t.listed=null;t.snapshot=null;
  endFileQueue(t);
  const key=chordFor(hotkeys.find(a=>a[0]==="reconnect"));
  t.term.writeln("\r\n"+(error||"连接断开")+"  "+(key.virtualKey?"按 "+chordLabel(key)+" 或":"")+"点击「重新连接」。");
  renderTabs();if(currentTab()===t)tabDetails();
}
async function disconnect(id){
  const t=app.tabs.get(id);if(!t)return;
  await api("session.close",{sessionId:id});
  if(app.tabs.has(id))ended(t);
}
async function closeTab(id,replacing=false){
  const t=app.tabs.get(id);if(!t||t.closing)return;
  t.closing=true;
  try {await api("session.close",{sessionId:id});}
  finally{
    if(t.detached&&!replacing)await api("app.forget",{sessionId:id}).catch(()=>{});
    forgetTab(t);
  }
}
async function reconnect(id){
  const s=app.tabs.get(id)?.server;
  if(!s)throw new Error("这个连接已被删除。");
  if(app.tabs.get(id)?.stage!=="closed")return;
  await connect(s,id);
}
async function onBridge(message){
  if(message.event==="search.query")return collectTerminalMatches(message);
  if(message.event==="search.reveal")return revealTerminalMatch(message);
  if(message.event==="files.drop"){
    if(message.error)return notify(message.error);
    if(!currentTab()?.dir||!canQueue(currentTab())||currentTab().listing||app.dock!=="files")return notify("请先打开目标目录并等待当前传输完成。");
    return upload(currentTab(),false,message.selected);
  }
  if(message.event==="layout.restore"){
    let completed=false;
    try{completed=await restoreWindow(message.view);}
    finally{await api("app.restored",{completed});}
    return;
  }
  if(message.event.startsWith("tab."))return receiveTab(message);
  if(message.event==="sftp.bytes")return fileProgress(message);
  if(message.event==="connection.clipboard"){if(app.state?.unlocked)app.state.clipboard=message.clipboard;return;}
  if(message.event==="workspace.changed"){setState(message.state);return;}
  if(message.event==="rdp.changed"){await refreshDesktops();return;}
  if(message.event==="sftp.progress"){
    if(app.transfer===message.operationId&&message.sessionId)return updateBatchProgress(message);
    if(app.transfer===message.operationId)status("多机上传　已处理 "+message.completed+" / "+message.total+"　成功 "+message.uploaded+"　跳过 "+message.skipped);
    return;
  }
  if(message.event==="offline"){
    for(const t of app.tabs.values())ended(t,message.error);
    notify(message.error);return;
  }
  const t=app.tabs.get(message.sessionId);if(!t)return;
  if(message.event==="session.inputSent")return noteShellInput(t,undefined,message.revision);
  if(message.event==="session.focus")return activate(t.id);
  if(message.event==="session.refreshFiles"){if(t.dir&&!t.listing)void listFiles(t,t.dir);return;}
  if(message.event==="session.zmodem")return zModemEvent(t,message);
  const sessionId=t.id;
  if(message.event==="session.output"){
    const {seq}=message,bytes=outputBytes(message.data);
    const parsed=beginShellOutput(t,bytes,seq);
    // xterm keeps its largest UTF-32 parse buffer. Queue zero-copy slices
    // at its initial size, with just one completion and ACK per bridge frame.
    let offset=0;
    while(bytes.length-offset>4096){
      let end=offset+4096;
      // Never introduce a split inside a UTF-8 code point. Bound the
      // look-back even when the remote stream contains invalid bytes.
      while(end>offset+4093&&(bytes[end]&0xc0)===0x80)end--;
      t.term.write(bytes.subarray(offset,end));offset=end;
    }
    t.term.write(offset?bytes.subarray(offset):bytes,()=>{parsed();api("session.ack",{sessionId,seq}).catch(()=>{});});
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
function createTerminal(server,id,batch=null,background=false){
  const pane=el("div","pane");
  const term=new Terminal({...terminalOptions(),allowProposedApi:true,macOptionIsMeta:true});
  const fit=new FitAddon.FitAddon();term.loadAddon(fit);
  const t={id,server,batch,summary:connectionSummary(server),pane,term,fit,stage:"pending",dir:null,listed:null,snapshot:null};
  app.tabs.set(id,t);$("panes").append(pane);
  watchFileDirectory(t);
  // A background connection can parse output without a DOM renderer.
  // Color reports and palette changes require xterm's browser theme service.
  if(background){
    for(const osc of [4,10,11,12,104,110,111,112])term.parser.registerOscHandler(osc,()=>{
      if(!term.element){
        term.open(pane);
        if(pane.classList.contains("sleeping"))term.element.remove();
      }
      return false;
    });
  }
  term.parser.registerOscHandler(52,()=>true);
  term.onWriteParsed(()=>{
    if(pane.classList.contains("sleeping")){
      unmountTermView(t);
      terminalHistory.schedule(t);
    }
  });
  installTerminalActions(t);
  term.onData(text=>{
    if(t.stage==="connected")send(t,text);
  });
  term.onResize(()=>{if(t.stage==="connected") api("session.resize",dimensions(t)).catch(()=>{});});
  if(background){layoutTerminals();renderTabs();renderTree();}
  else activate(id);
  return t;
}
