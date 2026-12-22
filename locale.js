/* Load as a local script and call window.setLocale('zh' | 'en' | 'tw') before render. */
(() => {
  'use strict'

  const languages = new Map([['zh', 'zh-CN'], ['en', 'en'], ['tw', 'zh-TW']])
  const copy = new Map([
    ['运行详情',['Runtime details','執行詳情']],['逻辑处理器',['Logical processors','邏輯處理器']],['混合代理端口',['Mixed port','混合代理連接埠']],['运行权限',['Privileges','執行權限']],['查看诊断',['Diagnostics','查看診斷']],['普通用户',['Standard user','一般使用者']],['管理员',['Administrator','管理員']],['运行中',['Running','執行中']],['未运行',['Stopped','未執行']],['系统',['System','系統']],['内核',['Core','核心']],['应用',['App','應用']],
 ['主线路出口 IP',['Exit IP','主線路出口 IP']],['出口稳定',['Stable','出口穩定']],['切换线路',['Switch route','切換線路']],['常用服务',['Services','常用服務']],['点击检测',['Check IP','按一下檢測']],['下载',['Download','下載']],['上传',['Upload','上傳']],['未接管',['Inactive','未接管']],['重新检测',['Retest','重新檢測']],['添加第一份订阅',['Add a source','新增訂閱']],['待配置',['Setup','待設定']],['当前线路',['Route','目前線路']],['精简导航',['Compact dock','精簡導覽']],
    ['编辑首页',['Edit home','編輯首頁']],['外观与首页',['Appearance','外觀與首頁']],['备份与恢复',['Backup','備份與還原']],['高级策略',['Policy','進階策略']],['更新与提醒',['Alerts','更新與提醒']],['请求与隐私',['Privacy','請求與隱私']],['隐私与请求',['Privacy','隱私與請求']],['工具箱',['Tools','工具箱']],['时间线',['Timeline','時間軸']],['实时流量',['Live traffic','即時流量']],['网络事件',['Network events','網路事件']],['应用进程',['Process','應用程式']],['编辑布局',['Edit layout','編輯版面']],['备份恢复',['Restore','備份還原']],['配置保险库',['Vault','設定保險庫']],['网络工具箱',['Network tools','網路工具箱']],
    // Navigation and common actions.
    ['首页', ['Home', '首頁']],
    ['概览', ['Home', '總覽']],
    ['线路', ['Routes', '線路']],
    ['节点', ['Nodes', '節點']],
    ['订阅', ['Subs', '訂閱']],
    ['订阅管理', ['Manage subs', '訂閱管理']],
    ['规则', ['Rules', '規則']],
    ['自定义规则', ['Custom rules', '自訂規則']],
    ['连接', ['Conns', '連線']],
    ['连接管理', ['Conns', '連線管理']],
    ['连接管理器', ['Connections', '連線管理員']],
    ['统计', ['Stats', '統計']],
    ['质量', ['Quality', '品質']],
    ['事件', ['Events', '事件']],
    ['事件日志', ['Events', '事件記錄']],
    ['工具', ['Tools', '工具']],
    ['诊断', ['Diagnostics', '診斷']],
    ['网络诊断', ['Network diagnostics', '網路診斷']],
    ['保险库', ['Vault', '保險庫']],
    ['设置', ['Settings', '設定']],
    ['搜索  Ctrl K', ['Search  Ctrl K', '搜尋  Ctrl K']],
    ['退出程序', ['Quit app', '結束程式']],
    ['关闭', ['Close', '關閉']],
    ['取消', ['Cancel', '取消']],
    ['保存', ['Save', '儲存']],
    ['保存设置', ['Save settings', '儲存設定']],
    ['知道了', ['OK', '知道了']],
    ['全选', ['Select all', '全選']],
    ['清空', ['Clear', '清除']],
    ['清除筛选', ['Clear filters', '清除篩選']],
    ['编辑', ['Edit', '編輯']],
    ['删除', ['Delete', '刪除']],
    ['正在处理，请稍候…', ['Working…', '處理中，請稍候…']],
    ['内核未运行', ['Core stopped', '核心未執行']],
    ['内核状态', ['Core status', '核心狀態']],
    ['上游项目', ['Upstream project', '上游專案']],
    ['上游版本', ['Upstream version', '上游版本']],
    ['端口', ['Port', '連接埠']],
    ['复制本地代理地址', ['Copy local proxy address', '複製本機代理位址']],
    ['本地代理地址已复制', ['Local proxy address copied', '已複製本機代理位址']],
    ['本地代理端口已变化，请重试', ['Local proxy port changed. Try again.', '本機代理連接埠已變更，請重試']],
    ['查看活动连接', ['View active connections', '查看作用中連線']],

    // Home, route selection, and proxy controls.
    ['添加第一份订阅', ['Add your first subscription', '新增第一份訂閱']],
    ['内核未就绪', ['Core not ready', '核心尚未就緒']],
    ['正在寻找线路', ['Finding a route', '正在尋找線路']],
    ['连接异常', ['Connection problem', '連線異常']],
    ['正在复查', ['Rechecking', '正在複查']],
    ['已连接', ['Connected', '已連線']],
    ['未连接', ['Disconnected', '未連線']],
    ['支持从本机 Clash Verge 导入，也可以添加订阅地址。', ['Import from Clash Verge or add a subscription URL.', '支援從本機 Clash Verge 匯入，也可新增訂閱網址。']],
    ['请检查订阅或查看运行记录', ['Check subscriptions or view logs', '請檢查訂閱或查看執行記錄']],
    ['后台正在检测可用节点', ['Checking nodes in the background', '正在背景檢測可用節點']],
    ['等待可用的备用线路', ['Waiting for a backup route', '等待可用的備援線路']],
    ['开启系统代理后，应用可通过当前线路连接', ['Enable the system proxy to use the current route', '開啟系統代理後，應用程式可透過目前線路連線']],
    ['导入本机 Clash Verge', ['Import Clash Verge', '匯入本機 Clash Verge']],
    ['开启系统代理', ['Enable proxy', '開啟系統代理']],
    ['关闭系统代理', ['Disable proxy', '關閉系統代理']],
    ['更换线路', ['Switch route', '更換線路']],
    ['连接后会怎样？', ['What happens after connecting?', '連線後會怎樣？']],
    ['保持当前线路，连续 3 次检测失败才切换。延迟升高不会换线。', ['The route stays active until 3 checks in a row fail. Higher latency alone does not switch routes.', '保留目前線路，連續 3 次檢測失敗才切換。延遲升高不會換線。']],
    ['默认保留所有地区，可在线路页勾选需要排除的节点。', ['All regions are included by default. Use Routes to exclude nodes.', '預設保留所有地區，可在線路頁勾選要排除的節點。']],
    ['当前线路', ['Current route', '目前線路']],
    ['主线路', ['Primary', '主線路']],
    ['备用 1', ['Backup 1', '備援 1']],
    ['备用 2', ['Backup 2', '備援 2']],
    ['备用 1 · 指定', ['Backup 1 · pinned', '備援 1 · 指定']],
    ['备用 2 · 指定', ['Backup 2 · pinned', '備援 2 · 指定']],
    ['主线路 · 指定', ['Primary · pinned', '主線路 · 指定']],
    ['等待可用线路', ['Waiting for a route', '等待可用線路']],
    ['等待检测结果', ['Waiting for results', '等待檢測結果']],
    ['主线路固定 · 连续 3 次失败才换线', ['Route stays until 3 consecutive failures', '主線路固定 · 連續 3 次失敗才換線']],
    ['清除指定备用', ['Unpin backup', '取消指定備援']],
    ['服务分流', ['Service routing', '服務分流']],
    ['服务选路', ['Service routing', '服務選路']],
    ['调整分流', ['Edit routing', '調整分流']],
    ['默认线路', ['Default route', '預設線路']],
    ['跟随主线路', ['Use primary route', '跟隨主線路']],
    ['自动选择', ['Auto-select', '自動選擇']],
    ['严格锁定指定地区', ['Lock to chosen region', '嚴格鎖定指定地區']],
    ['路由模式', ['Routing mode', '路由模式']],
    ['全局', ['Global', '全域']],
    ['区别说明', ['Compare modes', '差異說明']],
    ['公网流量走主线路 · 服务分流暂停', ['Public traffic uses the primary route · service routing paused', '公網流量走主線路 · 服務分流暫停']],
    ['按规则分流 · 国内默认直连', ['Route by rule · domestic traffic is direct by default', '按規則分流 · 國內預設直連']],
    ['未接管系统流量', ['System traffic not routed', '未接管系統流量']],
    ['TUN 与系统代理已开启', ['TUN and system proxy on', 'TUN 與系統代理已開啟']],
    ['TUN 已开启', ['TUN on', 'TUN 已開啟']],
    ['系统代理已开启', ['System proxy on', '系統代理已開啟']],
    ['TUN 虚拟网卡　已开启', ['TUN on', 'TUN 虛擬網卡　已開啟']],
    ['TUN 虚拟网卡　已关闭', ['TUN off', 'TUN 虛擬網卡　已關閉']],
    ['调整首页',['Customize home','調整首頁']],['保存首页',['Save layout','儲存首頁']],
    ['勾选要显示的组件，拖动或点上移调整顺序。',['Choose widgets and drag or move them up to reorder.','勾選要顯示的元件，拖動或點上移調整順序。']],
    ['线路质量',['Route quality','線路品質']],['切换主线路',['Switch route','切換主線路']],
    ['固定当前主线',['Pin current route','固定目前主線']],['确认固定',['Pin route','確認固定']],
    ['切换并固定主线',['Switch and pin','切換並固定主線']],['固定主线',['Pin route','固定主線']],
    ['TUN 网络服务',['TUN service','TUN 網路服務']],['授权安装并开启',['Install and enable','授權安裝並開啟']],
    ['安装服务',['Install service','安裝服務']],['修复或更新服务',['Repair or update service','修復或更新服務']],
    ['卸载服务',['Remove service','解除安裝服務']],['修复连接',['Repair connection','修復連線']],
    ['确认修复',['Confirm repair','確認修復']],['连接异常',['Connection issues','連線異常']],
    ['开启 TUN 虚拟网卡', ['Enable TUN adapter', '開啟 TUN 虛擬網卡']],
    ['关闭 TUN 虚拟网卡？', ['Disable TUN adapter?', '關閉 TUN 虛擬網卡？']],
    ['切换到全局模式？', ['Switch to Global mode?', '切換到全域模式？']],
    ['切回规则模式？', ['Switch back to Rule mode?', '切回規則模式？']],
    ['切换会重载内核，已有连接可能需要重连。', ['Switching reloads the core. Existing connections may need to reconnect.', '切換會重新載入核心，現有連線可能需要重連。']],
    ['切换会重载内核，已有连接可能需要重连。TUN 会短暂断开，期间网络可能直连。', ['Switching reloads the core. Existing connections may need to reconnect. TUN will briefly disconnect, and traffic may go direct.', '切換會重新載入核心，現有連線可能需要重連。TUN 將短暫中斷，期間流量可能直連。']],
    ['只在本次运行生效，关闭窗口会保留托盘运行。退出程序会停止 TUN。节点本身需要支持 UDP。', ['Applies to this session only. Closing the window keeps the app in the tray. Quitting stops TUN. The node must support UDP.', '僅在本次執行期間生效。關閉視窗後仍會在系統匣執行，結束程式會停止 TUN。節點須支援 UDP。']],
    ['检测全部', ['Test all', '檢測全部']],
    ['排除节点', ['Exclude nodes', '排除節點']],
    ['排除设置', ['Exclusions', '排除設定']],
    ['全部', ['All', '全部']],
    ['收藏', ['Favorites', '收藏']],
    ['已排除', ['Excluded', '已排除']],
    ['卡片', ['Cards', '卡片']],
    ['紧凑列表', ['Compact', '緊湊清單']],
    ['延迟（ms）', ['Latency (ms)', '延遲（ms）']],
    ['按订阅筛选', ['Filter by subscription', '依訂閱篩選']],
    ['只筛选列表，不改变当前连接', ['Filters the list without changing the connection', '只篩選清單，不變更目前連線']],
    ['搜索线路', ['Search routes', '搜尋線路']],
    ['搜索节点、订阅备注或地区', ['Node, sub note or region', '搜尋節點、訂閱備註或地區']],
    ['排序', ['Sort', '排序']],
    ['默认顺序', ['Default order', '預設順序']],
    ['延迟从低到高', ['Lowest latency', '延遲由低到高']],
    ['最近检测', ['Last checked', '最近檢測']],
    ['点击线路右上角的星标即可收藏', ['Star a route to add it to favorites', '點選線路右上角的星號即可收藏']],
    ['没有符合条件的线路', ['No matching routes', '沒有符合條件的線路']],
    ['暂无匹配线路', ['No matching routes', '暫無符合的線路']],
    ['验证并切换到此线路', ['Test and switch', '驗證並切換到此線路']],
    ['设为第一备用', ['Set as first backup', '設為第一備援']],
    ['取消收藏', ['Unfavorite', '取消收藏']],
    ['加入收藏', ['Add to favorites', '加入收藏']],
    ['调整排除条件', ['Edit exclusions', '調整排除條件']],
    ['地区', ['Region', '地區']],
    ['协议与其他', ['Protocols and more', '通訊協定與其他']],
    ['重复节点', ['Duplicate nodes', '重複節點']],
    ['名称关键词', ['Name keywords', '名稱關鍵字']],
    ['单独排除', ['Exclude individual nodes', '個別排除']],
    ['用逗号分隔', ['Comma-separated', '以逗號分隔']],
    ['清空所有选择', ['Clear selections', '清除所有選取項目']],
    ['保存并验证', ['Save and test', '儲存並驗證']],

    // Subscriptions and settings.
    ['添加订阅', ['Add sub', '新增訂閱']],
    ['添加远程订阅', ['Add remote subscription', '新增遠端訂閱']],
    ['添加线路来源', ['Add a route source', '新增線路來源']],
    ['选择文件', ['Choose file', '選擇檔案']],
    ['从 Clash Verge 导入', ['Import Clash Verge', '從 Clash Verge 匯入']],
    ['更新全部远程订阅', ['Update all remote subs', '更新所有遠端訂閱']],
    ['查看线路', ['View routes', '查看線路']],
    ['更新', ['Update', '更新']],
    ['查看与分享', ['Share', '查看與分享']],
    ['编辑备注', ['Edit note', '編輯備註']],
    ['编辑订阅备注', ['Edit subscription note', '編輯訂閱備註']],
    ['显示名称', ['Display name', '顯示名稱']],
    ['留空恢复原名', ['Blank uses original name', '留空以恢復原名']],
    ['保存备注', ['Save note', '儲存備註']],
    ['移除', ['Remove', '移除']],
    ['支持含 proxies 列表的 Clash YAML 订阅。', ['Supports Clash YAML subscriptions with a proxies list.', '支援含 proxies 清單的 Clash YAML 訂閱。']],
    ['HTTPS 订阅地址', ['HTTPS subscription URL', 'HTTPS 訂閱網址']],
    ['导入并验证', ['Import and test', '匯入並驗證']],
    ['订阅 URL', ['Subscription URL', '訂閱網址']],
    ['隐藏', ['Hide', '隱藏']],
    ['显示完整链接', ['Show full link', '顯示完整連結']],
    ['复制链接', ['Copy link', '複製連結']],
    ['分享二维码', ['Share QR code', '分享 QR Code']],
    ['完整订阅链接', ['Full subscription link', '完整訂閱連結']],
    ['订阅二维码', ['Subscription QR code', '訂閱 QR Code']],
    ['订阅链接和二维码可能包含访问令牌。拿到它的人可能使用你的套餐流量，请只分享给可信的人。', ['Subscription links and QR codes may include an access token. Anyone with it may use your data allowance. Share only with people you trust.', '訂閱連結和 QR Code 可能含有存取權杖。取得的人可能使用你的方案流量，請只分享給信任的人。']],
    ['常规', ['General', '一般']],
    ['代理', ['Proxy', '代理']],
    ['测速', ['Testing', '測速']],
    ['稳定性', ['Stability', '穩定性']],
    ['出口监测', ['Exit monitoring', '出口監測']],
    ['高级', ['Advanced', '進階']],
    ['外观与首页', ['Appearance & home', '外觀與首頁']],
    ['高级策略', ['Advanced strategy', '進階策略']],
    ['更新与提醒', ['Updates & alerts', '更新與提醒']],
    ['请求与隐私', ['Requests & privacy', '請求與隱私']],
    ['线路策略', ['Route strategy', '線路策略']],
    ['刷新状态', ['Refresh status', '重新整理狀態']],
    ['切换策略', ['Strategy', '切換策略']],
    ['自定义测速地址', ['Custom test URL', '自訂測速網址']],
    ['内核 DNS', ['Core DNS', '核心 DNS']],
    ['保存策略', ['Save strategy', '儲存策略']],
    ['登录 Windows 后启动', ['Start at Windows sign-in', '登入 Windows 後啟動']],
    ['启动时线路可用则开启系统代理', ['Enable system proxy at startup if a route is available', '啟動時若線路可用，則開啟系統代理']],
    ['普通节点并发数', ['Concurrent node tests', '一般節點並行數']],
    ['普通节点首次探测超时（秒）', ['First node check timeout (s)', '一般節點首次探測逾時（秒）']],
    ['主线路检测周期（秒）', ['Primary check interval (s)', '主線路檢測週期（秒）']],
    ['主线路与备用', ['Primary and backups', '主線路與備援']],
    ['地区偏好与服务分流', ['Regions and service routing', '地區偏好與服務分流']],
    ['地区、协议与节点排除', ['Region, protocol and node exclusions', '地區、通訊協定與節點排除']],
    ['按各订阅周期自动更新', ['Update on each subscription schedule', '依各訂閱週期自動更新']],
    ['在订阅页提醒余量不足或即将到期', ['Show low-quota and expiry alerts on Subs', '在訂閱頁提醒流量不足或即將到期']],
    ['最小化时提醒出口变化及服务检测中断', ['Alert on exit changes or missed service checks while minimized', '最小化時提醒出口變更及 服務檢測中斷']],
    ['服务出口监测', ['Service exit monitoring', '服務出口監測']],
    ['每轮结束后的等待时间', ['Delay between checks', '每輪結束後的等待時間']],
    ['同时通过 Cloudflare 查询同线路参考出口', ['Check the reference exit on the same route via Cloudflare', '同時透過 Cloudflare 查詢同線路參考出口']],
    ['关闭自动检测', ['Disable auto-checks', '關閉自動檢測']],
    ['网站连通性', ['Website connectivity', '網站連線狀態']],
    ['首页网站 · 每组 6 个',['Home sites · 6 per page','首頁網站 · 每組 6 個']],
    ['勾选显示，置顶的网站排在最前。同组内可拖动排序。',['Select sites to show. Pinned sites appear first. Drag to reorder within each group.','勾選顯示，置頂網站排在最前。同組內可拖動排序。']],
    ['置顶',['Pin','置頂']],['已置顶',['Pinned','已置頂']],
    ['网站连通性设置', ['Website check settings', '網站連線設定']],
    ['选择网站', ['Choose sites', '選擇網站']],
    ['仅手动', ['Manual only', '僅手動']],
    ['检测所选网站', ['Test selected sites', '檢測所選網站']],
    ['刷新间隔', ['Refresh interval', '重新整理間隔']],
    ['首页显示的网站', ['Sites shown on Home', '首頁顯示的網站']],
    ['添加域名（用空格分隔，取消勾选即移除自定义项）', ['Add domains (space-separated). Uncheck a custom site to remove it.', '新增網域（以空格分隔，取消勾選即可移除自訂項目）']],
    ['超时秒数', ['Timeout (s)', '逾時秒數']],
    ['网络诊断与出口历史', ['Diagnostics and exit history', '網路診斷與出口歷史']],
    ['系统 DNS 检查', ['System DNS check', '系統 DNS 檢查']],
    ['运行记录', ['Logs', '執行記錄']],
    ['本次启动的最近 160 条事件', ['Last 160 events from this session', '本次啟動最近的 160 筆事件']],
    ['导出加密配置备份', ['Export encrypted config', '匯出加密設定備份']],
    ['有未保存的更改', ['Unsaved changes', '有未儲存的變更']],
    ['保存勾选项和测速参数 · 其他操作单独生效', ['Save checkbox and test settings · other actions apply separately', '儲存勾選項目與測速參數 · 其他操作另行生效']],
    ['关闭窗口将最小化到托盘', ['Closing the window minimizes to the tray', '關閉視窗將最小化至系統匣']],
    ['退出 HiProx', ['Quit HiProx', '結束 HiProx']],
    ['退出并恢复代理', ['Quit and restore proxy', '結束並還原代理']],
    ['退出会停止后台检测和内核，恢复此前由本程序接管的系统代理。关闭窗口可继续在托盘运行。', ['Quitting stops background checks and the core, and restores the previous system proxy settings. Close the window to keep running in the tray.', '結束程式會停止背景檢測與核心，並還原先前的系統代理設定。關閉視窗可繼續在系統匣執行。']],
    ['规则尚未保存', ['Unsaved rules', '規則尚未儲存']],
    ['设置尚未保存', ['Unsaved settings', '設定尚未儲存']],
    ['当前修改仅保存在草稿中。', ['Your changes are still in the draft.', '目前變更僅保留在草稿中。']],
    ['离开前可以返回保存，或放弃刚才的修改。', ['Go back and save, or discard your changes.', '可返回儲存，或放棄剛才的變更。']],
    ['返回设置', ['Back to settings', '返回設定']],
    ['放弃修改并离开', ['Discard and leave', '放棄變更並離開']],
    ['移除订阅', ['Remove subscription', '移除訂閱']],
    ['确认移除', ['Remove', '確認移除']],
    ['降低快照保留额度', ['Reduce snapshot retention', '降低快照保留額度']],
    ['降低保留额度会立即删除最旧的快照，继续保存？', ['Reducing retention immediately deletes the oldest snapshots. Save this change?', '降低保留額度會立即刪除最舊的快照，繼續儲存？']],
    ['继续保存', ['Save changes', '繼續儲存']],

    // Software update entry and confirmation.
    ['软件更新', ['Software update', '軟體更新']],
    ['更新说明', ['Release notes', '更新說明']],
    ['下载更新', ['Download update', '下載更新']],
    ['启动及每小时检查 ✓', ['At startup and hourly ✓', '啟動及每小時檢查 ✓']],
    ['启动时自动检查 ✓', ['Check at startup ✓', '啟動時自動檢查 ✓']],
    ['开启自动检查', ['Enable automatic checks', '開啟自動檢查']],
    ['手动下载', ['Download manually', '手動下載']],
    ['检查更新', ['Check for updates', '檢查更新']],
    ['检查中…', ['Checking…', '檢查中…']],
    ['重试更新', ['Retry update', '重試更新']],
    ['安装并重启', ['Install and restart', '安裝並重新啟動']],
    ['打开 GitHub 发布页', ['Open GitHub release page', '開啟 GitHub 發布頁']],
    ['打开最新正式发布页，自行下载 HiProx-Setup.exe，退出 HiProx 后运行安装包，可升级或修复同版本。', ['Open the latest stable release page and download HiProx-Setup.exe. Quit HiProx, then run the installer to upgrade or repair the same version.', '開啟最新正式發布頁，自行下載 HiProx-Setup.exe，結束 HiProx 後執行安裝程式，即可升級或修復相同版本。']],
    ['从 GitHub Releases 检查新版，发现更新后可打开发布页。', ['Check GitHub Releases for updates. If one is found, you can open its release page.', '從 GitHub Releases 檢查新版，發現更新後可開啟發布頁。']],
    ['从 GitHub Releases 检查并下载新版，确认后重启安装。', ['Check GitHub Releases and download updates. Confirm to install and restart.', '從 GitHub Releases 檢查並下載新版，確認後重新啟動以安裝。']],
    ['正在检查更新…', ['Checking for updates…', '正在檢查更新…']],
    ['暂无更新', ['No update available', '目前沒有更新']],
    ['暂无新版本', ['No update available', '目前沒有新版本']],
    ['更新失败，请重试。', ['Update failed. Try again.', '更新失敗，請重試。']],
    ['暂时无法获取更新，请检查网络及 GitHub 发布状态。', ['Could not get updates. Check your connection and the GitHub release status.', '暫時無法取得更新，請檢查網路及 GitHub 發布狀態。']],
    ['仅安装版支持在线更新。', ['Online updates require an installed copy.', '僅安裝版支援線上更新。']],
    ['更新包标识或校验值无效。', ['The update package ID or checksum is invalid.', '更新套件識別碼或驗證值無效。']],
    ['导入旧版配置', ['Import legacy settings', '匯入舊版設定']],
    ['卸载 HiProx', ['Uninstall HiProx', '解除安裝 HiProx']],
    ['确认软件更新', ['Confirm software update', '確認軟體更新']],
    ['当前版本：', ['Current version: ', '目前版本：']],
    ['→ 新版本：', ['→ New version: ', '→ 新版本：']],
    ['更新来源：', ['Update source: ', '更新來源：']],
    ['查看 SHA-256 哈希', ['View SHA-256 hash', '查看 SHA-256 雜湊']],
    ['已校验更新包，请确认来自可信来源。', ['The update package was verified. Confirm that it comes from a trusted source.', '已驗證更新套件，請確認來自可信任的來源。']],
    ['更新将自动重启 HiProx，网络可能短暂断开，现有配置会保留。', ['HiProx will restart automatically. The network may disconnect briefly, and your settings will be kept.', 'HiProx 將自動重新啟動，網路可能暫時中斷，現有設定會保留。']],
    ['确认更新', ['Confirm update', '確認更新']],

    // Rules and diagnostics.
    ['添加规则', ['Add rule', '新增規則']],
    ['编辑规则', ['Edit rule', '編輯規則']],
    ['保存规则', ['Save rules', '儲存規則']],
    ['保存并应用', ['Save and apply', '儲存並套用']],
    ['保存自定义规则', ['Save custom rules', '儲存自訂規則']],
    ['确认保存', ['Confirm save', '確認儲存']],
    ['继续编辑', ['Keep editing', '繼續編輯']],
    ['未应用 · 有未保存修改', ['Unapplied · unsaved changes', '未套用 · 有未儲存的變更']],
    ['已保存', ['Saved', '已儲存']],
    ['全局暂停', ['Paused in Global mode', '全域模式暫停']],
    ['检查匹配', ['Check match', '檢查比對']],
    ['检查域名或 IP', ['Check domain or IP', '檢查網域或 IP']],
    ['输入域名或 IP，例如 api.example.com', ['Domain or IP, e.g. api.example.com', '輸入網域或 IP，例如 api.example.com']],
    ['检查', ['Check', '檢查']],
    ['当前 · 已保存', ['Current · saved', '目前 · 已儲存']],
    ['草稿', ['Draft', '草稿']],
    ['匹配顺序', ['Match order', '比對順序']],
    ['撤销上一步', ['Undo', '復原上一步']],
    ['放弃全部修改', ['Discard changes', '放棄所有變更']],
    ['添加常用规则模板', ['Add a rule template', '新增常用規則範本']],
    ['启用', ['Enable', '啟用']],
    ['停用', ['Disable', '停用']],
    ['上移', ['Move up', '上移']],
    ['下移', ['Move down', '下移']],
    ['拖动排序，也可使用上移和下移', ['Drag to reorder, or use Move up and Move down', '拖曳排序，或使用上移及下移']],
    ['添加第一条规则', ['Add first rule', '新增第一條規則']],
    ['草稿没有自定义规则。', ['No custom rules in the draft.', '草稿沒有自訂規則。']],
    ['匹配方式', ['Match type', '比對方式']],
    ['目标', ['Target', '目標']],
    ['命中后', ['On match', '符合時']],
    ['分流动作', ['Routing action', '分流動作']],
    ['启用这条规则', ['Enable this rule', '啟用這條規則']],
    ['应用进程', ['App process', '應用程式處理程序']],
    ['域名后缀', ['Domain suffix', '網域後綴']],
    ['完整域名', ['Exact domain', '完整網域']],
    ['该域名及其子域名', ['Domain and subdomains', '該網域及其子網域']],
    ['IPv4 网段', ['IPv4 range', 'IPv4 網段']],
    ['IPv6 网段', ['IPv6 range', 'IPv6 網段']],
    ['直连', ['Direct', '直連']],
    ['拦截', ['Block', '封鎖']],
    ['完成', ['Done', '完成']],
    ['添加到草稿', ['Add to draft', '新增至草稿']],
    ['开启出口监测', ['Enable exit monitoring', '開啟出口監測']],
    ['正在诊断', ['Checking…', '診斷中']],
    ['检测出口和服务', ['Test exits and services', '檢測出口與服務']],
    ['Claude 网页', ['Claude Web', 'Claude 網頁']],
    ['服务诊断', ['Service diagnostics', '服務診斷']],
    ['网络环境', ['Network environment', '網路環境']],
    ['出口历史', ['Exit history', '出口歷史']],
    ['清空历史', ['Clear history', '清除歷史']],
    ['清空出口历史', ['Clear exit history', '清除出口歷史']],
    ['清除所有检测域名的本地记录和今日计数。自动检测设置将保留。', ['Clear local history and today’s counts for all monitored domains. Automatic check settings are kept.', '清除所有監測網域的本機記錄和今日計數，保留自動檢測設定。']],
    ['查看全部', ['View all', '查看全部']],
    ['收起', ['Show less', '收合']],
    ['WebRTC UDP 泄露检测', ['WebRTC UDP leak test', 'WebRTC UDP 洩漏檢測']],
    ['常规检测', ['Standard test', '一般檢測']],
    ['三方对照', ['Three-way test', '三方對照']],
    ['如何判断直连 IP 暴露？', ['How is direct IP exposure checked?', '如何判斷直連 IP 暴露？']],
    ['解析 claude.ai', ['Resolve claude.ai', '解析 claude.ai']],

    // Connections, quality, and configuration vault.
    ['等待内核连接快照', ['Waiting for a core connection snapshot', '等待核心連線快照']],
    ['无法读取内核连接快照', ['Could not read the core connection snapshot', '無法讀取核心連線快照']],
    ['无法读取内核连接快照，显示上次快照', ['Could not read the core connection snapshot. Showing the last snapshot.', '無法讀取核心連線快照，顯示上次快照']],
    ['内核运行后会显示实时连接', ['Live connections appear when the core is running', '核心執行後會顯示即時連線']],
    ['暂无内核连接快照', ['No core connection snapshot yet', '尚無核心連線快照']],
    ['只显示当前内核跟踪的连接。暂停刷新不会中断流量。', ['Shows connections tracked by the core. Pausing refresh does not interrupt traffic.', '只顯示目前核心追蹤的連線。暫停重新整理不會中斷流量。']],
    ['继续刷新', ['Resume', '繼續重新整理']],
    ['暂停刷新', ['Pause', '暫停重新整理']],
    ['连接明细', ['Details', '連線明細']],
    ['按应用汇总', ['By app', '依應用程式彙總']],
    ['最近连接 / 应用总量', ['Recent / app total', '最近連線 / 應用程式總流量']],
    ['速率从高到低', ['Highest rate', '速率由高到低']],
    ['总量从高到低', ['Highest total', '總量由高到低']],
    ['连接视图', ['Connection view', '連線檢視']],
    ['活动连接表', ['Active connections table', '作用中連線表']],
    ['进程', ['Process', '處理程序']],
    ['名称或路径', ['Name or path', '名稱或路徑']],
    ['域名 / IP', ['Domain / IP', '網域 / IP']],
    ['目标域名或 IP', ['Destination domain or IP', '目標網域或 IP']],
    ['节点或策略组', ['Node or policy group', '節點或策略群組']],
    ['协议', ['Protocol', '通訊協定']],
    ['TCP、UDP 或入口类型', ['TCP, UDP or inbound type', 'TCP、UDP 或入口類型']],
    ['上一页', ['Previous', '上一頁']],
    ['下一页', ['Next', '下一頁']],
    ['应用', ['App', '應用程式']],
    ['线路 / 协议', ['Route / Protocol', '線路 / 通訊協定']],
    ['连接数', ['Connections', '連線數']],
    ['命中规则', ['Matched rule', '符合的規則']],
    ['当前速率 / 累计流量', ['Rate / Total', '目前速率 / 累計流量']],
    ['相对总量', ['Traffic share', '流量占比']],
    ['时长', ['Duration', '持續時間']],
    ['操作', ['Actions', '操作']],
    ['查看连接', ['View connections', '查看連線']],
    ['建规则', ['Add rule', '建立規則']],
    ['关闭单条连接', ['Close connection', '關閉單條連線']],
    ['确认关闭', ['Confirm close', '確認關閉']],
    ['确认开启', ['Confirm enable', '確認開啟']],
    ['确认切换', ['Confirm switch', '確認切換']],
    ['确认清空', ['Confirm clear', '確認清除']],
    ['同意并检测一次', ['Agree and test once', '同意並檢測一次']],
    ['从连接创建域名规则', ['Create a domain rule from connection', '從連線建立網域規則']],
    ['创建规则', ['Create rule', '建立規則']],
    ['匹配连接', ['Matching connections', '符合條件的連線']],
    ['匹配连接速率', ['Matching traffic rate', '符合條件的連線速率']],
    ['匹配连接累计', ['Matching traffic total', '符合條件的連線累計流量']],
    ['内核运行累计', ['Core traffic total', '核心累計流量']],
    ['长期延迟质量', ['Latency over time', '長期延遲品質']],
    ['统计窗口', ['Time range', '統計區間']],
    ['统计线路', ['Route', '統計線路']],
    ['全部线路', ['All routes', '所有線路']],
    ['延迟趋势', ['Latency trend', '延遲趨勢']],
    ['质量热力图', ['Quality heatmap', '品質熱圖']],
    ['热力图指标', ['Heatmap metric', '熱圖指標']],
    ['平均延迟', ['Avg. latency', '平均延遲']],
    ['最低 – 最高延迟', ['Latency range', '最低至最高延遲']],
    ['探测样本', ['Samples', '探測樣本']],
    ['成功率', ['Success rate', '成功率']],
    ['配置保险库', ['Config vault', '設定保險庫']],
    ['创建手动快照', ['Create snapshot', '建立手動快照']],
    ['取消进行中的操作', ['Cancel current operation', '取消進行中的操作']],
    ['密码加密备份', ['Password-encrypted backup', '密碼加密備份']],
    ['手动 WebDAV 同步', ['Manual WebDAV sync', '手動 WebDAV 同步']],
    ['本机快照', ['Local snapshots', '本機快照']],
    ['保险库设置', ['Vault settings', '保險庫設定']],
    ['导出加密备份', ['Export encrypted backup', '匯出加密備份']],
    ['选择备份并预览', ['Choose and preview backup', '選擇並預覽備份']],
    ['配置变更前创建自动快照', ['Take snapshots before config changes', '變更設定前建立自動快照']],
    ['最多保留快照数', ['Snapshots to keep', '快照保留上限']],
    ['启用手动 WebDAV 同步', ['Enable manual WebDAV sync', '啟用手動 WebDAV 同步']],
    ['保存保险库设置', ['Save vault settings', '儲存保險庫設定']],
    ['加密并上传', ['Encrypt and upload', '加密並上傳']],
    ['下载并预览', ['Download and preview', '下載並預覽']],
    ['预览回滚', ['Preview rollback', '預覽回復']],
    ['配置差异预览', ['Preview config changes', '預覽設定差異']],
    ['确认恢复', ['Confirm restore', '確認還原']],
    ['确认回滚', ['Confirm rollback', '確認回復']],
    ['放弃预览', ['Discard preview', '放棄預覽']],
    ['项目', ['Item', '項目']],
    ['当前', ['Current', '目前']],
    ['待恢复', ['To restore', '待還原']],
    ['导出密码加密备份', ['Export password-encrypted backup', '匯出密碼加密備份']],
    ['选择要恢复的备份', ['Select a backup to restore', '選擇要還原的備份']],
    ['上传加密备份', ['Upload encrypted backup', '上傳加密備份']],
    ['下载加密备份', ['Download encrypted backup', '下載加密備份']],
    ['HTTPS 文件地址', ['HTTPS file URL', 'HTTPS 檔案網址']],
    ['WebDAV 用户名（可选）', ['WebDAV username (optional)', 'WebDAV 使用者名稱（選填）']],
    ['WebDAV 密码（可选）', ['WebDAV password (optional)', 'WebDAV 密碼（選填）']],
    ['旧版备份（仅限原 Windows 账户）', ['Legacy backup (original Windows account only)', '舊版備份（僅限原 Windows 帳戶）']],
    ['备份加密密码', ['Backup password', '備份加密密碼']],
    ['备份加密密码（至少 12 个字符）', ['Backup password (12+ characters)', '備份加密密碼（至少 12 個字元）']],
    ['再次输入备份密码', ['Repeat backup password', '再輸入一次備份密碼']],
    ['同意写入此地址，并替换已有的远端备份。', ['Allow writing to this URL and replacing an existing remote backup.', '同意寫入此網址並取代既有的遠端備份。']],
    ['确认上传', ['Confirm upload', '確認上傳']],
    ['下载并校验', ['Download and verify', '下載並驗證']],
    ['选择保存位置', ['Choose save location', '選擇儲存位置']],
    ['选择备份文件', ['Choose backup file', '選擇備份檔案']],
    ['开始使用 HiProx', ['Get started with HiProx', '開始使用 HiProx']],
    ['添加来源', ['Add a source', '新增來源']],
    ['支持订阅链接、本地 YAML 和单个节点。', ['Use a subscription link, local YAML, or an individual node.', '支援訂閱連結、本機 YAML 和單一節點。']],
    ['等待线路验证', ['Wait for line validation', '等待線路驗證']],
    ['导入后会自动探测候选线路，可在线路页查看结果。', ['After import, candidates are tested automatically. See results on the Lines page.', '匯入後會自動探測候選線路，可在線路頁查看結果。']],
    ['开启流量接管', ['Enable traffic capture', '啟用流量接管']],
    ['线路就绪后，在首页手动开启系统代理，或按需开启 TUN。', ['When a line is ready, turn on the system proxy from Home or enable TUN as needed.', '線路就緒後，在首頁手動啟用系統代理，或按需啟用 TUN。']],
    ['上次检测', ['Last checked', '上次檢測']],
    ['尚未检测', ['Not tested yet', '尚未檢測']],
    ['正在验证或切换', ['Verifying or switching lines', '正在驗證或切換線路']],
    ['主线已固定 · 故障时需手动换线', ['Main line pinned · Switch manually on failure', '主線已固定 · 故障時需手動換線']],
    ['固定使用 · 故障时需手动换线', ['Fixed line · Switch manually on failure', '固定使用 · 故障時需手動換線']],
    ['智能优选 · 持续改善后换线 · 保护期内仅故障切换', ['Adaptive selection · Switch on sustained improvement · Failover only during protection', '智慧優選 · 持續改善後換線 · 保護期內僅故障切換']],
    ['主线路正在探测', ['Testing the main line', '正在探測主線路']],
    ['等待主线探测', ['Waiting for main line probe', '等待主線探測']],
    ['暂无主线失败计数', ['No main line failure count yet', '暫無主線失敗次數']],
    ['清空出口历史', ['Clear exit history', '清除出口歷史']],
    ['确认清空', ['Confirm clear', '確認清除']],
    ['将永久删除各节点的出口历史、检测域名的出口记录和今日变化计数，并重置主线路出口观测。自动检测设置将保留。', ['Permanently deletes node and domain exit history and today’s change counts, and resets main line exit monitoring. Automatic checks remain configured.', '將永久刪除各節點的出口歷史、檢測網域的出口記錄和今日變更次數，並重設主線路出口觀測。自動檢測設定將保留。']],
    ['清空将移除草稿中的所有排除条件和关键词。保存后，原先排除的线路可能重新参与选线。', ['This clears all exclusions and keywords in the draft. Saving may make previously excluded lines eligible again.', '清除將移除草稿中的所有排除條件與關鍵字。儲存後，原先排除的線路可能重新參與選線。']],
    ['修改分流会重新验证线路，已有连接可能需要重连。', ['Changing routing revalidates lines. Existing connections may need to reconnect.', '修改分流會重新驗證線路，現有連線可能需要重連。']],
    ['新配置通过验证后生效，已有连接可能需要重连。', ['Changes take effect after validation. Existing connections may need to reconnect.', '新設定通過驗證後生效，現有連線可能需要重連。']],
    ['代理检测与隐私', ['Proxy checks and privacy', '代理檢測與隱私']],
    ['出口查询与隐私', ['Exit lookups and privacy', '出口查詢與隱私']],
    ['隐私与网络请求', ['Privacy and network requests', '隱私與網路請求']],
    ['自动请求', ['Automatic requests', '自動請求']],
    ['手动请求', ['Manual requests', '手動請求']],
    ['网站检测', ['Website checks', '網站檢測']],
    ['出口检测', ['Exit checks', '出口檢測']],
    ['内核通过节点访问默认或自定义测速地址。订阅更新访问各自的完整地址。可调整检测周期或关闭订阅更新。', ['The core uses proxy nodes to reach default or custom probe URLs. Subscription updates use each full URL. You can change probe intervals or disable subscription updates.', '內核透過節點存取預設或自訂測速網址。訂閱更新會存取各自的完整網址。可調整檢測週期或關閉訂閱更新。']],
    ['没有匹配的网站。', ['No matching websites.', '沒有相符的網站。']],
    ['没有匹配的页面或线路。', ['No matching pages or lines.', '沒有相符的頁面或線路。']],
    ['尚未添加线路来源。', ['No line sources yet.', '尚未新增線路來源。']],
    ['正在处理线路来源…', ['Processing line sources…', '正在處理線路來源…']],
    ['本次启动尚无记录', ['No events in this session.', '本次啟動尚無記錄']],
    ['暂无匹配事件', ['No matching events.', '暫無相符事件']],
    ['读取快照列表超时。', ['Loading the snapshot list timed out.', '讀取快照清單逾時。']],
    ['正在读取快照…', ['Loading snapshots…', '正在讀取快照…']],
    ['正在读取质量统计…', ['Loading quality statistics…', '正在讀取品質統計…']],
    ['正在读取本地记录…', ['Loading local records…', '正在讀取本機記錄…']],
    ['读取质量统计超时。', ['Loading quality statistics timed out.', '讀取品質統計逾時。']],
    ['读取本机快照预览超时。', ['Loading the local snapshot preview timed out.', '讀取本機快照預覽逾時。']],
    ['读取线路稳定性本地记录超时。', ['Loading local line stability records timed out.', '讀取線路穩定性本機記錄逾時。']],
    ['重试读取', ['Retry loading', '重試讀取']],
    ['返回节点详情', ['Back to node details', '返回節點詳細資料']],
    ['恢复会覆盖当前订阅及缓存、规则、收藏和应用偏好；应用前会创建恢复前快照。', ['Restoring replaces current subscriptions and caches, rules, favorites, and preferences. A snapshot is created before applying the changes.', '還原會覆蓋目前的訂閱及快取、規則、收藏與應用程式偏好；套用前會建立快照。']],
    ['此备份没有线路来源。恢复将停止内核并解除 HiProx 的流量接管。', ['This backup has no line sources. Restoring stops the core and ends HiProx traffic capture.', '此備份沒有線路來源。還原將停止內核並解除 HiProx 的流量接管。']],
    ['验证通过后才会替换当前配置。切换时现有连接可能中断，出口 IP 也可能改变。', ['The current configuration is replaced only after validation. Switching may interrupt connections and change the exit IP.', '驗證通過後才會取代目前設定。切換時現有連線可能中斷，出口 IP 也可能改變。']],
    ['应用后，原先匹配此规则集的流量将按剩余规则处理。', ['After applying, traffic that matched this set follows the remaining rules.', '套用後，原先符合此規則集的流量將依剩餘規則處理。']],
    ['将覆盖已有来源的节点配置。原有线路可能被移除，当前连接可能中断。', ['Existing node configurations will be overwritten. Lines may be removed and current connections may be interrupted.', '將覆蓋既有來源的節點設定。原有線路可能被移除，目前連線可能中斷。']],
    ['确认覆盖', ['Confirm overwrite', '確認覆蓋']],
    ['返回修改', ['Back to editing', '返回修改']]
  ])

  // Match only direct text in audited UI slots. In particular, a dialog's title
  // can be a node name: opt in by its static controls, never by title text alone.
  const staticDialogs = `#modal aside:has(> :is(
    #url, #remark, #secret, #words, #region, #period, #sitePeriod, #ruleType, #strategy-form, .log,
    button[data-monitor="confirm"], button[onclick="send('quit')"], button[onclick^="saveRules("],
    button[onclick^="hide();send('global',"], button[onclick^="hide();send('tun',"], button[onclick="hide();send('clearHistory')"],
    button[onclick^="ruleDirty=false;go("], button[onclick^="dirty=false;go("]
  ))`
  const textSlots = [
    '#busy', '#foot :is(#foot-status,.foot-port > span,.foot-count > span,.foot-rates span)', '#toast .toast-card > span:last-child',
    '#hdr nav > button[onclick^="go("] > span', '.clayScope :is(.state,.change,h2,.badge,.ok,.seg button,.retest,.rates small,.route small,.addr,.runtimeLine b)', '#hdr button:is([onclick="palette()"],[onclick="logs()"])',
    '#app .bigtitle', '#app > .hero:not(.compact) > :is(h1,p)', '#app > .hero > .row > button',
    '#app > .hero.compact > h2', '#app > .stack > :is(h2,p)', '#app > .stack > .between > h2', '#app .track > .role',
    '#app .service h2', '#app .serviceitem b', '#app .modes :is(b,small,button)',
    '#app .linehead .row > button', '#app .routecard > small', '#app .routeband > .between > small',
    '#app .viewstrip :is(.legend,button)', '#app .regions > button:nth-child(-n+3) > span', '#app #list > .blank',
    '#app :is(.subtop,.subtools,.subjump,.subactions) button', '#app .prefnav > button', '#app .prefpane > h2',
    '#app .prefpane > label:has(> input[id])', '#app .prefpane > .between > :is(label,b)',
     '#app .prefpane > button.choice > span', '#app #prefNote', '#app .prefgrid + .between > small',
     '#app .app-update-entry :is(h2,button,#appUpdateHelp,[role="status"])',
    '#app .rulespage :is(.rulebadge,h2,.rulecompare b,.ruletemplates > small,.rulelist > .blank)',
    '#app .rulebatch > label', '#app .ruleactions > label', '#app .rulevalue > small',
    '#app .customrow > :is(.actMAIN,.actDIRECT,.actREJECT)', '#app :is(.rulehead,.rulehost,.rulelisthead,.rulebatch,.ruleactions,.rulelist > .blank) button',
    '#app .ipgrid h2', '#app .healthlog h2', '#app .udpbox h2', '#app .sitehead h2', '#app .sitehead button',
    '#app .healthlog > button', '#app .monitor-toolbar > label', '#app .monitor-filters > label',
    '#app #stats .monitor-panel h2', '#app .monitor-metric > small:first-child', '#app #monitor-head th',
     '#connections :is(#monitor-status,.monitor-note,.monitor-empty), #monitor-quality > p[role=status]',
    '#app :is(#connections,#stats) button[data-monitor]:not(#monitor-app-filter)',
    '#vault .vault-heading h1', '#vault .vault-section h2', '#vault thead th',
     '#vault button[data-vault-action]', '#vault :is(#vaultOptions,.vault-fields) label', '#vault :is(#vaultCancel,#vaultStatus,#vaultReadRetry,button[onclick="vaultCloseEditor()"])',
     `${staticDialogs} > .between:first-child > h2`, `${staticDialogs} > label[for]`,
      '#modal aside[data-dialog="confirmation"] :is(.dialog-heading > h2,.dialog-actions > button,.dialog-body > p)',
      '#app .homeSetup :is(h1,li > b,p), #app #list .blank p, #timeline > p.note, #app .site-last-check > span, #vault :is(.vault-impact,#vaultSnapshots > p)',
      '#modal :is(.site-last-check > span,.dialog-footer :is(button,small),.dialog-body > details > summary,#noSiteMatches,#commands > p,.import-overwrite,#inPreviewBack,#inCommit,#strategy-policy,#strategy-probe,#strategy-failureCount)',
       '#lineReportBody > :is(p[role=status],button), #modal aside[data-dialog=site] summary, #modal aside[data-dialog=privacy] :is(h2,details > p)',
      '#modal aside:is([data-dialog=filters],[data-dialog=routing],[data-dialog=siteSettings],[data-dialog=strategy],[data-dialog=confirmRules],[data-dialog=monitorClose],[data-dialog=monitorRule]) .dialog-heading h2',
      '#modal aside:is([data-dialog=filters],[data-dialog=routing],[data-dialog=siteSettings]) .dialog-body > :is(h3,label), #modal [data-dialog=siteSettings] .dialog-body > .between :is(h3,button)',
      '#modal aside[data-dialog="runtime"] :is(h2,dt,.runtime-copy,.dialog-actions > button)',
      '#modal aside:is([data-dialog="appUpdate"],[data-dialog="releaseNotes"]) :is(h2,h3,p,summary,.dialog-actions > button)',
    `${staticDialogs} > label:has(> :is(#strict,#reference,#ruleEnabled,#newSites,#webTime))`,
    `${staticDialogs} > .between > :is(label,h3)`, `${staticDialogs} > .between > .row > button`,
    '#modal :is(.warnshare,.shareactions > button,#maskAction,.asideFooter > button,#names > p,[data-monitor="confirm"],#strategy-refresh,#strategy-save,[for="strategy-Mode"],[for="strategy-TestUrl"],[for="strategy-Dns"])',
    '#modal aside:has(> #words) > h3',
    `#modal aside:has(> :is(
      #url, .log, button[onclick="send('quit')"], button[onclick^="hide();send('global',"],
      button[onclick^="hide();send('tun',"], button[onclick="hide();send('clearHistory')"],
      button[onclick^="ruleDirty=false;go("], button[onclick^="dirty=false;go("]
    )) > p`,
    '#modal aside > button:is([onclick="hide()"],[onclick="setRouting()"],[onclick="saveSites()"],[onclick="send(\'quit\')"],[onclick^="saveRemark("],[onclick^="let url="],[onclick^="hide();send("],[onclick^="filters("],[onclick^="requestRules(\'edit\'"],[onclick^="saveRules("],[onclick^="addRuleTemplate("],[onclick^="ruleDirty=false;go("],[onclick^="dirty=false;go("],[onclick^="send(\'monitor\'"],[onclick="hide();runIce(true)"])',
    `#app button:is([onclick="customize()"],[onclick="strategyDialog()"],[onclick="schedules()"],[onclick="privacyInfo()"],
      [onclick="saveSettings()"],[onclick="exitPanel()"],[onclick="routing()"],[onclick="clearSearch()"],[onclick="addSource()"],
      [onclick="clearHistory()"],[onclick="runIce()"],[onclick="detailedIce()"],[onclick="udpHelp()"],[onclick="configureHealth()"],
      [onclick="send('auto')"],[onclick="send('diagnose')"],[onclick="send('dns')"])`
  ].join(',')

  const attributeSlots = {
    'aria-label': [
      '#hdr button[onclick="exitPanel()"]', '#app :is(#q,#sourcePick,.findrow > select:not([id]),#ruleHost)',
      '#app .monitor-toolbar > [role="group"]', '#app .monitor-scroll', '#app .monitor-panel .seg[role="group"]',
      '#modal aside > .between:first-child > button', staticDialogs, '#secret > textarea', '.runtimeLine'
    ].join(','),
    title: '#hdr button[onclick="exitPanel()"], #app :is(#sourcePick,.rulehandle), #foot button',
    placeholder: '#app :is(#q,#ruleHost,input[data-monitor-filter]), #modal :is(#remark,#words,#find)',
    alt: '#secret > img'
  }
  // The sort menu uses option text as its value. The label attribute leaves that
  // value (and the selection) intact. Source/node/region option data is excluded.
  const optionSlots = [
    '#app .findrow > select:not([id]) > option', '#sourcePick > option[value="-1"]',
    '#app :is(#monitor-sort,#monitor-days) > option', '#monitor-stat-line > option[value=""]',
    '#modal :is(#region,#google,#ai) > option[value=""]',
    '#modal :is(#ruleType,#ruleAction,#ruleTemplateAction,#monitor-rule-type,#monitor-rule-action,#period,#sitePeriod) > option[value]'
  ].join(',')
  const candidates = [textSlots, optionSlots, ...Object.values(attributeSlots)].join(',')

  // Numeric templates are confined to known UI text slots, with captures
  // carried over literally.
  const countedCopy = [
    ['#strategy-policy', /^稳定优先 · 连续 (\d+) 次失败才验证备用 · 不自动切回$/, n => [`Stability first · Verify backups after ${n} consecutive failures · No automatic failback`, `穩定優先 · 連續 ${n} 次失敗才驗證備用 · 不自動切回`]],
    ['#strategy-failureCount', /^多目标连续失败 (\d+) \/ (\d+) 次$/, (n, limit) => [`Consecutive multi-target failures: ${n} / ${limit}`, `多目標連續失敗 ${n} / ${limit} 次`]],
    ['#strategy-failureCount', /^连续失败 (\d+) 次 · 手动换线$/, n => [`${n} consecutive failures · Manual switching`, `連續失敗 ${n} 次 · 手動換線`]],
    ['#app .linehead button[onclick="scanScope()"]', /^检测当前 (\d+) 条$/, n => [`Test ${n}`, `檢測目前 ${n} 條`]],
    ['#sourcePick > option[value="-1"]', /^全部订阅（(\d+)）$/, n => [`All subs (${n})`, `所有訂閱（${n}）`]],
    ['#app #ruleSelectionCount', /^已选 (\d+) 条$/, n => [`${n} selected`, `已選 ${n} 條`]],
    ['#app .rulelisthead h2 > small', /^(\d+) 条启用$/, n => [`${n} enabled`, `${n} 條已啟用`]],
    ['#app button[onclick="configureHealth()"]', /^出口监测 · (\d+) 秒$/, n => [`Exit monitoring · ${n}s`, `出口監測 · ${n} 秒`]],
    ['#monitor-days > option', /^(\d+) (小时|天)$/, (n, unit) => unit === '小时' ? [`${n} h`, `${n} 小時`] : [`${n} days`, `${n} 天`]],
    ['#app .app-update-entry > div:first-child > p', /^当前版本：HiProx ([\d.]+) · 安装版$/, v => [`Current version: HiProx ${v} · Installed`, `目前版本：HiProx ${v} · 安裝版`]],
    ['#app .app-update-entry [role="status"]', /^正在下载 (\d+)%$/, n => [`Downloading ${n}%`, `正在下載 ${n}%`]],
    ['#app .app-update-entry [role="status"]', /^版本 ([\d.]+) 已下载$/, v => [`Version ${v} downloaded`, `版本 ${v} 已下載`]],
    ['#app .app-update-entry [role="status"]', /^发现新版本 ([\d.]+)，请前往 GitHub 下载统一安装包 HiProx-Setup\.exe，运行安装包即可升级。$/, v => [`Version ${v} is available. Download HiProx-Setup.exe from GitHub and run it to upgrade.`, `發現新版本 ${v}，請前往 GitHub 下載 HiProx-Setup.exe 並執行以升級。`]],
    ['#modal :is(#period,#sitePeriod) > option', /^(\d+) (秒|分钟)$/, (n, unit) => unit === '秒' ? [`${n} s`, `${n} 秒`] : [`${n} min`, `${n} 分鐘`]]
  ]
  const watched = [candidates, ...countedCopy.map(([selector]) => selector)].join(',')

  let locale
  const originals = new WeakMap()

  function translate(text, element, counted = false) {
    const key = text.trim()
    let pair = copy.get(key)
    if (!pair && counted) {
      for (const [selector, pattern, format] of countedCopy) {
        const match = pattern.exec(key)
        if (match && element.matches(selector)) {
          pair = format(...match.slice(1))
          break
        }
      }
    }
    return pair ? text.replace(key, () => pair[locale === 'en' ? 0 : 1]) : text
  }

  function update(target, field, current, localize, write) {
    const fields = originals.get(target)
    const saved = fields?.get(field)
    // When the renderer has written a new value, it becomes the source.
    const original = saved && current === saved.localized ? saved.original : current
    const localized = locale === 'zh' ? original : localize(original)
    if (localized !== current) write(localized)
    if (localized === original) {
      fields?.delete(field)
    } else {
      const entries = fields || new Map()
      entries.set(field, {original, localized})
      if (!fields) originals.set(target, entries)
    }
  }

  function localizeElement(element) {
    if (!element.isConnected || element.isContentEditable) return

    if (element.matches(optionSlots)) {
      update(element, 'label', element.getAttribute('label'), original => {
        if (original !== null) return original
        const label = translate(element.text, element, true)
        return label === element.text ? null : label
      }, value => {
        if (value === null) element.removeAttribute('label')
        else element.setAttribute('label', value)
      })
      return
    }

    if (element.matches(textSlots) || countedCopy.some(([selector]) => element.matches(selector))) {
      for (const child of element.childNodes) {
        if (child.nodeType !== Node.TEXT_NODE) continue
        update(child, 'text', child.data, text => translate(text, element, true), value => { child.data = value })
      }
    }
    for (const [attribute, selector] of Object.entries(attributeSlots)) {
      if (!element.matches(selector) || !element.hasAttribute(attribute)) continue
      update(element, attribute, element.getAttribute(attribute), text => translate(text, element), value => {
        element.setAttribute(attribute, value)
      })
    }
  }

  const observer = new MutationObserver(records => {
    const pending = new Set()
    for (const record of records) {
      const target = record.type === 'characterData' ? record.target.parentElement : record.target
      if (target?.nodeType === Node.ELEMENT_NODE && target.matches(watched)) pending.add(target)
      for (const node of record.addedNodes) {
        if (node.nodeType !== Node.ELEMENT_NODE || !node.isConnected) continue
        if (node.matches(watched)) pending.add(node)
        for (const element of node.querySelectorAll(watched)) pending.add(element)
      }
    }
    for (const element of pending) localizeElement(element)
    // Drop only records from our own synchronous writes, so they never feed
    // back into this callback. The next render supplies its own mutations.
    observer.takeRecords()
  })

  window.setLocale = code => {
    if (!languages.has(code) || locale === code) return
    locale = code
    observer.disconnect()
    if (document.documentElement) document.documentElement.lang = languages.get(code)
    for (const element of document.querySelectorAll(watched)) localizeElement(element)
    if (locale !== 'zh') {
      observer.observe(document, {
        subtree: true,
        childList: true,
        characterData: true,
        attributes: true,
        attributeFilter: [...Object.keys(attributeSlots), 'label']
      })
    }
  }
})()
