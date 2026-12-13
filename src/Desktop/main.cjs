"use strict";
const {app,BrowserWindow,ipcMain,dialog,shell,Menu,session} = require("electron");
const {randomUUID} = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const {pathToFileURL} = require("node:url");
const {Bridge} = require("./bridge.cjs");

app.setName("ApexShell");
const mac = process.platform === "darwin";
const page = pathToFileURL(path.join(__dirname,"index.html")).href;
const repo = "https://github.com/q3579338/ApexShell";
const methods = new Set([
  "workspace.state","workspace.create","workspace.unlock","workspace.lock","workspace.switch",
  "workspace.preview","workspace.restore","workspace.export","server.save","server.delete",
  "group.save","group.delete","trash.restore","key.import","command.save","command.delete","commandGroup.save","commandGroup.delete",
  "node.parse","node.details","node.save","node.delete","node.apply","node.clear","rdp.list","rdp.close",
  "session.open","session.trust","session.input","session.resize","session.ack","session.close","session.monitor",
  "sftp.list","sftp.upload","sftp.download","sftp.batchUpload","sftp.cancel"
]);
const fileKinds = new Map([
  ["workspace.export","saveBackup"],["workspace.preview","backup"],["workspace.restore","backup"],
  ["sftp.upload","source"],["sftp.download","download"],["sftp.batchUpload","source"],["key.import","key"]
]);
let window, bridge, rdpFolder;
const picks = new Map();
const rdpFiles = new Map();
const safeName = name => String(name || "file").replace(/[/\\:*?"<>|\p{Cc}\p{Cf}]/gu,"_").replace(/^\.+/,"_").slice(0,160);

function removeDesktopFile(file) {
  if(!file)return;
  try {fs.unlinkSync(file);} catch {}
  try {fs.rmdirSync(path.dirname(file));} catch {}
}

async function pick({kind,name}) {
  if (![...fileKinds.values()].includes(kind)) throw new Error("无效的文件操作。");
  const save = kind==="saveBackup" || kind==="download";
  const backup = kind==="saveBackup" || kind==="backup";
  const title = {backup:"打开 ApexShell 备份",saveBackup:"导出加密备份",key:"选择本地私钥",source:"选择上传文件",download:"保存下载文件"}[kind];
  const filters = backup ? [{name:"ApexShell",extensions:["apexbak"]}] : [];
  let file;
  if (save) {
    const defaultPath = path.join(app.getPath("downloads"), backup ? "ApexShell-"+Date.now()+".apexbak" : safeName(name));
    file = (await dialog.showSaveDialog(window,{title,filters,defaultPath})).filePath;
    if (file && backup && !/\.apexbak$/i.test(file)) file += ".apexbak";
    if (file && fs.existsSync(file)) throw new Error("文件已存在，请换一个名称。");
  } else {
    file = (await dialog.showOpenDialog(window,{title,filters,properties:["openFile"]})).filePaths[0];
  }
  if (!file) return null;
  const key=randomUUID();
  if (picks.size>=128) picks.delete(picks.keys().next().value);
  picks.set(key,{kind,file});
  return {token:key,name:path.basename(file)};
}

async function request(event,method,data) {
  if (event.sender!==window.webContents || event.senderFrame!==window.webContents.mainFrame ||
      event.senderFrame.url!==page) throw new Error("请求来源无效。");
  const args = {...data};
  if (method==="app.info") return {version:app.getVersion(),platform:process.platform};
  if (method==="app.github") { await shell.openExternal(args.releases ? repo+"/releases" : repo); return true; }
  if (method==="app.pick") return pick(args);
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
      if(leaseId)rdpFiles.set(leaseId,file);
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
    if (!entry || entry.kind!==fileKinds.get(method)) throw new Error("请重新选择文件。");
    args[method.startsWith("sftp.") ? "localPath" : "path"]=entry.file;
    if (method==="sftp.download") args.replace=false;
    delete args.fileToken;
  }
  const result=await bridge.request(method,args);
  if (["workspace.unlock","workspace.switch","workspace.restore","workspace.create","workspace.lock"].includes(method)) picks.clear();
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

if (!app.requestSingleInstanceLock()) app.quit();
else {
  app.on("second-instance",()=>{ if (window && !window.isDestroyed()) {window.restore();window.show();window.focus();} });
  app.whenReady().then(()=>{
    const root=path.join(app.getPath("userData"),"Workspaces");
    const binary=path.join(process.resourcesPath,"bridge","ApexShell.Bridge"+(process.platform==="win32"?".exe":""));
    bridge=new Bridge(binary,[root], data=>{
      if (window && !window.isDestroyed()) window.webContents.send("apex:event",data);
    });
    ipcMain.handle("apex:request", async (...args)=>{
      try { return {result:await request(...args)}; } catch(e) {return {error:e.message || "操作失败。"};}
    });
    session.defaultSession.setPermissionRequestHandler((_,__,answer)=>answer(false));
    Menu.setApplicationMenu(mac ? Menu.buildFromTemplate([
      {role:"appMenu"},{role:"editMenu"},{role:"windowMenu"}
    ]) : null);
    window=new BrowserWindow({
      width:1220,height:800,minWidth:820,minHeight:560,show:false,backgroundColor:"#ffffff",
      title:"ApexShell",icon:path.join(__dirname,"icon.png"),
      webPreferences:{preload:path.join(__dirname,"preload.cjs"), sandbox:true, contextIsolation:true,
        nodeIntegration:false,webSecurity:true,webviewTag:false,devTools:false,spellcheck:false}
    });
    window.webContents.setAudioMuted(true);
    // The native edit menu handles Cmd+C/V. Keep ordinary Ctrl+C for the PTY.
    window.webContents.on("before-input-event",(e,input)=>{
      if (input.type!=="keyDown" || !input.control || !input.shift || input.alt || input.meta) return;
      if (input.code==="KeyC") {e.preventDefault();window.webContents.copy();}
      if (input.code==="KeyV") {e.preventDefault();window.webContents.paste();}
    });
    window.webContents.setWindowOpenHandler(()=>({action:"deny"}));
    window.webContents.on("will-navigate",event=>event.preventDefault());
    window.webContents.on("will-attach-webview",event=>event.preventDefault());
    window.webContents.on("will-prevent-unload",event=>{
      const choice=dialog.showMessageBoxSync(window,{type:"question",title:"退出 ApexShell",
        message:"退出将断开 SSH 会话、端口转发和远程桌面代理，并停止文件传输。确定退出吗？",buttons:["取消","退出"],defaultId:0,cancelId:0});
      if(choice===1) event.preventDefault();
    });
    window.once("ready-to-show",()=>window.show());
    window.loadURL(page);
  });
  app.on("window-all-closed",()=>app.quit());
  app.on("will-quit",()=>{
    bridge?.close();
    if (rdpFolder) try {fs.rmSync(rdpFolder,{recursive:true,force:true});} catch {}
  });
}
