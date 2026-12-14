"use strict";
function resetConnectionFilters(){
  directory.filterFolded=false;app.group=null;app.filter=$("search").value="";app.protocolFilter=$("protocolFilter").value="";
}
function setState(next) {
  if(app.state?.revision>next.revision)return;
  const changed=next.id!==app.state?.id || next.unlocked!==app.state?.unlocked;
  if(changed){
    clearDirectoryState();resetSelection();clearInterval(rdpTimer);$("rdpRoutes").hidden=true;
    app.collapsed.clear();resetConnectionFilters();app.commandGroup=null;
    $("protocolFilter").onchange=e=>{
      directory.filterFolded=false;app.protocolFilter=e.target.value;renderTree();renderHome();
    };
    $("shortcuts").replaceChildren();$("commandGroups").replaceChildren();
    $("tree").replaceChildren();$("rows").replaceChildren();$("entries").replaceChildren();
    $("space").replaceChildren();$("heading").textContent="全部连接";status("");
  }
  // Use the original selected command folder on unlock or first migration, but keep each open window independent.
  const initialLibrary=next.commandGroups?.some(g=>g.id.startsWith("fs:"))&&!app.state?.commandGroups?.some(g=>g.id.startsWith("fs:"));
  if(next.unlocked&&next.commandLayout&&(changed||initialLibrary)){
    const {selected,width,height}=next.commandLayout;
    app.commandGroup=selected;
    if(next.commandGroups.some(g=>g.id.startsWith("fs:"))){
      if(width>=175)document.documentElement.style.setProperty("--left",Math.min(innerWidth*.42,Math.max(200,width))+"px");
      if(height>=135)document.documentElement.style.setProperty("--dock",Math.max(140,Math.min(height,innerHeight*.54))+"px");
    }
  }
  const refreshOptions=changed||JSON.stringify(app.state?.settings)!==JSON.stringify(next.settings);
  app.state=next;syncLanguage();
  if(changed){resetCommandDraft();$("context").hidden=true;$("context").replaceChildren();}
  if(refreshOptions){syncOptions();if(next.unlocked&&!changed)tabDetails();}
  if(app.group&&!next.groups.some(g=>g.id===app.group))app.group=null;
  if(!changed)$("context").hidden=true;
  $("start").hidden=next.unlocked;$("shell").hidden=!next.unlocked;
  if(!next.unlocked){renderWelcome();return;}
  $("space").replaceChildren(Object.assign(el("img"),{src:"icon.png",alt:""}),el("span","truncate",next.name),icon("down","chevron"));
  $("space").title=next.name+" · 切换工作区";
  renderTree();renderHome();renderTabs();renderCommands();
  if(changed) {
    activate(null);refreshAccessOrder();
    if(next.settings===null)notify("终端设置无法读取，暂用默认值。原文件已保留。");
    if(next.commandError)notify("快捷命令库无法读取，已暂停命令编辑和备份导出。");
  }
}
async function mutate(method,args){
  const result=await api(method,{expectedRevision:app.formRevision??app.state?.revision,...args});
  setState(result);
  return result;
}
function requireIdle(){
  if(!$("rdpRoutes").hidden)throw new Error("请先在右上角「RDP 代理」中停止运行的代理。");
  if(app.batchOpening)throw new Error("请先等待批量连接结束，或在底栏停止排队。");
  if(app.tabs.size || app.transfer)throw new Error("请关闭 SSH 标签并等待传输完成，再切换或锁定工作区。");
}
function renderWelcome(){
  const s=app.state;
  const body=$("welcomeBody");body.replaceChildren();
  if(s.workspaces.length){
    const list=workspaceSelect(),pwd=secret("请输入主密码");
    const refresh=()=>pwd.hidden=!s.workspaces.find(x=>x.id===list.value)?.protected;
    list.onchange=refresh;refresh();
    const enter=btn("打开工作区",async()=>{
      enter.disabled=true;
      try {await mutate("workspace.unlock",{id:list.value,password:pwd.hidden?"":pwd.value});}
      finally {enter.disabled=false;pwd.value="";}
    },"primary","lock");
    pwd.onkeydown=e=>{if(e.key==="Enter")enter.click();};
    body.append(list,pwd,enter,el("hr"));
    if(!pwd.hidden)pwd.focus();
  }else body.append(el("h2","","打开你的工作区"),paragraph("从 Windows、Mac 或 Linux 导入 .apexbak 备份，也可以从空白工作区开始。"));
  body.append(btn("导入加密备份",restoreWorkspace,s.workspaces.length?"":"primary","import"),btn("新建工作区",createWorkspace,"","plus"));
}
async function changePassword(){
  const protectedWorkspace=app.state.workspaces.find(w=>w.id===app.state.id)?.protected;
  const current=secret(),password=secret("至少 8 个字符"),again=secret(),remove=check("取消工作区主密码");
  const a=label("新主密码",password),b=label("再次输入",again);
  remove.firstChild.onchange=()=>{a.hidden=b.hidden=remove.firstChild.checked;};
  const result=await modal("工作区主密码",[protectedWorkspace?label("当前主密码",current):null,a,b,
    protectedWorkspace?remove:null,paragraph("主密码用于打开这个工作区。取消后，能读取整个工作区的人也能使用其中的登录凭据。此前导出的备份仍使用原密码。")],
    "保存",()=>{
      const clear=remove.firstChild.checked;
      if(!clear&&(password.value!==again.value||password.value.length<8))throw new Error("请填写两次一致的新主密码，至少 8 个字符。");
      return mutate("workspace.password",{current:current.value,password:clear?"":password.value,remove:clear});
    },{safe:true});
  current.value=password.value=again.value="";
  if(result)notify("工作区主密码已更新。");
}
function workspaceSelect(){
  return select(app.state.workspaces.map(w=>[w.id,w.name+(w.protected?"  ·  已加密保护":"")]),app.state.id);
}
async function switchWorkspace(){
  requireIdle();
  const list=workspaceSelect(), pwd=secret();
  const refresh=()=>{pwd.parentElement.hidden=!app.state.workspaces.find(w=>w.id===list.value)?.protected;};
  const pw=label("工作区主密码",pwd);
  list.onchange=refresh;refresh();
  await modal("切换工作区",[list,pw],"打开",()=>mutate("workspace.switch",{id:list.value,password:pwd.value}));
}
async function createWorkspace(){
  requireIdle();
  const name=field("我的工作区"),pwd=secret("留空则打开时不询问"),again=secret();
  await modal("新建工作区",[label("名称",name),label("主密码（可选，至少 8 个字符）",pwd),label("再次输入",again),
    paragraph("未设置主密码时，拿到工作区文件的人也能使用其中的登录凭据。")],"创建",()=>{
    if(pwd.value!==again.value)throw new Error("两次输入的主密码不一致。");
    return mutate("workspace.create",{name:name.value,password:pwd.value});
  });
}
const summaryText=s=>s.servers+" 条连接，"+s.groups+" 个分组，"+s.commands+" 条命令，"+s.keys+" 把密钥";
async function exportWorkspace(){
  const pwd=secret("至少 8 个字符"),repeat=secret();
  const backup=await modal("导出加密备份",[
    paragraph("将「"+app.state.name+"」的连接、分组、设置、快捷命令、托管密钥和已保存的凭据导出到一个 .apexbak 文件。外部路径指向的文件不会打包。",""),
    label("备份密码",pwd),label("再次输入",repeat),paragraph("导入时需要备份密码。已设主密码的工作区还要用原主密码解锁。")
  ],"选择保存位置",async()=>{
    if(pwd.value!==repeat.value || pwd.value.trim()==="" || pwd.value.length<8)throw new Error("请输入两次一致的备份密码，至少 8 个字符。");
    const file=await api("app.pick",{kind:"saveBackup"});
    if(!file)throw new Error("尚未选择保存位置。");
    await api("workspace.export",{fileToken:file.token,password:pwd.value,expectedRevision:app.formRevision});
    return file;
  });
  pwd.value=repeat.value="";
  if(backup)notify("备份已保存到 "+backup.name);
}
async function restoreWorkspace(){
  requireIdle();
  const file=await api("app.pick",{kind:"backup"});
  if(!file)return;
  const pwd=secret();
  const info=await modal("导入加密备份",[paragraph(file.name,""),label("备份密码",pwd),
    paragraph("支持 Windows 0.8 及本版导出的 .apexbak 文件。下一步核对备份内容。")],"查看备份",
    ()=>api("workspace.preview",{fileToken:file.token,password:pwd.value}));
  if(!info)return;
  const name=field("导入的工作区"),master=secret();
  const result=await modal("确认导入",[
    el("b","",summaryText(info.summary)),paragraph("备份时间  "+new Date(info.created).toLocaleString()),
    label("新工作区名称",name),info.protected?label("原工作区主密码",master):null,
    paragraph("导入后打开新工作区。当前工作区会保留，可在左上角切换。")
  ],"导入并打开",()=>mutate("workspace.restore",{fileToken:file.token,digest:info.digest,name:name.value,password:pwd.value,masterPassword:master.value}));
  pwd.value="";master.value="";
  if(result)notify("已导入 "+result.servers.length+" 条连接。"+(result.commandError?"快捷命令库无法读取，已暂停命令编辑和备份导出。":""));
}
async function importKey(){
  const file=await api("app.pick",{kind:"key"});
  if(!file)return;
  const name=field(file.name),pwd=secret("未加密可留空");
  const result=await modal("导入本机私钥",[label("密钥名称",name),label("私钥口令",pwd),
    paragraph("导入后保存在当前工作区的密钥库中。编辑 SSH 连接时可直接选择。")],"导入",
    ()=>mutate("key.import",{fileToken:file.token,name:name.value,passphrase:pwd.value}));
  pwd.value="";
  if(result)notify("密钥已导入，可在编辑连接时选择。");
}
function names(){
  const lookup=new Map(app.state.groups.map(g=>[g.id,g]));
  function path(id){
    const seen=new Set(),parts=[];
    while(lookup.has(id)&&!seen.has(id)){
      seen.add(id);const g=lookup.get(id);parts.unshift(g.name);id=g.parentId;
    }
    return parts.join(" / ");
  }
  return path;
}
function groupSelect(value,except){
  const name=names();
  return select([["","未分组"],...app.state.groups.filter(g=>g.id!==except).map(g=>[g.id,name(g.id)])],value??"");
}
async function groupEditor(group={},parentId=app.group){
  const name=field(group.name),parent=groupSelect(group.id?group.parentId:parentId,group.id);
  await modal(group.id?"编辑分组":"新建分组",[label("名称",name),label("上级分组",parent)],"保存",
    ()=>mutate("group.save",{id:group.id,name:name.value,parentId:parent.value||null}));
}
async function removeGroup(group){
  const expectedRevision=app.state.revision;
  const warning=app.filter||app.protocolFilter?tr("筛选隐藏的连接也会移到回收站。","This includes connections hidden by the current filters.","篩選隱藏的連線也會移至資源回收筒。"):"";
  if(await ask("删除分组","「"+group.name+"」及其所有子分组和连接将一起移到回收站。已打开的会话会保持连接。"+warning,"删除",true))
    await mutate("group.delete",{id:group.id,includeChildren:true,expectedRevision});
}
async function removeServer(server){
  const expectedRevision=app.state.revision;
  const rows=Array.isArray(server)?server:[server];
  const label=rows.length===1?"「"+rows[0].name+"」":"选中的 "+rows.length+" 条连接";
  if(await ask("删除连接","确定将"+label+"移到回收站？已打开的会话会保持连接。","删除",true))
    await mutate("server.delete",{serverIds:rows.map(s=>verifiedServer(s).id),expectedRevision});
}
async function showTrash(){
  const list=el("div","targets trashList"),find=field("",uiText("搜索已删除的分组或连接"),"search"),entries=app.state.trash.map(r=>{
    const caption=r.kind==="group"?"分组":r.kind.toUpperCase();
    const row=check(""),when=r.deletedAt?new Date(r.deletedAt).toLocaleString():"";
    row.append(r.kind==="group"?icon("folder","folder"):serverIcon({protocol:r.kind}),
      el("span","truncate",r.name),el("span","hint",caption),el("span","hint",when));
    row.title=r.name;const block=trashEntry(r,row);list.append(block);
    return {id:r.id,row,block,r};
  });
  if(!entries.length)return modal("回收站",[paragraph("回收站为空。")],"关闭",()=>true,{only:true});
  find.oninput=()=>filterTrash(entries,find.value);
  find.onkeydown=e=>{if(e.key==="Enter")e.preventDefault();};
  const restored=await modal("回收站",[paragraph("已删除的项目保留 30 天。恢复分组时，一起删除的子分组和连接也会还原。"),find,list],
    "恢复所选",()=>{
      const ids=entries.filter(v=>!v.block.hidden&&v.row.firstChild.checked).map(v=>v.id);
      if(!ids.length)throw new Error("请先勾选要恢复的项目。");
      return mutate("trash.restore",{ids});
    },{wide:true});
  if(restored){
    resetConnectionFilters();renderTree();renderHome();
    const repair=restored.servers.filter(s=>{
      if(s.route!=="jump")return false;
      const jump=getServer(s.network.jumpId);
      return !jump||jump.protocol!=="ssh"||jump.route!=="direct"||jump.requiresProxy;
    });
    if(repair.length)await modal("已恢复，请重新指定跳板机",[
      paragraph("以下连接的跳板机已更改或不存在。请在「代理服务器」里重选后再打开。"),
      paragraph(repair.map(s=>s.name).join("、"),"")],"关闭",()=>true,{only:true});
    else notify("已恢复到连接管理器。");
  }
}
async function serverEditor(s={},groupId=app.group,tab=0){
  const protocol=select([["ssh","SSH"],["rdp","Windows · RDP"]],s.protocol||"ssh");
  const group=groupSelect(s.id?s.groupId:groupId),name=field(s.name,"默认使用主机地址"),host=field(s.host,"IP 地址或域名");
  const port=field(s.port||22,"","number"),user=field(s.username),password=secret(s.hasPassword?"••••••••   已保存，留空保留":"留空则连接时询问");
  const hasExternal=needsKey(s);
  const auth=select([["","密码"],...app.state.keys.map(k=>[k.id,"私钥 · "+k.name]),
    ...(hasExternal?[["external","外部私钥 · 需重新导入"]]:[])],hasExternal?"external":s.managedKeyId||"");
  const clear=check("清除已保存的密码"),notes=el("textarea");notes.value=s.notes||"";
  const width=field(s.rdpDisplay?.width,"默认","number"),height=field(s.rdpDisplay?.height,"默认","number");
  const full=check("全屏",s.rdpDisplay?.fullScreen);
  const rdp=displayPresets(width,height),credentials=label("认证方式",auth);
  const pw=label("登录密码",password);
  const prompt=paragraph(tr("双击用默认客户端。直连时可选 FreeRDP 3，支持工作区密码。通过代理连接时需在客户端输入密码。",
    "Double-click for your default client. Choose FreeRDP 3 for direct connections with a saved or one-time password. Proxies require a password prompt.",
    "按兩下使用預設用戶端。直連時可選 FreeRDP 3，支援工作區密碼。代理連線須在用戶端輸入密碼。"));
  const reminder=paragraph("更改主机、端口、用户名或认证方式后，不会沿用旧密码。");
  const keyInfo=paragraph("需要新私钥时，请先从左下角的钥匙按钮导入。");
  const encodingNames=new Set(["utf-8","gb2312","gb18030","big5","shift_jis","iso-8859-1",s.encoding||"utf-8"]);
  const encoding=select([...encodingNames].map(x=>[x,x.toUpperCase()]),s.encoding||"utf-8");
  const terminal=pair(credentials,label("终端编码",encoding));
  const net=networkEditor(s,protocol);
  function sync(){
    net.refresh();
    const ssh=protocol.value==="ssh",useKey=ssh&&!!auth.value;
    rdp.hidden=full.hidden=prompt.hidden=ssh;
    terminal.hidden=!ssh;keyInfo.hidden=!ssh||(!hasExternal&&app.state.keys.length>0);
    pw.hidden=useKey;clear.hidden=useKey||!s.hasPassword;reminder.hidden=!s.hasPassword;
  }
  protocol.onchange=()=>{if(["3389","22"].includes(port.value))port.value=protocol.value==="rdp"?3389:22;sync();};
  net.general.append(pair(label("协议",protocol),label("分组",group)),label("名称",name),
    pair(label("主机",host),label("端口",port),true),label("用户名",user),terminal,keyInfo,
    pw,clear,reminder,rdp,full,prompt,net.summary,net.exec,net.warning,label("备注",notes));
  auth.onchange=sync;sync();net.go(tab);
  await modal(s.id?"编辑连接":"新建连接",[net.tabBar,...net.pages],"保存",()=>{
    const ssh=protocol.value==="ssh",key=ssh&&auth.value;
    if(!ssh&&rdp.custom()&&(!width.value||!height.value))throw new Error(uiText("请输入自定义分辨率的宽度和高度。"));
    return mutate("server.save",{...net.data(),encoding:ssh?encoding.value:undefined,id:s.id,name:name.value.trim()||host.value.trim(),protocol:protocol.value,groupId:group.value||null,
      host:host.value.trim(),port:Number(port.value),username:user.value,authentication:key?"privateKey":"password",
      managedKeyId:key&&key!=="external"?key:null,password:key?"":password.value,clearPassword:!key&&clear.firstChild.checked,
      notes:notes.value,rdpDisplay:ssh?null:{width:width.value?Number(width.value):null,height:height.value?Number(height.value):null,fullScreen:full.firstChild.checked}});
  },{wide:true});
}
function serverMenu(e,s){
  const items=[[s.protocol==="rdp"?"rdp":"terminal","打开连接",()=>connect(s)]];
  if(s.protocol==="rdp"&&!s.requiresProxy&&(!s.route||s.route==="direct"))
    items.push(["key",s.hasPassword?tr("FreeRDP · 用工作区密码连接…","FreeRDP · Use saved password…","FreeRDP · 用工作區密碼連線…"):
      tr("用 FreeRDP 连接…","Connect with FreeRDP…","用 FreeRDP 連線…"),()=>openFreeDesktop(verifiedServer(s))]);
  items.push(["edit","编辑连接",()=>serverEditor(s)],null,["network","代理服务器",()=>serverEditor(s,app.group,1)]);
  if(s.protocol==="ssh"&&s.authentication==="privateKey")items.push(["key",uiText("选择私钥…"),()=>chooseConnectionKey(s)]);
  items.push(["folder","移动到分组…",()=>chooseGroup([s])],["file","复制主机地址",()=>api("app.copy",{text:s.host})]);
  if(s.protocol==="ssh")items.push(["external","隧道",()=>serverEditor(s,app.group,2)]);
  items.push(["network","设置 VLESS",()=>assignNodes([s])],null,...clipboardItems([s],s.groupId),null,["trash","删除连接",()=>removeServer(s)]);
  menu(e,items);
}
function serverIcon(s){return s.protocol==="ssh"?icon("terminal","ssh"):icon("rdp","rdp");}
function matches(s,path){
  if(app.protocolFilter&&s.protocol!==app.protocolFilter)return false;
  return !app.filter||[s.name,s.host,endpoint(s),s.username,path].some(v=>v?.toLowerCase().includes(app.filter));
}
function renderTree(){
  const tree=$("tree"),s=app.state,groupName=names(),shown=new Set();
  resetTreeMarks();
  const filtered=!!(app.filter||app.protocolFilter);
  let count=0;
  const content=document.createDocumentFragment();
  const folderMap=new Map(),servers=new Map(),counts=new Map(),groups=new Map(s.groups.map(g=>[g.id,g]));
  function add(map,id,item){if(!map.has(id))map.set(id,[]);map.get(id).push(item);}
  for(const g of s.groups)add(folderMap,g.parentId,g);
  for(const server of s.servers){
    if(!matches(server,groupName(server.groupId)))continue;
    count++;
    add(servers,server.groupId,server);
    let id=server.groupId;const visited=new Set();
    while(groups.has(id)&&!visited.has(id)){
      visited.add(id);counts.set(id,(counts.get(id)||0)+1);id=groups.get(id).parentId;
    }
  }
  function append(button,depth){button.style.paddingLeft=8+Math.min(depth,9)*14+"px";content.append(button);}
  function walk(id,level){
    for(const g of folderMap.get(id)||[]){
      if(shown.has(g.id)||level>100)continue;
      if(!counts.has(g.id)&&(app.protocolFilter||app.filter&&!groupName(g.id).toLowerCase().includes(app.filter)))continue;
      shown.add(g.id);
      const closed=app.collapsed.has(g.id)&&(!filtered||directory.filterFolded);
      const item=btn("",e=>{
        if(selectTreeItem(item,e))return;
        if(filtered&&!directory.filterFolded){app.collapsed.clear();directory.filterFolded=true;}
        if(closed)app.collapsed.delete(g.id);else app.collapsed.add(g.id);
        app.group=g.id;activate(null);
        const focus=treeItems().find(n=>n.record===g);
        if(focus){directory.anchor=focus;focus.focus({preventScroll:true});}
      },"item"+(!app.active&&app.group===g.id?" selected":""));
      item.setAttribute("aria-expanded",String(!closed));
      item.append(icon(closed?"right":"down","chevron"),icon("folder","folder"),el("span","",g.name),el("span","count",counts.get(g.id)||0));
      wireTreeItem(item,g,true,level);
      item.oncontextmenu=e=>treeMenu(e,item,()=>menu(e,[["plus","新建连接",()=>serverEditor({},g.id)],["folderPlus","新建子分组",()=>groupEditor({},g.id)],
        ["terminal","打开分组内连接",()=>openSelection(groupRows(g.id))],["edit","编辑分组",()=>groupEditor(g)],["network","为此分组设置 VLESS",()=>assignNodes(groupRows(g.id))],null,...clipboardItems([g],g.id),null,["trash","删除分组",()=>removeGroup(g)]]));
      folderDrop(item,g.id);
      append(item,level);if(!closed)walk(g.id,level+1);
    }
    for(const server of servers.get(id)||[]){
      const selected=app.tabs.get(app.active)?.server.id===server.id;
      const item=btn("",e=>selectTreeItem(item,e)||connect(server),"item"+(selected?" selected":""));
      wireTreeItem(item,server,false,level);
      item.append(serverIcon(server),el("span","truncate",server.name));
      item.title=server.name+"\n"+server.username+"@"+endpoint(server)+"\n"+connectionSummary(server);
      serverDrag(item,server);item.oncontextmenu=e=>treeMenu(e,item,()=>serverMenu(e,server));append(item,level+1);
    }
  }
  const all=btn("全部连接",()=>{app.group=null;activate(null);tree.firstElementChild?.focus({preventScroll:true});},"item"+(!app.active&&!app.group?" selected":""),"grid");
  all.oncontextmenu=folderMenu;all.onkeydown=guard(e=>treeKey(e,all));
  folderDrop(all,null);all.append(el("span","count",count));append(all,0);walk(null,0);
  tree.replaceChildren(content);
  tree.oncontextmenu=e=>{if(e.target===tree)folderMenu(e);};
}
function groupRows(groupId,path=names()){
  const included=new Set([groupId]);
  if(groupId)for(let n=0;n<=app.state.groups.length;n++){
    const size=included.size;
    for(const g of app.state.groups)if(included.has(g.parentId))included.add(g.id);
    if(size===included.size)break;
  }
  // Group actions and the table must use the same visible set.
  return app.state.servers.filter(s=>(!groupId||included.has(s.groupId))&&matches(s,path(s.groupId)));
}
function homeRows(){
  const path=names();
  return orderServers(groupRows(app.group,path),path);
}
const marked=new Set();
let anchor=null;
function updateSelection(){
  for(const row of $("rows").children)row.classList.toggle("selected",marked.has(row.dataset.id));
  $("batchRoute").replaceChildren(icon("network"),"批量代理"+(marked.size?" ("+marked.size+")":""));
}
function resetSelection(){
  anchor=null;marked.clear();updateSelection();
}
function selectedServers(){return homeRows().filter(s=>marked.has(s.id));}
function markRow(s,list,e){
  const toggle=e.ctrlKey||e.metaKey;
  if(!toggle)marked.clear();
  if(e.shiftKey&&anchor!==null){
    const i=list.indexOf(s),j=list.indexOf(anchor);
    for(const row of list.slice(Math.min(i,j),Math.max(i,j)+1))marked.add(row.id);
  }else{
    if(toggle&&marked.has(s.id))marked.delete(s.id);else marked.add(s.id);
    anchor=s;
  }
  updateSelection();
}
function renderHome(){
  resetSelection();
  const list=homeRows(),group=names(),body=$("rows"),empty=$("empty");
  $("heading").textContent=group(app.group)||uiText("全部连接");
  const count=list.filter(s=>s.protocol==="ssh").length;
  $("totals").textContent=list.length+" 条连接　·　SSH "+count+"　·　RDP "+(list.length-count);
  body.replaceChildren();empty.hidden=!!list.length;
  if(!list.length){
    const filter=!!(app.filter||app.protocolFilter);
    empty.replaceChildren(icon(filter?"search":"terminal"),el("h2","",filter?"没有匹配的连接":"还没有连接"),
      paragraph(filter?tr("可按主机、主机:端口、用户名或分组搜索，也可以切换连接类型。","Try host, host:port, username or group, or change the connection type.","可按主機、主機:連接埠、使用者名稱或群組搜尋，也可以切換連線類型。"):"可以新建 SSH 或 RDP 连接，也可以导入已有的 ApexShell 工作区。"));
    if(filter)empty.append(btn(tr("清除筛选","Clear filters","清除篩選"),()=>{resetConnectionFilters();renderTree();renderHome();}));
  }
  for(const s of list){
    const row=el("tr"),open=btn("连接",()=>connect(s),"plain"),edit=hint(btn("",()=>serverEditor(s),"icon","edit"),"编辑连接");
    const cell=(text,glyph)=>hint(el("td","",glyph,text),String(text));
    row.append(cell(s.name,serverIcon(s)),cell(s.host),cell(s.port),cell(s.username),cell(connectionSummary(s)),cell(group(s.groupId)||uiText("未分组")),cell(s.notes||s.importNote||""),el("td","",open,edit));
    if(needsKey(s)){
      const fix=hint(btn("",()=>chooseConnectionKey(s),"icon keyNeeded","key"),uiText("为此连接选择私钥"));
      fix.setAttribute("aria-label",fix.title);row.lastElementChild.replaceChildren(fix,edit);
    }
    row.tabIndex=0;row.dataset.id=s.id;serverDrag(row,s);
    row.ondblclick=guard(e=>{if(!e.shiftKey&&!e.ctrlKey&&!e.metaKey&&!e.target.closest("button"))return connect(s);});
    row.onkeydown=guard(e=>{
      if(e.target!==row||rowNavigation(e,row,s,list))return;
      const selected=marked.size?selectedServers():[s];
      if(e.key==="Enter"){e.preventDefault();return selected.length>1?openSelection(selected):connect(selected[0]);}
      if(e.key==="Delete")return removeServer(selected);
      if(e.key==="F2"&&selected.length===1)return serverEditor(selected[0]);
      if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==="a"){e.preventDefault();for(const item of list)marked.add(item.id);updateSelection();}
    });
    row.onclick=e=>{if(!e.target.closest("button")){row.focus({preventScroll:true});markRow(s,list,e);}};
    row.oncontextmenu=e=>{
      if(!marked.has(s.id))markRow(s,list,{});
      if(marked.size===1)return serverMenu(e,s);
      const selected=selectedServers();
      menu(e,[["external","打开选中的 "+selected.length+" 条连接",()=>openSelection(selected)],
        ["network","为选中的 "+selected.length+" 条连接设置 VLESS",()=>assignNodes(selected)],null,
        ...clipboardItems(selected,app.group,false),["folder","移动到分组…",()=>chooseGroup(selected)],null,["trash","删除选中的 "+selected.length+" 条连接",()=>removeServer(selected)]]);
    };
    body.append(row);
  }
}
