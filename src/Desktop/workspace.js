"use strict";
function setState(next) {
  const changed=next.id!==app.state?.id || next.unlocked!==app.state?.unlocked;
  if(changed){
    app.collapsed.clear();app.filter=$("search").value="";app.group=app.commandGroup=null;
    $("shortcuts").replaceChildren();$("commandGroups").replaceChildren();
    $("tree").replaceChildren();$("rows").replaceChildren();$("entries").replaceChildren();
    $("space").replaceChildren();$("heading").textContent="全部连接";status("");
  }
  app.state=next;
  $("start").hidden=next.unlocked;$("shell").hidden=!next.unlocked;
  if(!next.unlocked){renderWelcome();return;}
  $("space").replaceChildren(Object.assign(el("img"),{src:"icon.png",alt:""}),el("span","truncate",next.name),icon("down","chevron"));
  $("space").title=next.name+" · 切换工作区";
  renderTree();renderHome();renderTabs();renderCommands();
  if(changed) {
    activate(null);
    if(next.commandError)notify("快捷命令库无法读取，已暂停命令编辑和备份导出。");
  }
}
async function mutate(method,args){
  const result=await api(method,args);
  setState(result);
  return result;
}
function requireIdle(){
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
    await api("workspace.export",{fileToken:file.token,password:pwd.value});
    return file;
  });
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
  if(await ask("删除分组","确定删除空分组「"+group.name+"」？","删除",true)){
    if(app.group===group.id)app.group=null;
    await mutate("group.delete",{id:group.id});
  }
}
async function removeServer(server){
  if(await ask("删除连接","确定删除「"+server.name+"」？已打开的会话会保持连接。","删除",true))
    await mutate("server.delete",{id:server.id});
}
async function serverEditor(s={},groupId=app.group){
  const protocol=select([["ssh","SSH"],["rdp","Windows · RDP"]],s.protocol||"ssh");
  const group=groupSelect(s.id?s.groupId:groupId),name=field(s.name,"默认使用主机地址"),host=field(s.host,"IP 地址或域名");
  const port=field(s.port||22,"","number"),user=field(s.username),password=secret(s.hasPassword?"••••••••   已保存，留空保留":"留空则连接时询问");
  const hasExternal=s.authentication==="privateKey"&&!s.managedKeyId;
  const auth=select([["","密码"],...app.state.keys.map(k=>[k.id,"私钥 · "+k.name]),
    ...(hasExternal?[["external","外部私钥 · 需重新导入"]]:[])],hasExternal?"external":s.managedKeyId||"");
  const clear=check("清除已保存的密码"),notes=el("textarea");notes.value=s.notes||"";
  const width=field(s.rdpDisplay?.width,"默认","number"),height=field(s.rdpDisplay?.height,"默认","number");
  const full=check("全屏",s.rdpDisplay?.fullScreen);
  const rdp=pair(label("宽度",width),label("高度",height)),credentials=label("认证方式",auth);
  const pw=label("登录密码",password);
  const prompt=paragraph("外部远程桌面客户端会自行询问密码。保存的 RDP 凭据可以随工作区迁移。");
  const reminder=paragraph("更改主机、端口、用户名或认证方式后，不会沿用旧密码。");
  const keyInfo=paragraph("需要新私钥时，请先从左下角的钥匙按钮导入。");
  function sync(){
    const ssh=protocol.value==="ssh",useKey=ssh&&!!auth.value;
    rdp.hidden=full.hidden=prompt.hidden=ssh;
    credentials.hidden=!ssh;keyInfo.hidden=!ssh||(!hasExternal&&app.state.keys.length>0);
    pw.hidden=useKey;clear.hidden=useKey||!s.hasPassword;reminder.hidden=!s.hasPassword;
  }
  protocol.onchange=()=>{if(["3389","22"].includes(port.value))port.value=protocol.value==="rdp"?3389:22;sync();};
  auth.onchange=sync;sync();
  await modal(s.id?"编辑连接":"新建连接",[
    pair(label("协议",protocol),label("分组",group)),label("名称",name),
    pair(label("主机",host),label("端口",port),true),label("用户名",user),credentials,keyInfo,pw,clear,reminder,rdp,full,prompt,
    s.requiresProxy||s.route&&s.route!=="direct"?paragraph("此连接的网络路径会原样保留。本版不支持该路径，不会改为直连。"):null,label("备注",notes)
  ],"保存",()=>{
    const ssh=protocol.value==="ssh",key=ssh&&auth.value;
    return mutate("server.save",{id:s.id,name:name.value.trim()||host.value.trim(),protocol:protocol.value,groupId:group.value||null,
      host:host.value.trim(),port:Number(port.value),username:user.value,authentication:key?"privateKey":"password",
      managedKeyId:key&&key!=="external"?key:null,password:key?"":password.value,clearPassword:!key&&clear.firstChild.checked,
      notes:notes.value,rdpDisplay:ssh?null:{width:width.value?Number(width.value):null,height:height.value?Number(height.value):null,fullScreen:full.firstChild.checked}});
  });
}
function serverMenu(e,s){
  menu(e,[[s.protocol==="rdp"?"rdp":"terminal","打开连接",()=>connect(s)],["edit","编辑连接",()=>serverEditor(s)],null,["trash","删除连接",()=>removeServer(s)]]);
}
function serverIcon(s){return s.protocol==="ssh"?icon("terminal","ssh"):icon("rdp","rdp");}
function matches(s,path){return !app.filter||[s.name,s.host,s.username,path].some(v=>v?.toLowerCase().includes(app.filter));}
function renderTree(){
  const tree=$("tree"),s=app.state,groupName=names(),shown=new Set();
  const content=document.createDocumentFragment();
  const folderMap=new Map(),servers=new Map(),counts=new Map(),groups=new Map(s.groups.map(g=>[g.id,g]));
  function add(map,id,item){if(!map.has(id))map.set(id,[]);map.get(id).push(item);}
  for(const g of s.groups)add(folderMap,g.parentId,g);
  for(const server of s.servers){
    if(!matches(server,groupName(server.groupId)))continue;
    add(servers,server.groupId,server);
    let id=server.groupId;const visited=new Set();
    while(groups.has(id)&&!visited.has(id)){
      visited.add(id);counts.set(id,(counts.get(id)||0)+1);id=groups.get(id).parentId;
    }
  }
  function append(button,depth){button.style.paddingLeft=8+Math.min(depth,9)*14+"px";content.append(button);}
  function walk(id,level){
    for(const g of folderMap.get(id)||[]){
      if(shown.has(g.id)||level>100||app.filter&&!counts.has(g.id)&&!groupName(g.id).toLowerCase().includes(app.filter))continue;
      shown.add(g.id);
      const closed=!app.filter&&app.collapsed.has(g.id);
      const item=btn("",()=>{
        if(closed)app.collapsed.delete(g.id);else app.collapsed.add(g.id);
        app.group=g.id;activate(null);
      },"item"+(!app.active&&app.group===g.id?" selected":""));
      item.setAttribute("aria-expanded",String(!closed));
      item.append(icon(closed?"right":"down","chevron"),icon("folder","folder"),el("span","",g.name),el("span","count",counts.get(g.id)||0));
      item.oncontextmenu=e=>menu(e,[["plus","新建连接",()=>serverEditor({},g.id)],["folderPlus","新建子分组",()=>groupEditor({},g.id)],
        ["edit","编辑分组",()=>groupEditor(g)],null,["trash","删除空分组",()=>removeGroup(g)]]);
      append(item,level);if(!closed)walk(g.id,level+1);
    }
    for(const server of servers.get(id)||[]){
      const selected=app.tabs.get(app.active)?.server.id===server.id;
      const item=btn("",()=>connect(server),"item"+(selected?" selected":""));
      item.append(serverIcon(server),el("span","truncate",server.name));
      item.title=server.name+"\n"+server.username+"@"+server.host+":"+server.port;
      item.oncontextmenu=e=>serverMenu(e,server);append(item,level+1);
    }
  }
  const all=btn("全部连接",()=>{app.group=null;activate(null);},"item"+(!app.active&&!app.group?" selected":""),"grid");
  all.append(el("span","count",s.servers.length));append(all,0);walk(null,0);
  tree.replaceChildren(content);
}
function homeRows(){
  const path=names(),included=new Set([app.group]);
  if(app.group)for(let n=0;n<=app.state.groups.length;n++){
    const size=included.size;
    for(const g of app.state.groups)if(included.has(g.parentId))included.add(g.id);
    if(size===included.size)break;
  }
  return app.state.servers.filter(s=>(!app.group||included.has(s.groupId))&&matches(s,path(s.groupId)));
}
function renderHome(){
  const list=homeRows(),group=names(),body=$("rows"),empty=$("empty");
  $("heading").textContent=group(app.group)||"全部连接";
  const count=list.filter(s=>s.protocol==="ssh").length;
  $("totals").textContent=list.length+" 条连接　·　SSH "+count+"　·　RDP "+(list.length-count);
  body.replaceChildren();empty.hidden=!!list.length;
  if(!list.length){
    const filter=!!app.filter;
    empty.replaceChildren(icon(filter?"search":"terminal"),el("h2","",filter?"没有匹配的连接":"还没有连接"),
      paragraph(filter?"试试主机名、地址或用户名。":"可以新建 SSH 或 RDP 连接，也可以导入已有的 ApexShell 工作区。"));
  }
  for(const s of list){
    const row=el("tr"),open=btn("连接",()=>connect(s),"plain"),edit=hint(btn("",()=>serverEditor(s),"icon","edit"),"编辑连接");
    const cell=(text,glyph)=>hint(el("td","",glyph,text),String(text));
    row.append(cell(s.name,serverIcon(s)),cell(s.host),cell(s.port),cell(s.username),cell(group(s.groupId)||"未分组"),el("td","",open,edit));
    row.tabIndex=0;
    row.ondblclick=guard(e=>{if(!e.target.closest("button"))return connect(s);});
    row.onkeydown=guard(e=>{if(e.key==="Enter"&&e.target===row)return connect(s);});
    row.onclick=()=>{body.querySelector(".selected")?.classList.remove("selected");row.classList.add("selected");};
    row.oncontextmenu=e=>serverMenu(e,s);
    body.append(row);
  }
}
