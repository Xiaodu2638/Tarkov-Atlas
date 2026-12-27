# 第三方素材与数据声明

Tarkov Atlas 是玩家社区的非官方、非商业工具，与 Battlestate Games Limited
无隶属、背书或赞助关系。《逃离塔科夫》(Escape from Tarkov) 及其地图、名称与
游戏素材的版权归各自权利人所有。

本仓库的**代码**采用 MIT 许可（见 `LICENSE`）。下列素材与数据来自第三方，
遵循各自许可。

## 地图美术

### eftarkov.com 地图矢量图

- 来源：https://www.eftarkov.com （交互地图的完整分层 SVG；归档于
  `research/eftarkov/svg/<地图 key>/<站点楼层键>.svg`）
- 用途：全部 13 张底图 `Assets/maps/*.jpg` 及全部非地面楼层
  `Assets/maps/layers/**/*.png`。底图为完整图面 JPEG，楼层为同尺寸、完全不透明的
  整图 PNG；不再使用 tarkov.dev 瓦片、矢量底图或分组叠加层。
- 原样归档站点旧 locator 配置于 `research/eftarkov/locator.json`（12 图；
  terminal 站点未提供，其定位为按旧画布拉伸的暂定仿射，不代表站点官方校准）。
- 地图绘制的是《逃离塔科夫》中的地点，权利仍属游戏权利人；仅以个人、非商业
  用途随包分发。修改包括：将站点 SVG 按同一画布尺寸栅格化、保存为 JPEG/PNG 并
  将图层压平为不透明图。

### tarkov.dev 地图数据

- 项目：https://github.com/the-hideout/tarkov-dev
- 代码许可：MIT
- 用途：撤离点 / Boss / 出生点 / 转移点 / 埋藏点 / 物资容器等非标注地图数据
  （`research/api/maps.json` 与 `mapdata.json` 的相应字段）。不再用于底图、楼层
  图面、地标回退或地图仿射。

## 任务与剧情数据

- 任务名册、中文名称/目标、前置关系、地点攻略图：https://www.eftarkov.com/task
  → `research/eftarkov/tasks.json` → `Assets/quests.json`、`Assets/guides/`
- 任务目标坐标：https://github.com/the-hideout/tarkov-dev（MIT）
  → `research/api/tasks.json`，构建期作为坐标覆盖层合并
- 剧情中文标题与目标：https://www.eftarkov.com/storyline → `Assets/story.json`
- 任务名、目标与链接为社区维护数据，新任务可能缺失；更新方式见 README 的
  数据管线章节（`python tools/update_data.py`），不要手改 JSON。

## 头像与攻略图

- 商人 / Boss 头像：`https://www.eftarkov.com/uploads/{trader,boss}/<id>.webp`
  → `Assets/traders/*.png`、`Assets/bosses/*.png`（构建期一次性抓取，已随包内置）
- 任务地点攻略图：eftarkov.com 任务攻略页标注图（`tools/fetch_eftarkov.py --guides`
  抓取）→ `Assets/guides/<questId>/*.webp`（285 个任务随包内置，运行时不联网）

## 地图分类、真实标记与地点照片

- **分类树、点位、区域与地标文字**：来源为 eftarkov.com 交互地图页面的 marker / category 数据
  （`research/eftarkov/mapmarkers.json` 归档解析快照，由 `tools/fetch_eftarkov.py --maps` 抓取）。
  `tools/build_site_markers.py` 将其整理为随包内置的 `TarkovAtlas/Assets/maps/site-markers.json`。
  修改包括：按应用画布尺寸归一化像素坐标、按分类树深度优先排序、聚合全图静态计数；
  明确剪除名称含「玩偶」的分类整枝和「通行证文件」整枝（连同其标记、后代和空分类）后再打包。
- **真实图标**：`TarkovAtlas/Assets/mapicons/` 是站点分类 / 标记引用的原始图标文件（PNG / WebP），
  只有实际被保留数据引用的 48 个随包分发；未引用图标、剪掉的分类所用图标不包含在内。
  它们是站点 / 原作者素材，不是本仓库用程序重绘，也不自动沿用任何站点未声明的开源许可。
- **地点照片**：`TarkovAtlas/Assets/sitemedia/` 来自 `https://www.eftarkov.com/uploads/infoImg/<文件名>`
  （引用清单见 `research/eftarkov/site-photos.json`）。仅打包站点中「撤离点」「钥匙刷新点」
  「任务相关」「剧情相关」四个根分类下点 / 区域标记所引用的照片，共 1330 张；其他分类没有打包照片。
  为离线包体积，下载后校验图像、在宽度超过 1280 时等比缩小，并转码为 WebP（质量 76）；
  原始分辨率缓存不随包分发。照片的权利归站点及原作者所有，这里的转码 / 缩放不改变权利归属。
- 上述站点数据、图标、照片仅作为个人、非商业离线工具的组成部分内置，没有声称获得商业再分发授权。
  版权方如对具体内容有异议，请联系仓库维护者移除相应素材；不得将素材单独提取转售或用于不当用途。

## 图例图标

`Assets/legend/*.png` 由本机素材整理与 PIL 几何绘制生成；`hazard`、`label`
两类为程序绘制。当前真实分类与站点标记使用 `Assets/mapicons/` 的原图标，不以本节目录的回退图标冒充站点图标。

## 运行时库

- **Avalonia UI** — MIT — https://avaloniaui.net/
- **SkiaSharp** — MIT — https://github.com/mono/SkiaSharp
- **HarfBuzzSharp** — MIT — https://github.com/mono/SkiaSharp
- **ANGLE / libEGL / libGLESv2** — BSD-style — https://chromium.googlesource.com/angle/angle
