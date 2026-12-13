"use strict";
const directory={marked:new Set(),anchor:null,filterFolded:false,visits:new Map(),ordering:0};
function resetTreeMarks(){
  directory.marked.clear();
  directory.anchor=null;
}
function clearDirectoryState(){
  resetTreeMarks();directory.visits.clear();directory.filterFolded=false;
  directory.ordering++;
}
function showTreeSelection(){
  for(const item of $("tree").children)item.classList.toggle("marked",directory.marked.has(item));
}
function treeItems(){return [...$("tree").children].filter(n=>n.record);}
function selectTreeItem(item,e){
  const toggle=e.ctrlKey||e.metaKey;
  if(!toggle&&!e.shiftKey&&!e.selectionOnly){resetTreeMarks();showTreeSelection();return false;}
  const marks=directory.marked,items=treeItems();
  if(!toggle)marks.clear();
  if(e.shiftKey&&directory.anchor&&items.includes(directory.anchor)){
    const a=items.indexOf(directory.anchor),b=items.indexOf(item);
    for(const n of items.slice(Math.min(a,b),Math.max(a,b)+1))marks.add(n);
  }else{
    if(toggle&&marks.has(item))marks.delete(item);else marks.add(item);
    directory.anchor=item;
  }
  showTreeSelection();item.focus({preventScroll:true});return true;
}
function wireTreeItem(item,record,group,level){
  item.record=record;item.depth=level;item.dataset.id=record.id;
  item.dataset.kind=group?"group":"server";
  item.onkeydown=guard(e=>treeKey(e,item));
}
function treeRecords(item){
  return directory.marked.size?[...directory.marked].map(n=>n.record):[item.record].filter(Boolean);
}
function directoryIds(records){
  return {serverIds:records.filter(s=>s.protocol).map(s=>s.id),groupIds:records.filter(s=>!s.protocol).map(s=>s.id)};
}
function directoryRows(records){
  const ids=directoryIds(records),wanted=new Set(ids.serverIds);
  for(const id of ids.groupIds)for(const s of groupRows(id))wanted.add(s.id);
  return app.state.servers.filter(s=>wanted.has(s.id));
}
async function deleteItems(items){
  if(!items.some(x=>!x.protocol))return removeServer(items);
  if(items.length===1)return removeGroup(items[0]);
  const message=tr("所选分组、所有下级内容及单独选中的连接将一起移入回收站，包含当前筛选隐藏的项目。","Selected folders, their contents and selected connections will move to Trash, including items hidden by filters.","所選群組、其下全部項目及單獨選取的連線將一起移至資源回收筒，包含篩選隱藏的項目。");
  const expectedRevision=app.state.revision;
  if(await ask(uiText("删除所选项目"),message+"\n\n"+items.map(s=>s.name).join("、"),uiText("删除"),true))
    await mutate("group.delete",{...directoryIds(items),includeChildren:true,expectedRevision});
}
function treeMenu(e,item,one){
  if(!directory.marked.has(item))selectTreeItem(item,{selectionOnly:true});
  const records=treeRecords(item);
  if(records.length===1)return one();
  const rows=directoryRows(records);
  const items=rows.length?[["external",tr("打开连接","Open connections","開啟連線")+" ("+rows.length+")",()=>openSelection(rows)],
    ["network",uiText("设置 VLESS"),()=>assignNodes(rows)],null]:[];
  menu(e,[...items,...clipboardItems(records,null,false),null,["trash",uiText("删除所选项目"),()=>deleteItems(records)]]);
}
function pasteTarget(record){return record?.protocol?record.groupId:record?.id??null;}
function directoryKeys(e,items,target){
  if((!e.ctrlKey&&!e.metaKey)||e.altKey||e.shiftKey)return false;
  const key=e.key.toLowerCase();
  if(!["x","c","v"].includes(key))return false;
  e.preventDefault();e.stopPropagation();
  if(e.repeat)return true;
  if(key==="v"){if(items.length<=1)guard(()=>pasteConnections(target))();}
  else if(items.length)guard(()=>stageConnections(items,key==="x"))();
  return true;
}
function treeKey(e,item){
  if(e.isComposing||e.altKey||e.defaultPrevented)return;
  const items=treeRecords(item),toggle=e.ctrlKey||e.metaKey,key=e.key;
  if(directoryKeys(e,items,pasteTarget(items[0])))return;
  if(toggle&&key.toLowerCase()==="a"){
    e.preventDefault();directory.marked=new Set(treeItems());showTreeSelection();return;
  }
  if(key==="Delete"&&items.length){e.preventDefault();if(!e.repeat)return deleteItems(items);return;}
  if(key==="F2"&&items.length===1){e.preventDefault();return items[0].protocol?serverEditor(items[0]):groupEditor(items[0]);}
  if(key==="Enter"&&items.length===1&&items[0]!==item.record){
    e.preventDefault();const chosen=treeItems().find(n=>n.record===items[0]);chosen?.click();return;
  }
  if(key==="Enter"&&items.length>1){e.preventDefault();const rows=directoryRows(items);if(rows.length)return openSelection(rows);return;}
  if(key===" "&&item.record){e.preventDefault();selectTreeItem(item,{ctrlKey:true});return;}
  if(!["ArrowDown","ArrowUp","Home","End","ArrowLeft","ArrowRight"].includes(key))return;
  e.preventDefault();
  const all=[...$("tree").children],pos=all.indexOf(item),right=key==="ArrowRight",left=key==="ArrowLeft";
  let next;
  if(right||left){
    if(item.dataset.kind==="group"&&item.getAttribute("aria-expanded")===(right?"false":"true")){
      item.click();treeItems().find(n=>n.record.id===item.record.id)?.focus();return;
    }
    if(left)next=all.slice(0,pos).reverse().find(n=>!n.record||n.depth<item.depth);
    else if(!item.record||all[pos+1]?.depth>item.depth)next=all[pos+1];
  }else next=all[key==="End"?all.length-1:key==="Home"?0:pos+(key==="ArrowUp"?-1:1)];
  if(!next)return;
  if(next.record){
    if(!directory.anchor)directory.anchor=item.record?item:next;
    selectTreeItem(next,{selectionOnly:true,shiftKey:e.shiftKey,ctrlKey:toggle&&e.shiftKey});
  }else{resetTreeMarks();showTreeSelection();}
  next.focus();
}
function rowNavigation(e,row,s,list){
  if(e.isComposing||e.altKey||e.defaultPrevented)return true;
  const key=e.key,toggle=e.metaKey||e.ctrlKey;
  if((toggle&&["x","c","v"].includes(key.toLowerCase()))){
    const rows=marked.size?selectedServers():[s];
    if(directoryKeys(e,rows,rows[0]?.groupId))return true;
  }
  if(key===" "){e.preventDefault();markRow(s,list,{ctrlKey:true});return true;}
  if(!["Home","End","ArrowUp","ArrowDown"].includes(key))return false;
  e.preventDefault();
  const target=key==="Home"?0:key==="End"?list.length-1:list.indexOf(s)+(key==="ArrowUp"?-1:1);
  if(list[target]){
    if(e.shiftKey&&!anchor)anchor=s;
    if(!toggle||e.shiftKey)markRow(list[target],list,e);
    $("rows").children[target].focus();
  }
  return true;
}
function clipboardItems(items,target,canPaste=true){
  const actions=items.length?[
    ["edit",uiText("剪切"),()=>stageConnections(items,true)],
    ["file",uiText("复制"),()=>stageConnections(items,false)]
  ]:[];
  if(app.state.clipboard){
    if(canPaste&&target)actions.push(["folder",uiText("粘贴"),()=>pasteConnections(target)]);
    actions.push(["folder",uiText("粘贴到根目录"),()=>pasteConnections(null)]);
  }
  return actions;
}
async function stageConnections(items,cut){
  const state=app.state;
  if(items.some(s=>!(s.protocol?state.servers:state.groups).includes(s)))throw new Error(uiText("源项目已改变，请重新选择。"));
  const result=await api("connection.stage",{...directoryIds(items),cut,expectedRevision:state.revision});
  if(app.state!==state)return;
  state.clipboard=result;
  const count=result.serverCount+result.groupCount;
  notify(tr((cut?"已剪切":"已复制")+" "+count+" 项，请选择目标分组粘贴。",(cut?"Cut ":"Copied ")+count+" items. Paste into a folder.",(cut?"已剪下":"已複製")+" "+count+" 項，請選擇目標群組貼上。"));
}
async function pasteConnections(groupId){
  const clip=app.state.clipboard;if(!clip){notify(uiText("请先复制或剪切连接或分组。"));return;}
  if(directory.pasting)return;
  directory.pasting=true;
  try{
    await mutate("connection.paste",{token:clip.token,groupId:groupId||null});
    resetConnectionFilters();app.group=groupId||null;
    const parents=new Map(app.state.groups.map(s=>[s.id,s.parentId])),seen=new Set();
    for(let id=groupId;id&&!seen.has(id);id=parents.get(id)){app.collapsed.delete(id);seen.add(id);}
    activate(null);
    const n=clip.serverCount,g=clip.groupCount;
    notify(tr("已粘贴 "+g+" 个分组、"+n+" 条连接。","Pasted "+g+" folders and "+n+" connections.","已貼上 "+g+" 個群組、"+n+" 條連線。"));
  }finally{directory.pasting=false;}
}
function foldAll(fold){
  directory.filterFolded=true;
  app.collapsed=new Set(fold?app.state.groups.map(g=>g.id):[]);
  renderTree();
}
function folderMenu(e){
  menu(e,[["plus","新建连接",()=>serverEditor({},null)],["folderPlus","新建分组",()=>groupEditor({},null)],
    ...clipboardItems([],null),null,["down","全部展开",()=>foldAll(false)],["right","全部折叠",()=>foldAll(true)],
    ["trash","回收站",showTrash]]);
}
async function refreshAccessOrder(){
  if(!sortBy?.recent||!app.state?.unlocked)return;
  const order=++directory.ordering,state=app.state;
  const visits=await api("history.list",{all:true}).catch(()=>null);
  if(!visits){if(app.state===state)notify(uiText("未能读取最近连接。"));return;}
  const {ids}=visits;
  if(state!==app.state||order!==directory.ordering||!sortBy?.recent)return;
  directory.visits=new Map(ids.map((id,i)=>[id,i]));renderHome();
}
function orderDirectory(i){
  sortBy=i==="recent"?{recent:true}:i===null?null:{i,sign:1};
  applyColumns();renderHome();return refreshAccessOrder();
}
function connectionTools(e){
  const rows=selectedServers();
  menu(e,[["search","最近连接",showRecent],["grid","按访问时间排序",()=>orderDirectory("recent")],
    ["grid","按名称排序",()=>orderDirectory(0)],["grid","按主机排序",()=>orderDirectory(1)],
    ["grid","按分组排序",()=>orderDirectory(5)],["refresh","恢复原有顺序",()=>orderDirectory(null)],null,
    ...clipboardItems(rows,app.group),["panel","调整连接列表栏位",()=>showOptions(3)],["trash","回收站",showTrash]]);
}
function needsKey(s){return s.protocol==="ssh"&&s.authentication==="privateKey"&&!app.state.keys.some(k=>k.id===s.managedKeyId);}
async function chooseConnectionKey(s){
  if(!app.state.keys.length)await keyManager();
  if(!app.state.keys.length)return;
  const server=verifiedServer(s);
  const options=app.state.keys.map(k=>[k.id,k.name+" · "+k.type]);
  const selectKey=select([["",uiText("选择私钥…")],...options],server.managedKeyId||"");
  const fingerprint=el("code","fingerprint");
  selectKey.onchange=()=>{fingerprint.textContent=app.state.keys.find(k=>k.id===selectKey.value)?.fingerprint||"";};
  selectKey.onchange();
  return modal(uiText("为此连接选择私钥"),[paragraph(server.name+" · "+server.username+"@"+endpoint(server),""),
    label(uiText("私钥"),selectKey),fingerprint],"保存",()=>{
    if(!selectKey.value)throw new Error(uiText("选择私钥…"));
    return mutate("server.save",{id:verifiedServer(server).id,authentication:"privateKey",managedKeyId:selectKey.value});
  });
}
function displayPresets(width,height){
  const presets=["800x600","1024x768","1280x720","1280x800","1280x1024","1366x768","1440x900","1600x900","1680x1050","1920x1080","1920x1200","2560x1440","2560x1600","3440x1440","3840x2160"];
  const pairValue=width.value+"x"+height.value;
  const sizes=select([["",uiText("系统默认")],...presets.map(v=>[v,v.replace("x"," × ")]),["custom",uiText("自定义")]],
    pairValue==="x"?"":presets.includes(pairValue)?pairValue:"custom");
  let custom=sizes.value==="custom"?[width.value,height.value]:["",""];
  function sync(){
    if(!width.disabled)custom=[width.value,height.value];
    const manual=sizes.value==="custom";
    const values=manual?custom:sizes.value.split("x");
    width.disabled=height.disabled=!manual;
    width.value=values[0]||"";height.value=values[1]||"";
    width.required=height.required=manual;
  }
  width.disabled=height.disabled=true;sizes.onchange=sync;sync();
  const section=el("div","directorySizes",label(uiText("分辨率"),sizes),pair(label("宽度",width),label("高度",height)));
  section.custom=()=>sizes.value==="custom";return section;
}
function trashEntry(r,row){
  const block=el("div","",row);
  if(r.contents?.length){
    const details=el("details","trashBranch",el("summary","",tr("查看组内项目","View folder contents","查看群組內容")+" ("+r.contents.length+")"));
    function populate(){
      if(details.children.length>1)return;
      for(const item of r.contents){
        const entry=el("div","item",item.kind==="group"?icon("folder","folder"):serverIcon({protocol:item.kind}),el("span","truncate",item.name));
        entry.title=item.name;entry.style.paddingLeft=Math.min(12,item.depth)*14+"px";details.append(entry);
      }
    }
    details.ontoggle=()=>{if(details.open)populate();};block.append(details);
  }
  return block;
}
function filterTrash(entries,filter){
  const needle=filter.trim().toLowerCase();
  for(const {r,row,block} of entries){
    const includes=s=>s.name.toLowerCase().includes(needle);
    const childMatch=!!needle&&r.contents?.some(includes);
    block.hidden=!includes(r)&&!childMatch;
    if(block.hidden)row.firstChild.checked=false;
    const details=block.querySelector("details");
    if(details)details.open=!!childMatch;
  }
}
