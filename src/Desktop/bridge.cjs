"use strict";
const { spawn } = require("node:child_process");
const { createInterface } = require("node:readline");

// One private stdio transport for this app. Never print requests or save a transcript.
class Bridge {
  constructor(file, argv, onEvent) {
    this.queue = new Map();
    this.id = 0;
    this.onEvent = onEvent;
    this.child = spawn(file, argv, { stdio: ["pipe", "pipe", "ignore"], windowsHide: true, detached: process.platform !== "win32" });
    const offline = () => {
      if (this.offline) return;
      this.offline = true;
      const error = new Error("本地服务已退出。请确认工作区未被占用，然后重新打开程序。");
      for (const {reject} of this.queue.values()) reject(error);
      this.queue.clear();
      if (!this.closing) this.onEvent({event:"offline", error:error.message});
    };
    this.child.once("error", offline);
    // The Unix bridge owns its own process group. Reap its node processes if the bridge crashes.
    if (process.platform !== "win32") this.child.once("exit",()=>{
      const pid = this.child.pid;
      if (pid > 1) try { process.kill(-pid, "SIGTERM"); } catch {}
    });
    this.child.once("close", offline);
    this.child.stdin.on("error", offline);
    createInterface({input:this.child.stdout, crlfDelay:Infinity}).on("line", line => {
      let reply;
      try { reply = JSON.parse(line); } catch { return; }
      if (reply.event) return this.onEvent(reply);
      const pending = this.queue.get(reply.id);
      if (!pending) return;
      this.queue.delete(reply.id);
      if (reply.error) pending.reject(new Error(reply.error));
      else pending.resolve(reply.result);
    });
  }
  request(method, args = {}) {
    return new Promise((resolve, reject) => {
      if (this.offline || this.closing) throw new Error("工作区已关闭，请重新打开程序。");
      const id = ++this.id;
      const body = JSON.stringify({id,method,args});
      if (body.length > (method==="sftp.saveText"?12:4)*1024*1024) throw new Error("请求过大，请分次操作。");
      if (this.child.stdin.writableLength > 8*1024*1024 && method === "session.input")
        throw new Error("输入队列已满，请稍后再试。");
      this.queue.set(id,{resolve,reject});
      this.child.stdin.write(body+"\n");
    });
  }
  close() {
    this.closing = true;
    this.child.stdin.end();
    if (!this.offline) setTimeout(() => { if (!this.offline) this.child.kill(); },5000).unref();
  }
}
module.exports = {Bridge};
