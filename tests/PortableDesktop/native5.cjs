"use strict";
// No real editor, login item, home directory, network or window is used.
const fs=require("node:fs"),os=require("node:os"),path=require("node:path"),vm=require("node:vm");
const assert=require("node:assert/strict");
const {EventEmitter}=require("node:events");
const source=fs.readFileSync(path.resolve(__dirname,"../../src/Desktop/native-tools.cjs"),"utf8");
async function verify(platform,root){
  const fake=path.join(root,"Editor"+(platform==="darwin"?".app":""));
  if(platform==="darwin")fs.mkdirSync(fake);else fs.writeFileSync(fake,"",{mode:0o700});
  let login=false,selection=null,opened=null,spawned,changed=false;
  const screen={getDisplayMatching:()=>({workArea:{x:0,y:0,width:900,height:700}})};
  const app={isPackaged:true,getPath:()=>root,getLoginItemSettings:()=>({openAtLogin:login}),setLoginItemSettings:p=>login=p.openAtLogin};
  const dialog={showOpenDialog:async()=>({filePaths:selection?[selection]:[]}),showSaveDialog:async()=>({filePath:selection})};
  const shell={openPath:async f=>{opened=f;return "";},showItemInFolder:f=>opened=f};
  const electron={app,dialog,screen,shell};
  const fakeSpawn=(file,args)=>{
    const child=new EventEmitter();child.unref=()=>{};spawned=[file,...args];
    queueMicrotask(()=>child.emit(platform==="darwin"?"exit":"spawn",0));
    return child;
  };
  const env={module:{exports:{}},process:{platform,execPath:"/opt/ApexShell/apexshell"},
    require:n=>n==="node:child_process"?{spawn:fakeSpawn}:require(n),setTimeout,clearTimeout,TextDecoder};
  vm.runInNewContext(source,env);
  const {localSettings,editors}=env.module.exports;
  const {tr,update,pickerTitle}=require("../../src/Desktop/native-language.cjs").nativeLanguage(app);
  const window=new EventEmitter(),local=localSettings(electron,tr);
  const run=(action,enabled)=>local.manage(window,action,enabled);
  window.isDestroyed=window.isFullScreen=window.isMinimized=window.isMaximized=()=>false;
  window.getNormalBounds=()=>({x:5200,y:40,width:1200,height:650});
  local.track(window);window.emit("close");
  assert.deepEqual({...localSettings(electron).bounds()},{x:0,y:40,width:900,height:650});
  selection=path.join(root,"downloads");fs.mkdirSync(selection);
  assert.equal((await run("choose")).downloads,selection);
  assert.equal(localSettings(electron).downloads(),selection);
  await run("open");assert.equal(opened,selection);
  assert.equal((await run("default")).downloads,root);
  assert.equal((await run("startup",true)).startup,true);
  assert.equal((await run("startup",false)).startup,false);
  if(platform==="linux"){
    const other=path.join(root,"autostart","apexshell.desktop");
    fs.writeFileSync(other,"fixture");
    await assert.rejects(run("startup",false));assert.equal(fs.readFileSync(other,"utf8"),"fixture");
  }
  selection=path.join(root,"migration.csv");
  await local.csv(window);assert.match(fs.readFileSync(selection,"utf8"),/^\ufeff名称,主机,端口,用户名,分组,协议\r\n/);
  await assert.rejects(local.csv(window));
  app.getLocale=()=>"de-DE";
  update({revision:6,unlocked:true,settings:{uiLanguage:"system"}});
  assert.equal(pickerTitle("saveBackup"),"Export encrypted backup");
  selection=path.join(root,"migration-en.csv");
  await local.csv(window);assert.match(fs.readFileSync(selection,"utf8"),/^\ufeffName,Host,Port,Username,Group,Protocol\r\n/);
  app.getLocale=()=>"zh-Hant-HK";assert.equal(pickerTitle("connectionFolder"),"選取設定資料夾");
  update({revision:7,unlocked:true,settings:{uiLanguage:"en"}});
  update({revision:6,unlocked:true,settings:{uiLanguage:"zh-CN"}});
  assert.equal(pickerTitle("sourceFolder"),"Choose a folder to upload");
  const bridge={request:async(method,args)=>{
    assert.equal(args.sessionId,"one");assert.equal(args.path,"/data/文档.txt");
    if(method==="sftp.openText")return {text:"before",documentId:"revision"};
    assert.equal(method,"sftp.saveText");assert.equal(args.documentId,"revision");assert.equal(args.text,"after");
    if(changed)throw Error("conflict");
  }};
  selection=fake;
  const editor=editors(electron,bridge),links=new Map([["one",{window}]]);
  const open=()=>editor.open(window,{sessionId:"one",path:"/data/文档.txt"},()=>true);
  const finish=token=>editor.finish(window,{token,action:"upload"},links);
  const {file,token}=await open();
  assert.equal(spawned.at(-1),file);assert.equal(fs.readFileSync(file,"utf8"),"before");
  await assert.rejects(editor.finish({}, {token,action:"upload"},links));
  fs.writeFileSync(file,"after");changed=true;
  await assert.rejects(finish(token),/conflict/);assert(fs.existsSync(file));
  changed=false;assert((await finish(token)).saved);assert(!fs.existsSync(file));
  const again=await open();links.clear();await assert.rejects(finish(again.token));
  await editor.finish(window,{token:again.token,action:"keep"},links);assert(fs.existsSync(again.file));
  console.log("PASS simulated "+platform+" bounds, preferences, startup ownership, CSV and external editor conflicts");
}
(async()=>{
  for(const platform of ["darwin","linux"]){
    const root=fs.mkdtempSync(path.join(os.tmpdir(),"apx-native-fixture-"));
    try{await verify(platform,root);}finally{fs.rmSync(root,{recursive:true,force:true});}
  }
})().catch(e=>{console.error(e);process.exitCode=1;});
