"use strict";
// Query the existing xterm buffers on demand. Don't mirror scrollback into the main process.
function logicalLine(buffer,index){
  let text="";
  for(let i=index;i<buffer.length;i++){
    const continued=i+1<buffer.length&&buffer.getLine(i+1)?.isWrapped;
    text+=buffer.getLine(i).translateToString(!continued);
    if(!continued)break;
  }
  return text;
}
const queryByOwner=new Map();
async function collectTerminalMatches({key,query,owner,matchCase}){
  if(!app.state?.unlocked){queryByOwner.delete(owner);return api("app.matches",{key,hits:[]});}
  queryByOwner.set(owner,key);
  try{return await scanTerminalMatches(key,query,owner,matchCase);}
  finally{if(queryByOwner.get(owner)===key)queryByOwner.delete(owner);}
}
async function scanTerminalMatches(key,query,owner,matchCase){
  const hits=[],needle=matchCase?query:query.toLowerCase();
  let tick=performance.now();
  for(const t of app.tabs.values()){
    const buffer=t.term.buffer.active;
    let count=0;
    for(let row=buffer.length-1;row>=0;row--){
      if(row%32===0&&performance.now()-tick>8){
        await new Promise(resolve=>setTimeout(resolve,0));
        if(queryByOwner.get(owner)!==key)return;
        if(app.tabs.get(t.id)!==t){hits.length-=count;break;}
        tick=performance.now();
      }
      if(row>=buffer.length)continue;
      if(row&&buffer.getLine(row)?.isWrapped)continue;
      const text=logicalLine(buffer,row);
      const index=(matchCase?text:text.toLowerCase()).indexOf(needle);
      if(index<0)continue;
      hits.push({id:t.id,name:t.server.name,row,preview:text.slice(Math.max(0,index-72),index+220)});
      if(++count>=25||hits.length>=2500)break;
    }
    if(hits.length>=2500)break;
  }
  await api("app.matches",{key,hits});
}
function revealTerminalMatch({id,row,preview}){
  const t=app.tabs.get(id);
  if(!t||$("modal").open){notify(t?"请先关闭当前对话框。":"标签已关闭或移至其他窗口。");return;}
  activate(id);
  const buffer=t.term.buffer.active;
  const found=i=>i>=0&&i<buffer.length&&(!i||!buffer.getLine(i)?.isWrapped)&&logicalLine(buffer,i).includes(preview);
  // Scrolling output and a window resize can both change the line index.
  if(!found(row)){
    row=buffer.length-1;
    while(row>=0&&!found(row))row--;
    if(row<0){notify("匹配的内容已滚出缓冲区。");return;}
  }
  let end=row;
  while(end+1<buffer.length&&buffer.getLine(end+1)?.isWrapped)end++;
  t.term.scrollToLine(Math.max(0,row-Math.floor(t.term.rows/3)));
  t.term.selectLines(row,end);
}

function highlightHit(node,hit,query,sensitive){
  const source=hit.preview;
  const match=sensitive?source.indexOf(query):source.toLowerCase().indexOf(query.toLowerCase());
  if(match<0){node.textContent=source;return;}
  node.replaceChildren(source.slice(0,match),el("mark","",source.slice(match,match+query.length)),source.slice(match+query.length));
}
async function searchTerminals(initial=""){
  const text=field(initial.slice(0,128),uiText("搜索所有终端"),"search"),match=check("Aa");
  text.maxLength=128;text.className="fill";
  const list=el("div","termResults"),note=paragraph(tr("每个标签最多显示最近 25 条匹配。","Up to 25 recent matches per tab.","每個分頁最多顯示最近 25 個相符結果。"));
  const preview=el("pre","hitText"),pager=el("div","bar"),pageSize=80;
  preview.hidden=pager.hidden=true;
  match.title=tr("区分大小写","Match case","區分大小寫");
  list.setAttribute("role","listbox");
  let done,ticket=0,items=[],page=0;
  function clear(){
    items=[];page=0;list.replaceChildren();pager.hidden=preview.hidden=true;
    pager.replaceChildren();preview.replaceChildren();
  }
  function draw(){
    list.replaceChildren();pager.replaceChildren();
    const query=text.value,sensitive=match.firstChild.checked;
    const pages=Math.ceil(items.length/pageSize);
    pager.hidden=pages<=1;
    if(pages>1){
      const prev=btn(tr("上一页","Previous","上一頁"),()=>{if(page>0){page--;draw();}});
      const next=btn(tr("下一页","Next","下一頁"),()=>{if(page+1<pages){page++;draw();}});
      prev.disabled=!page;next.disabled=page===pages-1;
      pager.append(prev,el("span","hint",(page+1)+" / "+pages),next);
    }
    const choose=row=>{
      list.querySelector('[aria-selected=true]')?.removeAttribute("aria-selected");
      row.setAttribute("aria-selected","true");preview.hidden=false;
      highlightHit(preview,row.hit,query,sensitive);
    };
    for(const hit of items.slice(page*pageSize,(page+1)*pageSize)){
      const row=btn("",()=>done(hit),"item"),snippet=el("code","truncate");
      highlightHit(snippet,hit,query,sensitive);
      row.hit=hit;row.title=hit.preview;row.setAttribute("role","option");
      row.append(el("span","truncate","W"+hit.windowId+" · "+hit.name+" · "+(hit.row+1)),snippet);
      row.onfocus=row.onmouseenter=()=>choose(row);
      row.onkeydown=e=>{
        if(e.key==="ArrowDown"||e.key==="ArrowUp"){
          e.preventDefault();(e.key==="ArrowDown"?row.nextElementSibling:row.previousElementSibling)?.focus();
        }
      };
      list.append(row);
    }
    list.scrollTop=0;if(list.firstChild)choose(list.firstChild);
  }
  async function run(){
    const serial=++ticket,query=text.value;
    clear();
    if(!query.trim()){note.textContent=uiText("搜索所有终端");return;}
    note.textContent=uiText("正在搜索…");
    const found=await api("app.search",{query,matchCase:match.firstChild.checked});
    if(serial!==ticket||!list.isConnected)return;
    items=found.items;
    note.textContent=(items.length?tr(items.length+" 条匹配 · 每个标签最多 25 条",items.length+" matches · up to 25 per tab",items.length+" 個相符結果 · 每個分頁最多 25 個"):uiText("暂无匹配结果"))+
      (found.limited?tr(" · 已达总数上限"," · result limit reached"," · 已達結果上限"):"")+
      (found.missing?tr(" · 未响应窗口 "," · unresponsive windows "," · 未回應視窗 ")+found.missing:"");
    draw();
  }
  text.onkeydown=guard(e=>{
    if(e.isComposing||e.keyCode===229)return;
    if(e.key==="Enter"){e.preventDefault();return run();}
    if(e.key==="ArrowDown"&&list.firstChild){e.preventDefault();list.firstChild.focus();}
  });
  text.oninput=()=>{ticket++;clear();note.textContent="";};
  match.onchange=guard(run);
  const result=await modal(uiText("跨窗口搜索"),[el("div","bar",text,match,btn(uiText("搜索"),run,"","search")),note,pager,list,preview],
    "关闭",()=>null,{wide:true,only:true,ready:finish=>{done=finish;if(initial)guard(run)();}});
  if(result)await api("app.reveal",result);
}
