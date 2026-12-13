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
  $("download").disabled=!items.length||!!app.transfer||!!t.listing;
  $("download").title=items.length?"下载选中的 "+items.length+" 项":"下载所选项目";
  $("fileCount").textContent=(items.length?"选中 "+items.length+" · ":"")+view.visible.length+" / "+(t.listed?.length||0);
}
function renderFiles(){
  const t=currentTab(),live=t?.stage==="connected",on=app.dock==="files"&&!$("dock").classList.contains("closed");
  const wrap=$("entries");wrap.replaceChildren();
  for(const name of ["up","homeFolder","reload","path"])$(name).disabled=!live||!!t?.listing;
  if(document.activeElement!==$("path")||t?.listing)$("path").value=t?.dir||"";
  $("upload").disabled=!live||!t.dir||!!app.transfer||!!t.listing;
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
  view.visible.sort((a,b)=>{
    if(a.directory!==b.directory)return a.directory?-1:1;
    const x=a[view.sort],y=b[view.sort];
    const diff=typeof x==="number"?x-y:String(x).localeCompare(String(y),undefined,{numeric:true});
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
    row.append(name,cell(f.directory?"—":formatSize(f.size)),
      cell(new Date(f.modifiedUtc).toLocaleString(undefined,{dateStyle:"short",timeStyle:"short"})),cell(f.mode));
    row.onclick=e=>{
      const add=e.ctrlKey||e.metaKey||e.target===mark;
      if(!add)view.selection.clear();
      if(e.shiftKey&&view.anchor!=null){
        for(const entry of view.visible.slice(Math.min(view.anchor,i),Math.max(view.anchor,i)+1))view.selection.add(entry.path);
      }else{
        if(add&&view.selection.has(f.path))view.selection.delete(f.path);else view.selection.add(f.path);
        view.anchor=i;
      }
      syncFileSelection(t);
    };
    row.tabIndex=0;
    row.ondblclick=guard(e=>{if(e.target!==mark)return f.directory?listFiles(t,f.path):download(t,f);});
    row.oncontextmenu=e=>{if(!view.selection.has(f.path))row.click();fileMenu(e,t,selectedFiles(t));};
    row.onkeydown=guard(e=>{
      if(e.key===" "||e.key==="Enter"){e.preventDefault();row.click();}
      if(e.key==="Enter")return f.directory?listFiles(t,f.path):download(t,f);
      if(e.key==="ArrowDown"||e.key==="ArrowUp"){
        e.preventDefault();const next=e.key==="ArrowUp"?row.previousElementSibling:row.nextElementSibling;
        if(next){next.focus();next.click();}
      }
    });
    fragment.append(row);
  }
  wrap.append(fragment);syncFileSelection(t);
}
async function listFiles(t,path,cursor){
  if(!t||t.stage!=="connected"||t.listing)return;
  const view=fileView(t);
  if(path)path=absoluteDir(path);
  view.pending=null;
  t.listing=true;t.fileError=null;
  if(t===currentTab())renderFiles();
  try{
    const result=await api("sftp.list",{sessionId:t.id,path});
    if(t.stage!=="connected")return;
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
  }catch(e){t.fileError=e.message;if(t===currentTab())notify(e.message);}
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
async function runFileQueue(t,jobs,skipped=0){
  if(app.transfer||t.stage!=="connected"||app.tabs.get(t.id)!==t)throw new Error("当前会话不可用或正在传输。");
  const view=fileView(t),work={cancelled:false};
  const rows=jobs.map(j=>({name:j.name,state:"排队中",work}));
  view.jobs=[...rows,...view.jobs.slice(0,60)];
  let completed=0;
  try{
    for(const [i,job] of jobs.entries()){
      if(work.cancelled||t.stage!=="connected")break;
      const row=rows[i];
      row.state="传输中";row.order=(i+1)+"/"+jobs.length;
      try{
        const result=await transfer(job.method,{...job.args,sessionId:t.id,progress:true},job.name,row);
        completed+=result.completed;skipped+=result.skipped;
        row.state="已完成"+(result.skipped?"，跳过 "+result.skipped+" 项":"");
      }catch(e){row.state=work.cancelled?"已取消":"失败 · "+e.message;throw e;}
    }
    notify((work.cancelled?"已取消剩余任务。":"传输完成。")+" 已处理 "+completed+" 项，跳过 "+skipped+" 项。");
  }finally{
    for(const row of rows)if(row.state==="排队中")row.state="未执行";
    if(jobs.some(j=>j.method.startsWith("sftp.upload"))&&t.dir)await listFiles(t,t.dir);
  }
}
async function download(t,f){
  if(!t||!f||app.transfer)return;
  const selected=selectedFiles(t),items=selected.includes(f)?selected:[f];
  if(items.some(x=>x.symbolicLink))throw new Error("请直接选择普通文件或目录，不跟随符号链接。");
  const many=items.length>1||f.directory;
  const file=await api("app.pick",{kind:many?"downloadFolder":"download",name:f.name});
  if(!file)return;
  const args=many?{remotePaths:items.map(x=>x.path)}:{remotePath:f.path};
  if(many&&!await ask("下载到所选目录","目标目录　"+file.name+"\n"+items.map(x=>x.path).join("\n")+"\n同名文件会跳过，不跟随链接。","下载"))return;
  await runFileQueue(t,[{method:many?"sftp.downloadMany":"sftp.download",name:"下载 "+(many?items.length+" 项":f.name),args:{...args,fileToken:file.token}}]);
}
async function upload(t,folder=false,dropped){
  if(!t?.dir||app.transfer)return;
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
async function batchUpload(){
  if(app.transfer)return;
  const all=[...app.tabs.values()].filter(t=>t.stage==="connected");
  if(!all.length)throw new Error("请先打开目标服务器的 SSH 会话。");
  const file=await api("app.pick",{kind:"source"});
  if(!file)return;
  const paths=new Set(all.map(t=>t.dir));
  const dir=field(paths.size===1?(all[0].dir||""):"","远端绝对目录，例如 /tmp");
  const choices=all.map(t=>[t,check(t.server.name+"   ·   "+t.server.username+"@"+t.server.host+":"+t.server.port)]);
  const listing=el("div","targets",...choices.map(c=>c[1]));
  const heading=el("b","fill");
  const update=()=>heading.textContent="已选 "+choices.filter(([,box])=>box.firstChild.checked).length+" / "+choices.length+" 个会话";
  listing.onchange=update;update();
  const checkAll=checked=>{for(const [,box] of choices)box.firstChild.checked=checked;update();};
  const replace=check("允许覆盖目标目录中的同名文件");
  const result=await modal("多机上传",[paragraph("本地文件　"+file.name,""),label("目标目录",dir),
    el("div","bar",heading,btn("全选",()=>checkAll(true),"plain"),btn("清空",()=>checkAll(false),"plain")),
    listing,replace,paragraph("默认跳过同名文件。最多同时向 3 台服务器上传。")],"核对目标",()=>{
    const tabs=choices.filter(c=>c[1].firstChild.checked).map(c=>c[0]);
    if(!tabs.length)throw new Error("请勾选目标服务器。");
    return {tabs,remotePath:joinPath(absoluteDir(dir.value.trim()),file.name),replace:replace.firstChild.checked};
  });
  if(!result)return;
  const {tabs,remotePath}=result;
  const confirmed=await modal("向 "+tabs.length+" 个会话上传",[
    el("code","",remotePath),paragraph(tabs.map(t=>t.server.name+"　"+t.server.username+"@"+t.server.host+":"+t.server.port).join("\n"),""),
    paragraph(result.replace?"已有同名文件将被覆盖。":"已有同名文件将跳过。")
  ],"确认上传",()=>true,{danger:result.replace,safe:true});
  if(!confirmed)return;
  const {results}=await transfer("sftp.batchUpload",{sessionIds:tabs.map(t=>t.id),remotePath,fileToken:file.token,
    replace:result.replace},"正在上传 "+file.name+" 至 "+tabs.length+" 个会话…");
  for(const t of tabs)if(results.some(r=>r.sessionId===t.id&&r.ok)&&t.dir)void listFiles(t,t.dir);
  const count=results.filter(r=>r.ok).length;
  const summary=results.map(r=>{
    const s=tabs.find(t=>t.id===r.sessionId).server;
    return s.name+"　"+s.host+":"+s.port+"　"+(r.ok?"上传成功":r.error||"未完成");
  });
  const skipped=results.filter(r=>r.skipped).length,cancelled=results.filter(r=>r.cancelled).length;
  const totals="成功 "+count+"　跳过 "+skipped+"　取消 "+cancelled+"　失败 "+(tabs.length-count-skipped-cancelled);
  await modal("上传完成 "+count+" / "+tabs.length,[el("b","",totals),paragraph(summary.join("\n"),"")],"关闭",()=>true,{only:true});
}
