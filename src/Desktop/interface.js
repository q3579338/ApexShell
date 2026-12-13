"use strict";
const $ = id => document.getElementById(id);
const api = (method,args) => window.apex.request(method,args);
const app = {version:"",platform:"",state:null,active:null,tabs:new Map(),collapsed:new Set(),group:null,filter:"",transfer:null,commandGroup:null,dock:"files"};
const glyphs = {
  plus:"M5 12h14M12 5v14", x:"M6 6l12 12M6 18L18 6", more:"M4 11h1v1H4zM11 11h1v1h-1zM18 11h1v1h-1z",
  panel:"M3 4h18v16H3zM10 4v16",search:"M17 10a7 7 0 1 0-14 0 7 7 0 1 0 14 0M15 15l6 6",
  terminal:"M3 4h18v16H3zM7 9l3 3-3 3m6 0h4",rdp:"M2 4h20v13H2zM12 17v3m-4 0h8",
  folder:"M2 6a2 2 0 0 1 2-2h6l3 3h7a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2ZM2 9h20",
  folderPlus:"M12 20H2V4h8l3 3h9v5m-4 1v8m-4-4h8",
  key:"M14 15a6 6 0 1 0-5-5l-7 7v5h4v-3h3v-3h3ZM15 8h.5",
  settings:"M4 6h4m4 0h8M4 12h10m4 0h2M4 18h2m4 0h10M8 4h4v4H8zM14 10h4v4h-4zM6 16h4v4H6z",
  info:"M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M12 11v5M12 7v.5",
  network:"M9 3h6v5H9zM2 16h6v5H2zM16 16h6v5h-6zM12 8v4M5 16v-4h14v4",
  batch:"M9 16H3v-5h6v5Zm12 0h-6v-5h6v5ZM6 16v4h12v-4M12 20V4M8 7l4-4 4 4",
  upload:"M4 15v5h16v-5M12 3v12M7 8l5-5 5 5", download:"M4 15v5h16v-5M12 3v12M7 10l5 5 5-5",
  import:"M14 4h6v16h-6M3 12h12M10 7l5 5-5 5", export:"M9 4H3v16h6M9 12h12m-5-5 5 5-5 5",
  lock:"M5 10h14v11H5zM8 10V7a4 4 0 1 1 8 0v3M12 14v3",command:"M5 12h14M12 5v14M5 9h14M9 5v14M15 5v14M5 15h14M5 9a3 3 0 1 1 4-4M15 5a3 3 0 1 1 4 4M19 15a3 3 0 1 1-4 4M9 19a3 3 0 1 1-4-4",
  up:"M12 20V4m-7 7 7-7 7 7",down:"M6 9l6 6 6-6",right:"M9 5l7 7-7 7",
  home:"M2 11 12 3l10 8m-3-2v11h-5v-7h-4v7H5V9",
  refresh:"M20 11a8 8 0 1 0-2 7M20 4v7h-7",stop:"M5 5h14v14H5z",
  file:"M5 3h9l5 5v13H5zM14 3v6h5",edit:"M4 16 17 3l4 4L8 20l-5 1zM14 6l4 4",
  trash:"M3 6h18M9 6V3h6v3m3 0-1 15H7L6 6m4 5v6m4-6v6",
  external:"M13 4h7v7M20 4 10 14M10 5H4v15h15v-6", grid:"M4 4h6v6H4zM14 4h6v6h-6zM4 14h6v6H4zM14 14h6v6h-6z"
};
function icon(name,cls=""){
  const ns="http://www.w3.org/2000/svg", svg=document.createElementNS(ns,"svg");
  svg.setAttribute("viewBox","0 0 24 24"); svg.setAttribute("aria-hidden","true");
  if(cls) svg.setAttribute("class",cls);
  const path=document.createElementNS(ns,"path");
  path.setAttribute("d",glyphs[name]||glyphs.file); svg.append(path);
  if(cls==="ssh"){const r=document.createElementNS(ns,"rect");Object.entries({x:1,y:3,width:22,height:18,rx:2,stroke:"none"}).forEach(([k,v])=>r.setAttribute(k,v));svg.prepend(r);path.setAttribute("fill","none");path.setAttribute("d","M6 8l4 4-4 4m7 0h5");}
  return svg;
}
function el(tag,cls,...items){
  const node=document.createElement(tag);
  if(cls) node.className=cls;
  node.append(...items.filter(x=>x!=null));
  return node;
}
const paragraph=(text,cls="hint")=>el("p",cls,text);
const label=(title,control)=>el("label","",title,control);
const pair=(left,right,narrow=false)=>el("div","pair"+(narrow?" narrow":""),left,right);
const hint=(element,title)=>{element.title=title;return element;};
const field=(value="",placeholder="",type="text")=>Object.assign(el("input"),{type,placeholder,value:value??"",autocomplete:type==="password"?"new-password":"off"});
const secret=(text="")=>field("",text,"password");
const check=(caption,checked=false)=>el("label","check",Object.assign(el("input"),{type:"checkbox",checked}),caption);
function select(items,value) {
  const control=el("select");
  for(const [id,text] of items) control.add(new Option(text,id));
  if(value!=null) control.value=value;
  return control;
}
function btn(text,handler,cls="",glyph){
  const button=el("button",cls,glyph?icon(glyph):null,text);
  button.type="button";
  if(handler) button.onclick=guard(handler);
  return button;
}
function guard(handler){
  return async event=>{try{await handler(event);}catch(e){notify(e.message || String(e));}};
}
function bind(id,fn){ $(id).onclick=guard(fn); }
let toastTimer;
function notify(message) {
  clearTimeout(toastTimer);
  $("toast").textContent=message;$("toast").hidden=false;
  toastTimer=setTimeout(()=>$("toast").hidden=true,4400);
}
function status(text){ $("status").textContent=text; $("status").title=text; }
function columnGrip(th,minimum,maximum,resize){
  const grip=el("i","columnGrip");
  grip.title="拖动调宽，双击复位";grip.tabIndex=0;
  grip.setAttribute("role","separator");grip.setAttribute("aria-orientation","vertical");
  grip.setAttribute("aria-valuemin",String(minimum));grip.setAttribute("aria-valuemax",String(maximum));
  grip.setAttribute("aria-keyshortcuts","ArrowLeft ArrowRight Enter");
  const adjust=(width,save)=>{
    const size=width===0?0:Math.max(minimum,Math.min(maximum,Math.round(width)));
    resize(size,save);
    grip.setAttribute("aria-valuenow",String(th.offsetWidth));
  };
  grip.onfocus=()=>{
    grip.setAttribute("aria-label",th.textContent.trim());
    grip.setAttribute("aria-valuenow",String(th.offsetWidth));
  };
  grip.onpointerdown=e=>{
    if(e.button!==0)return;
    e.preventDefault();grip.setPointerCapture(e.pointerId);
    const x=e.clientX,width=th.offsetWidth;
    grip.onpointermove=event=>{
      if(grip.hasPointerCapture(event.pointerId))adjust(Math.max(1,width+event.clientX-x),false);
    };
  };
  grip.onlostpointercapture=()=>{grip.onpointermove=null;resize(null,true);};
  grip.ondblclick=()=>adjust(0,true);
  grip.onkeydown=e=>{
    if(!["ArrowLeft","ArrowRight","Enter"].includes(e.key)||e.altKey||e.ctrlKey||e.metaKey||e.isComposing)return;
    e.preventDefault();e.stopPropagation();
    adjust(e.key==="Enter"?0:th.offsetWidth+(e.key==="ArrowRight"?1:-1)*(e.shiftKey?1:10),true);
  };
  return grip;
}
function menu(event,items){
  event.preventDefault();
  const node=$("context"); node.replaceChildren();
  for(const item of items){
    if (!item) {node.append(el("hr"));continue;}
    const [glyph,text,fn]=item;
    node.append(btn(uiText(text),()=>{node.hidden=true;return fn();},"plain",glyph));
  }
  const at=event.currentTarget.getBoundingClientRect();node.hidden=false;
  node.style.left=Math.max(3,Math.min(innerWidth-node.offsetWidth-4,event.clientX||at.left))+"px";
  node.style.top=Math.max(3,Math.min(innerHeight-node.offsetHeight-4,event.clientY||at.bottom))+"px";
  node.querySelector("button")?.focus();
}
window.addEventListener("pointerdown",e=>{if(!$("context").contains(e.target))$("context").hidden=true;},true);
window.addEventListener("blur",()=>$("context").hidden=true);
document.addEventListener("keydown",e=>{
  if($("context").hidden)return;
  if(e.key==="Escape")$("context").hidden=true;
  if(["ArrowDown","ArrowUp"].includes(e.key)){
    e.preventDefault();const items=[...$("context").querySelectorAll("button")];
    items[(items.indexOf(document.activeElement)+(e.key==="ArrowDown"?1:-1)+items.length)%items.length].focus();
  }
});
let queue=Promise.resolve();
function modal(title,body,action="确定",submit=()=>true,options={}){
  const revision=app.state?.revision;
  const ready=queue.then(()=>new Promise(resolve=>{
    if(options.valid && !options.valid()){resolve(null);return;}
    const dialog=$("modal"),form=$("form"),problem=$("problem"),actions=$("actions");
    let busy=false;
    clearTimeout(toastTimer);$("toast").hidden=true;
    form.oninput=form.onchange=()=>{if(!busy)problem.textContent="";};
    function finish(value){
      dialog.close();$("fields").replaceChildren();actions.replaceChildren();
      dialog.oncancel=form.oninput=form.onchange=form.onsubmit=$("dismiss").onclick=null;resolve(value);
    }
    const cancel=()=>{if(!busy&&options.canClose?.()!==false){options.onCancel?.();finish(null);}};
    dialog.classList.toggle("wide",!!options.wide);
    dialog.querySelector("h2").textContent=title;
    problem.textContent="";
    $("fields").replaceChildren(...body.filter(Boolean));
    $("dismiss").onclick=cancel;
    dialog.oncancel=e=>{e.preventDefault();cancel();};
    const ok=btn(action,null,options.danger?"danger":"primary");
    ok.type="submit";
    actions.replaceChildren();
    if(!options.only) actions.append(btn(options.cancelText||"取消",cancel));
    const choose=async mode=>{
      if(busy)return;
      busy=true;problem.textContent="";
      const controls=[...form.elements].filter(c=>!c.disabled);
      controls.forEach(c=>c.disabled=true);
      ok.textContent="请稍候…";
      app.formRevision=revision;
      try{finish(await submit(mode));}
      catch(e){problem.textContent=e.message||"操作失败，请重试。";}
      finally{app.formRevision=null;busy=false;controls.forEach(c=>c.disabled=false);ok.textContent=action;}
    };
    if(options.alternative) actions.append(btn(options.alternative,()=>choose("alt")));
    actions.append(ok);
    form.onsubmit=e=>{e.preventDefault();choose("ok");};
    dialog.showModal();$("fields").scrollTop=0;
    options.ready?.(finish);
    const first=[...$("fields").querySelectorAll("input:not(:disabled):not([type=checkbox]),textarea")].find(c=>!c.closest("[hidden]"));
    (first || (options.safe?actions.firstChild:ok)).focus({preventScroll:true});
  }));
  queue=ready.catch(()=>{});
  return ready;
}
function ask(title,text,action,danger=false) {
  return modal(title,[paragraph(text,"")],action,()=>true,{danger,safe:danger});
}
function formatSize(n){
  if(n<0||n==null)return "—";
  const unit=["B","KB","MB","GB","TB","PB"];
  let i=0;while(n>=1024&&i<unit.length-1){n/=1024;i++;}
  return (i?n.toFixed(1):n)+" "+unit[i];
}
function draggable(id,prop,size){
  const bar=$(id);
  bar.onpointerdown=e=>{
    if(e.button!==0)return;
    e.preventDefault();bar.setPointerCapture(e.pointerId);
    bar.onpointermove=m=>document.documentElement.style.setProperty(prop,size(m)+"px");
    bar.onlostpointercapture=()=>bar.onpointermove=null;
  };
}
function showAbout(){
  const logo=el("div","brand",Object.assign(el("img"),{src:"icon.png",alt:""}),"ApexShell");
  return modal("关于 ApexShell",[logo,paragraph("版本 "+app.version+"    ·    MIT 许可证",""),
    paragraph("SSH、SFTP 与远程桌面连接管理。工作区保存在本机。"),
    el("div","bar",btn("GitHub 仓库",()=>api("app.github"),"","external"),btn("发布页",()=>api("app.github",{releases:true}),"","external"))],
    "关闭",()=>true,{only:true});
}
