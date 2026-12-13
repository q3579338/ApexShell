"use strict";
// The native textarea owns the document, selection, IME and undo stack. Visible
// lines are painted with text nodes only. The outline never changes its value.
const remoteCode=(()=>{
  const keywords=new Set(("if then elif else fi case esac while do done for in export local function return break continue "+
    "true false null undefined none class struct public private protected static void int string bool new this let const var "+
    "import from as async await try catch finally throw default switch yield def lambda pass raise except with and or not "+
    "package func interface namespace using enum extends implements type select insert into values update set delete where join on "+
    "group by order limit create table drop alter begin end").split(" "));
  function syntax(path){
    const name=path.split("/").at(-1).toLowerCase();
    if(/^(dockerfile|makefile|\.env(\..*)?|\.bashrc|\.zshrc|\.profile)$|\.(sh|bash|zsh|fish|yml|yaml|conf|cfg|env|ini|properties|toml|service|py|rb|pl|ps1)$/.test(name))return "config";
    if(/\.(xml|html?|svg|xhtml|xaml|csproj|vue)$/.test(name))return "markup";
    if(/\.(sql|lua)$/.test(name))return "sql";
    if(/\.(c|h|cpp|hpp|cc|cs|java|kt|go|rs|swift|js|jsx|cjs|mjs|ts|tsx|css|scss|php|json|jsonc|jsonl)$/.test(name))return "code";
    return "";
  }
  function paint(row,text,mode){
    const pattern=/["'`#]|\/\/|\/\*|<!--|--|\$[\w{}]+|[a-zA-Z_][\w.-]*|\d+(?:\.\d+)?/g;
    let token,start=0;
    while((token=pattern.exec(text))){
      const word=token[0],i=token.index;
      let end=pattern.lastIndex,kind;
      if((word==="#"&&mode==="config")||(word==="//"&&mode==="code")||(word==="--"&&mode==="sql")){
        kind="comment";end=text.length;
      }else if(word==="/*"&&mode==="code"||word==="<!--"&&mode==="markup"){
        const close=word==="/*"?"*/":"-->",at=text.indexOf(close,end);
        kind="comment";end=at<0?text.length:at+close.length;
      }else if(word==='"'||word==="'"||word==="`"){
        while(end<text.length){
          const ch=text[end++];
          if(ch===word)break;
          if(ch==="\\"&&end<text.length)end++;
        }
        kind=/^\s*:/.test(text.slice(end))?"key":"string";
      }else if(/^\d/.test(word))kind="number";
      else if(word.startsWith("$"))kind="variable";
      else if(mode==="markup"&&(text[i-1]==="<"||text.slice(i-2,i)==="</"))kind="keyword";
      else if(/^\s*[:=]/.test(text.slice(end)))kind="key";
      else if(keywords.has(word.toLowerCase()))kind="keyword";
      if(!kind)continue;
      if(i>start)row.append(text.slice(start,i));
      row.append(el("span","token-"+kind,text.slice(i,end)));
      start=pattern.lastIndex=end;
    }
    if(start<text.length)row.append(text.slice(start));
  }

  return function(editor,path){
    const mode=syntax(path),numbers=el("div"),lines=el("div"),ink=el("div","editorPaint",lines);
    const gutter=el("div","editorGutter",numbers),body=el("div","editorBody",ink,editor);
    const outline=el("div","editorOutline"),spacer=el("div");
    const surface=el("div","editorSurface",gutter,body,outline);
    gutter.setAttribute("aria-hidden","true");ink.setAttribute("aria-hidden","true");
    outline.append(spacer);outline.tabIndex=0;outline.hidden=true;
    let text="",starts=new Uint32Array(1024),count=1,folds=null,first=-1,last=-1,composing=false;
    function index(){
      if(text===editor.value)return;
      text=editor.value;count=1;
      for(let i=text.indexOf("\n");i!==-1;i=text.indexOf("\n",i+1)){
        if(count===starts.length){
          const next=new Uint32Array(count*2);next.set(starts);starts=next;
        }
        starts[count++]=i+1;
      }
      first=-1;
      gutter.style.width="calc("+Math.max(2,String(count).length)+"ch + 22px)";
    }
    function locate(offset){
      let lo=0,hi=count;
      while(hi-lo>1){
        const mid=(lo+hi)>>>1;
        if(starts[mid]<=offset)lo=mid;else hi=mid;
      }
      return {row:lo,column:offset-starts[lo]+1};
    }
    function content(i){return text.slice(starts[i],i+1<count?starts[i+1]-1:text.length);}
    function draw(){
      const view=folds?outline:editor;
      if(!view.clientHeight)return;
      const height=parseFloat(getComputedStyle(editor).lineHeight);
      const from=Math.max(0,Math.floor(view.scrollTop/height)-2);
      const to=Math.min(folds?folds.length:count,from+Math.ceil(view.clientHeight/height)+5);
      const y=8+from*height-view.scrollTop;
      numbers.style.transform="translateY("+y+"px)";
      lines.style.transform="translate("+(10-view.scrollLeft)+"px,"+y+"px)";
      if(from===first&&to===last)return;
      first=from;last=to;
      const rows=document.createDocumentFragment(),labels=document.createDocumentFragment();
      // A minified file or very dense page stays native. Avoid a large token
      // tree, and keep all editing, line numbers and horizontal scrolling.
      let tint=!!mode&&!composing&&!folds,budget=24000;
      for(let n=from;n<to;n++){
        const i=folds?folds[n]:n;
        labels.append(el("div","",String(i+1)));
        if(!tint&&!folds)continue;
        const value=content(i),row=el("div","editorLine");
        if(folds){
          const hidden=(folds[n+1]??count)-i-1;
          row.dataset.line=i;row.append(value);
          if(hidden)row.append(el("span","foldBadge","… +"+hidden));
        }else{
          budget-=value.length;
          if(value.length>4096||budget<0){tint=false;continue;}
          paint(row,value,mode);
        }
        rows.append(row);
      }
      numbers.replaceChildren(labels);
      if(folds){
        spacer.style.paddingTop=(8+from*height)+"px";
        spacer.replaceChildren(rows);
      }else{
        lines.replaceChildren(...(tint?[rows]:[]));
        body.classList.toggle("tinted",tint);
      }
    }
    function refresh(){index();draw();}
    function reveal(offset){
      const row=locate(offset).row;
      editor.scrollTop=Math.max(0,row*parseFloat(getComputedStyle(editor).lineHeight)-editor.clientHeight/2);
      draw();
    }
    function expand(){
      if(!folds)return;
      folds=null;first=-1;outline.hidden=true;body.hidden=false;
      spacer.replaceChildren();draw();
    }
    function collapse(){
      const rows=new Uint32Array(count);
      let n=0,depth=Infinity,hidden=false,last=-1;
      for(let i=0;i<count;i++){
        const value=content(i),indent=value.search(/\S/);
        if(indent<0)continue;
        if(indent>depth){hidden=true;last=i;continue;}
        // Preserve blank lines between blocks and the final empty line.
        for(let j=last+1;j<i;j++)rows[n++]=j;
        rows[n++]=i;depth=indent;
        last=i;
      }
      if(!hidden)return false;
      for(let j=last+1;j<count;j++)rows[n++]=j;
      folds=rows.subarray(0,n);first=-1;
      const height=parseFloat(getComputedStyle(editor).lineHeight);
      spacer.style.height=(16+n*height)+"px";
      body.hidden=true;outline.hidden=false;outline.scrollTop=0;
      outline.focus();draw();return true;
    }
    function jump(row){
      expand();editor.focus();
      editor.setSelectionRange(starts[row],starts[row]);reveal(starts[row]);
    }
    outline.onclick=e=>{
      const row=e.target.closest(".editorLine");
      if(row)jump(Number(row.dataset.line));
    };
    outline.onkeydown=e=>{
      if(e.key==="Enter"){
        e.preventDefault();jump(folds[Math.floor(outline.scrollTop/parseFloat(getComputedStyle(editor).lineHeight))]);
      }
    };
    editor.addEventListener("compositionstart",()=>{composing=true;first=-1;draw();});
    editor.addEventListener("compositionend",()=>{composing=false;first=-1;refresh();});
    editor.onscroll=outline.onscroll=draw;
    const resize=new ResizeObserver(draw);
    resize.observe(surface);
    return {surface,outline,refresh,locate,reveal,expand,collapse,get folded(){return !!folds;},dispose(){resize.disconnect();}};
  };
})();
