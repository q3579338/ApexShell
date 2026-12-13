"use strict";
const {contextBridge, ipcRenderer} = require("electron");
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
