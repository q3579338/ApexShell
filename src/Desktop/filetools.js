"use strict";
// Back/forward and selection stay on the tab. Only valid visits go to the
// workspace, keyed to the saved connection and its current version.
const fileUI={job:null};
function fileHistoryKey(t){
  return {workspaceId:app.state.id,serverId:t.server.id,expectedVersion:t.server.version};
}
function rememberFile(t,path,folder){
  if(!usableDirectory(path)||t.stage!=="connected"||app.tabs.get(t.id)!==t||!app.state?.unlocked)return;
  const view=fileView(t),visit={path,folder},key=fileHistoryKey(t);
  view.visits=[visit,...view.visits.filter(x=>x.path!==path)].slice(0,60);
  if(!key.serverId||!key.expectedVersion)return;
  const request=api("history.files",{...key,visit});
  view.visitWrite=request.catch(()=>{
    visit.local=true;
    if(!view.visitProblem&&activeFileTab(t))notify(tr("未能保存文件访问历史，本次记录暂留在当前标签。","Could not save file history. This visit is kept in this tab.","未能儲存檔案存取歷程，本次紀錄暫留在目前分頁。"));
    view.visitProblem=true;
  });
}
async function showFileHistory(t){
  if(!activeFileTab(t))return;
  const view=fileView(t),key=fileHistoryKey(t);
  const valid=()=>activeFileTab(t)&&app.state.id===key.workspaceId&&t.server.id===key.serverId&&t.server.version===key.expectedVersion;
  await view.visitWrite;
  if(!valid())return;
  const result=key.serverId&&key.expectedVersion?await api("history.files",key).catch(()=>null):null;
  if(!valid())return;
  const local=view.visits.filter(item=>item.local);
  const entries=result?[...local,...result.items.filter(item=>!local.some(x=>x.path===item.path))]:view.visits;
  const search=field("","搜索文件名或路径","search"),rows=el("div","fileVisits");
  function draw(){
    rows.replaceChildren();search.choice=null;
    for(const item of entries.filter(x=>usableDirectory(x.path)&&x.path.toLowerCase().includes(search.value.toLowerCase()))){
      rows.append(btn(item.path,()=>{search.choice=item;$("form").requestSubmit();},"plain",item.folder?"folder":"file"));
    }
    if(!rows.childElementCount)rows.append(paragraph(uiText("没有匹配的历史记录。")));
  }
  search.onkeydown=e=>{
    if(e.isComposing||e.keyCode===229)return;
    if(e.key==="Enter"){e.preventDefault();rows.querySelector("button")?.click();}
    if(e.key==="ArrowDown"){e.preventDefault();rows.querySelector("button")?.focus();}
  };
  search.oninput=draw;draw();
  const title=result?tr("此连接的文件访问历史","File history for this connection","此連線的檔案存取歷程"):"本次会话的访问历史";
  const warning=!result?paragraph(tr("工作区历史不可用，仅显示本标签的记录。","Workspace history unavailable. Showing only visits from this tab.","工作區歷程無法使用，僅顯示本分頁的紀錄。")):
    local.length?paragraph(tr("部分访问记录仅保留在当前标签。","Some visits are only available in this tab.","部分存取紀錄只保留在目前分頁。")):null;
  const answer=await modal(title,[warning,search,rows],"关闭",mode=>mode==="alt"?"clear":search.choice,
    {wide:true,only:true,valid,alternative:!entries.length?null:result?"清空记录":tr("清空本标签记录","Clear this tab’s history","清空本分頁紀錄")});
  if(!valid())return;
  if(answer==="clear"){
    if(result){
      if(!await ask(title,tr("清空此连接保存的文件和目录访问记录？","Clear saved file and folder visits for this connection?","清空此連線儲存的檔案及目錄存取紀錄？"),uiText("清空记录"),true)||!valid())return;
      await api("history.files",{...key,clear:true});
      if(app.state.id!==key.workspaceId)return;
      for(const tab of app.tabs.values())if(tab.server.id===key.serverId&&tab.browser)tab.browser.visits=[];
    }else view.visits=[];
    return;
  }
  if(answer){
    const dir=answer.folder?answer.path:answer.path.slice(0,answer.path.lastIndexOf("/"))||"/";
    if(await browseDirectory(t,dir)&&!answer.folder&&valid()&&t.dir===dir&&!t.listing){
      const item=t.listed.find(x=>x.path===answer.path&&!x.directory&&!x.symbolicLink);
      if(!item)throw new Error("历史文件已移动或不可用。");
      await editRemote(t,item);
    }
  }
}
function updateFolders(t,dir,entries){
  const view=fileView(t);
  const children=entries.filter(x=>x.directory&&!x.symbolicLink).map(x=>x.name);
  view.folders.set(dir,children);
  const ancestors=dir.split("/").filter(Boolean);
  let parent="/";
  for(const name of ancestors){
    view.expanded.add(parent);
    parent=joinPath(parent,name);
  }
  view.expanded.add(dir);
}
function drawFolders(t){
  const host=$("fileTree");host.replaceChildren();
  if(!t||host.hidden)return;
  const view=fileView(t);
  function add(path,label,level){
    const active=path===t.dir,expanded=view.expanded.has(path),loading=view.loading.has(path);
    const names=new Set(view.folders.get(path)||[]);
    const prefix=path==="/"?"/":path+"/";
    if(!active&&t.dir?.startsWith(prefix))names.add(t.dir.slice(prefix.length).split("/")[0]);
    const toggle=btn("",async()=>{
      if(expanded)view.expanded.delete(path);
      else {
        view.expanded.add(path);
        if(!view.folders.has(path)){
          view.loading.add(path);drawFolders(t);
          try{
            const result=await api("sftp.list",{sessionId:t.id,path});
            if(!view.folders.has(path))view.folders.set(path,result.entries.filter(x=>x.directory&&!x.symbolicLink).map(x=>x.name));
          }catch(e){view.expanded.delete(path);throw e;}
          finally{view.loading.delete(path);if(currentTab()===t)drawFolders(t);}
        }
      }
      if(currentTab()===t)drawFolders(t);
    },"icon",loading?"refresh":expanded?"down":"right");
    toggle.disabled=loading;
    toggle.setAttribute("aria-label",(expanded?"折叠 ":"展开 ")+path);
    toggle.setAttribute("aria-expanded",expanded);
    const name=hint(btn(label,()=>browseDirectory(t,path),"plain truncate","folder"),path);
    const row=el("div","folderRow"+(active?" active":""),toggle,name);
    row.style.paddingLeft=Math.min(level*13,82)+"px";host.append(row);
    if(expanded&&level<128)for(const child of names){
      const next=joinPath(path,child);
      if(view.hidden||!child.startsWith(".")||next===t.dir||t.dir?.startsWith(next+"/"))add(next,child,level+1);
    }
  }
  add("/","/",0);
}
function renderFileTools(t){
  const view=t&&fileView(t);
  $("fileAll").disabled=!t||!!t.listing;
  if(!t||t.listing){
    $("fileCount").textContent="";
    $("fileAll").checked=$("fileAll").indeterminate=false;
  }
  for(const id of ["fileFolders","fileSearch","fileOptions","fileHistory","fileCreate","fileFollow"])$(id).disabled=!t||!!t.listing;
  $("fileQueue").disabled=!t;
  const pending=view?.jobs.filter(row=>row.job||row.pending||row.work).length;
  $("fileQueue").lastElementChild.textContent=pending?"("+pending+")":"";
  $("fileBack").disabled=!view||view.cursor<=0||!!t.listing;
  $("fileNext").disabled=!view||view.cursor>=view.history.length-1||!!t.listing;
  $("fileTree").hidden=!view||!(view.tree??$("files").clientWidth>=680);
  $("fileFolders").setAttribute("aria-pressed",!$("fileTree").hidden);
  $("fileFollow").setAttribute("aria-pressed",!!view?.follow);
  $("fileFollow").classList.toggle("twoWay",!!view?.shell?.twoWay);
  const followTitle=view?.shell?.twoWay?tr("双向目录同步 · 点击停止跟随","Two-way folder sync · Click to stop following","雙向目錄同步 · 按一下停止跟隨"):uiText("跟随终端报告的目录");
  $("fileFollow").title=followTitle;$("fileFollow").setAttribute("aria-label",followTitle);
  $("fileSearch").setAttribute("aria-pressed",!!view?.searching);
  $("path").hidden=!!view?.searching;
  $("fileFilter").hidden=!view?.searching;
  $("fileFilter").value=view?.filter||"";
  for(const th of $("files").querySelectorAll("th")){
    th.setAttribute("aria-sort",view?.sort===th.dataset.sort?view.ascending?"ascending":"descending":"none");
  }
  drawFolders(t);
}
function fileSearch(t,visible){
  const view=fileView(t);view.searching=visible;
  if(!visible)view.filter="";
  view.anchor=null;
  renderFiles();
  if(visible){$("fileFilter").focus();$("fileFilter").select();}
  else ($("entries").querySelector("tr.selected")||$("entries").rows[0]||$("fileSearch")).focus();
}
async function remoteChange(t,items,operation,success){
  if(t.stage!=="connected"||app.tabs.get(t.id)!==t||t.changing)throw new Error("当前会话已关闭或正在处理文件。");
  t.changing=true;
  let done=0;
  try{
    for(const item of items){
      await operation(item);done++;
      const view=fileView(t);
      view.cut=view.cut.filter(x=>x.path!==item.path&&!x.path.startsWith(item.path+"/"));
    }
  }catch(error){
    throw new Error((done?"已完成 "+done+" / "+items.length+" 项。":"")+error.message);
  }finally{
    t.changing=false;
    if(done){
      fileView(t).folders.clear();
      if(t.dir)await listFiles(t,t.dir);
    }
  }
  notify(success);
}
async function nameRemote(t,directory,item){
  const dir=t.dir,input=field(item?.name||"");
  const name=await modal(item?"重命名":directory?"新建远端目录":"新建远端文件",[paragraph(t.server.name+"　"+dir),label("名称",input)],item?"重命名":"创建",()=>{
    const name=input.value;
    if(!name.trim()||name==="."||name===".."||/[\/\p{Cc}]/u.test(name))throw new Error("名称不能为空，也不能包含 / 或控制字符。");
    return name;
  });
  if(!name||name===item?.name)return;
  const path=joinPath(dir,name);
  await remoteChange(t,[item||{path}],()=>item
    ?api("sftp.rename",{sessionId:t.id,path:item.path,target:path})
    :api("sftp.create",{sessionId:t.id,path,directory}),item?"已重命名。":"已创建。");
}
async function remoteMode(t,item){
  const mode=parseInt([...item.mode.slice(1)].map(c=>c==="-"?"0":"1").join(""),2).toString(8).padStart(3,"0");
  const input=field(mode);input.maxLength=3;
  const answer=await modal("属性与权限",[el("code","",item.path),
    paragraph(item.mode+"　属主 / 组　"+item.owner+"　"+formatSize(item.size),""),
    label("三位八进制权限，仅修改当前项目",input),paragraph("带有特殊权限的项目不会被修改。")],"应用",()=>{
      if(!/^[0-7]{3}$/.test(input.value))throw new Error("请输入三位八进制权限，例如 640。");
      return input.value;
    });
  if(answer&&answer!==mode)await remoteChange(t,[item],()=>api("sftp.chmod",{sessionId:t.id,path:item.path,mode:answer}),"权限已更新。");
}
async function removeRemote(t,items){
  if(!items.length||!await ask("删除远端项目",t.server.name+"　共 "+items.length+" 项\n"+items.map(x=>x.path).join("\n")+
    "\n仅删除文件、链接和空目录，无法撤销。遇到错误会停止。","永久删除",true))return;
  await remoteChange(t,items,x=>api("sftp.remove",{sessionId:t.id,path:x.path,directory:x.directory&&!x.symbolicLink,confirmed:true}),
    "已删除 "+items.length+" 项。");
}
function cutRemote(t,items){
  const view=fileView(t);view.cut=items;
  for(const row of $("entries").rows)row.classList.toggle("fileCut",view.selection.has(view.visible[row.sectionRowIndex].path));
  notify("已剪切 "+items.length+" 项，请在当前会话的目标目录粘贴。");
}
async function moveRemote(t,items,paste=false){
  if(!items.length)return;
  const input=field(t.dir);
  const dest=await modal("移动远端项目",[paragraph(items.map(x=>x.path).join("\n"),""),label("目标目录",input),
    paragraph("仅在当前服务器内移动，遇到重名项目停止，不覆盖。")],"移动",()=>{
    const target=absoluteDir(input.value);
    if(items.some(x=>target===x.path||target.startsWith(x.path+"/")||joinPath(target,x.name)===x.path))
      throw new Error("不能移到原目录、项目自身或其子目录。");
    return target;
  },{safe:paste});
  if(!dest)return;
  const result=await api("sftp.list",{sessionId:t.id,path:dest});
  const names=new Set(result.entries.map(x=>x.name));
  if(items.some(x=>names.has(x.name)))throw new Error("目标目录已存在同名项目，未移动。");
  await remoteChange(t,items,x=>api("sftp.rename",{sessionId:t.id,path:x.path,target:joinPath(dest,x.name)}),"已移动 "+items.length+" 项。");
}
async function copyFilePaths(t,items){
  const text=items.length?items.map(x=>x.path).join("\n"):t.dir;
  try{await api("app.copy",{text});notify("路径已复制。");}
  catch{
    const box=Object.assign(el("textarea"),{value:text,readOnly:true});
    await modal("请手动复制路径",[box],"关闭",()=>true,{only:true,ready:()=>box.select()});
  }
}
async function editRemote(t,item){
  if(item.directory||item.symbolicLink)throw new Error("编辑器只支持普通文本文件。");
  if(t.openingText)return;
  const path=item.path,sessionId=t.id;
  let doc;
  t.openingText=true;
  try{doc=await api("sftp.openText",{sessionId,path});}
  finally{t.openingText=false;}
  if(t.stage!=="connected"||t.closing||t.moving||currentTab()!==t)return;
  rememberFile(t,path,false);
  const limit=4*1024*1024;
  const editor=Object.assign(el("textarea","remoteText"),{value:doc.text,spellcheck:false,wrap:"off"});
  editor.setAttribute("aria-label","远程文件内容");
  const code=remoteCode(editor,path);
  const foldText=tr("折叠 / 展开","Fold / unfold","摺疊 / 展開");
  const previewText=tr("折叠预览 · 单击行返回编辑","Folded preview · Click a line to edit","摺疊預覽 · 按一下行以編輯");
  code.outline.setAttribute("aria-label",previewText);
  let saved=editor.value,armed=false,saving=false,savedAt="";
  const position=el("span","hint"),summary=el("span","fill"),needle=field("","查找"),replacement=field("","替换为");
  const matchCase=check(tr("区分大小写","Match case","區分大小寫"));
  const fold=btn(foldText,toggleFolds,"plain");
  const mod=app.platform==="darwin"?"⌘":"Ctrl+";
  const saveText=tr("保存到服务器","Save to server","儲存到伺服器");
  const saveButton=hint(btn(saveText,saveInPlace,"editorSave"),saveText+" · "+mod+"S");
  saveButton.dataset.shortcut=mod+"S";
  saveButton.setAttribute("aria-keyshortcuts",app.platform==="darwin"?"Meta+S":"Control+S");
  const feedback=el("span","hint findResult");
  feedback.setAttribute("role","status");
  needle.oninput=matchCase.onchange=()=>feedback.textContent="";
  const findBar=el("div","bar editorFind",needle,hint(btn(uiText("上一个"),()=>find(true)),"Shift+F3"),
    hint(btn(uiText("下一个"),()=>find(false)),"F3"),matchCase,feedback,replacement,
    btn(uiText("替换"),()=>replace(false)),btn(uiText("全部替换"),()=>replace(true)),hint(btn("",()=>hideFind(),"icon","x"),uiText("隐藏查找")));
  findBar.hidden=true;
  function update(){
    const {row,column}=code.locate(editor.selectionDirection==="backward"?editor.selectionStart:editor.selectionEnd);
    const caption=tr("第 "+(row+1)+" 行，第 "+column+" 列","Ln "+(row+1)+", Col "+column,"第 "+(row+1)+" 行，第 "+column+" 欄");
    position.textContent=caption+"　"+doc.format;
    fold.setAttribute("aria-pressed",String(code.folded));
    saveButton.disabled=saving||editor.value===saved;
    summary.textContent=saving?"正在核对远端版本…":code.folded?previewText:editor.value!==saved?"尚未保存":
      savedAt?uiText("已保存到服务器")+" · "+savedAt:"最多 4 MiB";
  }
  function dirty(){
    armed=false;feedback.textContent="";code.refresh();
    $("actions").firstChild.textContent="关闭";update();
  }
  function toggleFolds(){
    if(code.folded){code.expand();editor.focus();}
    else if(!code.collapse()){
      $("problem").textContent=tr("当前文件没有缩进代码块。","No indented blocks in this file.","此檔案沒有縮排區塊。");
      return;
    }
    $("problem").textContent="";update();
  }
  function showFind(withReplace){
    findBar.hidden=false;feedback.textContent="";
    if(editor.selectionEnd-editor.selectionStart<=1024){
      const text=editor.value.slice(editor.selectionStart,editor.selectionEnd);
      if(text&&!text.includes("\n"))needle.value=text;
    }
    const focus=withReplace&&needle.value?replacement:needle;focus.focus();focus.select();
  }
  function hideFind(){findBar.hidden=true;(code.folded?code.outline:editor).focus();}
  function pattern(){
    return new RegExp(needle.value.replace(/[.*+?^$(){}|[\]\\]/g,"\\$&"),matchCase.firstChild.checked?"gu":"giu");
  }
  function noMatch(){findBar.hidden=false;feedback.textContent=tr("未找到匹配文本。","No matches found.","找不到符合的文字。");}
  function find(back){
    if(!needle.value){showFind(false);return;}
    const re=pattern(),text=editor.value;
    let index=-1;
    if(back){
      const before=editor.selectionStart;
      let previous=-1,last=-1;
      while(re.test(text)){
        if(re.lastIndex<=before)previous=re.lastIndex;
        else if(previous!==-1)break;
        last=re.lastIndex;
      }
      const end=previous!==-1?previous:last;
      if(end!==-1)index=end-needle.value.length;
    }else{
      re.lastIndex=editor.selectionEnd;
      if(re.test(text)||re.test(text))index=re.lastIndex-needle.value.length;
    }
    if(index<0){noMatch();return;}
    const line=code.locate(index).row+1;
    feedback.textContent=tr("第 "+line+" 行","Line "+line,"第 "+line+" 行");
    code.expand();
    editor.focus();editor.setSelectionRange(index,index+needle.value.length);
    code.reveal(index);update();
  }
  // Use Chromium's native edit transaction so replace/indent participate in
  // the same undo history as typing, including literal $ and backslash text.
  function insert(start,end,value){
    if(saving||editor.readOnly||editor.disabled)return false;
    if(editor.value.length-end+start+value.length>limit){
      $("problem").textContent=tr("替换后超过编辑器容量。","The edit exceeds the file size limit.","取代後超過編輯器容量。");return false;
    }
    code.expand();editor.focus();editor.setSelectionRange(start,end);
    if(!value&&start===end)return true;
    if(!document.execCommand(value?"insertText":"delete",false,value)){
      $("problem").textContent=tr("未能修改选区。","Could not edit the selection.","無法修改選取範圍。");return false;
    }
    return true;
  }
  function replace(all){
    if(!needle.value||saving)return;
    const text=editor.value,re=pattern(),next=replacement.value;
    if(all){
      let count=0;
      while(re.test(text))count++;
      if(!count){noMatch();return;}
      if(text.length+(next.length-needle.value.length)*count>limit){
        $("problem").textContent=tr("替换后超过编辑器容量。","The edit exceeds the file size limit.","取代後超過編輯器容量。");return;
      }
      // Replacing the terminal newline along with a multiline selection can
      // make Chromium drop the first line on redo. Queries are single-line.
      const end=text.endsWith("\n")?text.length-1:text.length;
      if(!insert(0,end,text.slice(0,end).replace(re,next.split("$").join("$$"))))return;
      editor.setSelectionRange(0,0);editor.scrollLeft=0;code.reveal(0);
      feedback.textContent=tr("已替换 "+count+" 处","Replaced "+count+" matches","已取代 "+count+" 處");
    }else{
      const start=editor.selectionStart,end=editor.selectionEnd;
      if(end-start===needle.value.length&&re.test(text.slice(start,end))&&!insert(start,end,next))return;
      find(false);
    }
  }
  function indent(out){
    const text=editor.value,start=editor.selectionStart,end=editor.selectionEnd;
    if(!out&&start===end){insert(start,end,"\t");return;}
    const first=start?text.lastIndexOf("\n",start-1)+1:0;
    const last=end>start&&text[end-1]==="\n"?end-1:end;
    const next=text.indexOf("\n",last),stop=next<0?text.length:next;
    const block=text.slice(first,stop),changed=out?block.replace(/^(?:\t| {1,4})/gm,""):block.replace(/^/gm,"\t");
    if(changed===block||!insert(first,stop,changed))return;
    const caret=Math.max(first,start+changed.length-block.length);
    editor.setSelectionRange(start===end?caret:first,start===end?caret:first+changed.length);
    update();
  }
  async function save(){
    if(saving)throw new Error(tr("请等待本次保存完成。","Please wait for the save to finish.","請稍候，正在儲存。"));
    if(editor.value===saved)return true;
    armed=false;$("actions").firstChild.textContent=uiText("关闭");
    if(t.stage!=="connected"||t.closing||t.moving)throw new Error(tr("连接已断开，请先复制保留编辑内容。","Disconnected. Copy your edits before closing.","連線已中斷，請先複製保留編輯內容。"));
    if(editor.value.length>limit)throw new Error(tr("编辑后超过 4 MiB，未写入。","The edited file exceeds 4 MiB. No changes saved.","編輯後超過 4 MiB，未寫入。"));
    saving=editor.readOnly=true;update();
    try{
      const result=await api("sftp.saveText",{sessionId,path,documentId:doc.documentId,text:editor.value});
      doc.documentId=result.documentId;saved=editor.value;savedAt=new Date().toLocaleTimeString();
      $("problem").textContent="";dirty();return true;
    }finally{saving=editor.readOnly=false;update();}
  }
  async function saveInPlace(){
    if(saving)return;
    if(document.activeElement===saveButton)(code.folded?code.outline:editor).focus({preventScroll:true});
    try{await save();}catch(err){$("problem").textContent=err.message;}
  }
  const popup=el("div","editorMenu");popup.popover="auto";
  const area=el("div","remoteEditor",el("div","bar",hint(el("code","fill truncate",path),path),
    fold,hint(btn("查找替换",()=>showFind(false),"plain","search"),mod+"F / "+mod+"H"),saveButton),
    findBar,code.surface,popup,el("div","bar",summary,position));
  editor.oncontextmenu=e=>{
    e.preventDefault();popup.replaceChildren();
    const selected=editor.selectionStart!==editor.selectionEnd;
    const command=(label,key,action,disabled=false)=>{
      const control=btn(label,async()=>{
        popup.hidePopover();editor.focus();
        try{await action();}catch(error){$("problem").textContent=error.message;}
      },"plain");
      control.disabled=disabled;
      if(key)control.append(el("kbd","",mod+key));
      popup.append(control);
    };
    command(tr("撤销","Undo","復原"),"Z",()=>document.execCommand("undo"),saving||!document.queryCommandEnabled("undo"));
    command(tr("重做","Redo","重做"),"Shift+Z",()=>document.execCommand("redo"),saving||!document.queryCommandEnabled("redo"));
    popup.append(el("hr"));
    command(uiText("剪切"),"X",()=>{
      if(!document.execCommand("cut"))throw new Error(tr("剪切失败，请使用快捷键。","Could not cut. Use the keyboard shortcut.","剪下失敗，請使用快速鍵。"));
    },saving||!selected);
    command(uiText("复制"),"C",()=>api("app.copy",{text:editor.value.slice(editor.selectionStart,editor.selectionEnd)}),!selected);
    command(uiText("粘贴"),"V",()=>api("app.paste"),saving);
    command(uiText("全选"),"A",()=>editor.select());
    popup.append(el("hr"));
    command(uiText("查找"),"F",()=>showFind(false));
    command(uiText("替换"),"H",()=>showFind(true));
    command(foldText,"",toggleFolds);
    popup.showPopover();
    popup.style.left=Math.max(3,Math.min(innerWidth-popup.offsetWidth-4,e.clientX))+"px";
    popup.style.top=Math.max(3,Math.min(innerHeight-popup.offsetHeight-4,e.clientY))+"px";
    popup.querySelector("button:enabled").focus({preventScroll:true});
  };
  popup.onkeydown=e=>{
    if(e.key==="Escape"){e.preventDefault();e.stopPropagation();popup.hidePopover();editor.focus();}
    if(!["ArrowDown","ArrowUp"].includes(e.key))return;
    e.preventDefault();
    const buttons=[...popup.querySelectorAll("button:enabled")];
    buttons[(buttons.indexOf(e.target)+(e.key==="ArrowDown"?1:-1)+buttons.length)%buttons.length].focus();
  };
  area.onkeydown=async e=>{
    if(e.isComposing||e.keyCode===229||e.defaultPrevented)return;
    const key=e.key.toLowerCase(),cmd=e.ctrlKey||e.metaKey;
    if(key==="enter"&&[needle,replacement].includes(e.target)){
      e.preventDefault();if(!cmd&&!e.altKey)find(e.shiftKey);return;
    }
    if(e.altKey)return;
    if(key==="tab"&&e.target===editor&&!cmd){e.preventDefault();indent(e.shiftKey);}
    if(cmd&&!e.shiftKey&&key==="s"){e.preventDefault();return saveInPlace();}
    if(cmd&&!e.shiftKey&&(key==="f"||key==="h")){e.preventDefault();showFind(key==="h");}
    if(!cmd&&key==="f3"){e.preventDefault();find(e.shiftKey);}
    if(key==="escape"&&!findBar.hidden){e.preventDefault();hideFind();}
  };
  editor.oninput=dirty;editor.onkeyup=editor.onclick=editor.onselect=editor.onfocus=update;
  const protect=e=>{if(saving||editor.value!==saved){e.preventDefault();e.returnValue=false;}};
  window.addEventListener("beforeunload",protect);
  await modal("编辑远端文本 · "+t.server.name,[area],"保存并关闭",save,{
    wide:true,cancelText:"关闭",ready:()=>{code.refresh();update();},valid:()=>t.stage==="connected",
    canClose:()=>{
      if(saving)return false;
      if(editor.value===saved||armed)return true;
      armed=true;$("problem").textContent=tr("仍有未保存的修改。再次关闭将放弃修改。","You have unsaved changes. Close again to discard them.","仍有未儲存的修改。再次關閉將捨棄修改。");
      $("actions").firstChild.textContent="放弃修改";return false;
    }
  }).finally(()=>{code.dispose();window.removeEventListener("beforeunload",protect);});
  if(savedAt&&t.dir)await listFiles(t,t.dir);
}
function fileMenu(e,t,items=[]){
  if(!activeFileTab(t)||t.listing||t.changing)return;
  const reconnect=["refresh",uiText("重新连接 SFTP"),async()=>{
    if(!activeFileTab(t)||t.listing||t.changing)return;
    if(await listFiles(t,t.dir,undefined,true)&&activeFileTab(t))notify(uiText("已重新连接 SFTP。"));
  }];
  if(!t.dir)return menu(e,[reconnect]);
  const view=fileView(t),item=items.length===1?items[0]:null;
  const actions=[],listed=t.listed,dir=t.dir;
  if(item){
    if(!item.symbolicLink)actions.push([item.directory?"folder":"file",item.directory?"打开目录":"打开",()=>openRemote(t,item),"Enter"]);
    if(!item.directory&&!item.symbolicLink)actions.push(["edit","编辑文本",()=>openRemote(t,item)],
      ["external",tr("使用外部编辑器…","Open in external editor…","使用外部編輯器…"),()=>externalEdit(t,item)]);
    actions.push(["edit","重命名",()=>nameRemote(t,false,item),"F2"]);
    if(!item.symbolicLink)actions.push(["settings","属性与权限",()=>remoteMode(t,item),"F4"]);
  }
  if(items.length&&!items.some(x=>x.symbolicLink)&&canQueue(t))actions.push(["download","下载所选项目",()=>download(t,items[0])]);
  if(items.length)actions.push(["file","剪切",()=>cutRemote(t,items),"Ctrl+X"],["folder","移动到…",()=>moveRemote(t,items),"F6"]);
  if(view.cut.length)actions.push(["folder","粘贴 "+view.cut.length+" 项",()=>moveRemote(t,view.cut,true),"Ctrl+V"]);
  actions.push(["file",items.length?"复制所选路径":"复制目录路径",()=>copyFilePaths(t,items),"Ctrl+C"]);
  if(items.length)actions.push(["trash","删除所选项目",()=>removeRemote(t,items),"Delete"]);
  actions.push(null,["file","新建文件",()=>nameRemote(t,false),"Ctrl+N"],["folderPlus","新建目录",()=>nameRemote(t,true),"Ctrl+Shift+N"]);
  if(canQueue(t))actions.push(["upload","上传文件",()=>upload(t)],["upload","上传文件夹",()=>upload(t,true)]);
  actions.push(["batch","传输队列",()=>showFileQueue(t)],["refresh","刷新",()=>listFiles(t,t.dir),"F5"]);
  if(!items.length)actions.push(reconnect,null,["search",view.hidden?"隐藏点文件":"显示隐藏文件",()=>{
    view.hidden=!view.hidden;view.selection.clear();view.anchor=null;renderFiles();
  }],["folder","访问历史",()=>showFileHistory(t),"Alt+Down"],
    ["terminal",view.follow?"取消跟随终端":"跟随终端目录",()=>toggleFileFollow(t)],
    view.shell.twoWay?["terminal",tr("停止双向同步，保留跟随","Stop two-way sync, keep following","停止雙向同步，保留跟隨"),()=>stopDirectorySync(t)]:
      ["terminal",tr("启用双向目录同步…","Enable two-way folder sync…","啟用雙向目錄同步…"),()=>enableFolderReport(t,true)],
    ...(!view.shell.twoWay?[["terminal","启用 Bash / Zsh 目录报告…",()=>enableFolderReport(t)]]:[]));
  const origin=e.target?.closest("#entries tr,button")||$("fileOptions");
  // A terminal directory report may replace the listing while this menu is open.
  menu(e,actions.map(action=>action&&[action[0],action[1],()=>{
    if(!activeFileTab(t)||t.listing||t.changing||t.listed!==listed||t.dir!==dir)return;
    origin.focus({preventScroll:true});return action[2]();
  }]));
  const context=$("context");
  if(!context.childElementCount)return;
  for(const [i,action] of actions.entries()){
    const button=context.children[i],key=action?.[3];
    if(key){
      button.dataset.shortcut=app.platform==="darwin"?key.replace("Ctrl+Shift+","⇧⌘").replace("Ctrl+","⌘").replace("Alt+Down","⌥↓"):key;
      button.setAttribute("aria-keyshortcuts",key.replace("Ctrl+",app.platform==="darwin"?"Meta+":"Control+").replace("Down","ArrowDown"));
    }
    if(action)button.onkeydown=event=>{
      if(event.key==="Escape")origin.focus({preventScroll:true});
    };
  }
  const rect=origin.getBoundingClientRect();
  context.style.left=Math.max(3,Math.min(innerWidth-context.offsetWidth-4,e.clientX||rect.left))+"px";
  context.style.top=Math.max(3,Math.min(innerHeight-context.offsetHeight-4,e.clientY||rect.bottom))+"px";
}
function showFileProgress(job){
  fileUI.job=job;
  $("fileProgress").hidden=$("filePause").hidden=!job;
  $("fileProgress").removeAttribute("value");
  $("filePause").textContent="暂停";$("filePause").disabled=false;
}
function fileProgress(message){
  const job=fileUI.job;
  if(!job||message.operationId!==app.transfer)return;
  const {index,count,name,bytes,total}=message;
  const percent=total?Math.min(100,Math.floor(bytes*100/total)):0;
  $("fileProgress").value=percent;
  job.progress=(count>1?index+"/"+count+" ":"")+name+"　"+formatSize(bytes)+" / "+formatSize(total)+"　"+percent+"%";
  status((job.paused?"已暂停　":"传输　")+job.order+"　"+job.progress);
}
async function pauseFiles(){
  const job=fileUI.job,operationId=app.transfer;
  if(!job||!operationId||job.switching)return;
  const pause=!job.paused;
  job.switching=operationId;$("filePause").disabled=true;
  try{
    const result=await api(pause?"sftp.pause":"sftp.resume",{operationId});
    if(!result.active||fileUI.job!==job||operationId!==app.transfer)return;
    job.paused=pause;job.state=pause?"已暂停":"传输中";
    $("filePause").textContent=pause?"继续":"暂停";status(job.state+"　"+(job.progress||job.name));
  }finally{
    if(job.switching===operationId)job.switching=null;
    if(fileUI.job===job&&operationId===app.transfer)$("filePause").disabled=false;
  }
}
async function showFileQueue(t){
  const view=fileView(t),list=el("div","fileVisits");
  const active=()=>fileUI.job&&view.jobs.includes(fileUI.job);
  let finish,previous;
  async function hold(on){
    if(active()&&fileUI.job.switching)return;
    for(const row of view.jobs)if(row.pending){row.held=on;row.state=on?"已暂停":"排队中";}
    if(active()&&!!fileUI.job.paused!==on)await pauseFiles();
    if(!on&&!fileUI.batch&&view.jobs.some(r=>r.pending))void drainFileQueue(t);
    draw();
  }
  const pause=btn(uiText("全部暂停"),()=>hold(true)),resume=btn(uiText("全部继续"),()=>hold(false));
  const cancel=btn(uiText("取消余下任务"),()=>{
    for(const row of view.jobs)if(row.pending)cancelQueued(row);
    if(active())$("cancelTransfer").click();
    draw();
  });
  const clear=btn(uiText("清除已结束"),()=>{
    view.jobs=view.jobs.filter(r=>r.pending||r.work||r.job);
    draw();renderFileTools(t);
  });
  const controls=el("div","bar",pause,resume,cancel,el("span","fill"),clear);
  function draw(){
    const eligible=canQueue(t);
    const switching=active()&&!!fileUI.job.switching;
    pause.disabled=!eligible||switching||!(active()&&!fileUI.job.paused||view.jobs.some(r=>r.pending&&!r.held));
    resume.disabled=!eligible||switching||!(active()&&fileUI.job.paused||view.jobs.some(r=>r.held));
    cancel.disabled=!active()&&!view.jobs.some(r=>r.pending);
    clear.disabled=!view.jobs.some(r=>!r.work&&!r.pending&&!r.job);
    const signature=JSON.stringify([eligible,...view.jobs.map(r=>[r.name,r.state,!!r.work,!!r.job,!!r.restored,!!r.switching])]);
    if(signature!==previous){
      previous=signature;
      const rows=view.jobs.map(row=>{
        const line=el("div","bar fileJob",el("div","fill",el("b","",row.name),paragraph(uiText(row.state))));
        if(row.work||row.pending){
          const paused=row.work?row.paused:row.held;
          const toggle=btn(uiText(paused?"继续":"暂停"),async()=>{
            if(row.work&&fileUI.job===row)await pauseFiles();
            else if(row.pending){
              row.held=!row.held;row.state=row.held?"已暂停":"排队中";
              if(!row.held&&!fileUI.batch)void drainFileQueue(t);
            }
            draw();
          });
          toggle.disabled=!eligible||!!row.switching;
          line.append(toggle,btn(uiText("取消"),async()=>{
            if(row.work&&fileUI.job===row){
              row.cancelled=true;
              await api("sftp.cancel",{operationId:app.transfer});
            }else if(row.pending)cancelQueued(row);
            draw();
          }));
        }else if(row.job){
          const retry=btn(uiText(row.restored?"续传":"重试"),()=>finish(row),"retryTransfer");
          const cancel=btn(uiText("取消"),async()=>{await cancelQueued(row);draw();});
          retry.disabled=!eligible||!!row.switching;cancel.disabled=!!row.switching;line.append(retry,cancel);
        }
        return line;
      });
      list.replaceChildren(...(rows.length?rows:[paragraph(tr("暂无传输任务。","No transfers yet.","尚無傳輸工作。"))]));
    }
    if(active()&&fileUI.job.progress){
      const info=list.children[view.jobs.indexOf(fileUI.job)]?.querySelector("p");
      if(info)info.textContent=uiText(fileUI.job.state)+"　"+fileUI.job.progress;
    }
  }
  draw();
  const timer=setInterval(draw,250);
  let retry;
  try{
    retry=await modal("本次会话的传输队列",[controls,list],"关闭",()=>null,{wide:true,only:true,ready:f=>finish=f});
  }finally{
    clearInterval(timer);
    if(activeFileTab(t))renderFileTools(t);
  }
  if(retry)return retryFileJob(t,retry);
}
function initFileColumns(table){
  const key="apex.fileColumns",columns=["name","size","kind","modifiedUtc","mode","owner"];
  const head=[...table.tHead.rows[0].cells],defaults=[170,84,110,154,108,116],min=[132,70,76,126,99,98];
  let widths;
  function apply(save=false){
    const total=defaults.reduce((sum,n,i)=>sum+(widths[i]||n),0);
    table.style.minWidth=total+"px";
    // The name fills spare space until it gets an explicit width.
    table.style.width=widths[0]?total+"px":"";
    head.forEach((th,i)=>{th.style.width=i||widths[i]?(widths[i]||defaults[i])+"px":"";});
    if(save)try{localStorage.setItem(key,JSON.stringify(widths));}catch{}
  }
  function load(){
    widths=columns.map(()=>0);
    try{
      const saved=JSON.parse(localStorage.getItem(key));
      if(Array.isArray(saved)&&saved.length===widths.length&&saved.every((n,i)=>n===0||
        Number.isInteger(n)&&n>=min[i]&&n<=1400))widths=saved;
    }catch{}
    apply();
  }
  head.forEach((th,index)=>{
    th.dataset.sort=columns[index];
    th.replaceChildren(btn(th.textContent,()=>{
      const t=currentTab();if(!t)return;
      const view=fileView(t);
      view.ascending=view.sort!==th.dataset.sort||!view.ascending;view.sort=th.dataset.sort;
      view.anchor=null;renderFiles();
    },"plain"),columnGrip(th,min[index],1400,(width,save)=>{
      if(width!==null)widths[index]=width;
      apply(save);
    }));
  });
  load();
  window.addEventListener("storage",e=>{if(e.key===key)load();});
}
function initFileTools(){
  const tools=$("files").querySelector(".tools"),wrap=$("entries").closest(".tableWrap");
  const tree=el("nav");tree.id="fileTree";tree.setAttribute("aria-label","远端目录树");
  const body=el("div","fileBody");wrap.before(body);body.append(tree,wrap);
  function control(id,title,glyph,action){
    const button=hint(btn("",e=>action(currentTab(),e),"icon",glyph),title);
    button.id=id;button.setAttribute("aria-label",title);return button;
  }
  function go(t,step){
    const view=fileView(t),i=view.cursor+step;
    if(view.history[i])return browseDirectory(t,view.history[i],i);
  }
  tools.prepend(control("fileFolders","切换目录树","panel",()=>{$("fileTree").hidden=!$("fileTree").hidden;fileView(currentTab()).tree=!$("fileTree").hidden;renderFiles();}),
    control("fileBack","后退","right",t=>go(t,-1)),control("fileNext","前进","right",t=>go(t,1)));
  const filter=field("","按名称筛选，Esc 清除","search");
  filter.id="fileFilter";filter.className="fill";filter.setAttribute("aria-label","筛选远端文件");
  const count=el("span","hint");count.id="fileCount";
  $("path").after(filter,count,
    control("fileHistory","访问历史","folder",showFileHistory),
    control("fileFollow","跟随终端报告的目录","terminal",toggleFileFollow),
    control("fileSearch","按名称筛选","search",t=>fileSearch(t,!fileView(t).searching)),
    control("fileCreate","新建目录","folderPlus",t=>nameRemote(t,true)));
  tools.append(control("fileOptions","更多文件操作","more",(t,e)=>fileMenu(e,t)));
  const queue=btn("传输队列",()=>showFileQueue(currentTab()),"plain");queue.id="fileQueue";queue.append(el("span"));$("cmdTab").after(queue);
  const pause=btn("暂停",pauseFiles);pause.id="filePause";pause.hidden=true;
  const progress=el("progress");progress.max=100;progress.id="fileProgress";progress.hidden=true;
  progress.setAttribute("aria-label","当前传输进度");
  $("cancelTransfer").before(progress,pause);
  $("cancelTransfer").addEventListener("click",()=>{if(fileUI.job)fileUI.job.work.cancelled=true;});
  filter.oninput=()=>{
    const t=currentTab(),view=fileView(t);view.filter=filter.value;
    const query=view.filter.toLowerCase();
    if(selectedFiles(t).some(f=>!f.name.toLowerCase().includes(query)))view.selection.clear();
    view.anchor=null;renderFiles();
  };
  initFileColumns($("files").querySelector(".browser"));
  const all=Object.assign(el("input"),{id:"fileAll",type:"checkbox"});
  all.setAttribute("aria-label","全选当前列表");
  all.onchange=()=>{
    const t=currentTab(),view=fileView(t);
    view.selection=new Set(all.checked?view.visible.map(x=>x.path):[]);syncFileSelection(t);
  };
  $("files").querySelector("th").prepend(all);
  wrap.oncontextmenu=e=>{
    const t=currentTab();if(e.target.closest("tr")||!activeFileTab(t)||t.listing)return;
    const view=fileView(t);view.selection.clear();view.anchor=null;syncFileSelection(t);fileMenu(e,t);
  };
  $("files").onkeydown=guard(e=>{
    const t=currentTab();if(!activeFileTab(t)||t.listing||t.changing||e.isComposing||e.keyCode===229||e.defaultPrevented)return;
    const view=fileView(t),key=e.key.toLowerCase(),modifier=e.ctrlKey||e.metaKey;
    const cmd=modifier&&!e.shiftKey&&!e.altKey,alt=e.altKey&&!modifier&&!e.shiftKey,plain=!modifier&&!e.shiftKey&&!e.altKey;
    let action;
    if(cmd&&key==="f")action=()=>fileSearch(t,true);
    else if(plain&&key==="escape"&&view.searching)action=()=>fileSearch(t,false);
    else if(cmd&&key==="l")action=()=>{fileSearch(t,false);$("path").focus();$("path").select();};
    else if(plain&&e.target===filter&&(key==="arrowdown"||key==="enter"))action=()=>{
      const first=$("entries").rows[0];if(first){first.focus();first.click();}
    };
    else if(e.target.matches("input:not([type=checkbox])"))return;
    else if(alt&&key==="arrowleft")action=()=>go(t,-1);
    else if(alt&&key==="arrowright")action=()=>go(t,1);
    else if(alt&&key==="arrowup")action=()=>$("up").click();
    else if(alt&&key==="arrowdown")action=()=>showFileHistory(t);
    else if(plain&&key==="f5")action=()=>listFiles(t,t.dir);
    else if(modifier&&!e.altKey&&key==="n")action=()=>nameRemote(t,e.shiftKey);
    else if(cmd&&key==="a")action=()=>{all.checked=true;all.onchange();};
    else if(cmd&&key==="v")action=()=>moveRemote(t,view.cut,true);
    else if(plain&&key==="contextmenu"||!modifier&&!e.altKey&&e.shiftKey&&key==="f10")action=()=>{
      const row=e.target.closest("#entries tr");
      if(row&&!row.classList.contains("selected"))row.click();
      fileMenu(e,t,selectedFiles(t));
    };
    else{
      const items=selectedFiles(t),single=items.length===1?items[0]:null;
      if(cmd&&key==="c")action=()=>copyFilePaths(t,items);
      else if(!items.length)return;
      else if(cmd&&key==="x")action=()=>cutRemote(t,items);
      else if(plain&&key==="f2"&&single)action=()=>nameRemote(t,false,single);
      else if(plain&&key==="f4"&&single&&!single.symbolicLink)action=()=>remoteMode(t,single);
      else if(plain&&key==="f6")action=()=>moveRemote(t,items);
      else if(plain&&key==="delete")action=()=>removeRemote(t,items);
    }
    if(action){e.preventDefault();e.stopPropagation();return action();}
  });
  $("modal").addEventListener("close",()=>{if(currentTab()?.browser?.pending)renderFiles();});
}
initFileTools();
