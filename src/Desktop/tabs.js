"use strict";
function forgetTab(t){
  if(app.tabs.get(t.id)!==t)return;
  app.tabs.delete(t.id);
  const next=app.splitPair?.find(id=>app.tabs.has(id))||[...app.tabs.keys()].at(-1)||null;
  if(app.find?.t===t)closeFind();
  terminalHistory.cancel(t);
  clearTimeout(t.sleepTimer);clearTimeout(t.browser?.timer);cancelAnimationFrame(t.sleepFrame);
  // A dismissed context menu can still own handlers closing over this tab.
  if($("context").hidden)$("context").replaceChildren();
  t.term.dispose();t.pane.remove();t.tab?.remove();
  activate(app.active===t.id?next:app.active);
}
// Unmount the view and its per-terminal stylesheets. The parser, selection,
// viewport, modes and both buffers stay live. Only discard the painted spans.
function sleepTerm(t){
  if(!t.pane.classList.contains("inactive")||t.pane.classList.contains("sleeping"))return false;
  clearTimeout(t.sleepTimer);t.sleepTimer=null;
  t.pane.classList.add("sleeping");
  terminalHistory.schedule(t,true);
  unmountTermView(t);
  return true;
}
function unmountTermView(t){
  const view=t.term.element;
  if(!view)return;
  view.remove();
  // Scrolling output can queue a selection redraw even while off-screen.
  cancelAnimationFrame(t.sleepFrame);
  t.sleepFrame=requestAnimationFrame(()=>{
    t.sleepFrame=null;
    for(const row of view.querySelectorAll(".xterm-rows > div"))if(row.firstChild)row.replaceChildren();
  });
}
function wakeTerm(t){
  clearTimeout(t.sleepTimer);t.sleepTimer=null;
  cancelAnimationFrame(t.sleepFrame);t.sleepFrame=null;
  if(t.pane.classList.contains("sleeping")){
    terminalHistory.cancel(t);
    t.pane.classList.remove("sleeping");
  }
  const view=t.term.element;
  if(!view)t.term.open(t.pane);
  else if(view.parentNode!==t.pane){
    t.pane.append(view);
    // A font or scale change while detached may have measured zero-width
    // spans. Recheck the cell size and the DOM renderer's glyph spacing.
    t.term.resize(t.term.cols,t.term.rows);
    t.term._core?._renderService?.handleCharSizeChanged?.();
    t.term.refresh(0,t.term.rows-1);
  }
}
function sleepBackground(){
  let count=0;
  for(const t of app.tabs.values())if(sleepTerm(t))count++;
  notify(uiText("后台终端已暂停绘制")+" · "+count);
}
function layoutTerminals(){
  const pair=app.splitPair;
  if(pair?.some(id=>!app.tabs.has(id))||(app.active&&pair&&!pair.includes(app.active)))app.splitPair=null;
  const enabled=app.active&&app.splitPair;
  const divider=$("paneDivider");
  divider.hidden=!enabled;
  const side=app.verticalSplit?"top":"left",opposite=app.verticalSplit?"bottom":"right";
  divider.className=app.verticalSplit?"vertical":"";
  const pct=(app.splitRatio||50)+"%";
  divider.style.cssText=side+":calc("+pct+" - 2px)";
  for(const t of app.tabs.values()){
    const index=enabled?enabled.indexOf(t.id):-1;
    const inactive=index===-1&&app.active!==t.id;
    t.pane.classList.toggle("inactive",inactive);
    if(!inactive){
      wakeTerm(t);
    }else if(!t.sleepTimer&&!t.pane.classList.contains("sleeping")){
      t.sleepTimer=setTimeout(()=>sleepTerm(t),5000);
    }
    t.pane.classList.toggle("focusedPane",index!==-1&&app.active===t.id);
    t.pane.style.inset="0px";
    if(index!==-1)t.pane.style[index?side:opposite]="calc("+(index?pct:"100% - "+pct)+" + 2px)";
  }
}
function splitTerminals(id,vertical=false){
  const other=app.active&&app.active!==id?app.active:[...app.tabs.keys()].find(k=>k!==id);
  if(!other){notify("请先打开两个 SSH 标签。");return;}
  app.splitPair=[other,id];app.verticalSplit=vertical;app.splitRatio=50;
  activate(id);
}
function bindSplit(){
  const divider=el("div");divider.id="paneDivider";divider.hidden=true;divider.role="separator";
  $("panes").append(divider);
  divider.onpointerdown=e=>{
    divider.setPointerCapture(e.pointerId);
    divider.onpointermove=p=>{
      if(!divider.hasPointerCapture(p.pointerId))return;
      const r=$("panes").getBoundingClientRect();
      const fraction=app.verticalSplit?(p.clientY-r.top)/r.height:(p.clientX-r.left)/r.width;
      app.splitRatio=Math.max(20,Math.min(80,100*fraction));layoutTerminals();fitActive();
    };
  };
  divider.ondblclick=()=>{app.splitRatio=50;layoutTerminals();fitActive();};
}
function cycleTab(step){
  const ids=[...app.tabs.keys()],i=ids.indexOf(app.active);
  if(ids.length)activate(ids[i<0?(step===1?0:ids.length-1):(i+ids.length+step)%ids.length]);
}
async function closeSet(except){
  const list=[...app.tabs.values()].filter(t=>t.id!==except);
  if(!list.length)return;
  if(list.some(t=>t.stage!=="closed")&&!await ask(except?"关闭其他标签":"关闭全部标签","将关闭本窗口的 "+list.length+" 个标签，对应会话和隧道也会断开。","关闭",true))return;
  for(const t of list)await closeTab(t.id);
}
async function reconnectAll(){
  const list=[...app.tabs.values()].filter(t=>t.stage==="closed");
  if(!list.length){notify("没有需要重连的标签。");return;}
  if(list.length>1&&!await ask("连接全部","重新连接本窗口已断开的 "+list.length+" 个标签？","连接"))return;
  let index=0;
  async function next(){
    while(index<list.length){
      const tab=list[index++];
      if(app.tabs.has(tab.id))await reconnect(tab.id).catch(e=>notify(e.message));
    }
  }
  await Promise.all(Array.from({length:Math.min(list.length,4)},next));
}
async function detachTab(t,returning=false,drag=false){
  if(!t||!["connected","closed"].includes(t.stage))throw new Error("请等待连接完成。");
  if(t.zmodem||t.moving||t.closing||app.transfer||app.batchOpening)throw new Error("请等待当前操作结束。");
  if(hasUnfinishedFiles(t))throw new Error(uiText("请先完成或清除队列中未完成的传输，再拆出标签。"));
  t.moving=true;
  try{await api(returning?"app.return":"app.detach",{sessionId:t.id,closed:t.stage==="closed",drag});}
  catch(error){t.moving=false;throw error;}
}
async function receiveTab(message){
  const {sessionId,server,screen,dir}=message;
  if(message.event==="tab.adopt"){
    const t=createTerminal(server,sessionId);
    fileView(t).follow=message.follow!==false;
    if(dir)fileView(t).pending=dir;
    t.stage=message.closed?"closed":"connected";t.detached=message.detached;
    noteShellInput(t,undefined,message.revision);
    if(!message.closed)void restoreFileQueue(t);
    // Replay the rendered screen, never terminal input or credentials.
    t.term.write(screen,()=>{if(app.tabs.has(t.id))t.term.scrollToBottom();});
    renderTabs();tabDetails();pollMonitor();
    if(!message.closed)await api("session.resize",dimensions(t));
    return;
  }
  const t=app.tabs.get(sessionId);
  if(message.event==="tab.returnRequest"){
    if(!t||app.tabs.size!==1)return api("app.closeWindow");
    if(t.moving)return;
    if(t.zmodem||app.batchOpening||app.transfer||hasUnfinishedFiles(t)||$("modal").open)
      return api("app.closeWindow");
    return detachTab(t,true);
  }
  if(!t)return;
  if(message.event==="tab.cancel"){t.moving=false;return;}
  if(message.event!=="tab.freeze")return;
  try{
    if(!["connected","closed"].includes(t.stage)||t.zmodem||app.transfer||hasUnfinishedFiles(t)||t.closing)throw new Error("当前标签正在传输或关闭。");
    t.moving=true;
    await new Promise(done=>t.term.write(new Uint8Array(),done));
    const serializer=new SerializeAddon.SerializeAddon();
    t.term.loadAddon(serializer);
    let ansi;
    try{ansi=serializer.serialize({scrollback:Math.min(t.term.options.scrollback,50000)});}
    finally{serializer.dispose();}
    if(await api("app.handoff",{sessionId,server:t.server,screen:ansi,dir:t.dir||fileView(t).pending,follow:fileView(t).follow})){
      forgetTab(t);
      if(message.returning&&!app.tabs.size)await api("app.closeWindow");
    }else t.moving=false;
  }catch(e){
    await api("app.handoff",{sessionId,cancel:true}).catch(()=>{});t.moving=false;throw e;
  }
}
function attachTabActions(tab,id){
  const t=app.tabs.get(id);
  tab.draggable=true;
  tab.ondragstart=e=>{
    e.dataTransfer.setData("application/x-apex-tab",id);e.dataTransfer.effectAllowed="move";
    app.dragTab=id;
  };
  tab.ondragover=e=>{if(app.dragTab)e.preventDefault();};
  tab.ondrop=e=>{
    if(!app.dragTab)return;
    e.preventDefault();const source=app.dragTab;app.dragTab=null;
    if(source===id||!app.tabs.has(source))return;
    const entries=[...app.tabs],dest=entries.findIndex(([k])=>k===id);
    entries.splice(dest,0,entries.splice(entries.findIndex(([k])=>k===source),1)[0]);
    app.tabs=new Map(entries);activate(source);
  };
  tab.ondragend=guard(async e=>{
    if(app.dragTab!==id)return;
    app.dragTab=null;
    const offscreen=e.clientX<0||e.clientY<0||e.clientX>innerWidth||e.clientY>innerHeight;
    if(offscreen&&t.stage!=="pending")await detachTab(t,false,true);
  });
  tab.oncontextmenu=e=>menu(e,[
    ["plus","复制标签",()=>connect(t.server)],null,
    ...(t.stage==="closed"?[["refresh","连接",()=>reconnect(id)]]:[]),
    ["network","连接全部",reconnectAll],
    ...(t.stage!=="closed"?[["stop","断开",()=>disconnect(id)]]:[]),null,
    ...(t.stage!=="pending"?[["external","移至新窗口",()=>detachTab(t)]]:[]),
    ...(t.stage!=="pending"&&t.detached?[["panel",tr("移回原窗口","Return to original window","移回原視窗"),()=>detachTab(t,true)]]:[]),
    ...(app.tabs.size>1?[["panel","左右分屏",()=>splitTerminals(id)],["grid","上下分屏",()=>splitTerminals(id,true)]]:[]),
    ...(app.splitPair?[["terminal","取消分屏",()=>{app.splitPair=null;activate(id);}]]:[]),
    null,["x","关闭",()=>closeTab(id)],["x","关闭其他",()=>closeSet(id)],["x","关闭全部",()=>closeSet(null)]
  ]);
}
