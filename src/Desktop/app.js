"use strict";
function workspaceMenu(e){
  menu(e,[["external","新建窗口",()=>api("app.window")],["search","最近连接",showRecent],["search","跨窗口搜索",()=>searchTerminals()],["panel","工作现场…",layoutManager],["grid","会话总览",showDashboard],["terminal","休眠后台终端",sleepBackground],
    ["terminal","资源监控与进程",()=>showMonitor()],["network","多地点 Ping",()=>showPing()],["network",uiText("当前连接路由"),traceConnection],["folder",uiText("打开下载目录"),()=>api("app.local",{action:"open"})],["settings","选项…",()=>showOptions()],null,["plus","新建工作区",createWorkspace],["folder","切换工作区",switchWorkspace],["key","工作区主密码",changePassword],["lock","锁定工作区",async()=>{
    requireIdle();await mutate("workspace.lock");
  }],null,["import","导入中心",importCenter],["export","导出加密备份",exportWorkspace],
    ["key","密钥管理",keyManager],["trash","回收站",showTrash],null,["network","VLESS 节点管理",nodeManager],
    ["network","批量设置 VLESS",()=>assignNodes(selectedServers())],["rdp","远程桌面代理",desktopManager],null,["info","关于 ApexShell",showAbout]]);
}
function toggleSidebar(visible=$("left").hidden){
  $("left").hidden=$("sideSize").hidden=!visible;
  fitActive();
}
function configure(){
  for(const node of document.querySelectorAll("[data-icon]")){
    node.prepend(icon(node.dataset.icon));
    if(node.title)node.setAttribute("aria-label",node.title);
  }
  bind("menu",workspaceMenu);bind("space",switchWorkspace);
  bind("import",importCenter);bind("importBackup",restoreWorkspace);bind("export",exportWorkspace);
  bind("key",keyManager);bind("dashboard",showDashboard);bind("options",()=>showOptions());bind("info",showAbout);bind("batch",batchUpload);
  bind("nodes",()=>nodeManager());bind("batchRoute",()=>assignNodes(selectedServers()));
  bind("rdpRoutes",desktopManager);
  bind("addGroup",()=>groupEditor());
  for(const id of ["newServer","addServer"])bind(id,()=>serverEditor());
  bind("newTab",()=>quickFocus(true));bind("folders",folderMenu);bind("directoryTools",connectionTools);
  document.querySelector(".tableWrap").oncontextmenu=e=>{
    if(!e.target.closest("tr,button,input"))connectionTools(e);
  };
  $("tabs").addEventListener("wheel",e=>{
    if(!e.deltaY||e.ctrlKey||e.metaKey||e.shiftKey||e.altKey||$("modal").open||app.tabs.size<2||!app.active)return;
    const keys=[...app.tabs.keys()],i=keys.indexOf(app.active),id=keys[i+Math.sign(e.deltaY)];
    e.preventDefault();
    if(id)activate(id);
  },{passive:false});
  bind("sideToggle",()=>toggleSidebar());
  bind("filesTab",()=>showDock("files"));bind("cmdTab",()=>showDock("commands"));
  bind("collapse",()=>showDock(app.dock));bind("interrupt",()=>{const t=currentTab();send(t,"\x03");t?.term.focus();});
  bind("retry",()=>reconnect(app.active));
  bind("homeFolder",()=>browseDirectory(currentTab()));bind("reload",()=>listFiles(currentTab(),currentTab()?.dir));
  bind("up",()=>browseDirectory(currentTab(),(currentTab()?.dir||"/").replace(/\/+$/,"").replace(/\/[^/]+$/,"")||"/"));
  bind("upload",()=>upload(currentTab()));bind("download",()=>download(currentTab(),currentTab()?.selected));
  bind("stopOpening",()=>{if(app.batchOpening){app.batchOpening.cancelled=true;$("stopOpening").hidden=true;}});
  bind("cancelTransfer",async()=>{if(app.transfer)await api("sftp.cancel",{operationId:app.transfer});});
  bind("newCommand",()=>editCommand());bind("newCommandGroup",newCommandGroup);
  $("commandGroups").onchange=e=>{app.commandGroup=e.target.value;renderCommands();};
  $("path").onkeydown=guard(e=>{
    if(e.isComposing||e.keyCode===229)return;
    if(e.key==="Enter")return browseDirectory(currentTab(),absoluteDir(e.target.value.trim()));
    if(e.key==="Escape")currentTab()?.term.focus();
  });
  $("search").oninput=e=>{
    directory.filterFolded=false;app.filter=e.target.value.trim().toLowerCase();app.group=null;renderTree();renderHome();
  };
  $("search").onkeydown=guard(e=>{
    if(e.isComposing||e.keyCode===229)return;
    if(e.key==="Escape"){$("search").value=app.filter="";renderTree();renderHome();currentTab()?.term.focus();}
    if(e.key==="ArrowDown"&&homeRows().length){
      e.preventDefault();activate(null);
      const first=$("rows").firstElementChild;
      first?.click();first?.focus();return;
    }
    if(e.key==="Enter"){
      const rows=homeRows();
      if(rows.length===1)return connect(rows[0]);activate(null);
    }
  });
  configureHotkeys();bindLayout();bindSplit();configureColumns();configureCommands();
  draggable("sideSize","--left",e=>Math.min(innerWidth*.42,Math.max(200,e.clientX)));
  draggable("split","--dock",e=>Math.max(112,innerHeight-e.clientY-$("status").parentElement.offsetHeight));
  new ResizeObserver(fitActive).observe($("panes"));
  window.addEventListener("beforeunload",e=>{
    if(app.state?.settings?.confirmClose||app.transfer||app.batchOpening||!$("rdpRoutes").hidden||[...app.tabs.values()].some(t=>t.stage!=="closed")){
      e.preventDefault();e.returnValue=false;
    }
  });
  window.apex.subscribe(guard(onBridge));
  setInterval(pollMonitor,3000);
  showDock("files",false);
}
async function start(){
  const info=await api("app.info");Object.assign(app,info);
  $("version").textContent="版本 "+info.version;
  $("left").querySelector("kbd").textContent=app.platform==="darwin"?"⌘ K":"Ctrl K";
  const state=await api("workspace.state");
  if(!state.unlocked&&state.id&&state.workspaces.find(w=>w.id===state.id)?.protected===false){
    try{await mutate("workspace.unlock",{id:state.id});return;}catch(e){notify(e.message);}
  }
  setState(state);
}
if(location.hash==="#tools"){
  startTool().catch(error=>{document.body.replaceChildren(paragraph(error.message));});
}else{
configure();
start().then(async()=>{await api("app.ready");if(app.state?.unlocked)await refreshDesktops();}).catch(e=>$("welcomeBody").replaceChildren(paragraph(e.message),btn("重试",start)));
}
