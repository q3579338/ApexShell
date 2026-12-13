"use strict";
function showDock(mode,fold){
  if(fold==null)fold=mode===app.dock&&!$("dock").classList.contains("closed");
  app.dock=mode;
  $("dock").classList.toggle("closed",fold);
  $("files").hidden=mode!=="files";$("commands").hidden=mode!=="commands";
  $("filesTab").classList.toggle("active",mode==="files");
  $("cmdTab").classList.toggle("active",mode==="commands");
  renderFiles();fitActive();
}
function joinPath(dir,name){return dir.replace(/\/+$/,"")+"/"+name;}
function absoluteDir(path){
  if(!path.startsWith("/")||path.includes("\0"))throw new Error("请填写远端绝对目录，例如 /tmp。");
  return path;
}
function renderFiles(){
  const t=currentTab(),live=t?.stage==="connected",on=app.dock==="files"&&!$("dock").classList.contains("closed");
  const wrap=$("entries");wrap.replaceChildren();
  for(const name of ["up","homeFolder","reload","path"])$(name).disabled=!live||!!t?.listing;
  $("path").value=t?.dir||"";
  $("upload").disabled=!live||!t.dir||!!app.transfer||!!t.listing;
  $("download").disabled=!live||!t.selected||!!app.transfer||!!t.listing;
  $("fileMessage").textContent=!live?"SSH 连接成功后可浏览远端目录。":
    t.listing?"正在读取目录…":t.fileError||(!t.listed?.length?"目录为空":"");
  if(!live||!on)return;
  if(!t.listed&&!t.listing&&!t.fileError){void listFiles(t);return;}
  const fragment=document.createDocumentFragment();
  for(const f of t.listed||[]){
    const row=el("tr",t.selected===f?"selected":"");
    const cell=(text,glyph)=>hint(el("td","",glyph,text),text);
    row.append(cell(f.name,f.directory?icon("folder","folder"):icon("file")),cell(f.directory?"—":formatSize(f.size)),
      cell(new Date(f.modifiedUtc).toLocaleString(undefined,{dateStyle:"short",timeStyle:"short"})),cell(f.mode));
    function selectRow(){
      wrap.querySelector(".selected")?.classList.remove("selected");row.classList.add("selected");
      t.selected=f.directory?null:f;$("download").disabled=!t.selected||!!app.transfer||!!t.listing;
    }
    row.onclick=selectRow;row.tabIndex=0;
    const open=()=>f.directory?listFiles(t,f.path):download(t,f);
    row.ondblclick=guard(open);
    row.onkeydown=guard(e=>{if(e.key==="Enter")return open();});
    row.oncontextmenu=e=>{selectRow();menu(e,[[f.directory?"folder":"download",f.directory?"打开目录":"下载",open],["upload","上传到当前目录",()=>upload(t)]]);};
    fragment.append(row);
  }
  wrap.append(fragment);
}
async function listFiles(t,path){
  if(!t||t.stage!=="connected"||t.listing)return;
  t.listing=true;t.fileError=null;
  if(t===currentTab())renderFiles();
  try{
    const result=await api("sftp.list",{sessionId:t.id,path});
    if(t.stage!=="connected")return;
    t.dir=result.path;t.selected=null;t.listed=result.entries;
  }catch(e){t.fileError=e.message;if(t===currentTab())notify(e.message);}
  finally{t.listing=false;if(t===currentTab())renderFiles();}
}
async function transfer(method,args,message){
  if(app.transfer)throw new Error("请先完成或取消当前传输。");
  const operationId=app.transfer=crypto.randomUUID();
  status(message);$("cancelTransfer").hidden=false;
  $("batch").disabled=true;renderFiles();
  try{
    const result=await api(method,{...args,operationId});
    if(!result.results)notify("传输完成。");
    return result;
  }finally{
    app.transfer=null;$("cancelTransfer").hidden=true;$("batch").disabled=false;
    tabDetails();
  }
}
async function download(t,f){
  if(!t||!f||app.transfer)return;
  const file=await api("app.pick",{kind:"download",name:f.name});
  if(file)await transfer("sftp.download",{sessionId:t.id,remotePath:f.path,fileToken:file.token},"正在下载 "+f.name);
}
async function upload(t){
  if(!t?.dir||app.transfer)return;
  const dir=t.dir,file=await api("app.pick",{kind:"source"});
  if(!file)return;
  const target=joinPath(dir,file.name);
  const existing=t.listed?.some(f=>f.name===file.name);
  if(!await ask(existing?"覆盖同名文件":"确认上传",t.server.name+"　"+target,existing?"覆盖":"上传",existing))return;
  await transfer("sftp.upload",{sessionId:t.id,remotePath:target,fileToken:file.token,replace:!!existing},"正在上传 "+file.name);
  await listFiles(t,t.dir);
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
function renderCommands(){
  const s=app.state,options=$("commandGroups"),grid=$("shortcuts");
  options.replaceChildren();grid.replaceChildren();
  if(s.commandError){grid.append(paragraph(s.commandError));return;}
  for(const group of s.commandGroups)options.add(new Option(group.name,group.id));
  if(!s.commandGroups.length)options.add(new Option("我的命令","personal"));
  if([...options.options].some(o=>o.value===app.commandGroup))options.value=app.commandGroup;
  app.commandGroup=options.value;
  for(const c of s.commands.filter(c=>c.groupId===app.commandGroup)){
    const run=btn(c.name,e=>{
      if(e.detail>1)return;
      const t=currentTab();
      send(t,c.text.replace(/\r?\n/g,"\r")+(c.appendReturn?"\r":""));t?.term.focus();
    },"plain");
    const actions=e=>menu(e,[["edit","编辑",()=>editCommand(c)],["trash","删除",async()=>{
      if(await ask("删除快捷命令","确定删除「"+c.name+"」？","删除",true))
        await mutate("command.delete",{id:c.id,groupId:c.groupId});
    }]]);
    run.oncontextmenu=actions;
    grid.append(el("div","bar",run,hint(btn("",actions,"icon","more"),"管理命令")));
  }
  if(!grid.childElementCount)grid.append(paragraph("这个分组还没有快捷命令。"));
}
async function editCommand(c={}){
  const name=field(c.name),text=el("textarea"),checkReturn=check("发送时追加回车",c.appendReturn!==false);
  text.value=c.text||"";
  await modal(c.id?"编辑快捷命令":"添加快捷命令",[label("名称",name),label("命令",text),checkReturn],"保存",()=>
    mutate("command.save",{id:c.id,groupId:app.commandGroup,name:name.value,text:text.value,appendReturn:checkReturn.firstChild.checked}));
}
async function newCommandGroup(){
  const name=field();
  const result=await modal("新建命令分组",[label("名称",name)],"创建",()=>mutate("commandGroup.save",{name:name.value}));
  if(result){app.commandGroup=result.commandGroups.at(-1)?.id;renderCommands();}
}
