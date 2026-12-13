"use strict";
const {dialog}=require("electron");
const {createHash,randomUUID}=require("node:crypto");
const {constants,promises:fs}=require("node:fs");
const path=require("node:path");
const limit=8*1024*1024,drafts=new WeakMap();
const invalid="图片无法读取，请重新选择。";

// Check the encoded dimensions before handing a bitmap to Chromium's decoder.
// Only static PNG and JPEG are accepted. Neither file extensions nor MIME hints suffice.
function bitmap(data){
  if(data.length>limit||data.length<24)throw new Error(invalid);
  let width,height,type;
  if(data.subarray(0,8).equals(Buffer.from([137,80,78,71,13,10,26,10]))&&
      data.readUInt32BE(8)===13&&data.toString("latin1",12,16)==="IHDR"){
    width=data.readUInt32BE(16);height=data.readUInt32BE(20);
    for(let i=33;i+12<=data.length;i+=12+data.readUInt32BE(i)){
      const chunk=data.toString("latin1",i+4,i+8);
      if(chunk==="acTL")break;
      if(chunk==="IDAT"){type="png";break;}
    }
  }else if(data[0]===255&&data[1]===216){
    let i=2;
    while(i+4<data.length&&data[i]===255){
      while(data[i]===255)i++;
      const marker=data[i++];
      if(i+2>data.length||marker===0xda||marker===0xd9)break;
      const length=data.readUInt16BE(i);
      if(length<2||i+length>data.length)break;
      if([0xc0,0xc1,0xc2].includes(marker)&&length>=8){
        type="jpeg";height=data.readUInt16BE(i+3);width=data.readUInt16BE(i+5);break;
      }
      i+=length;
    }
  }
  if(!type||!width||!height||width>8192||height>8192||width*height>32*1024*1024)throw new Error(invalid);
  return "data:image/"+type+";base64,"+data.toString("base64");
}

async function readChoice(file){
  if(!path.isAbsolute(file)||/^[\\/]{2}/.test(file)||!/\.(?:png|jpe?g)$/i.test(file))throw new Error(invalid);
  const info=await fs.lstat(file);
  if(!info.isFile()||info.size>limit)throw new Error(invalid);
  const handle=await fs.open(file,constants.O_RDONLY|constants.O_NOFOLLOW|constants.O_NONBLOCK);
  try{
    const opened=await handle.stat();
    if(!opened.isFile()||opened.ino!==info.ino||opened.dev!==info.dev||opened.size!==info.size)throw new Error(invalid);
    const data=Buffer.alloc(info.size);
    let offset=0;
    while(offset<data.length){
      const {bytesRead}=await handle.read(data,offset,data.length-offset);
      if(!bytesRead)throw new Error(invalid);
      offset+=bytesRead;
    }
    return data;
  }finally{await handle.close();}
}

async function background(window,{action,workspaceId,backgroundId,token,expectedRevision},bridge,tr=s=>s){
  if(action==="discard")return drafts.get(window)?.delete(token)||false;
  if(action==="read"){
    const copy=await bridge.request("settings.background",{workspaceId,backgroundId});
    if(!copy)return null;
    if(typeof copy.data!=="string"||copy.data.length>Math.ceil(limit/3)*4)throw new Error(invalid);
    return {name:path.basename(copy.name),url:bitmap(Buffer.from(copy.data,"base64"))};
  }
  if(action!=="pick"||!Number.isSafeInteger(expectedRevision))throw new Error(invalid);
  const state=await bridge.request("workspace.state",{expectedRevision});
  if(!state.unlocked||state.id!==workspaceId)throw new Error(invalid);
  const result=await dialog.showOpenDialog(window,{title:tr("选择背景图片","Choose a background image","選取背景圖片"),properties:["openFile"],
    filters:[{name:"PNG / JPEG",extensions:["png","jpg","jpeg"]}]});
  const file=result.filePaths[0];
  if(result.canceled||!file)return null;
  try{
    const data=await readChoice(file),url=bitmap(data),key=randomUUID();
    const pending=drafts.get(window)||new Map();
    // Keep the previous preview until the replacement successfully decodes.
    if(pending.size>=2)pending.delete(pending.keys().next().value);
    pending.set(key,{path:file,digest:createHash("sha256").update(data).digest("hex").toUpperCase(),expectedRevision});
    drafts.set(window,pending);
    return {token:key,name:path.basename(file),url};
  }catch{throw new Error(invalid);}
}

async function save(window,args,bridge){
  const {backgroundToken,localBackground,...settings}=args;
  // Never forward caller-supplied paths, image bytes or another window's picker token.
  if(backgroundToken===null)settings.localBackground=null;
  else if(backgroundToken!==undefined){
    const item=drafts.get(window)?.get(backgroundToken);
    if(!item||item.expectedRevision!==settings.expectedRevision)throw new Error(invalid);
    settings.localBackground={path:item.path,digest:item.digest};
  }
  const state=await bridge.request("settings.save",settings);
  drafts.delete(window);
  return state;
}
module.exports={background,save};
