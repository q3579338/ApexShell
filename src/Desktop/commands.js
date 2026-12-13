"use strict";
const commandBuffer={id:null,history:[],last:null,append:true};
function resetCommandDraft(){
  Object.assign(commandBuffer,{id:null,history:[],last:null,append:true});
  $("manualCommand").value="";$("cmdReturn").checked=true;
  for(const id of ["sendSaved","sendManual"])$(id).querySelector("select").value="current";
}
function selectedCommand(){
  return app.state.commands.find(c=>c.id===commandBuffer.id&&c.groupId===app.commandGroup);
}
function focusCommand(){
  showDock("commands",false);$("manualCommand").focus();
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
      try{await deliverCommand(text,left?saved.appendReturn:commandBuffer.append,scope.value==="all",!left);}
      finally{submit.disabled=false;}
    });
    $(id).append(el("span","","发送到"),scope,submit);
    if(!left)$("manualCommand").onkeydown=e=>{
      if(e.key==="Enter"&&(e.ctrlKey||e.metaKey)){e.preventDefault();submit.click();}
      if(e.key==="Escape")currentTab()?.term.focus();
    };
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
    ["trash","清空编辑器",()=>{$("manualCommand").value="";focusCommand();}],
    ["trash","清空命令历史",()=>{commandBuffer.history=[];notify("已清空本窗口的命令历史。");}]
  ]));
}
async function loadCommand(c){
  if(!c)throw new Error("请先选中命令。");
  const input=$("manualCommand");
  if(input.value&&input.value!==c.text&&!await ask("载入命令","用这条命令替换当前编辑内容？","载入"))return;
  if(c.appendReturn!=null)$("cmdReturn").checked=commandBuffer.append=c.appendReturn;
  input.value=c.text;focusCommand();
}
async function commandHistory(){
  if(!commandBuffer.history.length){notify("还没有发送过手动命令。");return;}
  let finish;
  const filter=field("","查找命令","search"),entries=el("div","historyEntries");
  const draw=()=>entries.replaceChildren(...commandBuffer.history.filter(text=>text.toLowerCase().includes(filter.value.toLowerCase()))
    .map(text=>btn(text,()=>finish(text),"plain")));
  filter.oninput=draw;draw();
  const text=await modal("命令历史",[filter,entries,paragraph("仅本窗口本次使用期间保留，点击命令载入编辑器。")],"关闭",()=>null,
    {wide:true,only:true,ready:f=>finish=f});
  if(text)await loadCommand({text});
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
  if(!all){
    if(!t||t!==currentTab()||t.stage!=="connected")throw new Error("请选择已连接的 SSH 会话。");
    await api("session.input",{sessionId:t.id,data:base64(text)});
    t.term.focus();
  }else if(!await sendToMany(command,text))return;
  if(manual&&workspace===app.state.id)commandBuffer.history=[raw,...commandBuffer.history.filter(item=>item!==raw)].slice(0,80);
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
  return result.sent>0;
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
