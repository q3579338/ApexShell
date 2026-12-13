"use strict";

// Own a tray icon only while the final window is hidden. An extra launch can always
// recover the window on desktops where the status notifier area is not visible.
function createTrayController({Tray,Menu,nativeImage,app},icon,mac){
  let tray,hidden,enabled=false,revision=-1;
  const {update:updateLanguage,tr}=require("./native-language.cjs").nativeLanguage(app);
  function clear(){
    const current=tray;
    tray=hidden=null;
    current?.destroy();
  }
  function restore(){
    if(!hidden)return false;
    const window=hidden;
    clear();
    if(window.isDestroyed())return false;
    if(window.isMinimized())window.restore();
    window.show();
    window.focus();
    return true;
  }
  function update(state){
    if(typeof state?.unlocked!=="boolean"||state.revision<revision)return;
    revision=state.revision;
    enabled=state.unlocked&&state.settings?.closeToTray===true;
    updateLanguage(state);
    if(!enabled)restore();
  }
  function close(event,window,last,quitting){
    if(!enabled||!last||quitting||hidden||window.isDestroyed())return;
    try{
      const image=nativeImage.createFromPath(icon);
      if(image.isEmpty())return;
      const texts=[tr("显示 ApexShell","Show ApexShell","顯示 ApexShell"),tr("退出","Quit","結束")];
      const size=mac?18:22;
      tray=new Tray(image.resize({width:size,height:size}));
      tray.setToolTip("ApexShell");
      tray.on("click",restore);
      tray.setContextMenu(Menu.buildFromTemplate([
        {label:texts[0],click:restore},{type:"separator"},
        {label:texts[1],click:()=>{restore();app.quit();}}
      ]));
      hidden=window;
      event.preventDefault();
      window.hide();
    }catch{
      clear();
      if(event.defaultPrevented&&!window.isDestroyed())window.show();
    }
  }
  return {update,restore,close,clear,dropped:window=>{if(hidden===window)clear();}};
}
module.exports={createTrayController};
