# AGENTS.md

This file provides guidance to coding agents (DSH, Claude Code, Cursor, Codex, …) when working with code in this repository.

Tarkov Atlas —— 《逃离塔科夫》离线战术地图与任务助手。Windows / Avalonia 11 / .NET 10 / NativeAOT，运行时零联网。

## 命令

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./build.ps1        # 发布到 dist/，AOT 优先、失败回退自包含
powershell -NoProfile -ExecutionPolicy Bypass -File ./tools/check.ps1  # 站点资源门禁 + 三套自检，提交前必须全绿
python tools/build_all.py            # 离线全量重建（底图/楼层/数据/剧情），加 --check 连门禁一起跑
python tools/update_data.py --with-guides  # 唯一联网入口：强制重拉 eftarkov.com -> build_all -> 补齐站点照片 -> 门禁，失败回滚快照
python tools/check_map_coverage.py   # 14 张底图覆盖率自检，必须退出码 0
```

`tools/*.py` 会自己把 `tools/pyext`、`tools/pylibs` 插到 `sys.path` 前面，用仓库内的依赖，不要往全局 pip 装。两者被 gitignore，首次或清理缓存后要补齐；`check_site_markers.py` 依赖 `tools/pyext` 里的 PIL：

```powershell
python -m pip install --target tools/pylibs requests numpy
python -m pip install --target tools/pyext pillow
```

## 硬性约束

- **不许裸跑 `dotnet build|publish|run`**：脚本把 `TEMP`/`TMP`/`NUGET_PACKAGES`/`DOTNET_CLI_HOME` 重定向进仓库（`.tmp/`、`.nuget-packages/`、`.dotnet-home/`）。必须绕过脚本时自己先导出这几个变量，并设 `AVALONIA_TELEMETRY_OPTOUT=1`（否则遥测写日志失败会让 build 以误导性的 MSB4018 崩掉）。
- **新增可序列化类型必须登记 `TarkovAtlas/AppJsonContext.cs`**：`JsonSerializerIsReflectionEnabledByDefault=false`，漏登记在 NativeAOT 下要到运行时才炸。
- **改 XAML 后要确认真的重编译了**：增量 build 可能 1 秒就报「已成功」而 XAML 没进程序集；判据是耗时明显 >5 秒，不放心就删 `TarkovAtlas/obj`、`bin` 再 build。改前先 `Copy-Item` 备份，别用编辑器批量替换（写成非 UTF-8 立刻 `AVLN1001`）。
- **改了 C# 后先重跑 `build.ps1` 再验证**：验证脚本打的是 `dist/` 里的 exe，否则测到的是旧版本。
- **`Controls/MapCanvas.cs` 是性能关键路径**：每次整帧重绘，`DrawBitmapCropped` 只把视口内源矩形交给 Skia。楼层位图必须与底图共用同一 mip 阈值，不许给它加「缩得更小时绕过 mip」的豁免——5600² 的层是 113 MB 纹理，全尺寸采样就是「非地面层平移巨卡」的根因。
- **重跑 `build_*.py` 后按字段 diff 产物**（`maps.<key>.<field>`）：曾有 12 空格的代码被 8 空格的 `for` 吞成循环体，静默清零 12 张图的 loot/caches，三套自检照样全绿。
- **任务按模式隔离，改任务代码时容易漏一处**：`quests.json` 每条带 `modes`（pvp/pve/season），进度按模式分文件；`Apply()`/`BuildMarkers()`/`TotalCount` 全部要按 `QuestService.CurrentMode` 过滤，漏一处就是「勾了 PVE 的任务显示在 PVP」。
- **三个模式名单互不包含，别把「PVP S」写成 `pvp ∪ season`**：站点 PVP / PVE / 赛季三张列表各有一批别人没有的任务（赛季名单有自己的同名变体「圣诞晚餐」，也缺约 30 条 PVP-zone 任务）。`QuestModes.Matches(Pvps)` 只认 `season` 标签；写成并集会把同一任务的 PVP 版和赛季版同时列出来（`tools/datacheck`、`tools/logiccheck` 有回归用例）。
- **阵营（BEAR/USEC）是同一份数据的第二维过滤，且每个模式各有自己的角色**：任务带 `faction`（bear/usec/空=中立），`settings.json` 存 `questFaction: {mode -> bear|usec}`。`Apply()`/`BuildMarkers()`/`TotalCount`/`CompletedCount` 全部走 `QuestService.MatchesScope()`，漏一处就是「选了 BEAR 还看得见 USEC 的枪匠-M4A1」。`CurrentFaction == ""` 表示还没问过（旧数据/headless），此时**不过滤**，这是默认行为；`QuestFaction` 里缺失的模式键正是「首次启动要弹窗问」的判据，`Normalize()` 不许给缺失模式补默认值。
- **阵营的唯一权威来源是 `research/eftarkov/task-tree.json`（`data-faction`），不是 `research/api/tasks.json`**：tarkov.dev 那份快照已冻结，缺少后来追加的约 10 条专属任务（猎虎行动 / Tigr Safari 等，导致 BEAR 也看得见），并对少数任务给了过期阵营。`build_data.py` 先读任务树，树里没有该 id 才回退到 tarkov.dev 的 `factionName`；别把优先级改回去。
- **个人状态绝不进仓库或发布包**：进度与 `settings.json` 写在 `%APPDATA%\TarkovAtlas\`；`build.ps1` 打包前会扫 `dist`，命中直接 throw。
- 地图数据以 `TarkovAtlas/Assets/maps/mapdata.json` 为准；`maps.json` 里的 affine 未经人工校正，两者不一致先查原因、不要直接覆盖。
- **站点标记按模式区分，别只改任务名单**：`research/eftarkov/mapmarkers.json` 是 PVP / PVE / 赛季三个页面按 id 合并的结果（`fetch_maps` 用 `tarkov_mode=...` Cookie 抓三份并写 `modes`），`site-markers.json` 的每个 marker 带 `modes`（pvp / pve / season）。`SiteMarkerRules.IsVisible(..., mode)` / `MatchesMode` 里 `pvps` 映射到 `season`；`MapDisplayOptions.QuestMode` 必须由主图、悬浮地图、侧栏计数一起使用。站点给某些任务点 `mode_mask=7`，但任务本身只属于一个模式，所以 `modes` 要结合 `quests.json` 的任务模式取交集——只按 `mode_mask` 会把 PVP / PVE / 赛季三个同名变体的任务点同时画出来。构建门禁 `check_site_markers.py` 有赛季专属撤离点回归样例。
- **任务看板详情面板的关闭**：`QuestBoardView` 在所属窗口的隧道阶段监听 `PointerPressed`，点详情外任意处（含其他卡片、地图、工具栏）会先 `CloseDetail()`；点击其他卡片后由 `BoardCanvas.TaskSelected` 重新打开新卡的详情。顶部「任务悬浮窗」开关 `HudCheck` / `HudAdjustButton` 依赖当前选中任务，必须从外部关闭规则中豁免，否则按下后选中被清空、按钮失效。
- **不要绕过 `update_data.py` 直接跑 `fetch_eftarkov.py --tasks`**：后者无 `--refresh` 时会命中 `.tmp/eftarkov-cache/` 的旧列表页，漏掉上游新任务。`update_data.py` 已默认强制重抓；`--with-guides` 才会增量补新任务的攻略图，站点照片与图标由它自动同步。

## 验证 UI 时的坑

- `app.manifest` 内嵌 `requireAdministrator`（全局热键需要），非交互 shell 启动 exe 会卡在 UAC。UI 验证用非提权构建：`dotnet publish TarkovAtlas\TarkovAtlas.csproj -c Release -p:ApplicationManifest= -p:PublishAot=false -o .tmp/verify/app`（`--no-incremental` 不是 publish 的合法开关，改 manifest 要先删 `TarkovAtlas/obj`），并先清掉残留实例，否则截到的是旧窗口。
- 非提权构建同样继承脚本里的环境变量：先自己导出 `TEMP`/`TMP`/`NUGET_PACKAGES`/`DOTNET_CLI_HOME`/`AVALONIA_TELEMETRY_OPTOUT`，否则 MSBuild 会去写 `%TEMP%`，在本机沙箱/受限环境下直接失败。
- **沙箱里跑 `check.ps1`/`build.ps1` 会因命名管道被拒而失败**：Roslyn 编译器服务器需要 `\\.\pipe\LOCAL\dotnet_*`，报错形如 `MSB3883 ... Access to the path '\\.\pipe\...' is denied`。这是沙箱限制，不是代码问题，用完整权限重跑同一条命令即可。
- 单实例互斥 + UIPI 会静默吞掉低权限 shell 合成的输入：已有实例在跑时新进程只会激活旧窗口；提权实例收不到低权限鼠标事件（画面零变化 ≠ 功能坏了）。判据：`Get-Process TarkovAtlas` 的 `Path` 读不到即提权实例。
- **`ImageViewerWindow` 是主窗口的 owned window，不在 UIA 根的 Children 里**：`AutomationElement.RootElement` 的 Children 找不到它。自动化验证要先用 `EnumWindows` 按 pid 取 HWND，再用 `AutomationElement.FromHandle(hwnd)` 限定子树——不做限定会把其他进程窗口里的同名文本（如别的聊天窗口的 `1 / 13`）误读成结果。

## Communication

- Reply in 简体中文. Reasoning/thinking may use any language; this concerns visible answers, not internal reasoning.

## 提交

历史用中文 conventional commits（`fix(data): …`、`docs(agents): …`）。提交身份是本地 git config 的 `Xiaodu <89345327+Xiaodu2638@users.noreply.github.com>`，别改回 `atlas@local`（GitHub 按邮箱归属，那个地址只会渲染成灰头像）。本地分支叫 `master`，GitHub 默认分支是 `main`；推送用 `git push origin HEAD:main`。GitHub 直连不通时加 `-c http.proxy=http://127.0.0.1:10808`（本机代理端口）。

## 发布（`.github/workflows/monthly-data-refresh.yml`）

三条入口，别混：

1. **每月 15 日 09:00（Asia/Shanghai，cron `0 1 15 * *` UTC）或手动 dispatch 刷新数据 → 开 PR**。CI 跑 `update_data.py --with-guides`（自带失败回滚 + 门禁），然后只把变更推到 `data/monthly-<yyyy-MM>` 分支并开 PR，**从不直接改 main**。数据 diff 由人审阅后合并。
2. **数据 PR 合进 main 后自动构建并发布**：只有 push 的 head commit 消息含 `data: 每月数据刷新` 或 `data/monthly-` 时才触发 release job（其他 push 显示 skipped 是正常）；它重跑 `tools/check.ps1`、`build.ps1`，确认产物没有 `coreclr.dll`（**拒绝 `build.ps1` 静默回退的自包含包**），再把最大 `v*` tag 末位 +1（`v1.0.0` → `v1.0.1` → …）并 `gh release create` 挂 `dist/TarkovAtlas-win-x64.zip`。
3. **`one-off-release.yml` 是手动补发**：先建好 release/tag，再 `gh workflow run one-off-release.yml -f tag=v1.10.0`；它跑同一套门禁与构建，把 zip 挂到既有 release。

注意几点，改这个 workflow 时别踩：

- **必须 `windows-latest`**：check 项目 target `net10.0-windows`，`build_assets.py` 还要本机 Edge 栅格化 SVG（缺失会明确 throw，不静默降级）。
- **`tools/pyext`、`tools/pylibs`、`tools/tile-cache` 都被 .gitignore 排除**，CI 每次要自己 `pip install --target`；瓦片缓存用 `actions/cache` 兜住（缺失会现场下载 tarkov.dev 瓦片，该端点间歇 422）。
- **PowerShell 的 `if (<native cmd>)` 判断的是输出不是退出码**。`git diff --quiet` 无输出会让 `if` 永远为假——必须写成 `git diff --quiet; if ($LASTEXITCODE -eq 0)`。
- **不能用 here-string**：`@"…"@` 的结束符必须在行首，缩进后会整段解析失败；多行文本用数组 `-join "`n"`。
- tag 排序要用 `[version]` 比较，否则 `v1.0.10` 会排在 `v1.0.9` 前面。
