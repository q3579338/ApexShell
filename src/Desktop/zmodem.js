"use strict";

function renderZModem(t){
  let cancel=$("cancelZModem");
  if(!cancel){
    cancel=btn("取消 ZMODEM",async()=>{
      const active=currentTab(),requestId=active?.zmodem?.requestId;
      if(requestId)await api("session.zCancel",{sessionId:active.id,requestId});
    },"","stop");
    cancel.id="cancelZModem";cancel.style.fontSize="12px";cancel.style.minHeight="23px";cancel.style.padding="2px 6px";
    $("sessionCount").before(cancel);
  }
  const p=t?.zmodem;
  cancel.hidden=!p;
  if(!p)return;
  const progress=p.state==="waiting"?"等待远端文件信息":p.state==="choose"?"等待选择文件":
    (p.upload?"上传 ":"下载 ")+p.name+"　"+formatSize(p.bytes)+" / "+formatSize(p.size);
  cancel.title="取消 ZMODEM · "+progress;
  if(!app.transfer)status("ZMODEM　"+progress);
}

function clearZModem(t){
  const previous=t.zmodem;
  t.zmodem=null;
  previous?.dismiss?.();
  if(currentTab()===t)renderZModem(t);
}

async function zModemEvent(t,p){
  if(t.stage!=="connected"||t.closing)return;
  if(p.state==="waiting"){
    t.zmodem=p;
    if(currentTab()===t)renderZModem(t);
    return;
  }
  if(p.state==="choose"){
    const pending=t.zmodem={...p};
    if(currentTab()===t)renderZModem(t);
    const {sessionId,requestId,upload}=p;
    const live=()=>t.zmodem===pending&&t.stage==="connected"&&!t.closing;
    const kind=upload?"zUpload":"zDownload";
    let accepted=false;
    try{
      const ok=await modal(upload?"ZMODEM · 上传文件":"ZMODEM · 保存文件",[
        paragraph(t.server.name+"　"+t.server.username+"@"+endpoint(t.server),""),
        upload?null:paragraph(p.name+"　"+formatSize(p.size),""),
        paragraph(upload?"确认刚在这个会话中执行了 rz 后，再选择要发送的本机文件，可多选。":
          "确认刚在这个会话中执行了 sz 后，再选择新的保存位置。已有文件不会被覆盖。"),
        paragraph("单个文件须小于 4 GiB。未发起传输时请取消。")
      ],upload?"选择文件":"选择保存位置",()=>true,{safe:true,valid:live,ready:finish=>{pending.dismiss=()=>finish(null);}});
      pending.dismiss=null;
      if(!ok||!live())return;
      const file=await api("app.pick",{kind,sessionId,requestId,name:p.name,multiple:upload});
      if(!file||upload&&!file.length||!live())return;
      await api("session."+kind,{sessionId,requestId,...(upload?{fileTokens:file.map(f=>f.token)}:{fileToken:file.token})});
      accepted=true;
    }finally{
      if(!accepted&&live())await api("session.zCancel",{sessionId,requestId}).catch(()=>{});
    }
    return;
  }
  if(p.requestId!==t.zmodem?.requestId)return;
  if(p.state==="transferring"){
    t.zmodem=p;
    if(currentTab()===t)renderZModem(t);
    return;
  }
  clearZModem(t);
  const detail=p.state==="done"?"已传输 "+p.completed+" 个文件。":p.state==="skipped"?"已传输 "+p.completed+" 个文件，远端跳过了部分文件。":
    p.state==="cancelled"?"传输已取消。":"传输失败，请检查文件、权限和连接。";
  const message="ZMODEM · "+t.server.name+"　"+detail;
  if(currentTab()===t&&!app.transfer)status(message);
  notify(message);
}
