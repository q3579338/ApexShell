"""Isolated renderer tests for the desktop connection manager. No live sessions."""
from pathlib import Path
import sys
import language

language.FIXTURE += r"""
const oldFixture=fixture,sourceRequest=window.apex.request;
let calls=[],results=[];
window.apex.request=async(method,args)=>{
  calls.push([method,args]);
  switch(method){
    case "workspace.state":{
      const temp=oldFixture();
      temp.groups=[{id:"g",parentId:null,name:"Team"},{id:"sub",parentId:"g",name:"QA"}];
      temp.servers=Array.from({length:6},(_,i)=>({...sampleServer,id:"row"+i,name:"site"+i,groupId:i<2?"sub":null}));
      temp.servers[4].authentication="privateKey";
      Object.assign(temp.servers[5],{protocol:"rdp",port:3389,rdpDisplay:{width:1330,height:772,fullScreen:true}});
      temp.trash=[{id:"deleted",name:"Folder",kind:"group",contents:[{name:"old connection",kind:"ssh",depth:2}]},
        {id:"earlier",name:"Other",kind:"rdp"}];
      return state=temp;
    }
    case "group.delete":throw Error("changed by another window");
    case "connection.stage":return {cut:args.cut,token:"synthetic",serverCount:args.serverIds.length,groupCount:args.groupIds.length};
    case "connection.paste":case "server.save":case "trash.restore":return state={...state,revision:state.revision+1,clipboard:null};
    case "history.list":return {ids:["row1","row3","row0"]};
    case "app.matches":results=args.hits;return true;
    case "app.search":return {items:results.map(i=>({...i,windowId:1})),missing:0};
    case "app.reveal":return true;
    case "commandHistory.list":return {enabled:false,items:[]};
    default:return sourceRequest(method,args);
  }
};
"""
language.EXERCISE = r"""
async function exercise(){
  let n=0;
  const verify=(v,text)=>{n++;if(!v)throw Error(text);};
  const last=method=>calls.filter(([m])=>m===method).at(-1)?.[1];
  const wait=()=>new Promise(r=>setTimeout(r,10));
  const one=selector=>document.querySelector(selector);
  const click=async selector=>{one(selector).click();await wait();};
  const context=node=>node.dispatchEvent(new MouseEvent("contextmenu",{bubbles:true,cancelable:true}));
  const press=(node,key,mods={},type="keydown")=>node.dispatchEvent(new KeyboardEvent(type,{key,bubbles:true,cancelable:true,...mods}));
  const rows=$("rows").children,groups=()=>[...document.querySelectorAll("#tree [data-kind=group]")];
  await wait();
  verify(rows.length===6&&groups().length===2,"all rows");
  rows[0].click();
  for(let i=0;i<2;i++)rows[1].dispatchEvent(new MouseEvent("click",{ctrlKey:true,bubbles:true}));
  press(rows[1],"x",{ctrlKey:true});await wait();
  verify(last("connection.stage").serverIds.join()==="row0","deselected focused row excluded");
  press(rows[1],"Delete");await wait();
  verify(one("#fields").textContent.includes("site0")&&!one("#fields").textContent.includes("site1"),"delete highlighted rows only");
  await click("#dismiss");
  rows[1].click();press(rows[1],"ArrowDown",{shiftKey:true});
  verify(selectedServers().map(s=>s.name).join()==="site1,site2","shift down");
  press(rows[2],"End",{shiftKey:true});verify(marked.size===5,"shift end");
  press(rows[5],"Home",{shiftKey:true});verify(marked.size===2,"shift home anchor");
  press(rows[0],"c",{ctrlKey:true});await wait();
  verify(last("connection.stage").serverIds.join()==="row0,row1"&&!last("connection.stage").cut,"row copy");
  context(groups()[0]);
  verify([...$("context").querySelectorAll("button")].some(b=>b.textContent==="粘贴"),"paste into group");
  $("context").hidden=true;
  press(groups()[0],"v",{metaKey:true});await wait();
  verify(last("connection.paste").groupId==="g"&&rows.length===2,"paste in folder");
  press(groups()[0],"x",{metaKey:true});await wait();
  verify(last("connection.stage").groupIds.join()==="g"&&last("connection.stage").cut,"cut subtree");
  press($("tree").firstElementChild,"v",{ctrlKey:true});await wait();
  verify(last("connection.paste").groupId===null&&rows.length===6,"root paste");
  const root=$("tree").firstElementChild;
  press(root,"a",{metaKey:true});press(root,"c",{metaKey:true});await wait();
  verify(last("connection.stage").serverIds.length===6&&last("connection.stage").groupIds.length===2,"select all from root");
  resetTreeMarks();showTreeSelection();
  press(groups()[0],"ArrowDown",{shiftKey:true});press(groups()[1],"ArrowDown",{shiftKey:true});
  verify(directory.marked.size===3,"keyboard range in tree");
  press(document.activeElement,"c",{metaKey:true});await wait();
  verify(last("connection.stage").groupIds.length===2&&last("connection.stage").serverIds.length===1,"mixed selection");
  context(groups()[0]);verify($("context").textContent.includes("删除所选项目"),"mixed menu");
  $("context").hidden=true;
  foldAll(true);verify(groups().length===1,"fold all");foldAll(false);verify(groups().length===2,"expand all");
  await orderDirectory("recent");verify(rows[0].dataset.id==="row1"&&rows[1].dataset.id==="row3","last visit order");
  orderDirectory(null);verify(rows[0].dataset.id==="row0","original order");
  await click("#newTab");verify(document.activeElement===$("search")&&app.active==null,"quick search");
  press($("search"),"ArrowDown");verify(document.activeElement===rows[0]&&marked.size===1,"search into table");
  await click(".keyNeeded");
  verify($("modal").open&&one("#fields select").options.length===2,"choose key shortcut");
  one("#fields select").value="k";await click("#actions .primary");
  verify(last("server.save").managedKeyId==="k"&&last("server.save").id==="row4","only chosen record");
  void serverEditor(app.state.servers[5]);await wait();
  const size=one(".directorySizes select"),[w,h]=document.querySelectorAll(".directorySizes input");
  verify(size.options.length===17&&size.value==="custom"&&w.value==="1330"&&h.value==="772","presets and custom values");
  size.value="1920x1080";size.dispatchEvent(new Event("change"));
  verify(w.disabled&&h.disabled&&w.value==="1920"&&h.value==="1080","preset");
  size.value="custom";size.dispatchEvent(new Event("change"));
  verify(!w.disabled&&!h.disabled&&w.value==="1330"&&h.value==="772","custom preserved");
  size.value="";size.dispatchEvent(new Event("change"));await click("#actions .primary");
  verify(last("server.save").rdpDisplay.fullScreen&&last("server.save").rdpDisplay.width===null,"default full screen");
  void showTrash();await wait();
  const filter=one("#fields input[type=search]");
  one(".trashList>div:last-child input").click();
  filter.value="old connection";filter.dispatchEvent(new Event("input"));await wait();
  verify(one(".trashBranch").open&&one(".trashBranch .item").textContent==="old connection","match nested trash item");
  verify(one(".trashList>div:last-child").hidden&&!one(".trashList>div:last-child input").checked,"hidden entries not restored");
  one(".trashList input").click();await click("#actions .primary");
  verify(last("trash.restore").ids.join()==="deleted","restore group only");
  const before=app.state.revision,remove=removeGroup(app.state.groups[0]).catch(e=>e.message);
  await wait();app.state.revision++;await click("#actions .danger");
  verify((await remove).includes("changed by another window")&&last("group.delete").expectedRevision===before,"original confirmation revision");
  const fake={id:"a",server:app.state.servers[0],stage:"connected",term:{buffer:{active:{length:30,getLine:i=>i>=0&&i<30?{translateToString:()=>"demo <Test> "+i}:null}}}};
  for(let i=0;i<57;i++)app.tabs.set(String(i),{...fake,id:String(i)});
  await collectTerminalMatches({owner:1,key:"k",query:"test",matchCase:false});
  verify(results.length===57*25&&results[0].row===29&&results[24].row===5,"latest 25 across 57 tabs");
  void searchTerminals("test");await wait();await wait();
  verify(document.querySelectorAll(".termResults .item").length===80&&one(".hitText mark").textContent==="Test","paged search and preview");
  verify(!one(".hitText test"),"search content escaped");
  await click("#fields .bar:nth-of-type(2) button:last-child");
  verify(one(".termResults .item span").textContent.includes("25"),"next result page");
  await click("#dismiss");
  app.tabs.clear();app.active="a";app.tabs.set("a",fake);
  commandBuffer.history=["history item"];
  const input=$("manualCommand");
  press(input,"Alt",{altKey:true});press(input,"x",{altKey:true});press(input,"Alt",{},"keyup");await wait();
  verify(!$("modal").open,"Alt chord does not trigger tap");
  press(input,"Alt",{altKey:true});press(input,"Alt",{},"keyup");await wait();
  verify(one(".historyEntries button")?.textContent==="history item","tap Alt opens history");await click("#dismiss");
  press(rows[1],"c",{ctrlKey:true});await wait();
  verify(!calls.some(([method])=>method==="session.input"||method==="app.copy"),"no accidental terminal input or OS clipboard writes");
  verify(errors.length===0,errors.join(";"));
  document.title="PASS "+n+" directory checks";
}
exercise().catch(e=>{document.title="FAIL "+e.message+" "+errors.join(";");});
"""

if __name__ == "__main__":
    shell = Path(sys.argv[1]).resolve(strict=True)
    if shell.stem != "chrome-headless-shell":
        raise SystemExit("Requires chrome-headless-shell")
    for viewport in [(820, 560), (1280, 800)]:
        language.run(shell, *viewport)
