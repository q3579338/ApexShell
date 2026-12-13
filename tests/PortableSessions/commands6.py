"""python -B tests/PortableSessions/commands6.py /path/to/chrome-headless-shell

Use the existing isolated headless harness with only the command panel loaded.
Every session, workspace update, send and focus action stays in memory.
"""
from pathlib import Path
import re
import shutil
import sys
import tempfile

import language

EXERCISE = r"""
"use strict";
const one=s=>document.querySelector(s),tick=()=>new Promise(r=>setTimeout(r,10));
const received=[],focused=[],errors=[];
window.addEventListener("error",e=>errors.push(e.message));
window.addEventListener("unhandledrejection",e=>errors.push(String(e.reason)));
let checks=0;
function verify(ok,what){
  if(!ok)throw Error(what+" "+$("problem").textContent);
  checks++;
}
function type(input,value){input.value=value;input.dispatchEvent(new Event("input",{bubbles:true}));}
function key(node,key,extra={}){
  const ev=new KeyboardEvent("keydown",{key,bubbles:true,cancelable:true,...extra});
  node.dispatchEvent(ev);verify(ev.defaultPrevented,"key "+key);
}
async function click(selector){one(selector).click();await tick();}
const active={id:"a",stage:"connected",term:{focus(){}}};
const targets=["a","b","c","d","e"].map((id,i)=>({id,here:i<2,stamp:"stamp-"+id,windowId:i<2?1:2,
    server:{name:"fixture",username:"demo",host:id+".invalid",port:22}}));
app.state={id:"local",unlocked:true,revision:1,settings:{uiLanguage:"zh-CN"},
  commandGroups:[{id:"g1",name:"group one"},{id:"g2",name:"group two"}],
  commands:[{id:"same",groupId:"g1",name:"one",text:"fixture",appendReturn:true},
    {id:"same",groupId:"g2",name:"Two",text:"Match me",appendReturn:false}]};
app.active="a";app.tabs.set("a",active);
function prefs(){return app.state.settings;}
function currentTab(){return app.tabs.get(app.active);}
function endpoint(s){return s.host+":"+s.port;}
function noteShellInput(){}
function tabDetails(){}
function base64(text){return text;}
let deletionRequest;
async function mutate(method,command){
  if(method==="command.delete"){deletionRequest=command;return app.state;}
  verify(method==="command.save"&&command.groupId==="g2","edit group");
  app.state.commands[1]=command;renderCommands();return app.state;
}
window.apex={request:async(method,args)=>{
  switch(method){
    case "app.liveTargets":return structuredClone(targets);
    case "session.input":received.push(args);return true;
    case "app.focusSession":focused.push(args);return true;
    case "app.broadcast":
      received.push(args);
      if(args.data==="later\r"){
        active.browser.shell.epoch++;
        return {sent:2,failures:[],samples:[{sessionId:"a",text:"later\r\nfirst"},{sessionId:"b",text:""}]};
      }
      return {sent:4,failures:[{sessionId:"e",error:"fixture disconnected"}],samples:[
        {sessionId:"a",text:"fixture\r\n\x1b[32m  yes\x1b[0m\r\ndemo@a:~$ "},
        {sessionId:"b",text:"  yes\r\ndemo@b:~$ "},
        {sessionId:"c",text:"  yes",truncated:true},{sessionId:"d",text:""}]};
    default:throw Error("Unexpected method "+method);
  }
}};
async function exercise(){
  // File tools normally create these language observer targets at startup.
  for(const id of ["filePause","fileCount"])if(!$(id))$("files").append(Object.assign(el("span"),{id}));
  configureCommands();resetCommandDraft();renderCommands();
  $("start").hidden=$("home").hidden=$("files").hidden=true;
  $("shell").hidden=$("work").hidden=$("commands").hidden=false;
  for(const lang of ["en","zh-TW","zh-CN"]){
    app.state.settings.uiLanguage=lang;syncLanguage();renderCommands();
    document.documentElement.style.setProperty("--left","42vw");
    for(const selector of ["#commands",".commandList .tools",".sendBar"]){
      const n=one(selector);verify(n.scrollWidth<=n.clientWidth+2,"overflow "+selector+" "+lang);
    }
  }
  const search=$("commandSearch");
  key($("manualCommand"),"f",{metaKey:true});verify(document.activeElement===search,"search focus");
  type(search,"TWO");verify(one("#shortcuts button").title==="Two · group two","search by name");
  type(search,"missing");verify(!one("#shortcuts button"),"empty results");
  type(search,"match ME");await click("#shortcuts button.icon");
  verify(selectedCommand().groupId==="g2"&&!received.length,"no send on selection");
  [...$("context").querySelectorAll("button")].find(b=>b.textContent==="删除").click();await tick();
  const initial=app.state.revision;app.state.revision++;
  await click("#actions .danger");
  verify(deletionRequest?.groupId==="g2"&&deletionRequest.expectedRevision===initial,"stale confirmation must keep its original revision");
  key(search,"Escape");verify(search.hidden&&!selectedCommand(),"no stale selection across duplicate ids");
  void editCommand(app.state.commands[1]);await tick();
  const src=one("#fields textarea");type(src,"bad\x1b");await click("#actions .primary");
  verify($("modal").open&&$("problem").textContent,"control character rejected");
  type(src,"edited");key(src,"Tab");await click("#actions .primary");
  verify(app.commandGroup==="g2"&&selectedCommand().text==="edited\t"&&!received.length,"save and reselect");
  const p=commandParameters("{{参数:A}} {{参数:A=fallback}} {{参数:B=1}} {{参数:B=2}}",false);
  await tick();
  const [a,b]=document.querySelectorAll("#fields input"),ok=one("#actions .primary");
  verify(a.value==="fallback"&&b.value===""&&document.activeElement===b&&ok.disabled,"presets and focus");
  type(b," ");verify(ok.disabled&&one(".sendPreview").textContent.includes("{{参数:B=2}}"),"empty values");
  for(const bad of ["\t","a\x1bb","a\u2028b"]){type(b,bad);verify(ok.disabled,"invalid single line");}
  const paste=new Event("paste",{cancelable:true});
  Object.defineProperty(paste,"clipboardData",{value:{getData:()=>"two\nlines"}});
  b.dispatchEvent(paste);verify(paste.defaultPrevented,"multiline paste");
  type(b,"x".repeat(530000));verify(ok.disabled&&!one(".sendPreview").textContent,"expansion limit");
  type(b,"{{参数:A}}");key(b,"Enter");verify(document.activeElement===ok&&!ok.disabled,"explicit confirmation");
  await click("#actions .primary");
  verify(await p==="fallback fallback {{参数:A}} {{参数:A}}","no recursive replacement");
  verify(outgoingCommand("one\r\ntwo\n",true,false)==="one\rtwo\r","no duplicate Enter");
  verify(outgoingCommand("line",false,false)==="line","no extra Enter");
  let failed=false;try{outgoingCommand("中".repeat(32768),true,true);}catch{failed=true;}
  verify(failed,"UTF-8 broadcast limit");
  void deliverCommand("{{参数:x=safe}}",true,false);await tick();
  app.tabs.set("a",{...active});await click("#actions .primary");
  verify(!received.length,"origin changed while reviewing parameters");
  app.tabs.set("a",active);
  const first=deliverCommand("fixture\n",true,false);
  await deliverCommand("duplicate",true,false);await first;
  verify(received.length===1&&received[0].data==="fixture\r","one send only");
  void deliverCommand("fixture",true,true);await tick();
  verify(document.activeElement===$("actions").firstChild,"cancel by default");
  await click("#dismiss");verify(received.length===1,"cancel sends nothing");
  void deliverCommand("{{参数:x=fixture}}",true,true);await tick();
  targets.push({...targets[0],id:"late",stamp:"new"});
  await click("#actions .primary");
  verify(document.querySelectorAll(".targets label:not([hidden])").length===2,"local only");
  await click("#fields>.check input");await click("#fields>.check:last-child input");
  verify(document.querySelectorAll(".targets label:not([hidden])").length===5,"snapshot excludes late session");
  await click("#actions .primary");
  verify(received[1].sessionIds.join()==="a,b,c,d,e"&&received[1].sessionStamps[4]==="stamp-e","recipient identities");
  verify(commandBuffer.last.map(s=>s.state).join()==="prompt,prompt,partial,empty,skipped","comparison states");
  verify(document.querySelectorAll(".commandEcho").length===4&&one(".commandEcho code").textContent==="  yes","exact grouping");
  verify($("fields").textContent.includes("fixture disconnected"),"failed target visible");
  await click(".commandEcho button");
  verify(focused[0].stamp==="stamp-a"&&received.length===2&&!$("modal").open,"open session without resending");
  targets.pop();
  const lines=["demo> "],marker={line:0,dispose(){this.isDisposed=true;}};
  const screen={type:"normal",baseY:0,cursorY:0,cursorX:6,getLine:i=>i>=lines.length?null:{
    translateToString:(trim,start,end)=>lines[i].slice(start,end)}};
  active.browser={shell:{epoch:1,writes:[]}};
  active.term={buffer:{active:screen},registerMarker:()=>marker};
  void deliverCommand("later",true,true);await tick();
  await click("#fields>.check:last-child input");await click("#actions .primary");
  lines.splice(0,1,"demo> later","first","additional","demo> ");screen.cursorY=3;
  const mark=markCommandEcho(active);
  await click("#fields>button");
  verify(commandBuffer.last[0].text==="first\nadditional"&&commandBuffer.last[0].state==="prompt","refresh marked output");
  verify(received.length===3,"refresh without sending");
  active.browser.shell.epoch+=2;
  verify(!readCommandEcho("a",mark,"later"),"ignore output after later input");
  await click("#actions .primary");verify(marker.isDisposed,"close releases marker");
  resetCommandDraft();verify(!commandBuffer.last&&!search.value,"reset workspace");
  verify(errors.length===0,"script errors");
  document.title="PASS "+checks+" checks";
}
exercise().catch(e=>{document.title="FAIL "+e.message+" "+errors.join(";");});
"""

if __name__ == "__main__":
    shell = Path(sys.argv[1]).resolve(strict=True)
    if shell.stem != "chrome-headless-shell":
        raise SystemExit("Requires the headless shell.")
    with tempfile.TemporaryDirectory(prefix="apex-commands-") as temp:
        source = language.SOURCE
        root = Path(temp)
        names = {"interface.js", "language.js", "commands.js", "desktop.css",
                 "workbench.css", "commands6.css", "language.css"}
        index = (source / "index.html").read_text(encoding="utf-8")
        index = re.sub(r'<(?:link|script)\b[^\n]*?(?:src|href)="([^"]+)"[^\n]*\n',
                       lambda m: m[0] if m[1] in names else "", index)
        (root / "index.html").write_text(index, encoding="utf-8")
        for name in names:
            shutil.copyfile(source / name, root / name)
        language.SOURCE, language.EXERCISE, language.FIXTURE = root, EXERCISE, ""
        for viewport in [(820, 560), (1280, 800)]:
            language.run(shell, *viewport)
