"use strict";
function workspaceMenu(e){
  menu(e,[["plus","新建工作区",createWorkspace],["folder","切换工作区",switchWorkspace],["lock","锁定工作区",async()=>{
    requireIdle();await mutate("workspace.lock");
  }],null,["import","导入加密备份",restoreWorkspace],["export","导出加密备份",exportWorkspace],
    ["key","导入本机私钥",importKey],["trash","回收站",showTrash],null,["network","VLESS 节点管理",nodeManager],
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
  bind("import",restoreWorkspace);bind("importBackup",restoreWorkspace);bind("export",exportWorkspace);
  bind("key",importKey);bind("info",showAbout);bind("batch",batchUpload);
  bind("nodes",()=>nodeManager());bind("batchRoute",()=>assignNodes(selectedServers()));
  bind("rdpRoutes",desktopManager);
  bind("addGroup",()=>groupEditor());
  for(const id of ["newServer","addServer","newTab"])bind(id,()=>serverEditor());
  bind("sideToggle",()=>toggleSidebar());
  bind("filesTab",()=>showDock("files"));bind("cmdTab",()=>showDock("commands"));
  bind("collapse",()=>showDock(app.dock));bind("interrupt",()=>{const t=currentTab();send(t,"\x03");t?.term.focus();});
  bind("retry",()=>reconnect(app.active));
  bind("homeFolder",()=>listFiles(currentTab()));bind("reload",()=>listFiles(currentTab(),currentTab()?.dir));
  bind("up",()=>listFiles(currentTab(),(currentTab()?.dir||"/").replace(/\/+$/,"").replace(/\/[^/]+$/,"")||"/"));
  bind("upload",()=>upload(currentTab()));bind("download",()=>download(currentTab(),currentTab()?.selected));
  bind("stopOpening",()=>{if(app.batchOpening){app.batchOpening.cancelled=true;$("stopOpening").hidden=true;}});
  bind("cancelTransfer",async()=>{if(app.transfer)await api("sftp.cancel",{operationId:app.transfer});});
  bind("newCommand",()=>editCommand());bind("newCommandGroup",newCommandGroup);
  $("commandGroups").onchange=e=>{app.commandGroup=e.target.value;renderCommands();};
  $("path").onkeydown=guard(e=>{
    if(e.key==="Enter")return listFiles(currentTab(),absoluteDir(e.target.value.trim()));
    if(e.key==="Escape")currentTab()?.term.focus();
  });
  $("search").oninput=e=>{
    app.filter=e.target.value.trim().toLowerCase();app.group=null;renderTree();renderHome();
  };
  $("search").onkeydown=guard(e=>{
    if(e.key==="Escape"){$("search").value=app.filter="";renderTree();renderHome();currentTab()?.term.focus();}
    if(e.key==="Enter"){
      const rows=homeRows();
      if(rows.length===1)return connect(rows[0]);activate(null);
    }
  });
  document.addEventListener("keydown",guard(async e=>{
    if($("modal").open||!app.state?.unlocked)return;
    const k=e.key.toLowerCase(),command=app.platform==="darwin"?e.metaKey:e.ctrlKey;
    if(command&&k==="k"&&(!e.target.closest(".pane")||e.shiftKey||e.metaKey)){
      e.preventDefault();toggleSidebar(true);$("search").focus();$("search").select();
    }else if(command&&(e.shiftKey||e.metaKey)&&k==="w"&&app.active){
      e.preventDefault();await closeTab(app.active);
    }else if(command&&(e.shiftKey||e.metaKey)&&k==="t"){
      e.preventDefault();await serverEditor();
    }else if(e.altKey&&/^[1-9]$/.test(k)){
      const t=[...app.tabs.keys()][Number(k)-1];
      if(t){e.preventDefault();activate(t);}
    }
  }));
  draggable("sideSize","--left",e=>Math.min(innerWidth*.42,Math.max(200,e.clientX)));
  draggable("split","--dock",e=>Math.max(112,innerHeight-e.clientY-$("status").parentElement.offsetHeight));
  new ResizeObserver(fitActive).observe($("panes"));
  window.addEventListener("beforeunload",e=>{
    if(app.transfer||app.batchOpening||!$("rdpRoutes").hidden||[...app.tabs.values()].some(t=>t.stage!=="closed")){
      e.preventDefault();e.returnValue=false;
    }
  });
  window.apex.subscribe(guard(onBridge));
  setInterval(pollMonitor,5000);
  showDock("files",false);
}
async function start(){
  const info=await api("app.info");Object.assign(app,info);
  $("version").textContent="版本 "+info.version;
  $("left").querySelector("kbd").textContent=app.platform==="darwin"?"⌘ K":"Ctrl K";
  const state=await api("workspace.state");
  if(state.id&&state.workspaces.find(w=>w.id===state.id)?.protected===false){
    try{await mutate("workspace.unlock",{id:state.id});return;}catch(e){notify(e.message);}
  }
  setState(state);
}
configure();
start().catch(e=>$("welcomeBody").replaceChildren(paragraph(e.message),btn("重试",start)));
