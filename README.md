# Tarkov Atlas · 逃离塔科夫离线地图与任务助手

用 **C# + Avalonia** 编写的 Windows 桌面地图工具，以 **.NET NativeAOT** 发布，生成的
`TarkovAtlas.exe` 不依赖目标电脑安装 .NET 运行时。

玩家在副屏或窗口模式跑游戏时，用一块不遮挡游戏、可交互的高清地图查撤离点、Boss 刷点、
危险区，并把「这一局该做什么任务」直接标在图上。**完全离线**：底图、标记点、任务库、
剧情、300 个任务共 1702 页地点攻略图全部打包在 `Assets/` 里，运行时不请求任何网络；
「打开 Wiki」只是用系统浏览器打开 eftarkov.com 的网页，应用本身零联网。

> 🌐 **项目主页**：<https://xiaodu2638.github.io/Tarkov-Atlas/> ·
> **下载**：[Releases](https://github.com/Xiaodu2638/Tarkov-Atlas/releases/latest)

![主界面](docs/main.png)

## 功能

### 地图

- **13 张当前战局地图**，采用游戏内官方中文名：中心区、海关、工厂、森林、立交桥、
  海岸线、储备站、实验室、灯塔、塔科夫街区、迷宫、码头、破冰船。
- **朝向与官方一致**：底图按 tarkov.dev 官方呈现方向输出（上北下南），不存在南北颠倒。
- **离线高清底图**：全部 13 张底图都由矢量 SVG 烘焙（最长边 5600 px）；仅储备站
  2–5 层与海关 4 层（上游无矢量组）在构建期取自社区瓦片。**运行时零联网**：地图、
  任务、剧情、地点图全部离线，唯一的"联网"是「打开 Wiki」用系统浏览器打开网页。
- **浏览**：左侧列表 + 搜索；滚轮缩放、左键拖拽、双击放大、`0`/`Home` 复位、
  比例尺与指北针。
- **中文地名**：地标名已本地化（红厂房、宿舍、伐木场、疗养院……），商店品牌名保留原文。
- **按层显示**：地图上方下拉框可手动切层；开启「按位置自动切层」后，截图坐标的 x/z
  必须落在该层的真实矩形足迹内、且 y 落在该层高度带内，才会自动切到那一层——所以
  爬上海关宿舍后山（y 很高但在楼外）仍然停在地面层，而钻进储备站地堡会切到 Bunkers。
  楼层图在构建阶段已 warp 到与底图完全相同的像素栅格，运行时只套同一个目标矩形，
  不会错位。目前 9 张地图共 52 个层条目：海关 5、工厂 4、储备站 6、中心区 4、
  立交桥 3、海岸线 4、实验室 3、塔科夫街区 6、破冰船 17。
- **危险区**：雷区（红）/ 狙击区（橙）/ 其它危险区（紫）以半透明多边形叠加。

### 显示内容（图例面板）

图例每一项都可独立开关，并带 48×48 图标；撤离点还带互斥子筛选。

| 项目 | 说明 |
| --- | --- |
| 撤离点 | 开关；并可筛选 **全部 / 仅 PMC·共享 / 仅 Scav·共享 / 仅共享** |
| Boss 刷点 | 各 Boss 的刷新位置、概率与头像 |
| PMC 出生点 | PMC 玩家出生位置（默认关闭，避免拥挤；不含 Scav 侧点位） |
| 转移点 | 地图间转移点（默认关闭） |
| 任务地点标记 | 已勾选「追踪」的任务目标点 |
| 物资点 | 各类容器点位，**放大到 400%（4x）及以上才渲染** |
| 物资埋藏点 | 地下埋藏物资（物资组内，与容器点同样受 4x 门槛控制） |
| 危险区 | 雷区 / 狙击区 / 其它危险多边形 |
| 地名 | 地标文字 |

设置会立即保存。

### 悬浮地图

- **无边框正方形小窗**，默认停靠屏幕**右侧中间**（多显示器会记在离开时的那块屏上），
  **中心始终跟随你最新的截图坐标**。
- **左键拖拽平移地图**（和新截图对齐互不冲突：检测到玩家坐标后自动回到居中）；
  右键拖动=移动窗口，滚轮=以光标为锚缩放。
- 尺寸在设置里调，`Ctrl+Alt+M` 显示/隐藏、`Ctrl+Alt+L` 锁定鼠标穿透。
- **形状可选方形 / 圆形**（设置 → 悬浮地图 → 窗口形状）。圆形时地图被裁成窗口的内切圆，
  圆外四角完全透明、看得见桌面；圆外区域不响应拖动（不会点到"空气"）。缩放、平移、右键拖窗、
  鼠标穿透行为在两种形状下一致。
- 透明度与缩放比例可在设置中调整；右键拖窗后位置即时保存。
- **图例里的点位开关全部同步到小窗**：撤离点（含 PMC/Scav/共享筛选）、Boss 刷点、
  **PMC 出生点**、转移点、BTR 站点、任务标记、物资与埋藏点都跟随主图，主图关了小窗也不画。
  出生点使用与图例一致的红色骷髅图标，主图和小窗都按同一缩放曲线绘制。

### 任务

- **离线任务库 562 条**（eftarkov.com 任务页快照，2026-11；含 PVE/PVP 全名册与万圣节活动任务），任务名与目标为站点官方中文。
- **任务按阵营区分（BEAR / USEC）**：两边各有一批专属任务链（枪匠-AKM vs 枪匠-M4A1、纺织业、
  人靠衣装、猎人之路-管理者 等，共 34 条），其余 528 条中立任务两边都能看到。**每个模式
  （PVP / PVP S / PVE）各有自己的角色**，首次进入该模式时会问一次，之后可在任务抽屉里的
  `BEAR / USEC` 按钮随时切换。切阵营**不影响进度**：勾选仍按模式存在同一个文件里。
- 选中某张地图时，右侧**只列出该地图可做的任务**；一旦在搜索框输入，就自动放开为
  **全库搜索**。
- 勾选「追踪」后，该任务的目标点会以**派发任务的商人头像**为图标画在地图上。
- **点击任务点只打开这个坐标的攻略图**：站点任务页的每张地点卡自带配图，构建时把
  图片编号写进对应坐标（`guidePages`），主图和悬浮小地图上的任务标记都按这份映射
  只显示该点位的图。没有映射（旧快照、只有 tarkov.dev 坐标、或本地图集与站点数量
  对不上的 7 个任务）时自动回退到该任务的全部配图，不会点了没反应。
- 每个有坐标的任务带「跳转到地图 ▸」按钮：单地图任务直接切图并对准目标；多地图任务
  （非击杀类）会弹出地图选择菜单。
- 「标记完成 / 取消」、全部 / 未完成 / 已完成筛选。
- 「打开 Wiki」在浏览器打开 `https://www.eftarkov.com/task/{id}`；「任务地点图」在应用内
  的图片查看器中显示**随包内置**的标注图（300 个任务 / 1702 页，197 MB；同图只存一份，
  多任务共用时按内容复用），完全离线。
  与任务点点击不同，这个按钮始终打开该任务的**全部**配图。
- 小地图需先按 `Ctrl+Alt+L` 解锁（否则为鼠标穿透）才能点任务标记；点开后查看器置顶
  显示，不会被游戏窗口盖住。

### 截图定位

- 监听 `Documents\Escape from Tarkov\Screenshots`，从文件名解析 `x, y, z` 与四元数朝向。
- 在地图上画出带编号的定位点与朝向箭头，点击可看文件名、时间、坐标。
- **可选清理**：默认关闭；打开后坐标写入完就**永久删除**截图文件（不进回收站）。
  只有文件名符合游戏导出格式的截图才会被删，其它图片一律不碰。

### 权限

- 可执行文件嵌入 `requireAdministrator`，启动即请求管理员权限 —— 这样在游戏占据前台时，
  全局快捷键依然能触发。

## 系统要求

- Windows 10 1809 / Windows 11，x64。
- 运行发布版**不需要** .NET；只需系统 VC++ 运行库（Windows 10/11 自带）。
- 启动会弹 UAC 提权提示（为了全局热键）。

## 直接运行

```
TarkovAtlas.exe
av_libglesv2.dll
libHarfBuzzSharp.dll
libSkiaSharp.dll
Assets/
  maps/         13 张地图 JPG + mapdata.json + layers/ + hazards.json
  bosses/       Boss 头像
  traders/      商人头像（任务标记用）
  legend/       图例图标
  guides/       任务地点攻略图
  quests.json   离线任务库
  story.json    剧情
LICENSE  THIRD-PARTY-NOTICES.md
```

解压后双击 `TarkovAtlas.exe`。设置与进度写入 `%APPDATA%\TarkovAtlas\`。

## 从源码构建（NativeAOT）

需要 .NET 10 SDK + Visual Studio 生成工具（“使用 C++ 的桌面开发”）。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./build.ps1
```

`-NoAot` 跳过 NativeAOT（编译更快、产物更大）；`-OutputRoot <dir>` 换输出目录。
脚本优先尝试 NativeAOT，失败自动回退自包含发布，产物收拢到 `dist\TarkovAtlas-win-x64\`
并打包同名 zip。

> 不要裸跑 `dotnet publish`：`build.ps1` 会把 `TEMP`/`NUGET_PACKAGES`/`DOTNET_CLI_HOME`
> 指到仓库内，避免污染主机缓存。

## 自检

提交前必须三套全绿：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./tools/check.ps1
```

单独跑（需先按 `check.ps1` 的方式导出 `TEMP`/`NUGET_PACKAGES`/`DOTNET_CLI_HOME`）：

```powershell
dotnet run --project tools/datacheck  -c Release
dotnet run --project tools/logiccheck -c Release
dotnet run --project tools/shotcheck  -c Release
```

- `datacheck`：地图几何/投影/标记/楼层/hazard/本地化一致性
- `logiccheck`：任务筛选、追踪、商人头像与跳转规则
- `shotcheck`：截图文件名解析与删除行为

底图本身的覆盖率另有：`python tools/check_map_coverage.py`（13 张必须退出码 0）。

## 数据管线

管线脚本在 `tools/`，输入在 `research/`，产物写入 `TarkovAtlas/Assets/`。
**以下命令人可以直接跑，不需要任何 agent 辅助**；联网只走 eftarkov.com（国内直连），
tarkov.dev 是「站点拿不到的几何」的手动备选（`--td`，其端点间歇 422 访问困难）。

```powershell
python tools/update_data.py                  # 一键：重拉 eftarkov.com 任务+剧情+地图标记 -> build_all -> 门禁 -> 等你审 diff
python tools/update_data.py --with-guides    # 同时增量下载新任务的地点攻略图
python tools/update_data.py --dry-run        # 只拉快照看 research/ 的 diff，回滚不构建
python tools/update_data.py --no-fetch       # 跳过联网，只跑 build_all + 门禁
python tools/update_data.py --td             # 备选：额外重拉 tarkov.dev 快照（撤离/Boss/出生/雷区/楼层 + 旧任务坐标；慢、可能 422）

python tools/build_all.py                    # 离线全量重建（底图/楼层/Boss 修正/坐标标定/数据/剧情），可加 --check 连门禁一起跑
python tools/build_all.py --only factory     # 只重建一张地图的底图与楼层
python tools/build_all.py --skip-quests      # 只重建美术

python tools/fetch_eftarkov.py --tasks       # 只重拉任务快照 -> research/eftarkov/tasks.json
python tools/fetch_eftarkov.py --story       # 只重拉剧情 -> research/story/zh-raw.json
python tools/fetch_eftarkov.py --maps        # 只重拉 13 图 marker 像素全表 -> research/eftarkov/mapmarkers.json
python tools/fetch_eftarkov.py --guides      # 只下载攻略配图 -> Assets/guides/（增量）
python tools/site_calibrate.py               # 只重拟站点像素->游戏坐标仿射 -> research/eftarkov/pxaffine.json
```

`update_data.py` 是唯一的联网入口：`fetch_eftarkov.py` 拉任务名册（PVP+PVE 列表）、
中文目标文本、前置关系、逐目标位置卡像素、剧情，以及 13 张交互地图的 marker 全表
（撤离/标注/剧情地点/任务地点像素）。任务坐标先取旧 tarkov.dev 快照里已有的（已提交
进 git），缺的由 `site_calibrate.py` 用站点像素仿射补上；只有想更新那些「站点根本没有
的几何」（Boss/出生点/雷区/楼层 + 站点没画的旧任务坐标）才加 `--td` 手动重拉
tarkov.dev。之后依次跑 `build_all.py` 与门禁（`check.ps1` + `check_map_coverage.py`）。
**它从不自动提交**——跑完打印 `git diff --stat` 让人先审快照再决定提交；任何一步失败
自动把快照回滚，不留半成品。页面缓存在 `.tmp/eftarkov-cache/`，改解析器后可
`--cache-only` 离线重放。

分步执行时按依赖顺序（`build_all.py` 已经按这个顺序全跑）：

```powershell
python tools/build_assets.py    # 底图 + maps.json 清单（需要本机 Edge/Chrome）
python tools/build_layers.py    # 楼层 PNG + layers/index.json + hazards.json
python tools/boss_relocate.py   # Boss 人工修正表（幂等；重拉快照后也无需手动补跑，build_all 会自动执行）
python tools/site_calibrate.py  # 站点像素->游戏坐标仿射（离线，输入 mapmarkers.json）
python tools/build_data.py      # mapdata.json + markers.json + quests.json（eftarkov 文本 + td 坐标 + 站点像素）
python tools/build_story.py     # story.json
```

### 输入目录

```
research/
  eftarkov/     eftarkov.com 快照：任务（名称/中文目标/前置/攻略图链接/位置卡像素）、
                13 图 marker 像素全表、仿射表（均 fetch_eftarkov.py / site_calibrate.py 产物）
  api/          tarkov.dev 快照：标记数据（撤离/Boss/出生/雷区）+ 旧任务坐标（手动 --td 才重拉）
  upstream/     上游 data/maps.json（楼层与仿射来源）
  story/        剧情中文抓取（fetch_eftarkov.py 产物）+ 坐标标定表 coords.json
  svg/<地图 key>/  矢量源，一张地图一个子目录（破冰船为 14 个单层 SVG）
```

### 依赖

```powershell
python -m pip install --target tools/pylibs pillow numpy requests
```

脚本自己把 `tools/pyext`、`tools/pylibs` 插到 `sys.path` 前面，用的是仓库内的
Pillow/numpy/requests；这两个目录不进 git。栅格化 SVG 需要本机 Edge 或 Chrome，
也可用 `EDGE_PATH` 环境变量指定可执行文件。

### 破冰船

破冰船的层与其他地图走同一条管线，但层源是 `research/svg/icebreaker/` 下的 14 个单层
SVG（共享 viewBox `1000 1500 3000 5400`）：`build_layers.py` 通过 `ICE_FLOOR_FILES`
把上游层名映射到这些文件，按与底图完全相同的目标尺寸与 `turn` 渲染，因此天然对齐。
不要为它另建入口脚本，也不要在 `build_layers.py` 里跳过它。

## 数据来源与许可

详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

- 矢量地图：`the-hideout/tarkov-dev-svg-maps`（**CC BY-NC-SA 4.0**）
- 冰破船矢量图：`www.eftarkov.com`
- 地图几何、瓦片、撤离点、Boss、任务坐标：`the-hideout/tarkov-dev`（MIT）
- 任务名册与中文文本、任务攻略图、剧情：`www.eftarkov.com`
- UI：Avalonia、SkiaSharp、HarfBuzzSharp

> 与 Battlestate Games 无关；Escape from Tarkov 及相关素材归其权利人所有。
> **请勿商用，也请勿用于作弊、雷达或破坏公平性的用途。**

## 已知限制

- 任务库是离线快照，新版本任务需要重跑数据脚本。
- 海岸线 2/3 层上游只给了整图高度带（`-1..2`、`2..1000`，无足迹），无法与地面区分，
  自动切层会停在 `Ground`，需用下拉框手动选层。
- 破冰船 16 层的层名沿用上游英文。
- 截图文件名不含地图 ID；边界重叠时依赖日志或当前选中地图判断。
- 海岸线楼层内容区偏小，待重新烘焙。

## 项目结构

```
TarkovAtlas/                 应用主体（C# / Avalonia）
  Program.cs / App.axaml     启动、主题、PerMonitorV2 DPI
  app.manifest               管理员权限 + DPI 感知
  AppJsonContext.cs          源生成 JSON 上下文（新类型必须登记）
  MainWindow.axaml(.cs)      地图列表、图例、任务抽屉、日志监听
  OverlayWindow.axaml(.cs)   跟随式悬浮窗（方形 / 圆形可切换）
  SettingsWindow.axaml(.cs)  设置
  MapPickWindow.cs           多地图任务选择
  FactionPickWindow.cs       首次进入某模式时的阵营选择
  ImageViewerWindow.cs       应用内图片查看器（任务地点图）
  Controls/MapCanvas.cs      全部绘制（性能关键路径）
  Models/                    地图、任务、设置、截图
  Services/                  数据加载、日志监听、截图、热键、持久化
  Assets/maps/               底图 + mapdata.json + layers/ + hazards.json
  Assets/{bosses,traders,legend,guides}/
  Assets/quests.json         本地化任务库
  Assets/story.json          剧情
tools/                       数据管线（Python）+ 三套自检（C#）
  build_all.py               管线入口（离线；--check 连门禁一起跑）
  update_data.py             联网更新入口（eftarkov.com 为主 + tarkov.dev 标记层，--no-td 跳过后者）
  fetch_eftarkov.py          eftarkov.com 抓取器（任务/剧情快照 + 攻略配图）
  build_assets.py            渲染 SVG（迷宫 warp 进解析栅格）→ 底图 + maps.json
  build_layers.py            楼层 PNG + layers/index.json + hazards.json
  boss_relocate.py           Boss 人工修正表（幂等）
  build_data.py              mapdata.json + markers.json + quests.json
  build_story.py             剧情
  check_map_coverage.py      底图内容区覆盖率自检
  check.ps1 / datacheck / logiccheck / shotcheck
research/                    上游快照与矢量源（管线输入）
docs/                        界面截图 + 宣传落地页
```
