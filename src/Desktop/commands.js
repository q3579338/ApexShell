"use strict";
const commandBuffer={id:null,history:[],last:null,append:true,loaded:null,epoch:0};
function resetCommandDraft(){
  commandBuffer.resetKeys?.();
  Object.assign(commandBuffer,{id:null,history:[],last:null,append:true,loaded:null});commandBuffer.epoch++;
  $("manualCommand").value="";$("cmdReturn").checked=true;
  for(const id of ["sendSaved","sendManual"])$(id).querySelector("select").value="current";
}
function selectedCommand(){
  return app.state.commands.find(c=>c.id===commandBuffer.id&&c.groupId===app.commandGroup);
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
    if(key==="Enter"&&(e.ctrlKey||e.metaKey)){e.preventDefault();reset();submit.click();return;}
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
  function configureBar(id,left){
    const scope=select([["current","当前会话"],["all","全部会话"]],"current");
    scope.setAttribute("aria-label",left?"快捷命令发送范围":"编辑器发送范围");
    const submit=btn("发送",async()=>{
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
        if(await ask("删除空分组","删除「"+group.name+"」？","删除",true))await mutate("commandGroup.delete",{id:group.id});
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
async function commandParameters(text){
  const pattern=/\{\{参数[:：]([^{}=\r\n]{1,64})(?:=([^{}\r\n]*))?\}\}/gu;
  const values=new Map();
  for(const m of text.matchAll(pattern))if(!values.has(m[1]))values.set(m[1],field(m[2]));
  if(!values.size)return text;
  const preview=el("code","sendPreview");
  const update=()=>preview.textContent=text.replace(pattern,(_,name)=>values.get(name).value);
  for(const f of values.values())f.oninput=update;update();
  return modal("确认命令参数",[...[...values].map(([k,v])=>label(k,v)),paragraph("参数按原文替换。请核对下面的命令和引号。"),preview],
    "继续",()=>preview.textContent,{wide:true});
}
async function deliverCommand(raw,append,all,manual=false){
  if(!raw?.trim())throw new Error("请输入要发送的命令。");
  const t=currentTab(),workspace=app.state.id;
  const command=await commandParameters(raw);
  if(command===null||workspace!==app.state.id)return;
  const text=command.replace(/\r?\n/g,"\r")+(append?"\r":"");
  if(!all&&(!t||t!==currentTab()||t.stage!=="connected"))throw new Error("请选择已连接的 SSH 会话。");
  const eligible=manual&&append&&raw.length<=2048&&!/^\s|[\x00-\x1f\x7f-\x9f\u2028\u2029]/u.test(raw);
  const context=eligible?historyContext():null;
  // Check consent before sending. A concurrent clear, stop or lock invalidates the returned version.
  const pending=context?.list().catch(()=>null);
  if(!all){
    noteShellInput(t,text);
    await api("session.input",{sessionId:t.id,data:base64(text)});
    t.term.focus();
  }else if(!await sendToMany(command,text))return;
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
async function sendToMany(command,text){
  const targets=await api("app.targets");
  if(!targets.length)throw new Error("没有在线的 SSH 会话。");
  const others=check("包含其他窗口的会话"),compare=check("对比本次回显（采集发送后约 3 秒的输出）"),list=el("div","targets"),
    count=el("b"),rows=targets.map(t=>({t,c:check((t.here?"本窗口":"窗口 "+t.windowId)+"　"+t.name,true)}));
  const selected=()=>rows.filter(r=>!r.c.hidden&&r.c.firstChild.checked).map(r=>r.t);
  function update(){
    rows.forEach(r=>r.c.hidden=!r.t.here&&!others.firstChild.checked);count.textContent="已选择 "+selected().length+" 个会话";
  }
  others.hidden=!targets.some(item=>!item.here);others.onchange=update;list.onchange=update;
  list.append(...rows.map(r=>r.c));update();
  const toggle=()=>{const enabled=selected().length===0;for(const {c} of rows)if(!c.hidden)c.firstChild.checked=enabled;update();};
  const chosen=await modal("确认群发",[el("code","sendPreview",command),others,el("div","bar",count,el("span","fill"),btn("全选 / 清空",toggle,"plain")),list,compare],
    "确认发送",()=>{
      const items=selected();if(!items.length)throw new Error("请勾选目标会话。");
      return {items,compare:compare.firstChild.checked};
    },{wide:true,safe:true});
  if(!chosen)return false;
  const workspace=app.state.id;
  if(chosen.compare)status("正在采集本次群发回显…");
  for(const target of chosen.items)if(target.here)noteShellInput(app.tabs.get(target.id),text);
  const result=await api("app.broadcast",{sessionIds:chosen.items.map(t=>t.id),data:base64(text),compare:chosen.compare});
  if(workspace!==app.state.id)return false;
  const name=id=>chosen.items.find(t=>t.id===id)?.name||"已关闭";
  tabDetails();
  if(result.failures.length)await modal("部分命令未发送",[paragraph(result.failures.map(f=>name(f.sessionId)+"　"+f.error).join("\n"),"")],"关闭",()=>true,{only:true});
  else notify("已发送到 "+result.sent+" 个会话。");
  if(chosen.compare){
    const samples=result.samples.filter(s=>!result.failures.some(f=>f.sessionId===s.sessionId));
    commandBuffer.last=samples.map(s=>({...s,name:name(s.sessionId)}));
    await showComparison(commandBuffer.last);
  }
  return result.sent>0&&!result.failures.length;
}
function showComparison(samples){
  if(!samples?.length){notify("群发时勾选「对比本次回显」后可查看。");return;}
  const groups=new Map();
  for(const item of samples){
    const value=item.text.replace(/\x1b(?:\[[0-?]*[ -/]*[@-~]|\][^\x07]*\x07)/g,"").replace(/\r+\n?/g,"\n").trim()+(item.truncated?"\n… 仅显示前 16 KB":"");
    if(!groups.has(value))groups.set(value,[]);
    groups.get(value).push(item.name);
  }
  return modal("群发回显对比",[paragraph("按短时间内收到的终端文本分组，未收到输出不代表命令失败。"),
    ...[...groups].flatMap(([value,names])=>[el("b","",names.join("、")),el("code","sendPreview",value||"暂未收到输出")])],"关闭",()=>true,{wide:true,only:true});
}
function renderCommands(){
  const s=app.state,options=$("commandGroups"),grid=$("shortcuts");
  options.replaceChildren();grid.replaceChildren();
  if(s.commandError){grid.append(paragraph(s.commandError));return;}
  for(const group of s.commandGroups)options.add(new Option(group.name,group.id));
  if(!s.commandGroups.length)options.add(new Option("我的命令","personal"));
  if([...options.options].some(o=>o.value===app.commandGroup))options.value=app.commandGroup;
  app.commandGroup=options.value;
  if(!selectedCommand())commandBuffer.id=null;
  grid.oncontextmenu=e=>menu(e,[["plus","添加命令…",()=>editCommand()],["folderPlus","新建文件夹…",newCommandGroup]]);
  for(const c of s.commands.filter(c=>c.groupId===app.commandGroup)){
    const selectItem=()=>{
      commandBuffer.id=c.id;grid.querySelector(".selected")?.classList.remove("selected");item.classList.add("selected");
    };
    const run=btn(c.name,e=>{
      if(e.detail>1)return;
      selectItem();return deliverCommand(c.text,c.appendReturn,false);
    },"plain");
    const actions=e=>{
      e.stopPropagation();selectItem();
      menu(e,[["plus","添加命令…",()=>editCommand()],["file","复制命令",()=>api("app.copy",{text:c.text})],
        ["edit","编辑",()=>editCommand(c)],["command","载入编辑器",()=>loadCommand(c)],["trash","删除",async()=>{
          if(await ask("删除快捷命令","确定删除「"+c.name+"」？","删除",true))
            await mutate("command.delete",{id:c.id,groupId:c.groupId});
        }],null,["folderPlus","新建文件夹…",newCommandGroup],["folder","移动到…",()=>moveCommand(c)]]);
    };
    const item=el("div","bar"+(commandBuffer.id===c.id?" selected":""),run,hint(btn("",actions,"icon","settings"),"管理命令"));
    item.oncontextmenu=actions;grid.append(item);
  }
  if(!grid.childElementCount)grid.append(paragraph("这个分组还没有快捷命令。"));
}
async function editCommand(c={}){
  const name=field(c.name),text=el("textarea"),checkReturn=check("发送时追加回车",c.appendReturn!==false);
  text.value=c.text||"";
  await modal(c.id?"编辑快捷命令":"添加快捷命令",[label("名称",name),label("命令",text),checkReturn,paragraph("可使用 {{参数:环境=demo}}，发送前会提示确认。")],"保存",()=>
    mutate("command.save",{id:c.id,groupId:c.groupId||app.commandGroup,name:name.value,text:text.value,appendReturn:checkReturn.firstChild.checked}));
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
  if(result&&!g){app.commandGroup=result.commandGroups.at(-1)?.id;renderCommands();}
}
function newCommandGroup(){return renameCommandGroup();}
