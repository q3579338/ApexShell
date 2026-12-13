"""Exercise desktop localization in an isolated Chromium Headless Shell profile.

Usage: python -B tests/PortableSessions/language.py /path/to/chrome-headless-shell
The renderer talks only to an in-memory fixture. No Electron, SSH or real vault.
"""
import html
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

SOURCE = Path(__file__).resolve().parents[2] / "src" / "Desktop"

FIXTURE = r"""
"use strict";
const errors=[];
window.addEventListener("error",e=>errors.push(e.message));
window.addEventListener("unhandledrejection",e=>errors.push(String(e.reason)));
const sampleServer={
  id:"s",name:"连接",host:"fixture.invalid",port:22,username:"保存",notes:"关闭",groupId:"g",
  protocol:"ssh",route:"direct",network:{},authentication:"password",hasPassword:true,forwards:[]
};
function fixture(){
  return {unlocked:true,revision:1,id:"w",name:"导入",workspaces:[{id:"w",name:"导入"}],
    settings:structuredClone(defaults),groups:[{id:"g",name:"未分组",parentId:null}],
    keys:[{id:"k",name:"保存"}],nodes:[],servers:[sampleServer],commandGroups:[{id:"c",name:"保存"}],
    commands:[{id:"a",name:"新建连接",groupId:"c",text:"取消",appendReturn:false}]};
}
let state;
window.apex={subscribe:()=>{},request:async(method,args)=>{
  switch(method){
    case "app.liveTargets":return [];
    case "app.local":return {downloads:"/home/demo/Downloads",startup:false};
    case "app.info":return {version:"test",platform:"linux"};
    case "workspace.state":return state=fixture();
    case "settings.save":
      state={...state,settings:args,revision:state.revision+1};
      return state;
    case "app.layout":case "app.ready":return {};
    case "rdp.list":return {items:[]};
    default:errors.push("Unexpected bridge method "+method);throw Error(method);
  }
}};
"""

EXERCISE = r"""
"use strict";
const waitLayout=()=>new Promise(r=>setTimeout(r,8));
const one=s=>document.querySelector(s);
let checks=0;
function equal(actual,expected,what){
  checks++;
  if(actual!==expected)throw Error(what+": "+actual+" != "+expected);
}
function fits(selector){
  for(const n of document.querySelectorAll(selector)){
    if(!n.clientWidth)continue;
    equal(n.scrollWidth<=n.clientWidth+2,true,"Overflow "+(n.id||n.className||n.tagName)+" "+n.textContent.slice(0,28)+" "+n.scrollWidth+"/"+n.clientWidth);
  }
}
function checkNames(){
  equal(one("#space span").textContent,"导入","workspace");
  equal(one("#tree .item:nth-child(2)>span").textContent,"未分组","group");
  equal(one("#rows td:first-child").textContent,"连接","server");
  equal(one("#rows td:nth-child(4)").textContent,"保存","username");
  equal(one("#rows td:nth-child(6)").textContent,"未分组","server group");
  equal(one("#rows td:nth-child(7)").textContent,"关闭","notes");
  equal(one("#shortcuts button").textContent,"新建连接","saved command name");
  equal(one("#commandGroups option").textContent,"保存","saved command group");
  equal(one("#entries td").textContent,"上传","remote filename");
  equal(one("#fileTree button").textContent,"下载","tree folder");
  equal(one("#panes .pane").textContent,"名称","terminal");
  equal($("manualCommand").value,"文件","input");
}
async function languageFromOptions(iso){
  $("options").click();await waitLayout();
  const select=one("#fields select");
  equal(select.value,prefs().uiLanguage||"zh-CN","saved choice");
  equal(Array.from(select.options,o=>o.value).join(","),"zh-CN,zh-TW,en,system","language values");
  equal(select.options[1].textContent,"繁體中文","language endonym");
  if(document.documentElement.lang==="en"){
    equal(one("#fields label").firstChild.data,"Display language","display language");
    equal(one("#fields .editorTabs button").textContent,"Terminal","tab");
  }
  for(const tab of document.querySelectorAll("#fields .editorTabs button")){
    tab.click();fits("#fields,#actions,.editorTabs,.bindingList,.formPage");
  }
  select.value=iso;
  one("#actions .primary").click();await waitLayout();
  equal($("modal").open,false,"settings saved "+iso+" "+$("problem").textContent);
  equal(prefs().uiLanguage,iso,"workspace preference");
}
async function closeDialog(){
  $("dismiss").click();await waitLayout();
  equal($("modal").open,false,"dialog closed");
}
async function exercise(){
  await waitLayout();
  equal(document.documentElement.lang,"zh-CN","initial language");
  equal($("newServer").textContent,"新建连接","default label");
  $("entries").append(el("tr","",el("td","","上传")));
  $("fileTree").append(btn("下载",null));
  $("panes").append(el("div","pane","名称"));
  $("manualCommand").value="文件";
  await languageFromOptions("en");
  equal($("newServer").textContent,"New connection","English");
  equal(one("#rows td:last-child button").textContent,"Connect","row");
  equal(one("#rows td:nth-child(5)").textContent,"Direct","network summary");
  app.group="g";renderHome();await waitLayout();
  equal($("heading").textContent,"未分组","group heading");
  app.group=null;renderHome();await waitLayout();
  equal($("heading").textContent,"All connections","default heading");
  equal($("fileQueue").textContent,"Transfers","file queue");
  equal($("reload").title,"Refresh","tooltip");
  equal($("reload").getAttribute("aria-label"),"Refresh","accessible name");
  equal(one("#sendManual select").value,"current","send option");
  checkNames();
  fits(".homeHead,#tabbar,#left .section,#left .foot,.connections td:last-child,.connections thead th");
  $("menu").click();
  equal(one("#context button").textContent,"New window","menu");
  equal(uiText("粘贴 12 项"),"Paste items (12)","menu count");
  fits("#context,#context button");
  $("context").hidden=true;
  $("home").hidden=true;$("work").hidden=false;
  fits("#dock,.dockbar,#files>.tools,footer");
  $("files").hidden=true;$("commands").hidden=false;
  fits("#commands,.commandEdit .tools,.commandList .tools,.sendBar");
  document.documentElement.style.setProperty("--left","42vw");
  fits("#commands,.commandEdit .tools,.commandList .tools,.sendBar,.dockbar,#tabbar");
  document.documentElement.style.removeProperty("--left");
  $("home").hidden=false;$("work").hidden=true;$("files").hidden=false;$("commands").hidden=true;
  void serverEditor(sampleServer);await waitLayout();
  equal(one("#form h2").textContent,"Edit connection","connection title");
  const group=one("#fields .formPage .pair label:nth-child(2) select");
  equal(group.value,"g","group value");
  equal(group.options[0].textContent,"Ungrouped","group sentinel");
  equal(group.options[1].textContent,"未分组","user group");
  equal(one("#fields textarea").value,"关闭","note value");
  equal(one("#fields .formPage>label input").value,"连接","server input");
  const tabs=document.querySelectorAll("#fields .editorTabs button");
  tabs[1].click();
  const routes=$("routeKind");routes.value="tcprelay";routes.dispatchEvent(new Event("change"));
  await waitLayout();
  equal(routes.value,"tcprelay","route value");
  equal(routes.selectedOptions[0].textContent,"TCP relay","route name");
  equal(one("#fields .formPage:not([hidden]) .pair label").firstChild.data,"Relay address","dynamic label");
  tabs[2].click();one("#fields .formPage:not([hidden]) .bar button").click();
  await waitLayout();
  equal(tabs[2].textContent,"Tunnels (1)","dynamic tunnel tab");
  equal(one(".mapping select").value,"local","forward direction value");
  fits("#fields,.mapping,.editorTabs,#actions");
  await closeDialog();
  $("import").click();await waitLayout();
  equal(one("#form h2").textContent,"Import connections","import title");
  $("importSource").value="RemoteDesktop";
  $("importSource").dispatchEvent(new Event("change"));await waitLayout();
  equal($("importSource").selectedOptions[0].textContent,"Remote Desktop","import format");
  equal($("importSource").value,"RemoteDesktop","format value");
  equal(one("#fields p.hint").textContent.startsWith("Select an .rdp"),true,"dynamic guidance");
  fits("#fields,#actions");
  await closeDialog();
  const param=commandParameters("{{参数:保存=删除}}");await waitLayout();
  equal(one("#fields label").firstChild.data,"保存","parameter name");
  equal(one("#fields input").value,"删除","parameter value");
  one("#actions .primary").click();await waitLayout();
  equal(await param,"删除","command remains literal");
  void modal("命令历史",[el("div","historyEntries",btn("取消",null)),el("code","sendPreview","关闭")],"关闭");
  await waitLayout();
  equal(one(".historyEntries button").textContent,"取消","history entries");
  equal(one(".sendPreview").textContent,"关闭","command preview");
  await closeDialog();
  void modal("确认上传",[paragraph("保存",""),check("覆盖同名文件（默认跳过）")],"上传");await waitLayout();
  equal(one("#fields p").textContent,"保存","file in dialog");
  await closeDialog();
  void showDashboard();await waitLayout();
  equal(one(".metricTabs b").textContent,"Connected SSH sessions in this window","dashboard");
  equal(one(".metricSessions th button").textContent,"Session","metrics table");
  fits("#fields,.metricTabs,.metricSessions thead th");
  await closeDialog();
  void showPing();await waitLayout();
  equal(one(".pingPanel select").options[1].textContent,"连接　fixture.invalid","target name");
  equal(one(".pingPanel .bar button").textContent,"Refresh list","ping controls");
  fits("#fields,.pingPanel .bar,.pingTable thead th");
  await closeDialog();
  void nodeManager();await waitLayout();
  equal(one("#fields>.bar button").textContent,"Add node","node manager");
  fits("#fields,#fields>.bar");
  await closeDialog();
  void keyManager();await waitLayout();
  equal(one("#fields .managedKeys .item span").textContent,"保存","managed key name");
  fits("#fields,#fields>.bar");
  await closeDialog();
  await languageFromOptions("zh-TW");
  equal($("newServer").textContent,"新增連線","Traditional Chinese");
  equal($("upload").textContent,"上傳","Traditional Chinese toolbar");
  fits(".homeHead,#tabbar,#left .section,#left .foot,.connections td:last-child,.connections thead th");
  checkNames();
  await languageFromOptions("zh-CN");
  equal($("newServer").textContent,"新建连接","restore original label");
  equal($("reload").title,"刷新","restore tooltip");
  equal(one("#rows td:nth-child(5)").textContent,"直连","restore network summary");
  checkNames();
  Object.defineProperty(navigator,"language",{value:"zh-Hant-HK",configurable:true});
  await languageFromOptions("system");
  equal(document.documentElement.lang,"zh-TW","system Hant");
  Object.defineProperty(navigator,"language",{value:"fr-FR",configurable:true});
  window.dispatchEvent(new Event("languagechange"));await waitLayout();
  equal(document.documentElement.lang,"en","system fallback");
  Object.defineProperty(navigator,"language",{value:"zh-SG",configurable:true});
  window.dispatchEvent(new Event("languagechange"));await waitLayout();
  equal(document.documentElement.lang,"zh-CN","system simplified");
  checkNames();
  equal(errors.join(";"),"","scripts");
  document.title="PASS "+checks+" checks";
}
exercise().catch(e=>{document.title="FAIL "+e.message+" "+errors.join(";");});
"""


def run(shell, width, height):
    with tempfile.TemporaryDirectory(prefix="apex-language-") as temp:
        root = Path(temp)
        source = (SOURCE / "index.html").read_text(encoding="utf-8")
        source = re.sub(r'<(?:link|script)\b[^\n]+?vendor/[^\n]+\n', '', source)
        for file in re.findall(r'(?:href|src)="([\w.-]+\.(?:js|css))"', source):
            shutil.copyfile(SOURCE / file, root / file)
        source = source.replace('<script defer src="interface.js">',
                                '<script defer src="fixture.js"></script>\n<script defer src="interface.js">')
        source = source.replace('</head>', '<script defer src="exercise.js"></script>\n</head>')
        (root / "index.html").write_text(source, encoding="utf-8")
        (root / "fixture.js").write_text(FIXTURE, encoding="utf-8")
        (root / "exercise.js").write_text(EXERCISE, encoding="utf-8")
        result = subprocess.run([
            str(shell), "--headless", "--mute-audio", "--disable-gpu", "--disable-extensions",
            "--disable-background-networking", "--disable-component-update", "--disable-sync",
            "--no-first-run", "--no-default-browser-check", "--host-resolver-rules=MAP * ~NOTFOUND",
            f"--user-data-dir={root / 'profile'}", f"--window-size={width},{height}",
            "--virtual-time-budget=2200", "--dump-dom", (root / "index.html").as_uri()
        ], capture_output=True, cwd=root, timeout=25, check=True,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        title = re.search(r"<title>(.*?)</title>", result.stdout.decode("utf-8"), re.S)
        outcome = html.unescape(title[1]) if title else "Missing test result"
        print(f"{width}x{height} {outcome}")
        if not outcome.startswith("PASS "):
            raise SystemExit(1)


if __name__ == "__main__":
    shell = Path(sys.argv[1]).resolve(strict=True)
    if shell.stem != "chrome-headless-shell":
        raise SystemExit("Requires chrome-headless-shell, not an interactive browser.")
    for viewport in [(820, 560), (1280, 800)]:
        run(shell, *viewport)
