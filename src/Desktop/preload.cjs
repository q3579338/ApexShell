"use strict";
const {contextBridge, ipcRenderer, webUtils} = require("electron");
// Only a native drop in the file panel can mint file handles. The page never sees local paths.
window.addEventListener("dragover",e=>{
  if(e.dataTransfer?.types.includes("Files"))e.preventDefault();
},true);
window.addEventListener("drop",e=>{
  if(!e.dataTransfer?.types.includes("Files"))return;
  e.preventDefault();e.stopImmediatePropagation();
  if(!e.isTrusted||!e.target.closest("#files")||document.querySelector("dialog[open]"))return;
  const paths=Array.from(e.dataTransfer.files,f=>webUtils.getPathForFile(f));
  if(paths.length)ipcRenderer.send("apex:drop",paths);
},true);
contextBridge.exposeInMainWorld("apex", {
  async request(method, args = {}) {
    const message = await ipcRenderer.invoke("apex:request",method,args);
    if (message.error) throw new Error(message.error);
    return message.result;
  },
  subscribe(callback) {
    ipcRenderer.on("apex:event", (_event, data) => callback(data));
  }
});
