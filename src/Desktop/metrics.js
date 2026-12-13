"use strict";
const {drawMonitor,pollMonitor,syncMonitorTabs,showMonitor,showDashboard}=(()=>{
  const live=t=>t?.stage==="connected"&&!t.closing&&app.tabs.get(t.id)===t;
  const enabled=t=>live(t)&&t.server.enableExecChannel;
  const online=()=>[...app.tabs.values()].filter(live);
  const state=t=>t.metrics??={history:[],retryAfter:0};
  const latest=t=>state(t).history.at(-1);
  const pct=(value,total)=>total>0&&value>=0&&value<=total?100*value/total:null;
  const percent=n=>Number.isFinite(n)?Math.round(n*10)/10+"%":"—";
  const speed=n=>n==null?"—":formatSize(Math.round(n))+"/s";
  const clock=stamp=>new Date(stamp).toTimeString().slice(0,8);
  const uptime=n=>n>=0?(n>=86400?Math.floor(n/86400)+tr(" 天 "," d "," 天 "):"")+Math.floor(n/3600)%24+tr(" 小时 "," h "," 小時 ")+Math.floor(n/60)%60+tr(" 分"," min"," 分"):"—";
  const capacity=(value,total)=>total>0?formatSize(value)+" / "+formatSize(total):"—";
  const disks=s=>s.mounts?.length?s.mounts:[{name:"/",capacity:s.diskBytes,free:s.diskBytes-s.diskUsed}];
  const reading=()=>tr("正在读取系统信息…","Reading system information…","正在讀取系統資訊…");
  const sampled=()=>tr("上次采样 ","Last sample ","上次取樣 ");
  const running=()=>tr("运行 ","Uptime ","運作 ");
  const loadLabel=()=>tr("负载","Load","負載");
  const load=s=>s.load?.trim().split(/\s+/).join(" / ")||"—";
  const title=(name,value)=>hint(el("span","truncate",value),name+" · "+value);
  const waiting=new Set();
  let panel=null,side=null,inFlight=0;

  function rates(now,last,seconds){
    const rate=k=>seconds>0&&last?.[k]>=0&&now?.[k]>=last[k]?(now[k]-last[k])/seconds:null;
    return {down:rate("received"),up:rate("sent")};
  }
  function record(t,s,elapsed){
    const m=state(t),stamp=Date.parse(s.sampled),prev=latest(t);
    if(!Number.isFinite(stamp)||!Number.isFinite(s.total)||!Array.isArray(s.processes))
      throw new Error(tr("系统信息不完整。","Incomplete system information.","系統資訊不完整。"));
    if(prev&&stamp===prev.stamp)return;
    // Keep only the current process list. Never compare counters across a restart or a sampling gap.
    const old=t.snapshot,seconds=prev?(stamp-prev.stamp)/1000:0;
    if(!old||seconds<=0||s.total<old.total||(s.uptime>=0&&s.uptime<old.uptime))m.history=[];
    const gap=seconds>15,last=m.history.length&&!gap?old:null;
    const total=last?s.total-last.total:0;
    const nics=new Map();
    if(last){
      const before=new Map(last.interfaces?.map(n=>[n.name,n]));
      for(const n of s.interfaces||[])nics.set(n.name,rates(n,before.get(n.name),seconds));
    }
    m.history.push({stamp,gap,elapsed:Math.round(elapsed),nics,...rates(s,last,seconds),
      cpu:total>0?pct(total-(s.idle-last.idle),total):null,
      memory:pct(s.memoryBytes-s.availableBytes,s.memoryBytes),
      swap:pct(s.swapTotal-s.swapFree,s.swapTotal),disk:pct(s.diskUsed,s.diskBytes)});
    if(m.history.length>96)m.history.shift();
    t.snapshot=s;
  }
  function visible(t){
    return !document.hidden&&enabled(t)&&(panel?(!panel.tab||panel.tab===t):currentTab()===t);
  }
  async function sample(t){
    const m=state(t),start=performance.now();
    m.reading=true;m.retryAfter=Date.now()+2650;inFlight++;
    try{
      const force=m.force===true;m.force=false;
      const s=await api("session.monitor",{sessionId:t.id,stamp:t.stamp,force});
      if(!enabled(t))return;
      record(t,s,performance.now()-start);m.error=null;
    }catch(e){
      m.error=e.message||tr("无法读取 Linux 系统信息。","Could not read Linux system information.","無法讀取 Linux 系統資訊。");m.retryAfter=Date.now()+15000;
    }finally{
      m.reading=false;inFlight--;
      pump();
      if(currentTab()===t)sidebar();
      if(panel?.tab===t||panel&&!panel.tab&&!inFlight)panel.render();
      else if(panel&&!panel.tab)panel.schedule();
    }
  }
  function pump(){
    for(const t of waiting){
      if(inFlight>=4)break;
      waiting.delete(t);
      if(visible(t))sample(t);
    }
  }
  function updateRefresh(){
    if(!panel)return;
    const targets=panel.tab?[panel.tab]:online();
    panel.refresh.disabled=waiting.size>0||!targets.some(enabled)||targets.some(t=>t.metrics?.reading);
  }
  function pollMonitor(force=false){
    if(document.hidden||panel&&!panel.auto.checked&&!force)return;
    for(const t of panel&&!panel.tab?online():[panel?.tab||currentTab()]){
      if(visible(t)&&!state(t).reading&&(force||Date.now()>=state(t).retryAfter)){
        if(force)state(t).force=true;
        waiting.add(t);
      }
    }
    pump();
    updateRefresh();
  }
  function syncMonitorTabs(){
    for(const t of app.tabs.values()){
      if(!live(t)){waiting.delete(t);t.metrics=null;t.snapshot=null;}
    }
    if(panel){panel.render();pollMonitor();}
  }
  document.addEventListener("visibilitychange",()=>{if(document.hidden)waiting.clear();else pollMonitor();});

  // Grid lines use a fixed 0–100 scale for gauges and the visible peak for rates and duration.
  function chart(history,key,nic="",fixed=false){
    const values=history.map(p=>nic?p.nics.get(nic)?.[key]:p[key]);
    const samples=values.filter(Number.isFinite),maximum=fixed?100:Math.max(1,...samples);
    const ns="http://www.w3.org/2000/svg",svg=document.createElementNS(ns,"svg");
    svg.setAttribute("viewBox","0 0 200 42");svg.setAttribute("preserveAspectRatio","none");
    svg.setAttribute("class","metricChart "+key);
    if(samples.length){
      const format=fixed?percent:key==="elapsed"?n=>n+" ms":speed;
      const title=document.createElementNS(ns,"title");
      title.textContent=clock(history[0].stamp)+" – "+clock(history.at(-1).stamp)+
        "　"+uiText("最小")+" "+format(Math.min(...samples))+"　"+uiText("最大")+" "+format(Math.max(...samples));
      svg.append(title);
    }
    const path=document.createElementNS(ns,"path");
    let d="",line=false;
    values.forEach((v,i)=>{
      if(!Number.isFinite(v)){line=false;return;}
      const x=199-(values.length-i-1)*198/Math.max(1,values.length-1);
      const point=x.toFixed(1)+" "+(40-38*v/maximum).toFixed(1);
      d+=(line&&!history[i].gap?"L"+point:"M"+point+"h0");line=true;
    });
    path.setAttribute("d",d);path.setAttribute("vector-effect","non-scaling-stroke");
    svg.append(path);
    return svg;
  }
  function gauge(name,value,color,caption=percent(value)){
    const fill=el("i");fill.style.width=(value??0)+"%";fill.style.backgroundColor=color;
    return el("div","meter",fill,el("span","",name,el("b","",caption)));
  }
  function warning(t){
    if(!live(t))return tr("此会话已断开。","This session has disconnected.","此工作階段已中斷。");
    if(!enabled(t))return tr("此连接已关闭 Exec Channel。","Exec Channel is disabled for this connection.","此連線已關閉 Exec Channel。");
    return state(t).error;
  }
  function updateNic(nic,s,preferred){
    const names=["",...(s.interfaces||[]).map(n=>n.name)],all=uiText("全部网卡");
    nic.setAttribute("aria-label",uiText("网络接口"));
    if(names.length!==nic.length||names.some((name,i)=>nic.options[i]?.value!==name)||nic.options[0].text!==all)
      nic.replaceChildren(...names.map(name=>new Option(name||all,name)));
    // The sidebar starts on the busiest adapter. An explicit total is also a valid choice.
    if(!names.includes(preferred)){
      const busiest=s.interfaces?.reduce((a,b)=>!a||b.received+b.sent>a.received+a.sent?b:a,null);
      preferred=busiest?.name||"";
    }
    if(nic.value!==preferred)nic.value=preferred;
    nic.title=preferred||all;
    return preferred;
  }
  function topProcesses(t,s,m){
    const memory=p=>p.residentBytes>=0?p.residentBytes:p.memory/100*s.memoryBytes;
    const cell=(text,value)=>{
      const node=hint(el("span","truncate",text),text);
      node.style.setProperty("--usage",Math.min(100,Math.max(0,value))+"%");
      return node;
    };
    const sort=(label,byMemory)=>{
      const active=!!m.byMemory===byMemory;
      const b=btn(label+(active?" ↓":""),()=>{m.byMemory=byMemory;sidebar();},"plain");
      b.setAttribute("aria-pressed",String(active));
      return b;
    };
    const head=el("div","metricTop",el("b","truncate",uiText("进程")),sort("CPU",false),sort(uiText("内存"),true));
    const rows=[head];
    for(const proc of [...s.processes].sort((a,b)=>m.byMemory?memory(b)-memory(a):b.cpu-a.cpu).slice(0,4)){
      const row=btn("",()=>openPanel(t,true,proc),"plain metricTopRow");
      const size=proc.residentBytes>=0?formatSize(proc.residentBytes):"≈"+formatSize(Math.round(memory(proc)));
      row.append(title("PID "+proc.id,proc.name),cell(percent(proc.cpu),proc.cpu),cell(size,pct(memory(proc),s.memoryBytes)));
      rows.push(row);
    }
    return rows;
  }
  function sidebar(){
    const view=$("monitor"),t=currentTab();
    view.hidden=!live(t);
    if(view.hidden){side=null;view.replaceChildren();return;}
    const s=t.snapshot,h=latest(t),error=warning(t),m=state(t);
    // Keep the selector mounted so refreshes do not dismiss its native popup.
    if(side?.tab!==t){
      const nic=select([]),before=el("div"),after=el("div");
      nic.onchange=()=>{m.nic=nic.value;sidebar();};
      side={tab:t,nic,before,after};
      view.replaceChildren(before,nic,after);
      view.scrollTop=0;
    }
    const {before,nic,after}=side;
    const details=btn(uiText("详情"),()=>showMonitor(t),"plain"),processes=btn(uiText("进程"),()=>showMonitor(t,true),"plain");
    details.disabled=processes.disabled=!enabled(t);
    const copy=hint(btn(uiText("复制"),async()=>{
      await api("app.copy",{text:t.server.host});
      notify(tr("主机地址已复制。","Host address copied.","主機位址已複製。"));
    },"plain"),uiText("复制主机地址"));
    const rows=[el("div","bar",hint(el("h2","truncate fill",t.server.name),t.server.name),details,processes),
      el("div","bar",el("i","dot connected"),hint(el("span","truncate fill",t.server.host),t.server.host),copy)];
    const extra=[];
    if(error){
      rows.push(paragraph(error,enabled(t)?"inlineError":"hint"));
      if(enabled(t))rows.push(btn(uiText("重新采样"),()=>pollMonitor(true),"plain","refresh"));
    }
    nic.hidden=!s||!h||!enabled(t);
    if(nic.hidden){
      if(!error)rows.push(paragraph(reading()));
    }else{
      const sizes=(used,total,value)=>total>0?capacity(used,total)+" · "+percent(value):percent(value);
      rows.push(el("div","metricStamp",(error?sampled():"")+clock(h.stamp)+" · "+running()+uptime(s.uptime)),
        hint(el("div","metricLoad",loadLabel()+"　"+load(s)),uiText("最近 1 / 5 / 15 分钟")),
        gauge("CPU",h.cpu,"#b0ddb6"),gauge(uiText("内存"),h.memory,"#f6d2ad",sizes(s.memoryBytes-s.availableBytes,s.memoryBytes,h.memory)),
        gauge(uiText("交换"),h.swap,"#d8d0ef",s.swapTotal===0?uiText("未启用"):sizes(s.swapTotal-s.swapFree,s.swapTotal,h.swap)),
        gauge(uiText("磁盘 /"),h.disk,"#bfdbef"));
      m.nic=updateNic(nic,s,m.nic);
      const r=m.nic?h.nics.get(m.nic):h;
      extra.push(el("div","metricRates",el("span","metricDown","↓ "+speed(r?.down)),el("span","metricUp","↑ "+speed(r?.up))),
        el("div","metricSparks",chart(m.history,"down",m.nic),chart(m.history,"up",m.nic)),
        hint(el("div","bar metricElapsed",el("span","fill",uiText("采样耗时")),h.elapsed+" ms"),uiText("含执行及传输时间")),
        chart(m.history,"elapsed"));
      if(s.processes.length)extra.push(...topProcesses(t,s,m));
      else extra.push(paragraph(uiText("无进程数据，请检查 ps 是否可用。")));
      extra.push(el("b","metricMountLabel",uiText("挂载点 · 可用 / 容量")));
      for(const disk of disks(s)){
        const row=gauge(el("span","truncate",disk.name),pct(disk.capacity-disk.free,disk.capacity),"#bfdbef",capacity(disk.free,disk.capacity));
        extra.push(hint(row,disk.name+" · "+capacity(disk.free,disk.capacity)));
      }
    }
    before.replaceChildren(...rows);
    after.replaceChildren(...extra);
  }
  function drawMonitor(){sidebar();pollMonitor();}

  function overview(t){
    const box=el("div","metricOverview"),nic=select([]);
    const traffic=el("div","metricGrid"),summary=el("div","metricGrid"),mounts=el("div","metricMounts");
    box.append(summary,el("div","bar",el("b","fill","网络流量"),nic),traffic,el("b","","挂载点 · 可用 / 容量"),mounts);
    const render=()=>{
      const m=state(t),h=latest(t),s=t.snapshot;
      if(!s||!h)return;
      function card(label,value,detail,key,network=false){
        return el("div","metricCard",el("div","bar",el("span","fill",label),el("b","",value)),
          chart(m.history,key,network?nic.value:"",!network&&key!=="elapsed"),el("div","metricStamp",detail));
      }
      summary.replaceChildren(card("CPU",percent(h.cpu),h.cpu==null?"等待下一次采样":"全部逻辑核心","cpu"),
        card("内存",percent(h.memory),capacity(s.memoryBytes-s.availableBytes,s.memoryBytes),"memory"),
        card("交换",percent(h.swap),s.swapTotal===0?"未启用":capacity(s.swapTotal-s.swapFree,s.swapTotal),"swap"),
        card("根目录 /",percent(h.disk),capacity(s.diskUsed,s.diskBytes),"disk"));
      updateNic(nic,s,nic.value);
      const counters=nic.value?s.interfaces.find(n=>n.name===nic.value):s;
      const r=nic.value?h.nics.get(nic.value):h;
      const cumulative=tr("累计 ","Total ","累計 ");
      traffic.replaceChildren(card("↓ 下载",speed(r?.down),cumulative+formatSize(counters.received),"down",true),
        card("↑ 上传",speed(r?.up),cumulative+formatSize(counters.sent),"up",true),
        card("采样耗时",h.elapsed+" ms","含执行及传输时间","elapsed"));
      mounts.replaceChildren(...disks(s).map(d=>el("div","metricMount",title(tr("挂载点","Mount","掛載點"),d.name),
        gauge("已用",pct(d.capacity-d.free,d.capacity),"#bfdbef"),capacity(d.free,d.capacity))));
    };
    nic.onchange=render;
    return {box,render};
  }

  function listing(t,focus){
    const processes=!!t,filter=field(focus?.id,processes?"按名称或 PID 筛选":"按连接名称或主机筛选","search");
    filter.setAttribute("aria-label",filter.placeholder);
    filter.onkeydown=e=>{if(e.key==="Enter")e.preventDefault();};
    const columns=processes?[["id","PID"],["name","进程名称"],["cpu","CPU"],["memory","内存"],["residentBytes","常驻内存"],["startTime","启动时间"],["","操作"]]:
      [["name","会话"],["cpu","CPU"],["memory","内存"],["swap","交换"],["disk","磁盘 /"],["down","↓ 下载"],["up","↑ 上传"],["status","采样状态"],["","操作"]];
    let key=processes?"cpu":null,direction=-1,selected=focus;
    const header=el("tr"),body=el("tbody"),count=el("span","hint"),empty=paragraph("");
    const sessionRows=new Map();
    const table=el("table",processes?"metricProcesses":"metricSessions",el("thead","",header),body);
    const scroll=el("div","metricScroll",table,empty),box=el("div","metricList",el("div","bar",filter,count),scroll);
    function sortBy(k){
      direction=k===key?-direction:["id","name","status"].includes(k)?1:-1;key=k;
      scroll.scrollTop=0;render();
    }
    for(const [k,name] of columns)header.append(el("th","",k?btn(name,()=>sortBy(k),"plain"):name));
    const compare=(a,b)=>{
      const x=a[key],y=b[key];
      if(x==null||y==null)return Number(x==null)-Number(y==null);
      if(key==="startTime")return direction*(Date.parse(x)-Date.parse(y));
      return direction*(typeof x==="string"?x.localeCompare(y):x-y);
    };
    const cell=value=>hint(el("td","",value),value);
    function session(t,i){
      const h=latest(t),error=warning(t);
      const status=!enabled(t)?tr("监控已关闭","Disabled","監控已關閉"):error?tr("采样失败","Failed","取樣失敗"):
        h?clock(h.stamp):!panel.auto.checked&&!state(t).reading?uiText("已暂停"):uiText("正在采样…");
      return {t,i,name:t.server.name,host:endpoint(t.server),...(!error&&h),status,error};
    }
    function sessionRow(r){
      const t=r.t;
      let row=sessionRows.get(t);
      if(!row){
        const server=btn("",()=>navigate(t),"plain metricServer");
        server.append(el("span","truncate"),el("small","truncate",r.host));
        server.title=r.name+" · "+r.host;
        row=el("tr","",el("td","",server),...Array.from({length:7},()=>el("td")),
          el("td","",btn("详情",()=>navigate(t),"plain"),btn("转到",()=>jump(t),"plain")));
        sessionRows.set(t,row);
      }
      row.cells[0].firstElementChild.firstElementChild.textContent=(app.aux?uiText("窗口")+" "+t.windowId:r.i+1)+" · "+r.name;
      const values=[percent(r.cpu),percent(r.memory),percent(r.swap),percent(r.disk),speed(r.down),speed(r.up),r.status];
      values.forEach((value,i)=>{
        const td=row.cells[i+1];
        if(td.textContent!==value)td.textContent=td.title=value;
      });
      row.cells[7].className=r.error&&enabled(t)?"inlineError":"";
      row.cells[7].title=r.error||r.status;
      row.cells[0].firstElementChild.disabled=row.cells[8].firstElementChild.disabled=!enabled(t);
      return row;
    }
    function processRow(r){
      const stop=btn(uiText("结束进程"),()=>panel.finish({target:t,process:r}),"plain");
      stop.disabled=r.id<=1||!r.startTime||!enabled(t)||!!state(t).error;
      const chosen=selected&&selected.id===r.id&&selected.startTime===r.startTime;
      const row=el("tr",chosen?"selected":"",cell(r.id),cell(r.name),cell(percent(r.cpu)),cell(percent(r.memory)),
        cell(formatSize(r.residentBytes)),cell(r.startTime),el("td","",stop));
      row.onclick=e=>{
        if(e.target.closest("button"))return;
        selected={id:r.id,startTime:r.startTime};
        body.querySelector(".selected")?.classList.remove("selected");
        row.classList.add("selected");
      };
      return row;
    }
    function render(){
      const query=filter.value.trim().toLowerCase(),all=processes?t.snapshot?.processes||[]:online().map(session);
      const rows=all.filter(r=>focus?r.id===focus.id&&r.startTime===focus.startTime:
        r.name.toLowerCase().includes(query)||String(processes?r.id:r.host).toLowerCase().includes(query));
      if(key)rows.sort(compare);
      columns.forEach(([k,label],i)=>{
        if(!k)return;
        const th=header.children[i];
        th.setAttribute("aria-sort",k!==key?"none":direction>0?"ascending":"descending");
        th.firstChild.textContent=label+(k!==key?"":direction>0?" ↑":" ↓");
      });
      if(processes)body.replaceChildren(...rows.map(processRow));
      else{
        for(const tab of sessionRows.keys())if(!live(tab))sessionRows.delete(tab);
        const nodes=rows.map(sessionRow);
        if(nodes.length!==body.rows.length||nodes.some((node,i)=>node!==body.rows[i]))body.replaceChildren(...nodes);
      }
      count.textContent=rows.length+" / "+all.length+(processes?" 个进程 · 按 CPU 取前 1000 项":" 个在线会话 · 点击名称查看详情");
      empty.hidden=rows.length>0;
      empty.textContent=focus?"本次采样中已无该进程，请清空筛选查看全部。":query?"没有匹配项。":processes?"无进程数据，请检查 ps 是否可用。":"暂无已连接的 SSH 会话。";
    }
    filter.oninput=()=>{focus=null;scroll.scrollTop=0;render();};
    return {box,render};
  }

  function jump(t){
    if(!live(t)){syncMonitorTabs();return;}
    panel.finish(t);
  }
  function navigate(t,processes=false,focus){
    waiting.clear();
    const p=panel,summary=paragraph(""),issue=paragraph("","inlineError");
    p.tab=t;
    $("modal").querySelector("h2").textContent=t?"资源监控与进程":"会话总览";
    const tabs=el("div","bar metricTabs");
    if(t)tabs.append(btn("会话总览",()=>navigate(null),"plain","grid"),
      btn("系统概览",()=>navigate(t),"plain"+(processes?"":" active")),
      btn("进程明细",()=>navigate(t,true),"plain"+(processes?" active":"")));
    else tabs.append(el("b","",app.aux?uiText("全部窗口的在线会话"):"本窗口已连接的 SSH 会话"));
    const go=btn("转到终端",()=>jump(t),"plain","terminal");
    tabs.append(el("span","fill"));
    const probe=btn(uiText("SSH 测速"),async()=>{
      if(!enabled(t)||t.testingSpeed)return;
      t.testingSpeed=true;t.monitorNote=uiText("正在接收 1 MiB 测试数据…");p.render();
      try{
        const r=await api("session.speed",{sessionId:t.id,stamp:t.stamp});
        t.monitorNote="SSH · 1 MiB · "+speed(r.bytes/r.seconds)+" · "+r.seconds.toFixed(3)+" s";
      }catch(e){t.monitorNote=e.message;}
      finally{t.testingSpeed=false;if(panel===p)p.render();}
    },"plain");
    probe.title=uiText("从当前会话接收 1 MiB 测试数据，不写入文件");
    if(t)tabs.append(probe,go);
    if(!app.aux)tabs.append(btn(uiText("独立窗口"),async()=>{
      await api("app.monitorWindow",{kind:!t?"dashboard":processes?"processes":"monitor",sessionId:t?.id});
      if(panel===p)p.finish(null);
    },"plain","external"));
    tabs.append(p.auto.parentElement,p.refresh);
    const page=t&&!processes?overview(t):listing(t,focus);
    p.root.replaceChildren(tabs,summary,issue,page.box);
    p.render=()=>{
      const h=t&&latest(t),s=t?.snapshot;
      const error=t&&warning(t);
      go.disabled=!live(t);probe.disabled=!enabled(t)||!!t?.testingSpeed;
      updateRefresh();
      issue.textContent=error?(error+(enabled(t)&&p.auto.checked?tr(" 将自动重试。"," Retrying automatically."," 將自動重試。"):"")):"";
      const paused=tr("已暂停自动刷新","Auto-refresh paused","已暫停自動重新整理");
      if(t){
        let text=t.server.name+" · "+endpoint(t.server);
        if(h&&s){
          const total=state(t).history.length;
          text+=" · "+(error?sampled():"")+clock(h.stamp)+"　"+running()+uptime(s.uptime);
          text+="　"+loadLabel()+tr(" (1 / 5 / 15 分钟) "," (1 / 5 / 15 min) "," (1 / 5 / 15 分鐘) ")+load(s);
          if(!processes)text+="　"+tr("最近 "+total+" 次采样",total+" samples","最近 "+total+" 次取樣");
        }else if(!error)text+="　"+(p.auto.checked?reading():paused);
        summary.textContent=text+(t.monitorNote?"　"+t.monitorNote:"");
      }else{
        summary.textContent=tr("仅采样已开启 Exec Channel 的连接。","Only sessions with Exec Channel enabled are sampled. ","僅取樣已開啟 Exec Channel 的連線。")+
          (p.auto.checked?tr("每 3 秒自动刷新","Auto-refresh every 3 seconds","每 3 秒自動重新整理"):paused)+
          tr("，关闭总览后只更新当前会话。",". After closing, only the active session updates.","，關閉總覽後只更新目前連線。");
      }
      page.box.hidden=!!t&&(!enabled(t)||!s||!h);
      if(!page.box.hidden)page.render();
    };
    p.render();pollMonitor();
  }
  async function openPanel(t,processes,focus){
    const root=el("div","metrics"),auto=check("自动刷新",true);
    const p={root,auto:auto.firstChild,refresh:btn("刷新",()=>pollMonitor(true),"","refresh")};
    p.auto.onchange=()=>{waiting.clear();p.render();pollMonitor();};
    // Coalesce replies so a batch of fast sessions updates the table once per frame.
    p.schedule=()=>{p.frame??=requestAnimationFrame(()=>{p.frame=null;if(p===panel)p.render();});};
    const result=await modal(t?"资源监控与进程":"会话总览",[root],"关闭",()=>true,{wide:true,only:true,
      ready:finish=>{panel=p;p.finish=finish;navigate(t,processes,focus);}});
    if(panel===p){panel=null;waiting.clear();}
    if(result?.process){
      const {target,process:r}=result;
      if(!enabled(target))return;
      const confirmed=await modal(uiText("确认结束进程"),[
        paragraph(target.server.name+" · "+endpoint(target.server),""),
        el("code","",r.name+" · PID "+r.id+" · "+r.startTime),
        paragraph(uiText("将发送 SIGTERM，可能中断正在运行的服务。"))],
        uiText("结束进程"),()=>true,{danger:true,safe:true});
      if(confirmed&&enabled(target)){
        await api("session.stopProcess",{sessionId:target.id,stamp:target.stamp,pid:r.id,name:r.name,startTime:r.startTime,confirmed:true});
        state(target).retryAfter=0;
        target.monitorNote=uiText("已发送终止请求，请刷新确认进程状态。");
      }
      if(live(target))return openPanel(target,true);
      return;
    }
    if(live(result)){
      if(app.aux)await api("app.focusSession",{sessionId:result.id,stamp:result.stamp});
      else activate(result.id);
    }
  }
  function showMonitor(t=currentTab(),processes=false){
    if(!t){notify("请选择已连接的 SSH 会话。");return;}
    return openPanel(t,processes);
  }
  function showDashboard(){return openPanel(null);}
  return {drawMonitor,pollMonitor,syncMonitorTabs,showMonitor,showDashboard};
})();
