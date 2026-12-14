"use strict";
const schemes=[
  ["明亮白","#ffffff","#242424","#add6ff"],["柔和米色","#faf6eb","#413c34","#e6d8b3"],
  ["深海蓝","#13243a","#c8d9e8","#325376"],["墨黑","#111418","#dedede","#3b4658"],["经典黑","#0e1011","#9aadbf","#204365"]
];
const defaults={font:"DejaVu Sans Mono",size:14,theme:4,cursorBlink:true,scrollback:6000,
  rightClick:4,middleClick:0,copyOnSelect:false,doubleCtrl:true,altHistory:true,confirmClose:false,shortcuts:{},
  opacity:14,backgroundId:"",closeToTray:false,autoSelect:true,clipboardKeys:true};
const prefs=()=>app.state?.settings||defaults;
const hotkeys=[
  ["copy","终端 · 复制",67,6],["paste","终端 · 粘贴",86,6],["find","终端 · 查找",70,6],
  ["fullscreen","全屏",13,1],["reconnect","重连",13,0],["previous","上一标签",48,1],["next","下一标签",221,1],
  ["close","关闭标签",81,1],["manager","连接管理器",65,1],["quick","快速连接",75,6],["newWindow","新建窗口",78,6]
];
function terminalOptions(p=prefs(),transparent=terminalBackground.active()){
  const [,background,foreground,selectionBackground]=schemes[p.theme]||schemes[4];
  const colors=p.theme<=1?{black:"#171717",red:"#b72628",green:"#177428",yellow:"#916410",blue:"#005aab",cyan:"#137577",magenta:"#973e97",white:"#616161"}:
    {black:"#002831",red:"#ef5356",green:"#75bd54",yellow:"#bb9224",blue:"#53a7f8",cyan:"#41b9c0",magenta:"#df65eb",white:"#dedede"};
  const fontFamily=(p.font==="DejaVu Sans Mono"?"":JSON.stringify(p.font)+", ")+'"Apex Mono", monospace';
  return {cursorBlink:p.cursorBlink,fontFamily,fontSize:p.size,lineHeight:1.13,scrollback:p.scrollback,allowTransparency:true,
    theme:{background:transparent?"#00000000":background,foreground,cursor:foreground,selectionBackground,...colors}};
}
function syncOptions(){
  terminalBackground.sync();
  if(!app.state?.unlocked)return;
  const quick=chordFor(hotkeys.find(a=>a[0]==="quick"));
  const badge=$("left").querySelector("kbd");
  if(badge)badge.textContent=app.platform==="darwin"?"⌘ K":quick.virtualKey?chordLabel(quick).replaceAll(" + "," "):"";
  const o=terminalOptions();
  for(const t of app.tabs.values())Object.assign(t.term.options,o);
  fitActive();
}
function chordFor([id,,virtualKey,modifiers],bindings=prefs().shortcuts){
  const chord=bindings?.[id];
  if(!chord||chord.virtualKey===67&&chord.modifiers===2)return {virtualKey,modifiers};
  return chord;
}
function keyName(vk){
  if(vk>=112&&vk<=135)return "F"+(vk-111);
  if(vk>=48&&vk<=90)return String.fromCharCode(vk);
  return ({0:"未设置",8:"⌫",9:"Tab",13:"Enter",32:"空格",33:"Page Up",34:"Page Down",35:"End",36:"Home",37:"←",38:"↑",39:"→",40:"↓",
    45:"Insert",46:"Delete",186:";",187:"=",188:",",189:"−",190:".",191:"/",192:"~",219:"[",220:"\\",221:"]",222:"'"})[vk]||"VK "+vk;
}
const chordLabel=({modifiers:m,virtualKey:k})=>[m&2?"Ctrl":"",m&1?"Alt":"",m&4?"Shift":"",keyName(k)].filter(Boolean).join(" + ");
function eventChord(e){
  const virtualKey=e.keyCode||({Enter:13,BracketRight:221,BracketLeft:219,Equal:187,Minus:189})[e.code]||
    (/^(Key[A-Z]|Digit\d)$/.test(e.code)?e.code.slice(-1).charCodeAt(0):0);
  return {virtualKey,modifiers:(e.ctrlKey?2:0)+(e.altKey?1:0)+(e.shiftKey?4:0)};
}
function shortcutPage(draft){
  const list=el("div","bindingList"),hintLine=paragraph("点击按键后直接按新组合，Esc 取消，退格清空。Ctrl + C 保留给终端中断。");
  function draw(){
    list.replaceChildren();
    for(const action of hotkeys){
      const [id,title]=action,label=chordLabel(chordFor(action,draft.shortcuts));
      const button=btn(label,()=>{drawReset();button.textContent="请按键…";button.classList.add("listening");});
      function drawReset(){button.classList.remove("listening");button.textContent=label;}
      button.onblur=drawReset;
      button.onkeydown=e=>{
        if(!button.classList.contains("listening"))return;
        e.preventDefault();e.stopPropagation();
        if(e.key==="Escape"){drawReset();return;}
        const c=eventChord(e),k=c.virtualKey,m=c.modifiers;
        if(k===8&&!m){draft.shortcuts[id]={virtualKey:0,modifiers:0};draw();return;}
        if([16,17,18,91,92,93].includes(k))return;
        if(!k||e.metaKey||k===229||k===20||k<8||m===2&&k===67||m===1&&(k>=49&&k<=57||k===115||k===9)||
          !(m&3||k>=112&&k<=135||id==="reconnect"&&k===13&&!m)){
          hintLine.textContent="请选择 Ctrl 或 Alt 组合键或功能键。Ctrl + C 和 Alt + 1 至 9 已保留。";return;
        }
        const other=hotkeys.find(a=>a[0]!==id&&chordLabel(chordFor(a,draft.shortcuts))===chordLabel(c));
        if(other){hintLine.textContent="这个组合已用于「"+other[1]+"」。";return;}
        draft.shortcuts[id]=c;hintLine.textContent=title+" 已设为 "+chordLabel(c);draw();
      };
      list.append(el("span","",title),button);
    }
  }
  draw();
  return el("div","formPage",hintLine,list,el("div","bar",btn("恢复默认快捷键",()=>{draft.shortcuts={};draw();})));
}
async function showOptions(index=0){
  const p=structuredClone({...defaults,...prefs()}),pages=[],tabs=el("div","editorTabs");
  const font=field(p.font),size=field(p.size,"","number"),scrollback=field(p.scrollback,"","number");
  size.min=8;size.max=48;scrollback.min=100;scrollback.max=50000;
  const language=select([["zh-CN","简体中文"],["zh-TW","繁體中文"],["en","English"],["system","跟随系统"]],p.uiLanguage||"zh-CN");
  const theme=select(schemes.map(([name],i)=>[i,name]),p.theme);
  const sample=el("pre","termPreview","apex@server:~$ pwd\n/home/apex"),picture=sample.cloneNode(true);
  const backdrop=terminalBackground.editor(p,picture,preview);
  function preview(){
    const o=terminalOptions({...p,theme:Number(theme.value),font:font.value},false);
    for(const node of [sample,picture]){
      Object.assign(node.style,{color:o.theme.foreground,fontFamily:o.fontFamily,fontSize:Math.max(8,Math.min(48,Number(size.value)))+"px"});
      backdrop.paint(node,o.theme.background);
    }
  }
  for(const c of [font,size,theme])c.oninput=preview;preview();
  function option(text,key){
    const control=check(text,p[key]);control.firstChild.onchange=e=>p[key]=e.target.checked;return control;
  }
  const actions=["无操作","复制选区","粘贴到命令输入栏","打开命令输入栏","显示快捷菜单","粘贴到终端"].map((s,i)=>[i,s]);
  const right=select(actions,p.rightClick),middle=select(actions,p.middleClick);
  const page=(title,body)=>{
    const n=pages.length;pages.push(body);
    tabs.append(btn(title,()=>choose(n),"plain"));
  };
  function choose(n){
    pages.forEach((p,i)=>{p.hidden=i!==n;tabs.children[i].classList.toggle("active",i===n);});
    $("fields").scrollTop=0;
  }
  const blink=option("光标闪烁","cursorBlink");
  const restore=btn("恢复默认外观",()=>{
    font.value=defaults.font;size.value=defaults.size;theme.value=defaults.theme;
    blink.firstChild.checked=p.cursorBlink=defaults.cursorBlink;p.opacity=defaults.opacity;
    backdrop.clear();
  });
  page("终端",el("div","formPage",label("界面语言",language),pair(label("字体",font),label("字号",size),true),pair(label("配色",theme),label("回滚行数",scrollback)),sample,
    el("div","bar",blink,el("span","fill"),restore),option("双击 Ctrl 切换命令输入栏","doubleCtrl"),option("单按 Alt 或按 Alt + ↑ 打开命令历史","altHistory"),
    option("连接成功后切换到新标签页","autoSelect"),option("启用终端复制和粘贴快捷键","clipboardKeys"),
    option("关闭窗口前始终确认","confirmClose"),option("关闭窗口时最小化到托盘","closeToTray"),
    paragraph("这些选项随工作区备份同步。字体不可用时自动使用内置等宽字体。")));
  page("鼠标",el("div","formPage",label("右键",right),label("中键",middle),option("选中文本后自动复制","copyOnSelect"),
    paragraph("按住 Ctrl 滚动鼠标滚轮，临时调整当前终端字号。")));
  page("快捷键",shortcutPage(p));
  page("连接列表",columnEditor());
  page("背景图片",backdrop.page);
  page(uiText("本机设置"),localPage());
  choose(index);
  const ok=await modal("选项",[tabs,...pages],"保存",async()=>{
    backdrop.check();
    if(!Number.isInteger(+size.value)||+size.value<8||+size.value>48||!Number.isInteger(+scrollback.value)||+scrollback.value<100||+scrollback.value>50000)
      throw new Error("字号范围 8 至 48，回滚行数范围 100 至 50000。");
    await mutate("settings.save",{...p,uiLanguage:language.value,font:font.value.trim(),size:+size.value,scrollback:+scrollback.value,
      theme:+theme.value,middleClick:+middle.value,rightClick:+right.value});
    pages[3].saveColumns();return true;
  },{wide:true}).finally(backdrop.close);
  if(ok)notify("设置已应用到当前工作区。");
}
function copySelection(t){
  const text=t?.term.getSelection();if(text)return api("app.copy",{text});
}
function pasteTerminal(t){
  if(t?.stage!=="connected")return;
  t.term.focus();return api("app.paste");
}
function zoomTerminal(t,delta){
  if(!t)return;
  t.term.options.fontSize=delta?Math.max(8,Math.min(48,t.term.options.fontSize+delta)):prefs().size;
  fitActive();
}
function closeFind(){
  if(!app.find)return;
  const {t}=app.find;
  // Dispose the addon's line cache, listeners and pending highlight timeout.
  t.search?.dispose();t.search=null;
  app.find.node.remove();app.find=null;
}
function terminalFind(t){
  if(!t)return;
  const input=field(t.term.getSelection().slice(0,256),"查找当前终端"),result=el("span","hint"),cs=check("Aa");
  closeFind();
  if(!t.search){t.search=new SearchAddon.SearchAddon();t.term.loadAddon(t.search);}
  function search(prev=false,incremental=false){
    if(!input.value){t.search.clearDecorations();result.textContent="";return;}
    const found=t.search[prev?"findPrevious":"findNext"](input.value,{caseSensitive:cs.firstChild.checked,incremental,
      decorations:{matchBackground:"#8a6416",activeMatchBackground:"#ae5015",matchOverviewRuler:"#ecbf39",activeMatchColorOverviewRuler:"#fe9c44"}});
    result.textContent=found?"":"未找到";
  }
  const close=()=>{closeFind();t.term.focus();};
  input.oninput=cs.onchange=()=>search(false,true);
  input.onkeydown=e=>{
    if(e.key==="Escape")close();
    if(e.key==="Enter"){e.preventDefault();search(e.shiftKey);}
  };
  const node=el("div","termFind bar",input,cs,result,btn("",()=>search(true),"icon","up"),btn("",()=>search(),"icon","down"),btn("",close,"icon","x"));
  $("panes").append(node);app.find={node,t};input.focus();input.select();search(false,true);
}
function terminalMenu(e,t){
  menu(e,[["file","复制",()=>copySelection(t)],["edit","粘贴",()=>pasteTerminal(t)],
    ["grid","全选",()=>t.term.selectAll()],["search","查找…",()=>terminalFind(t)],["search","跨窗口搜索",()=>searchTerminals(t.term.getSelection())],null,
    ["terminal","命令输入栏",focusCommand],["command","命令历史",commandHistory],["stop","中断",()=>send(t,"\x03")],
    ["down","滚动到底部",()=>t.term.scrollToBottom()],["trash","清屏",()=>t.term.clear()],null,
    ["settings","终端选项…",()=>showOptions()],["external","全屏",()=>api("app.fullscreen")]]);
}
function installTerminalActions(t){
  const {pane,term}=t;
  const focusPane=()=>{if(currentTab()!==t&&!pane.classList.contains("inactive"))activate(t.id);};
  pane.addEventListener("pointerdown",focusPane,true);
  pane.addEventListener("focusin",focusPane,true);
  pane.addEventListener("wheel",e=>{
    if(e.ctrlKey||e.metaKey){e.preventDefault();e.stopPropagation();zoomTerminal(t,e.deltaY<0?1:-1);}
  },{capture:true,passive:false});
  const mouse=guard(async e=>{
    if(e.type==="mousedown"&&e.button!==1)return;
    if(e.shiftKey&&e.type==="contextmenu"){e.preventDefault();terminalMenu(e,t);return;}
    const action=e.type==="contextmenu"?prefs().rightClick:prefs().middleClick;
    e.preventDefault();e.stopPropagation();
    if(action===1)return copySelection(t);
    if(action===2){focusCommand();await api("app.paste");}
    if(action===3)focusCommand();
    if(action===4)terminalMenu(e,t);
    if(action===5)return pasteTerminal(t);
  });
  pane.addEventListener("contextmenu",mouse,true);
  pane.addEventListener("mousedown",mouse,true);
  pane.addEventListener("mouseup",guard(()=>{if(prefs().copyOnSelect)return copySelection(t);}));
  term.attachCustomKeyEventHandler(e=>!(e.metaKey&&["c","v"].includes(e.key.toLowerCase())));
}
function quickFocus(reset=false){
  if(reset===true)resetConnectionFilters();
  toggleSidebar(true);activate(null);$("search").focus();$("search").select();
}
function configureHotkeys(){
  let ctrlAt=0,altTab=null;
  window.addEventListener("blur",()=>{ctrlAt=0;altTab=null;});
  window.addEventListener("pointerdown",()=>{ctrlAt=0;altTab=null;},true);
  window.addEventListener("keyup",guard(e=>{
    const origin=altTab;altTab=null;
    if(!origin||origin!==currentTab()||e.key!=="Alt"||e.ctrlKey||e.metaKey||e.shiftKey||e.isComposing||
      $("modal").open||!$("context").hidden||!prefs().altHistory)return;
    if(!e.target.closest(".pane")&&e.target!==$("manualCommand"))return;
    e.preventDefault();return commandHistory();
  }),true);
  window.addEventListener("keydown",guard(async e=>{
    altTab=null;
    if($("modal").open||!app.state?.unlocked||e.isComposing||e.defaultPrevented||!$("context").hidden)return;
    const terminal=e.target.closest(".pane");
    const t=terminal?[...app.tabs.values()].find(tab=>tab.pane===terminal):currentTab();
    const editable=!terminal&&e.target.closest("input,textarea,select,[contenteditable]");
    const prevent=()=>{e.preventDefault();e.stopImmediatePropagation();};
    if(e.key==="Alt"&&!e.repeat&&!e.ctrlKey&&!e.shiftKey&&!e.metaKey&&(terminal||e.target===$("manualCommand")))altTab=t;
    if(e.key==="Control"&&!e.repeat&&prefs().doubleCtrl&&t){
      if(ctrlAt&&performance.now()-ctrlAt<325){prevent();ctrlAt=0;if(e.target===$("manualCommand"))t.term.focus();else focusCommand();}
      else ctrlAt=performance.now();
      return;
    }
    ctrlAt=0;
    if(e.altKey&&e.key==="ArrowUp"&&prefs().altHistory&&(terminal||e.target===$("manualCommand"))){prevent();return commandHistory();}
    if(editable)return;
    if(e.target.closest("#rows,#tree")&&!e.altKey&&!e.shiftKey&&(e.ctrlKey||e.metaKey)&&["x","c","v","a"].includes(e.key.toLowerCase()))return;
    if(e.target.closest("#files")&&!e.altKey&&(!e.shiftKey||(e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==="n"))return;
    const k=e.key.toLowerCase();
    if(e.ctrlKey&&!e.shiftKey&&!e.metaKey&&!e.altKey&&k==="c"&&t){
      prevent();await send(t,"\x03");t.term.focus();return;
    }
    if((e.altKey||e.metaKey)&&!e.ctrlKey&&!e.shiftKey&&/^Digit[1-9]$/.test(e.code)){
      const id=[...app.tabs.keys()][Number(e.code.at(-1))-1];if(id){prevent();activate(id);}return;
    }
    if(e.metaKey&&!e.ctrlKey&&["c","v"].includes(k)){
      if(terminal&&prefs().clipboardKeys===false)prevent();
      return;
    }
    const chord=eventChord(e);
    let action=!e.metaKey&&hotkeys.find(a=>{
      const c=chordFor(a);return c.virtualKey&&c.virtualKey===chord.virtualKey&&c.modifiers===chord.modifiers;
    })?.[0];
    if(e.metaKey&&!e.ctrlKey&&e.shiftKey&&!e.altKey&&k==="f")action="globalSearch";
    else if(e.metaKey&&!e.ctrlKey&&!e.altKey)action=({k:"quick",w:"close",n:"newWindow",t:"newTab",f:"find",",":"options"})[k];
    if(!action&&e.ctrlKey&&!e.altKey&&!e.metaKey){
      if(k==="k"&&!terminal&&!e.shiftKey)action="quick";
      if(e.shiftKey&&k==="s")action="globalSearch";
      if(e.shiftKey&&k==="w")action="close";
      if(e.shiftKey&&k==="t")action="newServer";
      if(k==="tab")action=e.shiftKey?"previous":"next";
      if(terminal&&["=","-","0","+"].includes(k)){prevent();zoomTerminal(t,k==="0"?0:k==="-"?-1:1);return;}
    }
    if(!action||action==="reconnect"&&(t?.stage!=="closed"||!terminal)||!t&&["close","find","copy","paste"].includes(action))return;
    if(["copy","paste"].includes(action)&&prefs().clipboardKeys===false)return;
    if(["copy","paste","find"].includes(action)&&!terminal)return;
    prevent();
    const actions={globalSearch:()=>searchTerminals(t?.term.getSelection()),quick:quickFocus,manager:()=>{app.group=null;toggleSidebar(true);activate(null);},newWindow:()=>api("app.window"),
      newTab:()=>quickFocus(true),newServer:()=>serverEditor(),options:()=>showOptions(),next:()=>cycleTab(1),previous:()=>cycleTab(-1),close:()=>closeTab(app.active),
      fullscreen:()=>api("app.fullscreen"),reconnect:()=>reconnect(t.id),copy:()=>copySelection(t),paste:()=>pasteTerminal(t),find:()=>terminalFind(t)};
    return actions[action]();
  }),true);
}
