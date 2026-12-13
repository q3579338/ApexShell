"use strict";
function showDock(mode,fold){
  if(fold==null)fold=mode===app.dock&&!$("dock").classList.contains("closed");
  app.dock=mode;
  $("dock").classList.toggle("closed",fold);
  $("files").hidden=mode!=="files";$("commands").hidden=mode!=="commands";
  $("filesTab").classList.toggle("active",mode==="files");
  $("cmdTab").classList.toggle("active",mode==="commands");
  renderFiles();fitActive();scheduleLayout();
}
function joinPath(dir,name){return dir.replace(/\/+$/,"")+"/"+name;}
function absoluteDir(path){
  if(!path.startsWith("/")||/\p{Cc}/u.test(path))throw new Error("请填写远端绝对目录，例如 /tmp。");
  const parts=[];
  for(const item of path.split("/")){
    if(item==="..")parts.pop();
    else if(item&&item!==".")parts.push(item);
  }
  return "/"+parts.join("/");
}
function fileView(t){
  return t.browser??={sort:"name",ascending:true,filter:"",hidden:false,follow:true,
    history:[],visits:[],cursor:-1,expanded:new Set(["/"]),folders:new Map(),loading:new Set(),
    selection:new Set(),cut:[],jobs:[],anchor:null,visible:[]};
}
function selectedFiles(t){
  const view=fileView(t);
  return view.visible.filter(f=>view.selection.has(f.path));
}
function syncFileSelection(t){
  const view=fileView(t),items=selectedFiles(t);
  t.selected=items[0]||null;
  for(const row of $("entries").rows){
    const on=view.selection.has(view.visible[row.sectionRowIndex].path);
    row.classList.toggle("selected",on);row.setAttribute("aria-selected",on);
    row.querySelector("input").checked=on;
  }
  $("fileAll").checked=!!items.length&&items.length===view.visible.length;
  $("fileAll").indeterminate=!!items.length&&items.length<view.visible.length;
  $("download").disabled=!items.length||items.some(f=>f.symbolicLink)||!canQueue(t)||!!t.listing;
  $("download").title=items.length?"下载选中的 "+items.length+" 项":"下载所选项目";
  $("fileCount").textContent=(items.length?"选中 "+items.length+" · ":"")+view.visible.length+" / "+(t.listed?.length||0);
}
function selectFileRow(t,index,add,range){
  const view=fileView(t),path=view.visible[index].path;
  if(!add)view.selection.clear();
  if(range&&view.anchor!=null){
    for(const entry of view.visible.slice(Math.min(view.anchor,index),Math.max(view.anchor,index)+1))view.selection.add(entry.path);
  }else{
    if(add&&view.selection.has(path))view.selection.delete(path);else view.selection.add(path);
    view.anchor=index;
  }
  syncFileSelection(t);
}
function openRemote(t,item){
  if(!activeFileTab(t)||t.listing||t.changing||!t.listed?.includes(item))return;
  if(item.symbolicLink)throw new Error(tr("请打开链接的实际目标。","Open the link target directly.","請開啟連結的實際目標。"));
  return item.directory?browseDirectory(t,item.path):editRemote(t,item);
}
const remoteKinds=new Map([
  ["yaml","YAML 文件"],["yml","YAML 文件"],["json","JSON 文件"],["py","Python 文件"],
  ["log","日志文件"],["txt","文本文档"],["sh","Shell 脚本"],["md","Markdown"],
  ["conf","配置文件"],["ini","配置文件"],["toml","配置文件"],["html","HTML 文件"],["js","JavaScript"],
  ...["gz","tar","zip","xz"].map(ext=>[ext,"压缩文件"]),
  ...["png","jpg","jpeg"].map(ext=>[ext,"图像文件"])
]);
function remoteKind(item){
  if(item.symbolicLink)return uiText("链接");
  if(item.directory)return uiText("文件夹");
  const dot=item.name.lastIndexOf(".");
  return uiText(dot<0?"普通文件":remoteKinds.get(item.name.slice(dot+1).toLowerCase())||"普通文件");
}
function remoteOwner(item){
  return item.owner==="0 / 0"?"root/root":item.owner?.replace(" / ","/")||"—";
}
function renderFiles(){
  const t=currentTab(),live=t?.stage==="connected",on=app.dock==="files"&&!$("dock").classList.contains("closed");
  const wrap=$("entries");wrap.replaceChildren();
  for(const name of ["up","homeFolder","reload","path"])$(name).disabled=!live||!!t?.listing;
  if(document.activeElement!==$("path")||t?.listing)$("path").value=t?.dir||"";
  $("upload").disabled=!live||!t.dir||!canQueue(t)||!!t.listing;
  $("download").disabled=true;
  $("fileMessage").textContent=!live?"SSH 连接成功后可浏览远端目录。":
    t.listing?"正在读取目录…":t.fileError||(!t.listed?.length?"目录为空":"");
  renderFileTools(live?t:null);
  if(!live||!on)return;
  const view=fileView(t);
  if(!t.listed&&!t.listing&&!t.fileError){void listFiles(t,view.pending||t.dir);return;}
  if(!t.listing&&view.pending&&view.follow&&!app.transfer){void listFiles(t,view.pending);return;}
  if(t.listing)return;
  const fragment=document.createDocumentFragment(),query=view.filter.toLowerCase();
  view.visible=(t.listed||[]).filter(f=>(view.hidden||!f.name.startsWith("."))&&f.name.toLowerCase().includes(query));
  const collator=new Intl.Collator(undefined,{numeric:true});
  const value=view.sort==="kind"?remoteKind:view.sort==="owner"?remoteOwner:item=>item[view.sort];
  view.visible.sort((a,b)=>{
    if(a.directory!==b.directory)return a.directory?-1:1;
    const x=value(a),y=value(b);
    const diff=typeof x==="number"?x-y:collator.compare(x,y);
    return (view.ascending?1:-1)*(diff||a.name.localeCompare(b.name));
  });
  if(!view.visible.length&&t.listed?.length&&!t.fileError)$("fileMessage").textContent="没有符合当前筛选条件的项目。";
  for(const [i,f] of view.visible.entries()){
    const row=el("tr",view.cut.some(x=>x.path===f.path)?"fileCut":"");
    const cell=(text,glyph)=>hint(el("td","",glyph,text),text);
    const mark=Object.assign(el("input"),{type:"checkbox",tabIndex:-1});
    mark.setAttribute("aria-label","选择 "+f.name);
    const name=cell(f.name,icon(f.directory?"folder":f.symbolicLink?"external":"file",f.directory?"folder":""));
    name.prepend(mark);
    row.append(name,cell(f.directory?"—":formatSize(f.size)),cell(remoteKind(f)),
      cell(new Date(f.modifiedUtc).toLocaleString(undefined,{dateStyle:"short",timeStyle:"short"})),cell(f.mode),cell(remoteOwner(f)));
    row.onclick=e=>selectFileRow(t,i,e.ctrlKey||e.metaKey||e.target===mark,e.shiftKey);
    row.tabIndex=0;
    row.ondblclick=guard(e=>{if(e.target!==mark&&!e.shiftKey&&!e.ctrlKey&&!e.metaKey&&!e.altKey)return openRemote(t,f);});
    row.oncontextmenu=e=>{if(!view.selection.has(f.path))row.click();fileMenu(e,t,selectedFiles(t));};
    row.onkeydown=guard(e=>{
      if(e.isComposing||e.keyCode===229||e.altKey||e.defaultPrevented)return;
      const add=e.ctrlKey||e.metaKey;
      if(e.key==="Enter"&&!add&&!e.shiftKey){
        e.preventDefault();
        if(e.repeat||view.selection.size>1)return;
        row.click();return openRemote(t,f);
      }
      if(e.key===" "){
        e.preventDefault();if(!e.repeat)selectFileRow(t,i,add||e.target===mark,e.shiftKey);
      }
      if(["ArrowDown","ArrowUp","Home","End"].includes(e.key)){
        e.preventDefault();
        const next=e.key==="Home"?0:e.key==="End"?view.visible.length-1:i+(e.key==="ArrowUp"?-1:1);
        if(!wrap.rows[next])return;
        if(e.shiftKey&&view.anchor==null)view.anchor=i;
        wrap.rows[next].focus();
        if(!add||e.shiftKey)selectFileRow(t,next,add,e.shiftKey);
      }
    });
    fragment.append(row);
  }
  wrap.append(fragment);syncFileSelection(t);
}
async function listFiles(t,path,cursor,reconnect=false){
  if(!t||t.stage!=="connected"||t.listing)return;
  const view=fileView(t);
  if(path)path=absoluteDir(path);
  view.pending=null;
  t.listing=true;t.fileError=null;
  if(t===currentTab())renderFiles();
  try{
    const result=await api("sftp.list",{sessionId:t.id,path,reconnect});
    if(t.stage!=="connected"||app.tabs.get(t.id)!==t)return;
    if(reconnect){view.folders.clear();view.cut=[];}
    const dir=absoluteDir(result.path);
    if(t.dir!==dir){view.filter="";view.searching=false;}
    t.dir=dir;t.selected=null;t.listed=result.entries;
    view.selection.clear();view.anchor=null;
    if(cursor!=null)view.cursor=cursor;
    else if(view.history[view.cursor]!==dir){
      view.history.splice(view.cursor+1,Infinity,dir);
      if(view.history.length>60)view.history.shift();
      view.cursor=view.history.length-1;
    }
    rememberFile(t,dir,true);scheduleLayout();
    updateFolders(t,dir,t.listed);
    if(t===currentTab())$("path").value=dir;
    return true;
  }catch(e){t.fileError=uiText(e.message);if(t===currentTab())notify(t.fileError);}
  finally{t.listing=false;if(t===currentTab())renderFiles();}
}
async function transfer(method,args,message,job){
  if(app.transfer)throw new Error("请先完成或取消当前传输。");
  const operationId=app.transfer=crypto.randomUUID();
  status(message);$("cancelTransfer").hidden=false;
  $("batch").disabled=true;renderFiles();
  if(job)showFileProgress(job);
  try{
    return await api(method,{...args,operationId});
  }finally{
    app.transfer=null;$("cancelTransfer").hidden=true;$("batch").disabled=false;
    if(job)showFileProgress(null);
    tabDetails();
  }
}
function canQueue(t){
  return !!t&&!t.moving&&!t.closing&&t.stage==="connected"&&app.tabs.get(t.id)===t&&
    (fileUI.batch?fileUI.batch.tab===t&&!fileUI.batch.cancelled:!app.transfer);
}
async function restoreFileQueue(t){
  const view=fileView(t);
  try{
    const result=await api("sftp.queue",{sessionId:t.id});
    if(t.stage!=="connected"||app.tabs.get(t.id)!==t)return;
    const saved=new Set(view.jobs.map(r=>r.transferId));
    const restored=[];
    for(const item of result.items){
      if(saved.has(item.transferId))continue;
      const method=item.upload?(item.folder?"sftp.uploadFolder":"sftp.upload"):(item.folder?"sftp.downloadMany":"sftp.download");
      const args=method==="sftp.downloadMany"?{remotePaths:item.remote}:{remotePath:item.remote[0]};
      const name=uiText(item.upload?"上传":"下载")+" "+item.remote[0].split("/").pop()+
        (item.remote.length>1?" + "+(item.remote.length-1):"");
      const job={method,name,args:{...args,replace:item.replace}};
      restored.push({name,job,sessionId:t.id,transferId:item.transferId,local:item.local,state:"待续传",restored:true});
    }
    if(restored.length)view.jobs.unshift(...restored);
    if(restored.length||result.invalid){
      const message=restored.length?uiText("有未完成的传输，请在传输队列中核对后续传。")+" ("+restored.length+")":"";
      notify(t.server.name+" · "+message+(result.invalid?uiText("部分传输记录无法读取。")+" ("+result.invalid+")":""));
      if(currentTab()===t)renderFiles();
    }
  }catch(error){if(t.stage==="connected")notify(error.message);}
}
function saveQueued(row){
  const {method,args}=row.job;
  if(row.transferId||!args.fileToken)return;
  row.saveError=null;
  // Save incoming selections before waiting on an earlier transfer, even when
  // that transfer is paused. A saved job can only run by its bridge-issued ID.
  row.saving=api(method,{...args,sessionId:row.sessionId,queueOnly:true}).then(result=>{
    row.transferId=result.transferId;
    row.local=result.local;
  },error=>{row.saveError=error;}).finally(()=>{row.saving=null;});
}
async function cancelQueued(row){
  if(row.switching===true||!row.job)return;
  row.pending=false;row.held=false;row.switching=true;row.state="正在取消…";
  try{
    if(row.saving)await row.saving;
    if(row.transferId)await api("sftp.discard",{sessionId:row.sessionId,transferId:row.transferId,confirmed:true});
    row.state="已取消";row.job=null;
    return true;
  }catch(error){
    row.state=uiText("失败")+" · "+error.message;
    notify(error.message);
    return false;
  }finally{row.switching=null;}
}
function hasUnfinishedFiles(t){
  return !!t.browser?.jobs?.some(row=>row.job||row.pending||row.work);
}
function endFileQueue(t){
  if(!t.browser?.jobs||!hasUnfinishedFiles(t))return;
  let remaining=0,saved=0;
  for(const row of t.browser.jobs){
    if(!row.job&&!row.pending&&!row.work)continue;
    remaining++;
    if(row.transferId)saved++;
    // The next connection claims the encrypted queue. Do not send a discard
    // request when the old renderer or terminal goes away.
    row.state=row.transferId?"待续传":"已取消";
    row.job=null;row.pending=false;row.held=false;
  }
  if(fileUI.batch?.tab===t)fileUI.batch.interrupted=true;
  const message=saved?uiText("连接已断开，重连后可在传输队列中续传。"):uiText("连接已断开，请重连后重新添加未完成的传输。");
  notify(t.server.name+" · "+message+" ("+(saved||remaining)+")");
}
async function runFileQueue(t,jobs,skipped=0){
  if(!canQueue(t))throw new Error("当前会话不可用或正在传输。");
  const view=fileView(t);
  const previous=view.jobs.filter(r=>r.job);
  if(previous.length+jobs.length>1024)throw new Error(uiText("传输队列已满，请等待或清理未完成任务。"));
  const paths=new Set(previous.filter(r=>r.job.method.startsWith("sftp.upload")).map(r=>r.job.args.remotePath));
  for(const job of jobs)if(job.method.startsWith("sftp.upload")){
    if(paths.has(job.args.remotePath))throw new Error(uiText("已有任务使用这个目标路径。"));
    paths.add(job.args.remotePath);
  }
  const rows=jobs.map(job=>({name:job.name,job,sessionId:t.id,state:"排队中",pending:true}));
  view.jobs=[...previous,...rows,...view.jobs.filter(r=>!r.job).slice(0,60)];
  for(const row of rows)saveQueued(row);
  if(fileUI.batch){fileUI.batch.skipped+=skipped;notify(uiText("已加入传输队列。"));return;}
  return drainFileQueue(t,skipped);
}
async function drainFileQueue(t,skipped=0){
  if(!canQueue(t)||fileUI.batch)return;
  const view=fileView(t),work=fileUI.batch={tab:t,cancelled:false,skipped};
  let completed=0,failed=0,processed=0,changed=false;
  try{
    while(!work.cancelled&&t.stage==="connected"&&app.tabs.get(t.id)===t){
      const row=view.jobs.find(r=>r.pending&&!r.held);
      if(!row)break;
      if(row.saving){await row.saving;continue;}
      const job=row.job;
      row.pending=false;row.work=work;row.paused=false;row.switching=null;row.progress="";
      row.state="传输中";row.order=(++processed)+"/"+(processed+view.jobs.filter(r=>r.pending).length);
      changed||=job.method.startsWith("sftp.upload");
      try{
        if(row.saveError)throw row.saveError;
        const method=row.transferId?"sftp.continue":job.method;
        const args=row.transferId?{transferId:row.transferId,confirmed:true}:job.args;
        const result=await transfer(method,{...args,sessionId:t.id,progress:true},job.name,row);
        completed+=result.completed;work.skipped+=result.skipped;
        row.state="已完成"+(result.skipped?"，跳过 "+result.skipped+" 项":"");
        row.job=null;
      }catch(e){
        if(work.interrupted)break;
        if(work.cancelled||row.cancelled){
          if(await cancelQueued(row)===false)failed++;
        }
        else{row.state="失败 · "+e.message;failed++;}
      }finally{row.work=null;}
    }
    if(work.interrupted||t.stage!=="connected"||app.tabs.get(t.id)!==t){
      if(!work.interrupted)endFileQueue(t);
      return;
    }
    if(work.cancelled){
      const cancelled=await Promise.all(view.jobs.filter(row=>row.pending).map(cancelQueued));
      failed+=cancelled.filter(ok=>ok===false).length;
    }
    notify((work.cancelled&&!failed?"已取消剩余任务。":view.jobs.some(r=>r.held)?"仍有已暂停的任务。":"传输完成。")+
      " 已处理 "+completed+" 项，跳过 "+work.skipped+" 项。"+(failed?uiText("失败")+" "+failed+" · "+uiText("请在传输队列中重试。"):""));
  }finally{
    fileUI.batch=null;
    if(changed&&t.dir&&t.stage==="connected")await listFiles(t,t.dir);
    else renderFiles();
  }
}
async function retryFileJob(t,row){
  if(!canQueue(t)||!row.job||row.pending||row.work||row.switching)return;
  const job=row.job,paths=job.args.remotePaths||[job.args.remotePath];
  const target=t.server.username?t.server.username+"@"+t.server.host+":"+t.server.port:t.server.name;
  const details=[target+"　"+row.name,row.local,...paths,
    row.transferId?uiText("将校验临时数据，跳过已完成的项目。"):uiText("从头重试，跳过已有文件。"),
    row.transferId&&job.args.replace?uiText("覆盖同名文件前请核对目标路径。"):null].filter(Boolean);
  if(!await ask(uiText(row.restored?"核对续传路径":"重试传输"),details.join("\n"),
    uiText(row.restored?"续传":"重试"),!!row.transferId&&job.args.replace))return;
  if(!canQueue(t)||job!==row.job||row.pending||row.work||row.switching||!fileView(t).jobs.includes(row))return;
  if(!row.transferId){row.job={...job,args:{...job.args,replace:false}};saveQueued(row);}
  row.pending=true;row.restored=false;row.cancelled=false;row.state="排队中";
  if(!fileUI.batch)await drainFileQueue(t);
}
async function download(t,f){
  if(!canQueue(t)||!f)return;
  const selected=selectedFiles(t),items=selected.includes(f)?selected:[f];
  if(items.some(x=>x.symbolicLink))throw new Error("请直接选择普通文件或目录，不跟随符号链接。");
  const many=items.length>1||f.directory;
  const file=await api("app.pick",{kind:many?"downloadFolder":"download",name:f.name});
  if(!file)return;
  const args=many?{remotePaths:items.map(x=>x.path)}:{remotePath:f.path};
  let replace=false;
  if(many){
    const overwrite=check("覆盖同名文件（默认跳过）");
    const choice=await modal("下载到所选目录",[paragraph("目标目录　"+file.name+"\n"+args.remotePaths.join("\n"),""),
      overwrite],"下载",()=>({replace:overwrite.firstChild.checked}),{safe:true});
    if(!choice)return;
    replace=choice.replace;
  }else if(file.exists){
    if(!await ask(uiText("确认覆盖本机文件"),file.name+"\n"+f.path,uiText("覆盖"),true))return;
    replace=true;
  }
  await runFileQueue(t,[{method:many?"sftp.downloadMany":"sftp.download",name:"下载 "+(many?items.length+" 项":f.name),
    args:{...args,fileToken:file.token,replace,confirmed:replace}}]);
}
async function upload(t,folder=false,dropped){
  if(!t?.dir||!canQueue(t))return;
  const dir=t.dir,listed=t.listed;
  const picked=dropped||await api("app.pick",folder?{kind:"sourceFolder"}:{kind:"source",multiple:true});
  if(!picked)return;
  const files=Array.isArray(picked)?picked:[picked];
  if(!files.length)return;
  if(new Set(files.map(f=>f.name)).size!==files.length)throw new Error("所选文件有重名，请分开上传。");
  const hasFolder=folder||files.some(f=>f.folder);
  const existing=files.filter(file=>listed?.some(f=>f.name===file.name));
  const replace=check("覆盖同名文件（默认跳过）");
  const answer=await modal("确认上传",[paragraph(t.server.name+"　"+dir,""),
    paragraph(files.map(file=>file.name).join("\n"),""),hasFolder?paragraph("将包含子目录及隐藏文件，不跟随链接。"):null,
    existing.length?paragraph("目标目录已存在　"+existing.map(x=>x.name).join("、")):null,
    hasFolder||existing.length?replace:null],"上传",()=>({replace:replace.firstChild.checked}),{safe:true});
  if(!answer)return;
  const jobs=files.filter(f=>folder||f.folder||answer.replace||!existing.includes(f)).map(file=>({
    method:folder||file.folder?"sftp.uploadFolder":"sftp.upload",name:"上传 "+file.name,
    args:{remotePath:joinPath(dir,file.name),fileToken:file.token,replace:answer.replace&&(folder||file.folder||existing.includes(file))}
  }));
  if(!jobs.length){notify("同名文件已跳过。");return;}
  await runFileQueue(t,jobs,files.length-jobs.length);
}
