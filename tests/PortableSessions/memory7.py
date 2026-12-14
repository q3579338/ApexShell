"""Offline xterm lifecycle regression. Run with python -B memory7.py /path/to/chrome-headless-shell."""
import html
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

from language import FIXTURE, SOURCE

BRIDGE = r"""
const originalRequest=window.apex.request,acks=[],inputs=[];
let hits=[];
window.apex.request=async(method,args)=>{
  switch(method){
    case "session.ack":acks.push(args.seq);return true;
    case "session.input":inputs.push(atob(args.data));return true;
    case "session.resize":return true;
    case "app.matches":hits=args.hits;return true;
    default:return originalRequest(method,args);
  }
};
"""

EXERCISE = r"""
"use strict";
async function exercise(){
  let checks=0;
  const check=(ok,what)=>{checks++;if(!ok)throw Error(what);};
  const wait=ms=>new Promise(done=>setTimeout(done,ms));
  const write=(t,data)=>new Promise(done=>t.term.write(data,done));
  const output=(t,seq,data)=>onBridge({event:"session.output",sessionId:t.id,seq,data:base64(data)});
  const visible=()=>document.querySelectorAll("#panes .xterm").length;
  const packedCount=t=>{
    const b=t.term.buffer.normal;
    let count=0;
    for(let i=0;i<b.baseY;i++)if(!Object.hasOwn(b.getLine(i)._line,"_data"))count++;
    return count;
  };
  const search=query=>collectTerminalMatches({owner:1,key:query,query,matchCase:true});
  const make=(id,background=false)=>{
    const t=createTerminal({...sampleServer,name:id},id,null,background);
    t.stage="closed";return t;
  };
  await wait(10);
  showDock("commands",true);
  prefs().scrollback=50000;
  const first=make("first"),parser=first.term;
  const cold=make("cold",true),palette=make("palette",true);
  check(visible()===1&&!cold.term.element&&!palette.term.element,"unseen tabs have no renderer");
  await output(cold,1,"x".repeat(4094)+"老🌲入口\r\n"+"\x1b[31mstatus\x1b[0m\r\n".repeat(1320));
  await output(cold,2,"tail\x1b]7;file://fixture.invalid/tmp/test\x07");
  await write(cold,new Uint8Array());
  check(acks.join()==="1,2"&&!cold.browser.shell.writes.length,"one ordered ACK per complete frame");
  check(cold.browser.pending==="/tmp/test","directory report without a renderer");
  check(!cold.term.element&&logicalLine(cold.term.buffer.active,0).endsWith("老🌲入口"),"UTF-8 crossing the parse boundary");
  check(cold.term.options.scrollback===50000&&cold.term.buffer.active.length>1320,"configured scrollback");
  palette.stage="connected";
  await write(palette,"\x1b]10;?\x07");
  check(inputs.length===1&&inputs[0].startsWith("\x1b]10;rgb:"),"OSC palette query before activation");
  palette.stage="closed";
  await write(first,"header\r\n"+"test row\r\n".repeat(260)+"bottom");
  first.term.scrollToLine(24);first.term.selectLines(26,27);
  const selection=parser.getSelection(),position=parser.buffer.active.viewportY;
  const marker=parser.registerMarker(0),tabNode=first.tab;
  activate(palette.id);sleepBackground();
  check(visible()===1&&!parser.element.isConnected,"unmounted background view");
  check(tabNode===first.tab&&tabNode.getAttribute("aria-selected")==="false","reuse tab on switch");
  await wait(400);
  const packed=packedCount(cold);
  check(packed>1200,"cold scrollback was compacted");
  await search("入口");
  check(hits.length===1&&hits[0].id===cold.id&&!cold.term.element,"search sleeping scrollback without mounting");
  check(packedCount(cold)===packed,"search did not unpack the history");
  revealTerminalMatch(hits[0]);
  check(currentTab()===cold&&cold.term.getSelection().includes("入口"),"wake and select after reflow");
  activate(first.id);
  check(first.term===parser&&parser.element.isConnected&&parser.getSelection()===selection,"same parser and selection");
  check(parser.buffer.active.viewportY===position&&!marker.isDisposed,"same viewport and marker");
  const gap="a".repeat(31);
  await write(first,"\x1b[?1049h\x1b[H"+gap+"\x1b[3");
  activate(cold.id);sleepBackground();
  await write(first,"2mGREEN\x1b[0m");
  check(parser.buffer.active.type==="alternate"&&logicalLine(parser.buffer.active,0)===gap+"GREEN","split CSI in alternate buffer");
  check(parser.buffer.active.getLine(0).getCell(gap.length).getFgColor()===2,"ANSI color preserved");
  await write(first,"\x1b[?1049l");
  check(parser.buffer.active.type==="normal"&&logicalLine(parser.buffer.active,0)==="header","return to normal buffer");
  splitTerminals(first.id);sleepBackground();
  check(visible()===2&&first.pane.offsetWidth&&cold.pane.offsetWidth,"both split views mounted");
  terminalFind(first);
  const input=app.find.node.querySelector("input");
  input.value="header";input.dispatchEvent(new Event("input"));
  check(parser.getSelection()==="header","local search after sleep");
  closeFind();check(!first.search&&!app.find,"released search addon");
  app.splitPair=null;activate(cold.id);
  await wait(5100);
  check(!parser.element.isConnected&&visible()===1,"automatic sleep");
  activate(first.id);
  check(parser.element.isConnected&&parser.options.scrollback===50000,"automatic wake");
  const spacing=t=>parseFloat(t.term.element.querySelector(".xterm-rows").style.letterSpacing);
  activate(cold.id);sleepBackground();prefs().size=21;syncOptions();
  const expected=spacing(cold);
  activate(first.id);
  check(parser.options.fontSize===21&&Math.abs(spacing(first)-expected)<1,"font change while asleep");
  prefs().size=14;syncOptions();

  // Compare the optimized ring against another copy of the unmodified xterm
  // parser under color changes, wide glyphs, recycling and reflow.
  const test=make("ring",true),ref={term:new Terminal({allowProposedApi:true,cols:84,rows:12,scrollback:300})};
  const both=[test,ref],feed=data=>Promise.all(both.map(t=>write(t,data)));
  test.term.resize(84,12);test.term.options.scrollback=300;
  const log=Array.from({length:220},(_,i)=>i+" \x1b[3;4:3;38;2;120;35;240m中e\u0301🌲\x1b[0m "+
    "\x1b]8;;https://fixture.invalid/\x07link\x1b]8;;\x07"+(i%9?"":"🙂hello".repeat(19))+"\r\n").join("");
  await feed(log);
  const reference=test.term.buffer.normal.getLine(1)._line;
  reference.unknownField="unsupported";
  sleepBackground();await wait(400);
  check(packedCount(test)>180&&Object.hasOwn(reference,"_data")&&test.term.buffer.normal.getLine(1)._line===reference,
    "unknown row layout left alone");
  const snapshot=(t,raw)=>{
    const b=t.term.buffer.normal;
    const lines=Array.from({length:b.length},(_,i)=>{
      const view=b.getLine(i),line=view._line;
      return [view.isWrapped,view.translateToString(true),view.translateToString(false,2,52),
        line._combined,line._extendedAttrs,raw?Array.from(line._data):null];
    });
    return JSON.stringify([b.cursorX,b.cursorY,b.baseY,b.viewportY,b.length,lines]);
  };
  function compare(what,raw=false){
    check(snapshot(test,raw)===snapshot(ref,raw),what);
  }
  compare("wide, combined, hyperlink and styled text");
  const mark=both.map(t=>t.term.registerMarker(0));
  await feed("\x1b[3;9r\x1b[9;1H"+"region\r\n".repeat(24)+"\x1b[r\x1b[12;1H");
  await feed(log+log);await wait(400);
  compare("scroll region and circular overwrite");
  check(packedCount(test)>200&&mark.every(m=>m.isDisposed),"repacked new output and retired markers");
  for(const width of [41,116,84]){
    for(const t of both)t.term.resize(width,12);
    compare("cell-exact resize "+width,true);
    await feed("after resize\r\n");await wait(400);
  }
  const ansi=t=>{
    const addon=new SerializeAddon.SerializeAddon();t.term.loadAddon(addon);
    try{return addon.serialize({scrollback:300});}finally{addon.dispose();}
  };
  check(ansi(test)===ansi(ref),"identical tab handoff including colors");
  for(const t of both)t.term.options.scrollback=100;
  await feed(log);await wait(400);
  compare("reduced user scrollback and full ring",true);
  for(const t of both)t.term.clear();
  compare("explicit clear",true);
  await feed(log);
  activate(test.id);await wait(400);
  check(!packedCount(test),"wake cancels queued compression");
  ref.term.dispose();forgetTab(test);
  const colors=make("colors",true);
  colors.term.resize(80,12);
  const intense=("\x1b[31mR\x1b[32mG").repeat(40)+"\r\n";
  await write(colors,intense.repeat(256));
  sleepBackground();await wait(450);
  check(!packedCount(colors),"keep incompressible rows in their native representation");
  const colorList=colors.term.buffer.normal._buffer.lines;
  const old=colorList.get(2);
  let visits=0;
  colorList.set(2,new Proxy(old,{getOwnPropertyDescriptor(target,prop){
    if(prop==="_data")visits++;
    return Reflect.getOwnPropertyDescriptor(target,prop);
  }}));
  await write(colors,intense);await wait(450);
  check(visits===0&&colors.term.buffer.normal.baseY>240,"new output skips already examined colored history");
  colorList.set(2,old);forgetTab(colors);
  const unsupported=make("unsupported",true);
  await write(unsupported,"test\r\n".repeat(200));
  const list=unsupported.term.buffer.normal._buffer.lines;
  Object.defineProperty(list,"constructor",{value:class UnknownList{},configurable:true});
  sleepBackground();await wait(400);
  check(!packedCount(unsupported),"unknown vendor implementation falls back to native history");
  delete list.constructor;
  await write(unsupported,"\r\n");
  forgetTab(unsupported);await wait(400);
  check(!packedCount(unsupported),"closed tab removed from the work queue");
  const full=make("full",true),history=full.term.buffer.normal;
  const capacity=50000+full.term.rows;
  await write(full,"oldest-kept\r\n"+"sample\r\n".repeat(capacity-2)+"newest-kept");
  sleepBackground();await wait(1100);
  check(history.length===capacity&&history.baseY===50000&&packedCount(full)===50000,"full 50,000-row history");
  await search("oldest-kept");
  check(hits.length===1&&hits[0].row===0&&hits[0].id===full.id&&packedCount(full)===50000,
    "oldest configured row is still searchable");
  await write(full,"\r\none-more");
  check(history.length===capacity&&logicalLine(history,0)==="sample"&&logicalLine(history,capacity-2)==="newest-kept"&&
    logicalLine(history,capacity-1)==="one-more","only xterm's normal overflow removed a row");
  forgetTab(full);
  activate(first.id);
  let stale=0;
  first.browser.timer=setTimeout(()=>stale++,80);
  first.tab.dispatchEvent(new MouseEvent("contextmenu",{bubbles:true,cancelable:true}));
  $("context").hidden=true;
  activate(null);
  for(const t of [...app.tabs.values()])forgetTab(t);
  await wait(150);
  check(!stale&&!app.tabs.size&&!visible()&&!$("context").childElementCount,"no timer or stale menu after closing");
  check($("tabs").childElementCount===1&&!$("entries").childElementCount&&!$("fileTree").childElementCount,"empty workspace");
  check(inputs.length===1&&!errors.length,errors.join(",")||"unexpected terminal input");
  document.title="PASS "+checks+" xterm memory checks";
}
exercise().catch(e=>{document.title="FAIL "+e.message+" "+errors.join(",");});
"""


def run(shell, root):
    vendor = root / "vendor"
    vendor.mkdir()
    libs = SOURCE.parents[1] / "node_modules/@xterm"
    for lib in ("xterm", "addon-fit", "addon-search", "addon-serialize"):
        shutil.copyfile(libs / lib / "lib" / (lib + ".js"), vendor / (lib + ".js"))
    shutil.copyfile(libs / "xterm/css/xterm.css", vendor / "xterm.css")
    shutil.copyfile(SOURCE.parent / "App/Terminal/DejaVuSansMono.ttf", vendor / "DejaVuSansMono.ttf")
    source = (SOURCE / "index.html").read_text(encoding="utf-8")
    for name in re.findall(r'(?:href|src)="([\w.-]+\.(?:js|css))"', source):
        shutil.copyfile(SOURCE / name, root / name)
    source = source.replace('<script defer src="interface.js">',
                            '<script defer src="fixture.js"></script>\n<script defer src="interface.js">')
    source = source.replace('</head>', '<script defer src="exercise.js"></script>\n</head>')
    (root / "index.html").write_text(source, encoding="utf-8")
    (root / "fixture.js").write_text(FIXTURE + BRIDGE, encoding="utf-8")
    (root / "exercise.js").write_text(EXERCISE, encoding="utf-8")
    for size in ["820,560", "1280,800"]:
        result = subprocess.run([
            str(shell), "--headless", "--mute-audio", "--disable-gpu", "--disable-extensions",
            "--disable-background-networking", "--disable-component-update", "--disable-sync",
            "--no-first-run", "--no-default-browser-check", "--host-resolver-rules=MAP * ~NOTFOUND",
            f"--user-data-dir={root / ('profile-' + size)}", f"--window-size={size}",
            "--virtual-time-budget=30000", "--dump-dom", (root / "index.html").as_uri()
        ], capture_output=True, cwd=root, timeout=35, check=True,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        title = re.search(r"<title>(.*?)</title>", result.stdout.decode("utf-8"), re.S)
        outcome = html.unescape(title[1]) if title else "Missing test result"
        print(size, outcome)
        if not outcome.startswith("PASS "):
            raise SystemExit(1)


if __name__ == "__main__":
    executable = Path(sys.argv[1]).resolve(strict=True)
    if executable.stem != "chrome-headless-shell":
        raise SystemExit("Requires chrome-headless-shell")
    with tempfile.TemporaryDirectory(prefix="apex-memory7-") as temp:
        run(executable, Path(temp))
