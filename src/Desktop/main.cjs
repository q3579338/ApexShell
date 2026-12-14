"use strict";
const {app,BrowserWindow,ipcMain,clipboard,dialog,shell,Menu,session} = require("electron");
const net = require("node:net");
const {randomUUID} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const {pathToFileURL} = require("node:url");
const {Bridge} = require("./bridge.cjs");

app.setName("ApexShell");
const native=require("./native-tools.cjs");
const {tr,update:updateLanguage,pickerTitle}=require("./native-language.cjs").nativeLanguage(app);
const local=native.localSettings(require("electron"),tr);
let editors;
const mac = process.platform === "darwin";
const appearance=require("./appearance.cjs");
const tray=require("./tray.cjs").createTrayController(require("electron"),path.join(__dirname,"icon.png"),mac);
const page = pathToFileURL(path.join(__dirname,"index.html")).href;
const repo = "https://github.com/q3579338/ApexShell";
const methods = new Set([
  "history.files","key.replace","sftp.queue","sftp.continue","sftp.discard","rdp.saved","rdp.manual","rdp.client",
  "commandHistory.list","commandHistory.record","commandHistory.toggle","commandHistory.clear",
  "history.visit","history.list","history.clear","layout.load","workspace.password","workspace.state","workspace.create","workspace.unlock","workspace.lock","workspace.switch",
  "workspace.preview","workspace.restore","workspace.export","server.save","server.delete",
  "connection.stage","connection.paste","group.save","group.delete","trash.restore","key.import","command.save","command.delete","commandGroup.save","commandGroup.delete",
  "node.parse","node.details","node.save","node.delete","node.apply","node.clear","rdp.list","rdp.close",
  "session.zUpload","session.zDownload","session.zCancel","session.speed","session.stopProcess","session.ping","session.open","session.trust","session.input","session.resize","session.ack","session.close","session.monitor",
  "settings.save","server.move","import.preview","import.folder","import.key","import.apply","import.cancel","key.rename","key.delete",
  "sftp.create","sftp.rename","sftp.remove","sftp.chmod","sftp.openText","sftp.saveText","sftp.downloadMany","sftp.uploadFolder",
  "sftp.pause","sftp.resume","sftp.list","sftp.upload","sftp.download","sftp.batchUpload","sftp.cancel"
]);
const fileKinds = new Map([
  ["key.replace","key"],["workspace.export","saveBackup"],["workspace.preview","backup"],["workspace.restore","backup"],
  ["session.zUpload","zUpload"],["session.zDownload","zDownload"],
  ["import.preview","connections"],["import.folder","connectionFolder"],["import.key","key"],
  ["sftp.downloadMany","downloadFolder"],["sftp.uploadFolder","sourceFolder"],
  ["sftp.upload","source"],["sftp.download","download"],["sftp.batchUpload","source"],["key.import","key"]
]);
let bridge, rdpFolder;
const tools=new Map(), windows=new Set(), links=new Map(), moves=new Map(), operations=new Map();
const sendTo=(w,data)=>{if(w&&!w.isDestroyed()&&!w.webContents.isDestroyed())w.webContents.send("apex:event",data);};
function relay(data,except){
  for(const target of windows)if(target!==except)sendTo(target,data);
}
function route(data){
  if(data.event==="offline"){links.clear();closeTools();for(const w of echoWindows.keys())releaseEcho(w);}
  if(data.event.startsWith("sftp."))return sendTo(operations.get(data.operationId),data);
  if(!data.event.startsWith("session."))return relay(data);
  const link=links.get(data.sessionId);
  if(!link)return;
  if(data.event==="session.closed"){
    cancelMove(data.sessionId);
    link.trace?.kill();links.delete(data.sessionId);
  }
  if(data.event==="session.output")link.outputSeq=data.seq;
  if(data.event==="session.output"&&captures.size){
    for(const capture of captures){
      const item=capture.get(data.sessionId);
      if(item&&!item.stale&&item.stamp===link.stamp&&item.bytes<=16384){
        const chunk=Buffer.from(data.data,"base64");
        if(item.bytes<16384)item.chunks.push(Buffer.from(chunk.subarray(0,16384-item.bytes)));
        item.bytes+=chunk.length;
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
  const link=links.get(id)||move.offline;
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
  releaseEcho(w);tray.dropped(w);editors?.drop(w);
  if(!windows.size)closeTools();
  const view=layouts.get(w);
  if(view?.tabs.length&&(!quitting||!exitSnapshot)){
    exitSnapshot=quitting;
    try{saveLayouts(view.workspaceId,true).catch(()=>{});}catch{}
  }
  layouts.delete(w);finishRestore(w,false);
  for(const [target,pending] of toRestore)if(pending.owner===w)finishRestore(target,false);
  for(const pending of lookups.values())if(pending.owner===w)pending.finish();
  for(const [operationId,owner] of operations)if(owner===w)bridge.request("sftp.cancel",{operationId,keepPartial:true}).catch(()=>{});
  for(const [k,p] of picks)if(p.owner===w)picks.delete(k);
  for(const [id,move] of moves)if(move.target===w||move.offline?.window===w)cancelMove(id);
  for(const target of windows)if(target.returnHome===w)target.returnHome=null;
  for(const [id,link] of links){
    if(link.window!==w)continue;
    cancelMove(id);link.trace?.kill();links.delete(id);
    bridge.request("session.close",{sessionId:id}).catch(()=>{});
  }
}
// Keep at most one bounded, short-lived comparison per requesting window.
// Stop sampling a target before its next input, including a different window's broadcast.
const echoWindows=new Map();
function stopEchoSample(id){
  for(const capture of captures){
    const item=capture.get(id);
    if(item)item.stale=true;
  }
}
function releaseEcho(owner,token){
  const active=echoWindows.get(owner);
  if(!active||token!==undefined&&token!==active.token)return;
  clearTimeout(active.timer);captures.delete(active.capture);echoWindows.delete(owner);
}
function echoSamples(capture,refresh=false){
  return [...capture].map(([sessionId,item])=>{
    const link=links.get(sessionId);
    if(refresh&&(item.stale||!link?.live||item.stamp!==link.stamp))return {sessionId,stale:true};
    return {sessionId,text:Buffer.concat(item.chunks).toString("utf8"),truncated:item.bytes>16384};
  });
}
async function broadcast(owner,{sessionIds,sessionStamps,data,compare}){
  if(!Array.isArray(sessionIds)||!Array.isArray(sessionStamps)||sessionStamps.length!==sessionIds.length||
      !sessionIds.length||new Set(sessionIds).size!==sessionIds.length||typeof data!=="string"||data.length>128*1024)
    throw new Error("请检查目标会话及命令长度。");
  const ids=sessionIds,failures=[];
  const capture=new Map();
  if(compare){
    releaseEcho(owner);
    captures.add(capture);
  }
  let index=0;
  async function worker(){
    while(index<ids.length){
      const stamp=sessionStamps[index],sessionId=ids[index++];
      try{
        const link=links.get(sessionId);
        if(!link?.live||!stamp||stamp!==link.stamp||moves.has(sessionId))throw new Error("会话已断开或已重新连接。");
        stopEchoSample(sessionId);
        sendTo(link.window,{event:"session.inputSent",sessionId,revision:++link.inputRevision});
        if(compare)capture.set(sessionId,{chunks:[],bytes:0,stamp});
        await bridge.request("session.input",{sessionId,data});
      }catch(error){capture.delete(sessionId);failures.push({sessionId,error:error.message});}
    }
  }
  try{
    await Promise.all(Array.from({length:Math.min(8,ids.length)},worker));
    if(compare)await new Promise(done=>setTimeout(done,3000));
    let echoToken;
    if(compare&&capture.size&&windows.has(owner)){
      releaseEcho(owner);
      echoToken=randomUUID();
      const timer=setTimeout(()=>releaseEcho(owner,echoToken),120000);
      echoWindows.set(owner,{capture,token:echoToken,timer});
    }
    return {sent:ids.length-failures.length,failures,samples:echoSamples(capture),echoToken};
  }finally{if(echoWindows.get(owner)?.capture!==capture)captures.delete(capture);}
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
    const finish=()=>{clearTimeout(timer);lookups.delete(key);resolve({items,missing:waiting.size,limited:items.length>=2500});};
    const timer=setTimeout(finish,5000);
    lookups.set(key,{owner:window,waiting,items,finish});
    relay({event:"search.query",key,query,owner:window.id,matchCase:!!matchCase});
  });
}
function collectHits(window,{key,hits}){
  const entry=lookups.get(key);
  if(!entry||!entry.waiting.delete(window))return false;
  if(Array.isArray(hits))for(const hit of hits.slice(0,2500)){
    if(entry.items.length>=2500)break;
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
  const title=pickerTitle(kind);
  const filters = backup ? [{name:"ApexShell",extensions:["apexbak"]}] : [];
  let file;
  if (save) {
    const defaultPath = path.join(backup?app.getPath("downloads"):local.downloads(), backup ? "ApexShell-"+Date.now()+".apexbak" : safeName(name));
    file = (await dialog.showSaveDialog(window,{title,filters,defaultPath})).filePath;
    if (file && backup && !/\.apexbak$/i.test(file)) file += ".apexbak";
    if (kind==="zDownload" && file && fs.existsSync(file)) throw new Error("文件已存在，请换一个名称。");
  }
  const many=(kind==="source"||kind==="zUpload")&&multiple===true;
  const properties=kind.endsWith("Folder")?["openDirectory"]:many?["openFile","multiSelections"]:["openFile"];
  const files=save?(file?[file]:[]):(await dialog.showOpenDialog(window,{title,filters,properties,...(kind==="downloadFolder"?{defaultPath:local.downloads()}:{})})).filePaths;
  if(files.length>512)throw new Error("每次最多选择 512 个文件。");
  const selected=files.map(f=>{
    const key=randomUUID();
    if(picks.size>=4096)picks.delete(picks.keys().next().value);
    const exists=save&&fs.existsSync(f),signature=(exists||kind==="key")?native.regular(f):null;
    picks.set(key,{kind,file:f,owner:window,sessionId,requestId,exists,signature});
    return {token:key,name:path.basename(f),exists};
  });
  return many?selected:selected[0]||null;
}

function senderWindow(event){
  const window=BrowserWindow.fromWebContents(event.sender);
  if ((!windows.has(window)&&!tools.has(window)) || event.senderFrame!==event.sender.mainFrame ||
      event.senderFrame.url!==(tools.has(window)?page+"#tools":page)) throw new Error("请求来源无效。");
  return window;
}
async function dropFiles(event,paths){
  const window=senderWindow(event);
  if(tools.has(window))return;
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
  const id=args.sessionId,link=links.get(id);
  const tool=tools.get(window);
  if(tool&&!["app.info","app.liveTargets","app.focusSession","session.monitor","session.speed","session.stopProcess","session.ping"].includes(method))
    throw new Error("请在主窗口中操作。");
  if(method==="app.liveTargets")return liveTargets(window);
  if(method==="app.monitorWindow")return openTool(window,args);
  if(method==="app.focusSession"){
    if(!link?.live||link.stamp!==args.stamp)throw new Error("会话已断开。");
    if(link.window.isMinimized())link.window.restore();
    link.window.show();sendTo(link.window,{event:"session.focus",sessionId:id});return true;
  }
  if(method==="app.csvTemplate")return local.csv(window);
  if(method==="app.local")return local.manage(window,args.action,args.enabled);
  if(method==="app.editFinish")return editors.finish(window,args,links);
  if(["app.editOpen","app.diagnose","app.stopTrace"].includes(method)){
    const valid=()=>!!link?.live&&links.get(id)===link&&link.window===window&&!moves.has(id);
    if(!valid())throw new Error("请选择已连接的 SSH 会话。");
    if(method==="app.editOpen")return editors.open(window,args,valid);
    if(method==="app.stopTrace"){link.trace?.kill();return true;}
    return native.diagnose(link);
  }
  if(method==="app.background")return appearance.background(window,args,bridge,tr);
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
  if(method==="app.broadcast")return broadcast(window,args);
  if(method==="app.echo"){
    const active=echoWindows.get(window);
    if(!active||active.token!==args.token)return [];
    if(args.close){releaseEcho(window,args.token);return [];}
    return echoSamples(active.capture,true);
  }
  if(method==="app.return")return returnTab(window,id,args.closed);
  if(method==="app.forget"){
    if(window.detachedId===id){window.detachedId=window.returnHome=null;}
    return true;
  }
  if(method==="app.closeWindow"){
    window.forceClose=true;
    try{window.close();}finally{window.forceClose=false;}
    return true;
  }
  if(method==="app.detach"){
    const offline=!link&&args.closed===true?{window,home:window.detachedId===id?window.returnHome:null}:null;
    if(!id||(!offline&&(!link?.live||link.window!==window))||moves.has(id))throw new Error("请选择可移动的标签。");
    const target=createWindow();
    if(args.drag===true){
      const {screen}=require("electron"),point=screen.getCursorScreenPoint(),area=screen.getDisplayNearestPoint(point).workArea;
      const width=Math.min(980,area.width),height=Math.min(680,area.height);
      target.setBounds({width,height,x:Math.max(area.x,Math.min(point.x-64,area.x+area.width-width)),
        y:Math.max(area.y,Math.min(point.y-14,area.y+area.height-height))});
    }
    moves.set(id,{target,offline,timeout:setTimeout(()=>cancelMove(id),15000)});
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
      const source=links.get(sessionId)||move.offline;
      if(!source?.live&&!move.offline){cancelMove(sessionId);continue;}
      // Freeze exactly at a bridge event boundary. The PTY already limits unacknowledged bytes.
      source.hold=[];
      sendTo(source.window,{event:"tab.freeze",sessionId});
    }
    return true;
  }
  if(method==="app.handoff"){
    const move=moves.get(id),ownership=move?.offline||link;
    if(ownership?.window!==window||!ownership.hold||!move||move.target.isDestroyed())return false;
    if(args.cancel){cancelMove(id);return false;}
    clearTimeout(move.timeout);moves.delete(id);
    ownership.home=move.returning?null:(windows.has(ownership.home)?ownership.home:window);
    ownership.window=move.target;
    if(ownership.home){
      move.target.returnHome=ownership.home;
      move.target.detachedId=id;
    }
    sendTo(move.target,{event:"tab.adopt",sessionId:id,server:args.server,screen:args.screen,dir:args.dir,follow:args.follow!==false,
      revision:ownership.inputRevision||0,detached:!!ownership.home,closed:!!move.offline});
    for(const item of ownership.hold)sendTo(move.target,item);
    ownership.hold=null;
    return true;
  }
  if (method==="app.info"){
    if(tool){
      const s=await bridge.request("workspace.state",{});
      if(!s.unlocked||!tools.has(window))throw new Error("工作区已锁定。");
      return {version:app.getVersion(),platform:process.platform,tool,uiLanguage:s.settings?.uiLanguage,
        servers:s.servers.map(({id,host,name,version})=>({id,host,name,version}))};
    }
    return {version:app.getVersion(),platform:process.platform};
  }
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
  delete args.paths;
  delete args.pathLocal;
  delete args.localPath;
  if (!method.startsWith("sftp.")) delete args.path;
  if(method==="session.zUpload"&&Array.isArray(args.fileTokens)){
    const tokens=args.fileTokens;
    if(!tokens.length||tokens.length>512||new Set(tokens).size!==tokens.length)throw new Error("请重新选择文件。");
    args.paths=tokens.map(token=>{
      const p=picks.get(token);
      if(!p||p.kind!=="zUpload"||p.owner!==window||p.sessionId!==id||p.requestId!==args.requestId)
        throw new Error("文件选择已过期。");
      return p.file;
    });
    for(const token of tokens)picks.delete(token);
    delete args.fileTokens;
  }else if (fileKinds.has(method)) {
    const entry = picks.get(args.fileToken);
    if (!entry || entry.owner!==window || entry.kind!==fileKinds.get(method)) throw new Error("请重新选择文件。");
    if(entry.kind.startsWith("z")){
      if(entry.sessionId!==args.sessionId||entry.requestId!==args.requestId)throw new Error("文件选择已过期。");
      picks.delete(args.fileToken);
    }
    args[method.startsWith("sftp.") ? "localPath" : "path"]=entry.file;
    if(method==="workspace.export"){
      args.replace=false;
      if(entry.exists){
        const {response}=await dialog.showMessageBox(window,{type:"warning",title:tr("覆盖备份","Replace backup","覆寫備份"),
          message:tr("覆盖已有的加密备份？","Replace the existing encrypted backup?","覆寫現有的加密備份？"),detail:entry.file,
          buttons:[tr("取消","Cancel","取消"),tr("覆盖","Replace","覆寫")],defaultId:0,cancelId:0});
        if(response!==1)throw new Error(tr("已取消覆盖，原备份未更改。","Backup unchanged.","已取消覆寫，原備份未變更。"));
        args.replace=true;
      }
    }
    if(entry.signature&&entry.signature!==native.regular(entry.file))throw new Error("所选文件已变化，请重新选择。");
    if(method==="sftp.download"||method==="sftp.downloadMany")
      args.replace=args.replace===true&&args.confirmed===true&&(method==="sftp.downloadMany"||entry.exists===true);
    if(method==="workspace.export")picks.delete(args.fileToken);
    delete args.fileToken;
  }
  if(windows.size>1&&["workspace.switch","workspace.restore","workspace.create","workspace.lock"].includes(method))
    throw new Error("多个窗口正在共用工作区，请先关闭其他窗口。");
  if(method==="session.open"){
    if(link||moves.has(id))throw new Error("会话已打开。");
    const record={window,live:false,inputRevision:0,outputSeq:0,stamp:randomUUID(),name:String(args.title||"SSH")};
    if(window.detachedId&&window.detachedId===args.previousId&&windows.has(window.returnHome)){
      window.detachedId=id;record.home=window.returnHome;
    }
    delete args.previousId;
    links.set(id,record);
    try{
      const reply=await bridge.request(method,args);
      Object.assign(record,{live:true,target:reply.target,batchKey:reply.batchKey,entry:reply.entry});
      return {sessionId:reply.sessionId};
    }catch(error){if(links.get(id)===record)links.delete(id);throw error;}
  }
  if(["sftp.queue","sftp.continue","sftp.discard"].includes(method)&&!id)throw new Error("请选择在线会话。");
  if(method==="session.input"&&args.expectedOutput!==undefined&&args.expectedOutput!==link?.outputSeq)
    throw new Error("终端内容已变化，请稍后重试。");
  if(method==="session.input"&&args.expectedBroadcast!==undefined&&args.expectedBroadcast!==link?.inputRevision)
    throw new Error("终端刚刚收到了命令，请稍后重试。");
  if(tool&&method!=="session.ping"&&(!link?.live||link.stamp!==args.stamp||moves.has(id)))throw new Error("会话已断开。");
  if(!tool&&id&&link?.window!==window){
    if(!link&&["session.close","session.ack"].includes(method))return true;
    throw new Error("会话已关闭或已移至其他窗口。");
  }
  if(method==="session.input"||method==="session.zUpload"||method==="session.zDownload")stopEchoSample(id);
  const control=["sftp.pause","sftp.resume","sftp.cancel"].includes(method)||(method==="session.ping"&&args.cancel===true);
  const missing=[];
  if((method==="sftp.batchUpload"||method==="session.ping")&&!control){
    if(!Array.isArray(args.sessionIds)||!Array.isArray(args.sessionStamps)||args.sessionStamps.length!==args.sessionIds.length)
      throw new Error("请重新选择在线会话。");
    args.sessionIds=args.sessionIds.filter((k,i)=>{
      const target=links.get(k);
      if(target?.live&&!moves.has(k)&&args.sessionStamps[i]===target.stamp)return true;
      missing.push({sessionId:k,state:"Disconnected",ok:false,error:"会话已断开或已重新连接。"});return false;
    });
    delete args.sessionStamps;
    if(method==="sftp.batchUpload"&&!args.sessionIds.length)return {results:missing};
  }
  const op=args.operationId;
  if(control&&operations.get(op)!==window)throw new Error("当前文件操作已结束。");
  if(op&&!control){
    if(operations.has(op))throw new Error("文件操作已存在。");
    operations.set(op,window);
  }
  let result;
  try{result=method==="settings.save"?await appearance.save(window,args,bridge):await bridge.request(method,args);}
  finally{if(op&&!control)operations.delete(op);}
  if(missing.length)result.results.push(...missing);
  if(method==="key.replace"||method==="sftp.download")picks.delete(data.fileToken);
  if(method==="sftp.batchUpload")for(const row of result.results)if(row.ok)
    sendTo(links.get(row.sessionId)?.window,{event:"session.refreshFiles",sessionId:row.sessionId});
  if(typeof result?.unlocked==="boolean"){updateLanguage(result);tray.update(result);}
  if(method!=="workspace.state"&&typeof result?.unlocked==="boolean")relay({event:"workspace.changed",state:result},window);
  if(method==="connection.stage")relay({event:"connection.clipboard",clipboard:result},window);
  if(method==="rdp.close")relay({event:"rdp.changed"},window);
  if (["workspace.unlock","workspace.switch","workspace.restore","workspace.create","workspace.lock"].includes(method)){picks.clear();layouts.clear();closeTools();for(const w of windows){releaseEcho(w);editors.drop(w);}}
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

function liveTargets(window){
  return [...links].filter(([id,v])=>v.live&&!moves.has(id)).map(([id,v])=>({
    id,stamp:v.stamp,stage:"connected",batchKey:v.batchKey,server:v.target,windowId:v.window.id,here:v.window===window
  })).sort((a,b)=>Number(b.here)-Number(a.here));
}
function returnTab(window,id,closed){
  const offline=closed===true&&!links.has(id)&&window.detachedId===id?{window,home:window.returnHome}:null;
  const link=links.get(id)||offline;
  if(link?.window!==window||!offline&&!link.live||!windows.has(link.home)||moves.has(id))throw new Error("原窗口已关闭或会话正在移动。");
  moves.set(id,{target:link.home,returning:true,offline,timeout:setTimeout(()=>cancelMove(id),15000)});
  link.hold=[];
  sendTo(window,{event:"tab.freeze",sessionId:id,returning:true});return true;
}
function closeTools(){for(const w of tools.keys())if(!w.isDestroyed())w.destroy();}
function openTool(owner,{kind,sessionId,serverId}){
  if(!["ping","monitor","dashboard","processes"].includes(kind))throw new Error("请选择监控工具。");
  if(["monitor","processes"].includes(kind)&&!links.get(sessionId)?.live)throw new Error("请选择已连接的 SSH 会话。");
  for(const [w,tool] of tools)if(tool.kind===kind&&tool.sessionId===sessionId&&tool.serverId===serverId){
    if(w.isMinimized())w.restore();
    w.show();return true;
  }
  const w=createWindow({kind,sessionId,serverId});
  return !!w;
}
function createWindow(tool=null){
    const primary=!tool&&!windows.size;
    const window=new BrowserWindow({
      ...(tool?{width:1050,height:700}:primary?local.bounds():{width:1220,height:800}),minWidth:820,minHeight:560,show:false,backgroundColor:"#ffffff",
      title:"ApexShell",icon:path.join(__dirname,"icon.png"),
      webPreferences:{preload:path.join(__dirname,"preload.cjs"), sandbox:true, contextIsolation:true,
        nodeIntegration:false,webSecurity:true,webviewTag:false,devTools:false,spellcheck:false}
    });
    window.webContents.setAudioMuted(true);
    if(tool){
      tools.set(window,tool);
      window.once("closed",()=>{
        tools.delete(window);
        for(const [operationId,owner] of operations)if(owner===window)bridge.request("session.ping",{operationId,cancel:true}).catch(()=>{});
      });
    }else{
      windows.add(window);
      if(primary)local.track(window);
    }
    window.on("close",event=>{
      if(tool)return;
      if(!quitting){
        if(window.detachedId&&windows.has(window.returnHome)&&!window.forceClose){
          event.preventDefault();
          sendTo(window,{event:"tab.returnRequest",sessionId:window.detachedId});
          return;
        }
      }
      tray.close(event,window,windows.size===1,quitting);
    });
    window.once("closed",()=>dropWindow(window));
    window.webContents.once("did-fail-load",()=>finishRestore(window,false));
    window.webContents.once("render-process-gone",()=>{dropWindow(window);if(!window.isDestroyed())window.destroy();});
    window.webContents.setWindowOpenHandler(()=>({action:"deny"}));
    window.webContents.on("will-navigate",event=>event.preventDefault());
    window.webContents.on("will-attach-webview",event=>event.preventDefault());
    window.webContents.on("will-prevent-unload",event=>{
      const last=windows.size===1;
      const choice=dialog.showMessageBoxSync(window,{type:"question",
        title:last?tr("退出 ApexShell","Quit ApexShell","結束 ApexShell"):tr("关闭当前窗口","Close this window","關閉目前視窗"),
        message:last?tr("退出将断开 SSH 会话、端口转发和远程桌面代理，并停止文件传输。确定退出吗？",
          "Quitting will end SSH sessions, port forwarding, Remote Desktop proxies and file transfers. Quit ApexShell?",
          "結束將中斷 SSH 工作階段、連接埠轉送和遠端桌面代理，並停止檔案傳輸。確定結束嗎？"):
          tr("当前窗口中的会话、端口转发和传输将停止。其他窗口和远程桌面代理会保持运行。",
          "Sessions, port forwarding and transfers in this window will stop. Other windows and Remote Desktop proxies will stay open.",
          "目前視窗的工作階段、連接埠轉送和傳輸將停止。其他視窗和遠端桌面代理將繼續執行。"),
        buttons:[tr("取消","Cancel","取消"),last?tr("退出","Quit","結束"):tr("关闭窗口","Close window","關閉視窗")],defaultId:0,cancelId:0});
      if(choice===1) event.preventDefault();
      else quitting=exitSnapshot=false;
    });
    window.once("ready-to-show",()=>window.show());
    window.loadURL(tool?page+"#tools":page);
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
    editors=native.editors(require("electron"),bridge,tr);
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
