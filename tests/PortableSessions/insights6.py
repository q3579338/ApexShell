"""python -B tests/PortableSessions/insights6.py /path/to/chrome-headless-shell

Exercise the actual renderer with synthetic snapshots and Ping results only.
No Electron preload, workspace, network or system clipboard.
"""
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

from metrics import CHECK, DESKTOP


INSIGHTS = r"""
"use strict";
const one=q=>document.querySelector(q),many=q=>[...document.querySelectorAll(q)];
const assert=(ok,msg)=>{if(!ok)throw Error(msg);};
const wait=()=>new Promise(r=>setTimeout(r,10));
const errors=[];
addEventListener("error",e=>errors.push(e.message));
addEventListener("unhandledrejection",e=>errors.push(String(e.reason)));
const host={id:"fixture",version:"1",name:"保存",host:"fixture.invalid",port:22,enableExecChannel:true};
const tab={id:"a",stamp:"first",stage:"connected",here:true,server:host};
let n=0,round=0,copied="",listed=tab,fail=false,resolveLate;
const prefs=()=>({uiLanguage:"en"});
window.apex={async request(method,args){
  if(method==="app.copy"){copied=args.text;return true;}
  if(method==="app.liveTargets"){
    if(fail)throw Error("Fixture unavailable");
    return [listed];
  }
  if(method==="session.monitor"){
    n++;
    return {sampled:new Date(1800000000000+n*5000).toISOString(),total:100*n,idle:30*n,uptime:2000+n*5,
      memoryBytes:8192,availableBytes:256,swapTotal:0,swapFree:0,diskBytes:819200,diskUsed:81920,load:"1 2 3",
      received:n*15360,sent:n*1000,mounts:[{name:"/var/"+"x".repeat(150),capacity:8192,free:2048}],
      interfaces:[{name:"eth0",received:n*5120,sent:n*100},...(n<4?[{name:"eth1",received:n*10240,sent:n*900}]:[])],
      processes:[{name:"<cache>",id:31,cpu:123,memory:50,residentBytes:100,startTime:"Fri Oct 2 08:01:15 2026"},
        {name:"保存",id:13,cpu:2,memory:3,residentBytes:2048,startTime:n<6?"Fri Oct 2 08:01:15 2026":"Fri Oct 2 08:03:15 2026"},
        {name:"fallback",id:17,cpu:3,memory:12.5,residentBytes:-1,startTime:"Fri Oct 2 08:01:15 2026"}]};
  }
  if(method==="session.ping"){
    if(args.cancel)return {};
    round++;
    if(round===3)return new Promise(r=>resolveLate=r);
    return {retryAfter:5000,results:[{sessionId:null,state:round===1?"Reply":"NoReply",milliseconds:1.25},
      {sessionId:"a",state:"PermissionDenied"}]};
  }
  errors.push(method);throw Error(method);
}};
async function test(){
  $("start").hidden=true;$("shell").hidden=false;
  document.documentElement.style.setProperty("--left","200px");
  // The language observer also watches labels normally mounted by filetools.js.
  for(const id of ["filePause","fileCount"])$("files").append(Object.assign(el("span"),{id}));
  app.state={servers:[host]};app.tabs.set("a",tab);app.active="a";syncLanguage();
  drawMonitor();await wait();pollMonitor(true);await wait();
  const nic=one("#monitor select"),down=()=>one(".metricDown").textContent;
  assert(nic.value==="eth1"&&down().includes("2.0 KB/s"),"default NIC");
  nic.value="";nic.dispatchEvent(new Event("change"));
  assert(down().includes("3.0 KB/s")&&n===2,"total without extra samples");
  pollMonitor(true);await wait();
  assert(nic===one("#monitor select")&&!nic.value,"stable total and selector");
  nic.value="eth1";nic.dispatchEvent(new Event("change"));pollMonitor(true);await wait();
  assert(nic.value==="eth0"&&down().includes("1.0 KB/s"),"removed adapter");
  assert(one("#monitor .metricChart.elapsed title")&&one(".metricMountLabel~.meter").title.includes("2.0 KB"),"elapsed and mounts");
  assert(one(".metricTopRow").textContent.includes("<cache>123%100 B"),"CPU and RSS");
  one(".metricTop button:last-child").click();
  assert(one(".metricTopRow").textContent.startsWith("保存2%2.0 KB"),"sort by RSS, preserve user text");
  assert(many(".metricTopRow")[1].textContent.includes("≈1.0 KB"),"legacy RSS fallback");
  one('#monitor [title="Copy host address"]').click();await wait();
  assert(copied===host.host&&$("monitor").scrollWidth<=$("monitor").clientWidth+1,"host and narrow sidebar");
  const processes=showMonitor(tab,true);await wait();
  one(".metricProcesses tbody tr:last-child td").click();
  one(".metricProcesses th:nth-child(5) button").click();
  pollMonitor(true);await wait();
  assert(one(".metricProcesses tbody tr.selected")?.cells[0].textContent==="13","selection survived refresh and sort");
  pollMonitor(true);await wait();
  assert(!one(".metricProcesses tbody tr.selected"),"reused PID must not inherit selection");
  $("dismiss").click();await processes;
  const opened=showPing();await wait();
  const toggle=one(".pingPanel .primary"),refresh=one(".pingPanel button"),rows=()=>many(".pingTable tbody tr");
  assert(one(".pingPanel select").title==="保存　fixture.invalid","destination tooltip");
  rows()[1].querySelector("input").click();
  for(let i=0;i<2;i++){toggle.click();await wait();toggle.click();await wait();}
  assert(rows()[0].cells[7].textContent==="50%"&&rows()[0].cells[5].textContent==="1.25","loss and mean");
  assert(rows()[1].cells[2].textContent==="ICMP denied"&&rows()[1].cells[7].textContent==="—","unavailable source");
  assert(one(".pingHistory .reply").title.includes("2 sent, 1 lost"),"translated history tooltip");
  toggle.click();await wait();toggle.click();
  resolveLate({retryAfter:5000,results:[{sessionId:null,state:"NoReply"}]});await wait();
  assert(rows()[0].cells[7].textContent==="50%","late result while paused");
  fail=true;refresh.click();assert(toggle.disabled&&refresh.disabled,"concurrent refresh");
  await wait();assert(one(".pingPanel .inlineError").textContent==="Fixture unavailable"&&!refresh.disabled,"list retry");
  fail=false;listed={...tab,stamp:"replacement"};refresh.click();await wait();
  assert(rows()[0].cells[7].textContent==="50%"&&!rows()[1].querySelector("input").checked,"separate source identities");
  app.state.servers=[{...host,host:"replacement.invalid"}];refresh.click();await wait();
  assert(rows()[0].cells[7].textContent==="—"&&round===3,"new destination resets statistics");
  $("dismiss").click();await opened;
  assert(!errors.length,errors.join(" / "));
}
test().then(()=>document.body.dataset.result="pass").catch(e=>document.body.dataset.result=e.message);
"""


def main(shell):
    if shell.stem.lower() not in ("chrome-headless-shell", "headless_shell"):
        raise ValueError("A Chromium headless shell is required.")
    assets = [f.name for f in DESKTOP.glob("*.css")]
    assets += ["interface.js", "sessions.js", "network.js", "metrics.js", "tabs.js", "layout.js", "ping.js", "language.js"]
    html = (DESKTOP / "index.html").read_text(encoding="utf-8")
    html = re.sub(r'^<(?:link|script) [^\n]+$', lambda m: m[0] if any(f'"{n}"' in m[0] for n in assets) else "",
                  html, flags=re.MULTILINE)
    html = html.replace("</head>", '<script defer src="check.js"></script></head>').replace('src="icon.png"', "")
    with tempfile.TemporaryDirectory(prefix="apexshell-insights6-") as tmp:
        root = Path(tmp)
        for name in assets:
            shutil.copyfile(DESKTOP / name, root / name)
        page = root / "check.html"
        page.write_text(html, encoding="utf-8")
        for name, script in [("metrics", CHECK), ("insights", INSIGHTS)]:
            (root / "check.js").write_text(script, encoding="utf-8")
            for size in ["820,560", "1220,800"]:
                profile = root / (name + size)
                profile.mkdir()
                cmd = [str(shell), "--headless", "--disable-gpu", "--mute-audio", "--disable-background-networking",
                       "--disable-extensions", "--disable-sync", "--no-first-run", "--virtual-time-budget=4000",
                       f"--user-data-dir={profile}", f"--window-size={size}", "--dump-dom", page.as_uri()]
                result = subprocess.run(cmd, capture_output=True, check=True, timeout=20, cwd=root,
                                        env={**os.environ, "TEMP": tmp, "TMP": tmp, "TMPDIR": tmp},
                                        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
                dom = result.stdout.decode("utf-8")
                if 'data-result="pass"' not in dom:
                    raise AssertionError(re.search(r"<body[^>]*>", dom)[0] + result.stderr.decode("utf-8", "replace"))
                print(f"PASS {name} {size}")


if __name__ == "__main__":
    main(Path(sys.argv[1]).resolve(strict=True))
