"use strict";
const fs=require("node:fs"),path=require("node:path");
const {spawn,execFile}=require("node:child_process");
const {randomUUID}=require("node:crypto");

function regular(file) {
  let s;
  try{s=fs.lstatSync(file,{bigint:true});}catch{throw new Error("所选文件已变化，请重新选择。");}
  if(!s.isFile())throw new Error("请选择本机普通文件。");
  return [s.dev,s.ino,s.size,s.mtimeNs,s.ctimeNs].join("/");
}

function localSettings({app,dialog,shell,screen},tr=s=>s){
  const root=app.getPath("userData"),file=path.join(root,"desktop.json");
  let saved={};
  try{const s=JSON.parse(fs.readFileSync(file,"utf8"));if(s&&typeof s==="object")saved=s;}catch{}
  const persist=patch=>{
    const temp=file+"."+randomUUID()+".tmp";
    const next={...saved,...patch};
    fs.writeFileSync(temp,JSON.stringify(next),{flag:"wx",mode:0o600});
    fs.renameSync(temp,file);saved=next;
  };
  function bounds(){
    const b=saved.bounds;
    if(b&&[b.x,b.y,b.width,b.height].every(Number.isSafeInteger)){
      const a=screen.getDisplayMatching(b).workArea;
      const width=Math.max(820,Math.min(b.width,a.width)),height=Math.max(560,Math.min(b.height,a.height));
      return {width,height,x:Math.max(a.x,Math.min(b.x,a.x+a.width-width)),y:Math.max(a.y,Math.min(b.y,a.y+a.height-height))};
    }
    return {width:1220,height:800};
  }
  function track(window){
    if(saved.maximized)window.maximize();
    let timer;
    const save=()=>{
      clearTimeout(timer);
      if(window.isDestroyed()||window.isFullScreen()||window.isMinimized())return;
      try{persist({bounds:window.getNormalBounds(),maximized:window.isMaximized()});}catch{}
    };
    for(const name of ["resize","move","maximize","unmaximize"])
      window.on(name,()=>{clearTimeout(timer);timer=setTimeout(save,400);});
    window.on("close",save);window.on("closed",()=>clearTimeout(timer));
  }
  const downloads=()=>{
    try{if(path.isAbsolute(saved.downloads)&&fs.lstatSync(saved.downloads).isDirectory())return saved.downloads;}catch{}
    return app.getPath("downloads");
  };
  const linux=process.platform==="linux",mac=process.platform==="darwin";
  const startup=path.join(app.getPath("appData"),"autostart","apexshell.desktop");
  const marker="# ApexShell login launcher\n";
  function launchState(){
    if(!app.isPackaged||!mac&&!linux)return null;
    if(mac)return app.getLoginItemSettings().openAtLogin;
    if(!fs.existsSync(startup))return false;
    try{return fs.lstatSync(startup).isFile()&&fs.readFileSync(startup,"utf8").startsWith(marker)?true:null;}catch{return null;}
  }
  function launch(enabled){
    if(typeof enabled!=="boolean"||launchState()===null)throw new Error("此电脑无法更改登录启动项。");
    if(enabled===launchState())return;
    if(mac)app.setLoginItemSettings({openAtLogin:enabled});
    else if(enabled){
      fs.mkdirSync(path.dirname(startup),{recursive:true});
      const exe=process.execPath;
      if(!/^\/[a-zA-Z0-9./_ +\-]+$/.test(exe))throw new Error("应用路径不适合登录启动。");
      fs.writeFileSync(startup,marker+'[Desktop Entry]\nType=Application\nName=ApexShell\nExec="'+exe+'"\nTerminal=false\n',{mode:0o600,flag:"wx"});
    }else fs.unlinkSync(startup);
    if(enabled!==launchState())throw new Error("更改失败，请检查系统登录项设置。");
  }
  async function manage(window,action,enabled){
    if(action==="startup")launch(enabled);
    else if(action==="default")persist({downloads:null});
    else if(action==="choose"){
      const picked=await dialog.showOpenDialog(window,{title:tr("选择默认下载目录","Choose the default download folder","選取預設下載目錄"),properties:["openDirectory","createDirectory"],defaultPath:downloads()});
      const folder=picked.filePaths?.[0];
      if(folder){
        if(!fs.lstatSync(folder).isDirectory())throw new Error("请选择本机目录。");
        fs.accessSync(folder,fs.constants.W_OK);persist({downloads:folder});
      }
    }else if(action==="open"){
      const destination=downloads();
      if(!fs.statSync(destination).isDirectory()||await shell.openPath(destination))throw new Error("无法打开下载目录。");
    }
    return {downloads:downloads(),startup:launchState()};
  }
  async function csv(window){
    const {filePath}=await dialog.showSaveDialog(window,{title:tr("保存 CSV 模板","Save CSV template","儲存 CSV 範本"),defaultPath:path.join(downloads(),"ApexShell.csv"),filters:[{name:"CSV",extensions:["csv"]}]});
    if(!filePath)return false;
    const target=/\.csv$/i.test(filePath)?filePath:filePath+".csv";
    const sample=tr("名称,主机,端口,用户名,分组,协议\r\n示例,example.org,22,demo,开发/测试,SSH",
      "Name,Host,Port,Username,Group,Protocol\r\nExample,example.org,22,demo,Development/Test,SSH",
      "Name,Host,Port,Username,Group,Protocol\r\n範例,example.org,22,demo,開發/測試,SSH");
    await fs.promises.writeFile(target,"\ufeff"+sample+"\r\n",{flag:"wx",mode:0o600});
    return true;
  }
  return {manage,track,bounds,downloads,csv};
}

// Only an executable explicitly chosen in the native picker receives this temporary UTF-8 copy.
// A failed upload leaves the edited file available for recovery.
function editors({app,dialog,shell},bridge,tr=s=>s){
  const active=new Map(),mac=process.platform==="darwin";
  async function open(owner,args,valid){
    const {path:remote,sessionId}=args;
    const picked=await dialog.showOpenDialog(owner,{title:tr("选择本机文本编辑器","Choose a local text editor","選取本機文字編輯器"),properties:["openFile"],
      ...(mac?{defaultPath:"/Applications",filters:[{name:tr("应用程序","Applications","應用程式"),extensions:["app"]}]}:{defaultPath:"/usr/bin"})});
    const editor=picked.filePaths[0];
    if(!editor||!valid())return null;
    if(mac?!/\.app$/i.test(editor)||!fs.statSync(editor).isDirectory():!fs.statSync(editor).isFile())
      throw new Error("请选择已安装的文本编辑器。");
    if(!mac)fs.accessSync(editor,fs.constants.X_OK);
    const doc=await bridge.request("sftp.openText",{sessionId,path:remote});
    if(!valid())throw new Error("连接已关闭。");
    const dir=fs.mkdtempSync(path.join(app.getPath("temp"),"apex-edit-"));
    const file=path.join(dir,"edit-"+path.posix.basename(remote).replace(/[^\p{L}\p{N}_.-]/gu,"_").slice(-64));
    fs.writeFileSync(file,doc.text,{encoding:"utf8",flag:"wx",mode:0o600});
    try{
      const child=mac?spawn("/usr/bin/open",["-a",editor,file],{stdio:"ignore"}):spawn(editor,[file],{stdio:"ignore",windowsHide:true});
      await new Promise((ok,bad)=>{child.once("error",bad);child.once(mac?"exit":"spawn",code=>code?bad(Error()):ok());});
      child.unref();
    }catch{fs.unlinkSync(file);fs.rmdirSync(dir);throw new Error("无法启动指定的编辑器。");}
    const token=randomUUID();
    active.set(token,{owner,sessionId,file,remote,documentId:doc.documentId});
    return {token,file};
  }
  async function finish(owner,{token,action},links){
    const item=active.get(token);
    if(!item||item.owner!==owner||item.busy)throw new Error("编辑已结束。");
    const {sessionId,file,remote,documentId}=item;
    if(action==="reveal"){shell.showItemInFolder(file);return;}
    if(action!=="upload"){active.delete(token);return;}
    if(links.get(sessionId)?.window!==owner)throw new Error("原会话不可用，本机文件已保留。");
    item.busy=true;
    try{
      const signature=regular(file);
      if(fs.statSync(file).size>4194304)throw new Error("文件超过 4 MiB，已保留本机文件。");
      const text=new TextDecoder("utf-8",{fatal:true}).decode(fs.readFileSync(file));
      if(text.includes("\0"))throw new Error("请保存为 UTF-8 文本文件。");
      await bridge.request("sftp.saveText",{sessionId,path:remote,documentId,text});
      active.delete(token);
      try{if(signature===regular(file)){fs.unlinkSync(file);fs.rmdirSync(path.dirname(file));}}catch{}
      return {saved:true,retained:fs.existsSync(file)};
    }finally{item.busy=false;}
  }
  return {open,finish,drop:owner=>{for(const [id,r] of active)if(r.owner===owner)active.delete(id);}};
}

// The destination is the entry host of the already connected session, never renderer input.
const traces=new Map();
function diagnose(link){
  if(!link?.live||!link.entry||link.entry.startsWith("-")||/[\s\0]/.test(link.entry))throw new Error("请选择已连接的 SSH 会话。");
  if(traces.has(link))return traces.get(link);
  const binary=["/usr/bin/traceroute","/usr/sbin/traceroute"].find(p=>fs.existsSync(p));
  if(!binary)throw new Error("本机未安装 traceroute。");
  const task=new Promise((resolve,reject)=>{
    const child=execFile(binary,["-n","-m","24","-q","1","-w","1",link.entry],{timeout:28000,maxBuffer:32768,windowsHide:true},
      (error,stdout)=>{if(!stdout.trim())reject(new Error("无法追踪当前连接线路。"));else resolve({entry:link.entry,report:stdout.trim(),partial:!!error});});
    link.trace=child;
  }).finally(()=>{delete link.trace;traces.delete(link);});
  traces.set(link,task);return task;
}
module.exports={localSettings,editors,regular,diagnose};
