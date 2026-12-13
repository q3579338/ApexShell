"""python -B tests/PortableSessions/editor.py /path/to/chrome-headless-shell

Exercise the real editor in a disposable local HTML fixture. No SSH connection,
workspace, system clipboard, native input or Electron process is used.
"""
import html
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

SOURCE = Path(__file__).resolve().parents[2] / "src" / "Desktop"

EXERCISE = r"""
"use strict";
const errors=[],saves=[],session={id:"local",stage:"connected",server:{name:"保存"}};
const one=s=>document.querySelector(s),tick=()=>new Promise(r=>setTimeout(r,20));
let documentText,fail=false,checks=0,language="zh-CN",serial=0;
function currentTab(){return session;}
function prefs(){return {uiLanguage:language};}
window.addEventListener("error",e=>errors.push(e.message));
window.addEventListener("unhandledrejection",e=>errors.push(String(e.reason)));
window.apex={request:async(method,args)=>{
  if(method==="sftp.openText")return {text:documentText,format:"UTF-8 BOM · CRLF",documentId:String(++serial)};
  if(method==="sftp.saveText"){
    saves.push(args);
    if(fail)throw Error("fixture conflict");
    return {documentId:String(++serial)};
  }
  throw Error("Unexpected request: "+method);
}};
function verify(value,what){
  if(!value)throw Error(what);checks++;
}
function key(target,key,options={}){
  const e=new KeyboardEvent("keydown",{key,bubbles:true,cancelable:true,...options});
  target.dispatchEvent(e);verify(e.defaultPrevented,"shortcut "+key);
}
async function openDoc(path,text){
  documentText=text;void editRemote(session,{path});await tick();
  const editor=one(".remoteText");
  verify(editor&&document.activeElement===editor,"editor focus");
  verify(editor.value===text.replaceAll("\r\n","\n"),"source value");
  return editor;
}
async function closeDoc(){
  $("dismiss").click();await tick();
  verify(!$("modal").open,"close editor "+$("problem").textContent);
}
async function exercise(){
  language="en";syncLanguage();
  const text='root:\r\n  Title: "保存 <img src=x> # text"\r\n  title: true # 中文😀\r\nsecond: 42\r\n  name: "$1"\r\n';
  let editor=await openDoc("/保存.yaml",text),initial=editor.value;
  const fold=one(".remoteEditor>.bar>button"),numbers=()=>Array.from(document.querySelectorAll(".editorGutter>div>div"),e=>Number(e.textContent));
  verify(one(".remoteEditor code").textContent==="/保存.yaml","literal path");
  verify(one(".editorBody.tinted")&&one(".token-key")&&one(".token-string")&&one(".token-comment")&&one(".token-number"),"syntax tokens");
  verify(!one(".editorPaint img")&&Array.from(document.querySelectorAll(".editorPaint .editorLine"),e=>e.textContent).join("\n")===initial,"literal text and no markup");
  verify(numbers().join(",")==="1,2,3,4,5,6","lines including trailing newline");
  verify(one(".remoteEditor>.bar:last-child").textContent.includes("UTF-8 BOM · CRLF"),"format");
  verify(fold.textContent==="Fold / unfold","English fold label");
  fold.click();
  verify(!one(".editorOutline").hidden&&editor.value===initial&&one(".foldBadge"),"collapse");
  one(".editorOutline .editorLine:nth-child(2)").click();
  verify(one(".editorOutline").hidden&&editor.selectionStart===initial.indexOf("second"),"jump from outline");
  fold.click();key(one(".editorOutline"),"f",{ctrlKey:true});
  const needle=one(".editorFind>input:first-child"),next=one(".editorFind>input:nth-of-type(2)");
  needle.value="title";key(needle,"Enter");
  verify(editor.selectionStart===initial.indexOf("Title")&&one(".editorOutline").hidden,"search unfolds and wraps");
  key(editor,"F3");
  verify(editor.selectionStart===initial.indexOf("title"),"find next");
  key(editor,"F3",{shiftKey:true});
  verify(editor.selectionStart===initial.indexOf("Title"),"find previous");
  one(".editorFind input[type=checkbox]").click();
  key(editor,"F3");
  verify(editor.selectionStart===initial.indexOf("title"),"case-sensitive search");
  key(editor,"h",{metaKey:true});
  verify(document.activeElement===next,"replace shortcut");
  next.value="$&$1";one(".editorFind button:nth-last-child(2)").click();await tick();
  verify(editor.value===initial.replace("title",()=>"$&$1"),"literal replacement");
  editor.dispatchEvent(new MouseEvent("contextmenu",{bubbles:true,cancelable:true,clientX:innerWidth-3,clientY:innerHeight-3}));
  const popup=one(".editorMenu");
  verify(popup.matches(":popover-open")&&popup.getBoundingClientRect().right<=innerWidth,"menu in viewport");
  popup.querySelector("button").click();await tick();
  verify(editor.value===initial,"native undo");
  document.execCommand("redo");
  verify(editor.value===initial.replace("title",()=>"$&$1"),"native redo with trailing newline");
  needle.value="$&$1";next.value="title";one(".editorFind button:nth-last-child(2)").click();
  verify(editor.value===initial,"literal search metacharacters");
  key(editor,"Escape");verify(one(".editorFind").hidden,"hide find");
  editor.setSelectionRange(0,initial.indexOf("second"));
  key(editor,"Tab");verify(editor.value.startsWith('\troot:\n\t  Title:'),"multiline indent");
  key(editor,"Tab",{shiftKey:true});verify(editor.value===initial,"outdent");
  editor.setSelectionRange(0,0);document.execCommand("insertText",false,"# local\n");
  const changed=editor.value,revision=String(serial);
  fail=true;key(editor,"s",{ctrlKey:true});await tick();
  verify($("problem").textContent==="fixture conflict"&&!editor.readOnly&&editor.value===changed,"conflict retains edits");
  fail=false;fold.click();key(one(".editorOutline"),"s",{metaKey:true});await tick();
  verify(saves.length===2&&saves[1].documentId===revision&&saves[1].text===changed&&saves[1].sessionId==="local"&&saves[1].path==="/保存.yaml","save complete source");
  fold.click();editor.focus();document.execCommand("insertText",false,"# next\n");
  key(editor,"s",{ctrlKey:true});await tick();
  verify(saves[2].documentId!==revision&&saves[2].text===editor.value,"save advances revision");
  await closeDoc();
  language="zh-TW";syncLanguage();
  editor=await openDoc("/.env","export VAR=$HOME # example\n");
  verify(one(".token-variable").textContent==="$HOME"&&one(".remoteEditor>.bar>button").textContent==="摺疊 / 展開","shell syntax and Traditional Chinese");
  editor.dispatchEvent(new CompositionEvent("compositionstart"));
  verify(!one(".editorBody.tinted"),"native IME");
  editor.dispatchEvent(new CompositionEvent("compositionend"));
  verify(one(".editorBody.tinted"),"repaint after IME");
  await closeDoc();
  language="zh-CN";syncLanguage();
  editor=await openDoc("/test.js","const row = 1;\n".repeat(40000)+"const tail = '"+"x".repeat(380)+"';");
  editor.scrollTop=editor.scrollHeight;editor.scrollLeft=300;editor.dispatchEvent(new Event("scroll"));await tick();
  verify(numbers().at(-1)===40001&&numbers().length<60&&one(".editorPaint").textContent.includes("tail"),"bounded viewport and bottom line");
  verify(editor.scrollLeft>0&&one(".editorPaint>div").style.transform.includes("-290px"),"horizontal scroll sync");
  verify($("fields").scrollWidth<=$("fields").clientWidth+1,"editor fits dialog");
  await closeDoc();
  editor=await openDoc("/single.json",'{"data":"'+"x".repeat(100000)+'"}');
  verify(!one(".editorBody.tinted")&&numbers()[0]===1,"long line fallback");
  key(editor,"f",{ctrlKey:true});one(".editorFind>input").value='"}';
  key(one(".editorFind>input"),"Enter");await tick();
  verify(editor.scrollLeft>0&&editor.selectionEnd===editor.value.length,"horizontal find on long line");
  one(".editorFind>input").value="x";one(".editorFind>input:nth-of-type(2)").value="y".repeat(45);
  one(".editorFind button:nth-last-child(2)").click();
  verify($("problem").textContent.includes("容量")&&editor.value===documentText,"oversize replacement blocked");
  await closeDoc();
  editor=await openDoc("/note.txt","literal <button>保存</button>\n");
  verify(!one(".editorBody.tinted")&&!one(".editorPaint button"),"unknown extension");
  one(".remoteEditor>.bar>button").click();
  verify(one(".editorOutline").hidden&&$("problem").textContent.includes("没有缩进"),"blank line is not a fold");
  editor.focus();
  document.execCommand("insertText",false,"z");$("dismiss").click();
  verify($("modal").open&&$("problem").textContent.includes("未保存"),"discard confirmation");
  await closeDoc();
  verify(!errors.length,errors.join(";"));document.title="PASS "+checks+" editor checks";
}
exercise().catch(e=>{document.title="FAIL "+e.message+" "+errors.join(";");});
"""


def run(shell, width, height):
    with tempfile.TemporaryDirectory(prefix="apex-editor-") as temp:
        root = Path(temp)
        source = (SOURCE / "index.html").read_text(encoding="utf-8")
        names = {"interface.js", "files.js", "pathsync.js", "highlight.js", "filetools.js", "language.js",
                 "desktop.css", "filetools.css", "language.css"}
        source = re.sub(r'<(?:link|script)\b[^\n]*?(?:src|href)="([^"]+)"[^\n]*\n',
                        lambda m: m[0] if m[1] in names else "", source)
        for name in names:
            shutil.copyfile(SOURCE / name, root / name)
        source = source.replace("</head>", '<script defer src="exercise.js"></script>\n</head>')
        (root / "index.html").write_text(source, encoding="utf-8")
        (root / "exercise.js").write_text(EXERCISE, encoding="utf-8")
        result = subprocess.run([
            str(shell), "--headless", "--mute-audio", "--disable-gpu", "--disable-extensions",
            "--disable-background-networking", "--disable-component-update", "--disable-sync",
            "--no-first-run", "--no-default-browser-check", "--host-resolver-rules=MAP * ~NOTFOUND",
            f"--user-data-dir={root / 'profile'}", f"--window-size={width},{height}",
            "--virtual-time-budget=3000", "--dump-dom", (root / "index.html").as_uri()
        ], capture_output=True, cwd=root, timeout=30, check=True,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        title = re.search(r"<title>(.*?)</title>", result.stdout.decode("utf-8"), re.S)
        outcome = html.unescape(title[1]) if title else "Missing test result"
        print(f"{width}x{height} {outcome}")
        if not outcome.startswith("PASS "):
            raise SystemExit(1)


if __name__ == "__main__":
    shell = Path(sys.argv[1]).resolve(strict=True)
    if shell.stem != "chrome-headless-shell":
        raise SystemExit("Requires chrome-headless-shell, not an interactive browser.")
    for viewport in [(820, 560), (1280, 800)]:
        run(shell, *viewport)
