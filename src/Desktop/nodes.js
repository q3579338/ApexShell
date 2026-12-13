"use strict";
async function nodeManager(){
  let selected=app.state.nodes[0]?.id;
  for(;;){
    const list=el("div","nodes"),info=el("div","nodeInfo");
    let finish;
    const add=btn("新增节点",()=>finish("add"),"","plus"),edit=btn("编辑",()=>finish("edit"),"","edit");
    const del=btn("删除",()=>finish("delete"),"","trash"),apply=btn("应用到连接",()=>finish("apply"),"","network");
    const latency=el("span","hint"),probe=btn(uiText("测试延迟"),async()=>{
      const id=selected;
      probe.disabled=true;latency.textContent=uiText("正在测试…");
      try{
        const ms=await api("app.measureNode",{id});
        if(id===selected)latency.textContent="TCP "+ms+" ms";
      }catch(e){if(id===selected)latency.textContent=e.message;}
      finally{if(id===selected)probe.disabled=false;}
    },"plain","network");
    probe.title=uiText("仅统计到节点的 TCP 连接时间");
    const update=id=>{
      selected=id;
      const node=getNode(id);
      for(const row of list.querySelectorAll("button"))row.classList.toggle("selected",row.dataset.id===id);
      latency.textContent="";probe.disabled=edit.disabled=apply.disabled=!node;del.disabled=!node||!!node.usage;
      del.title=node?.usage?"请先解除关联，包括回收站中的连接":"删除未使用的节点";
      info.replaceChildren();
      if(!node)return;
      const related=app.state.servers.filter(s=>s.network?.nodeId===node.id);
      const names=related.map(s=>s.name).join("、");
      info.append(el("b","",node.usage+" 条连接使用"),paragraph((names||"暂无使用中的连接")+
        (node.usage>related.length?"　回收站 "+(node.usage-related.length)+" 条":"")));
      if(node.notes)info.append(paragraph(node.notes));
      info.append(el("div","bar",probe,latency));
    };
    for(const n of app.state.nodes){
      const row=btn("",()=>update(n.id),"item");
      row.dataset.id=n.id;
      row.append(icon("network"),el("span","truncate",n.name),el("span","truncate",endpoint(n)),el("span","count",n.usage+" 条"));
      row.title=n.name+"\n"+endpoint(n);row.ondblclick=()=>{update(n.id);finish("edit");};
      list.append(row);
    }
    if(!list.childElementCount)list.append(paragraph("还没有 VLESS 节点。点「新增节点」粘贴链接或手动填写。"));
    update(getNode(selected)?.id||app.state.nodes[0]?.id);
    const choice=await modal("VLESS 节点管理",[el("div","bar",add,edit,del,el("span","fill"),apply),list,info],
      "关闭",()=>null,{only:true,wide:true,ready:done=>finish=done});
    if(!choice)return;
    const node=getNode(selected);
    if(choice==="apply"){await assignNodes([],selected);continue;}
    if(choice==="delete"){
      if(!node)continue;
      const expectedRevision=app.state.revision;
      if(await ask("删除节点","确定删除「"+node.name+"」？","删除",true))await mutate("node.delete",{id:selected,expectedRevision});
    }else{
      const slot=choice==="add"?app.state.nodes.length:app.state.nodes.indexOf(node);
      if(await editNode(choice==="add"?null:node))selected=app.state.nodes[slot]?.id;
    }
  }
}

async function editNode(node){
  const expectedRevision=app.state.revision,used=node?.usage||0;
  const trash=used?used-app.state.servers.filter(s=>s.network?.nodeId===node.id).length:0;
  const name=field(node?.name,"默认使用节点地址"),notes=field(node?.notes);
  const link=secret("vless://…"),host=field(),port=numberField(443),uid=secret("UUID 或用户标识");
  const channels=[["tcp","TCP / RAW"],["ws","WebSocket"],["grpc","gRPC"],["xhttp","XHTTP"],["httpupgrade","HTTPUpgrade"]];
  const options={
    type:select(channels),security:select([["tls","TLS"],["none","无"],["reality","REALITY"]]),
    flow:select([["","无"],["xtls-rprx-vision","xtls-rprx-vision"],["xtls-rprx-vision-udp443","xtls-rprx-vision-udp443"]]),
    encryption:secret("none"),path:field("","/"),host:field(),mode:field(),serviceName:field(),authority:field(),
    sni:field("","默认使用节点地址"),fp:field(),alpn:field(),pbk:field(),sid:secret(),spx:secret(),pqv:secret()
  };
  const row=(key,title)=>label(title,options[key]);
  const flow=row("flow","流控"),http=pair(row("path","路径"),row("host","Host")),mode=row("mode","模式"),
    grpc=pair(row("serviceName","服务名称"),row("authority","Authority")),
    tls=pair(row("sni","SNI"),row("fp","指纹")),alpn=row("alpn","ALPN"),
    reality=el("div","formPage",row("pbk","公钥（pbk）"),pair(row("sid","Short ID"),row("spx","SpiderX")),row("pqv","ML-DSA-65 验证参数"));
  const config=el("div","formPage",pair(label("节点地址",host),label("端口",port),true),
    pair(label("用户标识",uid),row("encryption","加密方式")),pair(row("type","传输方式"),row("security","安全设置")),
    flow,http,mode,grpc,tls,alpn,reality);
  const problem=paragraph(""),help=paragraph(node?"留空的用户标识和已保存的敏感参数会保留。修改节点后，关联连接下次连接时生效。":"粘贴分享链接即可保存。也可以手动填写下方配置。");
  problem.className="inlineError";
  function refresh(){
    const net=options.type.value,sec=options.security.value;
    flow.hidden=net!=="tcp";http.hidden=!["ws","xhttp","httpupgrade"].includes(net);
    mode.hidden=net!=="xhttp"&&net!=="grpc";grpc.hidden=net!=="grpc";
    options.mode.placeholder=net==="grpc"?"gun / multi":"auto";
    tls.hidden=sec==="none";alpn.hidden=sec!=="tls";reality.hidden=sec!=="reality";
  }
  const confirm=check(tr("确认更改关联连接的线路","Apply the route change to linked connections","確認變更關聯連線的線路"));
  confirm.firstChild.id="confirmNodeChange";
  const impact=el("div","formPage nodeChange",paragraph(tr(
    "此更改会影响 "+used+" 条连接，其中 "+trash+" 条在回收站。下次连接时生效。",
    "This change affects "+used+" connections, including "+trash+" in Trash. It takes effect on the next connection.",
    "此變更會影響 "+used+" 條連線，其中 "+trash+" 條在資源回收筒。下次連線時生效。"),"importNotice"),confirm);
  let edited=false,parsed="";
  function updateImpact(){
    confirm.firstChild.checked=false;
    impact.hidden=!used||!edited&&!link.value.trim();
  }
  function populate(data,fromLink=false){
    host.value=data.host;port.value=data.port;
    uid.value="";uid.placeholder=fromLink?"••••••••　来自链接":"••••••••　已保存";
    for(const [key,input] of Object.entries(options)){
      let value=data.options[key]||"";
      if(key==="type")value=!value||value==="raw"?"tcp":value.toLowerCase();
      if(key==="security")value=value.toLowerCase()||"none";
      input.value=value;
      if(input.type==="password")input.placeholder=data.configured.includes(key)?uid.placeholder:key==="encryption"?"none":"";
    }
    if(fromLink)help.textContent=tr("留空的用户标识和敏感参数将沿用新链接中的值。","Blank user ID and secret fields use the values from the new link.","留空的使用者識別碼和敏感參數將沿用新連結中的值。");
    edited=false;config.hidden=false;problem.textContent="";refresh();updateImpact();
  }
  if(node){
    try{populate(await api("node.details",{id:node.id,expectedRevision}));}
    catch(e){
      if(app.state.revision!==expectedRevision)throw e;
      config.hidden=true;
      help.textContent=endpoint(node)+"\n"+tr("无法读取原配置。可只修改名称和备注，原线路会保留。如需替换线路，请粘贴新链接。",
        "The saved settings cannot be read. Editing the name and notes preserves the original route. Paste a new link to replace it.",
        "無法讀取原設定。可只修改名稱和備註，原線路會保留。如需替換線路，請貼上新連結。");
    }
  }
  config.oninput=()=>{edited=true;updateImpact();};
  config.onchange=()=>{edited=true;refresh();updateImpact();};
  options.type.onchange=()=>options.mode.value="";
  const parse=btn("解析填入",async()=>{
    const value=link.value.trim();
    parse.disabled=true;
    try{
      const data=await api("node.parse",{link:value});
      if(link.value.trim()===value){populate(data,true);parsed=value;}
    }catch(e){problem.textContent=e.message;}
    finally{parse.disabled=false;}
  });
  link.setAttribute("aria-label","VLESS 分享链接");link.maxLength=16384;
  link.oninput=()=>{problem.textContent="";updateImpact();};
  refresh();updateImpact();
  const result=await modal(node?"编辑 VLESS 节点":"新增 VLESS 节点",[
    pair(label("节点名称",name),label("备注",notes)),el("div","bar",link,parse),problem,help,config,impact
  ],"保存",async()=>{
    const value=link.value.trim();
    if(parsed&&parsed!==value)throw new Error("链接已更改，请重新解析填入。");
    if(value&&!parsed&&edited)throw new Error("已同时填写链接和手动配置。请先解析链接或清空链接。");
    if(impact.hidden&&used&&(edited||value))updateImpact();
    let details;
    if(edited||(!node&&!value)){
      const fields={};
      for(const [key,control] of Object.entries(options))if(!control.closest("[hidden]"))fields[key]=control.value;
      details={host:host.value,port:Number(port.value),userId:uid.value,options:fields};
    }
    const confirmedUsage=confirm.firstChild.checked?used:undefined;
    try{
      return await mutate("node.save",{id:node?.id,name:name.value,notes:notes.value,link:value,details,expectedRevision,confirmedUsage});
    }catch(e){
      if(!impact.hidden&&!confirmedUsage&&e.message.includes("请先确认")){
        impact.scrollIntoView({block:"nearest"});
        throw new Error(tr("请先核对影响范围并勾选确认。","Review the affected connections and check the box to confirm.","請先核對影響範圍並勾選確認。"));
      }
      throw e;
    }
  },{wide:true});
  link.value=uid.value=parsed="";
  for(const input of Object.values(options))if(input.type==="password")input.value="";
  return result;
}

async function assignNodes(initial=[],preferred){
  if(!app.state.servers.length){notify("请先新建或导入连接。");return;}
  if(!app.state.nodes.length){
    if(!await editNode(null))return;
    preferred=app.state.nodes.at(-1).id;
  }
  const picked=new Set(initial.map(s=>s.id));
  const opts=app.state.nodes.map(n=>[n.id,n.name+"　"+endpoint(n)]);
  const node=select([...opts,["direct","取消 VLESS，改回直连"]],preferred||initial[0]?.network?.nodeId||opts[0][0]);
  const filter=field("","按名称、地址或分组筛选"),heading=el("b","fill"),list=el("div","targets assignment");
  const path=names(),records=app.state.servers.map(s=>{
    const label=check("",picked.has(s.id)),folder=path(s.groupId);
    label.append(serverIcon(s),el("span","truncate",s.name),el("span","truncate",endpoint(s)),el("span","truncate",routeText(s)));
    label.title=(folder?folder+" / ":"")+s.name+"　"+s.username+"@"+endpoint(s)+"　"+routeText(s);
    list.append(label);return {s,label};
  });
  function update(){
    const query=filter.value.trim().toLowerCase();
    let count=0;
    for(const {label} of records){
      label.hidden=!label.title.toLowerCase().includes(query);
      if(!label.hidden&&label.firstChild.checked)count++;
    }
    heading.textContent="当前列表已选 "+count+" 条";
  }
  const selectVisible=checked=>{for(const {label} of records)if(!label.hidden)label.firstChild.checked=checked;update();};
  filter.oninput=list.onchange=update;update();
  const result=await modal("批量设置 VLESS",[label("代理节点",node),filter,el("div","bar",heading,
    btn("全选",()=>selectVisible(true),"plain"),btn("清空",()=>selectVisible(false),"plain")),list,
    paragraph("只应用到当前列表中勾选的连接。SSH 和远程桌面可混选，已有会话保持当前线路。")],"核对连接",()=>{
      const rows=records.filter(r=>!r.label.hidden&&r.label.firstChild.checked).map(r=>r.s);
      if(!rows.length)throw new Error("请勾选连接。");
      if(node.value==="direct"&&rows.some(s=>s.route!=="vless"||s.requiresProxy))throw new Error("改回直连时请只选择已使用 VLESS 的连接。");
      const ids=new Set(rows.map(s=>s.id));
      const dependent=app.state.servers.find(s=>s.route==="jump"&&ids.has(s.network.jumpId)&&!ids.has(s.id));
      if(node.value!=="direct"&&dependent)throw new Error("「"+dependent.name+"」仍在使用跳板机「"+getServer(dependent.network.jumpId).name+"」。请取消勾选该跳板机或先修改关联连接。");
      return {id:node.value,rows};
    },{wide:true});
  if(!result)return;
  const {id,rows}=result;
  const clear=id==="direct",rdp=rows.some(s=>s.protocol==="rdp");
  const target=clear?"直连":"VLESS · "+getNode(id).name;
  const confirmed=await modal("更改 "+rows.length+" 条连接的代理",[el("b","",target),
    paragraph(rows.map(s=>s.name+"　"+endpoint(s)+"　"+routeText(s)).join("\n"),""),
    paragraph("将替换以上连接原有的网络路径，端口转发规则保持不变。"+(rdp&&!clear?"远程桌面需在外部客户端中手动输入密码。":""))
  ],clear?"改回直连":"应用节点",()=>true,{wide:true,safe:true,danger:clear});
  if(!confirmed)return;
  await mutate(clear?"node.clear":"node.apply",{id,serverIds:rows.map(s=>verifiedServer(s).id)});
  resetSelection();
  notify("已更新 "+rows.length+" 条连接，下次连接时生效。");
}
