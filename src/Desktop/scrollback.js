"use strict";
// xterm 6.0 stores three 32-bit words per cell, even for empty columns.
// Keep its parser and circular list. Only replace off-screen history rows,
// so reflow, cursor state, markers and the alternate screen stay with xterm.
const terminalHistory=(()=>{
  const packed=Symbol("packed cells"),pending=new Map(),lastScanned=new WeakMap();
  let nativeLine,compactLine,listType,timer,scratch=new Uint32Array();

  function compatible(buffer){
    const list=buffer._buffer?.lines;
    if(!list||typeof list.get!=="function"||typeof list.set!=="function"||
      list.get!==list.constructor?.prototype?.get||list.set!==list.constructor?.prototype?.set)return false;
    if(listType)return list.constructor===listType;
    const sample=buffer.getLine(0)?._line;
    if(!sample||list.get(0)!==sample)return false;
    // The browser bundle has no version export. Pin the actual CircularList
    // and BufferLine implementations from @xterm/xterm 6.0.0. A different
    // vendor build must keep native rows until its layout has been verified.
    let hash=2166136261;
    for(const type of [list.constructor,sample.constructor]){
      if(typeof type!=="function")return false;
      const source=Function.prototype.toString.call(type);
      for(let i=0;i<source.length;i++)hash=Math.imul(hash^source.charCodeAt(i),16777619);
    }
    if((hash>>>0)!==0x9a78be8f)return false;
    listType=list.constructor;
    nativeLine=Object.getPrototypeOf(sample);
    compactLine=Object.create(nativeLine,{
      _data:{get:restore,set:replaceData},
      translateToString:{value:readText}
    });
    return true;
  }
  function expand(line,data=new Uint32Array(line.length*3),length=data.length){
    const words=line[packed];
    let i=0;
    for(let j=1;j<words.length;){
      let count=words[j++];
      const fg=words[j++],bg=words[j++];
      while(count--){data[i++]=words[j++];data[i++]=fg;data[i++]=bg;}
    }
    for(;i<length;i++)data[i]=data[i-3];
    return data;
  }
  function replaceData(value){
    Object.defineProperty(this,"_data",{value,writable:true,configurable:true,enumerable:true});
    this[packed]=null;
  }
  function restore(){
    const data=expand(this);
    replaceData.call(this,data);
    return data;
  }
  // A read-only text search should not permanently expand every terminal.
  // Delegate to xterm so wide, combined and wrapped characters keep its rules.
  function readText(trim,start,end,columns){
    if(!this[packed])return nativeLine.translateToString.call(this,trim,start,end,columns);
    const row=Object.create(nativeLine),size=this.length*3;
    if(scratch.length<size)scratch=new Uint32Array(size);
    row.length=this.length;row._combined=this._combined;
    if(trim)end=Math.min(end??row.length,this[packed][0]);
    row._data=expand(this,scratch,Math.min(size,(end??row.length)*3));
    try{return row.translateToString(false,start,end,columns);}
    finally{scratch.fill(0,0,size);}
  }
  function compress(line){
    if(!line||line[packed])return;
    const proto=Object.getPrototypeOf(line);
    if(proto!==nativeLine&&proto!==compactLine)return;
    const data=Object.getOwnPropertyDescriptor(line,"_data")?.value;
    if(!(data instanceof Uint32Array)||data.length!==3*line.length||!line._combined||!line._extendedAttrs||
      typeof line.isWrapped!=="boolean"||Reflect.ownKeys(line).length!==(proto===nativeLine?5:6))return;
    // Fold identical trailing cells, then store runs of equal attributes
    // as [count, foreground, background, ...unaltered content words].
    let end=data.length;
    while(end>3&&data[end-3]===data[end-6]&&data[end-2]===data[end-5]&&data[end-1]===data[end-4])end-=3;
    let size=end/3;
    for(let i=0;i<end;i+=3)if(!i||data[i+1]!==data[i-2]||data[i+2]!==data[i-1])size+=3;
    if(size+32>=data.length)return;
    const words=new Uint32Array(size+1);
    words[0]=line.getTrimmedLength();
    let run=0;
    for(let i=0,j=1;i<end;i+=3){
      if(!i||data[i+1]!==data[i-2]||data[i+2]!==data[i-1]){
        run=j++;words[j++]=data[i+1];words[j++]=data[i+2];
      }
      words[run]++;words[j++]=data[i];
    }
    const row=Object.create(compactLine);
    row[packed]=words;
    row.length=line.length;row.isWrapped=line.isWrapped;
    row._combined=line._combined;row._extendedAttrs=line._extendedAttrs;
    return row;
  }
  function packBlock(t,job){
    const buffer=t.term.buffer.normal;
    if(!compatible(buffer)){pending.delete(t);return;}
    const list=buffer._buffer.lines;
    if(job.end==null){
      job.end=buffer.baseY;
      // The ring recycles BufferLine objects. A marker tracks the row and
      // expires when it leaves the ring, even if the same object is reused.
      const previous=lastScanned.get(t);
      job.stop=!job.full&&previous?.cols===t.term.cols&&!previous.marker.isDisposed?previous.marker.line:-1;
      previous?.marker.dispose();
      lastScanned.delete(t);
      if(buffer.baseY&&t.term.buffer.active.type==="normal"){
        const marker=t.term.registerMarker(-buffer.cursorY-1);
        if(marker)lastScanned.set(t,{cols:t.term.cols,marker});
      }
      job.dirty=false;
    }
    job.end=Math.min(job.end,buffer.baseY);
    for(let n=0;job.end>0&&n<64;n++){
      const line=list.get(--job.end);
      if(job.end===job.stop||(!job.full&&line?.[packed])){job.end=0;break;}
      const row=compress(line);
      if(row)list.set(job.end,row);
    }
    if(!job.end){
      pending.delete(t);
      if(job.dirty)pending.set(t,{});
    }
  }
  // Coalesce bursts of output. Subsequent passes stop at the previously
  // scanned history, and one shared timer yields to input between batches.
  function run(){
    const deadline=performance.now()+4;
    while(pending.size&&performance.now()<deadline){
      const [t,job]=pending.entries().next().value;
      if(app.tabs.get(t.id)!==t||t.closing||t.moving||!t.pane.classList.contains("sleeping")){
        pending.delete(t);continue;
      }
      try{packBlock(t,job);}
      catch{
        // Allocation or adapter failure must leave the current native row
        // intact and must not strand the rest of the queue.
        pending.delete(t);
      }
    }
    timer=pending.size?setTimeout(run,0):null;
  }
  function schedule(t,full=false){
    if(app.tabs.get(t.id)!==t||!t.pane.classList.contains("sleeping"))return;
    const end=t.term.buffer.normal.baseY;
    if(end<64)return;
    const job=pending.get(t);
    if(job){job.dirty=true;return;}
    pending.set(t,{full});
    if(!timer)timer=setTimeout(run,200);
  }
  function cancel(t){
    lastScanned.get(t)?.marker.dispose();
    lastScanned.delete(t);
    pending.delete(t);
    if(!pending.size){clearTimeout(timer);timer=null;}
  }
  return {schedule,cancel};
})();
