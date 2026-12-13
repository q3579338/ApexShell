"use strict";
// No Electron session, OS tray, network or filesystem changes. Exercise the desktop state machines directly.
const assert=require("node:assert/strict");
const fs=require("node:fs"),path=require("node:path"),vm=require("node:vm");
const desktop=path.resolve(__dirname,"../../src/Desktop");

function trayChecks(){
  const {createTrayController}=require(path.join(desktop,"tray.cjs"));
  let current,fail=false,exit=false;
  class Tray{
    constructor(){if(fail)throw new Error("No tray");current=this;}
    setToolTip(){}
    on(_,callback){this.click=callback;}
    setContextMenu(items){this.menu=items;}
    destroy(){this.destroyed=true;}
  }
  const ui={Tray,Menu:{buildFromTemplate:x=>x},nativeImage:{createFromPath:()=>({isEmpty:()=>false,resize:x=>x})},
    app:{getLocale:()=>"en",quit:()=>exit=true}};
  for(const mac of [true,false]){
    const controller=createTrayController(ui,"icon.png",mac);
    const w={visible:true,isDestroyed:()=>false,isMinimized:()=>false,hide(){this.visible=false;},show(){this.visible=true;},focus(){}};
    function close(last=true,quitting=false){
      const event={defaultPrevented:false,preventDefault(){this.defaultPrevented=true;}};
      controller.close(event,w,last,quitting);
      return event.defaultPrevented;
    }
    assert(!close());controller.update({revision:2,unlocked:true,settings:{closeToTray:true,uiLanguage:"system"}});
    controller.update({revision:1,unlocked:false});
    assert(!close(false)&&!close(true,true));assert(close()&&!w.visible);
    assert.equal(current.menu[0].label,"Show ApexShell");current.click();assert(w.visible&&current.destroyed);
    assert(close());assert(controller.restore()&&w.visible);assert(!controller.restore());
    fail=true;assert(!close()&&w.visible);fail=false;
    exit=false;assert(close());current.menu.at(-1).click();assert(w.visible&&exit&&current.destroyed);
    controller.update({revision:3,unlocked:false});assert(!close());
  }
  console.log("PASS synthetic tray events, no icon fallback, last window, reopen, quit and lock");
}

async function queueChecks(){
  const t={stage:"connected",id:"fixture",server:{name:"Synthetic"}};
  const app={tabs:new Map([[t.id,t]])},calls=[];
  let finish,fail;
  const messages=[];
  const context=vm.createContext({app,notify:s=>messages.push(s),uiText:s=>s,renderFiles:()=>{},ask:async()=>true,
    fileUI:{job:null},doTransfer:async(method,args,_,row)=>{
      context.fileUI.job=row;
      calls.push(args);
      try{return await new Promise((ok,bad)=>{finish=()=>ok({completed:1,skipped:0});fail=bad;});}
      finally{context.fileUI.job=null;}
    }});
  const source=fs.readFileSync(path.join(desktop,"files.js"),"utf8");
  vm.runInContext(source+"\ntransfer=doTransfer;renderFiles=()=>{}",context);
  const job=name=>({method:"sftp.upload",args:{remotePath:"/example/"+name,replace:true},name});
  const first=context.runFileQueue(t,[job("a"),job("b")]);
  const view=t.browser;
  assert.equal(calls.length,1);assert(!context.canQueue({...t}));
  await assert.rejects(context.runFileQueue(t,[job("b")]),/目标路径/);
  await context.runFileQueue(t,[job("c"),job("d")]);
  assert.equal(view.jobs.length,4);
  view.jobs[1].held=true;context.cancelQueued(view.jobs[2]);finish();
  await new Promise(done=>setImmediate(done));assert.equal(calls[1].remotePath,"/example/d");
  fail(new Error("fixture"));await first;
  assert.equal(view.jobs[0].job,null);assert.equal(view.jobs[2].state,"已取消");
  assert(view.jobs[1].held&&view.jobs[3].state.includes("fixture"));
  view.jobs[1].held=false;const resumed=context.drainFileQueue(t);finish();await resumed;
  assert.equal(calls[2].remotePath,"/example/b");
  const retried=context.retryFileJob(t,view.jobs[3]);
  await new Promise(done=>setImmediate(done));assert.equal(calls[3].replace,false);finish();await retried;
  assert(view.jobs.every(r=>!r.job));assert.equal(calls.length,4);
  const last=context.runFileQueue(t,[job("e"),job("f")]);
  context.fileUI.job.work.cancelled=true;fail(new Error("cancelled"));await last;
  assert(view.jobs.every(r=>!r.job)&&calls.length===5);
  const interrupted=context.runFileQueue(t,[job("g"),job("h")]);
  view.jobs.find(r=>r.name==="h").held=true;
  t.stage="closed";
  context.endFileQueue(t);
  fail(new Error("disconnected"));await interrupted;
  assert(view.jobs.every(r=>!r.job&&!r.pending&&!r.held));
  assert(messages.at(-1).includes("重新添加")&&messages.at(-1).endsWith("(2)"));
  vm.runInContext(fs.readFileSync(path.join(desktop,"tabs.js"),"utf8"),context);
  t.stage="connected";
  view.jobs.push({job:job("i"),held:true,pending:true});
  await assert.rejects(context.detachTab(t),/未完成的传输/);
  const blocked=view.jobs.at(-1);blocked.held=blocked.pending=false;
  await assert.rejects(context.detachTab(t),/未完成的传输/);
  context.cancelQueued(blocked);assert(!context.hasUnfinishedFiles(t));
  t.moving=true;assert(!context.canQueue(t));
  console.log("PASS disconnect with held transfers and detach with pending or failed transfers");
  console.log("PASS append, duplicate target, pause, skip, resume, retry without overwrite and cancellation");
}
async function pauseChecks(){
  const job={paused:false},app={transfer:"first"},button={};
  let finish;
  const calls=[];
  const ctx=vm.createContext({job,app,$:()=>button,status:()=>{},api:(method,args)=>{
    calls.push([method,args.operationId]);return new Promise(ok=>finish=()=>ok({active:true}));
  }});
  vm.runInContext(fs.readFileSync(path.join(desktop,"filetools.js"),"utf8").replace(/^initFileTools\(\);/m,"")+"\nfileUI.job=job",ctx);
  const initial=ctx.pauseFiles();await ctx.pauseFiles();
  assert(button.disabled);finish();await initial;
  assert.deepEqual(calls,[["sftp.pause","first"]]);assert(job.paused&&!button.disabled);
  const old=ctx.pauseFiles();app.transfer="second";finish();await old;
  assert(job.paused);assert.equal(button.textContent,"继续");
  console.log("PASS repeated pause and late resume response");
}
trayChecks();
queueChecks().then(pauseChecks).catch(e=>{console.error(e);process.exitCode=1;});
