"use strict";
const columnNames=["名称","主机","端口","用户名","网络","分组","备注"];
const standardColumns=()=>({visible:[true,true,true,true,true,true,false],widths:[0,0,0,0,0,0,0]});
let connectionColumns=standardColumns(),sortBy=null;
function loadColumns(){
  try{
    const c=JSON.parse(localStorage.getItem("apex.columns"));
    if(c?.visible.length===7&&c?.widths.length===7&&c.visible[0]===true&&
      c.widths.every(n=>Number.isInteger(n)&&n>=0&&n<=650)&&c.visible.every(v=>typeof v==="boolean"))connectionColumns=c;
    else connectionColumns=standardColumns();
  }catch{connectionColumns=standardColumns();}
  applyColumns();
}
function applyColumns(save=false){
  const {visible,widths}=connectionColumns;
  const table=document.querySelector(".connections");
  const min=[138,134,62,92,91,82,110];
  let total=98;
  [...table.tHead.rows[0].cells].slice(0,7).forEach((th,i)=>{
    table.classList.toggle("without"+i,!visible[i]);
    th.style.width=widths[i]?widths[i]+"px":"";
    if(visible[i])total+=widths[i]||min[i];
    th.setAttribute("aria-sort",sortBy?.i===i?sortBy.sign===1?"ascending":"descending":"none");
  });
  table.style.minWidth=total+"px";
  if(save)localStorage.setItem("apex.columns",JSON.stringify(connectionColumns));
}
function columnEditor(){
  const page=el("div","formPage",paragraph("拖动表头分隔线调整列宽，双击分隔线恢复自动宽度。列布局保存在这台电脑上。"));
  const controls=columnNames.map((title,i)=>{
    const c=check(title,connectionColumns.visible[i]);c.firstChild.disabled=i===0;
    page.append(c);return c.firstChild;
  });
  let reset=false;
  page.append(el("div","bar",btn("恢复默认列宽和显示",()=>{
    controls.forEach((c,i)=>c.checked=standardColumns().visible[i]);reset=true;
  })));
  page.saveColumns=()=>{
    if(reset)connectionColumns=standardColumns();
    connectionColumns.visible=controls.map(c=>c.checked);applyColumns(true);
  };
  return page;
}
function orderServers(list,path){
  if(!sortBy)return list;
  const field=s=>[s.name,s.host,s.port,s.username,connectionSummary(s),path(s.groupId),s.notes][sortBy.i]??"";
  const comparator=new Intl.Collator(undefined,{numeric:true,sensitivity:"base"});
  return list.sort((a,b)=>sortBy.sign*comparator.compare(field(a),field(b)));
}
function configureColumns(){
  const head=document.querySelector(".connections thead");
  head.oncontextmenu=e=>{e.preventDefault();showOptions(3);};
  [...head.rows[0].cells].forEach((th,i)=>{
    if(i===7){th.append(hint(btn("",()=>showOptions(3),"icon","panel"),"调整连接列表栏位"));return;}
    const grip=el("i","columnGrip");
    grip.title="拖动调宽，双击复位";
    grip.onpointerdown=e=>{
      e.preventDefault();grip.setPointerCapture(e.pointerId);
      const x=e.clientX,width=th.offsetWidth;
      grip.onpointermove=event=>{
        if(!grip.hasPointerCapture(event.pointerId))return;
        connectionColumns.widths[i]=Math.round(Math.min(650,Math.max(i===0?110:58,width+event.clientX-x)));
        applyColumns();
      };
    };
    grip.onlostpointercapture=()=>applyColumns(true);
    grip.ondblclick=()=>{connectionColumns.widths[i]=0;applyColumns(true);};
    th.tabIndex=0;
    th.onclick=e=>{
      if(e.target===grip)return;
      sortBy=sortBy?.i!==i?{i,sign:1}:sortBy.sign===1?{i,sign:-1}:null;
      applyColumns();renderHome();
    };
    th.onkeydown=e=>{if(e.key==="Enter")th.click();};
    th.append(grip);
  });
  loadColumns();
  window.addEventListener("storage",e=>{if(e.key==="apex.columns")loadColumns();});
}
async function moveConnections(servers,groupId){
  const rows=servers.map(verifiedServer);
  await mutate("server.move",{ids:rows.map(s=>s.id),groupId});
  if(groupId)app.collapsed.delete(groupId);
  renderTree();notify("已移动 "+rows.length+" 条连接。");
}
async function chooseGroup(rows){
  const to=groupSelect(rows[0].groupId);
  await modal("移动连接",[label("将 "+rows.length+" 条连接移动到",to)],"移动",()=>moveConnections(rows,to.value||null));
}
function serverDrag(node,server){
  node.draggable=true;
  node.ondragstart=e=>{
    if(e.target.closest("button")&&e.target.closest("button")!==node){e.preventDefault();return;}
    app.dragServers=marked.has(server.id)&&node.tagName==="TR"?selectedServers():[server];
    e.dataTransfer.setData("application/x-apex-servers",server.id);e.dataTransfer.effectAllowed="move";
  };
  node.ondragend=()=>app.dragServers=null;
}
function folderDrop(node,id){
  node.ondragover=e=>{if(app.dragServers){e.preventDefault();node.classList.add("dropFolder");}};
  node.ondragleave=()=>node.classList.remove("dropFolder");
  node.ondrop=guard(async e=>{
    e.preventDefault();node.classList.remove("dropFolder");
    const servers=app.dragServers;app.dragServers=null;
    if(servers?.length)await moveConnections(servers,id);
  });
}
