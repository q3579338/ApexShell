"use strict";
const terminalBackground=(()=>{
  let current=null;
  const painted=new WeakMap();
  async function decode(image){
    if(!image)return null;
    if(typeof image.url!=="string"||image.url.length>12*1024*1024||
       !/^data:image\/(?:png;base64,iVBORw0KGgo|jpeg;base64,\/9j\/)[a-zA-Z0-9+/]*={0,2}$/.test(image.url))
      throw new Error("图片无法读取，请重新选择。");
    const probe=new Image();
    probe.src=image.url;
    await probe.decode();
    return image;
  }
  function paint(node,image,color,opacity){
    node.style.backgroundColor=color;
    if(!image){
      node.style.backgroundImage="";node.style.removeProperty("--term-shade");
      painted.delete(node);return;
    }
    const alpha=Math.round(255*(1-opacity/100)).toString(16).padStart(2,"0");
    node.style.setProperty("--term-shade",color+alpha);
    // Updating the slider only changes the tint, never the terminal or its event targets.
    if(painted.get(node)!==image){
      node.style.backgroundImage='url("'+image.url+'")';
      painted.set(node,image);
    }
  }
  function apply(){
    const p=prefs(),color=(schemes[p.theme]||schemes[4])[1];
    $("panes").classList.toggle("hasBackground",!!current?.image);
    paint($("panes"),current?.image,color,p.opacity);
  }
  function sync(){
    const workspaceId=app.state?.id,backgroundId=app.state?.unlocked&&prefs().backgroundId;
    if(!backgroundId||backgroundId==="external")current=null;
    else if(current?.workspaceId!==workspaceId||current?.backgroundId!==backgroundId){
      const entry=current={workspaceId,backgroundId};
      entry.ready=api("app.background",{action:"read",workspaceId,backgroundId}).then(decode).catch(()=>null).then(image=>{
        if(current!==entry)return;
        entry.image=image;
        if(!image)return;
        apply();
        // A delayed load must not reset a temporary zoom or replace an active terminal.
        for(const t of app.tabs.values())t.term.options.theme=terminalOptions().theme;
      });
    }
    apply();
  }
  function editor(draft,sample,preview){
    const workspaceId=app.state.id,expectedRevision=app.state.revision;
    const original=current;
    let image=original?.image,choosing=false,closed=false;
    const name=el("span","truncate fill"),error=paragraph("","inlineError");
    error.role="alert";name.role="status";
    const alpha=field(draft.opacity,"","range"),value=el("output");
    alpha.min=5;alpha.max=60;alpha.step=1;alpha.setAttribute("aria-label","图片可见度");
    const select=btn("选择图片…",pick,"","folder"),remove=btn("移除图片",clear);
    function update(){
      const configured=!!draft.backgroundId&&draft.backgroundToken!==null;
      const loading=choosing||!image&&configured&&original&&original.image===undefined;
      name.textContent=loading?uiText("正在读取图片…"):image?.name||
        uiText(configured?"请在本机重新选择背景图片。":"尚未选择图片");
      name.title=name.textContent;
      select.disabled=choosing;remove.disabled=choosing||!image&&!configured;
      alpha.disabled=!image;alpha.value=draft.opacity;value.textContent=draft.opacity+"%";
    }
    function discard(token){
      if(token)api("app.background",{action:"discard",token}).catch(()=>{});
    }
    async function pick(){
      if(choosing)return;
      choosing=true;error.textContent="";update();
      let next;
      try{
        next=await api("app.background",{action:"pick",workspaceId,expectedRevision});
        if(!next||closed)return;
        await decode(next);
        if(closed)return;
        discard(draft.backgroundToken);
        image=next;draft.backgroundToken=next.token;
      }catch{error.textContent=uiText("图片无法读取，请重新选择。");}
      finally{
        if(next?.token!==draft.backgroundToken)discard(next?.token);
        choosing=false;
        if(!closed){update();preview();}
      }
    }
    function clear(){
      discard(draft.backgroundToken);
      draft.backgroundToken=null;image=null;error.textContent="";update();preview();
    }
    alpha.oninput=()=>{draft.opacity=+alpha.value;value.textContent=draft.opacity+"%";preview();};
    original?.ready.then(()=>{
      if(closed||draft.backgroundToken!==undefined)return;
      image=original.image;update();preview();
    });
    update();
    return {
      page:el("div","formPage backgroundPage",paragraph("支持本机上的 PNG 和 JPEG 图片，最大 8 MiB。"),
        el("div","bar",select,remove,name),error,sample,
        el("div","bar",el("b","","图片可见度"),alpha,value),
        paragraph("图片仅在本机加密保存，迁移工作区后需重新选择。")),
      paint:(node,color)=>paint(node,image,color,draft.opacity),
      clear,check:()=>{if(choosing)throw new Error(uiText("正在读取图片…"));},
      close:()=>{closed=true;discard(draft.backgroundToken);}
    };
  }
  return {sync,editor,active:()=>!!current?.image};
})();
