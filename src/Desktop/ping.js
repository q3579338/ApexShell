"use strict";
async function showPing(preferred=currentTab()?.server.id){
  const labels={Reply:"响应正常",NoReply:"回复超时",Unreachable:"目标不可达",InvalidHost:"目标地址无效",
    ResolveFailed:"域名解析失败",MissingPing:"远端缺少 ping",PermissionDenied:"无 ICMP 权限",ExecDisabled:"Exec 已禁用",
    Disconnected:"连接已断开",TimedOut:"测点执行超时",ExecFailed:"远端执行失败",Unavailable:"测点不可用"};
  const unavailable=new Set(["MissingPing","PermissionDenied","ExecFailed","ExecDisabled","Disconnected"]);
  const format=n=>n==null?"—":String(+n.toFixed(n<1?3:n<100?2:1));
  const destination=select([]),refresh=btn("刷新列表",()=>reload(target?.id),"","refresh");
  destination.setAttribute("aria-label","目标服务器");
  const body=el("tbody"),summary=el("span","fill"),issue=paragraph("","inlineError");
  const toggle=btn("开始监控",()=>running?pause():start(),"primary"),clear=btn("清空统计",reset);
  const headings=["","测点","状态","当前","最小","平均","最大","丢包","近 30 次"];
  const table=el("table","pingTable",el("thead","",el("tr","",...headings.map(h=>el("th","",h)))),body);
  const root=el("div","pingPanel",
    el("div","bar",el("b","","目标服务器"),destination,refresh),
    paragraph("本机和最多 4 个已勾选的 SSH 会话各发 1 个 ICMP 包，间隔至少 5 秒。各测点直连目标，不经过目标的代理或跳板机。"),
    el("div","pingScroll",table),paragraph("延迟单位为 ms。蓝色表示延迟，红色表示未收到回复，灰色表示测点不可用。仅已发包且未收到回复时计入丢包。"),
    issue,el("div","bar",summary,clear,toggle));
  let target,rows=[],running=false,paused=false,refreshing=false,closed=false,timer,operation,revision=0;

  function blocked(row){
    const t=row.tab;
    if(!t)return null;
    if(t.stage!=="connected"||t.closing||t.moving)return "Disconnected";
    return t.server.enableExecChannel?null:"ExecDisabled";
  }
  function valid(){
    return target&&app.state?.servers?.some(s=>s.id===target.id&&s.version===target.version&&s.host===target.host);
  }
  function makeRow(tab,index){
    const name=tab?(tab.here?index:uiText("窗口")+" "+tab.windowId)+" · "+tab.server.name:uiText("本机"),address=tab?endpoint(tab.server):"ICMP";
    const box=Object.assign(el("input"),{type:"checkbox",checked:!tab});
    box.setAttribute("aria-label",name);
    const graph=el("div","pingHistory");
    graph.setAttribute("role","img");
    const tr=el("tr","",el("td","",box),hint(el("td","",el("b","truncate",name),el("small","truncate",address)),name+" · "+address),
      ...Array.from({length:6},()=>el("td")),el("td","",graph));
    box.onchange=render;
    return {tab,box,tr,graph};
  }
  function clearRow(row){
    Object.assign(row,{history:[],lost:0,sent:0,sum:0,min:null,max:null,skip:false});
  }
  function add(row,sample){
    if(sample.state==="Reply"){
      const n=sample.milliseconds;
      row.sum+=n;row.sent++;
      row.min=Math.min(row.min??n,n);row.max=Math.max(row.max??n,n);
    }else if(sample.state==="NoReply"){row.lost++;row.sent++;}
    row.history.push(sample);
    if(row.history.length>30)row.history.shift();
    row.skip=!!row.tab&&unavailable.has(sample.state);
  }
  function draw(row){
    const cells=row.tr.cells,reason=blocked(row),last=row.history.at(-1);
    const state=reason||(row.box.checked&&last?.state);
    cells[2].textContent=cells[2].title=uiText(labels[state]||(row.box.checked?"等待采样":"未选择"));
    cells[3].textContent=state==="Reply"?format(last.milliseconds):"—";
    cells[4].textContent=format(row.min);
    cells[5].textContent=row.sent===row.lost?"—":format(row.sum/(row.sent-row.lost));
    cells[6].textContent=format(row.max);
    cells[7].textContent=row.sent?Math.round(1000*row.lost/row.sent)/10+"%":"—";
    const counts=tr("已发送 "+row.sent+" 个，丢失 "+row.lost+" 个",row.sent+" sent, "+row.lost+" lost",
      "已傳送 "+row.sent+" 個，遺失 "+row.lost+" 個");
    row.graph.title=cells[7].title=counts;
    row.graph.setAttribute("aria-label",counts);
    const peak=Math.max(1,...row.history.map(s=>s.state==="Reply"?s.milliseconds:0));
    row.graph.replaceChildren(...row.history.map(s=>{
      const bar=el("i",s.state==="Reply"?"reply":s.state==="NoReply"?"loss":"");
      if(s.state==="Reply")bar.style.height=Math.max(10,100*s.milliseconds/peak)+"%";
      bar.title=(s.state==="Reply"?format(s.milliseconds)+" ms":uiText(labels[s.state]))+" · "+counts;
      return bar;
    }));
  }
  function render(){
    const count=rows.filter(row=>row.tab&&row.box.checked).length;
    for(const row of rows){
      row.tr.hidden=running&&!row.box.checked;
      row.box.disabled=running||refreshing||!row.tab||(!row.box.checked&&(!!blocked(row)||count>=4));
      draw(row);
    }
    destination.disabled=refresh.disabled=running||refreshing;
    destination.title=destination.selectedOptions[0]?.text||"";
    clear.disabled=refreshing;
    toggle.disabled=refreshing||!running&&!valid();
    toggle.textContent=running?"暂停":paused?"继续监控":"开始监控";
    summary.textContent=uiText(!target?(destination.length>1?"请选择一台已保存的服务器。":"请先在连接管理器中添加服务器。"):
      !valid()?"目标已变化，请刷新列表。":running?"监控中 · "+(count+1)+" 个测点":paused?"已暂停":"本机 + "+count+" / 4 个 SSH 测点");
  }
  function reset(){
    revision++;
    rows.forEach(clearRow);render();
  }
  function choose(){
    const next=app.state.servers.find(s=>s.id===destination.value);
    const changed=target?.id!==next?.id||target?.version!==next?.version||target?.host!==next?.host;
    target=next;issue.textContent="";
    if(changed){paused=false;reset();}else render();
  }
  async function reload(id){
    if(refreshing||running||closed)return;
    refreshing=true;render();
    let servers,tabs;
    try{
      if(app.aux)servers=(await api("app.info")).servers;
      tabs=await api("app.liveTargets");
    }catch(e){
      if(!closed){
        refreshing=false;render();
        issue.textContent=e.message||tr("无法刷新列表，请重试。","Could not refresh the list. Try again.","無法重新整理清單，請重試。");
      }
      return;
    }
    if(closed)return;
    refreshing=false;
    if(app.aux)app.state.servers=servers;
    else servers=app.state.servers;
    destination.replaceChildren(new Option(uiText("选择已保存的服务器"),""),...servers.map(s=>new Option(s.name+"　"+s.host,s.id)));
    destination.value=servers.some(s=>s.id===id)?id:"";
    const previous=new Map(rows.map(r=>[r.tab?.stamp,r]));
    rows=[null,...tabs].map((t,i)=>{
      const prior=previous.get(t?.stamp),row=makeRow(t,i);
      if(prior){
        for(const key of ["history","lost","sent","sum","min","max","skip"])row[key]=prior[key];
        row.box.checked=prior.box.checked;
      }else clearRow(row);
      return row;
    });
    body.replaceChildren(...rows.map(r=>r.tr));
    choose();
  }
  function pause(){
    running=false;paused=true;clearTimeout(timer);
    const id=operation;operation=null;
    // A completed round can race a pause. Its reply must not repopulate paused or cleared statistics.
    if(id)api("session.ping",{operationId:id,cancel:true}).catch(()=>{});
    render();
  }
  function start(){
    if(!valid()||running||refreshing||closed){render();return;}
    running=true;issue.textContent="";
    for(const row of rows)row.skip=false;
    render();round();
  }
  async function round(){
    if(!running)return;
    if(!valid()){pause();return;}
    const id=operation=crypto.randomUUID(),version=revision;
    const active=rows.filter(row=>row.box.checked&&!blocked(row)&&!row.skip);
    const sessionIds=active.filter(row=>row.tab).map(row=>row.tab.id);
    try{
      const response=await api("session.ping",{operationId:id,serverId:target.id,expectedVersion:target.version,sessionIds,
        sessionStamps:active.filter(row=>row.tab).map(row=>row.tab.stamp)});
      if(id!==operation)return;
      if(!valid()){operation=null;pause();return;}
      if(version===revision){
        for(const result of response.results){
          const row=active.find(r=>(r.tab?.id??null)===result.sessionId);
          if(row&&!blocked(row))add(row,result);
        }
      }
      render();
      operation=null;
      timer=setTimeout(round,Math.max(500,response.retryAfter));
    }catch(e){
      if(id!==operation)return;
      operation=null;pause();issue.textContent=e.message||tr("无法读取测点状态，请稍后重试。","Could not read source status. Try again later.","無法讀取測點狀態，請稍後重試。");
    }
  }
  destination.onchange=choose;
  await reload(preferred);
  try{
    await modal("多地点 Ping",[root],"关闭",()=>true,{wide:true,only:true,ready:finish=>{
      if(!app.aux)refresh.after(btn(uiText("独立窗口"),async()=>{
        await api("app.monitorWindow",{kind:"ping",serverId:target?.id});finish(null);
      },"plain","external"));
    }});
  }
  finally{closed=true;if(running)pause();}
}
