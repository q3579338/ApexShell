"use strict";
let uploading=null;
async function showBatchProgress(){
  if(!uploading)return;
  const current=uploading,progress=el("div","targets batchDetails");
  for(const row of current.rows.values()){
    const meter=el("progress"),label=el("small","");
    meter.max=100;
    row.render=()=>{
      if(row.total)meter.value=Math.min(100,100*row.bytes/row.total);
      label.textContent=row.total?formatSize(row.bytes)+" / "+formatSize(row.total):row.bytes===0?"0 B":"—";
    };
    row.render();
    progress.append(el("div","bar",el("span","truncate fill",row.name),meter,label));
  }
  await modal(uiText("多机上传"),[paragraph(current.file,""),progress],uiText("关闭"),()=>true,
    {wide:true,only:true,valid:()=>current===uploading,ready:finish=>current.close=()=>finish(null)});
  current.close=null;
  for(const row of current.rows.values())row.render=null;
}
function updateBatchProgress(message){
  const row=uploading?.rows.get(message.sessionId);
  if(!row)return;
  row.bytes=message.bytes;row.total=message.totalBytes;row.render?.();
  const button=$("batchProgress"),rows=[...uploading.rows.values()];
  const percent=r=>r.total?Math.min(100,Math.floor(100*r.bytes/r.total))+"%":r.bytes===0?"0 B":"…";
  button.title=rows.map(r=>r.name+"   "+percent(r)).join("\n");
  button.textContent=uploading.index+" / "+uploading.count+"   ·   "+row.name+" "+percent(row);
  button.hidden=false;button.onclick=guard(showBatchProgress);
}
async function batchUpload(){
  if(app.transfer)return;
  const online=await api("app.liveTargets"),seen=new Set();
  const all=online.filter(t=>!seen.has(t.batchKey)&&seen.add(t.batchKey));
  for(const t of all)t.dir=app.tabs.get(t.id)?.dir;
  if(!all.length)throw new Error("请先打开目标服务器的 SSH 会话。");
  const files=await api("app.pick",{kind:"source",multiple:true});
  if(!files?.length)return;
  if(new Set(files.map(f=>f.name)).size!==files.length)throw new Error(tr("请选择名称不同的文件。","Select files with distinct names.","請選擇名稱不同的檔案。"));
  const paths=new Set(all.map(t=>t.dir).filter(Boolean));
  const dir=field(paths.size===1?([...paths][0]||""):"","远端绝对目录，例如 /tmp");
  const choices=all.map(t=>[t,check((t.here?"":tr("窗口 ","Window ","視窗 ")+t.windowId+" · ")+t.server.name+"   ·   "+t.server.username+"@"+t.server.host+":"+t.server.port)]);
  const listing=el("div","targets",...choices.map(c=>c[1]));
  const heading=el("b","fill");
  const update=()=>heading.textContent="已选 "+choices.filter(([,box])=>box.firstChild.checked).length+" / "+choices.length+" 个会话";
  listing.onchange=update;update();
  const checkAll=checked=>{for(const [,box] of choices)box.firstChild.checked=checked;update();};
  const replace=check("允许覆盖目标目录中的同名文件");
  const result=await modal("多机上传",[paragraph(tr("本地文件　","Files   ","本機檔案　")+files.map(f=>f.name).join("、"),"batchNames"),label("目标目录",dir),
    el("div","bar",heading,btn("全选",()=>checkAll(true),"plain"),btn("清空",()=>checkAll(false),"plain")),
    listing,replace,paragraph(tr("同一账号、主机和线路只列一次。默认跳过同名文件，最多同时上传到 4 台服务器。","Duplicate accounts on the same host and route are grouped. Existing files are skipped by default. Up to 4 servers at once.","相同帳號、主機和路線只列一次。預設略過同名檔案，最多同時上傳至 4 台伺服器。"))],"核对目标",()=>{
    const tabs=choices.filter(c=>c[1].firstChild.checked).map(c=>c[0]);
    if(!tabs.length)throw new Error("请勾选目标服务器。");
    return {tabs,directory:absoluteDir(dir.value.trim()),replace:replace.firstChild.checked};
  });
  if(!result)return;
  const {tabs,directory}=result;
  const confirmed=await modal("向 "+tabs.length+" 个会话上传",[
    el("code","batchNames",files.map(f=>joinPath(directory,f.name)).join("\n")),paragraph(tabs.map(t=>t.server.name+"　"+t.server.username+"@"+t.server.host+":"+t.server.port).join("\n"),""),
    paragraph(result.replace?"已有同名文件将被覆盖。":"已有同名文件将跳过。")
  ],"确认上传",()=>true,{danger:result.replace,safe:true});
  if(!confirmed)return;
  const results=[],button=$("batchProgress");
  try{
    for(const [i,file] of files.entries()){
      uploading?.close?.();button.hidden=true;
      uploading={file:file.name,index:i+1,count:files.length,rows:new Map(tabs.map(t=>[t.id,{name:t.server.name}]))};
      let reply;
      try{reply=await transfer("sftp.batchUpload",{sessionIds:tabs.map(t=>t.id),sessionStamps:tabs.map(t=>t.stamp),
        remotePath:joinPath(directory,file.name),fileToken:file.token,progress:true,
        replace:result.replace},"正在上传 "+file.name+" 至 "+tabs.length+" 个会话…");}
      catch(error){
        for(const t of tabs)results.push({sessionId:t.id,file:file.name,error:error.message});
        continue;
      }
      for(const r of reply.results)results.push({...r,file:file.name});
      if(reply.results.some(r=>r.cancelled)){
        for(const pending of files.slice(i+1))for(const t of tabs)results.push({sessionId:t.id,file:pending.name,cancelled:true});
        break;
      }
    }
  }finally{uploading?.close?.();uploading=null;button.hidden=true;button.onclick=null;button.title="";}
  const count=results.filter(r=>r.ok).length;
  const summary=results.map(r=>{
    const s=tabs.find(t=>t.id===r.sessionId).server;
    return (files.length>1?r.file+" · ":"")+s.name+"　"+s.host+":"+s.port+"　"+(r.ok?"上传成功":r.error||"未完成");
  });
  const skipped=results.filter(r=>r.skipped).length,cancelled=results.filter(r=>r.cancelled).length;
  const totals="成功 "+count+"　跳过 "+skipped+"　取消 "+cancelled+"　失败 "+(results.length-count-skipped-cancelled);
  await modal("上传完成 "+count+" / "+results.length,[el("b","",totals),paragraph(summary.join("\n"),"")],"关闭",()=>true,{only:true});
}
