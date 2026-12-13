"use strict";

const importFormats = [
  ["OpenSsh","OpenSSH","选择 config 文件。仅处理明确的 Host 别名和默认设置，不展开 Include 或执行命令。"],
  ["FinalShell","FinalShell","选择 FinalShell 目录或 conn 子目录。匹配私钥和预览快捷命令时会读取同级配置及目录内引用的私钥。","folder"],
  ["PuTTY","PuTTY","选择从 PuTTY Sessions 导出的 .reg 文件。只导入 SSH 会话，不修改注册表。"],
  ["WinScp","WinSCP","选择导出的 WinSCP.ini。SFTP 和 SCP 站点转为 SSH 连接，并保留分组。"],
  ["Xshell","Xshell","选择 .xsh 会话或 Sessions 文件夹。子文件夹将作为分组。","both"],
  ["RemoteDesktop","远程桌面","选择 .rdp 文件或文件夹。保留多级分组、有效的窗口尺寸与全屏设置。","both"],
  ["Csv","CSV 表格","主机必填。支持中英文列名，分组用 / 分隔，协议可填 SSH 或 RDP。"]
];

async function importCenter(){
  let source=importFormats[0][0],folder=false,match=true,commands=true;
  while(app.state.unlocked){
    const formats=select(importFormats,source),location=select([["file","单个配置文件"],["folder","整个文件夹"]],folder?"folder":"file");
    formats.id="importSource";location.id="importLocation";
    const where=label("读取范围",location),help=paragraph(""),sample=el("code","importSample",
      "名称,主机,端口,用户名,分组,协议\n示例,example.org,22,demo,开发/测试,SSH");
    const saved=el("span","hint");saved.setAttribute("role","status");
    const template=btn(tr("另存 CSV 模板","Save CSV template…","另存 CSV 範本"),async()=>{
      template.disabled=true;saved.textContent="";
      try{
        if(await api("app.csvTemplate"))saved.textContent=tr("模板已保存。","Template saved.","範本已儲存。");
      }catch{saved.textContent=tr("保存失败，请选择可写目录和未使用的文件名。","Use a writable folder and a new file name.","儲存失敗，請選擇可寫入的目錄和未使用的檔名。");}
      finally{template.disabled=false;}
    },"","download");
    const templateBar=el("div","bar importExtras",template,saved);
    const backup=btn("导入 ApexShell 加密备份",null,"plain","import");
    const matchOption=check(uiText("按连接自动匹配私钥"),match),cmdOption=check(uiText("预览快捷命令和终端设置"),commands);
    const extras=el("div","bar importExtras",matchOption,cmdOption);
    const detail=paragraph("","importNotice");
    const refresh=()=>{
      const [, ,text,mode]=importFormats.find(f=>f[0]===formats.value);
      const isFinal=formats.value==="FinalShell";
      extras.hidden=!isFinal;
      detail.textContent=uiText(isFinal?"不导入登录密码、转发规则或启动命令。已有连接只补配缺失的私钥。":"仅导入选中的连接信息。密码、私钥和启动命令不会迁移。需要代理或密钥的连接请在导入后配置。");
      help.textContent=uiText(text);sample.hidden=templateBar.hidden=formats.value!=="Csv";saved.textContent="";
      where.hidden=mode!=="both";
      if(mode!=="both")location.value=mode||"file";
    };
    formats.onchange=refresh;refresh();
    const preview=await modal("导入连接",[
      label("配置来源",formats),where,help,sample,templateBar,
      extras,detail,
      backup
    ],"选择并预览",async()=>{
      source=formats.value;folder=location.value==="folder";
      const file=await api("app.pick",{kind:folder?"connectionFolder":"connections"});
      if(!file)throw new Error(folder?"尚未选择文件夹。":"尚未选择配置文件。");
      match=matchOption.firstChild.checked;commands=cmdOption.firstChild.checked;
      const migration=source==="FinalShell"?{matchKeys:match,previewCommands:commands}:{};
      const data=await api(folder?"import.folder":"import.preview",{source,fileToken:file.token,...migration});
      return {...data,filename:file.name,source};
    },{ready:finish=>{backup.onclick=()=>finish("backup");}});
    if(!preview)return;
    if(preview==="backup")return restoreWorkspace();
    if(await reviewConnections(preview)!=="again")return;
  }
}

// One decision per source identity. The service holds the actual paths, including manual replacements.
function finalShellChoices(preview,selected,refresh){
  const groups=new Map(),panel=el("div","importKeys");
  const status={match:"已匹配",reuse:"复用工作区私钥",locked:"需要口令",missing:"未找到私钥",conflict:"同一编号有多把私钥",invalid:"格式不支持"};
  const canUse=k=>["match","reuse","locked"].includes(k.kind);
  let picking=false;
  for(const key of preview.keyGroups||[])groups.set(key.token,{key,mode:canUse(key)?"auto":"skip",rows:[]});
  for(const row of preview.rows)if(row.keyToken)groups.get(row.keyToken).rows.push(row);
  function controls(group){
    const {key}=group;
    const names=el("span","keyTargets"),title=el("b",""),print=el("span","keyPrint");
    const password=secret(uiText("私钥口令"));
    password.setAttribute("aria-label",uiText("私钥口令"));
    const selectKey=select([],null);
    selectKey.setAttribute("aria-label",uiText("匹配私钥"));
    const browse=btn(uiText("选择文件…"),async()=>{
      if(picking)return;
      picking=true;
      try{
        const file=await api("app.pick",{kind:"key"});
        if(!file)return;
        const replacement=await api("import.key",{fileToken:file.token,previewId:preview.previewId,token:key.token});
        Object.assign(key,replacement);group.mode="auto";password.value="";fill();refresh();
      }catch(error){$("problem").textContent=error.message;}
      finally{picking=false;}
    });
    const container=el("div","importKey",el("div","keySummary",title,names,print),selectKey,browse,password);
    function sync(){
      const active=group.mode==="auto"?key:app.state.keys.find(k=>k.id===group.mode);
      const fingerprint=active?.fingerprint;
      print.textContent=fingerprint?"SHA-256  "+fingerprint.slice(0,16)+"…":"";
      print.title=fingerprint||"";
      password.hidden=key.kind!=="locked"||group.mode!=="auto";
      if(password.hidden)password.value="";
      container.classList.toggle("attention",group.mode==="skip");
    }
    function fill(){
      title.textContent=uiText(status[key.kind])+" · "+key.name;
      selectKey.replaceChildren();
      if(canUse(key))selectKey.add(new Option(uiText(key.kind==="reuse"?"使用已有私钥":"导入并关联")+" · "+key.name,"auto"));
      selectKey.add(new Option(uiText("暂不关联"),"skip"));
      // Avoid constructing a full copy of the vault selector for every row in a large migration.
      const expand=()=>{
        selectKey.onfocus=selectKey.onpointerdown=null;
        for(const managed of app.state.keys)selectKey.add(new Option(managed.name,managed.id));
      };
      if(app.state.keys.length<32)expand();
      else selectKey.onfocus=selectKey.onpointerdown=expand;
      selectKey.value=group.mode;
      sync();
    }
    selectKey.onchange=()=>{group.mode=selectKey.value;sync();refresh();};
    fill();
    return {container,names,password};
  }
  function update(){
    let visible=0;
    for(const group of groups.values()){
      const checked=group.rows.filter(r=>selected.has(r.index));
      if(!checked.length){
        if(group.view){group.view.password.value="";group.view.container.hidden=true;}
        continue;
      }
      if(!group.view){group.view=controls(group);panel.append(group.view.container);}
      group.view.container.hidden=false;
      group.view.names.textContent=checked.slice(0,3).map(r=>r.name).join(" · ")+(checked.length>3?" … ("+checked.length+")":"");
      group.view.names.title=checked.map(r=>r.name).join("\n");
      visible++;
    }
    panel.hidden=!visible;
  }
  function choices(){
    if(picking)throw new Error(uiText("请完成私钥选择。"));
    const items=[];
    for(const {key,mode,rows,view} of groups.values()){
      const targets=rows.filter(r=>selected.has(r.index));
      if(!targets.length)continue;
      if(mode==="skip"){
        if(targets.some(r=>r.repair))throw new Error(uiText("请为待补配的连接选择私钥，或取消勾选该连接。"));
        continue;
      }
      const item={token:key.token};
      if(mode!=="auto")item.keyId=mode;
      else if(key.kind==="locked"){
        if(!view.password.value)throw new Error(uiText("请输入私钥口令，或选择暂不关联。"));
        item.passphrase=view.password.value;
      }
      items.push(item);
    }
    return items;
  }
  function note(row){
    const group=groups.get(row.keyToken);
    let details=row.note;
    if(group){
      const name=group.mode==="auto"?group.key.name:app.state.keys.find(k=>k.id===group.mode)?.name;
      const other=details.split("、").filter(n=>n!=="需选择私钥").map(uiText);
      details=[name?(row.repair?name:uiText("私钥")+" · "+name):uiText("需选择私钥"),...other].join(" · ");
    }
    return [row.repair?uiText("只补配私钥"):"",details].filter(Boolean).join(" · ");
  }
  return {panel,update,choices,note,clear(){for(const group of groups.values())if(group.view)group.view.password.value="";}};
}

async function reviewConnections(preview){
  const {rows,previewId,filename,warning,duplicates,invalid,unsupported}=preview;
  const repairs=rows.filter(r=>r.repair).length,commands=preview.commands;
  const counts=paragraph(filename+"　·　"+uiText("可导入")+" "+(rows.length-repairs)+(repairs?"　"+uiText("只补配私钥")+" "+repairs:"")+
    "　"+uiText("重复")+" "+duplicates+"　"+uiText("无效")+" "+invalid+"　"+uiText("不支持")+" "+unsupported);
  const pickCommands=commands?.canAdd?check(uiText("导入快捷命令")+" · "+uiText("新增命令")+" "+commands.newCommands+
    "　"+uiText("新增分组")+" "+commands.newGroups+"　"+uiText("重复")+" "+commands.duplicates+"　"+uiText("跳过")+" "+commands.skipped,!rows.length):null;
  if(pickCommands)pickCommands.classList.add("importCommands");
  const pickSettings=preview.canImportSettings?check(uiText("采用 FinalShell 的字体、快捷键和关闭窗口偏好")):null;
  if(pickSettings)pickSettings.classList.add("importSettings");
  const policy=preview.source==="FinalShell"?"仅关联勾选的连接。不会导入登录密码，也不会执行快捷命令。":"密码、私钥和启动命令不会迁移。原有连接及回收站中的重复记录已跳过。";
  const notice=paragraph([warning,...(preview.migrationWarning||"").split("\n").map(uiText),uiText(policy)].filter(Boolean).join("\n"),"importNotice");
  if(!rows.length&&!pickCommands&&!pickSettings)return modal("未找到新连接",[counts,notice,paragraph("请检查所选格式和文件内容，或选择其他配置。")],
    "重新选择",()=>"again",{cancelText:"关闭"});

  const selected=new Set(rows.map(row=>row.index)),find=field("","筛选名称、地址、用户名或分组","search");
  find.setAttribute("aria-label","筛选预览连接");find.onkeydown=e=>{if(e.key==="Enter")e.preventDefault();};
  const all=check("全选筛选结果"),summary=el("b"),list=el("div","importRows"),pageInfo=el("span","hint");
  const keys=finalShellChoices(preview,selected,()=>render(true));
  const size=80,prev=btn("上一页",()=>{page--;render();}),next=btn("下一页",()=>{page++;render();});
  let filtered=rows,page=0;
  function update(){
    const marked=filtered.reduce((n,r)=>n+Number(selected.has(r.index)),0);
    all.firstChild.disabled=!filtered.length;
    all.firstChild.checked=marked>0&&marked===filtered.length;
    all.firstChild.indeterminate=marked>0&&marked<filtered.length;
    summary.textContent=uiText("已选")+" "+selected.size+" / "+rows.length;
    keys.update();
  }
  function render(keepScroll=false){
    const start=page*size,visible=filtered.slice(start,start+size);
    prev.disabled=!page;next.disabled=start+size>=filtered.length;
    pageInfo.textContent=visible.length?(start+1)+"–"+(start+visible.length)+" / "+filtered.length:"0 条";
    const scroll=keepScroll?list.scrollTop:0;
    list.replaceChildren();
    if(!visible.length)list.append(paragraph("没有匹配的连接。"));
    for(const row of visible){
      const input=Object.assign(el("input"),{type:"checkbox",checked:selected.has(row.index)});
      input.onchange=()=>{if(input.checked)selected.add(row.index);else selected.delete(row.index);update();};
      const address=(row.username?row.username+"@":"")+endpoint(row);
      const meta=[row.folder||"未分组",row.notes].filter(Boolean).join(" · ");
      const note=keys.note(row);
      const details=el("div","fill",el("div","importAddress",el("b","",row.name),el("span","",address)),
        paragraph(meta),note?paragraph(note,row.keyToken?"importKeyNote":"importAttention"):null);
      list.append(el("label","check",input,serverIcon(row),details));
    }
    list.scrollTop=scroll;update();
  }
  all.firstChild.onchange=()=>{
    for(const r of filtered)if(all.firstChild.checked)selected.add(r.index);else selected.delete(r.index);
    render();
  };
  find.oninput=()=>{
    const term=find.value.trim().toLowerCase();
    filtered=rows.filter(r=>[r.name,r.host,endpoint(r),r.username,r.folder].some(s=>s.toLowerCase().includes(term)));
    page=0;render();
  };
  render();
  let committed=false,assigned;
  try{
    const result=await modal("预览连接",[counts,rows.length?find:null,rows.length?el("div","bar",all,el("div","fill"),summary):null,rows.length?list:null,
      rows.length>size?el("div","bar",pageInfo,el("div","fill"),prev,next):null,keys.panel,pickCommands,pickSettings,notice],"导入选中",async mode=>{
      if(mode==="alt")return "again";
      const includeCommands=!!pickCommands?.firstChild.checked;
      const includeSettings=!!pickSettings?.firstChild.checked;
      if(!selected.size&&!includeCommands&&!includeSettings)throw new Error(uiText("请勾选要导入的内容。"));
      const keyChoices=keys.choices();
      assigned=new Set(keyChoices.map(entry=>entry.token));
      await mutate("import.apply",{previewId,indexes:[...selected],keyChoices,includeCommands,includeSettings});
      keys.clear();
      committed=true;
      return "done";
    },{wide:true,alternative:"重新选择"});
    if(committed){
      if(!app.active){resetConnectionFilters();renderTree();renderHome();}
      const repaired=rows.filter(r=>r.repair&&selected.has(r.index)).length;
      const summary=[uiText("新增连接")+" "+(selected.size-repaired)];
      if(repaired)summary.push(uiText("已补配私钥")+" "+repaired);
      if(pickCommands?.firstChild.checked)summary.push(uiText("新增命令")+" "+commands.newCommands);
      if(pickSettings?.firstChild.checked)summary.push(uiText("已导入终端设置"));
      const pending=rows.filter(r=>selected.has(r.index)&&r.note.split("、").some(t=>t&&!(t==="需选择私钥"&&assigned.has(r.keyToken)))).length;
      if(pending)summary.push(uiText("待补充设置")+" "+pending);
      notify(summary.join("　·　"));
    }
    return result;
  }finally{
    keys.clear();
    if(!committed)await api("import.cancel",{previewId});
  }
}

async function replaceManagedKey(key,expectedRevision){
  const file=await api("app.pick",{kind:"key"});
  if(!file)return;
  const pwd=secret(uiText("未加密可留空")),used=key.usage,trash=key.trashUsage;
  const agree=check(tr("我确认替换此条目的私钥","Replace the private key for this entry","我確認替換此項目的私鑰"));
  agree.firstChild.id="confirmKeyReplacement";
  const impact=tr(
    "已关联 "+used+" 条连接，回收站中另有 "+trash+" 条。下次连接时将使用新私钥。原始文件不变。",
    "Linked connections: "+used+" active and "+trash+" in Trash. Future connections will use the new key. Source files are unchanged.",
    "已關聯 "+used+" 條連線，資源回收筒中另有 "+trash+" 條。下次連線時將使用新私鑰。原始檔案不變。");
  try{
    return await modal(tr("替换托管私钥","Replace managed key","替換託管私鑰"),[
      paragraph(key.name,""),el("b","",tr("原密钥 SHA-256 指纹","Current key SHA-256 fingerprint","原金鑰 SHA-256 指紋")),
      el("code","",key.fingerprint),paragraph(tr("新私钥文件","New private key file","新私鑰檔案")+"　"+file.name,""),
      label(uiText("私钥口令"),pwd),paragraph(impact,"importNotice"),agree
    ],tr("确认替换","Replace key","確認替換"),()=>{
      if(!agree.firstChild.checked)throw new Error(tr("请先勾选确认替换。","Check the box to confirm replacement.","請先勾選確認替換。"));
      return mutate("key.replace",{id:key.id,expectedRevision,expectedFingerprint:key.fingerprint,
        fileToken:file.token,passphrase:pwd.value,confirmed:true});
    },{danger:true,safe:true});
  }finally{pwd.value="";}
}

async function keyManager(){
  let chosen,replaced;
  while(app.state.unlocked){
    const {keys,revision}=app.state,list=el("div","managedKeys"),info=el("div","managedKeyInfo");
    const add=btn("导入本机私钥",null,"","plus"),rename=btn("改名",null,"","edit"),remove=btn("删除",null,"","trash");
    const replace=btn(tr("替换私钥","Replace key","替換私鑰"),null,"","refresh");
    function show(key){
      chosen=key?.id;
      for(const row of list.children)row.classList.toggle("selected",row.dataset.id===chosen);
      rename.disabled=replace.disabled=remove.disabled=!key;
      info.replaceChildren();
      if(!key)return;
      const uses=key.usage??app.state.servers.filter(s=>s.managedKeyId===chosen).length,trash=key.trashUsage||0;
      remove.disabled=uses+trash>0;
      if(key.id===replaced)info.append(paragraph(tr("私钥已替换，以下为新指纹。","Key replaced. The new fingerprint is shown below.","私鑰已替換，下方為新指紋。")));
      info.append(el("b","","SHA-256 指纹"),el("code","",key.fingerprint),
        paragraph(tr("正在使用 "+uses+" 条　·　回收站 "+trash+" 条"+(remove.disabled?"。解除所有关联后才能删除。":""),
          "Linked connections "+uses+" · In Trash "+trash+(remove.disabled?". Unlink all connections before deleting this key.":""),
          "正在使用 "+uses+" 條　·　資源回收筒 "+trash+" 條"+(remove.disabled?"。解除所有關聯後才能刪除。":""))));
    }
    for(const key of keys){
      const row=btn("",()=>show(key),"item","key");
      row.dataset.id=key.id;row.append(hint(el("span","fill",key.name),key.name),el("span","hint",key.type+" · "+key.bits+" 位"));
      list.append(row);
    }
    if(!keys.length)list.append(paragraph("这里还没有托管密钥。导入后可在 SSH 连接中选择。"));
    show(keys.find(k=>k.id===chosen)||keys[0]);
    const action=await modal("托管密钥",[el("div","bar managedKeyActions",add,el("div","fill"),rename,replace,remove),list,info,
      paragraph("仅管理当前工作区中的密钥。导入时请选择自己的私钥文件。")],"关闭",()=>null,
      {wide:true,only:true,ready:finish=>{
        add.onclick=()=>finish("add");rename.onclick=()=>finish("rename");replace.onclick=()=>finish("replace");remove.onclick=()=>finish("remove");
        list.querySelector(".selected")?.scrollIntoView({block:"nearest"});
      }});
    if(!action)return;
    const key=keys.find(k=>k.id===chosen);
    replaced=null;
    if(action==="add"){
      await importKey();
      chosen=app.state.keys.find(k=>!keys.some(previous=>previous.id===k.id))?.id||chosen;
    }else if(action==="replace"){
      if(await replaceManagedKey(key,revision))replaced=key.id;
    }else if(action==="rename"){
      const name=field(key.name);
      await modal("密钥改名",[label("名称",name),paragraph("已关联的连接会继续使用同一把密钥。")],"保存",
        ()=>mutate("key.rename",{id:key.id,name:name.value}));
    }else if(action==="remove"){
      await modal("删除托管密钥",[paragraph("从当前工作区永久删除「"+key.name+"」？原始文件将保留。","")],"删除",
        ()=>mutate("key.delete",{id:key.id}),{danger:true,safe:true});
    }
  }
}
