"""Offline image picker, workspace and xterm checks. Uses synthetic files only.

python -B tests/PortableSessions/appearance.py /path/to/chrome-headless-shell /path/to/ApexShell.Bridge
"""
import base64
import html
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
DESKTOP = ROOT / "src/Desktop"
HIDDEN = getattr(subprocess, "CREATE_NO_WINDOW", 0)

NATIVE = r"""
"use strict";
const assert=require("node:assert/strict"),path=require("node:path"),fs=require("node:fs");
const {Bridge}=require("./bridge.cjs");
const {background,save}=require("./appearance.cjs");
const dialog=require("electron").dialog,owner={},root=path.resolve("Workspaces");
const bridge=new Bridge(process.argv[2],[root],()=>{});
const call=(method,args)=>bridge.request(method,args);
let state;
async function choose(file){
  dialog.showOpenDialog=async()=>({filePaths:file?[file]:[]});
  return background(owner,{action:"pick",workspaceId:state.id,expectedRevision:state.revision},bridge);
}
function read(s){
  return background(owner,{action:"read",workspaceId:s.id,backgroundId:s.settings.backgroundId},bridge);
}
function update(options={},window=owner){
  return save(window,{...state.settings,expectedRevision:state.revision,...options},bridge);
}
async function test(){
  state=await call("workspace.create",{name:"Appearance fixture"});
  assert.equal(state.settings.opacity,14);assert.equal(state.settings.closeToTray,false);
  assert.equal(await choose(null),null);
  const file=path.resolve("tile.png"),bytes=fs.readFileSync(file);
  fs.writeFileSync("fake.png","<svg xmlns='http://www.w3.org/2000/svg'/>");
  const huge=Buffer.from(bytes);huge.writeUInt32BE(50000,16);fs.writeFileSync("huge.png",huge);
  fs.writeFileSync("large.jpg",Buffer.alloc(8*1024*1024+1));
  for(const f of ["https://fixture.invalid/a.png","//fixture.invalid/share/a.png","tile.png",
                  path.resolve("fake.png"),path.resolve("huge.png"),path.resolve("large.jpg")])
    await assert.rejects(choose(f));
  state=await update({localBackground:{path:file},backgroundId:"forged",image:file});
  assert.equal(state.settings.backgroundId,"");
  const j=await choose(path.resolve("tile.jpeg"));
  assert(j.url.startsWith("data:image/jpeg;base64,"));
  await background(owner,{action:"discard",token:j.token},bridge);
  await assert.rejects(update({backgroundToken:j.token}));
  const selected=await choose(file),args={backgroundToken:selected.token,closeToTray:true,opacity:53};
  assert.equal(selected.name,"tile.png");assert(!JSON.stringify(selected).includes(process.cwd()));
  await assert.rejects(update(args,{}));
  fs.writeFileSync(file,huge);await assert.rejects(update(args));fs.writeFileSync(file,bytes);
  assert.equal((await call("workspace.state")).settings.backgroundId,"");
  state=await update(args);fs.unlinkSync(file);
  assert(!JSON.stringify(state).includes("tile.png"));assert(state.settings.closeToTray);
  assert.equal(state.settings.opacity,53);assert.equal((await read(state)).url,selected.url);
  await assert.rejects(update(args));
  const dir=path.join(root,state.id),local=()=>fs.readdirSync(dir).filter(f=>f.endsWith(".local"));
  assert.equal(local().length,1);
  assert(!fs.readFileSync(path.join(dir,local()[0])).includes(bytes));
  const old=state;
  await call("workspace.lock");await assert.rejects(read(old));
  state=await call("workspace.unlock",{id:old.id});
  assert.equal((await read(state)).url,selected.url);
  state=await call("settings.save",{size:17});
  assert.equal(state.settings.opacity,53);assert(state.settings.closeToTray);
  assert.equal((await read(state)).url,selected.url);
  const backup={path:path.resolve("fixture.apexbak"),password:"test-only-fixture"};
  await call("workspace.export",backup);
  assert(fs.statSync(backup.path).size<bytes.length);
  const {digest}=await call("workspace.preview",backup);
  state=await call("workspace.restore",{...backup,digest});
  assert.notEqual(state.id,old.id);assert.equal(state.settings.opacity,53);
  assert.equal(await read(state),null);assert.equal(await read(old),null);
  state=await call("workspace.switch",{id:old.id});
  assert.equal((await read(state)).url,selected.url);
  const replacement=await choose(path.resolve("tile.jpeg"));
  state=await update({backgroundToken:replacement.token,opacity:98});
  assert.equal(state.settings.opacity,60);assert.equal(local().length,1);
  assert.equal((await read(state)).url,replacement.url);
  state=await update({backgroundToken:null,opacity:-4});
  assert.equal(state.settings.opacity,5);assert.equal(state.settings.backgroundId,"");
  assert.equal(local().length,0);assert.equal(await read(state),null);
  console.log("PASS native picker stub, real bridge, encrypted image, workspace lock, backup isolation, replace and clear");
}
test().catch(e=>{console.error(e.message.slice(0,200));process.exitCode=1;}).finally(()=>bridge.close());
"""

FIXTURE = r"""
"use strict";
const fixture={errors:[],discarded:[],saves:0,reads:0,pick:null,fail:false};
window.addEventListener("error",e=>fixture.errors.push(e.message));
window.addEventListener("unhandledrejection",e=>fixture.errors.push(String(e.reason)));
window.apex={subscribe(){},async request(method,args){
  switch(method){
    case "app.info":return {platform:"linux",version:"fixture"};
    case "app.layout":case "app.ready":return {};
    case "rdp.list":return {items:[]};
    case "app.local":return {downloads:"/home/demo/Downloads",startup:false};
    case "workspace.state":return {id:"fixture",name:"Fixture",revision:1,unlocked:true,
      settings:{...defaults,opacity:53},nodes:[],groups:[],servers:[],keys:[],commands:[],
      commandGroups:[],trash:[],workspaces:[{id:"fixture",name:"Fixture"}]};
    case "app.background":
      if(args.action==="pick")return fixture.pick;
      if(args.action==="discard"){fixture.discarded.push(args.token);return true;}
      fixture.reads++;
      if(fixture.delay)return new Promise(resolve=>fixture.finish=resolve);
      return args.backgroundId==="ready"?fixture.image:null;
    case "settings.save":{
      if(fixture.fail)throw Error("save failed");
      if(JSON.stringify(args).includes("data:image"))throw Error("Image in settings");
      const {expectedRevision,backgroundToken,...settings}=args;
      if(backgroundToken!==undefined)settings.backgroundId=backgroundToken?"ready":"";
      fixture.saves++;
      return {...app.state,revision:expectedRevision+1,settings};
    }
    default:fixture.errors.push(method);throw Error(method);
  }
}};
"""

EXERCISE = r"""
"use strict";
(async()=>{
  const one=s=>document.querySelector(s),wait=()=>new Promise(r=>setTimeout(r,12));
  let count=0;
  const check=(condition,what)=>{count++;if(!condition)throw Error(what);};
  async function until(test,what){
    for(let i=0;i<1800&&!test();i++)await wait();
    check(test(),what);
  }
  const page=".backgroundPage ",sample=()=>one(page+".termPreview"),first=()=>one(page+"button");
  const remove=()=>one(page+"button:nth-child(2)"),alpha=()=>one(page+"input[type=range]");
  const hasImage=node=>getComputedStyle(node).backgroundImage.includes("data:image/png");
  const save=async()=>{one("#actions .primary").click();await wait();};
  async function open(){
    void showOptions(4);await wait();
    check($("modal").open&&sample().offsetWidth>0,"background page");
    for(const s of ["#fields",".editorTabs",".backgroundPage",".backgroundPage .bar"])
      check(one(s).scrollWidth<=one(s).clientWidth+2,s+" width");
  }
  async function pick(){
    fixture.pick=fixture.image;first().click();
    await until(()=>!first().disabled&&hasImage(sample()),"decoded preview");
  }
  await wait();
  const server={id:"one",name:"Local fixture",host:"fixture.invalid",username:"test",port:22,protocol:"ssh",route:"direct"};
  const tab=createTerminal(server,"test"),term=tab.term;
  await new Promise(done=>term.write("find me",done));
  await open();
  check(alpha().value==="53"&&remove().disabled,"legacy opacity");
  first().click();await wait();check(!hasImage(sample()),"picker canceled");
  fixture.pick={url:"data:image/svg+xml;base64,PHN2Zy8+",token:"bad",name:"bad"};
  first().click();await wait();
  check(!hasImage(sample())&&!!one(page+".inlineError").textContent,"reject non-bitmap");
  await pick();
  check(!hasImage($("panes"))&&!terminalBackground.active(),"preview only");
  const tint=getComputedStyle(sample()).boxShadow;
  alpha().value=40;alpha().dispatchEvent(new Event("input"));
  check(one(page+"output").textContent==="40%"&&getComputedStyle(sample()).boxShadow!==tint,"opacity preview");
  fixture.pick={url:"https://fixture.invalid/bg.jpg",token:"url",name:"url"};first().click();await wait();
  check(hasImage(sample())&&fixture.discarded.includes("url"),"failed replacement preserves preview");
  $("dismiss").click();await wait();
  check(!fixture.saves&&prefs().opacity===53&&fixture.discarded.includes("token"),"cancel discards draft");
  await open();await pick();
  one("#fields input[type=text]").value="Courier New";
  one("#fields input[type=number]").value=17;
  alpha().value=35;alpha().dispatchEvent(new Event("input"));
  fixture.fail=true;await save();
  check($("modal").open&&hasImage(sample())&&!hasImage($("panes")),"save failure leaves draft");
  fixture.fail=false;await save();
  await until(()=>hasImage($("panes")),"apply background");
  check(prefs().opacity===35&&term.options.theme.background==="#00000000","terminal transparency");
  check(term.options.fontSize===17&&term.options.fontFamily.includes("Courier New"),"custom font");
  check(getComputedStyle(term.element.querySelector(".xterm-viewport")).backgroundColor==="rgba(0, 0, 0, 0)","viewport transparency");
  check(getComputedStyle(term.element.querySelector(".xterm-scrollable-element")).backgroundColor==="rgba(0, 0, 0, 0)","scrollable surface");
  terminalFind(tab);const find=one(".termFind input");find.value="find me";find.dispatchEvent(new Event("input"));await wait();
  check(term.getSelection()==="find me","search and selection");closeFind();
  const oldSize=term.options.fontSize;
  tab.pane.dispatchEvent(new WheelEvent("wheel",{deltaY:-1,ctrlKey:true,cancelable:true}));
  check(term.options.fontSize===oldSize+1,"Ctrl wheel");
  tab.pane.dispatchEvent(new MouseEvent("contextmenu",{button:2,cancelable:true}));
  check(!$("context").hidden,"context menu");$("context").hidden=true;
  await open();remove().click();check(!hasImage(sample())&&hasImage($("panes")),"clear preview");
  $("dismiss").click();await wait();check(hasImage($("panes")),"cancel clear");
  await open();remove().click();await save();
  check(!hasImage($("panes"))&&term.options.theme.background===schemes[4][1],"clear persisted");
  const set=backgroundId=>setState({...app.state,revision:app.state.revision+1,settings:{...prefs(),backgroundId}});
  const reads=fixture.reads;set("external");await open();
  check(fixture.reads===reads&&!hasImage(sample())&&!!one(page+".truncate").textContent,"no external path read");
  $("dismiss").click();await wait();
  fixture.delay=true;set("delayed");set("");fixture.finish(fixture.image);await wait();
  check(!hasImage($("panes")),"ignore late image");
  fixture.delay=false;set("ready");await until(()=>hasImage($("panes")),"restore image");
  await open();one(".editorTabs button").click();
  one(".formPage:not([hidden]) .bar button").click();await save();
  check(!prefs().backgroundId&&prefs().opacity===14&&prefs().font===defaults.font&&term.options.fontSize===14,"restore defaults");
  forgetTab(tab);set("ready");await until(()=>hasImage($("panes")),"reload image");
  setState({...app.state,revision:app.state.revision+1,unlocked:false,settings:null});
  check(!hasImage($("panes"))&&!terminalBackground.active(),"lock drops background");
  check(!fixture.errors.length,fixture.errors.join(","));
  document.title="PASS "+count+" headless appearance checks";
})().catch(e=>{document.title="FAIL "+e.message+" "+fixture.errors.join(",");});
"""


def run(root, shell, bridge):
    # Keep the CSS data URL over 1 MiB. Chromium can drop declarations combining
    # a long URL with var() even when Image.decode() for the same bytes succeeds.
    image = Image.new("RGB", (700, 500), "#4ba5dc")
    image.save(root / "tile.png", compress_level=0)
    bitmap = base64.b64encode((root / "tile.png").read_bytes()).decode("ascii")
    image.save(root / "tile.jpeg")
    image.thumbnail((16, 10))
    image.save(root / "icon.png")
    picker = root / "node_modules/electron"
    picker.mkdir(parents=True)
    (picker / "index.js").write_text("module.exports={dialog:{}};", encoding="utf-8")
    for name in ["appearance.cjs", "bridge.cjs"]:
        shutil.copyfile(DESKTOP / name, root / name)
    (root / "native.cjs").write_text(NATIVE, encoding="utf-8")
    native = subprocess.run(["node", "native.cjs", str(bridge)], cwd=root, timeout=35,
                            capture_output=True, encoding="utf-8", creationflags=HIDDEN)
    if native.returncode or not native.stdout.startswith("PASS "):
        raise SystemExit(native.stderr or "Missing native test result")
    print(native.stdout.strip())
    (root / "vendor").mkdir()
    libs = ROOT / "node_modules/@xterm"
    for lib in ["xterm", "addon-fit", "addon-search", "addon-serialize"]:
        shutil.copyfile(libs / lib / "lib" / (lib + ".js"), root / "vendor" / (lib + ".js"))
    shutil.copyfile(libs / "xterm/css/xterm.css", root / "vendor/xterm.css")
    shutil.copyfile(ROOT / "src/App/Terminal/DejaVuSansMono.ttf", root / "vendor/DejaVuSansMono.ttf")
    source = (DESKTOP / "index.html").read_text(encoding="utf-8")
    for name in re.findall(r'(?:href|src)="([\w.-]+\.(?:js|css))"', source):
        shutil.copyfile(DESKTOP / name, root / name)
    source = source.replace('<script defer src="interface.js">',
                            '<script defer src="fixture.js"></script>\n<script defer src="interface.js">')
    source = source.replace("</head>", '<script defer src="exercise.js"></script>\n</head>')
    (root / "index.html").write_text(source, encoding="utf-8")
    (root / "fixture.js").write_text(FIXTURE + 'fixture.image={name:"preview.png",token:"token",'
                                     'url:"data:image/png;base64,' + bitmap + '"};', encoding="utf-8")
    (root / "exercise.js").write_text(EXERCISE, encoding="utf-8")
    for size in ["820,560", "1280,800"]:
        result = subprocess.run([
            str(shell), "--headless", "--mute-audio", "--disable-gpu", "--disable-extensions",
            "--disable-background-networking", "--disable-component-update", "--disable-sync",
            "--no-first-run", "--no-default-browser-check", "--host-resolver-rules=MAP * ~NOTFOUND",
            f"--user-data-dir={root / ('profile-' + size)}", f"--window-size={size}",
            "--virtual-time-budget=70000", "--dump-dom", (root / "index.html").as_uri()
        ], cwd=root, timeout=25, check=True, capture_output=True, creationflags=HIDDEN)
        title = re.search(r"<title>(.*?)</title>", result.stdout.decode("utf-8"), re.S)
        outcome = html.unescape(title[1]) if title else "Missing test result"
        print(size, outcome)
        if not outcome.startswith("PASS "):
            raise SystemExit(1)


if __name__ == "__main__":
    shell, bridge = (Path(value).resolve(strict=True) for value in sys.argv[1:])
    if shell.stem != "chrome-headless-shell" or bridge.stem != "ApexShell.Bridge":
        raise SystemExit("Requires chrome-headless-shell and the local ApexShell.Bridge test executable.")
    with tempfile.TemporaryDirectory(prefix="preview4-appearance-", dir=ROOT / "artifacts") as temp:
        run(Path(temp), shell, bridge)
