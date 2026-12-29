# Tarkov Atlas · 逃离塔科夫离线地图与任务助手

用 **C# + Avalonia** 编写的 Windows 桌面地图工具，以 **.NET NativeAOT** 发布，生成的
`TarkovAtlas.exe` 不依赖目标电脑安装 .NET 运行时。

玩家在副屏或窗口模式跑游戏时，用一块不遮挡游戏、可交互的高清地图查撤离点、Boss 刷点、
危险区，并把「这一局该做什么任务」直接标在图上。界面采用**战术暗色**主题：暖石墨底、
骨白文字、单一琥珀强调色。**完全离线**：底图、标记点、任务库、
剧情、286 个任务共 1540 页地点攻略图全部打包在 `Assets/` 里，运行时不请求任何网络；
「打开 Wiki」只是用系统浏览器打开 eftarkov.com 的网页，应用本身零联网。

> 🌐 **项目主页**：<https://xiaodu2638.github.io/Tarkov-Atlas/> ·
> **下载**：[Releases](https://github.com/Xiaodu2638/Tarkov-Atlas/releases/latest)

![主界面](docs/main.png)

## 功能

### 地图

- **14 张当前战局地图**，采用游戏内官方中文名：中心区、海关、工厂、森林、立交桥、
  海岸线、储备站、实验室、灯塔、塔科夫街区、迷宫、码头、破冰船、末路（End of the Line）。
- **朝向与官方一致**：底图按 tarkov.dev 官方呈现方向输出（上北下南），不存在南北颠倒。
- **离线高清底图**：全部 14 张底图和非地面楼层都由 eftarkov 站点完整 SVG 烘焙，
  底图为 JPEG、楼层为同尺寸完全不透明 PNG；单层模式只绘制所选层（不再压暗/叠加
  底图）。**运行时零联网**：地图、任务、剧情、地点图全部离线，唯一的"联网"是
  「打开 Wiki」用系统浏览器打开网页。
- **浏览**：标题栏的地图切换按钮弹出 14 张地图的菜单（名称 + 时长/人数）；地图占满主视野，
  左上角是楼层标签，右上角只在有最新截图定位时显示「我在哪」，右下角是缩放；滚轮缩放、
  左键拖拽、双击放大、`0`/`Home` 复位、`F11` / `Esc` 切换只显示地图，悬浮地图由标题栏
  的「悬浮地图」按钮或全局热键开关。地图右上角的复位 / 全屏 / 悬浮按钮已移除。
- **地图标注**：地标名采用 eftarkov.com 的「地图标注」（街区 15号公寓、4S店、Klimov商场……
  海关 17号仓库、修车房、熊猫楼……），全部 14 张图都只使用站点的「地图标注」
  （站点未给迷宫标注，因此迷宫保持为空），按站点楼层键归属显示；不再保留
  tarkov.dev 地标回退。
- **按层显示**：地图左上角的楼层标签可手动切层；开启「按位置自动切层」后，截图坐标的 x/z
  必须落在该层的真实矩形足迹内、且 y 落在该层高度带内，才会自动切到那一层——所以
  爬上海关宿舍后山（y 很高但在楼外）仍然停在地面层，而钻进储备站地堡会切到 Bunkers。
  楼层图与底图使用同一栅格，运行时只套同一个目标矩形，不会错位。14 张地图
  共 66 个层条目，其中 12 张可多层切换（含 17 个破冰船逻辑层，旧顺序/别名全保留）；
  迷宫、航站楼只有单层。末路（End of the Line）有 6 层、共用一套平面网格：用 8 个
  PMC 出生点簇均值锚点拟合，2 个出口与 1 个转移点留出验证（中位 LOO 误差 4.99 米）。
  上游没有提供该图的分层区域多边形，因此它的高度带按官方 API 的 Boss/护卫高度簇取中点近似，
  不是逐建筑的真实足迹；手动切层完整可用，自动切层只宜作为粗略参考。
- **分类标记**：底图之上叠加 eftarkov 地图页的真实点位、区域、地标文字和站点图标，不再用旧图例形状重画。

### 显示内容（地图左侧的标记列表）

左侧是 eftarkov 站点**真实分类树**的离线版：14 张图共 **296 行可见分类、2315 个真实标记点**（含三套模式各自的点位，运行时按当前模式只画对应的一套）
（点、区域轮廓、文字标注），每行的图标直接使用站点原图标文件（随包 48 个，未用的不打包）。
每行右侧的计数是该分类在整张地图、**当前模式**下的总数（不是当前楼层的可见数）；图标、名称、层级和顺序都来自站点。

- 根分类和末级分类都能点。末级开关即时显示 / 隐藏；父级有三态（✓ 全显 / − 部分显示 / □ 全隐），
  点击时切换它下面**全部末级子类**。没有子项时就是普通勾选。
- 筛选按**地图**保存在设置的 `hiddenSiteCategories` 中，点完立即重绘并持久化，重启、切图再切回来保持。
- **异层标记不再消失**：站点区域、点、附属区域和「地图标注」文字按各自楼层键与当前所选层比较；
  其他层的标记以 **35% 不透明度**保留（当前层仍为全显），与 eftarkov 的楼层换层视图一致。
  区域和附属区域各自按自己的楼层判断，可跨两层。没有楼层键的标记保持全显。未选层 / 整图视图不压暗。
- 「地图标注」是真实的文字标记（14 张图共 370 个，例如海关「17号仓库」「修车房」），
  跟着左侧分类开关显隐，与右侧任务勾选无关。标签在任意缩放倍率下都按坐标居中显示，
  坐标来自站点原始位置换算到应用画布；当前层的文字先占位，异层文字以 35% 不透明度显示。
  悬浮小地图同样绘制地图标注，但只在缩放 ≥ **2.2x** 时出现、只取当前层，名称过长会以
  `…` 截断；放不下或会压到其它文字 / 图钉时省略该条，详见「悬浮地图」。
- **BOSS 出生点显示 BOSS 头像**：可按名字识别的站点 BOSS 出生点（Reshala、Knight、
  邪教徒祭司、Partisan、Tagilla、Shturman、Killa、Sanitar、Glukhar、掠夺者、游荡者、
  Zryachiy、Kaban、Kollontay、Wedge、黑色军团、Povodyr）使用对应头像圆章和所属区的描边，
  底下的出生区域多边形仍保留；异层同样 35% 半透明。终点站的「BOSS」区是
  Reshala / Tagilla / Sanitar / Killa / Glukhar 随机刷新的共用区，没有唯一头像，保留通用图标。
- **撤离点与转移点的名称直接写在图钉旁**：217 个点（按当前模式过滤后）都有深色底板文字，名称取站点标题；
  转移点用紫色描边、撤离点用中性色描边。当前层优先占位、异层继承 35% 透明度；
  同位置同名的 PMC / SCAV 重复点只画一条，互相碰撞时会在下方 / 上方 / 右侧 / 左侧候选位间避让。
  它们是点的附属文字，跟随所属分类开关，不受「地图标注」总开关或缩放倍率限制。
  - **模式决定撤离点 / 站点任务点**：eftarkov 的 PVP / PVE / 赛季三个模式页面由 `tarkov_mode` Cookie
  分别返回不同的 marker；抓取时三份页面按 id 合并进快照，每个标记带 `modes`（pvp / pve / season）。
  应用里选 **PVP S** 时映射到站点的 **season** 集合（不是并集），地图、悬浮小地图和左侧分类计数
  都按当前模式过滤。赛季模式在中心区、海关、森林、立交桥、海岸线、塔科夫街区 6 张图的撤离点与
  PVP / PVE 不同；PVE 与 PVP 的撤离点集合完全相同。海关赛季专属撤离点例如「UN 宿舍载具撤离点（150欧元）」、
  「ZB-1011（开局15分钟后）」；「老加油站」「走私者的船」等 PMC 撤离点只在 PVP / PVE 出现。
悬浮小地图保留同一套底板与文字，但需缩放到 **≥ 1.6x** 才显示撤离点 / 转移点名称，超宽截断，
  只取当前层，并与所有图钉、已放下的名称做避让；四条候选位都被占用时宁可不写该条也不叠字。
- **任务地点的显示由「进行中」状态决定**：只有属于当前模式 / 阵营、且状态为**进行中**的任务，
  才会在地图上显示其真实站点任务点（带站点 `taskId` 的 734 个标记，全部位于
  「任务相关 - 任务地点」）。未接取或已完成的任务不出现在地图上；把状态改回未接取或标记完成
  会立即撤掉对应点位。这是唯一的地图显示规则，不再有单独的「在地图上标记追踪」或
  「同步地图标记」开关。进行中判定与分类显隐同时生效，所以分类又被隐藏时也不会画。
- **剧情地点也要选了才显示**：按 eftarkov 的稳定章节 / 目标 ID 关联的 153 个「剧情相关 - 剧情地点」
  默认全部隐藏。在右侧「剧情任务」页选中一个章节，才显示该章节的剧情地点；展开章节后点某个
  目标的「只看此处」，进一步只显示该目标的地点（103 个地点可精确到目标，其余 50 个只能关联到章节）。
  再次点击可取消；切换章节、选中目标、分支选择都会保存，主图与悬浮小地图同步生效。
  剧情地点只受侧栏「剧情相关 - 剧情地点」分类开关约束，与任务的「进行中」状态及「地图标注」等其它分类无关。
- 站点任务点的图钉直接使用**派发该任务的商人头像**（构建时按稳定 `taskId` 查商人表写入
  `trader` 字段），不再是通用任务图标；每个任务点旁同时标注任务库中的**完整任务名称**
  （如「破镜重圆 - 安保【第二次修复仙女棒】」，不用站点里可能缩写的标题），写入 `taskName`。
  名称用深色底板与琥珀色描边，和商人头像一样只在任务为「进行中」时显示，随任务点异层变淡；
  同一任务同位置的重复点只标一次，多个名称冲突时按下方 / 上方 / 右侧 / 左侧避让。
  悬浮小地图也绘制任务名称（包括没有站点点位的旧坐标任务头像旁），从 **1.4x** 起显示，
  超出小窗宽度会以 `…` 截断；只取当前层，并与其它名称、图钉、玩家与小地图边界做避让，
  放不下时只省略文字，不省略头像。
  同一点不再叠加旧的商人头像标记；站点里没有对应点位的
  旧坐标任务仍保留商人头像回退，站点更换或没有数据时不会丢掉任务标记。主图和悬浮地图共用这一规则。
- **明确不迁入的内容**：名称含「玩偶」的分类整枝（含所有后代）以及「通行证文件」整枝不出现在侧栏、不绘制，
  其标记不写入 sidecar，相关图标不打包；剪枝后为空的分类也不保留。这些不是默认隐藏开关能重新打开的内容。
- **照片**：仅「撤离点」「钥匙刷新点」「任务相关」「剧情相关」四个根分类下的点 / 区域带照片引用。
共 **1360 张唯一照片**内置为宽不超过 1280、WebP 质量 76，点击带照片的图钉或区域可在应用内图片查看器
  离线翻页浏览。其余保留真实图标与坐标，但没有照片，点击会显示「暂无本地照片」，不会伪造配图。
  点位及其多边形命中优先于拖拽；悬浮窗需先解锁，点照片时查看器以置顶窗口打开。
- 以前按旧图例开关叠加的 Boss、BTR、容器等非站点分类图层不再绘制；当前图层以站点分类为准。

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
- **真实分类、隐藏状态与文字同步到小窗**：主图按地图隐藏的末级分类在小窗同样不画，切图后读取该图自己的设置；
  小窗绘制站点真实图标 / 点位 / 区域轮廓，也按 `CompactLabelRules` 的缩放门槛绘制文字：
  **任务名称 ≥ 1.4x、撤离点 / 转移点名称 ≥ 1.6x、地图标注 ≥ 2.2x**（门槛按地图缩放倍率，不是窗口尺寸；
  默认小地图缩放为 2.4x）。名称统一缩小到 8.5–9 DIP，最大文字宽度约为小窗宽度的 42%
  （最小 52 DIP，再扣 6–8 DIP 内边距），超长以 `…` 截断。小窗只绘制当前层的文字（异层仍保留
  35% 透明度的图钉），先放置撤离点 / 任务名称，再让地图标注填充空隙；每个候选位置都要通过
  已放文字、非区域图钉、旧任务头像、玩家光圈与窗口边界的碰撞测试——圆形小地图还会检查四角
  是否在内切圆内——全部被占时直接省略文字，绝不叠成一块。解锁后点击带照片的标记会置顶打开同一离线查看器。

### 任务

- **离线任务库 559 条**（eftarkov.com 任务页快照，2026-12-29；PVP 515 / PVE 515 / 赛季 500 条，三个名单互相重叠但互不包含），任务名与目标为站点官方中文。
- **任务按阵营区分（BEAR / USEC）**：两边各有一批专属任务链（枪匠-AKM vs 枪匠-M4A1、纺织业、
  人靠衣装、猎人之路-管理者、猎虎行动 等，共 45 条），其余 514 条中立任务两边都能看到。**每个模式
  （PVP / PVP S / PVE）各有自己的角色**，首次进入该模式时会问一次，之后可在右侧任务面板里的
  `BEAR / USEC` 按钮随时切换。切阵营**不影响进度**：勾选仍按模式存在同一个文件里。
- **模式就是三个独立名单，不做并集**：PVP S 对应站点的赛季名单（500 条），不是「PVP + 赛季」。
  赛季名单有自己的同名变体（例如只在赛季服出现的「圣诞晚餐」），也缺少约 30 条 PVP-zone 任务；
  按并集显示会把同一任务的 PVP 版和赛季版并排显示出来。
- **任务面板已改成按商人分组的三态看板**（替换原来的支线任务列表）：标题栏的「任务看板」
  按钮打开后，面板占据地图区域（左侧标记分类栏保留）。顶部一排商人按钮（头像 + **原名**：
  Prapor / Therapist / Skier / Peacekeeper / Mechanic / Ragman / Jaeger / Fence / Lightkeeper /
  Ref / BTR Driver，不翻译商人名），下面居中显示当前商人头像，用蓝色树状连线接到五列
  「商人好感 LL1 / LL2 / LL3 / LL4 / 核心任务」。列内是该商人在这五档下的任务卡片：标题、
  所需玩家等级（Lv.）、所在地图、至多三条目标文字与底部的「标记完成」；卡片宽 252、内缩与
  间距都比旧列表大，初始缩放按「五列刚好铺满可用宽度」计算（不低于 65%），不会再把整张
  含 60–82 条任务的图缩成看不清的小字；行数多时滚轮上下滚动、拖空白处平移、Ctrl + 滚轮
  或右下角 ± 缩放。截图/小屏窗口中的实际缩放与像素尺寸见验证记录。
- **三态与前置**：每张卡片左侧有状态色条（灰=未接取，蓝=进行中，绿=已完成），点击卡片主体
  在右侧弹出详情（目标、前置条件、进入地图、Wiki、攻略图），点底部「标记完成」直接在卡片
  上完成当前任务。前置完整时自动补全可确定的前置（可在全局选项关闭）。**进行中就是在地图上显示**：
  把任务设为「进行中」会立即在地图上出现其任务点并进入地图追踪，改回「未接取」或标记「已完成」
  会立即撤掉。详情面板里不再有单独的地图追踪勾选框，看板顶部也没有「同步地图标记」开关。
- **点击详情面板外任意位置即可关闭详情**：看板、地图、工具栏、其他任务卡片都算「外部」；
  点击另一张任务卡片会先收起旧详情再打开新卡片的详情。点在详情内部、面板里的按钮或顶部
  任务悬浮窗开关上不会误关，功能保持不变。
  卡片之间画前置连线（同列纵向、跨列弯曲高亮）。「独立窗口」可把同一看板拆到第二个显示器；
  独立窗口打开期间内嵌看板的悬浮窗按钮会让位给它。
- **剧情任务仍是同面板的「剧情」页**：顶部「任务 / 剧情」两个标签切换；剧情页保留章节勾选、
  分支选择（门票等结局路线）、每个目标的勾选、「在图上显示地点」「只看此处」「前往 ▸」与
  隐藏已完成章节；搜索按章节名、地图名和目标文本过滤，只影响剧情列表。选中章节或目标后
  地图上才显示对应剧情地点，选择随设置保存。
- **任务面板停靠在地图区域**：打开时隐藏地图画面（避免后台地图热键/点击被遮住），面板内
  可直接改 PVP / PVP S / PVE 与 BEAR / USEC，改动仍按模式隔离进度；收起后地图恢复，地图
  的宽度与点位坐标不受影响。标题栏按钮或 Ctrl+F 开关面板，「收起面板」按钮收起；收起态
  只是透明且点击穿透，内容常驻布局树以便秒开与切换标签。
- **任务看板按模式与阵营过滤**：顶部显示当前模式与阵营，商人按钮只列出该范围下有任务的
  商人及数量（如 PVP BEAR 下 Mechanic 82、Jaeger 67、Prapor 60…），看板内搜索只在当前
  商人内筛选并保留全局计数。
- **新看板替代旧列表的功能**：原支线列表的「全部 / 未完成 / 已完成」统计、「只显示当前地图」
  过滤随旧列表一起移除（设置为旧版保留字段，设置窗口不再显示该选项）；「跳转到地图」变成
  详情面板的「在地图上定位」，「打开 Wiki」和「任务地点图」仍在详情面板。
- **剧情地图选择**：在「剧情」页点章节卡片上的「在图上显示地点」才会显示该章节的剧情地点，
  卡片高亮表示当前选择；展开章节后在目标行点「只看此处」缩小到该目标的地点，点「前往 ▸」
  也会自动选中它所在的章节与目标并跳转。选择随设置保存，重启后保持；默认不显示任何剧情地点。
- 只有「进行中」的任务才会在地图上出现：站点有该任务的真实地点时使用真实图标
  （现在是**派发该任务的商人头像**，可能是一处或多处），其余旧坐标任务仍保留商人头像回退。
  详情面板的「在地图上定位」在跳到地图前会把未开始的任务设为「进行中」；已完成的任务保持已完成，
  不会被定位操作改回进行中。
- **点击任务点只打开这个坐标的攻略图**：站点任务页的每张地点卡自带配图，构建时把
  图片编号写进对应坐标（`guidePages`），主图和悬浮小地图上的任务标记都按这份映射
  只显示该点位的图。没有映射（旧快照、只有 tarkov.dev 坐标、或本地图集与站点数量
  对不上的 7 个任务）时自动回退到该任务的全部配图，不会点了没反应。
- 每个有坐标的任务带「跳转到地图 ▸」按钮：单地图任务直接切图并对准目标；多地图任务
  （非击杀类）会弹出地图选择菜单。
- 「标记完成 / 取消」、全部 / 未完成 / 已完成筛选；已完成的任务行带「已完成」标记，「已完成」视图
  会自动跨越当前地图列出当前模式与阵营的全部完成记录，不受「只显示当前地图」影响。
- 「打开 Wiki」在浏览器打开 `https://www.eftarkov.com/task/{id}`；「任务地点图」在应用内
  的图片查看器中显示**随包内置**的标注图（286 个任务 / 1540 页，约 124 MB；同图只存一份，
  多任务共用时按内容复用），完全离线。
  与任务点点击不同，这个按钮始终打开该任务的**全部**配图。
- 小地图需先按 `Ctrl+Alt+L` 解锁（否则为鼠标穿透）才能点任务标记；点开后查看器置顶
  显示，不会被游戏窗口盖住。

### 截图定位

- 监听 `Documents\Escape from Tarkov\Screenshots`，从文件名解析 `x, y, z` 与四元数朝向。
- 在地图上画出带编号的定位点与**浅暖灰 GPS 导航箭头**（凹口尾、深描边与阴影，随朝向旋转），
  旁边有「你 x,z」坐标条；点击定位点可看文件名、时间、坐标。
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
  maps/         14 张地图 JPG + mapdata.json + layers/ + hazards.json + site-markers.json
  mapicons/     eftarkov 分类与标记实际使用的 48 个原图标
  sitemedia/    1360 张离线地点照片（WebP，最大宽 1280）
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

提交前必须全绿。`tools/check.ps1` 先运行 Python 站点资源门禁，再跑三套 C# 自检：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./tools/check.ps1
python tools/check_site_markers.py    # 单独核对分类树、图标、1360 张照片与解码
```

单独跑（需先按 `check.ps1` 的方式导出 `TEMP`/`NUGET_PACKAGES`/`DOTNET_CLI_HOME`）：

```powershell
dotnet run --project tools/datacheck  -c Release
dotnet run --project tools/logiccheck -c Release
dotnet run --project tools/shotcheck  -c Release
```

- `check_site_markers.py`：站点 sidecar 与 mapdata 的尺寸/字段一致、分类树计数、区域范围、48 图标与 1360 照片引用一一对应且全部可解码
- `datacheck`：地图几何/投影/标记/楼层/hazard/本地化一致性
- `logiccheck`：任务筛选、三态（进行中 = 地图显示）、旧进度迁移、商人头像与跳转规则
- `shotcheck`：截图文件名解析与删除行为

底图本身的覆盖率另有：`python tools/check_map_coverage.py`（14 张必须退出码 0）。

## GitHub Actions：月度数据刷新与发布

`.github/workflows/monthly-data-refresh.yml` 有两条独立链路：

1. **每月 15 日 09:00（北京时间）或手动 Run workflow**：运行
   `python tools/update_data.py --with-guides`（自带失败回滚），将快照与重建产物推到
   `data/monthly-<年>-<月>` 分支并开 PR，**不会直接改 `main`**。数据 diff 需要人工审阅后合并。
2. **数据 PR 合并进 `main` 后**：再次运行 `check.ps1`、`build.ps1`，确认发布物是真正的 NativeAOT
   （出现 `coreclr.dll` 就失败，拒绝静默回退），把最新 `v*` tag 的末位 +1 并创建 Release
   （附 `TarkovAtlas-win-x64.zip`）。

普通 push 只要提交信息不是 `data: 每月数据刷新` / `data/monthly-`（例如直接推的代码或手工数据提交），
整个工作流会显示为 **skipped**，这是预期行为；GitHub Pages 部署仍会独立运行。
工作流当前状态为 active；自检的 `check.ps1` 含站点资源、数据、逻辑、截图门禁，其中站点标记、
照片、任务点数量等是明确校验项，上游数量变化导致门禁失败时属于预期保护，需要先同步规则再重跑。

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
python tools/fetch_eftarkov.py --maps        # 只重拉 14 图 marker 像素全表 -> research/eftarkov/mapmarkers.json
python tools/fetch_eftarkov.py --guides      # 只下载攻略配图 -> Assets/guides/（增量）
python tools/site_calibrate.py               # 只重拟站点像素->游戏坐标仿射 -> research/eftarkov/pxaffine.json
```

`update_data.py` 是唯一的联网入口：`fetch_eftarkov.py` 拉任务名册（PVP+PVE 列表）、
中文目标文本、前置关系、逐目标位置卡像素、剧情，以及 14 张交互地图的 marker 全表
（`update_data.py` 默认带 `--refresh` 强制重拉，避免复用 `.tmp/eftarkov-cache/` 中过期的列表页
导致漏掉上游新任务；配图是增量下载，只补齐缺失文件）
（撤离/标注/剧情地点/任务地点像素）。任务坐标先取旧 tarkov.dev 快照里已有的（已提交
进 git），缺的由 `site_calibrate.py` 用站点像素仿射补上；只有想更新那些「站点根本没有
的几何」（Boss/出生点/雷区/楼层 + 站点没画的旧任务坐标）才加 `--td` 手动重拉
tarkov.dev。之后依次跑 `build_all.py`、下载站点新增地点照片、门禁
（`check.ps1` + `check_map_coverage.py`）。
**它从不自动提交**——跑完打印 `git diff --stat` 让人先审快照再决定提交；任何一步失败
自动把快照回滚，不留半成品。页面缓存在 `.tmp/eftarkov-cache/`，改解析器后可
`--cache-only` 离线重放。

分步执行时按依赖顺序（`build_all.py` 已经按这个顺序全跑）：

```powershell
python tools/build_assets.py    # 站点完整 SVG 底图 + maps.json 清单（需要本机 Edge/Chrome）
python tools/build_layers.py    # 站点完整不透明楼层 PNG + layers/index.json + hazards.json
python tools/boss_relocate.py   # Boss 人工修正表（幂等；重拉快照后也无需手动补跑，build_all 会自动执行）
python tools/site_calibrate.py  # 旧任务坐标仿射（站点剧情/任务锚点；地图标注不再参与自拟合）
python tools/build_data.py      # mapdata.json + markers.json + quests.json（eftarkov 文本 + td 坐标 + 站点像素）
python tools/build_story.py     # story.json
python tools/build_site_markers.py  # site-markers.json：真实分类树、剧情章节/目标链接、图标与照片引用
```

`build_site_markers.py` 会按 eftarkov 的 `story_relations` 把每个「剧情相关 - 剧情地点」标记关联到
`story.json` 的稳定章节 ID 和目标 ID（153 个剧情地点：103 个可精确到目标，其余 50 个只能到章节），
生成 `storyChapterId` / `storyObjectiveIds` 字段；剧情页据此只在用户选中章节或目标时在图上显示对应地点。

### 输入目录

```
research/
  eftarkov/     eftarkov.com 快照：任务（名称/中文目标/前置/攻略图链接/位置卡像素）、
                14 图 marker 像素全表、仿射表（均 fetch_eftarkov.py / site_calibrate.py 产物）
  api/          tarkov.dev 快照：标记数据（撤离/Boss/出生/雷区）+ 旧任务坐标（手动 --td 才重拉）
  upstream/     上游 data/maps.json（楼层与仿射来源）
  story/        剧情中文抓取（fetch_eftarkov.py 产物）+ 坐标标定表 coords.json
  eftarkov/svg/<地图 key>/  站点完整 SVG 源（每层一份；全部 14 图）
  eftarkov/locator.json    站点官方旧 locator（12 图；terminal 无）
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
- 真实分类/点位/区域/地标、分类与标记原图标、地点照片：`www.eftarkov.com`（仅个人非商业内置；权利归站点及原作者）
- UI：Avalonia、SkiaSharp、HarfBuzzSharp

> 与 Battlestate Games 无关；Escape from Tarkov 及相关素材归其权利人所有。
> **请勿商用，也请勿用于作弊、雷达或破坏公平性的用途。**

## 已知限制

- 任务库是离线快照，新版本任务需要重跑数据脚本。
- 自动选层是站点 locator 足迹/高度带的近似（AABB），不等价于站点逐点判定；
  `terminal` 没有官方 locator，沿用旧画布仿射拉伸，仅作暂定定位。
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
  Assets/mapicons/          站点分类与点位的真实图标（按引用打包）
  Assets/sitemedia/         站点地点照片（仅四根授权范围，压缩为 WebP）
  Assets/quests.json         本地化任务库
  Assets/story.json          剧情
tools/                       数据管线（Python）+ 三套自检（C#）
  build_all.py               管线入口（离线；--check 连门禁一起跑）
  update_data.py             联网更新入口（默认 eftarkov.com 主链；--td 额外重拉 tarkov.dev 标记层）
  fetch_eftarkov.py          eftarkov.com 抓取器（任务/剧情快照 + 攻略配图 + 分类标记）
  build_site_markers.py      分类剪枝、真实图标打包、标记/区域/照片引用 -> site-markers.json + mapicons/
  fetch_site_photos.py       下载被引用照片、校验、缩放并转成 WebP -> Assets/sitemedia/
  check_site_markers.py      离线校验分类树/资源引用/图像解码（已接入 check.ps1）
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
