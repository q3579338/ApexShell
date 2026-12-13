"use strict";
function quoteShellPath(path){return "'"+path.replaceAll("'","'\\''")+"'";}
function usableDirectory(path){
  return typeof path==="string"&&path.startsWith("/")&&path.length<8192&&!/[\p{Cc}\u2028\u2029]/u.test(path);
}
function activeFileTab(t){
  return !!t&&t===currentTab()&&t.stage==="connected"&&!t.moving&&!t.closing&&app.state?.unlocked;
}
function resetShellPrompt(state){
  state.epoch++;state.ready=state.report=null;
}
function leaveDirectorySync(t){
  const state=t?.browser?.shell;
  if(state)resetShellPrompt(state);
}
// All input sources, including command buttons and other windows, invalidate
// the old prompt immediately. Never keep terminal input or its contents.
function noteShellInput(t,text,revision){
  const state=t?.browser?.shell;
  if(!state)return;
  resetShellPrompt(state);
  state.typing=typeof text!=="string"||!/[\r\n\x03]$/u.test(text);
  if(Number.isSafeInteger(revision))state.broadcast=revision;
}
function promptLine(t){
  const screen=t.term.buffer.active;
  if(screen.type!=="normal"||screen.viewportY!==screen.baseY)return null;
  const row=screen.getLine(screen.baseY+screen.cursorY);
  if(!row||row.isWrapped||row.translateToString(true,screen.cursorX).trim())return null;
  const line=row.translateToString(false,0,screen.cursorX);
  if(/password|passphrase|passcode|\bpin\b|verification code|密码|密碼|口令|验证码|驗證碼|(?:^|\s)\d{1,3}%\s*$/iu.test(line))return null;
  // A prompt may arrive in multiple writes. Only the same, unfinished line
  // can complete a recent marker. null identifies a screen we must reject.
  return /[$#%❯➜]\s*$/u.test(line)?line:"";
}
// xterm parses writes asynchronously. Match each report to the input epoch
// at arrival, not the epoch when the OSC handler eventually runs.
function beginShellOutput(t,bytes,seq){
  const state=fileView(t).shell;
  const frame={epoch:state.epoch};
  state.outputSeq=seq;
  state.writes.push(frame);
  const modeOnly=bytes?.length===8&&String.fromCharCode(...bytes)==="\x1b[?2004h";
  if(!modeOnly)state.ready=null;
  return ()=>{
    state.writes.shift();
    if(frame.epoch!==state.epoch||state.typing||state.composing||t.zmodem||t.stage==="closed"||t.closing||t.moving||app.tabs.get(t.id)!==t)return;
    const line=promptLine(t);
    if(!line){
      state.ready=null;
      if(line===null||state.report&&Date.now()-state.report.at>1000)state.report=null;
      return;
    }
    if(modeOnly&&state.ready?.line===line)return;
    const report=state.report;
    state.report=null;
    const marked=report&&Date.now()-report.at<=1000&&report.path===t.browser.lastDirectory;
    state.ready={line,path:marked?report.path:null};
  };
}
function watchFileDirectory(t){
  const view=fileView(t),state=view.shell={epoch:0,writes:[],broadcast:0,outputSeq:0,twoWay:false};
  t.term.onLineFeed(()=>{state.report=null;});
  t.pane.addEventListener("compositionstart",()=>{state.composing=true;noteShellInput(t);},true);
  t.pane.addEventListener("compositionend",()=>{state.composing=false;},true);
  function receive(path,host){
    if(!usableDirectory(path))return;
    view.lastDirectory=absoluteDir(path);
    if(!view.follow)return;
    if(state.twoWay&&host===state.host&&state.host&&t.term.buffer.active.type==="normal"&&state.writes[0]?.epoch===state.epoch&&
        !state.typing&&!state.composing&&!t.zmodem){
      state.report={path:view.lastDirectory,at:Date.now()};
    }
    view.pending=view.lastDirectory===t.dir?null:view.lastDirectory;
    clearTimeout(view.timer);
    view.timer=setTimeout(()=>{
      if(view.pending&&activeFileTab(t)&&!$("modal").open&&!t.listing)renderFiles();
    },120);
  }
  t.term.parser.registerOscHandler(7,value=>{
    const match=/^file:\/\/([^/]*)(\/.*)$/u.exec(value);
    if(match)try{
      const raw=/^apexshell(?:-[\da-f-]{36})?\.local$/u.test(match[1]);
      receive(raw?match[2]:decodeURIComponent(match[2]),match[1]);
    }catch{}
    return true;
  });
  t.term.parser.registerOscHandler(1337,value=>{
    if(value.startsWith("CurrentDir="))receive(value.slice(11));
    return true;
  });
}
function stopDirectorySync(t){
  const state=fileView(t).shell;
  resetShellPrompt(state);state.twoWay=false;state.host=null;
  if(activeFileTab(t))renderFileTools(t);
}
function toggleFileFollow(t){
  const view=fileView(t);view.follow=!view.follow;
  if(!view.follow)stopDirectorySync(t);
  view.pending=view.follow&&view.lastDirectory!==t.dir?view.lastDirectory:null;
  renderFiles();scheduleLayout();
  notify(view.follow?tr("跟随终端已开启。需要 Shell 报告目录，可从更多菜单启用。","Following terminal folders. Enable shell reports from More if needed.","已開啟跟隨終端機。可從更多選單啟用 Shell 目錄回報。"):
    tr("文件面板已独立浏览。","Browsing folders independently.","檔案面板已獨立瀏覽。"));
}
function shellCanReceive(t,ready){
  const state=t.browser.shell;
  return !!ready&&activeFileTab(t)&&!t.zmodem&&!t.changing&&!state.typing&&!state.composing&&Number.isSafeInteger(state.outputSeq)&&
    !state.writes.length&&state.ready===ready&&promptLine(t)===ready.line&&document.hasFocus()&&
    !$("modal").open&&app.dock==="files"&&!$("dock").classList.contains("closed");
}
async function sendDirectoryCommand(t,command){
  const text=command+"\r",state=t.browser.shell;
  noteShellInput(t,text);
  await api("session.input",{sessionId:t.id,data:base64(text),expectedBroadcast:state.broadcast,expectedOutput:state.outputSeq});
}
// Only explicit navigation enters this function. Refresh, restoration,
// terminal reports and transfer callbacks call listFiles directly.
async function browseDirectory(t,path,cursor){
  if(!activeFileTab(t))return;
  const view=fileView(t),state=view.shell,ready=state.ready;
  const sync=view.follow&&state.twoWay,eligible=sync&&ready?.path&&shellCanReceive(t,ready);
  if(!await listFiles(t,path,cursor))return;
  if(!sync||!state.twoWay||!view.follow||!activeFileTab(t)||ready?.path===t.dir)return true;
  if(!eligible||!shellCanReceive(t,ready)||!usableDirectory(t.dir)||view.pending||t.listing){
    notify(tr("终端未确认空闲，仅切换了文件目录。","Only the file panel moved. No idle prompt was confirmed.","終端機未確認閒置，僅切換了檔案目錄。"));
    return true;
  }
  try{await sendDirectoryCommand(t," builtin cd -- "+quoteShellPath(t.dir));}
  catch(error){if(activeFileTab(t))notify(error.message);}
  return true;
}
function folderReportCommand(host){
  // Keep the current Bash prompt command (including array elements) and the
  // preceding exit status. Zsh registers the same named hook only once.
  return ' _apex_pwd() { local _apex_status=$?; case "$PWD" in *[[:cntrl:]]*) ;; *) '+
    'printf \'\\033]7;file://'+host+'%s\\007\' "$PWD";; esac; if [ -n "${BASH_VERSION-}" ]; then return "$_apex_status"; fi; }; '+
    'if [ -n "${BASH_VERSION-}" ]; then case "${PROMPT_COMMAND-}" in *_apex_pwd*) ;; *) PROMPT_COMMAND="_apex_pwd; ${PROMPT_COMMAND-}" ;; esac; '+
    'elif [ -n "${ZSH_VERSION-}" ]; then autoload -Uz add-zsh-hook && add-zsh-hook precmd _apex_pwd; '+
    'else printf "%s\\n" "Path sync requires Bash or Zsh"; fi';
}
async function enableFolderReport(t,twoWay=false){
  if(!activeFileTab(t))return;
  const view=fileView(t),state=view.shell,ready=state.ready,epoch=state.epoch;
  const host="apexshell-"+crypto.randomUUID()+".local",command=folderReportCommand(host);
  const title=twoWay?tr("启用双向目录同步","Enable two-way folder sync","啟用雙向目錄同步"):
    tr("启用当前 Shell 的目录报告","Enable folder reports","啟用目前 Shell 的目錄回報");
  const confirm=check(tr("已确认当前是空闲的 Bash 或 Zsh 提示符，没有待提交的输入。","I see an idle Bash or Zsh prompt with no pending input.","已確認目前是閒置的 Bash 或 Zsh 提示字元，沒有待送出的輸入。"));
  const choice=await modal(title,[paragraph(t.server.name,""),
    paragraph(tr("下方命令只在当前 Shell 报告目录，不修改配置文件。也可复制后在空闲提示符手动执行。","The command reports folders for this shell only. It leaves configuration files unchanged. You can also copy and run it at an idle prompt.","下方命令只在目前 Shell 回報目錄，不修改設定檔。也可複製後在閒置提示字元手動執行。"),""),
    twoWay?paragraph(tr("在文件面板切换目录时，只有识别到本标签的空闲提示符，才会发送 cd 命令。","Changing folders in Files sends cd only at a recognized idle prompt in this tab.","在檔案面板切換目錄時，只有辨識到本分頁的閒置提示字元，才會傳送 cd 命令。"),""):null,
    el("code","sendPreview",command),confirm],tr("确认并启用","Confirm and enable","確認並啟用"),mode=>{
      if(mode==="alt")return "copy";
      if(!confirm.firstChild.checked||!ready||state.ready!==ready||state.typing||state.composing||t.zmodem||state.writes.length||promptLine(t)!==ready.line)
        throw new Error(tr("请先确认空闲提示符。如果无法识别，请选择复制命令。","Confirm an idle prompt first. If it cannot be recognized, copy the command instead.","請先確認閒置提示字元。如果無法辨識，請選擇複製命令。"));
      return "send";
    },{wide:true,safe:true,valid:()=>activeFileTab(t),alternative:tr("复制命令","Copy command","複製命令")});
  if(!choice||!activeFileTab(t))return;
  if(choice==="copy")await api("app.copy",{text:command});
  if(!activeFileTab(t)||epoch!==state.epoch||choice==="send"&&!shellCanReceive(t,ready)){
    notify(tr("会话状态已变，未启用同步。","Session state changed. Sync was not enabled.","工作階段狀態已變，未啟用同步。"));return;
  }
  const previousFollow=view.follow;
  resetShellPrompt(state);state.host=host;state.twoWay=twoWay;view.follow=true;
  if(choice==="send"){
    try{await sendDirectoryCommand(t,command);}
    catch(error){
      if(state.host===host){view.follow=previousFollow;stopDirectorySync(t);}
      throw error;
    }
  }
  if(!activeFileTab(t))return;
  renderFiles();scheduleLayout();
  notify(choice==="copy"?tr("已复制，在当前 Bash 或 Zsh 空闲提示符粘贴并执行。","Copied. Paste and run it at an idle Bash or Zsh prompt in this tab.","已複製，請在目前 Bash 或 Zsh 閒置提示字元貼上並執行。"):
    tr("已发送，等待 Bash 或 Zsh 报告目录。","Command sent. Waiting for a Bash or Zsh folder report.","已傳送，正在等候 Bash 或 Zsh 回報目錄。"));
}
