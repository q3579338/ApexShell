"use strict";
// Test-only entry, run from a fresh application directory on a private Windows desktop.
const {app,BrowserWindow,dialog,shell}=require("electron");
const fs=require("node:fs"),path=require("node:path"),assert=require("node:assert/strict");
const {spawn}=require("node:child_process");
const {createInterface}=require("node:readline");
const {setTimeout:pause}=require("node:timers/promises");
const out=__dirname,root=path.resolve(out,"../.."),fixtures=[];
if(!/^portable-ui-run-[a-f0-9]+$/.test(path.basename(out)) ||
  !process.argv.some(p=>/^SshWorkbenchTest-[a-f0-9]+$/.test(p)))process.exit(3);
const log=line=>fs.appendFileSync(path.join(out,"ui-check.log"),line+"\n");
const profile=path.join(out,"profile");
fs.mkdirSync(profile);
app.setPath("userData",profile);
app.setPath("sessionData",profile);
app.commandLine.appendSwitch("mute-audio");
app.disableHardwareAcceleration();
BrowserWindow.prototype.show=BrowserWindow.prototype.showInactive;
function exit(code){
  for(const child of fixtures)child.stdin.end();
  app.exit(code);
}
function fail(error){
  log("FAIL "+error.stack);
  exit(1);
}
process.on("uncaughtException",fail);
process.on("unhandledRejection",fail);
const backup=path.join(out,"transfer.apexbak"),local=path.join(out,"文档.txt");
fs.writeFileSync(local,"SFTP loopback only");
dialog.showOpenDialog=async(_,options)=>({filePaths:[options.title.includes("备份")?backup:local]});
dialog.showSaveDialog=async(_,options)=>({filePath:options.title.includes("备份")?backup:path.join(out,"received.txt")});
let rdp=false;
shell.openPath=async file=>{
  const text=fs.readFileSync(file,"utf16le");
  assert.match(text,/full address:s:127\.0\.0\.1:3389/);
  assert(!/password|demo-only/i.test(text));
  rdp=true;return "";
};
function fixture(){
  const child=spawn("python",["-B","-u",path.join(root,"tests/UiCheck/fixture.py")],
    {windowsHide:true,stdio:["pipe","pipe","ignore"]});
  fixtures.push(child);
  return new Promise((resolve,reject)=>{
    child.on("exit",()=>reject(new Error("Loopback fixture unavailable")));
    createInterface({input:child.stdout}).once("line",line=>{
      const [port,key,password]=line.split(" ");
      resolve({port:Number(port),key,password});
    });
  });
}
async function test(w){
  const wc=w.webContents;
  const ev=source=>wc.executeJavaScript(source);
  const errors=[];
  wc.on("console-message",(_,details)=>{if(details?.level==="error")errors.push(details.message);});
  const wait=async expr=>{
    for(let i=0;i<190;i++){
      if(await ev("Boolean("+expr+")"))return;
      await pause(55);
    }
    const why=await ev("[$('welcomeBody').innerText,$('problem').textContent,$('toast').textContent,$('status').textContent,$('fileMessage').textContent].join(' ')");
    throw new Error("Timeout "+expr+" "+why+" "+errors.join(" "));
  };
  const shot=async name=>{
    await pause(220);
    fs.writeFileSync(path.join(out,name+".png"),(await wc.capturePage()).toPNG());
  };
  const click=selector=>ev("document.querySelector("+JSON.stringify(selector)+").click()");
  const ok=()=>click("#actions .primary");
  const modal=title=>wait('$("modal").open&&$("modal").querySelector("h2").textContent==='+JSON.stringify(title));
  const closed=()=>wait('!$("modal").open');
  const fill=values=>ev("[...document.querySelectorAll('#fields input')].forEach((c,i)=>{const v="+JSON.stringify(values)+"[i];if(v!=null)c.value=v;})");
  await wait('document.querySelector("#welcomeBody button")&&app.state&&!app.state.workspaces.length');
  await shot("start");
  await click("#welcomeBody button:last-child");await modal("新建工作区");
  await ok();await wait('app.state.unlocked&&!$("modal").open');
  log("PASS isolated empty workspace creation");
  const servers=await Promise.all([fixture(),fixture()]);
  for(const [i,s] of servers.entries()){
    await click("#newServer");await modal("新建连接");
    await fill([i?"测试站二":"测试站一","127.0.0.1",s.port,"demo",s.password]);
    await ok();await closed();
  }
  await ev("mutate('server.save',{name:'远程桌面',host:'127.0.0.1',username:'demo',protocol:'rdp',password:'demo-only'}).then(()=>true)");
  await shot("connections");
  await ev("void connect(app.state.servers.find(s=>s.protocol==='rdp'))");
  await modal("打开远程桌面");await ok();await closed();
  for(let i=0;i<40&&!rdp;i++)await pause(30);
  assert(rdp);log("PASS RDP local handoff stub without password");
  for(const s of servers){
    await ev("void connect(app.state.servers.find(s=>s.port==="+s.port+"))");
    await modal("确认 SSH 主机指纹");
    const actual=await ev("document.querySelector('#fields code').textContent");
    assert.equal(actual.replace(/=+$/,""),s.key.replace(/=+$/,""));
    await ok();await wait('currentTab()?.stage==="connected"&&currentTab()?.listed?.length===2');
  }
  log("PASS two real loopback SSH terminals and SFTP directories");
  await click("#cmdTab");await click("#newCommand");await modal("添加快捷命令");
  await fill(["回环检查"]);
  await ev("document.querySelector('#fields textarea').value='fixture-check';void 0");
  await ok();await closed();
  await click("#shortcuts button");
  await wait("Array.from({length:currentTab().term.rows},(_,i)=>currentTab().term.buffer.active.getLine(i)?.translateToString()).join('').includes('input-received')");
  await click("#filesTab");await shot("ssh");
  await click("#batch");await modal("多机上传");
  assert.equal(await ev("document.querySelectorAll('.targets input').length"),2);
  await ev("document.querySelectorAll('.targets input').forEach(c=>c.click())");
  assert.equal(await ev("document.querySelector('#fields b').textContent"),"已选 2 / 2 个会话");
  await shot("targets");await ok();await modal("向 2 个会话上传");await ok();
  await modal("上传完成 2 / 2");await shot("done");await ok();await closed();
  await wait("[...app.tabs.values()].every(t=>t.listed?.some(f=>f.name==='文档.txt'))");
  await click("#batch");await modal("多机上传");
  await click("#fields .bar button");
  assert.equal(await ev("document.querySelector('#fields b').textContent"),"已选 2 / 2 个会话");
  await ok();await modal("向 2 个会话上传");await ok();
  await modal("上传完成 0 / 2");
  assert.match(await ev("document.querySelector('#fields b').textContent"),/跳过 2/);
  await ok();await closed();
  await ev("download(currentTab(),currentTab().listed.find(f=>f.name==='文档.txt')).then(()=>true)");
  assert.deepEqual(fs.readFileSync(path.join(out,"received.txt")),fs.readFileSync(local));
  log("PASS quick command, batch upload and byte-exact download");
  w.setContentSize(841,570);
  await pause(300);await shot("compact");
  assert(await ev("document.documentElement.scrollWidth<=innerWidth && document.documentElement.scrollHeight<=innerHeight"));
  const stale=await ev("(async()=>{const t=currentTab();await mutate('server.save',{id:t.server.id,port:22});try{await connect(t.server);}catch(e){return e.message.includes('更改');}return false})()");
  assert(stale);log("PASS stale target cannot be duplicated");
  await ev("(async()=>{for(const id of [...app.tabs.keys()])await closeTab(id);return true;})()");
  await click("#export");await modal("导出加密备份");
  await fill(["example-backup","example-backup"]);await ok();await closed();
  assert(fs.statSync(backup).size>64);
  await click("#import");await modal("导入加密备份");await fill(["example-backup"]);await ok();
  await modal("确认导入");await shot("restore");await ok();await closed();
  await wait("app.state.workspaces.length===2 && app.state.servers.length===3 && app.state.commands.length===1");
  assert.equal(await ev("app.state.servers.filter(s=>s.hasPassword).length"),2);
  log("PASS small window, encrypted backup, preview, restore, source preserved");
  assert.deepEqual(errors,[]);
  log("PASS Electron desktop workflow");
  w.close();
}
app.on("browser-window-created",(_,w)=>{
  w.webContents.once("did-finish-load",()=>test(w).catch(fail));
});
app.on("will-quit",()=>{for(const child of fixtures)child.stdin.end();});
log("Starting isolated Electron test");
require(path.join(root,"artifacts/portable-publish/app/main.cjs"));
