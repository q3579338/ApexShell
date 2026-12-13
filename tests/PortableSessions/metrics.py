"""Exercise the desktop monitor with synthetic IPC and an isolated, muted headless shell.

Run python -B tests/PortableSessions/metrics.py /path/to/chrome-headless-shell
"""
from pathlib import Path
import os
import re
import shutil
import subprocess
import sys
import tempfile


ROOT = Path(__file__).resolve().parents[2]
DESKTOP = ROOT / 'src' / 'Desktop'
CHECK = r"""
"use strict";
const get=selector=>document.querySelector(selector);
const all=selector=>Array.from(document.querySelectorAll(selector));
const wait=ms=>new Promise(resolve=>setTimeout(resolve,ms));
const assert=(ok,message)=>{if(!ok)throw new Error(message);};
const failures=[],calls=[],versions=new Map();
let active=0,peak=0,fail="",delay=5;
addEventListener("error",e=>failures.push(e.message));
addEventListener("unhandledrejection",e=>failures.push(String(e.reason)));
function fixture(id,stage="connected",exec=true){
  const t={id,stage,server:{name:"测试站 "+id,host:"node-"+id+".invalid",port:22,enableExecChannel:exec}};
  app.tabs.set(id,t);return t;
}
window.apex={async request(method,{sessionId:id}){
  assert(method==="session.monitor","Unexpected IPC "+method);
  calls.push(id);peak=Math.max(peak,++active);
  await wait(delay);active--;
  if(fail===id)throw new Error("读取失败");
  const n=(versions.get(id)||0)+1;versions.set(id,n);
  return {sampled:new Date(1800000000000+n*5000).toISOString(),total:100*n,idle:60*n,uptime:91000+n*5,
    memoryBytes:8192,availableBytes:4096,swapTotal:1024,swapFree:768,diskBytes:819200,diskUsed:81920,
    load:"0.1  0.2  0.3",received:10240*n,sent:5120*n,
    mounts:[{name:"/",free:737280,capacity:819200},{name:"/data",free:1024,capacity:8192}],
    interfaces:[{name:"eth0",received:5120*n,sent:2560*n}],
    processes:[{id:18,name:"Web",cpu:2.5,memory:13,residentBytes:1024,startTime:"Mon Oct 5 06:19:17 2026"},
      {id:9,name:"Worker",cpu:121,memory:4,residentBytes:320,startTime:"Fri Oct 2 08:01:15 2026"},
      {id:101,name:"<i>cache</i>",cpu:1,memory:50,residentBytes:4096,startTime:"Wed Sep 30 07:52:24 2026"}]};
}};
const click=text=>{const button=all("#fields button").find(b=>b.textContent===text);assert(button,"missing "+text);button.click();};
function filter(text){
  const box=get(".metricList input");box.value=text;box.dispatchEvent(new Event("input",{bubbles:true}));
}
function fits(){
  for(const id of ["form","fields","actions","monitor"]){
    const node=$(id);assert(node.scrollWidth<=node.clientWidth+1,id+" overflows");
  }
  assert($("actions").getBoundingClientRect().bottom<=innerHeight,"actions clipped");
}
async function test(){
  $("start").hidden=true;$("shell").hidden=false;
  const a=fixture("A");
  fixture("off","connected",false);fixture("pending","pending");fixture("closed","closed");
  for(const id of "BCDEFG")fixture(id);
  app.active="A";renderTabs();drawMonitor();pollMonitor();await wait(25);
  assert(calls.join("")==="A","duplicate or background sample");
  assert(a.metrics.history[0].cpu==null&&a.metrics.history[0].down==null,"first sample rates");
  pollMonitor(true);await wait(25);
  const h=a.metrics.history[1];
  assert(h.cpu===40&&h.memory===50&&h.disk===10&&h.swap===25,"percentages");
  assert(h.down===2048&&h.up===1024&&h.nics.get("eth0").down===1024,"rates");
  assert($("monitor").textContent.includes("1 天")&&$("monitor").textContent.includes("0.1 / 0.2 / 0.3"),"uptime or load");
  const detail=showMonitor(a);await wait(5);fits();
  assert(all(".metricCard").length===7&&all(".metricMount").length===2,"overview cards");
  const nic=get(".metricOverview select");nic.value="eth0";nic.dispatchEvent(new Event("change"));
  assert(get(".metricOverview").textContent.includes("1.0 KB/s"),"NIC selection");
  if(location.hash==="#overview")return;
  click("进程明细");fits();
  const rows=()=>all(".metricProcesses tbody tr");
  assert(rows().length===3&&rows()[0].cells[0].textContent==="9"&&!get(".metricProcesses i"),"sort and text rendering");
  if(location.hash==="#processes")return;
  click("常驻内存");assert(rows()[0].cells[0].textContent==="101","resident size sort");
  filter("wEb");assert(rows().length===1&&rows()[0].cells[0].textContent==="18","name search");
  filter("10");assert(rows().length===1&&rows()[0].cells[0].textContent==="101","PID search");
  get(".metricTabs input").click();a.metrics.retryAfter=0;pollMonitor();await wait(25);
  assert(calls.length===2,"auto refresh was not paused");
  fail="A";click("刷新");await wait(25);
  assert(get(".metrics").textContent.includes("读取失败")&&get(".metrics").textContent.includes("上次采样"),"failed sample not labelled");
  fail="";click("刷新");await wait(25);
  assert(!get(".metrics").textContent.includes("读取失败")&&rows().length===1,"retry and filter persistence");
  $("dismiss").click();await detail;
  const dashboard=showDashboard();await wait(60);fits();
  const sessions=()=>all(".metricSessions tbody tr");
  assert(sessions().length===8&&peak===4,"dashboard or bounded concurrency");
  assert(get("#modal h2").textContent==="会话总览"&&!get(".metricTabs").textContent.includes("null"),"dashboard heading");
  assert(!calls.some(id=>["off","closed","pending"].includes(id)),"unavailable sessions sampled");
  assert(get(".metrics").textContent.includes("监控已关闭"),"disabled Exec Channel");
  click("刷新");await wait(60);
  if(location.hash==="#dashboard")return;
  filter("node-C");assert(sessions().length===1,"dashboard filter");
  filter("");app.tabs.get("B").stage="closed";renderTabs();
  assert(sessions().length===7&&!app.tabs.get("B").snapshot,"disconnect cleanup");
  click("详情");a.stage="closed";renderTabs();assert(get(".metrics").textContent.includes("已断开"),"disconnect in detail");
  $("dismiss").click();await dashboard;
  app.active="C";delay=30;const old=currentTab(),length=old.metrics.history.length;pollMonitor(true);
  const replacement=fixture("C");await wait(60);
  assert(!replacement.snapshot&&old.metrics.history.length===length,"late sample applied to a replacement tab");
  drawMonitor();await wait(50);
  assert(replacement.metrics.history.length===1&&replacement.metrics.history[0].cpu==null,"new tab inherited history");
  const before=calls.length;
  Object.defineProperty(document,"hidden",{configurable:true,value:true});pollMonitor(true);
  assert(calls.length===before,"hidden window polled");
  delete document.hidden;
  const batch=showDashboard();await wait(5);click("刷新");await wait(5);
  assert(active===4,"concurrency limit");$("dismiss").click();await batch;await wait(50);
  assert(!active&&calls.length===before+4,"dashboard queue survived close");
  delay=0;
  for(let i=0;i<100;i++){pollMonitor(true);await wait(5);}
  const history=replacement.metrics.history;
  assert(history.length===96&&!history.some(h=>"processes" in h),"unbounded history or archived processes");
  versions.set("C",versions.get("C")+5);pollMonitor(true);await wait(5);
  assert(history.at(-1).cpu==null&&history.at(-1).up==null,"sampling gap fabricated rates");
  versions.set("C",0);pollMonitor(true);await wait(5);
  assert(replacement.metrics.history.length===1&&replacement.metrics.history[0].down==null,"counter reset");
  get(".metricTopRow").click();await wait(5);
  assert(rows().length===1&&rows()[0].cells[0].textContent==="9","sidebar process focus");
  $("dismiss").click();await wait(5);
  assert(!failures.length&&!$("toast").textContent,"runtime errors "+failures.join(" ")+$("toast").textContent);
}
test().then(()=>document.body.dataset.result="pass").catch(e=>document.body.dataset.result=e.message);
"""


def main(shell):
    if shell.stem.lower() not in ('chrome-headless-shell', 'headless_shell'):
        raise ValueError('Expected a Chromium headless shell executable.')
    (ROOT / 'artifacts').mkdir(exist_ok=True)
    directory = Path(tempfile.mkdtemp(prefix='preview3-metrics-', dir=ROOT / 'artifacts'))
    print(directory)
    # Load the real dialog, sidebar and table styles without the Electron preload or app startup.
    html = (DESKTOP / 'index.html').read_text(encoding='utf-8')
    assets = [css.name for css in DESKTOP.glob('*.css')]
    assets += ['interface.js', 'sessions.js', 'network.js', 'metrics.js', 'tabs.js', 'layout.js', 'language.js']
    html = re.sub(r'^<(?:link|script) [^\n]+$', lambda m: m[0] if any(f'"{n}"' in m[0] for n in assets) else '',
                  html, flags=re.MULTILINE)
    html = html.replace('</head>', '<script defer src="check.js"></script></head>').replace('src="icon.png"', '')
    for name in assets:
        shutil.copyfile(DESKTOP / name, directory / name)
    (directory / 'check.js').write_text(CHECK, encoding='utf-8')
    page = directory / 'check.html'
    page.write_text(html, encoding='utf-8')
    for width, height in [(820, 560), (1220, 800)]:
        profile = directory / f'profile-{width}'
        profile.mkdir()
        command = [str(shell), '--headless', '--disable-gpu', '--mute-audio', '--disable-background-networking',
                   '--disable-extensions', '--disable-sync', '--no-first-run', '--virtual-time-budget=2000',
                   f'--user-data-dir={profile}', f'--window-size={width},{height}', '--dump-dom', page.as_uri()]
        result = subprocess.run(command, capture_output=True, timeout=20, check=True, cwd=directory,
                                env={**os.environ, 'TMP': str(directory), 'TEMP': str(directory)},
                                creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        dom = result.stdout.decode('utf-8')
        (directory / f'check-{width}.html').write_text(dom, encoding='utf-8')
        if 'data-result="pass"' not in dom:
            raise AssertionError(re.search(r'<body[^>]*>', dom)[0] + result.stderr.decode('utf-8', 'replace'))
        print(f'PASS {width}x{height} synthetic monitor, rates, NICs, processes, dashboard, retry and stale replies')


if __name__ == '__main__':
    main(Path(sys.argv[1]).resolve(strict=True))
