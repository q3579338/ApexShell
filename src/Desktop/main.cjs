"use strict";
const {app,BrowserWindow,ipcMain,clipboard,dialog,shell,Menu,session} = require("electron");
const net = require("node:net");
const {randomUUID} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const {pathToFileURL} = require("node:url");
const {Bridge} = require("./bridge.cjs");

app.setName("ApexShell");
const mac = process.platform === "darwin";
const appearance=require("./appearance.cjs");
const tray=require("./tray.cjs").createTrayController(require("electron"),path.join(__dirname,"icon.png"),mac);
const page = pathToFileURL(path.join(__dirname,"index.html")).href;
const repo = "https://github.com/q3579338/ApexShell";
const methods = new Set([
  "commandHistory.list","commandHistory.record","commandHistory.toggle","commandHistory.clear",
  "history.visit","history.list","history.clear","layout.load","workspace.password","workspace.state","workspace.create","workspace.unlock","workspace.lock","workspace.switch",
  "workspace.preview","workspace.restore","workspace.export","server.save","server.delete",
  "group.save","group.delete","trash.restore","key.import","command.save","command.delete","commandGroup.save","commandGroup.delete",
  "node.parse","node.details","node.save","node.delete","node.apply","node.clear","rdp.list","rdp.close",
  "session.zUpload","session.zDownload","session.zCancel","session.speed","session.stopProcess","session.ping","session.open","session.trust","session.input","session.resize","session.ack","session.close","session.monitor",
  "settings.save","server.move","import.preview","import.folder","import.key","import.apply","import.cancel","key.rename","key.delete",
  "sftp.create","sftp.rename","sftp.remove","sftp.chmod","sftp.openText","sftp.saveText","sftp.downloadMany","sftp.uploadFolder",
  "sftp.pause","sftp.resume","sftp.list","sftp.upload","sftp.download","sftp.batchUpload","sftp.cancel"
]);
const fileKinds = new Map([
  ["workspace.export","saveBackup"],["workspace.preview","backup"],["workspace.restore","backup"],
  ["session.zUpload","zUpload"],["session.zDownload","zDownload"],
  ["import.preview","connections"],["import.folder","connectionFolder"],["import.key","key"],
  ["sftp.downloadMany","downloadFolder"],["sftp.uploadFolder","sourceFolder"],
  ["sftp.upload","source"],["sftp.download","download"],["sftp.batchUpload","source"],["key.import","key"]
]);
let bridge, rdpFolder;
const windows=new Set(), links=new Map(), moves=new Map(), operations=new Map();
const sendTo=(w,data)=>{if(w&&!w.isDestroyed()&&!w.webContents.isDestroyed())w.webContents.send("apex:event",data);};
function relay(data,except){
  for(const target of windows)if(target!==except)sendTo(target,data);
}
function route(data){
  if(data.event==="offline")links.clear();
  if(data.event.startsWith("sftp."))return sendTo(operations.get(data.operationId),data);
  if(!data.event.startsWith("session."))return relay(data);
  const link=links.get(data.sessionId);
  if(!link)return;
  if(data.event==="session.closed"){
    cancelMove(data.sessionId);
    links.delete(data.sessionId);
  }
  if(data.event==="session.output"&&captures.size){
    for(const capture of captures){
      const item=capture.get(data.sessionId);
      if(item&&item.bytes<16384){
        const chunk=Buffer.from(data.data,"base64");
        item.chunks.push(chunk.subarray(0,16384-item.bytes));item.bytes+=chunk.length;
      }
    }
  }
  if(link.hold)link.hold.push(data);
  else sendTo(link.window,data);
}
function cancelMove(id){
  const move=moves.get(id);
  if(!move)return;
  clearTimeout(move.timeout);moves.delete(id);
  const link=links.get(id);
  if(link){
    for(const data of link.hold||[])sendTo(link.window,data);
    link.hold=null;
    sendTo(link.window,{event:"tab.cancel",sessionId:id});
  }
}
let quitting=false,exitSnapshot=false;
function finishRestore(target,completed){
  const pending=toRestore.get(target);
  if(!pending)return;
  toRestore.delete(target);
  pending.resolve(completed);
}
function dropWindow(w){
  if(!windows.delete(w))return;
  tray.dropped(w);
  const view=layouts.get(w);
  if(view?.tabs.length&&(!quitting||!exitSnapshot)){
    exitSnapshot=quitting;
    try{saveLayouts(view.workspaceId,true).catch(()=>{});}catch{}
  }
  layouts.delete(w);finishRestore(w,false);
  for(const [target,pending] of toRestore)if(pending.owner===w)finishRestore(target,false);
  for(const pending of lookups.values())if(pending.owner===w)pending.finish();
  for(const [operationId,owner] of operations)if(owner===w)bridge.request("sftp.cancel",{operationId}).catch(()=>{});
  for(const [k,p] of picks)if(p.owner===w)picks.delete(k);
  for(const [id,move] of moves)if(move.target===w)cancelMove(id);
  for(const [id,link] of links){
    if(link.window!==w)continue;
    cancelMove(id);links.delete(id);
    bridge.request("session.close",{sessionId:id}).catch(()=>{});
  }
}
async function broadcast({sessionIds,data,compare}){
  if(!Array.isArray(sessionIds)||typeof data!=="string"||data.length>128*1024)
    throw new Error("请检查目标会话及命令长度。");
  const ids=[...new Set(sessionIds)],failures=[];
  const capture=new Map();
  if(compare)captures.add(capture);
  let index=0;
  async function worker(){
    while(index<ids.length){
      const sessionId=ids[index++];
      try{
        if(!links.get(sessionId)?.live)throw new Error("会话已断开。");
        if(compare)capture.set(sessionId,{chunks:[],bytes:0});
        await bridge.request("session.input",{sessionId,data});
      }catch(error){failures.push({sessionId,error:error.message});}
    }
  }
  try{
    await Promise.all(Array.from({length:Math.min(8,ids.length)},worker));
    if(compare)await new Promise(done=>setTimeout(done,3000));
    const samples=[...capture].map(([sessionId,item])=>({sessionId,
      text:Buffer.concat(item.chunks).toString("utf8"),truncated:item.bytes>16384}));
    return {sent:ids.length-failures.length,failures,samples};
  }finally{captures.delete(capture);}
}
const captures=new Set(),layouts=new Map(),toRestore=new Map();
function saveLayouts(workspaceId,lastExit=false){
  const views=[...layouts.values()].filter(v=>v.workspaceId===workspaceId&&v.tabs.length);
  if(!views.length)throw new Error("当前没有可保存的 SSH 标签。");
  return bridge.request("layout.save",{windows:views,workspaceId,lastExit});
}
// Search stays in each renderer. Only the requesting window receives matching excerpts.
const lookups=new Map();
function searchWindows(window,{query,matchCase}){
  if(typeof query!=="string"||!query.trim()||query.length>128)throw new Error("请输入 1 至 128 个字符。");
  for(const pending of lookups.values())if(pending.owner===window)pending.finish();
  const key=randomUUID(),waiting=new Set(windows),items=[];
  return new Promise(resolve=>{
    const finish=()=>{clearTimeout(timer);lookups.delete(key);resolve({items,missing:waiting.size});};
    const timer=setTimeout(finish,5000);
    lookups.set(key,{owner:window,waiting,items,finish});
    relay({event:"search.query",key,query,owner:window.id,matchCase:!!matchCase});
  });
}
function collectHits(window,{key,hits}){
  const entry=lookups.get(key);
  if(!entry||!entry.waiting.delete(window))return false;
  if(Array.isArray(hits))for(const hit of hits.slice(0,80)){
    if(entry.items.length>=400)break;
    if(typeof hit?.id!=="string"||!Number.isSafeInteger(hit.row)||typeof hit.preview!=="string"||typeof hit.name!=="string")continue;
    entry.items.push({id:hit.id,row:hit.row,preview:hit.preview.slice(0,400),name:hit.name.slice(0,160),windowId:window.id});
  }
  if(!entry.waiting.size)entry.finish();
  return true;
}
// Time one TCP handshake with the saved endpoint. No VLESS identifiers are needed.
const nodeChecks=new Map();
async function measureNode(id){
  const {nodes}=await bridge.request("workspace.state",{});
  const node=nodes?.find(n=>n.id===id);
  if(!node)throw new Error("节点已更改，请重新选择。");
  if(nodeChecks.has(id))return nodeChecks.get(id);
  const test=new Promise((resolve,reject)=>{
    const start=performance.now();
    const socket=net.createConnection({host:node.host,port:node.port});
    const timer=setTimeout(()=>finish("测试超时。"),5000);
    function finish(error){
      clearTimeout(timer);socket.destroy();
      if(error)reject(new Error(error));
      else resolve(Math.max(1,Math.round(performance.now()-start)));
    }
    socket.once("connect",()=>finish());
    socket.once("error",()=>finish("无法连接到该节点。"));
  });
  nodeChecks.set(id,test);
  try{return await test;}finally{nodeChecks.delete(id);}
}
const picks = new Map();
const rdpFiles = new Map();
const safeName = name => String(name || "file").replace(/[/\\:*?"<>|\p{Cc}\p{Cf}]/gu,"_").replace(/^\.+/,"_").slice(0,160);

function removeDesktopFile(file) {
  if(!file)return;
  try {fs.unlinkSync(file);} catch {}
  try {fs.rmdirSync(path.dirname(file));} catch {}
}

async function pick(window,{kind,name,multiple,sessionId,requestId}) {
  if (![...fileKinds.values()].includes(kind)) throw new Error("无效的文件操作。");
  if(kind.startsWith("z")&&(!requestId||links.get(sessionId)?.window!==window))throw new Error("会话无效。");
  const save = kind==="zDownload" || kind==="saveBackup" || kind==="download";
  const backup = kind==="saveBackup" || kind==="backup";
  const title = {zUpload:"选择 rz 上传文件",zDownload:"保存 sz 下载文件",backup:"打开 ApexShell 备份",saveBackup:"导出加密备份",key:"选择本地私钥",connections:"打开连接配置",connectionFolder:"选择配置文件夹",sourceFolder:"选择上传文件夹",downloadFolder:"选择下载目录",source:"选择上传文件",download:"保存下载文件"}[kind];
  const filters = backup ? [{name:"ApexShell",extensions:["apexbak"]}] : [];
  let file;
  if (save) {
    const defaultPath = path.join(app.getPath("downloads"), backup ? "ApexShell-"+Date.now()+".apexbak" : safeName(name));
    file = (await dialog.showSaveDialog(window,{title,filters,defaultPath})).filePath;
    if (file && backup && !/\.apexbak$/i.test(file)) file += ".apexbak";
    if (file && fs.existsSync(file)) throw new Error("文件已存在，请换一个名称。");
  }
  const many=kind==="source"&&multiple===true;
  const properties=kind.endsWith("Folder")?["openDirectory"]:many?["openFile","multiSelections"]:["openFile"];
  const files=save?(file?[file]:[]):(await dialog.showOpenDialog(window,{title,filters,properties})).filePaths;
  if(files.length>512)throw new Error("每次最多选择 512 个文件。");
  const selected=files.map(f=>{
    const key=randomUUID();
    if(picks.size>=4096)picks.delete(picks.keys().next().value);
    picks.set(key,{kind,file:f,owner:window,sessionId,requestId});
    return {token:key,name:path.basename(f)};
  });
  return many?selected:selected[0]||null;
}

function senderWindow(event){
  const window=BrowserWindow.fromWebContents(event.sender);
  if (!windows.has(window) || event.senderFrame!==event.sender.mainFrame ||
      event.senderFrame.url!==page) throw new Error("请求来源无效。");
  return window;
}
async function dropFiles(event,paths){
  const window=senderWindow(event);
  try{
    if(!Array.isArray(paths)||!paths.length||paths.length>512)throw new Error("每次最多拖入 512 项。");
    const selected=[];
    for(const file of paths){
      if(!path.isAbsolute(file))throw new Error("请拖入本机文件或文件夹。");
      const stat=await fs.promises.lstat(file);
      if(!stat.isDirectory()&&!stat.isFile())throw new Error("请选择普通文件或文件夹，不支持链接。");
      if(!windows.has(window))return;
      const key=randomUUID(),folder=stat.isDirectory(),kind=folder?"sourceFolder":"source";
      if(picks.size>=4096)picks.delete(picks.keys().next().value);
      picks.set(key,{kind,file,owner:window});
      selected.push({name:path.basename(file),token:key,folder});
    }
    sendTo(window,{event:"files.drop",selected});
  }catch(error){sendTo(window,{event:"files.drop",error:error.code?"无法读取拖入的文件。":error.message});}
}
async function request(event,method,data) {
  const window=senderWindow(event);
  const args = {...data};
  if(method==="app.background")return appearance.background(window,args,bridge);
  if(method==="app.measureNode")return measureNode(args.id);
  if(method==="app.search")return searchWindows(window,args);
  if(method==="app.matches")return collectHits(window,args);
  if(method==="app.reveal"){
    const target=[...windows].find(w=>w.id===args.windowId);
    if(!target)throw new Error("该窗口已关闭。");
    if(target.isMinimized())target.restore();
    target.focus();
    sendTo(target,{event:"search.reveal",id:args.id,row:args.row,preview:args.preview});
    return true;
  }
  if(method==="app.window"){createWindow();return true;}
  if(method==="app.layout"){
    const [width,height]=window.getContentSize();
    layouts.set(window,{...args,width,height});return true;
  }
  if(method==="app.saveLayout")return saveLayouts(args.workspaceId);
  if(method==="app.restoreWindow"){
    const target=createWindow();
    if(Number.isInteger(args.width)&&Number.isInteger(args.height))
      target.setContentSize(Math.min(4096,Math.max(820,args.width)),Math.min(2160,Math.max(560,args.height)));
    return new Promise(resolve=>toRestore.set(target,{view:args,owner:window,resolve}));
  }
  if(method==="app.restored"){finishRestore(window,args.completed===true);return true;}
  if(method==="app.fullscreen"){window.setFullScreen(!window.isFullScreen());return true;}
  if(method==="app.copy"){if(typeof args.text==="string"&&args.text)clipboard.writeText(args.text);return true;}
  if(method==="app.paste"){event.sender.paste();return true;}
  if(method==="app.targets")return [...links].filter(([,v])=>v.live).map(([id,v])=>({id,name:v.name,here:v.window===window,windowId:v.window.id}));
  if(method==="app.broadcast")return broadcast(args);
  const id=args.sessionId,link=links.get(id);
  if(method==="app.detach"){
    if(!link?.live||link.window!==window||moves.has(id))throw new Error("请选择已连接的标签。");
    moves.set(id,{target:createWindow(),timeout:setTimeout(()=>cancelMove(id),15000)});
    return true;
  }
  if(method==="app.ready"){
    if(toRestore.has(window)){
      const pending=toRestore.get(window);
      if(!pending.started){
        pending.started=true;
        sendTo(window,{event:"layout.restore",view:pending.view});
      }
    }
    for(const [sessionId,move] of moves){
      if(move.target!==window)continue;
      const source=links.get(sessionId);
      if(!source?.live){cancelMove(sessionId);continue;}
      // Freeze exactly at a bridge event boundary. The PTY already limits unacknowledged bytes.
      source.hold=[];
      sendTo(source.window,{event:"tab.freeze",sessionId});
    }
    return true;
  }
  if(method==="app.handoff"){
    const move=moves.get(id);
    if(link?.window!==window||!link.hold||!move||move.target.isDestroyed())return false;
    if(args.cancel){cancelMove(id);return false;}
    clearTimeout(move.timeout);moves.delete(id);
    link.window=move.target;
    sendTo(link.window,{event:"tab.adopt",sessionId:id,server:args.server,screen:args.screen,dir:args.dir});
    for(const item of link.hold)sendTo(link.window,item);
    link.hold=null;
    return true;
  }
  if (method==="app.info") return {version:app.getVersion(),platform:process.platform};
  if (method==="app.github") { await shell.openExternal(args.releases ? repo+"/releases" : repo); return true; }
  if (method==="app.pick") return pick(window,args);
  if (method==="app.rdp") {
    const {content,leaseId}=await bridge.request("rdp.file",{serverId:args.serverId,expectedVersion:args.expectedVersion});
    let file;
    try {
      rdpFolder ??= fs.mkdtempSync(path.join(app.getPath("temp"),"apex-rdp-"));
      const dir=fs.mkdtempSync(path.join(rdpFolder,"desktop-"));
      // Keep human-readable window titles while staying under Linux filename limits.
      file=path.join(dir,Array.from(safeName(args.name)).slice(0,60).join("")+".rdp");
      fs.writeFileSync(file,"\ufeff"+content,{encoding:"utf16le",mode:0o600,flag:"wx"});
      const reason=await shell.openPath(file);
      if(reason)throw new Error("请先安装支持打开 .rdp 文件的远程桌面客户端，并设置文件关联。");
      if(leaseId){rdpFiles.set(leaseId,file);relay({event:"rdp.changed"},window);}
      else setTimeout(()=>removeDesktopFile(file),180000).unref();
      return {proxied:!!leaseId};
    }catch(error){
      removeDesktopFile(file);
      if(leaseId)await bridge.request("rdp.close",{leaseId}).catch(()=>{});
      throw error;
    }
  }
  if (!methods.has(method)) throw new Error("未知操作。");
  delete args.pathLocal;
  delete args.localPath;
  if (!method.startsWith("sftp.")) delete args.path;
  if (fileKinds.has(method)) {
    const entry = picks.get(args.fileToken);
    if (!entry || entry.owner!==window || entry.kind!==fileKinds.get(method)) throw new Error("请重新选择文件。");
    if(entry.kind.startsWith("z")){
      if(entry.sessionId!==args.sessionId||entry.requestId!==args.requestId)throw new Error("文件选择已过期。");
      picks.delete(args.fileToken);
    }
    args[method.startsWith("sftp.") ? "localPath" : "path"]=entry.file;
    if (method==="sftp.download"||method==="sftp.downloadMany") args.replace=false;
    delete args.fileToken;
  }
  if(windows.size>1&&["workspace.switch","workspace.restore","workspace.create","workspace.lock"].includes(method))
    throw new Error("多个窗口正在共用工作区，请先关闭其他窗口。");
  if(method==="session.open"){
    if(link)throw new Error("会话已打开。");
    const record={window,live:false,name:String(args.title||"SSH")};
    links.set(id,record);
    try{
      const reply=await bridge.request(method,args);
      record.live=true;
      return reply;
    }catch(error){if(links.get(id)===record)links.delete(id);throw error;}
  }
  if(id&&link?.window!==window){
    if(!link&&["session.close","session.ack"].includes(method))return true;
    throw new Error("会话已关闭或已移至其他窗口。");
  }
  if(method==="sftp.batchUpload"&&args.sessionIds?.some(k=>links.get(k)?.window!==window))
    throw new Error("请在本窗口选择上传目标。");
  const control=["sftp.pause","sftp.resume","sftp.cancel"].includes(method)||(method==="session.ping"&&args.cancel===true);
  if(method==="session.ping"&&!control&&(!Array.isArray(args.sessionIds)||args.sessionIds.some(k=>links.get(k)?.window!==window||!links.get(k).live)))
    throw new Error("请重新选择当前窗口的在线测点。");
  const op=args.operationId;
  if(control&&operations.get(op)!==window)throw new Error("当前文件操作已结束。");
  if(op&&!control){
    if(operations.has(op))throw new Error("文件操作已存在。");
    operations.set(op,window);
  }
  let result;
  try{result=method==="settings.save"?await appearance.save(window,args,bridge):await bridge.request(method,args);}
  finally{if(op&&!control)operations.delete(op);}
  if(typeof result?.unlocked==="boolean")tray.update(result);
  if(method!=="workspace.state"&&typeof result?.unlocked==="boolean")relay({event:"workspace.changed",state:result},window);
  if(method==="rdp.close")relay({event:"rdp.changed"},window);
  if (["workspace.unlock","workspace.switch","workspace.restore","workspace.create","workspace.lock"].includes(method)){picks.clear();layouts.clear();}
  if(method==="rdp.list" || method==="rdp.close"){
    for(const [id,file] of rdpFiles){
      if(method==="rdp.list"?result.items.some(x=>x.leaseId===id):args.leaseId!==id)continue;
      removeDesktopFile(file);
      rdpFiles.delete(id);
    }
  }
  if (method==="workspace.export") return {summary:result.summary};
  return result;
}

function createWindow(){
    const window=new BrowserWindow({
      width:1220,height:800,minWidth:820,minHeight:560,show:false,backgroundColor:"#ffffff",
      title:"ApexShell",icon:path.join(__dirname,"icon.png"),
      webPreferences:{preload:path.join(__dirname,"preload.cjs"), sandbox:true, contextIsolation:true,
        nodeIntegration:false,webSecurity:true,webviewTag:false,devTools:false,spellcheck:false}
    });
    window.webContents.setAudioMuted(true);
    windows.add(window);
    window.on("close",event=>tray.close(event,window,windows.size===1,quitting));
    window.once("closed",()=>dropWindow(window));
    window.webContents.once("did-fail-load",()=>finishRestore(window,false));
    window.webContents.once("render-process-gone",()=>{dropWindow(window);if(!window.isDestroyed())window.destroy();});
    window.webContents.setWindowOpenHandler(()=>({action:"deny"}));
    window.webContents.on("will-navigate",event=>event.preventDefault());
    window.webContents.on("will-attach-webview",event=>event.preventDefault());
    window.webContents.on("will-prevent-unload",event=>{
      const last=windows.size===1;
      const choice=dialog.showMessageBoxSync(window,{type:"question",title:last?"退出 ApexShell":"关闭当前窗口",
        message:last?"退出将断开 SSH 会话、端口转发和远程桌面代理，并停止文件传输。确定退出吗？":"当前窗口中的会话、端口转发和传输将停止。其他窗口和远程桌面代理会保持运行。",buttons:["取消",last?"退出":"关闭窗口"],defaultId:0,cancelId:0});
      if(choice===1) event.preventDefault();
      else quitting=exitSnapshot=false;
    });
    window.once("ready-to-show",()=>window.show());
    window.loadURL(page);
    return window;
}

if (!app.requestSingleInstanceLock()) app.quit();
else {
  app.on("second-instance",()=>{ if(bridge&&!tray.restore())createWindow(); });
  app.on("activate",()=>tray.restore());
  app.whenReady().then(()=>{
    const root=path.join(app.getPath("userData"),"Workspaces");
    const binary=path.join(process.resourcesPath,"bridge","ApexShell.Bridge"+(process.platform==="win32"?".exe":""));
    bridge=new Bridge(binary,[root],route);
    ipcMain.on("apex:drop",(event,paths)=>dropFiles(event,paths).catch(()=>{}));
    ipcMain.handle("apex:request", async (...args)=>{
      try { return {result:await request(...args)}; } catch(e) {return {error:e.message || "操作失败。"};}
    });
    session.defaultSession.setPermissionRequestHandler((_,__,answer)=>answer(false));
    Menu.setApplicationMenu(mac ? Menu.buildFromTemplate([
      {role:"appMenu"},{role:"editMenu"},{role:"windowMenu"}
    ]) : null);
    createWindow();
  });
  app.on("before-quit",()=>{quitting=true;tray.restore();});
  app.on("window-all-closed",()=>app.quit());
  app.on("will-quit",()=>{
    tray.clear();
    bridge?.close();
    if (rdpFolder) try {fs.rmSync(rdpFolder,{recursive:true,force:true});} catch {}
  });
}
