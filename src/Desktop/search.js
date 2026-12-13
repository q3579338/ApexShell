"use strict";
// Query the existing xterm buffers on demand. Don't mirror scrollback into the main process.
function logicalLine(buffer,index){
  let text="";
  for(let i=index;i<buffer.length;i++){
    const continued=buffer.getLine(i+1)?.isWrapped;
    text+=buffer.getLine(i).translateToString(!continued);
    if(!continued)break;
  }
  return text;
}
const queryByOwner=new Map();
async function collectTerminalMatches({key,query,owner,matchCase}){
  queryByOwner.set(owner,key);
  const hits=[],needle=matchCase?query:query.toLowerCase();
  let tick=performance.now();
  for(const t of app.tabs.values()){
    const buffer=t.term.buffer.active;
    let count=0;
    for(let row=buffer.length-1;row>=0;row--){
      if(row%32===0&&performance.now()-tick>8){
        await new Promise(resolve=>setTimeout(resolve,0));
        if(queryByOwner.get(owner)!==key)return;
        if(!app.tabs.has(t.id))break;
        tick=performance.now();
      }
      if(buffer.getLine(row)?.isWrapped)continue;
      const text=logicalLine(buffer,row);
      const index=(matchCase?text:text.toLowerCase()).indexOf(needle);
      if(index<0)continue;
      hits.push({id:t.id,name:t.server.name,row,preview:text.slice(Math.max(0,index-72),index+220)});
      if(++count>=10||hits.length===80)break;
    }
    if(hits.length===80)break;
  }
  queryByOwner.delete(owner);
  await api("app.matches",{key,hits});
}
function revealTerminalMatch({id,row,preview}){
  const t=app.tabs.get(id);
  if(!t||$("modal").open){notify(t?"请先关闭当前对话框。":"标签已关闭或移至其他窗口。");return;}
  activate(id);
  const buffer=t.term.buffer.active;
  const found=i=>!buffer.getLine(i)?.isWrapped&&logicalLine(buffer,i).includes(preview);
  // Scrolling output and a window resize can both change the line index.
  if(!found(row)){
    row=buffer.length-1;
    while(row>=0&&!found(row))row--;
    if(row<0){notify("匹配的内容已滚出缓冲区。");return;}
  }
  let end=row;
  while(buffer.getLine(end+1)?.isWrapped)end++;
  t.term.scrollToLine(Math.max(0,row-Math.floor(t.term.rows/3)));
  t.term.selectLines(row,end);
}
async function searchTerminals(initial=""){
  const text=field(initial.slice(0,128),uiText("搜索所有终端"),"search"),match=check("Aa");
  text.maxLength=128;text.className="fill";
  const list=el("div","termResults"),note=paragraph("每个窗口最多显示 80 行，每个标签最多 10 行。");
  let done,ticket=0;
  async function run(){
    const serial=++ticket,query=text.value;
    list.replaceChildren();
    if(!query.trim()){note.textContent=uiText("搜索所有终端");return;}
    note.textContent=uiText("正在搜索…");
    const {items,missing}=await api("app.search",{query,matchCase:match.firstChild.checked});
    if(serial!==ticket||!list.isConnected)return;
    note.textContent=(items.length?items.length+" 条匹配　·　每个标签最多 10 行":uiText("暂无匹配结果"))+
      (missing?"　"+missing+" 个窗口未响应":"");
    for(const hit of items){
      const row=btn("",()=>done(hit),"item");
      row.append(el("span","truncate","W"+hit.windowId+" · "+hit.name),el("code","truncate",hit.preview));
      row.title=hit.preview;list.append(row);
    }
  }
  text.onkeydown=guard(e=>{if(e.key==="Enter"){e.preventDefault();return run();}});
  text.oninput=()=>{ticket++;list.replaceChildren();note.textContent="";};
  match.onchange=guard(run);
  const result=await modal(uiText("跨窗口搜索"),[el("div","bar",text,match,btn(uiText("搜索"),run,"","search")),note,list],
    "关闭",()=>null,{wide:true,only:true,ready:finish=>{done=finish;if(initial)guard(run)();}});
  if(result)await api("app.reveal",result);
}
