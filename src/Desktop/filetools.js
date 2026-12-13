"use strict";
// Keep browser state, selections and history on the live tab, never in localStorage.
const fileUI={job:null};
function rememberFile(t,path,folder){
  const view=fileView(t);
  view.visits=[{path,folder},...view.visits.filter(x=>x.path!==path)].slice(0,60);
}
async function showFileHistory(t){
  const view=fileView(t),search=field("","搜索文件名或路径","search"),rows=el("div","fileVisits");
  function draw(){
    rows.replaceChildren();
    for(const item of view.visits.filter(x=>x.path.toLowerCase().includes(search.value.toLowerCase()))){
      rows.append(btn(item.path,()=>{search.choice=item;$("form").requestSubmit();},"plain",item.folder?"folder":"file"));
    }
    if(!rows.childElementCount)rows.append(paragraph("没有匹配的历史记录。"));
  }
  search.oninput=draw;draw();
  const answer=await modal("本次会话的访问历史",[search,rows],"关闭",mode=>mode==="alt"?"clear":search.choice,
    {wide:true,only:true,alternative:"清空记录"});
  if(answer==="clear"){view.visits=[];return;}
  if(answer){
    const dir=answer.folder?answer.path:answer.path.slice(0,answer.path.lastIndexOf("/"))||"/";
    if(await listFiles(t,dir)&&!answer.folder){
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
    const name=hint(btn(label,()=>listFiles(t,path),"plain truncate","folder"),path);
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
  $("fileCount").textContent="";
  $("fileAll").disabled=!t||!!t.listing;
  $("fileAll").checked=$("fileAll").indeterminate=false;
  for(const id of ["fileFolders","fileSearch","fileOptions","fileHistory","fileCreate","fileFollow"])$(id).disabled=!t||!!t.listing;
  $("fileQueue").disabled=!t?.browser?.jobs.length;
  $("fileBack").disabled=!view||view.cursor<=0||!!t.listing;
  $("fileNext").disabled=!view||view.cursor>=view.history.length-1||!!t.listing;
  $("fileTree").hidden=!view||!(view.tree??$("files").clientWidth>=680);
  $("fileFolders").setAttribute("aria-pressed",!$("fileTree").hidden);
  $("fileFollow").setAttribute("aria-pressed",!!view?.follow);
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
  view.selection.clear();view.anchor=null;
  renderFiles();
  if(visible){$("fileFilter").focus();$("fileFilter").select();}
  else $("entries").rows[0]?.focus();
}
function watchFileDirectory(t){
  const view=fileView(t);
  function receive(path){
    if(!path.startsWith("/")||path.length>=8192||/\p{Cc}/u.test(path))return;
    view.lastDirectory=absoluteDir(path);
    if(!view.follow)return;
    view.pending=view.lastDirectory===t.dir?null:view.lastDirectory;
    clearTimeout(view.timer);
    view.timer=setTimeout(()=>{
      if(view.pending&&currentTab()===t&&t.stage==="connected"&&!$("modal").open&&!t.listing)renderFiles();
    },120);
  }
  t.term.parser.registerOscHandler(7,value=>{
    const match=/^file:\/\/([^/]*)(\/.*)$/u.exec(value);
    if(match)try{receive(match[1]==="apexshell.local"?match[2]:decodeURIComponent(match[2]));}catch{}
    return true;
  });
  t.term.parser.registerOscHandler(1337,value=>{
    if(value.startsWith("CurrentDir="))receive(value.slice(11));
    return true;
  });
}
function toggleFileFollow(t){
  const view=fileView(t);view.follow=!view.follow;
  view.pending=view.follow&&view.lastDirectory!==t.dir?view.lastDirectory:null;
  renderFiles();
  notify(view.follow?"跟随终端已开启。需要 Shell 报告目录，可从更多菜单启用。":"文件面板已独立浏览。");
}
async function enableFolderReport(t){
  if(!await ask("启用当前 Shell 的目录报告","请确认 "+t.server.name+" 正停在 Bash 或 Zsh 提示符，且没有待提交的输入。将发送一条命令，让当前 Shell 在显示提示符时报告目录，不修改配置文件。","发送命令"))return;
  if(t!==currentTab()||t.stage!=="connected")return;
  const command=String.raw` _apex_pwd() { printf '\033]7;file://apexshell.local%s\007' "$PWD"; }; if [ -n "$BASH_VERSION" ]; then case "$PROMPT_COMMAND" in *_apex_pwd*) ;; *) PROMPT_COMMAND="_apex_pwd; $PROMPT_COMMAND" ;; esac; elif [ -n "$ZSH_VERSION" ]; then autoload -Uz add-zsh-hook && add-zsh-hook precmd _apex_pwd; else echo 'Path sync requires Bash or Zsh'; fi`;
  fileView(t).follow=true;renderFiles();await send(t,command+"\r");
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
  fileView(t).cut=items;renderFiles();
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
  const path=item.path,sessionId=t.id;
  const doc=await api("sftp.openText",{sessionId,path});
  rememberFile(t,path,false);
  const limit=4*1024*1024;
  const editor=Object.assign(el("textarea","remoteText"),{value:doc.text,spellcheck:false,wrap:"off"});
  editor.setAttribute("aria-label","远程文件内容");
  let saved=editor.value,armed=false,saving=false,uploaded=false;
  const position=el("span","hint"),summary=el("span","fill"),needle=field("","查找"),replacement=field("","替换为");
  const findBar=el("div","bar editorFind",needle,btn("上一个",()=>find(true)),btn("下一个",()=>find(false)),replacement,
    btn("替换",()=>replace(false)),btn("全部替换",()=>replace(true)),hint(btn("",()=>hideFind(),"icon","x"),"隐藏查找"));
  findBar.hidden=true;
  function update(){
    const prefix=editor.value.slice(0,editor.selectionStart);
    position.textContent="第 "+(prefix.split("\n").length)+" 行，第 "+(prefix.length-prefix.lastIndexOf("\n"))+" 列　"+doc.format;
    summary.textContent=editor.value!==saved?"尚未保存":uploaded?"已保存到服务器":"最多 4 MiB";
  }
  function dirty(){
    armed=false;
    $("actions").firstChild.textContent="关闭";update();
  }
  function showFind(withReplace){
    findBar.hidden=false;
    const text=editor.value.slice(editor.selectionStart,editor.selectionEnd);
    if(text&&text.length<=1024&&!text.includes("\n"))needle.value=text;
    const focus=withReplace?replacement:needle;focus.focus();focus.select();
  }
  function hideFind(){findBar.hidden=true;editor.focus();}
  function find(back){
    const query=needle.value;
    if(!query){showFind(false);return;}
    const text=editor.value,from=editor.selectionStart;
    let index=back?(from?text.lastIndexOf(query,from-1):-1):text.indexOf(query,editor.selectionEnd);
    if(index<0)index=back?text.lastIndexOf(query):text.indexOf(query);
    if(index<0){$("problem").textContent="未找到匹配文本。";return;}
    $("problem").textContent="";
    editor.focus();editor.setSelectionRange(index,index+query.length);
    const line=text.slice(0,index).split("\n").length;
    editor.scrollTop=Math.max(0,(line-1)*parseFloat(getComputedStyle(editor).lineHeight)-editor.clientHeight/2);
    update();
  }
  function replace(all){
    if(!needle.value||saving)return;
    const text=editor.value,query=needle.value,next=replacement.value;
    if(all){
      let count=0,pos=0;
      while((pos=text.indexOf(query,pos))!==-1){count++;pos+=query.length;}
      if(!count){$("problem").textContent="未找到匹配文本。";return;}
      if(text.length+(next.length-query.length)*count>limit){$("problem").textContent="替换后超过编辑器容量。";return;}
      editor.value=text.replaceAll(query,()=>next);dirty();
      summary.textContent="已替换 "+count+" 处，尚未保存";
    }else{
      if(text.slice(editor.selectionStart,editor.selectionEnd)===query){
        editor.setRangeText(next,editor.selectionStart,editor.selectionEnd,"end");dirty();
      }
      find(false);
    }
  }
  async function save(){
    if(saving)throw new Error("请等待本次保存完成。");
    if(editor.value===saved)return true;
    if(editor.value.length>limit)throw new Error("编辑后超过 4 MiB，未写入。");
    saving=editor.readOnly=true;summary.textContent="正在核对远端版本…";
    try{
      const result=await api("sftp.saveText",{sessionId,path,documentId:doc.documentId,text:editor.value});
      doc.documentId=result.documentId;saved=editor.value;uploaded=true;
      $("problem").textContent="";dirty();return true;
    }finally{saving=editor.readOnly=false;update();}
  }
  const area=el("div","remoteEditor",el("div","bar",hint(el("code","fill truncate",path),path),
    btn("查找替换",()=>showFind(false),"plain","search")),findBar,editor,el("div","bar",summary,position));
  area.onkeydown=async e=>{
    const key=e.key.toLowerCase(),cmd=e.ctrlKey||e.metaKey;
    if(cmd&&key==="s"){e.preventDefault();try{await save();}catch(err){$("problem").textContent=err.message;}}
    if(cmd&&(key==="f"||key==="h")){e.preventDefault();showFind(key==="h");}
    if(key==="f3"||key==="enter"&&[needle,replacement].includes(e.target)){e.preventDefault();find(e.shiftKey);}
    if(key==="escape"&&!findBar.hidden){e.preventDefault();hideFind();}
  };
  editor.oninput=dirty;editor.onkeyup=editor.onclick=editor.onselect=update;
  const protect=e=>{if(saving||editor.value!==saved){e.preventDefault();e.returnValue=false;}};
  window.addEventListener("beforeunload",protect);
  await modal("编辑远端文本 · "+t.server.name,[area],"保存并关闭",save,{
    wide:true,cancelText:"关闭",ready:update,valid:()=>t.stage==="connected",
    canClose:()=>{
      if(saving)return false;
      if(editor.value===saved||armed)return true;
      armed=true;$("problem").textContent="仍有未保存的修改。再次关闭将放弃修改。";
      $("actions").firstChild.textContent="放弃修改";return false;
    }
  }).finally(()=>window.removeEventListener("beforeunload",protect));
  if(uploaded&&t.dir)await listFiles(t,t.dir);
}
function fileMenu(e,t,items=[]){
  if(!t?.dir||t.stage!=="connected"||t.listing)return;
  const view=fileView(t),item=items.length===1?items[0]:null;
  const actions=[];
  if(item){
    if(item.directory)actions.push(["folder","打开目录",()=>listFiles(t,item.path)]);
    else if(!item.symbolicLink)actions.push(["edit","编辑文本",()=>editRemote(t,item)]);
    actions.push(["edit","重命名",()=>nameRemote(t,false,item)]);
    if(!item.symbolicLink)actions.push(["settings","属性与权限",()=>remoteMode(t,item)]);
  }
  if(items.length)actions.push(["download","下载所选项目",()=>download(t,items[0])],
    ["file","剪切",()=>cutRemote(t,items)],["folder","移动到…",()=>moveRemote(t,items)]);
  if(view.cut.length)actions.push(["folder","粘贴 "+view.cut.length+" 项",()=>moveRemote(t,view.cut,true)]);
  actions.push(["file",items.length?"复制所选路径":"复制目录路径",()=>copyFilePaths(t,items)]);
  if(items.length)actions.push(["trash","删除所选项目",()=>removeRemote(t,items)]);
  actions.push(null,["file","新建文件",()=>nameRemote(t,false)],["folderPlus","新建目录",()=>nameRemote(t,true)],
    ["upload","上传文件",()=>upload(t)],["upload","上传文件夹",()=>upload(t,true)]);
  if(!items.length)actions.push(null,["search",view.hidden?"隐藏点文件":"显示隐藏文件",()=>{
    view.hidden=!view.hidden;view.selection.clear();view.anchor=null;renderFiles();
  }],["folder","访问历史",()=>showFileHistory(t)],
    ["terminal",view.follow?"取消跟随终端":"跟随终端目录",()=>toggleFileFollow(t)],
    ["terminal","启用 Bash / Zsh 目录报告…",()=>enableFolderReport(t)]);
  menu(e,actions);
}
function showFileProgress(job){
  fileUI.job=job;
  $("fileProgress").hidden=$("filePause").hidden=!job;
  $("fileProgress").removeAttribute("value");
  $("filePause").textContent="暂停";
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
  const job=fileUI.job;
  if(!job)return;
  const result=await api(job.paused?"sftp.resume":"sftp.pause",{operationId:app.transfer});
  if(!result.active||fileUI.job!==job)return;
  job.paused=!job.paused;job.state=job.paused?"已暂停":"传输中";
  $("filePause").textContent=job.paused?"继续":"暂停";status(job.state+"　"+(job.progress||job.name));
}
async function showFileQueue(t){
  const view=fileView(t),list=el("div","fileVisits");
  const active=()=>fileUI.job&&view.jobs.includes(fileUI.job);
  const toggle=btn("暂停",async()=>{if(active()){await pauseFiles();draw();}});
  const cancel=btn("取消余下任务",()=>{if(active())$("cancelTransfer").click();});
  const controls=el("div","bar",toggle,cancel);
  let previous;
  function draw(){
    controls.hidden=!active();
    toggle.textContent=fileUI.job?.paused?"继续":"暂停";
    const rows=view.jobs.map(j=>[j.name,j.state+(fileUI.job===j&&j.progress?"　"+j.progress:"")]);
    const signature=JSON.stringify(rows);
    if(signature===previous)return;
    previous=signature;list.replaceChildren(...rows.map(([name,state])=>el("div","fileJob",el("b","",name),paragraph(state))));
  }
  draw();
  const timer=setInterval(draw,250);
  try{
    await modal("本次会话的传输队列",[controls,list],"关闭",()=>true,{wide:true,only:true});
  }finally{clearInterval(timer);}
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
    if(view.history[i])return listFiles(t,view.history[i],i);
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
  const queue=btn("传输队列",()=>showFileQueue(currentTab()),"plain");queue.id="fileQueue";$("cmdTab").after(queue);
  const pause=btn("暂停",pauseFiles);pause.id="filePause";pause.hidden=true;
  const progress=el("progress");progress.max=100;progress.id="fileProgress";progress.hidden=true;
  progress.setAttribute("aria-label","当前传输进度");
  $("cancelTransfer").before(progress,pause);
  $("cancelTransfer").addEventListener("click",()=>{if(fileUI.job)fileUI.job.work.cancelled=true;});
  filter.oninput=()=>{
    const view=fileView(currentTab());view.filter=filter.value;
    view.selection.clear();view.anchor=null;renderFiles();
  };
  const columns=["name","size","modifiedUtc","mode"];
  $("files").querySelectorAll("th").forEach((th,index)=>{
    th.dataset.sort=columns[index];
    th.replaceChildren(btn(th.textContent,()=>{
      const t=currentTab();if(!t)return;
      const view=fileView(t);
      view.ascending=view.sort!==th.dataset.sort||!view.ascending;view.sort=th.dataset.sort;
      view.anchor=null;renderFiles();
    },"plain"));
  });
  const all=Object.assign(el("input"),{id:"fileAll",type:"checkbox"});
  all.setAttribute("aria-label","全选当前列表");
  all.onchange=()=>{
    const t=currentTab(),view=fileView(t);
    view.selection=new Set(all.checked?view.visible.map(x=>x.path):[]);syncFileSelection(t);
  };
  $("files").querySelector("th").prepend(all);
  wrap.oncontextmenu=e=>{if(!e.target.closest("tr"))fileMenu(e,currentTab());};
  $("files").onkeydown=guard(e=>{
    const t=currentTab();if(t?.stage!=="connected"||t.listing)return;
    const view=fileView(t),cmd=e.ctrlKey||e.metaKey,key=e.key.toLowerCase();
    let action;
    if(cmd&&key==="f")action=()=>fileSearch(t,true);
    else if(key==="escape"&&view.searching)action=()=>fileSearch(t,false);
    else if(cmd&&key==="l")action=()=>{fileSearch(t,false);$("path").focus();$("path").select();};
    else if(e.target.matches("input:not([type=checkbox])"))return;
    else if(e.altKey&&key==="arrowleft")action=()=>go(t,-1);
    else if(e.altKey&&key==="arrowright")action=()=>go(t,1);
    else if(e.altKey&&key==="arrowup")action=()=>$("up").click();
    else if(e.altKey&&key==="arrowdown")action=()=>showFileHistory(t);
    else if(key==="f5")action=()=>listFiles(t,t.dir);
    else if(cmd&&key==="n")action=()=>nameRemote(t,e.shiftKey);
    else if(cmd&&key==="a")action=()=>{all.checked=true;all.onchange();};
    else if(cmd&&key==="v")action=()=>moveRemote(t,view.cut,true);
    else{
      const items=selectedFiles(t),single=items.length===1?items[0]:null;
      if(!items.length)return;
      if(cmd&&key==="c")action=()=>copyFilePaths(t,items);
      else if(cmd&&key==="x")action=()=>cutRemote(t,items);
      else if(key==="f2"&&single)action=()=>nameRemote(t,false,single);
      else if(key==="f4"&&single&&!single.symbolicLink)action=()=>remoteMode(t,single);
      else if(key==="f6")action=()=>moveRemote(t,items);
      else if(key==="delete")action=()=>removeRemote(t,items);
    }
    if(action){e.preventDefault();e.stopPropagation();return action();}
  });
  $("modal").addEventListener("close",()=>{if(currentTab()?.browser?.pending)renderFiles();});
}
initFileTools();
