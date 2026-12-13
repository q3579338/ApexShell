"use strict";

// Only localize fixed UI labels here. File names, paths and workspace data are passed through.
const titles={
  zUpload:["选择 rz 上传文件","Choose files for rz","選取 rz 上傳檔案"],
  zDownload:["保存 sz 下载文件","Save sz download","儲存 sz 下載檔案"],
  backup:["打开 ApexShell 备份","Open ApexShell backup","開啟 ApexShell 備份"],
  saveBackup:["导出加密备份","Export encrypted backup","匯出加密備份"],
  key:["选择本地私钥","Choose a local private key","選取本機私鑰"],
  connections:["打开连接配置","Open connection settings","開啟連線設定"],
  connectionFolder:["选择配置文件夹","Choose a configuration folder","選取設定資料夾"],
  sourceFolder:["选择上传文件夹","Choose a folder to upload","選取上傳資料夾"],
  downloadFolder:["选择下载目录","Choose a download folder","選取下載目錄"],
  source:["选择上传文件","Choose files to upload","選取上傳檔案"],
  download:["保存下载文件","Save download","儲存下載檔案"]
};

function nativeLanguage(app){
  let setting="zh-CN",revision=-1;
  function update(state){
    if(typeof state?.unlocked!=="boolean"||state.revision<revision)return;
    revision=state.revision;
    // Keep the active language while the workspace is locked.
    if(state.settings?.uiLanguage)setting=state.settings.uiLanguage;
  }
  function tr(simplified,english,traditional){
    const locale=setting==="system"?app.getLocale():setting;
    if(/^zh-(?:Hant|HK|TW|MO)(?:-|$)/i.test(locale))return traditional;
    return /^zh(?:-|$)/i.test(locale)?simplified:english;
  }
  return {update,tr,pickerTitle:kind=>tr(...titles[kind])};
}
module.exports={nativeLanguage};
