"use strict";
// In-memory renderer fixtures and the actual xterm parser. No Electron window,
// shell, clipboard, real workspace, filesystem writes or network connections.
const assert=require("node:assert/strict");
const fs=require("node:fs"),path=require("node:path"),vm=require("node:vm");
const {Terminal}=require("@xterm/xterm");
const desktop=path.resolve(__dirname,"../../src/Desktop");
const app={tabs:new Map(),dock:"files",state:{id:"fixture",unlocked:true,commands:[]}};
const sent=[],notices=[],visits=new Map(),nodes=new Map(),discarded=[];
let tab,history,listing,dialog,focus=true,copy,failWrite=false;
function element(...children){
  return {children,style:{},classList:{contains:()=>false},offsetHeight:100,
    append(...items){this.children.push(...items);},
    replaceChildren(...items){this.children=items;},
    get childElementCount(){return this.children.length;},
    get firstChild(){return this.children[0];},
    setAttribute(k,v){this[k]=String(v);},removeAttribute(k){delete this[k];},
    setSelectionRange(a,b){this.selectionStart=a;this.selectionEnd=b;},
    setRangeText(text,a,b){this.value=this.value.slice(0,a)+text+this.value.slice(b);this.setSelectionRange(a+text.length,a+text.length);},
    scrollIntoView(){},getBoundingClientRect(){return {top:480,bottom:580,right:800};}
  };
}
const input=element(),document={activeElement:input,body:element(),documentElement:{lang:"en"},hasFocus:()=>focus};
async function api(method,args){
  if(method==="commandHistory.list")return history;
  if(method==="app.copy"){copy=args.text;return true;}
  if(method==="session.input"){
    if(args.expectedOutput!==undefined&&args.expectedOutput!==app.tabs.get(args.sessionId).mainOutputSeq)
      throw new Error("Output has changed");
    sent.push(args);return true;
  }
  if(method==="sftp.discard"){discarded.push(args.transferId);return true;}
  if(method==="sftp.list")return listing||{path:args.path||"/home/demo",entries:[]};
  if(method==="history.files"){
    if(failWrite)throw new Error("unavailable");
    assert.equal(args.workspaceId,"fixture");assert.equal(args.expectedVersion,"revision");
    const {serverId,visit,clear}=args;
    let items=visits.get(serverId)||[];
    if(visit)items=[visit,...items.filter(x=>x.path!==visit.path)].slice(0,60);
    if(clear)items=[];
    visits.set(serverId,items);return {items};
  }
  throw new Error("Unexpected method "+method);
}
const run=vm.createContext({app,api,document,innerWidth:810,innerHeight:640,
  currentTab:()=>tab,notify:s=>notices.push(s),uiText:s=>s,tr:(_cn,en)=>en,guard:f=>f,base64:s=>s,
  $:key=>{if(!nodes.has(key))nodes.set(key,element());return nodes.get(key);},
  el:(_tag,_cls,...children)=>element(...children),field:()=>Object.assign(element(),{value:""}),
  hint:n=>n,btn:(text,click)=>Object.assign(element(),{text,click}),check:()=>element({checked:false}),
  paragraph:text=>({text}),modal:(...args)=>dialog(...args),ask:async()=>true,scheduleLayout(){},
  crypto:{randomUUID:()=>"10417cc4-9f65-43fb-a105-d6e709b812cf"},
  clearTimeout(){},setTimeout(){},clearInterval(){},setInterval(){}
});
for(const name of ["files.js","pathsync.js","filetools.js","commands.js"]){
  vm.runInContext(fs.readFileSync(path.join(desktop,name),"utf8").replace(/^initFileTools\(\);/m,""),run,{filename:name});
}
run.renderFiles=run.renderFileTools=()=>{};
function makeTab(id,server="one"){
  const handlers={};
  const t={id,stage:"connected",mainOutputSeq:0,server:{id:server,name:"Demo",version:"revision"},dir:"/home/demo",listed:[],
    term:new Terminal({allowProposedApi:true,cols:160,logLevel:"off"}),
    pane:{addEventListener:(name,callback)=>handlers[name]=callback},handlers};
  app.tabs.set(id,t);run.watchFileDirectory(t);return t;
}
function type(text,caret=text.length){
  input.value=text;input.setSelectionRange(caret,caret);input.oninput();
}
async function key(key,extra={}){
  let prevented=false;
  await input.onkeydown({key,preventDefault:()=>prevented=true,...extra});
  return prevented;
}
async function commandChecks(){
  tab=makeTab("a");
  let sends=0;
  run.bindCommandInput(input,{click:()=>sends++});
  const popup=document.body.children[0];
  history={enabled:true,items:["echo from history","uname -a"]};
  app.state.commands=[{text:"echo from library"},{text:"echo from history"},{text:"echo unsafe\nsecond"}];
  type("ec");await key("Tab");
  assert.deepEqual(popup.children.map(x=>x.text),["echo from history","echo from library","echo"]);
  await key("ArrowDown");await key("Enter");
  assert.equal(input.value,"echo from library");assert.equal(sends,0);
  assert.equal(vm.runInContext("commandBuffer.loaded",run),input.value);
  type("jour --tail",4);await key("Tab");
  assert.equal(input.value,"journalctl --tail");assert.equal(input.selectionStart,10);
  type("jour");await key("Tab",{shiftKey:true});assert.equal(input.value,"jour");
  tab.listed=[{name:"a b'c",directory:true},{name:"a\ninvalid"},{name:"{{参数:demo}}"},{name:".dot"}];
  type("cd 'a b");await key("Tab");assert.equal(input.value,"cd 'a b'\\''c/'");
  type("cd 'a b' --tail",5);await key("Tab");assert.equal(input.value,"cd 'a b'\\''c/' --tail");
  type("cat /home/demo/.d");await key("Tab");assert.equal(input.value,"cat '/home/demo/.dot'");
  type("cat /another/a");await key("Tab");assert.equal(input.value,"cat /another/a");
  type("ec");await key("Tab");await key("Escape");assert(popup.hidden);assert.equal(input.value,"ec");
  type("draft",2);await key("ArrowUp");assert.equal(input.value,"echo from history");input.onpointerdown();
  await key("ArrowUp");await key("ArrowUp");assert.equal(input.value,"uname -a");
  await key("ArrowDown");await key("ArrowDown");assert.equal(input.value,"draft");assert.equal(input.selectionStart,2);
  await key("ArrowUp");type("my edit");await key("ArrowDown");assert.equal(input.value,"my edit");
  type("one\ntwo");assert(!await key("ArrowUp"));assert(!await key("Tab"));
  type("draft");input.setSelectionRange(1,4);assert(!await key("ArrowDown"));assert(!await key("Tab"));
  input.oncompositionstart();await key("Enter",{ctrlKey:true});input.oncompositionend();
  await key("Enter",{metaKey:true,isComposing:true});await key("Enter",{ctrlKey:true,keyCode:229});assert.equal(sends,0);
  await key("Enter",{metaKey:true});assert.equal(sends,1);
  let done;
  history=new Promise(resolve=>done=resolve);type("draft");
  const request=key("ArrowUp");await key("ArrowUp");done({enabled:true,items:["one","two"]});await request;
  assert.equal(input.value,"two");await key("ArrowDown");await key("ArrowDown");assert.equal(input.value,"draft");
  history=new Promise(resolve=>done=resolve);type("dr");const late=key("Tab");type("new draft");
  done({enabled:true,items:["draft"]});await late;assert.equal(input.value,"new draft");
  history=new Promise(resolve=>done=resolve);type("dr");const stale=key("ArrowUp");
  vm.runInContext("commandBuffer.epoch++",run);
  done({enabled:true,items:["old workspace"]});await stale;assert.equal(input.value,"dr");
  vm.runInContext("commandBuffer.history=['local']",run);history={enabled:false,items:["ignored"]};
  await key("ArrowUp");assert.equal(input.value,"local");
  assert.equal(sent.length,0);
  console.log("PASS completion sources, quoting, caret and draft, IME, multiline, delayed history and workspace invalidation");
}
function output(t,text){
  const bytes=Buffer.from(text),parsed=run.beginShellOutput(t,bytes,++t.mainOutputSeq);
  return new Promise((resolve,reject)=>t.term.write(bytes,()=>{try{parsed();resolve();}catch(error){reject(error);}}));
}
const osc=(host,path)=>"\x1b]7;file://"+host+path+"\x07";
const prompt="demo@server:~$ ";
async function directoryChecks(){
  const t=tab,view=t.browser,state=view.shell;
  await output(t,"\r\n"+osc("server","/home/a%20b")+prompt);
  assert.equal(view.pending,"/home/a b");
  await output(t,"\x1b]1337;CurrentDir=/tmp\x07");assert.equal(view.pending,"/tmp");
  await run.browseDirectory(t,"/test");assert.equal(sent.length,0);
  dialog=async()=>null;
  await run.enableFolderReport(t,true);assert.equal(sent.length,0);assert(!state.twoWay);
  dialog=async(_title,_fields,_ok,submit)=>submit("ok");
  await assert.rejects(run.enableFolderReport(t,true),/idle prompt/);
  dialog=async(_title,fields,_ok,submit)=>{fields.at(-1).firstChild.checked=true;return submit("ok");};
  await output(t,"\r\nPassword: $ ");
  await assert.rejects(run.enableFolderReport(t,true),/idle prompt/);assert.equal(sent.length,0);
  await output(t,"\r\nprogress 100%");await assert.rejects(run.enableFolderReport(t,true),/idle prompt/);
  await output(t,"\r\nserver01% ");t.mainOutputSeq++;view.follow=false;
  await assert.rejects(run.enableFolderReport(t,true),/Output has changed/);assert(!view.follow&&!state.twoWay);
  await output(t,"\r\n"+prompt);run.noteShellInput(t,"typed");
  await assert.rejects(run.enableFolderReport(t,true),/idle prompt/);
  run.noteShellInput(t,"\r");await output(t,"\r\n"+prompt);
  await run.enableFolderReport(t,true);assert.equal(sent.length,1);
  assert.equal(sent[0].expectedOutput,t.mainOutputSeq);
  const install=sent.pop().data;assert(install.includes(state.host)&&install.includes("PROMPT_COMMAND")&&install.includes("add-zsh-hook"));
  assert(!install.includes("\n")&&install.endsWith("\r")&&!install.includes(".bashrc")&&!install.includes(".zshrc"));
  const report=path=>osc(state.host,path);
  async function idle(){
    run.noteShellInput(t,"\r");await output(t,"\r\n"+report("/home/demo")+prompt);
    assert.equal(state.ready?.path,"/home/demo");
  }
  await output(t,"\r\n"+osc("unrelated","/tmp")+prompt);await run.browseDirectory(t,"/wrong");assert.equal(sent.length,0);
  await output(t,"\r\n"+report("/home/demo").slice(0,10));
  await output(t,report("/home/demo").slice(10));await output(t,prompt);await output(t,"\x1b[?2004h");
  await run.browseDirectory(t,"/demo/a'b");assert.equal(sent.length,1);
  assert.equal(sent[0].expectedOutput,t.mainOutputSeq);
  assert.equal(sent[0].data," builtin cd -- '/demo/a'\\''b'\r");assert.equal(sent.pop().expectedBroadcast,0);
  await run.browseDirectory(t,"/not-twice");assert.equal(sent.length,0);
  await idle();await run.listFiles(t,"/refresh");assert.equal(sent.length,0);
  await output(t,"\r\nPassword: ");await run.browseDirectory(t,"/password");assert.equal(sent.length,0);
  await output(t,"\r\n"+report("/tmp")+"Password: ");await output(t,"\r\x1b[K"+prompt);
  await run.browseDirectory(t,"/stale-password");assert.equal(sent.length,0);
  await output(t,"\r\n"+report("/tmp")+"processing\r\n"+prompt);
  await run.browseDirectory(t,"/stale-line");assert.equal(sent.length,0);
  await idle();t.mainOutputSeq++;await run.browseDirectory(t,"/new-output");
  assert.equal(notices.at(-1),"Output has changed");assert.equal(sent.length,0);
  await idle();await output(t,"\r\nprocessing");await run.browseDirectory(t,"/busy");
  await idle();run.noteShellInput(t,"x");await run.browseDirectory(t,"/typing");
  await idle();t.handlers.compositionstart();await run.browseDirectory(t,"/ime");t.handlers.compositionend();
  await idle();t.zmodem={};await run.browseDirectory(t,"/transfer");t.zmodem=null;
  await idle();focus=false;await run.browseDirectory(t,"/blur");focus=true;
  await idle();await output(t,"\x1b[?1049h"+report("/tmp")+prompt);await run.browseDirectory(t,"/alternate");await output(t,"\x1b[?1049l");
  const other=makeTab("b");
  for(const invalidate of [()=>run.noteShellInput(t,undefined,9),()=>run.leaveDirectorySync(t),
    ()=>{tab=other;},()=>output(t,"\r\nchanged output"),()=>run.noteShellInput(t,"unfinished")]){
    await idle();
    let finish;listing=new Promise(resolve=>finish=resolve);
    const request=run.browseDirectory(t,"/slow");
    await invalidate();finish({path:"/slow",entries:[]});await request;
    tab=t;listing=null;assert.equal(sent.length,0);
  }
  const stale=output(t,"\r\n"+report("/tmp")+prompt);
  run.noteShellInput(t,"late typing");await stale;
  await run.browseDirectory(t,"/stale");assert.equal(sent.length,0);
  await idle();await run.browseDirectory(t,"/next");assert.equal(sent.pop().expectedBroadcast,9);
  await idle();t.term.focus=()=>{};await run.deliverCommand("echo fixture",true,false);
  assert.equal(sent.pop().data,"echo fixture\r");await run.browseDirectory(t,"/button");assert.equal(sent.length,0);
  await idle();run.toggleFileFollow(t);assert(!state.twoWay&&!view.follow);
  run.toggleFileFollow(t);assert(view.follow&&!state.twoWay);
  dialog=async(_title,_fields,_ok,submit)=>submit("alt");
  await run.enableFolderReport(t,true);assert(copy.includes(state.host));assert.equal(sent.length,0);
  await run.browseDirectory(t,"/unconfirmed");assert.equal(sent.length,0);
  console.log("PASS real xterm OSC, opt-in, split reports, navigation-only cd and prompt/input/output/session race guards");
}
async function historyChecks(){
  tab=makeTab("history","two");
  const t=tab;
  run.rememberFile(t,"/sample",true);run.rememberFile(t,"/sample/note",false);
  run.rememberFile(t,"/sample",true);run.rememberFile(t,"/invalid\nfolder",true);
  assert.deepEqual(visits.get("two").map(item=>item.path),["/sample","/sample/note"]);
  tab=makeTab("next","two");
  dialog=async(_title,fields)=>{assert.deepEqual(fields.at(-1).children.map(button=>button.text),["/sample","/sample/note"]);return "clear";};
  await run.showFileHistory(tab);assert.equal(visits.get("two").length,0);
  assert.equal(t.browser.visits.length,0);assert(visits.get("one").length>0);
  failWrite=true;run.rememberFile(tab,"/memory",true);
  dialog=async(_title,fields)=>{assert(fields[0]);assert.equal(fields.at(-1).children[0].text,"/memory");};
  await run.showFileHistory(tab);failWrite=false;
  await run.showFileHistory(tab);
  let actions;run.menu=(_,items)=>actions=items.filter(Boolean);
  run.fileMenu({},tab,[{path:"/note"}]);assert(actions.some(a=>a[0]==="external"));
  run.fileMenu({},tab,[{path:"/link",symbolicLink:true}]);assert(!actions.some(a=>a[0]==="external"));
  console.log("PASS connection-bound visits, clear and fallback, external editor eligibility");
}
async function queueControls(){
  const retry={name:"retry",job:{},state:"失败"},restored={name:"resume",job:{},state:"待续传",
    restored:true,sessionId:tab.id,transferId:"fixture"};
  tab.browser.jobs=[retry,restored,{name:"done",state:"已完成"}];
  dialog=async(_title,[controls,list])=>{
    const clear=controls.children.at(-1);
    clear.click();assert.equal(tab.browser.jobs.length,2);assert(clear.disabled);
    assert.equal(list.children[0].children[1].text,"重试");assert.equal(list.children[1].children[1].text,"续传");
    await list.children[1].children[2].click();assert.deepEqual(discarded,["fixture"]);
    clear.click();assert.equal(tab.browser.jobs.length,1);assert.equal(tab.browser.jobs[0],retry);
  };
  await run.showFileQueue(tab);
  console.log("PASS resume, retry, discard and clearing only finished queue entries");
}
(async()=>{
  try{await commandChecks();await directoryChecks();await historyChecks();await queueControls();}
  finally{for(const t of app.tabs.values())t.term.dispose();}
})().catch(error=>{console.error(error);process.exitCode=1;});
