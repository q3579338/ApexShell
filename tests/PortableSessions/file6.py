"""python -B tests/PortableSessions/file6.py /path/to/chrome-headless-shell

Use the isolated editor harness with an in-memory directory and RPC recorder.
No real SSH connection, workspace, clipboard, file picker or native input.
"""
from pathlib import Path
import sys

import editor

EXERCISE = r"""
"use strict";
const errors=[],calls=[],saves=[];
const session={id:"sample",stage:"connected",dir:"/fixture",server:{name:"demo"}};
const entries=["folder","alpha.txt","beta.txt","gamma.txt","link",".hidden"].map((name,i)=>({
  name,path:"/fixture/"+name,directory:i===0,symbolicLink:i===4,size:8,modifiedUtc:0,mode:"-rw-r--r--",owner:i===0?"0 / 0":"1000 / 1001"
}));
let checks=0,language="en",fail=false,waitForSave;
const one=selector=>document.querySelector(selector),tick=()=>new Promise(r=>setTimeout(r,20));
const row=i=>$("entries").rows[i],selected=()=>selectedFiles(session).map(x=>x.name).join(",");
const action=label=>Array.from($("context").querySelectorAll("button")).find(b=>b.textContent===label);
function currentTab(){return session;}
function prefs(){return {uiLanguage:language};}
function scheduleLayout(){}
function verify(ok,message){if(!ok)throw Error(message);checks++;}
function key(target,key,options={}){
  const event=new KeyboardEvent("keydown",{bubbles:true,cancelable:true,key,...options});
  target.dispatchEvent(event);return event.defaultPrevented;
}
function mouse(target,type="contextmenu"){
  target.dispatchEvent(new MouseEvent(type,{bubbles:true,cancelable:true,clientX:innerWidth-1,clientY:innerHeight-1}));
}
window.addEventListener("error",e=>errors.push(e.message));
window.addEventListener("unhandledrejection",e=>errors.push(String(e.reason)));
window.apex={request:async(method,args)=>{
  calls.push({method,args});
  if(method==="app.copy")return true;
  if(method==="sftp.list")return {path:args.path,entries:args.path==="/fixture"?entries:[]};
  if(method==="sftp.openText")return {text:"foo\nbar\nfoo",documentId:"v1",format:"UTF-8"};
  if(method==="sftp.saveText"){
    saves.push(args);
    if(fail)throw Error("fixture conflict");
    await new Promise(resolve=>waitForSave=resolve);
    return {documentId:"v2"};
  }
  errors.push("unexpected method "+method);throw Error(method);
}};
async function exercise(){
  app.platform="darwin";app.active=session.id;app.tabs.set(session.id,session);
  app.state={id:"synthetic",unlocked:true};session.listed=entries;
  const view=fileView(session);view.shell={twoWay:false};view.tree=false;
  $("start").hidden=true;$("shell").hidden=false;$("work").hidden=false;$("home").hidden=true;
  syncLanguage();renderFiles();
  verify($("entries").rows.length===5,"hidden item");
  verify(row(0).cells.length===6&&row(0).cells[5].textContent==="root/root"&&row(2).cells[5].textContent==="1000/1001","owner column");
  verify(row(0).cells[2].textContent==="Folder"&&row(1).cells[2].textContent==="Text document"&&row(4).cells[2].textContent==="Link","file types");
  const typeHeader=one(".browser th[data-sort=kind]"),grip=typeHeader.querySelector(".columnGrip");
  key(grip,"ArrowRight");verify(JSON.parse(localStorage.getItem("apex.fileColumns"))[2]===120,"wider file type column");
  key(grip,"Enter");verify(JSON.parse(localStorage.getItem("apex.fileColumns"))[2]===0,"reset column");
  typeHeader.querySelector("button").click();verify(row(1).cells[2].textContent==="Link","sort by file type");
  one(".browser th[data-sort=name] button").click();
  $("fileOptions").click();action(uiText("重新连接 SFTP")).click();await tick();
  verify(calls.length===1&&calls[0].method==="sftp.list"&&calls[0].args.reconnect&&calls[0].args.path==="/fixture","explicit SFTP reconnect in current folder");
  calls.length=0;
  row(1).click();key(row(1),"ArrowDown",{shiftKey:true});
  verify(selected()==="alpha.txt,beta.txt"&&document.activeElement===row(2),"extend selection");
  key(row(2),"End",{shiftKey:true});verify(selected().endsWith("gamma.txt,link")&&$("download").disabled,"link in selection");
  key(row(4),"ArrowUp",{shiftKey:true});verify(selected()==="alpha.txt,beta.txt,gamma.txt"&&!$("download").disabled,"shrink selection");
  key(row(3),"Enter");verify(!calls.length&&selected().includes("beta"),"no multi-open");
  mouse(row(2));verify(!action("Open")&&action("Transfers")&&selected().includes("gamma"),"preserve context selection");
  verify($("context").getBoundingClientRect().right<=innerWidth,"context width");
  key(document.activeElement,"Escape");verify($("context").hidden&&document.activeElement===row(2),"context focus");
  key(row(2),"Home",{metaKey:true});key(row(0)," ",{metaKey:true});
  verify(selected().startsWith("folder,alpha"),"toggle selection");
  key(row(0),"c",{metaKey:true});
  verify(calls.pop().args.text==="/fixture/folder\n/fixture/alpha.txt\n/fixture/beta.txt\n/fixture/gamma.txt","copy paths");
  mouse(one(".fileBody .tableWrap"));verify(!selected()&&!action("Open"),"blank area clears selection");
  action("Transfers").click();await tick();
  verify($("modal").open&&one(".fileVisits").textContent.includes("No transfers"),"empty queue");
  $("dismiss").click();await tick();
  row(1).click();$("fileQueue").click();await tick();$("dismiss").click();await tick();
  verify($("fileAll").indeterminate&&$("fileCount").textContent.includes("1"),"queue preserves selection metadata");
  view.jobs=[{job:{},state:"failed"},{job:null,state:"done"}];renderFileTools(session);
  verify($("fileQueue").textContent==="Transfers(1)","unfinished count");view.jobs=[];
  mouse(row(4));verify($("download").disabled&&!action("Open")&&!action("Download selection"),"link policy");
  key(document.activeElement,"Escape");mouse(row(4),"dblclick");await tick();
  verify(!calls.length,"link not followed");
  key(row(1),"F10",{shiftKey:true});verify(action("Open")&&selected()==="alpha.txt","focused row");
  verify(action("Open").dataset.shortcut==="Enter"&&action(uiText("剪切")).dataset.shortcut==="⌘X","menu hints");
  session.listed=entries.slice();action("Open").click();await tick();
  verify(!calls.length,"stale menu rejected");
  key(row(1),"f",{ctrlKey:true});const filter=$("fileFilter");filter.value="alpha";filter.oninput();
  verify(selected()==="alpha.txt"&&$("entries").rows.length===1,"filter keeps matching selection");
  filter.value="beta";filter.oninput();verify(!selected(),"filter clears invisible selection");
  key(filter,"Enter");verify(document.activeElement===row(0)&&selected()==="beta.txt","filter into list");
  key(row(0),"Escape");verify(document.activeElement===row(2)&&selected()==="beta.txt","filter escape");
  key(row(2),"x",{ctrlKey:true});verify(row(2).classList.contains("fileCut")&&document.activeElement===row(2),"cut focus");
  key(row(2),"Enter",{isComposing:true});key(row(2),"Enter",{repeat:true});verify(!calls.length,"ignore IME and repeat");
  mouse(row(2),"dblclick");await tick();
  const text=one(".remoteText"),save=one(".editorSave");
  verify(calls.length===1&&calls[0].method==="sftp.openText"&&calls[0].args.path.endsWith("beta.txt"),"double-click opens editor");
  verify(save.disabled&&save.textContent==="Save to server","save initially disabled");
  key(text,"f",{metaKey:true});const query=one(".editorFind input");query.value="bar";key(query,"Enter");
  verify(one(".findResult").textContent==="Line 2"&&text.selectionStart===4,"line feedback");
  query.value="missing";key(query,"Enter");verify(one(".findResult").textContent==="No matches found.","no match");
  key(text,"Escape");text.focus();document.execCommand("insertText",false,"local");
  verify(!save.disabled,"dirty save");
  fail=true;save.click();await tick();
  verify($("problem").textContent==="fixture conflict"&&!save.disabled&&text.value.includes("local"),"failed save keeps draft");
  fail=false;save.click();key(text,"s",{metaKey:true});
  verify(text.readOnly&&save.disabled&&saves.length===2,"single flight");
  waitForSave();await tick();
  verify($("modal").open&&save.disabled&&document.activeElement===text&&one(".remoteEditor>.bar:last-child").textContent.includes("Saved to server · "),"saved in place");
  verify(saves.every(s=>s.documentId==="v1"&&s.path.endsWith("beta.txt")&&s.text===text.value),"save version");
  $("dismiss").click();await tick();
  verify(!$("modal").open&&calls.at(-1).method==="sftp.list","refresh after save");
  app.platform="linux";language="zh-TW";syncLanguage();mouse(row(1));
  verify(action(uiText("剪切")).dataset.shortcut==="Ctrl+X","linux keyboard hints");
  action(uiText("打开")).click();await tick();
  verify(one(".editorSave").textContent==="儲存到伺服器","localized menu open");
  document.execCommand("insertText",false,"draft");session.stage="closed";one(".editorSave").click();await tick();
  verify(saves.length===2&&$("problem").textContent.includes("中斷")&&one(".remoteText").value.includes("draft"),"disconnected draft");
  $("dismiss").click();verify($("modal").open,"discard protection");$("dismiss").click();await tick();
  session.stage="connected";row(0).click();key(row(0),"Enter");await tick();
  verify(session.dir==="/fixture/folder"&&!session.listed.length,"enter folder");
  verify(!errors.length,errors.join(" / "));document.title="PASS "+checks+" file checks";
}
exercise().catch(e=>{document.title="FAIL "+e.message+" "+errors.join(" / ");});
"""

if __name__ == "__main__":
    shell = Path(sys.argv[1]).resolve(strict=True)
    if shell.stem != "chrome-headless-shell":
        raise SystemExit("Requires chrome-headless-shell.")
    editor.EXERCISE = EXERCISE
    for viewport in [(820, 560), (1280, 800)]:
        editor.run(shell, *viewport)
