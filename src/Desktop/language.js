"use strict";

// The two translations are English and Traditional Chinese. Shared captions follow
// the Windows catalogs. Only UI controls listed below use this dictionary.
const {uiText,syncLanguage,tr}=(()=>{
  const messages=new Map([
    ["类型",["Type","類型"]],["用户/用户组",["User/Group","使用者/群組"]],
    ["链接",["Link","連結"]],["文件夹",["Folder","資料夾"]],["普通文件",["File","一般檔案"]],
    ["YAML 文件",["YAML file","YAML 檔案"]],["JSON 文件",["JSON file","JSON 檔案"]],
    ["Python 文件",["Python file","Python 檔案"]],["日志文件",["Log file","記錄檔"]],
    ["文本文档",["Text document","文字文件"]],["Shell 脚本",["Shell script","Shell 指令碼"]],
    ["配置文件",["Config file","設定檔"]],["HTML 文件",["HTML file","HTML 檔案"]],
    ["压缩文件",["Archive","壓縮檔"]],["图像文件",["Image","圖片檔"]],
    ["重新连接 SFTP",["Reconnect SFTP","重新連線 SFTP"]],
    ["已重新连接 SFTP。",["SFTP reconnected.","已重新連線 SFTP。"]],
    ["当前有文件操作，请完成或取消后再重连 SFTP。",["Finish or cancel the current file operation before reconnecting SFTP.","請完成或取消目前的檔案操作，再重新連線 SFTP。"]],
    ["未能读取最近连接。",["Could not read recent connections.","無法讀取最近連線。"]],
    ["分组与回收站",["Folders and Trash","群組與資源回收筒"]],
    ["连接排序与操作",["Sort and manage connections","連線排序與操作"]],
    ["新标签页 · 快速连接",["New tab · Quick connect","新增分頁 · 快速連線"]],
    ["分辨率",["Resolution","解析度"]],
    ["系统默认",["System default","系統預設"]],
    ["自定义",["Custom","自訂"]],
    ["请输入自定义分辨率的宽度和高度。",["Enter the custom width and height.","請輸入自訂解析度的寬度和高度。"]],
    ["搜索已删除的分组或连接",["Search deleted folders and connections","搜尋已刪除的群組或連線"]],
    ["粘贴到根目录",["Paste at root","貼至根目錄"]],
    ["全部展开",["Expand all","全部展開"]],
    ["全部折叠",["Collapse all","全部摺疊"]],
    ["按访问时间排序",["Most recently used","依存取時間排序"]],
    ["按名称排序",["Sort by name","依名稱排序"]],
    ["按主机排序",["Sort by host","依主機排序"]],
    ["按分组排序",["Sort by folder","依群組排序"]],
    ["恢复原有顺序",["Original order","恢復原本順序"]],
    ["源项目已改变，请重新选择。",["The source changed. Select it again.","來源項目已變更，請重新選擇。"]],
    ["请先复制或剪切连接或分组。",["Copy or cut a connection or folder first.","請先複製或剪下連線或群組。"]],
    ["删除所选项目",["Delete selected items","刪除所選項目"]],
    ["选择私钥…",["Choose a private key…","選擇私鑰…"]],
    ["为此连接选择私钥",["Choose a private key for this connection","為此連線選擇私鑰"]],
    ["单按 Alt 或按 Alt + ↑ 打开命令历史",["Tap Alt (Option) or press Alt + ↑ for command history","按一下 Alt 或按 Alt + ↑ 開啟命令歷程"]],
    ["续传",["Resume","續傳"]],
    ["待续传",["Ready to resume","待續傳"]],
    ["全部类型",["All types","全部類型"]],
    ["连接类型",["Connection type","連線類型"]],
    ["会话已断开或已重新连接。",["The session was disconnected or replaced.","連線已中斷或重新建立。"]],
    ["独立窗口",["Open in new window","獨立視窗"]],
    ["全部窗口的在线会话",["Active sessions in all windows","所有視窗的線上連線"]],
    ["窗口",["Window","視窗"]],
    ["本机设置",["This computer","本機設定"]],
    ["打开下载目录",["Open download folder","開啟下載目錄"]],
    ["当前连接路由",["Trace current route","目前連線路由"]],
    ["启用终端复制和粘贴快捷键",["Enable terminal copy and paste shortcuts","啟用終端機複製及貼上快速鍵"]],
    ["连接成功后切换到新标签页",["Switch to the new tab once connected","連線成功後切換至新分頁"]],
    ["连接已断开，重连后可在传输队列中续传。",["Disconnected. Reconnect to resume from Transfers.","連線已中斷，重新連線後可在傳輸佇列續傳。"]],
    ["有未完成的传输，请在传输队列中核对后续传。",["Review unfinished transfers in the queue before resuming.","請在傳輸佇列中核對尚未完成的項目後續傳。"]],
    ["部分传输记录无法读取。",["Some transfer records could not be read.","部分傳輸記錄無法讀取。"]],
    ["核对续传路径",["Check paths before resuming","核對續傳路徑"]],
    ["将校验临时数据，跳过已完成的项目。",["Partial files will be checked. Completed items will be skipped.","將檢查暫存資料並略過已完成的項目。"]],
    ["覆盖同名文件前请核对目标路径。",["Check the destination before replacing existing files.","覆蓋同名檔案前請核對目的路徑。"]],
    ["确认覆盖本机文件",["Replace local file?","確認覆蓋本機檔案"]],
    ["覆盖",["Replace","覆蓋"]],
    ["正在取消…",["Cancelling…","正在取消…"]],
    ["未能清理临时文件，请重试取消。",["Could not remove temporary files. Try cancelling again.","無法清理暫存檔案，請再次取消。"]],
    ["续传数据校验失败，请取消并重新添加任务。",["Partial data does not match. Cancel and add the transfer again.","續傳資料核對失敗，請取消並重新加入工作。"]],
    ["临时文件过长，请取消并重新添加任务。",["The partial file is too long. Cancel and add the transfer again.","暫存檔案過長，請取消並重新加入工作。"]],
    ["传输记录无效或已由其他标签接管。",["Invalid transfer or already opened in another tab.","傳輸記錄無效或已由其他分頁接管。"]],
    ["无法保存传输记录，请检查工作区。",["Could not save transfer records. Check the workspace.","無法儲存傳輸記錄，請檢查工作區。"]],
    ["Tab 补全 · ↑ ↓ 历史 · Ctrl + Enter 发送",["Tab to complete · ↑ ↓ history · Ctrl + Enter to send","Tab 補全 · ↑ ↓ 歷程 · Ctrl + Enter 傳送"]],
    ["确认刚在这个会话中执行了 rz 后，再选择要发送的本机文件，可多选。",["Only choose files if you just ran rz here. Multiple files are supported.","僅在此連線剛執行 rz 時選擇本機檔案，可多選。"]],
    ["未找到 FreeRDP 3。可双击连接，使用默认的远程桌面客户端。",["FreeRDP 3 not found. Double-click to use the default client.","找不到 FreeRDP 3。按兩下連線可使用預設的遠端桌面用戶端。"]],
    ["工作区命令历史",["Workspace command history","工作區命令歷程"]],
    ["开启保存",["Enable history","開啟儲存"]],
    ["停止保存",["Stop saving","停止儲存"]],
    ["开启后，所有窗口共用加密历史，重启后仍可查看，导出备份也会包含历史。",["Encrypted history will be shared across windows, kept after restart and included in exported backups.","開啟後，所有視窗共用加密歷程，重新啟動後仍可查看，匯出備份也會包含歷程。"]],
    ["只保存手工发送成功且追加回车的单行命令，最多 500 条，每条最多 2048 个字符。参数模板和空白开头的命令不保存。",["Stores up to 500 single-line commands sent from the editor with Enter appended, up to 2,048 characters each. Templates and lines starting with whitespace are skipped.","只儲存手動傳送成功且附加換行的單行命令，最多 500 條，每條最多 2048 個字元。參數範本和空白開頭的命令不儲存。"]],
    ["手工输入的命令可能包含敏感信息。开启后也能看到已有的 Windows 命令历史。",["Commands you type may contain sensitive text. Enabling this also displays existing Windows command history.","手動輸入的命令可能包含敏感資訊。開啟後也能看到已有的 Windows 命令歷程。"]],
    ["停止后仅在当前窗口临时记录，已保存的历史仍保留，重新开启后可查看。",["New history will only last for this window. Saved entries remain available when you turn saving back on.","停止後僅在目前視窗暫時記錄，已儲存的歷程會保留，重新開啟後可查看。"]],
    ["已开启工作区命令历史。",["Workspace command history enabled.","已開啟工作區命令歷程。"]],
    ["已停止保存工作区命令历史。",["Stopped saving workspace command history.","已停止儲存工作區命令歷程。"]],
    ["跨窗口和重启后保留，点击命令载入编辑器。",["Available across windows and restarts. Click a command to load it in the editor.","跨視窗和重新啟動後保留，按一下命令載入編輯器。"]],
    ["清空本窗口和工作区已保存的历史？其他窗口的临时记录和已导出的备份不受影响。",["Clear this window’s history and saved workspace history? Temporary history in other windows and existing backups will remain.","清空本視窗和工作區已儲存的歷程？其他視窗的暫存記錄和已匯出的備份不受影響。"]],
    ["已清空工作区命令历史。",["Workspace command history cleared.","已清空工作區命令歷程。"]],
    ["命令已发送，但本次未能保存到工作区历史。",["Command sent. This entry could not be saved to history.","命令已傳送，但本次未能儲存至工作區歷程。"]],
    ["工作区命令历史不可用，原文件已保留。",["Workspace history is unavailable. The original file is unchanged.","工作區命令歷程無法使用，原檔案已保留。"]],
    ["已清空本窗口的命令历史。",["Cleared history for this window.","已清空本視窗的命令歷程。"]],
    ["全部暂停",["Pause all","全部暫停"]],
    ["全部继续",["Resume all","全部繼續"]],
    ["清除已结束",["Clear finished","清除已結束"]],
    ["连接已断开，请重连后重新添加未完成的传输。",["Disconnected. Reconnect and add unfinished transfers again.","連線已中斷，請重新連線後重新加入未完成的傳輸。"]],
    ["请先完成或清除队列中未完成的传输，再拆出标签。",["Finish or clear pending transfers before moving this tab.","請先完成或清除佇列中未完成的傳輸，再拆出分頁。"]],
    ["重试传输",["Retry transfer","重試傳輸"]],
    ["从头重试，跳过已有文件。",["Restart the transfer and skip existing files.","從頭重試，略過已有的檔案。"]],
    ["已加入传输队列。",["Added to the transfer queue.","已加入傳輸佇列。"]],
    ["传输队列已满，请等待或清理未完成任务。",["Queue full. Wait or clear unfinished transfers.","傳輸佇列已滿，請等待或清理未完成的工作。"]],
    ["已有任务使用这个目标路径。",["Another transfer already uses this destination.","已有工作使用這個目標路徑。"]],
    ["请在传输队列中重试。",["Retry in the transfer queue.","請在傳輸佇列中重試。"]],
    ["失败",["Failed","失敗"]],
    ["背景图片",["Background image","背景圖片"]],
    ["本机背景图片",["Local background","本機背景圖片"]],
    ["选择图片…",["Choose image…","選擇圖片…"]],
    ["移除图片",["Remove image","移除圖片"]],
    ["图片可见度",["Image opacity","圖片可見度"]],
    ["尚未选择图片",["No image selected","尚未選擇圖片"]],
    ["关闭窗口时最小化到托盘",["Keep the last window in the system tray on close","關閉最後一個視窗時最小化至系統匣"]],
    ["支持本机上的 PNG 和 JPEG 图片，最大 8 MiB。",["Select a local PNG or JPEG file up to 8 MiB.","支援本機的 PNG 和 JPEG 圖片，最大 8 MiB。"]],
    ["图片仅在本机加密保存，迁移工作区后需重新选择。",["The image is encrypted on this device. Choose it again after moving the workspace.","圖片只在本機加密儲存，移轉工作區後請重新選擇。"]],
    ["请在本机重新选择背景图片。",["Choose the image again on this device.","請在本機重新選擇背景圖片。"]],
    ["图片无法读取，请重新选择。",["Cannot open this image. Choose another file.","圖片無法讀取，請重新選擇。"]],
    ["正在读取图片…",["Loading image…","正在讀取圖片…"]],
    ["恢复默认外观",["Reset appearance","還原預設外觀"]],
    ["选择 FinalShell 目录或 conn 子目录。匹配私钥和预览快捷命令时会读取同级配置及目录内引用的私钥。",["Choose the FinalShell folder or its conn subfolder. The options below use the parent configuration and referenced keys inside the FinalShell folder.","選擇 FinalShell 目錄或 conn 子目錄。配對私鑰和預覽快捷命令時會讀取主設定與目錄內參照的私鑰。"]],
    ["按连接自动匹配私钥",["Match private keys to connections","自動配對連線私鑰"]],
    ["预览快捷命令和终端设置",["Preview commands and terminal settings","預覽快捷命令和終端設定"]],
    ["不导入登录密码、转发规则或启动命令。已有连接只补配缺失的私钥。",["Login passwords, forwarding rules and startup commands are skipped. Existing connections only receive missing keys.","不匯入登入密碼、轉送規則或啟動命令。已有的連線僅補上缺少的私鑰。"]],
    ["已匹配",["Matched","已配對"]],
    ["复用工作区私钥",["Already in workspace","使用工作區私鑰"]],
    ["需要口令",["Passphrase required","需要密碼"]],
    ["未找到私钥",["Key not found","找不到私鑰"]],
    ["同一编号有多把私钥",["Conflicting keys for this ID","同一編號有多把私鑰"]],
    ["格式不支持",["Unsupported format","不支援的格式"]],
    ["匹配私钥",["Match private key","配對私鑰"]],
    ["选择文件…",["Choose file…","選擇檔案…"]],
    ["使用已有私钥",["Use existing key","使用現有私鑰"]],
    ["导入并关联",["Import and assign","匯入並關聯"]],
    ["暂不关联",["Skip this key","暫不關聯"]],
    ["请完成私钥选择。",["Finish selecting the private key.","請完成私鑰選擇。"]],
    ["请为待补配的连接选择私钥，或取消勾选该连接。",["Select a private key for each repair or uncheck the connection.","請為待補配的連線選擇私鑰，或取消勾選該連線。"]],
    ["请输入私钥口令，或选择暂不关联。",["Enter the key passphrase or skip the key.","請輸入私鑰密碼，或選擇暫不關聯。"]],
    ["私钥",["Private key","私鑰"]],
    ["需选择私钥",["Select a private key","需選擇私鑰"]],
    ["需设置网络",["Set up network","需設定網路"]],
    ["需填用户名",["Enter username","需填使用者名稱"]],
    ["需重设端口转发",["Set up forwarding","需重設連接埠轉送"]],
    ["只补配私钥",["Key repair only","只補配私鑰"]],
    ["可导入",["New","可匯入"]],
    ["重复",["Duplicates","重複"]],
    ["无效",["Invalid","無效"]],
    ["不支持",["Unsupported","不支援"]],
    ["导入快捷命令",["Import quick commands","匯入快捷命令"]],
    ["新增命令",["New commands","新增命令"]],
    ["新增分组",["New groups","新增群組"]],
    ["跳过",["Skipped","略過"]],
    ["仅关联勾选的连接。不会导入登录密码，也不会执行快捷命令。",["Keys are assigned only to selected connections. Login passwords are skipped. Commands are never run on import.","只關聯勾選的連線。不匯入登入密碼，也不會執行快捷命令。"]],
    ["已选",["Selected","已選"]],
    ["请勾选要导入的内容。",["Select something to import.","請勾選要匯入的內容。"]],
    ["新增连接",["New connections","新增連線"]],
    ["已补配私钥",["Keys assigned to existing connections","已補配私鑰"]],
    ["待补充设置",["Need setup","待補充設定"]],
    ["采用 FinalShell 的字体、快捷键和关闭窗口偏好",["Apply FinalShell font, shortcuts and window close preferences","採用 FinalShell 的字型、快捷鍵與關閉視窗偏好"]],
    ["已导入终端设置",["Terminal settings imported","已匯入終端設定"]],
    ["无法读取密钥目录，可手动选择私钥。",["Cannot read the key catalog. Select a key manually.","無法讀取金鑰目錄，可手動選擇私鑰。"]],
    ["无法读取快捷命令，仍可导入连接。",["Cannot read quick commands. Connections can still be imported.","無法讀取快捷命令，仍可匯入連線。"]],
    ["工作区",["Workspace","工作區"]],
    ["跳板",["Jump host","跳板"]],
    ["改名",["Rename","重新命名"]],
    ["应用到连接",["Assign to connections","套用至連線"]],
    ["SHA-256 指纹",["SHA-256 fingerprint","SHA-256 指紋"]],
    ["仅管理当前工作区中的密钥。导入时请选择自己的私钥文件。",["Manage keys for this workspace only. Select your own private key file when importing.","僅管理目前工作區的金鑰。匯入時請選擇自己的私密金鑰檔案。"]],
    ["磁盘 /",["Disk /","磁碟 /"]],
    ["内存 ↓",["Memory ↓","記憶體 ↓"]],
    ["网络流量",["Network traffic","網路流量"]],
    ["等待下一次采样",["Waiting for next sample","等待下次取樣"]],
    ["根目录 /",["Root /","根目錄 /"]],
    ["↓ 下载",["↓ Down","↓ 下載"]],
    ["↑ 上传",["↑ Up","↑ 上傳"]],
    ["采样耗时",["Sample time","取樣耗時"]],
    ["含执行及传输时间",["Includes execution and transfer","包含執行及傳輸時間"]],
    ["挂载点 · 可用 / 容量",["Mounts · Free / Total","掛載點 · 可用 / 容量"]],
    ["已用",["Used","已用"]],
    ["未启用",["Disabled","未啟用"]],
    ["操作",["Actions","操作"]],
    ["转到",["Go to","前往"]],
    ["最近 1 / 5 / 15 分钟",["Last 1 / 5 / 15 minutes","最近 1 / 5 / 15 分鐘"]],
    ["没有匹配项。",["No matches.","沒有符合的項目。"]],
    ["暂无已连接的 SSH 会话。",["No connected SSH sessions.","目前沒有已連線的 SSH 工作階段。"]],
    ["无进程数据，请检查 ps 是否可用。",["No process data. Check whether ps is available.","沒有處理程序資料，請檢查 ps 是否可用。"]],
    ["本次采样中已无该进程，请清空筛选查看全部。",["This process is no longer present. Clear the filter to view all processes.","這次取樣已無此處理程序，請清除篩選以檢視全部。"]],
    ["本机和最多 4 个已勾选的 SSH 会话各发 1 个 ICMP 包，间隔至少 5 秒。各测点直连目标，不经过目标的代理或跳板机。",["This computer and up to four selected SSH sessions send one ICMP packet each, at least five seconds apart. Each source connects directly, bypassing the destination’s proxy or jump host.","本機和最多 4 個已勾選的 SSH 工作階段各發送 1 個 ICMP 封包，間隔至少 5 秒。各測點直連目標，不經過目標的代理或跳板機。"]],
    ["延迟单位为 ms。蓝色表示延迟，红色表示未收到回复，灰色表示测点不可用。仅已发包且未收到回复时计入丢包。",["Latency is shown in milliseconds. Blue shows latency, red shows unanswered packets and gray marks unavailable sources. Only sent packets with no reply count as lost.","延遲單位為 ms。藍色表示延遲，紅色表示未收到回覆，灰色表示測點無法使用。僅已傳送封包且未收到回覆時計入遺失。"]],
    ["请选择一台已保存的服务器。",["Select a saved server.","請選擇一台已儲存的伺服器。"]],
    ["请先在连接管理器中添加服务器。",["Add a server in Connections first.","請先在連線管理員中新增伺服器。"]],
    ["目标已变化，请刷新列表。",["The target has changed. Refresh the list.","目標已變更，請重新整理清單。"]],
    ["请先解除关联，包括回收站中的连接",["Unlink all connections first, including those in the trash","請先解除關聯，包括資源回收筒中的連線"]],
    ["删除未使用的节点",["Delete unused node","刪除未使用的節點"]],
    ["还没有 VLESS 节点。点「新增节点」粘贴链接或手动填写。",["No VLESS nodes yet. Click Add node to paste a link or enter the settings manually.","尚無 VLESS 節點。按「新增節點」貼上連結或手動填寫。"]],
    ["留空的用户标识和已保存的敏感参数会保留。修改节点后，关联连接下次连接时生效。",["Leave the user ID and sensitive fields blank to keep saved values. Changes take effect on the next connection.","留白的使用者識別碼和已儲存的敏感參數會保留。修改節點後，關聯連線下次連線時生效。"]],
    ["粘贴分享链接即可保存。也可以手动填写下方配置。",["Paste a share link to save, or enter the settings below.","貼上分享連結即可儲存，也可以手動填寫下方設定。"]],
    ["按名称、地址或分组筛选",["Filter by name, address or group","依名稱、位址或群組篩選"]],
    ["只应用到当前列表中勾选的连接。SSH 和远程桌面可混选，已有会话保持当前线路。",["Only checked connections in this list will change. You can select SSH and Remote Desktop together. Existing sessions keep their routes.","僅套用至目前清單中勾選的連線。SSH 和遠端桌面可混選，現有工作階段將保留目前線路。"]],
    ["没有客户端连接的代理会在 3 分钟后自动停止。停止代理会中断使用它的远程桌面。",["Proxies with no clients stop after three minutes. Stopping a proxy disconnects Remote Desktop sessions using it.","沒有用戶端連線的代理會在 3 分鐘後自動停止。停止代理會中斷使用該代理的遠端桌面。"]],
    ["这里还没有托管密钥。导入后可在 SSH 连接中选择。",["No managed keys yet. Import a key to use it with SSH connections.","尚無受管理金鑰。匯入後可在 SSH 連線中選取。"]],
    ["已关联的连接会继续使用同一把密钥。",["Linked connections will continue using the same key.","已關聯的連線會繼續使用相同的金鑰。"]],
    ["没有匹配的连接。",["No matching connections.","沒有符合的連線。"]],
    ["这个分组还没有快捷命令。",["No quick commands in this group.","這個群組尚無快捷命令。"]],
    ["没有匹配的历史记录。",["No matching history.","沒有符合的歷程紀錄。"]],
    ["还没有发送过手动命令。",["No manual commands sent yet.","尚未傳送手動命令。"]],
    ["可使用 {{参数:环境=demo}}，发送前会提示确认。",["Use {{参数:环境=demo}} for parameters. You’ll be prompted to confirm before sending.","可使用 {{参数:环境=demo}}，傳送前會提示確認。"]],
    ["SSH 测速",["SSH speed test","SSH 測速"]],
    ["正在接收 1 MiB 测试数据…",["Receiving a 1 MiB sample…","正在接收 1 MiB 測試資料…"]],
    ["从当前会话接收 1 MiB 测试数据，不写入文件",["Receive 1 MiB from this session without writing a file","從目前工作階段接收 1 MiB 測試資料，不寫入檔案"]],
    ["确认结束进程",["Confirm process termination","確認結束程序"]],
    ["结束进程",["End process","結束程序"]],
    ["将发送 SIGTERM，可能中断正在运行的服务。",["Sending SIGTERM may interrupt running services.","將傳送 SIGTERM，可能中斷正在執行的服務。"]],
    ["已发送终止请求，请刷新确认进程状态。",["SIGTERM sent. Refresh to check the process status.","已傳送終止請求，請重新整理確認程序狀態。"]],
    ["休眠后台终端",["Suspend background terminals","休眠背景終端機"]],
    ["后台终端已暂停绘制",["Rendering paused for background terminals","背景終端機已暫停繪製"]],
    ["跨窗口搜索",["Search across windows","跨視窗搜尋"]],
    ["搜索所有终端",["Search all terminals","搜尋所有終端機"]],
    ["搜索",["Search","搜尋"]],
    ["正在搜索…",["Searching…","正在搜尋…"]],
    ["暂无匹配结果",["No matches","暫無符合的結果"]],
    ["测试延迟",["Test latency","測試延遲"]],
    ["正在测试…",["Testing…","正在測試…"]],
    ["仅统计到节点的 TCP 连接时间",["Measures only the TCP connection time to the node","僅計算連線至節點的 TCP 連線時間"]],
    ["••••••••   已保存，留空保留",["••••••••   Saved · Leave blank to keep","••••••••   已儲存，留白保留"]],
    ["••••••••　来自链接",["••••••••   From link","••••••••　來自連結"]],
    ["••••••••　已保存",["••••••••   Saved","••••••••　已儲存"]],
    ["安全设置",["Security","安全性設定"]],
    ["按连接名称或主机筛选",["Filter by connection name or host","依連線名稱或主機篩選"]],
    ["按名称或 PID 筛选",["Filter by name or PID","依名稱或 PID 篩選"]],
    ["按名称筛选",["Filter by name","依名稱篩選"]],
    ["按名称筛选，Esc 清除",["Filter by name · Esc to clear","依名稱篩選，Esc 清除"]],
    ["按住 Ctrl 滚动鼠标滚轮，临时调整当前终端字号。",["Hold Ctrl and scroll to temporarily resize text in the current terminal.","按住 Ctrl 捲動滑鼠滾輪，可暫時調整目前終端機的字型大小。"]],
    ["包含其他窗口的会话",["Include sessions from other windows","包含其他視窗的工作階段"]],
    ["保存",["Save","儲存"]],
    ["保存本工作区各窗口的 SSH 标签、分屏和文件目录。恢复时会重新连接，跳过已删除或目标已更改的连接。不会保存或执行命令。",["Save SSH tabs, splits and file locations across windows in this workspace. Restore reconnects to unchanged destinations and skips removed connections. Commands are never saved or run.","儲存本工作區各視窗的 SSH 分頁、分割畫面與檔案目錄。還原時會重新連線，略過已刪除或目標已變更的連線。不會儲存或執行命令。"]],
    ["保存并关闭",["Save and close","儲存並關閉"]],
    ["保存当前工作现场",["Save current layout","儲存目前工作現場"]],
    ["保存连接时会把新节点加入工作区。",["Saving the connection adds the new node to this workspace.","儲存連線時會將新節點加入工作區。"]],
    ["备份密码",["Backup password","備份密碼"]],
    ["备注",["Notes","備注"]],
    ["本窗口已连接的 SSH 会话",["Connected SSH sessions in this window","本視窗已連線的 SSH 工作階段"]],
    ["本次会话的传输队列",["Session transfers","本工作階段的傳輸佇列"]],
    ["本次会话的访问历史",["Session file history","本工作階段的存取歷程"]],
    ["本次连接的指纹",["Current fingerprint","本次連線的指紋"]],
    ["本次输入只用于当前会话。需要保存时可编辑连接。",["This password is used only for this session. Edit the connection to save it.","本次輸入僅用於目前工作階段。如需儲存可編輯連線。"]],
    ["本地 → 远程",["Local → Remote","本機 → 遠端"]],
    ["本机",["Local","本機"]],
    ["编辑",["Edit","編輯"]],
    ["编辑 VLESS 节点",["Edit VLESS node","編輯 VLESS 節點"]],
    ["编辑分组",["Edit group","編輯群組"]],
    ["编辑快捷命令",["Edit quick command","編輯快速命令"]],
    ["编辑连接",["Edit connection","編輯連線"]],
    ["编辑命令分组",["Edit command group","編輯命令群組"]],
    ["编辑器发送范围",["Editor targets","編輯器傳送範圍"]],
    ["编辑文本",["Edit text","編輯文字"]],
    ["部分标签未恢复",["Some tabs could not be restored","部分分頁未還原"]],
    ["部分连接未打开",["Some connections could not be opened","部分連線未開啟"]],
    ["部分命令未发送",["Some commands could not be sent","部分命令未傳送"]],
    ["采样状态",["Sampling status","取樣狀態"]],
    ["参数按原文替换。请核对下面的命令和引号。",["Parameters are inserted verbatim. Check the command and quotation marks below.","參數會按原文取代。請核對下方的命令及引號。"]],
    ["测点",["Source","測點"]],
    ["测点不可用",["Unavailable","測點無法使用"]],
    ["测点执行超时",["Source timed out","測點執行逾時"]],
    ["查看备份",["Inspect backup","檢視備份"]],
    ["查找",["Find","尋找"]],
    ["查找…",["Find…","尋找…"]],
    ["查找当前终端",["Find in terminal","在目前終端機中尋找"]],
    ["查找命令",["Find commands","尋找命令"]],
    ["查找替换",["Find and replace","尋找與取代"]],
    ["常规",["General","常規"]],
    ["常驻内存",["Resident memory","常駐記憶體"]],
    ["传输队列",["Transfers","傳輸佇列"]],
    ["传输方式",["Transport","傳輸方式"]],
    ["传输中",["Transferring","傳輸中"]],
    ["创建",["Create","建立"]],
    ["打开",["Open","開啟"]],
    ["打开分组内连接",["Open connections in group","開啟群組內連線"]],
    ["打开工作区",["Open workspace","開啟工作區"]],
    ["打开连接",["Open connection","開啟連線"]],
    ["打开命令输入栏",["Open command bar","開啟命令輸入列"]],
    ["打开目录",["Open folder","開啟目錄"]],
    ["打开远程桌面",["Open Remote Desktop","開啟遠端桌面"]],
    ["大小",["Size","大小"]],
    ["代理地址",["Proxy address","代理地址"]],
    ["代理服务器",["Proxy server","代理伺服器"]],
    ["代理节点",["Proxy node","代理節點"]],
    ["代理密码",["Proxy password","代理密碼"]],
    ["代理认证",["Proxy authentication","代理認證"]],
    ["代理用户名（可选）",["Proxy username (optional)","代理使用者名稱（選填）"]],
    ["带有特殊权限的项目不会被修改。",["Items with special permissions are skipped.","具有特殊權限的項目不會變更。"]],
    ["待配置代理",["Proxy required","待設定代理"]],
    ["单个配置文件",["Single configuration file","單一設定檔"]],
    ["当前",["Current","目前"]],
    ["当前传输进度",["Current transfer progress","目前傳輸進度"]],
    ["当前会话",["Current","目前連線"]],
    ["当前主密码",["Current master password","目前主密碼"]],
    ["导出",["Export","匯出"]],
    ["导出加密备份",["Export encrypted backup","匯出加密備份"]],
    ["导入",["Import","匯入"]],
    ["导入 ApexShell 加密备份",["Import an encrypted ApexShell backup","匯入 ApexShell 加密備份"]],
    ["导入备份",["Import backup","匯入備份"]],
    ["导入本机私钥",["Import local private key","匯入本機私密金鑰"]],
    ["导入并打开",["Import and open","匯入並開啟"]],
    ["导入后打开新工作区。当前工作区会保留，可在左上角切换。",["The imported workspace will open. Your current workspace will remain available in the top-left menu.","匯入後開啟新工作區。保留目前工作區，可在左上角切換。"]],
    ["导入加密备份",["Import encrypted backup","匯入加密備份"]],
    ["导入连接",["Import connections","匯入連線"]],
    ["导入时需要备份密码。已设主密码的工作区还要用原主密码解锁。",["You need the backup password to import this file. If the workspace has a master password, you also need that original password.","匯入時需要備份密碼。已設定主密碼的工作區還需要使用原主密碼解鎖。"]],
    ["导入选中",["Import selected","匯入所選項目"]],
    ["导入中心",["Import Center","匯入中心"]],
    ["登录成功后加密保存到当前工作区",["Save encrypted in this workspace after a successful login","登入成功後加密儲存至目前工作區"]],
    ["登录密码",["Login password","登入密碼"]],
    ["等待采样",["Waiting","等待取樣"]],
    ["点击按键后直接按新组合，Esc 取消，退格清空。Ctrl + C 保留给终端中断。",["Click a shortcut and press the new keys. Esc cancels and Backspace clears. Ctrl + C is reserved for terminal interrupts.","點選快速鍵後按下新組合，Esc 取消，Backspace 清除。Ctrl + C 保留給終端機中斷。"]],
    ["调整侧栏宽度",["Resize sidebar","調整側欄寬度"]],
    ["调整连接列表栏位",["Configure columns","調整連線清單欄位"]],
    ["调整文件面板高度",["Resize the files panel","調整檔案面板高度"]],
    ["丢包",["Loss","遺失"]],
    ["读取范围",["Source type","讀取範圍"]],
    ["端口",["Port","連接埠"]],
    ["端口转发",["Port forwarding","連接埠轉送"]],
    ["断开",["Disconnect","中斷"]],
    ["对比本次回显（采集发送后约 3 秒的输出）",["Compare output for about 3 seconds after sending","比較本次輸出（收集傳送後約 3 秒的輸出）"]],
    ["对比上次群发回显",["Compare last broadcast output","比較上次群發輸出"]],
    ["多地点 Ping",["Multi-site Ping","多地點 Ping"]],
    ["多机上传",["Batch upload","多機上傳"]],
    ["发布页",["Releases","發行頁面"]],
    ["发送",["Send","傳送"]],
    ["发送到",["Send to","傳送至"]],
    ["发送命令",["Send command","傳送命令"]],
    ["发送时追加回车",["Append Enter on send","傳送時追加回車"]],
    ["访问历史",["History","存取歷程"]],
    ["放弃修改",["Discard changes","捨棄變更"]],
    ["分组",["Group","分組"]],
    ["服务名称",["Service name","服務名稱"]],
    ["复制",["Copy","複製"]],
    ["复制标签",["Duplicate tab","複製分頁"]],
    ["复制命令",["Copy command","複製命令"]],
    ["复制目录路径",["Copy folder path","複製目錄路徑"]],
    ["复制所选路径",["Copy selected paths","複製所選路徑"]],
    ["复制选区",["Copy selection","複製選區"]],
    ["复制主机地址",["Copy host address","複製主機位址"]],
    ["覆盖同名文件（默认跳过）",["Overwrite existing files (skip by default)","覆寫同名檔案（預設略過）"]],
    ["改回直连",["Switch to direct","改回直連"]],
    ["高度",["Height","高度"]],
    ["跟随系统",["System default","跟隨系統"]],
    ["跟随终端报告的目录",["Follow the terminal’s working folder","跟隨終端機回報的目錄"]],
    ["跟随终端目录",["Follow terminal folder","跟隨終端機目錄"]],
    ["更多文件操作",["More file actions","更多檔案操作"]],
    ["更改主机、端口、用户名或认证方式后，不会沿用旧密码。",["Changing the host, port, username or authentication method clears the saved password.","變更主機、連接埠、使用者名稱或驗證方式後，不會沿用舊密碼。"]],
    ["工作区菜单",["Workspace menu","工作區選單"]],
    ["工作区主密码",["Workspace master password","工作區主密碼"]],
    ["工作现场",["Session layouts","工作現場"]],
    ["工作现场…",["Session layouts…","工作現場…"]],
    ["公钥（pbk）",["Public key (pbk)","公開金鑰（pbk）"]],
    ["关闭",["Close","關閉"]],
    ["关闭标签",["Close Tab","關閉分頁"]],
    ["关闭窗口前始终确认",["Always confirm before closing a window","關閉視窗前一律確認"]],
    ["关闭其他",["Close others","關閉其他"]],
    ["关闭其他标签",["Close other tabs","關閉其他分頁"]],
    ["关闭全部",["Close all","關閉全部"]],
    ["关闭全部标签",["Close all tabs","關閉所有分頁"]],
    ["关于 ApexShell",["About ApexShell","關於 ApexShell"]],
    ["管理命令",["Manage command","管理命令"]],
    ["光标闪烁",["Blink the cursor","游標閃爍"]],
    ["滚动到底部",["Scroll to bottom","捲動到底部"]],
    ["还没有连接",["No connections yet","尚無連線"]],
    ["核对连接",["Review connections","核對連線"]],
    ["核对目标",["Review targets","核對目標"]],
    ["后退",["Back","上一頁"]],
    ["恢复工作现场",["Restore layout","還原工作現場"]],
    ["恢复默认快捷键",["Reset shortcuts","還原預設快速鍵"]],
    ["恢复默认列宽和显示",["Reset column layout","還原預設欄寬與顯示"]],
    ["恢复上次关闭窗口时的工作现场",["Restore the last window layout","還原上次關閉視窗時的工作現場"]],
    ["恢复手动保存的工作现场",["Restore a saved layout","還原手動儲存的工作現場"]],
    ["恢复所选",["Restore selected","還原所選項目"]],
    ["回车",["Enter","Enter"]],
    ["回复超时",["No reply","回覆逾時"]],
    ["回滚行数",["Scrollback lines","回捲行數"]],
    ["回收站",["Trash","資源回收筒"]],
    ["回收站为空。",["Trash is empty.","資源回收筒是空的。"]],
    ["会话",["Session","工作階段"]],
    ["会话总览",["Sessions","工作階段總覽"]],
    ["继续",["Continue","繼續"]],
    ["继续监控",["Resume","繼續監控"]],
    ["加密方式",["Encryption","加密方式"]],
    ["监听端口",["Listen port","接聽連接埠"]],
    ["剪切",["Cut","剪切"]],
    ["将包含子目录及隐藏文件，不跟随链接。",["Includes subfolders and hidden files. Links are skipped.","將包含子目錄及隱藏檔案，不跟隨連結。"]],
    ["交换",["Swap","交換"]],
    ["接受并保存",["Accept and save","接受并儲存"]],
    ["节点地址",["Node address","節點位址"]],
    ["节点名称",["Node name","節點名稱"]],
    ["解析填入",["Fill from link","解析填入"]],
    ["界面语言",["Display language","介面語言"]],
    ["仅本窗口本次使用期间保留，点击命令载入编辑器。",["History is kept only while this window is open. Click a command to load it.","僅在此視窗開啟期間保留，點選命令可載入編輯器。"]],
    ["仅导入选中的连接信息。密码、私钥和启动命令不会迁移。需要代理或密钥的连接请在导入后配置。",["Only the selected connections are imported. Passwords, private keys and startup commands are skipped. Configure proxies and keys after importing.","只匯入所選的連線資訊。密碼、私密金鑰和啟動命令不會移轉。需要代理或金鑰的連線請在匯入後設定。"]],
    ["仅用于这次连接。",["Used only for this connection.","僅用於這次連線。"]],
    ["仅在当前服务器内移动，遇到同名项目停止，不覆盖。",["Move only within this server. Stop on name conflicts without overwriting.","僅在目前伺服器內移動，遇到同名項目即停止，不覆寫。"]],
    ["近 30 次",["Last 30","最近 30 次"]],
    ["进程",["Processes","處理程序"]],
    ["进程名称",["Process name","處理程序名稱"]],
    ["进程明细",["Processes","處理程序詳細資料"]],
    ["经典黑",["Classic black","經典黑"]],
    ["旧指纹",["Previous fingerprint","舊指紋"]],
    ["开始监控",["Start","開始監控"]],
    ["可以新建 SSH 或 RDP 连接，也可以导入已有的 ApexShell 工作区。",["Create an SSH or RDP connection or import an existing ApexShell workspace.","可以新增 SSH 或 RDP 連線，也可以匯入現有的 ApexShell 工作區。"]],
    ["空格",["Space","空白鍵"]],
    ["快捷键",["Shortcuts","快速鍵"]],
    ["快捷命令",["Commands","快捷命令"]],
    ["快捷命令发送范围",["Quick command targets","快捷命令傳送範圍"]],
    ["快速连接",["Quick Connect","快速連線"]],
    ["宽度",["Width","寬度"]],
    ["历史",["History","歷程"]],
    ["连接",["Connect","連線"]],
    ["连接断开",["Disconnected","連線中斷"]],
    ["连接方式",["Connection method","連線方式"]],
    ["连接方式待确认",["Confirm connection method","連線方式待確認"]],
    ["连接管理器",["Connections","連線管理員"]],
    ["连接列表",["Connections","連線清單"]],
    ["连接全部",["Connect all","連線全部"]],
    ["连接已断开",["Disconnected","連線已中斷"]],
    ["另存为快捷命令",["Save as quick command","另存為快捷命令"]],
    ["流控",["Flow","流量控制"]],
    ["留空则打开时不询问",["Leave blank to open without a prompt","留白則開啟時不詢問"]],
    ["留空则连接时询问",["Leave blank to prompt at connection","留白則連線時詢問"]],
    ["路径",["Path","路徑"]],
    ["没有符合当前筛选条件的项目。",["No matching items.","沒有符合目前篩選條件的項目。"]],
    ["没有匹配的连接",["No matching connections","沒有符合的連線"]],
    ["密码",["Password","密碼"]],
    ["密码、私钥和启动命令不会迁移。原有连接及回收站中的重复记录已跳过。",["Passwords, private keys and startup commands are skipped. Duplicates in the workspace and trash are excluded.","密碼、私密金鑰和啟動命令不會移轉。已略過現有連線及資源回收筒中的重複紀錄。"]],
    ["密钥改名",["Rename key","重新命名金鑰"]],
    ["密钥管理",["Key manager","金鑰管理"]],
    ["密钥名称",["Key name","金鑰名稱"]],
    ["名称",["Name","名稱"]],
    ["明亮白",["Bright white","明亮白"]],
    ["命令",["Command","命令"]],
    ["命令编辑器",["Editor","命令編輯器"]],
    ["命令分组",["Command groups","命令分組"]],
    ["命令历史",["Command history","命令歷程"]],
    ["命令输入栏",["Command bar","命令輸入列"]],
    ["模式",["Mode","模式"]],
    ["墨黑",["Ink black","墨黑"]],
    ["默认",["Default","預設"]],
    ["默认使用节点地址",["Defaults to node address","預設使用節點位址"]],
    ["默认使用主机地址",["Defaults to host address","預設使用主機位址"]],
    ["默认跳过同名文件。最多同时向 3 台服务器上传。",["Existing files are skipped by default. Up to three servers receive files at a time.","預設略過同名檔案。最多同時上傳至 3 台伺服器。"]],
    ["目标不可达",["Unreachable","無法到達目標"]],
    ["目标地址无效",["Invalid target","目標位址無效"]],
    ["目标端口",["Target port","目標連接埠"]],
    ["目标分组",["Destination group","目標群組"]],
    ["目标服务器",["Target server","目標伺服器"]],
    ["目标目录",["Destination folder","目標目錄"]],
    ["目标主机",["Destination host","目標主機"]],
    ["目录为空",["Empty folder","目錄是空的"]],
    ["内存",["Memory","記憶體"]],
    ["排队中",["Queued","排隊中"]],
    ["配色",["Colors","配色"]],
    ["配置来源",["Import from","設定來源"]],
    ["批量代理",["Set proxies","批次代理"]],
    ["批量设置 VLESS",["Assign VLESS to connections","批次設定 VLESS"]],
    ["平均",["Avg","平均"]],
    ["其他连接可共用此节点。",["Other connections can share this node.","其他連線可共用此節點。"]],
    ["启动时间",["Start time","啟動時間"]],
    ["启用 Bash / Zsh 目录报告…",["Enable Bash / Zsh folder reporting…","啟用 Bash / Zsh 目錄回報…"]],
    ["启用当前 Shell 的目录报告",["Enable folder reporting for this shell","啟用目前 Shell 的目錄回報"]],
    ["启用服务器监控（Exec Channel）",["Enable server monitoring (Exec Channel)","啟用伺服器監控（Exec Channel）"]],
    ["前进",["Forward","下一頁"]],
    ["切换侧栏",["Toggle sidebar","切換側欄"]],
    ["切换到远程桌面并保存后，将移除此连接的 SSH 隧道。",["Switching to Remote Desktop and saving removes the SSH tunnels from this connection.","切換為遠端桌面並儲存後，將移除此連線的 SSH 通道。"]],
    ["切换工作区",["Switch workspace","切換工作區"]],
    ["切换目录树",["Toggle folder tree","切換目錄樹"]],
    ["清除已保存的密码",["Clear saved password","清除已儲存的密碼"]],
    ["清空",["Clear","清空"]],
    ["清空编辑器",["Clear editor","清空編輯器"]],
    ["清空记录",["Clear history","清空紀錄"]],
    ["清空命令历史",["Clear command history","清空命令歷程"]],
    ["清空统计",["Clear stats","清除統計"]],
    ["清空最近连接",["Clear recent connections","清空最近連線"]],
    ["清屏",["Clear screen","清屏"]],
    ["请按键…",["Press keys…","請按鍵…"]],
    ["请保持 ApexShell 运行，登录密码在远程桌面客户端里输入。",["Keep ApexShell running and enter your password in the Remote Desktop client.","請保持 ApexShell 執行，在遠端桌面用戶端輸入登入密碼。"]],
    ["请稍候…",["Please wait…","請稍候…"]],
    ["请手动复制路径",["Copy path manually","請手動複製路徑"]],
    ["请输入主密码",["Enter master password","請輸入主密碼"]],
    ["请先从可信渠道核对新指纹。无法确认时请取消连接。",["Verify the new fingerprint through a trusted source. Cancel if you cannot verify it.","請先透過可信管道核對新指紋。無法確認時請取消連線。"]],
    ["请选择 Ctrl 或 Alt 组合键或功能键。Ctrl + C 和 Alt + 1 至 9 已保留。",["Use a function key or a shortcut with Ctrl or Alt. Ctrl + C and Alt + 1–9 are reserved.","請選擇 Ctrl 或 Alt 組合鍵或功能鍵。Ctrl + C 和 Alt + 1 到 9 已保留。"]],
    ["请选择连接方式",["Choose a connection method","請選擇連線方式"]],
    ["请选择网络路径。原连接的代理设置不会自动改为直连。",["Choose a network route. Existing proxy settings won’t switch to a direct connection automatically.","請選擇網路路徑。原連線的代理設定不會自動改為直連。"]],
    ["请选择直连的 SSH 连接",["Choose a direct SSH connection","請選擇直連的 SSH 連線"]],
    ["请与服务器控制台显示的指纹核对，确认一致后再接受。",["Accept only if the fingerprint matches the one shown in the server console.","請與伺服器主控台顯示的指紋核對，確認一致後再接受。"]],
    ["取消",["Cancel","取消"]],
    ["取消 VLESS，改回直连",["Remove VLESS and connect directly","取消 VLESS，改回直連"]],
    ["取消 ZMODEM",["Cancel ZMODEM","取消 ZMODEM"]],
    ["取消本批",["Cancel batch","取消本批"]],
    ["取消传输",["Cancel transfer","取消傳輸"]],
    ["取消分屏",["Unsplit","取消分割"]],
    ["取消跟随终端",["Stop following terminal","停止跟隨終端機"]],
    ["取消工作区主密码",["Remove workspace master password","取消工作區主密碼"]],
    ["取消余下任务",["Cancel remaining tasks","取消其餘工作"]],
    ["全部会话",["All","全部連線"]],
    ["全部连接",["All connections","所有連線"]],
    ["全部逻辑核心",["All logical cores","全部邏輯核心"]],
    ["全部替换",["Replace all","全部替換"]],
    ["全部网卡",["All adapters","所有網路介面卡"]],
    ["全屏",["Full screen","全螢幕"]],
    ["全选",["Select all","全選"]],
    ["全选 / 清空",["Select all / Clear","全選 / 清空"]],
    ["全选当前列表",["Select all listed items","全選目前清單"]],
    ["全选筛选结果",["Select all results","全選篩選結果"]],
    ["权限",["Mode","權限"]],
    ["确定",["OK","確定"]],
    ["确认 SSH 主机指纹",["Verify SSH host fingerprint","確認 SSH 主機指紋"]],
    ["确认导入",["Confirm import","確認匯入"]],
    ["确认发送",["Send command","確認傳送"]],
    ["确认命令参数",["Confirm command parameters","確認命令參數"]],
    ["确认群发",["Confirm broadcast","確認群發"]],
    ["确认上传",["Confirm upload","確認上傳"]],
    ["群发回显对比",["Compare broadcast output","群發輸出比較"]],
    ["认证方式",["Authentication","驗證方式"]],
    ["柔和米色",["Soft beige","柔和米色"]],
    ["如代理要求用户标识，请填写代理用户名。",["Enter a proxy username if the proxy requires a user ID.","如果代理要求使用者識別碼，請填寫代理使用者名稱。"]],
    ["如填写代理用户名，连接时会询问代理密码。",["If you enter a proxy username, you’ll be prompted for the proxy password when connecting.","填寫代理使用者名稱後，連線時會詢問代理密碼。"]],
    ["三位八进制权限，仅修改当前项目",["Three-digit octal mode for this item only","三位八進位權限，僅修改目前項目"]],
    ["筛选名称、地址、用户名或分组",["Filter by name, host, username or group","篩選名稱、位址、使用者名稱或群組"]],
    ["筛选预览连接",["Filter connections","篩選預覽連線"]],
    ["筛选远端文件",["Filter remote files","篩選遠端檔案"]],
    ["删除",["Delete","刪除"]],
    ["删除分组",["Delete group","刪除群組"]],
    ["删除规则",["Remove rule","刪除規則"]],
    ["删除节点",["Delete node","刪除節點"]],
    ["删除空分组",["Delete empty group","刪除空白群組"]],
    ["删除快捷命令",["Delete quick command","刪除快速命令"]],
    ["删除连接",["Delete connection","刪除連線"]],
    ["删除所选项目",["Delete selection","刪除所選項目"]],
    ["删除托管密钥",["Delete managed key","刪除受管理金鑰"]],
    ["删除远端项目",["Delete remote items","刪除遠端項目"]],
    ["上传",["Upload","上傳"]],
    ["上传文件",["Upload file","上傳檔案"]],
    ["上传文件夹",["Upload folder","上傳資料夾"]],
    ["上级分组",["Parent group","上層群組"]],
    ["上级目录",["Parent folder","上層目錄"]],
    ["上下分屏",["Split top and bottom","上下分屏"]],
    ["上一标签",["Previous Tab","上一分頁"]],
    ["上一个",["Previous","上一個"]],
    ["上一页",["Previous page","上一頁"]],
    ["尚未保存",["Unsaved changes","尚未儲存"]],
    ["设置 VLESS",["Set VLESS","設定 VLESS"]],
    ["深海蓝",["Deep ocean","深海藍"]],
    ["使用跳板机的登录设置。首次连接时分别确认跳板机和目标服务器的主机指纹。",["Use the jump host’s login settings. On first connection, verify the jump host and destination fingerprints separately.","使用跳板機的登入設定。首次連線時請分別確認跳板機與目標伺服器的主機指紋。"]],
    ["试试主机名、地址或用户名。",["Try a hostname, address or username.","試試主機名稱、位址或使用者名稱。"]],
    ["手动输入命令",["Enter a command","手動輸入命令"]],
    ["属性与权限",["Properties and permissions","內容與權限"]],
    ["鼠标",["Mouse","滑鼠"]],
    ["刷新",["Refresh","重新整理"]],
    ["刷新列表",["Refresh list","重新整理清單"]],
    ["双击 Ctrl 切换命令输入栏",["Double-tap Ctrl to toggle the command bar","按兩下 Ctrl 切換命令輸入列"]],
    ["私钥口令",["Key passphrase","私鑰口令"]],
    ["搜索连接或分组",["Search","搜尋連線或群組"]],
    ["搜索名称、主机或账号",["Find by name, host or account","搜尋名稱、主機或帳號"]],
    ["搜索文件名或路径",["Search by filename or path","搜尋檔名或路徑"]],
    ["随 SSH 会话启停。监听地址固定为 127.0.0.1，本地转发由服务器访问目标，远程转发由这台电脑访问目标。",["Forwarding runs with the SSH session and listens on 127.0.0.1. The server reaches the destination for local forwarding. This computer reaches it for remote forwarding.","隨 SSH 工作階段啟停。接聽位址固定為 127.0.0.1，本機轉送由伺服器存取目標，遠端轉送由這台電腦存取目標。"]],
    ["隧道",["Tunnels","隧道"]],
    ["锁定工作区",["Lock workspace","鎖定工作區"]],
    ["替换",["Replace","替換"]],
    ["替换为",["Replace with","取代為"]],
    ["添加规则",["Add rule","添加規則"]],
    ["添加快捷命令",["Add quick command","新增快捷命令"]],
    ["添加命令",["Add command","新增命令"]],
    ["添加命令…",["Add command…","新增命令…"]],
    ["跳板机",["Jump host","跳板機"]],
    ["跳板机登录",["Jump host sign-in","跳板機登入"]],
    ["跳板机密码",["Jump host password","跳板機密碼"]],
    ["停止",["Stop","停止"]],
    ["停止代理",["Stop proxy","停止代理"]],
    ["停止排队",["Stop queue","停止排隊"]],
    ["托管密钥",["Managed keys","受管理金鑰"]],
    ["拖动表头分隔线调整列宽，双击分隔线恢复自动宽度。列布局保存在这台电脑上。",["Drag a header divider to resize, or double-click it to reset. This computer stores the column layout.","拖曳表頭分隔線調整欄寬，按兩下還原自動寬度。欄位配置會儲存在這台電腦上。"]],
    ["拖动调宽，双击复位",["Drag to resize, double-click to reset","拖曳調整寬度，按兩下還原"]],
    ["外部私钥 · 需重新导入",["External key · Reimport required","外部私密金鑰 · 需重新匯入"]],
    ["外部远程桌面客户端会自行询问密码。保存的 RDP 凭据可以随工作区迁移。",["Your Remote Desktop client prompts for the password. Saved RDP credentials can migrate with the workspace.","外部遠端桌面用戶端會自行詢問密碼。儲存的 RDP 認證可隨工作區移轉。"]],
    ["网络",["Network","網路"]],
    ["网络接口",["Network adapter","網路介面"]],
    ["为此分组设置 VLESS",["Assign VLESS to group","為此群組設定 VLESS"]],
    ["未分组",["Ungrouped","未分組"]],
    ["未加密可留空",["Leave blank if unencrypted","未加密可留白"]],
    ["未设置",["Unassigned","未設定"]],
    ["未设置主密码时，拿到工作区文件的人也能使用其中的登录凭据。",["Without a master password, anyone with the workspace files can use saved credentials.","未設定主密碼時，取得工作區檔案的人也能使用其中的登入認證。"]],
    ["未选择",["Not selected","未選取"]],
    ["未找到",["Not found","找不到"]],
    ["未找到新连接",["No new connections found","找不到新連線"]],
    ["文件",["Files","檔案"]],
    ["文件名",["Filename","檔案名"]],
    ["无",["None","無"]],
    ["无 ICMP 权限",["ICMP denied","無 ICMP 權限"]],
    ["无操作",["Do nothing","無操作"]],
    ["系统概览",["System overview","系統概觀"]],
    ["下一标签",["Next Tab","下一分頁"]],
    ["下一个",["Next","下一個"]],
    ["下一页",["Next page","下一頁"]],
    ["下载",["Download","下載"]],
    ["下载到所选目录",["Download to folder","下載至所選目錄"]],
    ["下载所选项目",["Download selection","下載所選項目"]],
    ["显示快捷菜单",["Show context menu","顯示快捷選單"]],
    ["显示隐藏文件",["Show hidden files","顯示隱藏檔案"]],
    ["详情",["Details","詳細資料"]],
    ["响应正常",["Reply","回應正常"]],
    ["协议",["Protocol","協議"]],
    ["新工作区名称",["New workspace name","新工作區名稱"]],
    ["新建窗口",["New window","新增視窗"]],
    ["新建分组",["New group","新增分組"]],
    ["新建工作区",["New workspace","新增工作區"]],
    ["新建连接",["New connection","新增連線"]],
    ["新建命令分组",["New command group","新增命令群組"]],
    ["新建目录",["New folder","新增目錄"]],
    ["新建文件",["New file","新增檔案"]],
    ["新建文件夹…",["New folder…","新增資料夾…"]],
    ["新建远端目录",["New remote folder","新增遠端目錄"]],
    ["新建远端文件",["New remote file","新增遠端檔案"]],
    ["新建子分组",["New subgroup","新增子群組"]],
    ["新节点",["New node","新節點"]],
    ["新节点分享链接",["New node share link","新節點分享連結"]],
    ["新增 VLESS 节点",["Add VLESS node","新增 VLESS 節點"]],
    ["新增节点",["Add node","新增節點"]],
    ["新主密码",["New master password","新主密碼"]],
    ["修改时间",["Modified","修改時間"]],
    ["需要新私钥时，请先从左下角的钥匙按钮导入。",["To add a private key, import it with the key button at the bottom left.","需要新的私密金鑰時，請先從左下角的金鑰按鈕匯入。"]],
    ["选项",["Settings","選項"]],
    ["选项…",["Settings…","選項…"]],
    ["选择 .rdp 文件或文件夹。保留多级分组、有效的窗口尺寸与全屏设置。",["Select an .rdp file or folder. Group hierarchy, valid window sizes and full-screen settings are preserved.","選取 .rdp 檔案或資料夾。保留多層群組、有效的視窗尺寸與全螢幕設定。"]],
    ["选择 .xsh 会话或 Sessions 文件夹。子文件夹将作为分组。",["Choose an .xsh session or a Sessions folder. Subfolders become groups.","選取 .xsh 工作階段或 Sessions 資料夾。子資料夾會轉為群組。"]],
    ["选择 config 文件。仅处理明确的 Host 别名和默认设置，不展开 Include 或执行命令。",["Choose a config file. Only explicit Host aliases and defaults are read. Includes are ignored and commands are never run.","選擇 config 檔案。僅處理明確的 Host 別名及預設設定，不展開 Include 或執行命令。"]],
    ["选择保存位置",["Choose location","選擇儲存位置"]],
    ["选择并预览",["Select and preview","選取並預覽"]],
    ["选择从 PuTTY Sessions 导出的 .reg 文件。只导入 SSH 会话，不修改注册表。",["Select a .reg file exported from PuTTY Sessions. Only SSH sessions are imported. The registry is left unchanged.","選擇從 PuTTY Sessions 匯出的 .reg 檔案。僅匯入 SSH 工作階段，不修改登錄檔。"]],
    ["选择导出的 WinSCP.ini。SFTP 和 SCP 站点转为 SSH 连接，并保留分组。",["Select an exported WinSCP.ini. SFTP and SCP sites become SSH connections, with groups preserved.","選擇匯出的 WinSCP.ini。SFTP 和 SCP 站台將轉為 SSH 連線，並保留群組。"]],
    ["选择连接方式",["Choose a connection method","選擇連線方式"]],
    ["选择文件",["Choose file","選取檔案"]],
    ["选择已保存的服务器",["Select a saved server","選取已儲存的伺服器"]],
    ["选中文本后自动复制",["Copy text on selection","選取文字後自動複製"]],
    ["移动",["Move","移動"]],
    ["移动到…",["Move to…","移至…"]],
    ["移动到分组…",["Move to group…","移至群組…"]],
    ["移动连接",["Move connections","移動連線"]],
    ["移动命令",["Move command","移動命令"]],
    ["移动远端项目",["Move remote items","移動遠端項目"]],
    ["移至新窗口",["Move to new window","移至新視窗"]],
    ["已保存到服务器",["Saved to server","已儲存到伺服器"]],
    ["已断开",["Disconnected","已中斷連線"]],
    ["已恢复，请重新指定跳板机",["Restored · Choose a new jump host","已還原，請重新指定跳板機"]],
    ["已连接",["Connected","已連線"]],
    ["已取消",["Canceled","已取消"]],
    ["已删除",["Deleted","已刪除"]],
    ["已删除的项目保留 30 天。恢复分组时，一起删除的子分组和连接也会还原。",["Deleted items are kept for 30 days. Restoring a group also restores the subgroups and connections deleted with it.","已刪除的項目會保留 30 天。還原群組時，一起刪除的子群組和連線也會一併還原。"]],
    ["已完成",["Completed","已完成"]],
    ["已暂停",["Paused","已暫停"]],
    ["隐藏查找",["Hide search","隱藏搜尋"]],
    ["隐藏点文件",["Hide dotfiles","隱藏點檔案"]],
    ["应用",["Apply","套用"]],
    ["应用节点",["Apply node","套用節點"]],
    ["永久删除",["Delete permanently","永久刪除"]],
    ["用户标识",["User ID","使用者識別碼"]],
    ["用户名",["Username","使用者名稱"]],
    ["右键",["Right button","右鍵"]],
    ["预览连接",["Preview connections","預覽連線"]],
    ["域名解析失败",["DNS lookup failed","網域名稱解析失敗"]],
    ["原工作区主密码",["Original workspace master password","原工作區主密碼"]],
    ["远程 → 本地",["Remote → Local","遠端 → 本機"]],
    ["远程文件内容",["Remote file contents","遠端檔案內容"]],
    ["远程桌面",["Remote Desktop","遠端桌面"]],
    ["远程桌面代理",["RDP proxies","遠端桌面代理"]],
    ["远端绝对目录，例如 /tmp",["Absolute remote path, e.g. /tmp","遠端絕對路徑，例如 /tmp"]],
    ["远端目录",["Remote folder","遠端目錄"]],
    ["远端目录，按 Enter 打开",["Remote path · Enter to open","遠端目錄，按 Enter 開啟"]],
    ["远端目录树",["Remote folders","遠端目錄樹"]],
    ["远端缺少 ping",["Ping not installed","遠端缺少 ping"]],
    ["远端执行失败",["Exec failed","遠端執行失敗"]],
    ["允许覆盖目标目录中的同名文件",["Overwrite existing files in the destination folder","允許覆寫目標目錄中的同名檔案"]],
    ["再次输入",["Confirm password","再次輸入"]],
    ["载入",["Load","載入"]],
    ["载入编辑器",["Load into editor","載入編輯器"]],
    ["载入命令",["Load command","載入命令"]],
    ["载入所选命令到编辑器",["Load selection in editor","載入所選命令到編輯器"]],
    ["暂停",["Pause","暫停"]],
    ["暂停监控",["Pause","暫停監控"]],
    ["粘贴",["Paste","貼上"]],
    ["粘贴到命令输入栏",["Paste into command bar","貼上到命令輸入列"]],
    ["粘贴到终端",["Paste into terminal","貼上到終端"]],
    ["粘贴新链接",["Paste a new link","貼上新連結"]],
    ["展开 / 折叠底部面板",["Expand or collapse bottom panel","展開 / 摺疊底部面板"]],
    ["这些选项随工作区备份同步。字体不可用时自动使用内置等宽字体。",["Workspace backups include these settings. The built-in monospace font is used if the selected font is unavailable.","這些選項會隨工作區備份同步。字型無法使用時會自動採用內建等寬字型。"]],
    ["整个文件夹",["Entire folder","整個資料夾"]],
    ["正在采样…",["Sampling…","正在采樣…"]],
    ["正在打开工作区…",["Opening workspace…","正在開啟工作區…"]],
    ["正在读取目录…",["Loading folder…","正在讀取目錄…"]],
    ["正在核对远端版本…",["Checking remote version…","正在核對遠端版本…"]],
    ["正在连接",["Connecting","正在連線"]],
    ["支持 Windows 0.8 及本版导出的 .apexbak 文件。下一步核对备份内容。",["Supports .apexbak files from Windows 0.8 and this version. Review the contents in the next step.","支援 Windows 0.8 及本版匯出的 .apexbak 檔案。下一步核對備份內容。"]],
    ["直接连接目标服务器。",["Connect directly to the server.","直接連線至目標伺服器。"]],
    ["直连",["Direct","直連"]],
    ["只接受本次",["Accept once","只接受本次"]],
    ["指纹",["Fingerprint","指紋"]],
    ["至少 8 个字符",["At least 8 characters","至少 8 個字元"]],
    ["中断",["Interrupt","中斷"]],
    ["中继地址",["Relay address","中繼位址"]],
    ["中继需已指向此 SSH 服务器。终端和 SFTP 共用中继，仍校验目标服务器的主机指纹。",["The relay must already point to this SSH server. Terminal and SFTP share the relay and verify the server fingerprint.","中繼需已指向此 SSH 伺服器。終端機和 SFTP 共用中繼，仍會驗證目標伺服器的主機指紋。"]],
    ["中键",["Middle button","中鍵"]],
    ["终端",["Terminal","終端機"]],
    ["终端 · 查找",["Terminal · Find","終端機 · 尋找"]],
    ["终端 · 复制",["Terminal · Copy","終端機 · 複製"]],
    ["终端 · 粘贴",["Terminal · Paste","終端機 · 貼上"]],
    ["终端、SFTP 和隧道使用同一节点。",["Terminal, SFTP and tunnels use the same node.","終端機、SFTP 和通道使用相同節點。"]],
    ["终端编码",["Encoding","終端編碼"]],
    ["终端选项…",["Terminal settings…","終端機選項…"]],
    ["重连",["Reconnect","重新連線"]],
    ["重命名",["Rename","重新命名"]],
    ["重命名命令分组",["Rename command group","重新命名命令群組"]],
    ["重试",["Retry","重試"]],
    ["重新采样",["Sample again","重新取樣"]],
    ["重新连接",["Reconnect","重新連線"]],
    ["重新选择",["Choose again","重新選取"]],
    ["主机",["Host","主機"]],
    ["主机必填。支持中英文列名，分组用 / 分隔，协议可填 SSH 或 RDP。",["Host is required. Use Chinese or English column names, / between groups, and SSH or RDP for the protocol.","主機為必填欄位。支援中英文欄名，群組用 / 分隔，通訊協定可填 SSH 或 RDP。"]],
    ["主机密钥已更改",["Host key changed","主機金鑰已變更"]],
    ["主密码（可选，至少 8 个字符）",["Master password (optional, at least 8 characters)","主密碼（選填，至少 8 個字元）"]],
    ["主密码用于打开这个工作区。取消后，能读取整个工作区的人也能使用其中的登录凭据。此前导出的备份仍使用原密码。",["The master password unlocks this workspace. Removing it allows anyone with the workspace files to use saved credentials. Earlier backups still use the old password.","主密碼用於開啟此工作區。移除後，能讀取整個工作區的人也能使用其中的登入認證。先前匯出的備份仍使用原密碼。"]],
    ["主目录",["Home folder","家目錄"]],
    ["转到终端",["Go to terminal","前往終端機"]],
    ["转发方向",["Direction","轉送方向"]],
    ["状态",["Status","狀態"]],
    ["资源监控与进程",["Resources and processes","資源監控與處理程序"]],
    ["字号",["Font size","字級"]],
    ["字体",["Font","字型"]],
    ["自动刷新",["Auto-refresh","自動重新整理"]],
    ["最大",["Max","最大"]],
    ["最多 4 MiB",["4 MiB limit","最多 4 MiB"]],
    ["最近连接",["Recent connections","最近連線"]],
    ["最小",["Min","最小"]],
    ["左右分屏",["Split left and right","左右分屏"]],
    ["Alt + ↑ 打开命令历史",["Alt + ↑ opens command history","Alt + ↑ 開啟命令歷程"]],
    ["CSV 表格",["CSV","CSV 表格"]],
    ["Ctrl + Enter 发送",["Ctrl + Enter to send","Ctrl + Enter 傳送"]],
    ["Exec 已禁用",["Exec disabled","Exec 已停用"]],
    ["GitHub 仓库",["GitHub repository","GitHub 儲存庫"]],
    ["IP 地址或域名",["IP address or hostname","IP 位址或網域名稱"]],
    ["ML-DSA-65 验证参数",["ML-DSA-65 verification","ML-DSA-65 驗證參數"]],
    ["SSH 登录",["SSH sign-in","SSH 登入"]],
    ["SSH 连接成功后可浏览远端目录。",["Connect via SSH to browse remote folders.","SSH 連線成功後即可瀏覽遠端目錄。"]],
    ["SSH 跳板机",["SSH jump host","SSH 跳板機"]],
    ["SSH、SFTP 与远程桌面连接管理。工作区保存在本机。",["SSH, SFTP and Remote Desktop connection manager. Workspaces are stored locally.","SSH、SFTP 與遠端桌面連線管理。工作區儲存在本機。"]],
    ["TCP 中继",["TCP relay","TCP 中繼"]],
    ["UUID 或用户标识",["UUID or user ID","UUID 或使用者識別碼"]],
    ["VLESS 分享链接",["VLESS share link","VLESS 分享連結"]],
    ["VLESS 节点",["VLESS node","VLESS 節點"]],
    ["VLESS 节点管理",["VLESS nodes","VLESS 節點管理"]],
    ["ZMODEM · 保存文件",["ZMODEM · Save file","ZMODEM · 儲存檔案"]],
    ["ZMODEM · 上传文件",["ZMODEM · Upload file","ZMODEM · 上傳檔案"]]
  ]);

  let language="zh-CN";
  function currentLanguage(){
    const choice=prefs().uiLanguage;
    if(choice==="system"){
      const locale=navigator.language;
      if(/^zh-(?:Hant|HK|TW|MO)(?:-|$)/i.test(locale))return "zh-TW";
      return /^zh(?:-|$)/i.test(locale)?"zh-CN":"en";
    }
    return choice==="en"||choice==="zh-TW"?choice:"zh-CN";
  }

  // Only numeric placeholders and fixed prefixes. Never pass a server name,
  // command, path, current input or terminal output through this function.
  const counted=[
    [/^打开选中的 (\d+) 条连接$/,"Open selected connections ($1)","開啟選取的 $1 條連線"],
    [/^为选中的 (\d+) 条连接设置 VLESS$/,"Set VLESS for selection ($1)","為選取的 $1 條連線設定 VLESS"],
    [/^删除选中的 (\d+) 条连接$/,"Delete selected connections ($1)","刪除選取的 $1 條連線"],
    [/^将 (\d+) 条连接移动到$/,"Move connections ($1) to","將 $1 條連線移至"],
    [/^更改 (\d+) 条连接的代理$/,"Change proxy for connections ($1)","變更 $1 條連線的代理"],
    [/^打开 (\d+) 条连接$/,"Open connections ($1)","開啟 $1 條連線"],
    [/^粘贴 (\d+) 项$/,"Paste items ($1)","貼上 $1 個項目"],
    [/^下载选中的 (\d+) 项$/,"Download selected items ($1)","下載選取的 $1 個項目"],
    [/^向 (\d+) 个会话上传$/,"Upload to sessions ($1)","上傳至 $1 個工作階段"],
    [/^上传完成 (\d+) \/ (\d+)$/,"Uploads complete · $1 / $2","上傳完成 $1 / $2"],
    [/^(\d+) 个在线会话$/,"Online · $1","$1 個線上工作階段"],
    [/^(\d+) 条连接　·　SSH (\d+)　·　RDP (\d+)$/,"Total $1 · SSH $2 · RDP $3","$1 條連線 · SSH $2 · RDP $3"],
    [/^RDP 代理 (\d+)$/,"RDP ($1)","RDP 代理 $1"],
    [/^当前列表已选 (\d+) 条$/,"Selected $1","目前清單已選 $1 項"],
    [/^本机 \+ (\d+) \/ 4 个 SSH 测点$/,"Local + $1 / 4 SSH sources","本機 + $1 / 4 個 SSH 測點"],
    [/^监控中 · (\d+) 个测点$/,"Monitoring · $1 sources","監控中 · $1 個測點"],
    [/^(\d+) \/ (\d+) 个进程 · 按 CPU 取前 1000 项$/,"$1 / $2 processes · Top 1,000 by CPU","$1 / $2 個處理程序 · 依 CPU 取前 1000 項"],
    [/^(\d+) \/ (\d+) 个在线会话 · 点击名称查看详情$/,"$1 / $2 online · Click a name for details","$1 / $2 個線上工作階段 · 點選名稱檢視詳細資料"],
    [/^选中 (\d+) · (\d+) \/ (\d+)$/,"Selected $1 · $2 / $3","已選 $1 · $2 / $3"],
    [/^已选 (\d+) \/ (\d+)(?: 个会话)?$/,"Selected $1 / $2","已選 $1 / $2"]
  ];
  function uiText(text){
    if(language==="zh-CN"||!text)return text;
    const index=language==="en"?0:1,entry=messages.get(text);
    if(entry)return entry[index];
    if(text.startsWith("✓ "))return "✓ "+uiText(text.slice(2));
    const suffix=/^(批量代理|隧道|停止排队)( \(\d+\))$/.exec(text);
    if(suffix)return uiText(suffix[1])+suffix[2];
    for(const pattern of counted)if(pattern[0].test(text))return text.replace(pattern[0],pattern[index+1]);
    return text;
  }

  // Keep the original literal per text node or attribute. The application can
  // replace a caption (e.g. Pause / Resume) independently of language changes.
  const sources=new WeakMap();
  function original(node){
    const old=sources.get(node);
    return old&&old.translated===node.nodeValue?old.source:node.nodeValue;
  }
  function translate(node,format=uiText){
    const source=original(node),translated=format(source);
    if(translated===node.nodeValue)return;
    if(source!==translated)sources.set(node,{source,translated});
    else sources.delete(node);
    node.nodeValue=translated;
  }
  function attributes(control,names=["title","aria-label","placeholder"]){
    for(const name of names){
      const attr=control.getAttributeNode(name);
      if(attr)translate(attr);
    }
  }
  function caption(control,format=uiText){
    if(!control)return;
    attributes(control);
    // Keep SVG icons, form controls, child nodes and their handlers intact.
    for(const n of control.childNodes)if(n.nodeType===Node.TEXT_NODE)translate(n,format);
  }
  function controls(selector,root=document){
    for(const el of root.querySelectorAll(selector))caption(el);
  }

  const fixed=[
    "#menu","#folders","#directoryTools","#search","#left .section>b","#nodes","#addGroup","#addServer","#tree",
    "#import","#export","#key","#sideSize","#sideToggle","#newTab","#batch","#dashboard","#options","#info",
    "#newServer","#importBackup",".connections thead :is(th,button,.columnGrip)",
    "#protocolFilter","#protocolFilter option","#split","#dock>.dockbar>button","#files>.tools>button","#path","#fileFilter","#fileTree",
    "#files .browser thead :is(button,.columnGrip)","#fileAll","#fileProgress","#cancelTransfer","#dismiss",
    "#commands .tools>:is(b,button,select)","#manualCommand",".sendBar>:is(span,label,select,button)",
    ".sendBar>select>option[value=current]",".sendBar>select>option[value=all]"
  ].join(",");
  const changing=[
    "batchRoute","rdpRoutes","filePause","stopOpening","sessionCount","totals","fileCount"
  ];
  function rootFolder(){caption($("tree").firstElementChild);}
  function rootTab(){
    const tab=$("tabs").firstElementChild;
    if(!tab||tab.querySelector(".dot"))return;
    attributes(tab);
    caption(tab.querySelector(".truncate"),s=>s==="连接"&&language==="en"?"Connections":uiText(s));
  }
  function connections(){
    // Values in all other cells may coincide with UI labels.
    controls("#rows>tr>td:last-child>button");
  }
  function fileState(){
    if(!app.tabs.get(app.active)?.fileError)caption($("fileMessage"));
  }
  function empty(){controls("#empty>h2,#empty>p");}
  function monitor(){
    controls("#monitor>.bar>button,#monitor>.metricTop>b,#monitor>button:not(.metricTopRow),#monitor>.meter>span,#monitor>.meter>span>b");
  }
  function routeCaption(text){
    // VLESS descriptions in the connection editor contain a node name.
    // Translate only the route kind and forwarding count for other routes.
    const match=/^(直连|SSH 跳板机|TCP 中继|选择连接方式|SOCKS[45]|HTTP)(?: · 转发 (\d+))?$/.exec(text);
    if(!match||language==="zh-CN")return text;
    return uiText(match[1])+(match[2]?(language==="en"?" · Forwards ":" · 轉送 ")+match[2]:"");
  }
  function networkHint(text){
    for(const start of ["其他连接可共用此节点。","保存连接时会把新节点加入工作区。"]){
      if(text.startsWith(start))return uiText(start)+(language==="en"?" ":"")+uiText(text.slice(start.length));
    }
    return uiText(text);
  }

  const formLabels=new Set([
    "新建工作区","切换工作区","工作区主密码","新建分组","编辑分组","导出加密备份","导入加密备份","确认导入",
    "新建连接","编辑连接","移动连接","SSH 登录","跳板机登录","代理认证","选项","导入连接",
    "新增 VLESS 节点","编辑 VLESS 节点","批量设置 VLESS","导入本机私钥","密钥改名",
    "确认上传","多机上传","属性与权限","重命名","新建远端目录","新建远端文件","移动远端项目",
    "编辑快捷命令","添加快捷命令","新建命令分组","重命名命令分组","移动命令","确认群发"
  ]);
  const helpForms=new Set([
    "导入连接","新建工作区","工作区主密码","导出加密备份","导入加密备份","确认导入","回收站","工作现场",
    "SSH 登录","代理认证","主机密钥已更改","确认 SSH 主机指纹","属性与权限","移动远端项目",
    "命令历史","确认命令参数","多机上传","确认上传","关于 ApexShell","远程桌面代理","批量设置 VLESS",
    "托管密钥","密钥改名","新增 VLESS 节点","编辑 VLESS 节点","编辑快捷命令","添加快捷命令"
  ]);
  const toolbarForms=new Set([
    "导入连接","预览连接","托管密钥","批量设置 VLESS","VLESS 节点管理","编辑 VLESS 节点","新增 VLESS 节点",
    "远程桌面代理","关于 ApexShell","多机上传","确认群发","本次会话的传输队列"
  ]);
  function modalControls(){
    const header=$("form").querySelector("header>h2"),fields=$("fields");
    if(!header.firstChild)return;
    const title=original(header.firstChild);
    caption(header,s=>{
      const prefix="编辑远端文本 · ";
      if(!s.startsWith(prefix)||language==="zh-CN")return uiText(s);
      return (language==="en"?"Edit remote text · ":"編輯遠端文字 · ")+s.slice(prefix.length);
    });
    controls("#actions>button");
    if(!$("modal").open)return;
    // Parameter labels, history buttons, connection lists, file names and
    // command previews are user data, even if their text matches a UI caption.
    if(formLabels.has(title)){
      controls(":scope>label,:scope>.pair>label,:scope>.formPage label,:scope>.editorTabs>button,"+
        ":scope>.formPage>.bar>:is(b,button),.mapping>button",fields);
    }
    if(helpForms.has(title))controls(":scope>p.hint",fields);
    if(toolbarForms.has(title))controls(":scope>.bar>button",fields);
    if(title==="新建连接"||title==="编辑连接"){
      for(const hint of fields.querySelectorAll(".formPage>p.hint"))caption(hint,networkHint);
      caption(fields.querySelector(".routeSummary>.truncate"),routeCaption);
      // Enumerated route and sentinel values only. Never select a managed
      // key, a named group or a server by its visible text.
      controls('#routeKind option[value],.mapping select option[value],'+
        '.formPage select option[value=""],.formPage select option[value=external]',fields);
    }
    if(title==="选项"){
      controls(".formPage>p.hint,.backgroundPage .bar button,.backgroundPage .bar b,.bindingList>:is(span,button),.formPage select option[value]",fields);
    }
    if(title==="导入连接"){
      controls("#importSource option[value],#importLocation option[value],:scope>p.importNotice,:scope>button",fields);
    }
    if(title==="预览连接")controls(":scope>.bar>label.check,:scope>.bar>b,:scope>p.importNotice",fields);
    if(title==="新建分组"||title==="编辑分组"||title==="移动连接")controls('select option[value=""]',fields);
    if(title==="批量设置 VLESS")controls('option[value=direct],:scope>.bar>b',fields);
    if(title==="托管密钥")controls(".managedKeys>p,.managedKeyInfo>b",fields);
    if(title==="VLESS 节点管理")controls(".nodes>p",fields);
    if(title==="本次会话的访问历史")controls(".fileVisits>p",fields);
    if(title==="新增 VLESS 节点"||title==="编辑 VLESS 节点")controls('option[value=""],option[value=none]',fields);
    if(title==="工作现场")controls(".layoutTools>button",fields);
    if(title==="多机上传"||title==="确认群发")controls(":scope>.bar>b",fields);
    if(title.startsWith("编辑远端文本 · ")){
      controls(".remoteEditor>.bar>button,.remoteEditor>.bar:last-child>span.fill",fields);
    }
    if(title==="会话总览"||title==="资源监控与进程"){
      controls(".metricTabs>:is(button,label,b),.metrics thead th,.metricSessions td:last-child>button,"+
        ".metricScroll>p,.metricList>.bar>.hint,.metricOverview>b,.metricOverview>.bar>:is(b,select),"+
        '.metricOverview option[value=""],.metricCard>.bar>span,.metricCard>.metricStamp,.metricMount>.meter>span',fields);
      for(const button of fields.querySelectorAll(".metrics thead th>button")){
        caption(button,text=>text.replace(/^(.+?)( [↑↓])?$/,(_,name,arrow)=>uiText(name)+(arrow||"")));
      }
    }
    if(title==="多地点 Ping"){
      controls(".pingPanel>.bar>:is(b,button,span),.pingPanel>p.hint,.pingPanel thead th,"+
        '.pingPanel select>option[value=""],.pingTable tbody td:nth-child(3),.pingTable tbody tr:first-child td:nth-child(2)>b',fields);
    }
    const inputs=":scope>input,:scope>.bar>input,:scope>label>input,:scope>.pair>label>input,.formPage input,"+
      ".remoteEditor :is(input,textarea),.metrics input,.pingPanel>.bar>select";
    for(const node of fields.querySelectorAll(inputs))attributes(node,["placeholder","aria-label"]);
  }

  const observers=[];
  function watch(root,refresh,options={childList:true}){
    const observer=new MutationObserver(refresh);
    observer.observe(root,options);observers.push(observer);
  }
  function syncLanguage(){
    const next=currentLanguage();
    if(next===language)return;
    language=next;
    document.documentElement.lang=next;
    for(const observer of observers)observer.disconnect();
    observers.length=0;
    controls(fixed);
    const updates=[
      [$("tree"),rootFolder],[$("tabs"),rootTab],[$("rows"),connections],[$("empty"),empty],
      [$("fileMessage"),fileState],[$("monitor"),monitor],...changing.map(id=>[$(id),()=>caption($(id))])
    ];
    for(const [,update] of updates)update();
    modalControls();
    if(language==="zh-CN")return;
    // Observe only the places that re-render UI controls, never terminal
    // buffers, file entries, status output, command results or the document.
    for(const [root,update] of updates)watch(root,update);
    watch($("download"),()=>attributes($("download")),{attributes:true,attributeFilter:["title"]});
    watch($("form"),records=>{
      const dynamic="#actions,#actions>button,#form>header>h2,#fields,.editorTabs>button,.formPage>p.hint,"+
        ".mappingList,.routeSummary,.bindingList,.bindingList>button,#fields>p.hint,"+
        "#fields>.bar>:is(button,b),.remoteEditor>.bar:last-child>span.fill,.metrics,.pingPanel>.bar>button,"+
        ".managedKeyInfo,.nodeInfo,.fileVisits,.metrics thead th>button,.metricGrid,.metricSessions tbody";
      if(records.some(record=>record.target.matches(dynamic)))modalControls();
    },{childList:true,subtree:true});
  }
  window.addEventListener("languagechange",()=>{if(prefs().uiLanguage==="system")syncLanguage();});
  return {uiText,syncLanguage,tr:(cn,en,tw)=>language==="en"?en:language==="zh-TW"?tw:cn};
})();
