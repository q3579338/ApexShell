"use strict";
const commandBuffer={id:null,group:null,history:[],last:null,append:true,loaded:null,epoch:0};
function resetCommandDraft(){
  commandBuffer.resetKeys?.();
  Object.assign(commandBuffer,{id:null,group:null,history:[],last:null,append:true,loaded:null});commandBuffer.epoch++;
  setCommandSearch(false);
  $("manualCommand").value="";$("cmdReturn").checked=true;
  for(const id of ["sendSaved","sendManual"])$(id).querySelector("select").value="current";
}
function selectedCommand(){
  return app.state.commands.find(c=>c.id===commandBuffer.id&&c.groupId===commandBuffer.group);
}
function setCommandSearch(open){
  const input=$("commandSearch");
  input.hidden=!open;
  $("commandGroups").hidden=$("newCommandGroup").hidden=$("groupTools").hidden=open;
  $("findCommand").setAttribute("aria-expanded",open);
  if(open){input.focus();input.select();}
  else input.value="";
}
function focusCommand(){
  showDock("commands",false);$("manualCommand").focus();
}
const commonCommands=["cd","ls","pwd","cat","head","tail","less","mkdir","date","df","du","free","uptime",
  "systemctl","journalctl","find","grep","git","clear","exit","whoami","uname","history","echo","printf"];
function commandArgument(text,caret=text.length){
  let start=0,end=0,token="",quote="";
  while(end<text.length){
    const c=text[end];
    if(!quote&&(c===" "||c==="\t")){
      if(end>=caret)break;
      start=++end;token="";continue;
    }
    end++;
    if(c==="\\"&&quote!=="'"){if(end<text.length)token+=text[end++];continue;}
    if(quote){if(c===quote)quote="";else token+=c;continue;}
    if(c==="'"||c==='"'){quote=c;continue;}
    token+=c;
  }
  return {start,end,token};
}
function commandChoices(prefix,history,t){
  const matches=new Map(),query=prefix.toLowerCase();
  function add(text,saved=false){
    if(!text||/[\p{Cc}\u2028\u2029]/u.test(text)||!text.toLowerCase().startsWith(query))return;
    if(matches.size<25&&!matches.has(text))matches.set(text,{text,saved});
  }
  for(const text of history)add(text);
  for(const command of app.state.commands||[])add(command.text,true);
  for(const text of commonCommands)add(text);
  // Complete just the last argument, including partially quoted names. Only
  // the current listing is used. Tab never starts a remote command or request.
  if(matches.size<25&&t?.stage==="connected"&&t.dir&&t.listed&&!t.listing){
    const {start,token}=commandArgument(prefix);
    const base=token.slice(0,token.lastIndexOf("/")+1),name=token.slice(base.length);
    if((start||base)&&(!base||base==="./"||base===joinPath(t.dir,""))){
      for(const file of t.listed){
        if(matches.size===25)break;
        if(!file.name.startsWith(name)||/[\/\p{Cc}\u2028\u2029]|\{\{/u.test(file.name)||file.name==="."||file.name==="..")continue;
        if(file.name.startsWith(".")&&!name.startsWith(".")&&!t.browser?.hidden)continue;
        const path=(base||(file.name.startsWith("-")?"./":""))+file.name+(file.directory?"/":"");
        const text=prefix.slice(0,start)+quoteShellPath(path);
        if(!matches.has(text))matches.set(text,{text,saved:false});
      }
    }
  }
  return [...matches.values()];
}
function bindCommandInput(input,submit){
  const popup=el("div","commandChoices");
  popup.id="commandChoices";popup.hidden=true;popup.setAttribute("role","listbox");document.body.append(popup);
  input.setAttribute("aria-controls",popup.id);input.setAttribute("aria-autocomplete","list");
  let task,index=0,composing=false;
  function reset(){
    task=null;popup.hidden=true;popup.replaceChildren();input.removeAttribute("aria-activedescendant");
  }
  function selectChoice(i){
    const items=popup.children;
    index=(i+items.length)%items.length;
    for(const item of items)item.setAttribute("aria-selected",item===items[index]);
    input.setAttribute("aria-activedescendant",items[index].id);
    items[index].scrollIntoView({block:"nearest"});
  }
  function showChoices(state,history){
    const {text,caret,tab}=state;
    const {end}=commandArgument(text,caret);
    const choices=commandChoices(text.slice(0,end),history,tab);
    if(!choices.length){
      reset();notify(tr("没有匹配的命令或路径。","No matching commands or paths.","沒有符合的命令或路徑。"));return;
    }
    function accept(choice){
      if(task!==state||!state.valid())return reset();
      reset();
      input.setRangeText(choice.text,0,end,"end");
      commandBuffer.loaded=choice.saved&&input.value===choice.text?choice.text:null;
    }
    if(choices.length===1)return accept(choices[0]);
    choices.forEach((choice,i)=>{
      const item=hint(btn(choice.text,()=>accept(choice),"plain"),choice.text);
      item.id="commandChoice"+i;item.tabIndex=-1;item.setAttribute("role","option");
      item.onmousedown=e=>e.preventDefault();
      popup.append(item);
    });
    const rect=input.getBoundingClientRect();
    popup.setAttribute("aria-label",tr("命令和路径补全","Command and path suggestions","命令和路徑補全"));
    popup.hidden=false;
    popup.style.right=Math.max(4,innerWidth-rect.right)+"px";
    const above=rect.top>innerHeight-rect.bottom;
    popup.style.maxHeight=Math.max(48,Math.min(280,(above?rect.top:innerHeight-rect.bottom)-8))+"px";
    popup.style.top=(above?rect.top-popup.offsetHeight-2:rect.bottom+2)+"px";
    selectChoice(0);
  }
  function recall(state){
    if(!state.items?.length)return reset();
    state.position=Math.min(state.position,state.items.length-1);
    if(state.position<0){
      input.value=state.text;input.setSelectionRange(state.caret,state.caret);commandBuffer.loaded=state.loaded;reset();
    }else{
      input.value=state.items[state.position];input.setSelectionRange(input.value.length,input.value.length);
      commandBuffer.loaded=null;
    }
  }
  async function lookup(complete){
    reset();
    const {list,valid}=historyContext(),tab=currentTab(),text=input.value,caret=input.selectionStart;
    const state=task={complete,tab,text,caret,position:0,loaded:commandBuffer.loaded,
      valid:()=>valid()&&currentTab()===tab&&input===document.activeElement&&input.value===text&&
        input.selectionStart===caret&&input.selectionEnd===caret&&!composing};
    const result=await list(false).catch(()=>null);
    if(task!==state)return;
    if(!state.valid())return reset();
    state.items=result?.enabled?result.items:commandBuffer.history;
    if(complete)showChoices(state,state.items);
    else recall(state);
  }
  commandBuffer.resetKeys=reset;
  input.oncompositionstart=()=>{composing=true;reset();};
  input.oncompositionend=()=>{composing=false;reset();};
  input.oninput=input.onblur=reset;
  input.onpointerdown=()=>{if(task?.complete||!task?.items)reset();};
  input.onkeydown=guard(e=>{
    if(composing||e.isComposing||e.keyCode===229||e.defaultPrevented)return;
    const key=e.key,plain=!e.altKey&&!e.shiftKey&&!e.ctrlKey&&!e.metaKey;
    if(!popup.hidden){
      if(plain&&["Tab","Enter","ArrowDown","ArrowUp","Escape"].includes(key)){
        e.preventDefault();
        if(key==="Escape")reset();
        else if(key==="Tab"||key==="Enter")popup.children[index].click();
        else selectChoice(index+(key==="ArrowDown"?1:-1));
        return;
      }
      reset();
    }
    if(key==="Enter"&&(e.ctrlKey||e.metaKey)){e.preventDefault();reset();if(!e.repeat)submit.click();return;}
    if(key==="Escape"){reset();currentTab()?.term.focus();return;}
    if(!plain||input.selectionStart!==input.selectionEnd||/[\r\n]/.test(input.value))return;
    if(key==="Tab"){e.preventDefault();return lookup(true);}
    if(key!=="ArrowUp"&&key!=="ArrowDown")return;
    if(!task||task.complete||task.tab!==currentTab()){
      if(key==="ArrowUp"){e.preventDefault();return lookup(false);}
      return;
    }
    e.preventDefault();
    task.position+=key==="ArrowUp"?1:-1;
    if(task.items)recall(task);
    else if(task.position<0)reset();
  });
}
function configureCommands(){
  const search=field("","查找命令","search");
  search.id="commandSearch";search.hidden=true;
  function toggleSearch(){
    const open=search.hidden;
    setCommandSearch(open);
    if(!open){renderCommands();$("findCommand").focus();}
  }
  const find=btn("",toggleSearch,"icon","search");
  find.id="findCommand";find.setAttribute("aria-controls",search.id);find.setAttribute("aria-expanded",false);
  $("commandGroups").after(search,find);
  search.oninput=()=>{commandBuffer.id=null;renderCommands();};
  $("commands").addEventListener("keydown",e=>{
    if(e.isComposing||e.keyCode===229||e.defaultPrevented)return;
    if((e.ctrlKey||e.metaKey)&&!e.altKey&&!e.shiftKey&&e.key.toLowerCase()==="f"||
       e.key==="Escape"&&!search.hidden&&e.target!==$("manualCommand")){
      e.preventDefault();if(!e.repeat)toggleSearch();
    }
    if(e.repeat&&e.key==="Enter"&&e.target.closest("button"))e.preventDefault();
  });
  function configureBar(id,left){
    const scope=select([["current","当前会话"],["all","全部会话"]],"current");
    scope.setAttribute("aria-label",left?"快捷命令发送范围":"编辑器发送范围");
    const submit=btn("发送",async e=>{
      if(e.detail>1)return;
      const saved=selectedCommand();
      if(left&&!saved)throw new Error("请先选中快捷命令。可用右键选中。");
      const text=left?saved.text:$("manualCommand").value;
      submit.disabled=true;
      try{await deliverCommand(text,left?saved.appendReturn:commandBuffer.append,scope.value==="all",!left&&text!==commandBuffer.loaded);}
      finally{submit.disabled=false;}
    });
    $(id).append(el("span","","发送到"),scope,submit);
    if(!left)bindCommandInput($("manualCommand"),submit);
  }
  configureBar("sendSaved",true);configureBar("sendManual",false);
  const enter=check("回车",true);
  enter.title="发送时追加回车";enter.firstChild.id="cmdReturn";
  enter.firstChild.onchange=e=>commandBuffer.append=e.target.checked;
  $("sendManual").firstElementChild.replaceWith(enter);
  bind("cmdHistory",commandHistory);
  bind("groupTools",e=>{
    const group=app.state.commandGroups.find(g=>g.id===app.commandGroup);
    menu(e,[["folderPlus","新建分组",newCommandGroup],...(group?[["edit","重命名",()=>renameCommandGroup(group)],
      ["trash","删除空分组",async()=>{
        const expectedRevision=app.state.revision;
        if(await ask("删除空分组","删除「"+group.name+"」？","删除",true))await mutate("commandGroup.delete",{id:group.id,expectedRevision});
      }]]:[])]);
  });
  bind("cmdTools",e=>menu(e,[
    ["edit","载入所选命令到编辑器",()=>loadCommand(selectedCommand())],
    ["plus","另存为快捷命令",()=>editCommand({text:$("manualCommand").value,appendReturn:commandBuffer.append})],
    ["command",(commandBuffer.append?"✓ ":"")+"发送时追加回车",()=>$("cmdReturn").click()],
    ["grid","对比上次群发回显",()=>showComparison(commandBuffer.last)],null,
    ["trash","清空编辑器",()=>{commandBuffer.resetKeys();$("manualCommand").value="";commandBuffer.loaded=null;focusCommand();}],
    ["settings","工作区命令历史",configureCommandHistory],
    ["trash","清空命令历史",clearCommandHistory]
  ]));
}
async function loadCommand(c){
  if(!c)throw new Error("请先选中命令。");
  const input=$("manualCommand");
  if(input.value&&input.value!==c.text&&!await ask("载入命令","用这条命令替换当前编辑内容？","载入"))return;
  if(c.appendReturn!=null)$("cmdReturn").checked=commandBuffer.append=c.appendReturn;
  commandBuffer.resetKeys();input.value=c.text;commandBuffer.loaded=c.id?input.value:null;focusCommand();
}
function historyContext(){
  const workspaceId=app.state.id,epoch=commandBuffer.epoch;
  const valid=()=>app.state?.unlocked&&app.state.id===workspaceId&&epoch===commandBuffer.epoch;
  const list=async(statusOnly=true)=>{
    try{return await api("commandHistory.list",{workspaceId,statusOnly});}
    catch{throw new Error(uiText("工作区命令历史不可用，原文件已保留。"));}
  };
  return {workspaceId,valid,list};
}
async function configureCommandHistory(){
  const {workspaceId,valid,list}=historyContext(),{enabled,version}=await list();
  const message=enabled?["停止后仅在当前窗口临时记录，已保存的历史仍保留，重新开启后可查看。"]:[
    "开启后，所有窗口共用加密历史，重启后仍可查看，导出备份也会包含历史。",
    "只保存手工发送成功且追加回车的单行命令，最多 500 条，每条最多 2048 个字符。参数模板和空白开头的命令不保存。",
    "手工输入的命令可能包含敏感信息。开启后也能看到已有的 Windows 命令历史。"
  ];
  const result=await modal("工作区命令历史",message.map(s=>paragraph(uiText(s),"")),enabled?"停止保存":"开启保存",
    ()=>valid()?api("commandHistory.toggle",{workspaceId,version,enabled:!enabled,confirmed:true}):null,{safe:true,valid});
  if(!result||!valid())return;
  commandBuffer.resetKeys();commandBuffer.history=[];commandBuffer.epoch++;
  notify(uiText(result.enabled?"已开启工作区命令历史。":"已停止保存工作区命令历史。"));
}
async function clearCommandHistory(){
  const {workspaceId,valid,list}=historyContext(),state=await list().catch(()=>null);
  if(!valid())return;
  if(state?.configured){
    const result=await modal("清空命令历史",[paragraph(uiText("清空本窗口和工作区已保存的历史？其他窗口的临时记录和已导出的备份不受影响。"),"")],
      "清空",()=>valid()?api("commandHistory.clear",{workspaceId,version:state.version,confirmed:true}):null,{danger:true,safe:true,valid});
    if(!result||!valid())return;
  }
  commandBuffer.resetKeys();commandBuffer.history=[];commandBuffer.epoch++;
  notify(uiText(state?.configured?"已清空工作区命令历史。":"已清空本窗口的命令历史。"));
}
async function commandHistory(){
  const {valid,list}=historyContext(),state=await list(false).catch(()=>null);
  if(!valid())return;
  const history=state?.enabled?state.items:commandBuffer.history;
  if(!history.length){notify(uiText(state?"还没有发送过手动命令。":"工作区命令历史不可用，原文件已保留。"));return;}
  let finish;
  const filter=field("","查找命令","search"),entries=el("div","historyEntries");
  const draw=()=>entries.replaceChildren(...history.filter(text=>text.toLowerCase().includes(filter.value.toLowerCase()))
    .map(text=>btn(text,()=>finish(text),"plain")));
  filter.oninput=draw;draw();
  const note=state?.enabled?"跨窗口和重启后保留，点击命令载入编辑器。":"仅本窗口本次使用期间保留，点击命令载入编辑器。";
  const text=await modal("命令历史",[filter,entries,paragraph(note)],"关闭",()=>null,
    {wide:true,only:true,valid,ready:f=>finish=f});
  if(text&&valid())await loadCommand({text});
}
const commandLimit=1<<20;
function commandEnding(enter){
  return enter?tr("末尾带回车。","Ends with Enter.","末尾帶回車。"):
    tr("末尾不追加回车。","No Enter at the end.","末尾不附加回車。");
}
function commandTooLong(){
  return tr("命令过长，请缩短命令或参数。","Shorten the command or its parameters.","命令過長，請縮短命令或參數。");
}
function validateCommand(raw){
  if(!raw?.trim())throw new Error(tr("请输入要发送的命令。","Enter a command.","請輸入要傳送的命令。"));
  if(/[\x00-\x08\x0b\x0c\x0e-\x1f\x7f-\x9f]/u.test(raw))
    throw new Error(tr("命令中含有不支持的控制字符。","The command contains unsupported control characters.","命令中含有不支援的控制字元。"));
  if(raw.length>commandLimit)throw new Error(commandTooLong());
}
function outgoingCommand(command,append,all){
  let text=command.replace(/\r\n|[\n\u2028\u2029]/gu,"\r");
  if(append&&!text.endsWith("\r"))text+="\r";
  // The renderer's broadcast IPC accepts at most 128 KiB of base64.
  if(text.length>commandLimit||all&&new TextEncoder().encode(text).length>96*1024)throw new Error(commandTooLong());
  return text;
}
async function commandParameters(text,append=true,all=false,valid){
  const pattern=/\{\{参数[:：]([^{}=\r\n]{1,64})(?:=([^{}\r\n]*))?\}\}/gu;
  const fields=new Map(),slots=[];
  for(const m of text.matchAll(pattern)){
    const [,name,preset]=m;
    if(!fields.has(name))fields.set(name,{input:field()});
    const entry=fields.get(name);
    if(preset!==undefined)entry.preset=entry.preset===undefined||entry.preset===preset?preset:"";
    slots.push({start:m.index,token:m[0],input:entry.input});
  }
  if(!slots.length)return text;
  const preview=el("code","sendPreview"),ending=el("span","hint"),error=el("p","inlineError");
  error.setAttribute("role","status");
  const required=tr("请填写全部参数。","Fill in all parameters.","請填寫全部參數。");
  const singleLine=tr("参数须为单行，不能包含控制字符。","Use one line per parameter without control characters.","參數須為單行，不能包含控制字元。");
  const invalid=value=>/[\p{Cc}\u2028\u2029]/u.test(value);
  let confirm;
  const rejected=new Set();
  function update(){
    let message="",result="",offset=0;
    for(const {input} of fields.values()){
      const issue=rejected.has(input)||invalid(input.value)?singleLine:!input.value.trim()?required:"";
      input.setAttribute("aria-invalid",!!issue);
      if(issue)message=issue;
    }
    // Expand only the original slots and stop before allocating a repeated large value.
    for(const {start,token,input} of slots){
      const value=input.value.trim()?input.value:token;
      if(result.length+start-offset+value.length>commandLimit){message=commandTooLong();result=null;break;}
      result+=text.slice(offset,start)+value;offset=start+token.length;
    }
    ending.textContent="";
    if(result!==null){
      result+=text.slice(offset);
      try{ending.textContent=commandEnding(outgoingCommand(result,append,all).endsWith("\r"));}
      catch(e){message=e.message;result=null;}
    }
    preview.textContent=result??"";error.textContent=message;
    if(confirm)confirm.disabled=!!message;
    return message?null:result;
  }
  const labels=[];
  for(const [name,{input,preset}] of fields){
    input.value=preset??"";input.spellcheck=false;input.oninput=()=>{rejected.delete(input);update();};
    // A single-line HTML input silently flattens pasted newlines. Reject the paste before that happens.
    input.onpaste=input.ondrop=e=>{
      const data=(e.clipboardData||e.dataTransfer)?.getData("text/plain");
      if(!data||invalid(data)){e.preventDefault();rejected.add(input);update();}
    };
    input.onkeydown=e=>{
      if(e.key!=="Enter"||e.isComposing||e.keyCode===229)return;
      e.preventDefault();
      const next=labels[labels.indexOf(input.parentNode)+1]?.lastElementChild;
      if(!e.repeat)(next||confirm).focus();
    };
    const row=label(name,input);row.className="commandParameter";labels.push(row);
  }
  return modal("确认命令参数",[...labels,paragraph("参数按原文替换。请核对下面的命令和引号。"),ending,preview,error],
    all?tr("核对发送目标","Review recipients","核對傳送目標"):"确认发送",()=>{
      const value=update();if(value===null)throw new Error(error.textContent);return value;
    },{wide:true,valid,ready:()=>{
      confirm=$("actions").lastElementChild;
      confirm.onkeydown=e=>{if(e.repeat&&e.key==="Enter")e.preventDefault();};
      update();
      const first=labels.find(row=>!row.lastElementChild.value.trim())||labels[0];
      queueMicrotask(()=>{if(first.isConnected){first.lastElementChild.focus();first.lastElementChild.select();}});
    }});
}
async function deliverCommand(raw,append,all,manual=false){
  if(commandBuffer.sending)return;
  commandBuffer.sending=true;
  try{return await sendCommandDraft(raw,append,all,manual);}
  finally{commandBuffer.sending=false;}
}
async function sendCommandDraft(raw,append,all,manual){
  validateCommand(raw);
  const t=currentTab(),workspace=app.state.id,epoch=commandBuffer.epoch;
  const valid=()=>app.state?.unlocked&&workspace===app.state.id&&epoch===commandBuffer.epoch;
  const active=()=>valid()&&t&&t===currentTab()&&t.stage==="connected"&&!t.moving&&!t.closing&&!t.zmodem;
  if(!active())throw new Error(tr("请选择已连接的 SSH 会话。","Select a connected SSH session.","請選擇已連線的 SSH 工作階段。"));
  // Snapshot all recipients before the first prompt. New connections never join a pending broadcast.
  const targets=all?await api("app.liveTargets"):null;
  if(!active()||all&&!targets.some(item=>item.here&&item.id===t.id))return;
  const command=await commandParameters(raw,append,all,active);
  if(command===null||!active())return;
  const text=outgoingCommand(command,append,all);
  const eligible=manual&&append&&raw.length<=2048&&!/^\s|[\x00-\x1f\x7f-\x9f\u2028\u2029]/u.test(raw);
  const context=eligible?historyContext():null;
  // Check consent before sending. A concurrent clear, stop or lock invalidates the returned version.
  const pending=context?.list().catch(()=>null);
  if(!all){
    noteShellInput(t,text);
    await api("session.input",{sessionId:t.id,data:base64(text)});
    if(active())t.term.focus();
  }else if(!await sendToMany(command,text,targets,active,valid))return;
  if(!context)return;
  const state=await pending;
  if(!context.valid())return;
  if(!state?.enabled){
    // Keep the original draft only in this window. Never retain substituted parameter values.
    commandBuffer.history=[raw,...commandBuffer.history.filter(item=>item!==raw)].slice(0,80);
    if(!state)notify(uiText("工作区命令历史不可用，原文件已保留。"));
    return;
  }
  if(raw!==command||raw.includes("{{"))return;
  const result=await api("commandHistory.record",{workspaceId:workspace,version:state.version,source:"editor",
    text:raw,appendReturn:true,sent:true}).catch(()=>null);
  if(!result?.saved&&context.valid())notify(uiText("命令已发送，但本次未能保存到工作区历史。"));
}
async function sendToMany(command,text,targets,active,valid){
  const others=check("包含其他窗口的会话"),compare=check("对比本次回显（采集发送后约 3 秒的输出）"),list=el("div","targets"),
    count=el("b"),rows=targets.map((t,index)=>{
      const name="W"+t.windowId+" / "+(index+1)+" · "+t.server.name+"　"+t.server.username+"@"+endpoint(t.server);
      return {t:{...t,name},c:check(name,true)};
    });
  compare.title=tr("仅采集本次终端输出，不重复执行命令。","Reads terminal output without running the command again.","僅收集本次終端機輸出，不會重複執行命令。");
  const selected=()=>rows.filter(r=>!r.c.hidden&&r.c.firstChild.checked).map(r=>r.t);
  function update(){
    rows.forEach(r=>r.c.hidden=!r.t.here&&!others.firstChild.checked);
    count.textContent="已选 "+selected().length+" / "+rows.filter(r=>!r.c.hidden).length+" 个会话";
  }
  others.hidden=!targets.some(item=>!item.here);others.onchange=update;list.onchange=update;
  list.append(...rows.map(r=>r.c));update();
  const toggle=()=>{const enabled=selected().length===0;for(const {c} of rows)if(!c.hidden)c.firstChild.checked=enabled;update();};
  const chosen=await modal("确认群发",[el("code","sendPreview",command),paragraph(commandEnding(text.endsWith("\r"))),others,
    el("div","bar",count,el("span","fill"),btn("全选 / 清空",toggle,"plain")),list,compare],
    "确认发送",()=>{
      const items=selected();if(!items.length)throw new Error(tr("请勾选目标会话。","Select at least one session.","請勾選目標工作階段。"));
      return {items,compare:compare.firstChild.checked};
    },{wide:true,safe:true,valid:active});
  if(!chosen||!active())return false;
  if(chosen.compare)status(tr("正在采集本次群发回显…","Collecting broadcast output…","正在收集本次群發輸出…"));
  const marks=new Map();
  for(const target of chosen.items)if(target.here){
    const tab=app.tabs.get(target.id);
    noteShellInput(tab,text);
    const mark=chosen.compare&&markCommandEcho(tab);
    if(mark)marks.set(target.id,mark);
  }
  try{return await broadcastReviewed(chosen,command,text,valid,marks);}
  finally{for(const mark of marks.values())mark.marker.dispose();}
}
async function broadcastReviewed(chosen,command,text,valid,marks){
  let result;
  try{
    result=await api("app.broadcast",{sessionIds:chosen.items.map(t=>t.id),sessionStamps:chosen.items.map(t=>t.stamp),
      data:base64(text),compare:chosen.compare});
  }finally{if(valid())tabDetails();}
  const release=()=>result.echoToken&&api("app.echo",{token:result.echoToken,close:true}).catch(()=>{});
  if(!valid()){await release();return false;}
  if(chosen.compare){
    const samples=new Map(result.samples.map(s=>[s.sessionId,s]));
    const failures=new Map(result.failures.map(f=>[f.sessionId,f.error]));
    commandBuffer.last=chosen.items.map(t=>({
      sessionId:t.id,stamp:t.stamp,name:t.name,...commandEcho(samples.get(t.id),failures.get(t.id),command)
    }));
    const pending=commandBuffer.last.filter(s=>(result.echoToken||marks.has(s.sessionId))&&["live","empty"].includes(s.state));
    try{
      await showComparison(commandBuffer.last,pending.length?async()=>{
        const fresh=result.echoToken?new Map((await api("app.echo",{token:result.echoToken})).map(s=>[s.sessionId,s])):null;
        if(!valid())return;
        for(const item of pending){
          if(!["live","empty"].includes(item.state))continue;
          const sample=fresh?.get(item.sessionId),mark=marks.get(item.sessionId);
          if(fresh&&(!sample||sample.stale)){item.state="stale";continue;}
          const next=mark?readCommandEcho(item.sessionId,mark,command):sample&&commandEcho(sample,null,command);
          if(next)Object.assign(item,next);
          else item.state="stale";
        }
      }:null);
    }finally{await release();}
  }else if(result.failures.length){
    const name=id=>chosen.items.find(t=>t.id===id)?.name||"";
    await modal("部分命令未发送",[paragraph(result.failures.map(f=>name(f.sessionId)+"　"+f.error).join("\n"),"")],"关闭",()=>true,{only:true,valid});
  }else notify(tr("已发送到 "+result.sent+" 个会话。","Sent to "+result.sent+" sessions.","已傳送至 "+result.sent+" 個工作階段。"));
  return result.sent>0&&!result.failures.length;
}
// A marker exists only while the first comparison is open. No background transcript is kept.
function markCommandEcho(tab){
  const shell=tab?.browser?.shell,buffer=tab?.term.buffer?.active;
  if(!shell||shell.writes.length||buffer?.type!=="normal")return;
  const row=buffer.getLine(buffer.baseY+buffer.cursorY);
  if(!row||row.isWrapped||row.translateToString(true,buffer.cursorX).trim())return;
  const marker=tab.term.registerMarker(0);
  // The broadcast's session.inputSent event advances the shell epoch once.
  if(marker)return {marker,epoch:shell.epoch+1,prefix:row.translateToString(false,0,buffer.cursorX)};
}
function readCommandEcho(id,{marker,epoch,prefix},command){
  const tab=app.tabs.get(id),shell=tab?.browser?.shell,buffer=tab?.term.buffer?.active;
  if(marker.isDisposed||tab?.stage!=="connected"||tab.moving||tab.closing||tab.zmodem||
    buffer?.type!=="normal"||shell?.epoch!==epoch)return;
  const end=buffer.baseY+buffer.cursorY;
  let text="",truncated=false;
  for(let i=marker.line;i<=end;i++){
    const row=buffer.getLine(i);
    if(!row)return;
    const value=row.translateToString(!buffer.getLine(i+1)?.isWrapped);
    if(i===marker.line){
      if(!value.startsWith(prefix))return;
      text=value.slice(prefix.length);
    }else text+=(row.isWrapped?"":"\n")+value;
    if(text.length>16384||i-marker.line>=2000){truncated=true;break;}
  }
  const bytes=new TextEncoder().encode(text);
  if(bytes.length>16384){truncated=true;text=new TextDecoder().decode(bytes.subarray(0,16384));}
  return commandEcho({text,truncated},null,command,prefix);
}
function commandEcho(sample,failure,command,prefix=""){
  if(failure)return {state:"skipped",text:failure};
  if(!sample)return {state:"missing",text:""};
  const lines=sample.text.replace(/\x1b(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1b]*(?:\x07|\x1b\\))/g,"")
    .replace(/\r+\n?/g,"\n").split("\n");
  // Group only completed-looking output. Preserve indentation and never infer success from a prompt.
  const prompt=!sample.truncated&&lines.length>1&&(prefix.trim()&&lines.at(-1).trimEnd()===prefix.trimEnd()||
    /^(?:\([^()\r\n]{1,80}\)\s*)?[\w.-]+@[^:\s]+:[^\r\n]*[#$]\s*$/.test(lines.at(-1)));
  if(prompt)lines.pop();
  if(command&&command.length<=2048&&lines[0]===command)lines.shift();
  const text=lines.join("\n");
  return {text,state:sample.truncated?"partial":prompt?"prompt":text?"live":"empty"};
}
function showComparison(samples,refresh){
  if(!samples?.length){notify(tr("群发时勾选「对比本次回显」后可查看。","Select Compare output when sending to all sessions.","群發時勾選「比較本次輸出」後可檢視。"));return;}
  let close;
  const {valid}=historyContext(),list=el("div","commandEchoList"),controls=[];
  const draw=()=>list.replaceChildren(...comparisonRows(samples,valid,()=>close(true)));
  if(refresh)controls.push(btn(tr("刷新回显","Refresh output","重新整理輸出"),async e=>{
    if(!valid())return;
    const button=e.currentTarget;button.disabled=true;
    try{await refresh();if(valid()&&list.isConnected)draw();}finally{button.disabled=false;}
  },"","refresh"),paragraph(tr("两分钟内可刷新各窗口未结束的回显，不会重发命令。再次输入后保留上次结果。",
    "Refresh unfinished output across windows for two minutes without resending. New input ends collection for that session.",
    "兩分鐘內可重新整理各視窗未結束的輸出，不會重送命令。再次輸入後保留上次結果。")));
  draw();
  return modal("群发回显对比",[...controls,list],"关闭",()=>true,{wide:true,only:true,valid,ready:finish=>close=finish});
}
function comparisonRows(samples,valid,close){
  const groups=new Map(),other=[];
  for(const item of samples){
    if(item.state!=="prompt"){other.push(item);continue;}
    if(!groups.has(item.text))groups.set(item.text,[]);
    groups.get(item.text).push(item);
  }
  const labels={
    skipped:tr("未发送","Not sent","未傳送"),missing:tr("回显不可用","Unavailable","輸出無法使用"),
    live:tr("未识别结束","No prompt detected","未辨識結束"),empty:tr("暂未收到输出","No output yet","尚未收到輸出"),
    partial:tr("仅部分回显","Partial output","僅部分輸出"),
    stale:tr("无法继续读取，保留上次回显","No longer available · previous output","無法繼續讀取，保留上次輸出")
  };
  const summary=tr("共 "+samples.length+" 个会话，"+groups.size+" 组回显，"+other.length+" 个未分组。",
    samples.length+" sessions · "+groups.size+" groups · "+other.length+" ungrouped",
    "共 "+samples.length+" 個工作階段，"+groups.size+" 組輸出，"+other.length+" 個未分組。");
  const body=[el("b","",summary),paragraph(tr("只对已识别提示符的输出分组。提示符不代表执行成功。点击会话可跳转。",
    "Only output ending in a recognized prompt is grouped. A prompt does not imply success. Select a session to open it.",
    "僅對已辨識提示字元的輸出分組。提示字元不代表執行成功。按一下工作階段可跳轉。"))];
  function section(title,rows){
    const panel=el("section","commandEcho",el("b","",title)),problem=el("p","inlineError");
    for(const {name,sessionId,stamp} of rows){
      const jump=btn(name,async()=>{
        if(!valid())return;
        try{await api("app.focusSession",{sessionId,stamp});if(panel.isConnected)close(true);}
        catch(e){problem.textContent=e.message;}
      },"plain","right");
      panel.append(jump);
    }
    panel.append(problem);
    if(rows[0].text)panel.append(el("code","sendPreview",rows[0].text));
    body.push(panel);
  }
  [...groups.values()].sort((a,b)=>b.length-a.length).forEach((rows,i)=>
    section(tr("第 "+(i+1)+" 组","Group "+(i+1),"第 "+(i+1)+" 組")+" · "+rows.length,rows));
  for(const item of other)section(labels[item.state],[item]);
  return body;
}
function renderCommands(){
  const s=app.state,options=$("commandGroups"),grid=$("shortcuts");
  const search=$("commandSearch"),query=search.value.trim().toLowerCase(),find=$("findCommand");
  search.placeholder=tr("搜索全部命令","Search all commands","搜尋全部命令");
  search.setAttribute("aria-label",search.placeholder);
  find.title=search.hidden?search.placeholder+(app.platform==="darwin"?" (⌘ F)":" (Ctrl F)"):uiText("关闭")+" (Esc)";
  find.setAttribute("aria-label",find.title);
  find.replaceChildren(icon(search.hidden?"search":"x"));
  options.replaceChildren();grid.replaceChildren();
  if(s.commandError){commandBuffer.id=null;grid.append(paragraph(s.commandError));return;}
  for(const group of s.commandGroups)options.add(new Option(group.name,group.id));
  if(!s.commandGroups.length)options.add(new Option("我的命令","personal"));
  if([...options.options].some(o=>o.value===app.commandGroup))options.value=app.commandGroup;
  app.commandGroup=options.value;
  const matches=s.commands.filter(c=>query?c.name.toLowerCase().includes(query)||c.text.toLowerCase().includes(query):c.groupId===app.commandGroup);
  const selected=selectedCommand();
  if(!matches.includes(selected))commandBuffer.id=null;
  grid.oncontextmenu=e=>{
    commandBuffer.id=null;grid.querySelector(".selected")?.classList.remove("selected");
    menu(e,[["plus","添加命令…",()=>editCommand()],["folderPlus","新建文件夹…",newCommandGroup]]);
  };
  const groups=new Map(s.commandGroups.map(g=>[g.id,g.name]));
  for(const c of matches){
    const selectItem=()=>{
      commandBuffer.id=c.id;commandBuffer.group=c.groupId;
      grid.querySelector(".selected")?.classList.remove("selected");item.classList.add("selected");
    };
    const title=query?c.name+" · "+(groups.get(c.groupId)||""):c.name;
    const run=btn(title,e=>{
      if(e.detail>1)return;
      selectItem();return deliverCommand(c.text,c.appendReturn,false);
    },"plain");
    run.title=title;
    const actions=e=>{
      e.stopPropagation();selectItem();
      menu(e,[["plus","添加命令…",()=>editCommand({groupId:c.groupId})],["file","复制命令",()=>api("app.copy",{text:c.text})],
        ["edit","编辑",()=>editCommand(c)],["command","载入编辑器",()=>loadCommand(c)],["trash","删除",async()=>{
          const expectedRevision=app.state.revision;
          if(await ask("删除快捷命令","确定删除「"+c.name+"」？","删除",true))
            await mutate("command.delete",{id:c.id,groupId:c.groupId,expectedRevision});
        }],null,["folderPlus","新建文件夹…",newCommandGroup],["folder","移动到…",()=>moveCommand(c)]]);
    };
    const manage=hint(btn("",actions,"icon","settings"),uiText("管理命令"));
    manage.setAttribute("aria-label",manage.title+" · "+title);
    const item=el("div","bar"+(selected===c?" selected":""),run,manage);
    item.oncontextmenu=actions;grid.append(item);
  }
  if(!grid.childElementCount)grid.append(paragraph(query?tr("没有匹配的命令","No matching commands","沒有符合的命令"):uiText("这个分组还没有快捷命令。")));
}
async function editCommand(c={}){
  const name=field(c.name),text=el("textarea","commandSource"),checkReturn=check("发送时追加回车",c.appendReturn!==false);
  const groupId=c.groupId||app.commandGroup;
  text.value=c.text||"";text.spellcheck=false;text.wrap="off";
  text.onkeydown=e=>{
    if(e.key==="Tab"&&!e.shiftKey&&!e.ctrlKey&&!e.metaKey&&!e.altKey&&!e.isComposing){
      e.preventDefault();text.setRangeText("\t",text.selectionStart,text.selectionEnd,"end");
    }
  };
  const help=tr("用 {{参数:名称}} 或 {{参数:环境=demo}} 设置参数，发送前可修改并预览。",
    "Use {{参数:name}} or {{参数:env=demo}}. Review and edit values before sending.",
    "使用 {{参数:名稱}} 或 {{参数:環境=demo}} 設定參數，傳送前可修改並預覽。");
  const saved=await modal(c.id?"编辑快捷命令":"添加快捷命令",[label("名称",name),label("命令",text),checkReturn,paragraph(help)],"保存",()=>{
    validateCommand(text.value);
    return mutate("command.save",{id:c.id,groupId,name:name.value,text:text.value,appendReturn:checkReturn.firstChild.checked});
  },{wide:true});
  if(saved&&app.state===saved){
    setCommandSearch(false);app.commandGroup=commandBuffer.group=groupId;
    commandBuffer.id=c.id||saved.commands.at(-1)?.id;renderCommands();
    $("shortcuts").querySelector(".selected")?.scrollIntoView({block:"nearest"});
  }
}
async function moveCommand(c){
  const items=app.state.commandGroups.filter(g=>g.id!==c.groupId);
  if(!items.length)throw new Error("请先新建一个命令分组。");
  const to=select(items.map(g=>[g.id,g.name]));
  await modal("移动命令",[label("目标分组",to)],"移动",()=>mutate("command.save",{id:c.id,originalGroupId:c.groupId,groupId:to.value}));
}
async function renameCommandGroup(g){
  const name=field(g?.name);
  const result=await modal(g?"重命名命令分组":"新建命令分组",[label("名称",name)],g?"保存":"创建",()=>mutate("commandGroup.save",{id:g?.id,name:name.value}));
  if(result&&!g){setCommandSearch(false);app.commandGroup=result.commandGroups.at(-1)?.id;renderCommands();}
}
function newCommandGroup(){return renameCommandGroup();}
