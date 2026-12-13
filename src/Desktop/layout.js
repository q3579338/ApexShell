"use strict";
let layoutTimer;
function rememberVisit(server){
  api("history.visit",{id:server.id}).then(refreshAccessOrder).catch(()=>notify("未能保存最近连接。"));
}
async function showRecent(){
  const {ids}=await api("history.list");
  const last=ids.map(getServer).filter(Boolean);
  const filter=field("","搜索名称、主机或账号","search"),list=el("div","recentList");
  const result=await modal("最近连接",[filter,list],"关闭",mode=>mode==="alt"?"clear":null,
    {wide:true,only:true,alternative:"清空记录",ready:finish=>{
      const draw=()=>{
        const matches=last.filter(s=>(s.name+" "+s.host+" "+s.username).toLowerCase().includes(filter.value.toLowerCase()));
        list.replaceChildren(...matches.map(s=>btn("",()=>finish(s),"plain")));
        matches.forEach((s,i)=>list.children[i].append(serverIcon(s),el("span","truncate",s.name),
          el("span","hint truncate",s.username+"@"+endpoint(s))));
        if(!matches.length)list.append(paragraph("没有匹配的最近连接。"));
      };
      filter.oninput=draw;draw();
      filter.onkeydown=e=>{if(e.key==="Enter"){e.preventDefault();list.querySelector("button")?.click();}};
    }});
  if(result==="clear"){
    if(await ask("清空最近连接","只清空访问记录，保留连接和登录设置。","清空",true)){await api("history.clear");await refreshAccessOrder();}
  }else if(result)await connect(result);
}
function captureLayout(){
  const tabs=[...app.tabs.values()].filter(t=>t.server.version&&!t.closing),idx=id=>tabs.findIndex(t=>t.id===id);
  return {workspaceId:app.state.id,tabs:tabs.map(t=>({serverId:t.server.id,version:t.server.version,
    directory:t.dir||fileView(t).pending||null,follow:fileView(t).follow})),active:idx(app.active),split:app.splitPair?.map(idx),
    vertical:!!app.verticalSplit,ratio:Math.round(app.splitRatio||50),sidebar:$("left").offsetWidth,
    dockHeight:Math.round(parseFloat(getComputedStyle(document.documentElement).getPropertyValue("--dock"))||252),
    commands:app.dock==="commands",collapsed:$("dock").classList.contains("closed")};
}
function scheduleLayout(){
  clearTimeout(layoutTimer);
  if(!app.state?.unlocked)return;
  layoutTimer=setTimeout(()=>{if(app.state?.unlocked)api("app.layout",captureLayout()).catch(()=>{});},90);
}
function bindLayout(){
  window.addEventListener("pointerup",scheduleLayout);
  window.addEventListener("resize",scheduleLayout);
}
async function layoutManager(){
  if(app.restoring||app.batchOpening)throw new Error("请等待当前批次完成。");
  const list=el("div","layoutTools");
  const action=await modal("工作现场",[list,paragraph("保存本工作区各窗口的 SSH 标签、分屏和文件目录。恢复时会重新连接，跳过已删除或目标已更改的连接。不会保存或执行命令。")],
    "关闭",()=>null,{only:true,ready:finish=>{
      list.append(btn("保存当前工作现场",()=>finish("save"),"","download"),
        btn("恢复手动保存的工作现场",()=>finish("saved"),"","grid"),
        btn("恢复上次关闭窗口时的工作现场",()=>finish("last"),"","refresh"));
    }});
  if(!action)return;
  if(action==="save"){
    await api("app.layout",captureLayout());
    const result=await api("app.saveLayout",{workspaceId:app.state.id});
    notify("已保存 "+result.windows+" 个窗口、"+result.tabs+" 个 SSH 标签。");return;
  }
  const scene=await api("layout.load",{lastExit:action==="last"});
  const views=scene.windows,summary=[];
  let live=0,skipped=0;
  for(const [i,w] of views.entries()){
    summary.push("窗口 "+(i+1));
    for(const item of w.tabs){
      const s=resolveTab(item);
      if(s){live++;summary.push("  "+s.name+" · "+s.username+"@"+endpoint(s)+"　"+connectionSummary(s));}
      else{skipped++;summary.push("  跳过　"+(getServer(item.serverId)?.name||"已删除"));}
    }
  }
  if(!live)throw new Error("没有可以恢复的连接。原连接可能已删除或目标已更改。");
  if(!await modal("恢复工作现场",[paragraph(new Date(scene.savedAt).toLocaleString()+"　重新连接 "+live+" 个标签，跳过 "+skipped+" 个。现有标签会保留。"),
    paragraph(summary.join("\n"),"")],"重新连接",()=>true,{wide:true,safe:true}))return;
  const pending=views.filter(w=>w.tabs.some(resolveTab));
  if(!pending.length)return;
  app.restoring=true;
  try{
    if(!app.tabs.size&&!await restoreWindow(pending.shift()))return;
    for(const view of pending)if(!await api("app.restoreWindow",view))break;
  }finally{app.restoring=false;}
}
function resolveTab(item){
  const current=getServer(item.serverId);
  if(current?.protocol==="ssh"&&current.version===item.version)return current;
}
function restoreView(t,saved){
  const v=fileView(t);
  v.follow=saved.follow;
  if(saved.directory)v.pending=absoluteDir(saved.directory);
}
async function restoreWindow(view){
  if(!view||app.batchOpening)return false;
  const failed=[],result=[];
  const batch=app.batchOpening={cancelled:false},stop=$("stopOpening");
  try{
    stop.hidden=false;
    toggleSidebar(!!view.sidebar);
    if(view.sidebar)document.documentElement.style.setProperty("--left",Math.min(innerWidth*.42,Math.max(200,view.sidebar))+"px");
    document.documentElement.style.setProperty("--dock",Math.max(140,Math.min(view.dockHeight,innerHeight*.54))+"px");
    showDock(view.commands?"commands":"files",view.collapsed);
    // Per-window sequential startup keeps the original tab order and serializes trust prompts.
    for(const [i,item] of view.tabs.entries()){
      if(batch.cancelled)break;
      stop.textContent="停止恢复 ("+(i+1)+"/"+view.tabs.length+")";
      const s=resolveTab(item);
      if(!s)continue;
      try{result[i]=await connect(s,null,batch,item);}
      catch(e){failed.push(s.name+" · "+e.message);}
    }
    const pair=view.split?.map(i=>result[i]?.id);
    if(pair?.length===2&&pair.every(id=>app.tabs.has(id))&&pair[0]!==pair[1]){
      app.splitPair=pair;app.verticalSplit=view.vertical;app.splitRatio=Math.max(20,Math.min(80,view.ratio));
    }
    activate(result[view.active]?.id||result.find(t=>t)?.id||app.active);
  }finally{app.batchOpening=null;stop.hidden=true;}
  if(failed.length)await modal("部分标签未恢复",[paragraph(failed.join("\n"),"")],"关闭",()=>true,{only:true});
  return !batch.cancelled;
}
