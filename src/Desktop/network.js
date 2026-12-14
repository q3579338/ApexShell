"use strict";
const routes={direct:"直连",vless:"VLESS",socks5:"SOCKS5",http:"HTTP",socks4:"SOCKS4",jump:"SSH 跳板机",tcprelay:"TCP 中继"};
const getNode=id=>app.state.nodes.find(n=>n.id===id);
const getServer=id=>app.state.servers.find(s=>s.id===id);
const endpoint=s=>(s.host.includes(":")?"["+s.host+"]":s.host)+":"+s.port;
function routeText(s){
  if(s.requiresProxy)return "待配置代理";
  const r=s.network;
  if(s.route==="vless")return "VLESS · "+(getNode(r.nodeId)?.name||endpoint(r));
  if(s.route==="jump")return uiText("跳板")+" · "+(getServer(r.jumpId)?.name||"未找到");
  return uiText(routes[s.route]||"连接方式待确认");
}
function connectionSummary(s){
  const suffix=s.forwards?.length;
  return routeText(s)+(suffix?" · "+(document.documentElement.lang==="en"?suffix+" forwards":suffix+(document.documentElement.lang==="zh-TW"?" 條轉發":" 条转发")):"");
}
function numberField(value=0){
  return Object.assign(field(value||"","","number"),{min:1,max:65535,step:1});
}
function networkEditor(s,protocol){
  const r=s.network||{},box=el("div","formPage"),tunnels=el("div","formPage");
  const mode=select([["","请选择连接方式"],...Object.entries(routes)],s.requiresProxy?"":s.route||"direct");
  mode.id="routeKind";
  const host=field(r.host),port=numberField(r.port||1080),user=field(r.user);
  const proxy=pair(label("代理地址",host),label("端口",port),true),username=label("代理用户名（可选）",user);
  const jumpChoices=app.state.servers.filter(v=>v.protocol==="ssh"&&v.id!==s.id&&v.route==="direct"&&!v.requiresProxy);
  const jump=select([["","请选择直连的 SSH 连接"],...jumpChoices.map(v=>[v.id,v.name+"　"+endpoint(v)])],r.jumpId||"");
  const via=label("跳板机",jump);
  const options=app.state.nodes.map(n=>[n.id,n.name+"　"+endpoint(n)]);
  const node=select([...options,["","粘贴新链接"]],r.nodeId||(s.route==="vless"?"":options[0]?.[0])||"");
  node.id="routeNode";
  const picker=label("VLESS 节点",node),link=secret("vless://…"),linkLabel=label("新节点分享链接",link);
  const hintText=paragraph(""),exec=check("启用服务器监控（Exec Channel）",s.enableExecChannel!==false);
  const summary=btn("",()=>go(1),"routeSummary","network");
  const warning=paragraph(""),rules=el("div","mappingList");
  const tabBar=el("div","editorTabs"),general=el("div","formPage");
  const pages=[general,box,tunnels];
  const tabs=["常规","代理服务器","隧道"].map((text,i)=>btn(text,()=>go(i),"plain"));
  tabBar.append(...tabs);
  box.append(label("连接方式",mode),proxy,username,via,picker,linkLabel,hintText);
  function go(i){
    pages.forEach((p,n)=>{p.hidden=i!==n;tabs[n].classList.toggle("active",i===n);tabs[n].setAttribute("aria-pressed",i===n);});
    $("fields").scrollTop=0;
  }
  function refresh(){
    const ssh=protocol.value==="ssh";
    for(const opt of mode.options)opt.disabled=!ssh&&!!opt.value&&!["direct","vless"].includes(opt.value);
    if(mode.selectedOptions[0]?.disabled)mode.value="";
    const kind=mode.value,relay=kind==="tcprelay",isProxy=["http","socks4","socks5"].includes(kind);
    if(!ssh&&!tunnels.hidden)go(0);
    exec.hidden=tabs[2].hidden=!ssh;
    proxy.hidden=!ssh||(!isProxy&&!relay);
    proxy.firstChild.firstChild.textContent=relay?"中继地址":"代理地址";
    username.hidden=!ssh||!isProxy;via.hidden=!ssh||kind!=="jump";
    picker.hidden=kind!=="vless";linkLabel.hidden=picker.hidden||!!node.value;
    const hints={
      direct:"直接连接目标服务器。",jump:"使用跳板机的登录设置。首次连接时分别确认跳板机和目标服务器的主机指纹。",
      tcprelay:"中继需已指向此 SSH 服务器。终端和 SFTP 共用中继，仍校验目标服务器的主机指纹。",
      socks4:"如代理要求用户标识，请填写代理用户名。",socks5:"如填写代理用户名，连接时会询问代理密码。",http:"如填写代理用户名，连接时会询问代理密码。",
      vless:(node.value?"其他连接可共用此节点。":"保存连接时会把新节点加入工作区。")+
        (ssh?"终端、SFTP 和隧道使用同一节点。":"请保持 ApexShell 运行，登录密码在远程桌面客户端里输入。")
    };
    hintText.textContent=hints[mode.value]||"请选择网络路径。原连接的代理设置不会自动改为直连。";
    const detail=mode.value==="vless"?" · "+(getNode(node.value)?.name||"新节点"):"";
    summary.replaceChildren(icon("network"),el("span","truncate",(routes[mode.value]||"选择连接方式")+detail+
      (ssh&&rules.children.length?" · 转发 "+rules.children.length:"")),el("span","fill"),icon("right"));
    warning.textContent=!ssh&&rules.children.length?"切换到远程桌面并保存后，将移除此连接的 SSH 隧道。":"";
    warning.hidden=!warning.textContent;
    tabs[2].textContent="隧道"+(rules.children.length?" ("+rules.children.length+")":"");
  }
  function add(rule={}){
    const dir=select([["local","本地 → 远程"],["remote","远程 → 本地"]],rule.remote?"remote":"local");
    const listen=numberField(rule.port),target=field(rule.destination||"127.0.0.1"),dest=numberField(rule.destinationPort);
    const wrap=el("div","mapping",label("转发方向",dir),label("监听端口",listen),label("目标主机",target),label("目标端口",dest));
    const remove=hint(btn("",()=>{wrap.remove();refresh();},"icon","trash"),"删除规则");
    remove.setAttribute("aria-label",remove.title);wrap.append(remove);
    wrap.read=()=>({remote:dir.value==="remote",port:Number(listen.value),destination:target.value.trim(),destinationPort:Number(dest.value)});
    rules.append(wrap);refresh();
    if(!rule.port)listen.focus();
  }
  tunnels.append(el("div","bar",el("b","fill","端口转发"),btn("添加规则",()=>add(),"","plus")),
    paragraph("随 SSH 会话启停。监听地址固定为 127.0.0.1，本地转发由服务器访问目标，远程转发由这台电脑访问目标。"),rules);
  go(0);
  for(const rule of s.forwards||[])add(rule);
  mode.onchange=()=>{if(!r.port&&!port.dataset.edited)port.value=mode.value==="http"?8080:1080;refresh();};
  port.oninput=()=>port.dataset.edited="1";node.onchange=refresh;
  function data(){
    const ssh=protocol.value==="ssh",kind=mode.value;
    if(!kind){go(1);throw new Error("请选择连接方式。");}
    const network={kind};
    if(kind==="vless"){
      if(node.value)network.nodeId=node.value;
      else if(link.value.trim())network.link=link.value.trim();
      else{go(1);throw new Error("请选择 VLESS 节点或粘贴新链接。");}
    }else if(kind==="jump"){
      if(!jump.value){go(1);throw new Error("请选择跳板机。");}
      network.jumpId=jump.value;
    }else if(kind!=="direct"){
      Object.assign(network,{host:host.value.trim(),port:Number(port.value),user:user.value.trim()});
      if(!network.host||!network.port){go(1);throw new Error("请填写网络地址和端口。");}
    }
    const forwards=ssh?[...rules.children].map(row=>row.read()):[];
    const used=new Set();
    for(const f of forwards){
      const pair=f.remote+":"+f.port;
      if(!f.port||!f.destination||!f.destinationPort||used.has(pair)){
        go(2);throw new Error("请补全转发规则，同一方向的监听端口不能重复。");
      }
      used.add(pair);
    }
    return {network,forwards,enableExecChannel:exec.firstChild.checked};
  }
  return {tabBar,pages,general,exec,summary,warning,go,refresh,data};
}

async function routeLogin(s,batch){
  const r=s.network||{};
  if(s.requiresProxy)throw new Error("请在编辑连接的「代理服务器」页选择连接方式。");
  if(s.route==="jump"){
    const jump=getServer(r.jumpId);
    if(!jump||jump.route!=="direct"||jump.requiresProxy||jump.protocol!=="ssh")throw new Error("请重新选择可直连的 SSH 跳板机。");
    if(!jump.hasPassword&&jump.authentication==="password"){
      const pwd=secret();
      const jumpSecret=await modal("跳板机登录",[paragraph(jump.name+"　"+jump.username+"@"+endpoint(jump),""),label("跳板机密码",pwd)],"继续",()=>pwd.value,batchPrompt(batch));
      if(jumpSecret===null)return null;
      return {jumpSecret};
    }
  }
  if(["http","socks5"].includes(s.route)&&r.user){
    const pwd=secret();
    const proxyPassword=await modal("代理认证",[paragraph(r.user+"@"+endpoint(r),""),label("代理密码",pwd),paragraph("仅用于这次连接。")],"继续",()=>pwd.value,batchPrompt(batch));
    if(proxyPassword===null)return null;
    return {proxyPassword};
  }
  return {};
}

let rdpTimer;
async function refreshDesktops(){
  const {items}=await api("rdp.list");
  $("rdpRoutes").hidden=!items.length;
  $("rdpRoutes").textContent="RDP 代理 "+items.length;
  clearInterval(rdpTimer);
  rdpTimer=items.length?setInterval(()=>refreshDesktops().catch(()=>clearInterval(rdpTimer)),8000):null;
  return items;
}
async function launchDesktop(s,batch){
  const via=s.route==="vless";
  const message=via?"本机将通过所选 VLESS 节点连接。在外部远程桌面客户端中手动输入密码，使用期间请保持 ApexShell 运行。":
    "将交给本机的 .rdp 客户端打开，请在客户端中验证身份。";
  const client=!via&&!s.requiresProxy&&s.username?await api("rdp.client"):null;
  const alternative=client?.available?(client.bundled?tr("内置 FreeRDP","Bundled FreeRDP","內建 FreeRDP"):"FreeRDP"):null;
  const mode=await modal("打开远程桌面",[paragraph(s.name+"　"+endpoint(s)+"\n"+routeText(s)+"\n"+message,"")],
    alternative?tr("默认客户端","Default client","預設用戶端"):"打开",choice=>choice,{...batchPrompt(batch),alternative});
  if(!mode||batch?.cancelled)return;
  if(mode==="alt")return openFreeDesktop(verifiedServer(s),batch,client);
  const result=await api("app.rdp",{serverId:verifiedServer(s).id,name:s.name,expectedVersion:s.version});
  rememberVisit(s);
  if(result.proxied){await refreshDesktops();notify("远程桌面代理已启动，可在右上角「RDP 代理」中停止。");}
}
async function desktopManager(){
  while(true){
    const items=await refreshDesktops();
    if(!items.length){notify("当前没有运行的远程桌面代理。");return;}
    let finish;
    const body=items.map(item=>el("div","bar relay",el("div","fill",el("b","",item.name),
      paragraph(endpoint(item)+"　"+(item.connected?"客户端已接入":"等待客户端"))),btn("停止",()=>finish(item))));
    const selected=await modal("远程桌面代理",[...body,paragraph("没有客户端连接的代理会在 3 分钟后自动停止。停止代理会中断使用它的远程桌面。")],"关闭",()=>null,{only:true,ready:done=>finish=done});
    if(!selected)return;
    if(await ask("停止代理","停止「"+selected.name+"」的远程桌面代理？","停止",true))await api("rdp.close",{leaseId:selected.leaseId});
  }
}
