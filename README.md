# GlassBoard-sunyanglin v0.1

一个运行在 Windows 10/11 上的免费桌面启动台——毛玻璃 Dock 栏、应用面板、控制中心、桌面组件、灵动岛、壁纸引擎，一次装齐。

本仓库是 GlassBoard 源码的个人定制版（作者：sunyanglin），在保留原版全部功能的基础上，重做了「系统托盘图标」与「接管 Windows 任务栏」两块交互，并把软件名、版本号、更新源独立出来，方便自己维护与发布。

![桌面展示](docs/screenshot.png)

## 一、本版定制内容（与上游的差异）

### 1. Dock 上的「显示隐藏的图标」

点 Dock 尾部的服务器图标，就弹出和 Windows 任务栏 `^` 完全一致的隐藏图标面板——数据直接读 explorer 托盘溢出区，不是靠进程猜。

- **透明底**：面板只有图标，没有深灰卡片底板，直接浮在壁纸上（像任务栏那样）。
- **左键**：点图标就唤起对应程序，微信、Steam 这类「窗口藏在托盘里」的应用专门处理过。
  - 微信：走 `weixin://` 协议唤起主窗；失败再按 `Ctrl+Alt+W`（检测到 WeType 进程在跑会跳过，防误触语音输入）；最后才做单实例转发。
  - Steam：主窗其实宿主在 `steamwebhelper.exe`，所以用 `steam://open/main` 协议还原，再轻量置前；已在前台时再点=最小化。
- **右键**：弹出该程序**自己的原生菜单**（不是自绘菜单）。实现是先 `AllowSetForegroundWindow` 再转发 `WM_RBUTTONDOWN/UP` 到托盘回调，否则程序自己的 `TrackPopupMenu` 会因前台锁定立刻收起。
- 面板位置、图标数量与系统 `^` 面板一致；改动 Dock 布局后按钮坐标自动重算，无需手工配置。

### 2. 「接管 Windows 任务栏」

设置面板新增开关：打开后系统任务栏被隐藏，由 Dock 顶替；关闭立即还原。

- **按 Win 键唤出 Dock 的应用面板**，不再弹 Windows 开始菜单；再按一次收起。
- 只拦「单独按一下 Win」：`Win+E`、`Win+R` 等组合键照常生效（按住 Win 再按别的键，钩子会补一个带私有标记的合成 Win 按下事件，让组合键正常触发，结束后再补一次松开归位）。
- 键盘钩子是**低级键盘钩子（WH_KEYBOARD_LL）**，跑在独立后台线程的自有消息循环里，不占界面线程，界面繁忙不会拖慢键盘。
- **不残留按键状态**：按下和松开一起吞掉，不会出现「系统以为 Win 一直按着、打字全变 Win+字母」的问题；启用、停用、退出时还会主动补一次 Win 松开做自愈。
- 退出程序时会先卸钩子、再还原任务栏，不会把桌面留在半接管状态。

### 3. 名称、版本与更新源

- 程序集标题：`GlassBoard-sunyanglin`；版本：`0.1`（界面统一显示 `v0.1`，程序集里是 `0.1.0.0`）。
- 托盘提示、设置/子窗口标题、各类弹窗标题、备份文件名等界面文字都已随名称替换。
- 可执行文件名仍是 `GlassBoard.exe`（改名会牵动自启动项、快捷方式与打包清单，暂不改）。
- 在线更新源集中到 `src\GlassBoard\UpdateRules.cs` 的常量里，换源只改一处，详见下文「更新源」。

## 二、功能一览（沿用上游）

- **Dock 栏**：固定常用软件，一键启动、再点最小化，多窗口自动切换置顶；悬停预览窗口列表；4 套内置图标风格，支持自定义图标与右键菜单即系统右键菜单；运行指示圆点；点击波纹动效；一键隐藏/显示桌面图标与游戏模式快捷开关。
- **应用面板**：自动收纳桌面程序；顶部系统级搜索框，开始菜单应用、注册表程序、磁盘文件流式秒出。
- **控制中心**：WiFi 连接管理、蓝牙设备管理、音量、静音、亮度、输出设备切换，连接过的 WiFi 免密直连。
- **桌面组件**：时钟（时/分/秒）、音乐组件（识别网易云、QQ 音乐、酷狗、酷我、汽水音乐等，支持播放/暂停/切歌/封面）。
- **灵动岛**：收起态显示曲目/封面/电量/通知角标/音乐频谱跳动条；展开面板含音乐页、通知页、剪贴板历史（开机存活、点击即复制）、随手记（标题/内容/提醒时间/待办/导出）、控制页；宽度/高度自由调节，跟随全局面板主题，可选置顶。
- **壁纸引擎**：本地壁纸库 + 官方图库，支持填充/适应/拉伸/居中/平铺，一键还原系统壁纸；**支持自定义视频动态壁纸**（mp4/webm 等，循环播放、音量/静音可调，基于 WebView2 内核）。
- **推荐配置导入**：发布包里自带 `DefaultConfig.json`，首次打开会询问"是否使用推荐配置"——只导入外观与布局设置，不覆盖图标，导入后自动改名为 `DefaultConfig.json.done`。

无广告、不收集任何数据，所有内容都在本地。

## 三、使用提示

- **接管任务栏后怎么调出开始菜单**：打开「接管 Windows 任务栏」时，单独按 Win 被接管为 Dock 的应用面板；要开始菜单请用 `Ctrl+Esc`，或先关掉接管开关。
- **显示隐藏的图标没有内容**：面板读的是系统托盘溢出区，若某个程序直接把图标放在任务栏上（没进 `^` 里），需要先在任务栏「任务栏设置 → 选择哪些图标显示在任务栏上」里把它收进溢出区。
- **音乐识别不到？** 请到音乐软件的系统设置里开启「信息同步」（系统媒体信息/播放信息同步）。音乐组件依赖系统媒体会话识别正在播放的歌曲，音乐软件关闭该同步后无法获取曲目、封面和播放状态。

## 四、构建

> **无需编译也能用**：`publish\GlassBoard_v0.1.0_User.zip` 就是编译好的便携版，解压双击 `GlassBoard.exe` 即可运行。

如需从源码构建（面向开发者）：

- 目标框架：.NET Framework 4.8（SDK 风格 csproj，WPF + WinForms，LangVersion 14）
- 依赖：`src\lib\Interop.UIAutomationClient.dll`（已随仓库提供）
- 视频动态壁纸依赖：`Microsoft.Web.WebView2` NuGet 包（构建自动还原），发布目录需含 `WebView2Loader.dll`（x64，已随仓库提供于 `lib\`）及 `Microsoft.Web.WebView2.*.dll`
- 发布目录需包含：`lib\NPSMLib.dll`、`data\AppGroups.tsv`，两者均已随仓库提供

```powershell
dotnet build src\GlassBoard.csproj -c Release
```

打包便携包（会先构建、再按清单收集 31 个文件；打包前请先退出正在运行的程序，否则 `WebView2Loader.dll` 被占用会导致构建失败）：

```powershell
pwsh -NoProfile -File pack-release.ps1 -Version 0.1.0
# 产物：publish\GlassBoard_v0.1.0_User.zip
```

## 五、更新源

在线更新只做两件事：**查最新版本**、**下载便携包覆盖**。地址全部由 `src\GlassBoard\UpdateRules.cs` 的常量拼出来：

```csharp
public const string Owner  = "llm147369";          // GitHub 用户名 / 组织名
public const string Repo   = "GlassBoard-Source";  // 仓库名
public const string Branch = "main";               // 清单所在分支
```

改掉 `Owner` / `Repo` 即可换到自己的仓库，`Repository`、`Api`、`Manifest`、`ManifestFallback`、下载链接可信校验、以及 `OnlineUpdate.cs` 里的 `LatestApi` / `ReleasePage` 会同步生效，不需要逐个修改。

要让「检查更新」真正可用，还需要：

1. 在仓库 **Releases** 上传便携包，文件名必须是 `GlassBoard_v版本_User.zip`（如 `GlassBoard_v0.1.0_User.zip`），版本解析靠这个命名规则；
2. （可选）把 `update.json` 放在仓库根目录，作为清单兜底来源。

国内直连 GitHub 不通时会自动走 `OnlineUpdate.cs` 里的 `Mirrors`（`ghfast.top` / `gh-proxy.com` / `ghproxy.net`），不需要可删掉这三项。

> 想改成**自己的网站**更新（不用 GitHub）？需要 HTTPS 清单文件与静态下载目录；目前源码走的是 GitHub Release 的 JSON 格式，改成自建清单需要动 `OnlineUpdate` 的解析逻辑，属于另一次改动。

## 六、发布说明

本仓库源码对应 v0.1（程序集版本 0.1.0.0）。便携包位于 `publish\GlassBoard_v0.1.0_User.zip`，源码位于 `src\` 目录。

## v0.1 更新内容

**新增**

- 新增 Dock「显示隐藏的图标」入口：直接读取系统托盘溢出区（`NotifyIconOverflowWindow → ToolbarWindow32 → TBBUTTON.dwData → TRAYDATA`），图标顺序、数量与系统 `^` 面板一致；原「正在运行的程序」入口整体替换为此面板。
- 该面板改为**透明底**：去掉深灰圆角底板与描边，只有图标浮在壁纸/窗口上。
- 面板内**左键**点图标可唤起程序；**右键**弹出该程序自己的原生托盘菜单（先 `AllowSetForegroundWindow` 再转发右键消息）。
- 新增「接管 Windows 任务栏」开关：隐藏系统任务栏、由 Dock 顶替；开启状态下单独按 **Win** 唤出 Dock 的应用面板，再按收起。
- 新增 `WinKeyMonitor`：低级键盘钩子跑在独立后台线程；只拦单独按 Win，`Win+E` / `Win+R` 等组合键保留；按下/松开成对拦截，避免 Win 键卡在按下状态。

**修复**

- 修复微信点击无反应：微信 4.0 的托盘窗口对回调消息完全不响应，改走 `weixin://` 协议 + 热键 + 单实例转发三级唤醒。
- 修复 Steam 点击无反应：主窗宿主是 `steamwebhelper.exe`，按 exe 路径找不到窗口；改用 `steam://open/main` 协议还原，已在前台时再点最小化。
- 修复托盘面板右键没反应：程序自绘 `TrackPopupMenu` 因前台锁定立即收起，改为先授予前台权限再转发右键。
- 修复「接管任务栏后打不了字」：此前钩子只吞 Win 松开、不吞按下，系统误以为 Win 一直按着，导致所有按键被当成 Win+字母 快捷键；现改为成对拦截，并在启用/停用/退出时主动清理残留按键状态。

**变更**

- 软件更名 `GlassBoard-sunyanglin`，版本号改为 `0.1`（界面显示 `v0.1`）。
- 在线更新源集中到 `UpdateRules.cs` 的 `Owner` / `Repo` / `Branch` 三个常量，便于换源。
