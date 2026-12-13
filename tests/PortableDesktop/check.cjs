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
let rdp=false,proxiedFile=null,rejectClient=false;
shell.openPath=async file=>{
  const text=fs.readFileSync(file,"utf16le");
  assert(!/password|demo-only|vless:\/\//i.test(text));
  if(rdp){
    const port=Number(text.match(/full address:s:127\.0\.0\.1:(\d+)\r/)[1]);
    assert(port>0&&port!==3389&&text.includes("server port:i:"+port));
    proxiedFile=file;
    return rejectClient?"no local client":"";
  }
  assert.match(text,/full address:s:127\.0\.0\.1:3389/);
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
  await ev("(async()=>{for(const id of [...app.tabs.keys()])await closeTab(id);return true;})()");
  await ev("document.querySelector('#rows tr').click();document.querySelector('#rows tr:nth-child(2)').dispatchEvent(new MouseEvent('click',{bubbles:true,ctrlKey:true}));void 0");
  await ev("document.querySelector('#rows tr').dispatchEvent(new MouseEvent('contextmenu',{bubbles:true}));void 0");
  await click("#context button");await modal("打开 2 条连接");await ok();
  await wait("!app.batchOpening&&app.tabs.size===2&&[...app.tabs.values()].every(t=>t.stage==='connected')");
  log("PASS Ctrl multi-selection and parallel opening of two real loopback sessions");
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
  const action=text=>ev("[...document.querySelectorAll('#fields button')].find(x=>x.textContent==="+JSON.stringify(text)+").click()");
  const fits=()=>ev("['fields','actions','form'].every(id=>$(id).scrollWidth<=$(id).clientWidth+1)&&$('actions').getBoundingClientRect().bottom<=innerHeight");
  await click("#nodes");await modal("VLESS 节点管理");
  await action("新增节点");await modal("新增 VLESS 节点");
  const fixtureId="00000000-0000-4000-8000-000000000003";
  await fill(["本地测试节点","仅用于回环测试","vless://"+fixtureId+"@127.0.0.1:32109?encryption=none&type=ws&security=tls&path=%2Fdemo&sni=example.invalid"]);
  await action("解析填入");
  await wait("document.querySelector('#fields .formPage input').value==='127.0.0.1'");
  assert(await fits());await shot("node-compact");
  await ok();await modal("VLESS 节点管理");
  assert.equal(await ev("app.state.nodes.length"),1);
  assert(!await ev("JSON.stringify(app.state).includes("+JSON.stringify(fixtureId)+")"));
  await action("编辑");await modal("编辑 VLESS 节点");
  assert(!await ev("[...document.querySelectorAll('#fields input')].some(x=>x.value.includes("+JSON.stringify(fixtureId)+"))"));
  await ev("document.querySelector('#fields input').value='共享节点';void 0");
  await ok();await modal("VLESS 节点管理");await ok();await closed();
  await ev("document.querySelector('#rows tr').click();document.querySelector('#rows tr:last-child').dispatchEvent(new MouseEvent('click',{bubbles:true,shiftKey:true}));void 0");
  assert.equal(await ev("selectedServers().length"),3);
  await ev("document.querySelector('#rows tr').dispatchEvent(new MouseEvent('contextmenu',{bubbles:true}));void 0");
  await click("#context button:nth-child(2)");await modal("批量设置 VLESS");
  assert.equal(await ev("document.querySelectorAll('.assignment input:checked').length"),3);
  assert(await fits());await shot("bulk-proxy");await ok();await modal("更改 3 条连接的代理");await ok();
  await wait("app.state.servers.every(s=>s.route==='vless')&&app.state.nodes[0].usage===3");
  assert.equal(await ev("app.state.servers.filter(s=>s.hasPassword).length"),2);
  w.setContentSize(1200,800);await shot("network");
  await click("#nodes");await modal("VLESS 节点管理");await shot("nodes");
  assert(await ev("[...document.querySelectorAll('#fields button')].find(c=>c.textContent==='删除').disabled"));
  await ok();await closed();
  log("PASS private link form, node edit, Shift select and mixed SSH/RDP assignment");
  await ev("void serverEditor(app.state.servers.find(s=>s.protocol==='ssh'&&s.hasPassword),null,1)");
  await modal("编辑连接");await wait("$('routeKind').value==='vless'");
  assert.equal(await ev("$('routeNode').value"),await ev("app.state.nodes[0].id"));
  await shot("routes");await action("隧道");await action("添加规则");await action("添加规则");
  const setRules=async remote=>ev("[...document.querySelectorAll('.mapping')].forEach((r,i)=>{let [p,h,d]=r.querySelectorAll('input');p.value=45432;h.value='127.0.0.1';d.value=5432;r.querySelector('select').value=i&&"+remote+"?'remote':'local';r.dispatchEvent(new Event('change',{bubbles:true}))})");
  await setRules(false);await ok();await wait("$('problem').textContent.includes('重复')");
  await setRules(true);assert(await ev("!$(\u0027problem\u0027).textContent"));await action("添加规则");await click(".mapping:last-child .icon");
  assert(await fits());await shot("tunnels");await ok();await closed();
  assert(await ev("app.state.servers.some(s=>s.forwards.length===2&&s.forwards[1].remote&&s.hasPassword)"));
  log("PASS proxy preselection, local and remote tunnel editor, duplicate and remove");
  const openDesktop=async()=>{
    await ev("void guard(()=>connect(app.state.servers.find(s=>s.protocol==='rdp')))()");
    await modal("打开远程桌面");await ok();await closed();
  };
  await openDesktop();await wait("!$('rdpRoutes').hidden");
  assert(fs.existsSync(proxiedFile));await click("#rdpRoutes");await modal("远程桌面代理");
  await action("停止");await modal("停止代理");await click("#actions .danger");await closed();await wait("$('rdpRoutes').hidden");
  assert(!fs.existsSync(proxiedFile));rejectClient=true;
  await openDesktop();await wait("$('toast').textContent.includes('文件关联')");
  assert.equal(await ev("api('rdp.list').then(r=>r.items.length)"),0);
  assert(!fs.existsSync(proxiedFile));
  log("PASS real local Xray process, RDP handoff stub, manual stop, missing associated client cleanup");
  await click("#batchRoute");await modal("批量设置 VLESS");await action("全选");
  await ev("document.querySelector('#fields select').value='direct';void 0");
  await ok();await modal("更改 3 条连接的代理");await click("#actions .danger");
  await wait("app.state.servers.every(s=>s.route==='direct')&&app.state.nodes[0].usage===0");
  assert(await ev("app.state.servers.some(s=>s.forwards.length===2)"));
  await click("#nodes");await modal("VLESS 节点管理");await action("删除");await modal("删除节点");
  await click("#actions .danger");await modal("VLESS 节点管理");await ok();await closed();
  assert.equal(await ev("app.state.nodes.length"),0);
  log("PASS clear node associations, retain rules, delete unused node");
  await ev("void serverEditor(app.state.servers.find(s=>s.protocol==='ssh'&&s.hasPassword))");
  await modal("编辑连接");await shot("server");
  await ev("[...document.querySelectorAll('#fields select')].find(c=>c.value==='utf-8').value='gb18030';void 0");
  await ok();await closed();assert(await ev("app.state.servers.some(s=>s.encoding==='gb18030')"));
  await ev("document.querySelector('#rows tr').click();document.querySelector('#rows tr:last-child').dispatchEvent(new MouseEvent('click',{bubbles:true,metaKey:true}));void 0");
  assert.equal(await ev("selectedServers().length"),2);
  await ev("document.querySelector('#rows tr').dispatchEvent(new MouseEvent('contextmenu',{bubbles:true}));void 0");
  await click("#context button:last-child");await modal("删除连接");await click("#actions .danger");await closed();
  await wait("app.state.trash.length===2&&app.state.servers.length===1");
  await click("#menu");await ev("[...document.querySelectorAll('#context button')].find(c=>c.textContent==='回收站').click()");
  await modal("回收站");await ev("document.querySelectorAll('.trashList input').forEach(c=>c.click())");
  await ok();await closed();
  assert(await ev("app.state.trash.length===0&&app.state.servers.length===3&&app.state.servers.filter(s=>s.hasPassword).length===2"));
  log("PASS terminal encoding, multi-selection, recycle and restore with saved identities");
  await ev("mutate('workspace.create',{name:'排队测试'}).then(()=>true)");
  const net=require("node:net"),held=[];
  let hold=true;
  const stall=net.createServer(socket=>{if(hold)held.push(socket);else socket.destroy();});
  await new Promise(resolve=>stall.listen(0,"127.0.0.1",resolve));
  const port=stall.address().port;
  const add=async(name,port,password)=>ev("mutate('server.save',"+JSON.stringify({name,host:"127.0.0.1",port,username:"demo",password})+").then(()=>true)");
  for(let i=0;i<6;i++)await add("排队 "+i,port);
  await ev("void openSelection(app.state.servers)");await modal("打开 6 条连接");await ok();await modal("SSH 登录");
  assert.equal(await ev("$('actions').firstChild.textContent"),"取消本批");await click("#actions button");
  await wait("!app.batchOpening&&!$('modal').open&&app.tabs.size===0");
  assert.equal(held.length,0);
  await ev("(async()=>{for(const {id} of app.state.servers)await mutate('server.save',{id,password:'local-test-only'});return true})()");
  await ev("void openSelection(app.state.servers)");await modal("打开 6 条连接");await ok();
  for(let i=0;i<100&&held.length<4;i++)await pause(30);
  assert.equal(held.length,4);assert.equal(await ev("app.tabs.size"),4);
  await click("#stopOpening");hold=false;held.forEach(s=>s.destroy());
  await wait("!app.batchOpening&&app.tabs.size===4");
  const closeTabs="(async()=>{for(const id of [...app.tabs.keys()])await closeTab(id);return true;})()";
  await ev(closeTabs);
  await add("在线演示站",servers[0].port,servers[0].password);
  await ev("void openSelection(app.state.servers.slice(-2))");await modal("打开 2 条连接");await ok();
  await modal("确认 SSH 主机指纹");
  assert.equal((await ev("document.querySelector('#fields code').textContent")).replace(/=+$/,""),servers[0].key.replace(/=+$/,""));
  await ok();await modal("部分连接未打开");
  assert(await ev("$('fields').textContent.includes('排队 5')&&!$('fields').textContent.includes('在线演示站')"));
  await ok();await closed();await ev(closeTabs);stall.close();
  log("PASS cancel queued password prompts, four-opening limit, stop remaining and mixed result summary");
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
