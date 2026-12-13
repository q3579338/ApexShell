"use strict";

const importFormats = [
  ["OpenSsh","OpenSSH","选择 config 文件。仅处理明确的 Host 别名和默认设置，不展开 Include 或执行命令。"],
  ["FinalShell","FinalShell","选择 conn 文件夹或包含它的 FinalShell 目录。只读取连接与分组配置，不导入快捷命令或转发规则。","folder"],
  ["PuTTY","PuTTY","选择从 PuTTY Sessions 导出的 .reg 文件。只导入 SSH 会话，不修改注册表。"],
  ["WinScp","WinSCP","选择导出的 WinSCP.ini。SFTP 和 SCP 站点转为 SSH 连接，并保留分组。"],
  ["Xshell","Xshell","选择 .xsh 会话或 Sessions 文件夹。子文件夹将作为分组。","both"],
  ["RemoteDesktop","远程桌面","选择 .rdp 文件或文件夹。保留多级分组、有效的窗口尺寸与全屏设置。","both"],
  ["Csv","CSV 表格","主机必填。支持中英文列名，分组用 / 分隔，协议可填 SSH 或 RDP。"]
];

async function importCenter(){
  let source=importFormats[0][0],folder=false;
  while(app.state.unlocked){
    const formats=select(importFormats,source),location=select([["file","单个配置文件"],["folder","整个文件夹"]],folder?"folder":"file");
    formats.id="importSource";location.id="importLocation";
    const where=label("读取范围",location),help=paragraph(""),sample=el("code","importSample",
      "名称,主机,端口,用户名,分组,协议,备注\n测试,example.org,22,demo,开发/测试,SSH,测试环境");
    const backup=btn("导入 ApexShell 加密备份",null,"plain","import");
    const refresh=()=>{
      const [, ,text,mode]=importFormats.find(f=>f[0]===formats.value);
      help.textContent=text;sample.hidden=formats.value!=="Csv";
      where.hidden=mode!=="both";
      if(mode!=="both")location.value=mode||"file";
    };
    formats.onchange=refresh;refresh();
    const preview=await modal("导入连接",[
      label("配置来源",formats),where,help,sample,
      paragraph("仅导入选中的连接信息。密码、私钥和启动命令不会迁移。需要代理或密钥的连接请在导入后配置。","importNotice"),
      backup
    ],"选择并预览",async()=>{
      source=formats.value;folder=location.value==="folder";
      const file=await api("app.pick",{kind:folder?"connectionFolder":"connections"});
      if(!file)throw new Error(folder?"尚未选择文件夹。":"尚未选择配置文件。");
      const data=await api(folder?"import.folder":"import.preview",{source,fileToken:file.token});
      return {...data,filename:file.name};
    },{ready:finish=>{backup.onclick=()=>finish("backup");}});
    if(!preview)return;
    if(preview==="backup")return restoreWorkspace();
    if(await reviewConnections(preview)!=="again")return;
  }
}

async function reviewConnections(preview){
  const {rows,previewId,filename,warning,duplicates,invalid,unsupported}=preview;
  const counts=paragraph(filename+"　·　可导入 "+rows.length+"　重复 "+duplicates+"　无效 "+invalid+"　不支持 "+unsupported);
  const notice=paragraph([warning,"密码、私钥和启动命令不会迁移。原有连接及回收站中的重复记录已跳过。"].filter(Boolean).join("\n"),"importNotice");
  if(!rows.length)return modal("未找到新连接",[counts,notice,paragraph("请检查所选格式和文件内容，或选择其他配置。")],
    "重新选择",()=>"again",{cancelText:"关闭"});

  const selected=new Set(rows.map(row=>row.index)),find=field("","筛选名称、地址、用户名或分组","search");
  find.setAttribute("aria-label","筛选预览连接");find.onkeydown=e=>{if(e.key==="Enter")e.preventDefault();};
  const all=check("全选筛选结果"),summary=el("b"),list=el("div","importRows"),pageInfo=el("span","hint");
  const size=80,prev=btn("上一页",()=>{page--;render();}),next=btn("下一页",()=>{page++;render();});
  let filtered=rows,page=0;
  function update(){
    const marked=filtered.reduce((n,r)=>n+Number(selected.has(r.index)),0);
    all.firstChild.disabled=!filtered.length;
    all.firstChild.checked=marked>0&&marked===filtered.length;
    all.firstChild.indeterminate=marked>0&&marked<filtered.length;
    summary.textContent="已选 "+selected.size+" / "+rows.length;
  }
  function render(){
    const start=page*size,visible=filtered.slice(start,start+size);
    prev.disabled=!page;next.disabled=start+size>=filtered.length;
    pageInfo.textContent=visible.length?(start+1)+"–"+(start+visible.length)+" / "+filtered.length:"0 条";
    list.replaceChildren();list.scrollTop=0;
    if(!visible.length)list.append(paragraph("没有匹配的连接。"));
    for(const row of visible){
      const input=Object.assign(el("input"),{type:"checkbox",checked:selected.has(row.index)});
      input.onchange=()=>{if(input.checked)selected.add(row.index);else selected.delete(row.index);update();};
      const address=(row.username?row.username+"@":"")+endpoint(row);
      const meta=[row.folder||"未分组",row.notes].filter(Boolean).join(" · ");
      const details=el("div","fill",el("div","importAddress",el("b","",row.name),el("span","",address)),
        paragraph(meta),row.note?paragraph(row.note,"importAttention"):null);
      list.append(el("label","check",input,serverIcon(row),details));
    }
    update();
  }
  all.firstChild.onchange=()=>{
    for(const r of filtered)if(all.firstChild.checked)selected.add(r.index);else selected.delete(r.index);
    render();
  };
  find.oninput=()=>{
    const term=find.value.trim().toLowerCase();
    filtered=rows.filter(r=>[r.name,r.host,r.username,r.folder].some(s=>s.toLowerCase().includes(term)));
    page=0;render();
  };
  render();
  let committed=false;
  try{
    const result=await modal("预览连接",[counts,find,el("div","bar",all,el("div","fill"),summary),list,
      rows.length>size?el("div","bar",pageInfo,el("div","fill"),prev,next):null,notice],"导入选中",async mode=>{
      if(mode==="alt")return "again";
      if(!selected.size)throw new Error("请至少勾选一条连接。");
      await mutate("import.apply",{previewId,indexes:[...selected]});
      committed=true;
      return "done";
    },{wide:true,alternative:"重新选择"});
    if(committed){
      if(!app.active){app.group=null;app.filter=$("search").value="";renderTree();renderHome();}
      const pending=rows.filter(r=>selected.has(r.index)&&r.note).length;
      notify("已导入 "+selected.size+" 条连接。"+(pending?pending+" 条需要补充连接设置。":""));
    }
    return result;
  }finally{
    if(!committed)await api("import.cancel",{previewId});
  }
}

async function keyManager(){
  let chosen;
  while(app.state.unlocked){
    const keys=app.state.keys,list=el("div","managedKeys"),info=el("div","managedKeyInfo");
    const add=btn("导入本机私钥",null,"","plus"),rename=btn("改名",null,"","edit"),remove=btn("删除",null,"","trash");
    function show(key){
      chosen=key?.id;
      for(const row of list.children)row.classList.toggle("selected",row.dataset.id===chosen);
      rename.disabled=remove.disabled=!key;
      info.replaceChildren();
      if(!key)return;
      const uses=key.usage??app.state.servers.filter(s=>s.managedKeyId===chosen).length,trash=key.trashUsage||0;
      remove.disabled=uses+trash>0;
      info.append(el("b","","SHA-256 指纹"),el("code","",key.fingerprint),
        paragraph("正在使用 "+uses+" 条　·　回收站 "+trash+" 条"+(remove.disabled?"。解除所有关联后才能删除。":"")));
    }
    for(const key of keys){
      const row=btn("",()=>show(key),"item","key");
      row.dataset.id=key.id;row.append(hint(el("span","fill",key.name),key.name),el("span","hint",key.type+" · "+key.bits+" 位"));
      list.append(row);
    }
    if(!keys.length)list.append(paragraph("这里还没有托管密钥。导入后可在 SSH 连接中选择。"));
    show(keys.find(k=>k.id===chosen)||keys[0]);
    const action=await modal("托管密钥",[el("div","bar",add,el("div","fill"),rename,remove),list,info,
      paragraph("仅管理当前工作区中的密钥。导入时请选择自己的私钥文件。")],"关闭",()=>null,
      {wide:true,only:true,ready:finish=>{
        add.onclick=()=>finish("add");rename.onclick=()=>finish("rename");remove.onclick=()=>finish("remove");
        list.querySelector(".selected")?.scrollIntoView({block:"nearest"});
      }});
    if(!action)return;
    const key=keys.find(k=>k.id===chosen);
    if(action==="add"){
      await importKey();
      chosen=app.state.keys.find(k=>!keys.some(previous=>previous.id===k.id))?.id||chosen;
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
