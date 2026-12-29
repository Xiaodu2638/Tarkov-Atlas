#!/usr/bin/env python3
"""Rebuild the Tarkov Atlas data bundle (map metadata, markers, quests).

Inputs (all committed, this script never touches the network):
  research/eftarkov/tasks.json   authoritative task roster: Chinese titles,
                                 objectives, prerequisites, maps, trader ids
  research/api/                  tarkov.dev snapshots - marker geometry
                                 (extracts/bosses/spawns/hazards), floor tables,
                                 and the *coordinate overlay* for task objectives
  TarkovAtlas/Assets/maps/maps.json  manifest from build_assets.py

Produces:
  TarkovAtlas/Assets/maps/mapdata.json   maps + affine + labels + markers
  TarkovAtlas/Assets/maps/markers.json   per-map marker points
  TarkovAtlas/Assets/quests.json         tasks with objective coords

Task ids are the same BSG ids on both sites, so the eftarkov roster and the
tarkov.dev overlay join directly on id; objective coordinates are matched per
objective (see align_objectives). Base JPGs come from build_assets.py in the
official in-game orientation; this script only reads their size and the
manifest affine, never rotates them.
"""
from __future__ import annotations

import json
import math
import pathlib
import re
import shutil
import sys

ROOT = pathlib.Path(__file__).resolve().parents[1]
RES = ROOT / "research"
ASSETS = ROOT / "TarkovAtlas" / "Assets"
MAPS = ASSETS / "maps"
TRADERS = ASSETS / "traders"

# tarkov.dev coordinates and site marker pixels are independent measurements.
# 30 m covers ~94% of the validated pairs; farther than that, attaching a card's
# pictures would be a guess, so those points keep no page mapping.
GUIDE_MATCH_METERS = 30.0

# pyext holds the working Pillow build; pylibs only contains an empty stub.
sys.path.insert(0, str(ROOT / "tools" / "pyext"))
sys.path.insert(0, str(ROOT / "tools" / "pylibs"))
sys.path.insert(0, str(ROOT / "tools"))
from PIL import Image  # noqa: E402
import site_geo as geo  # noqa: E402

# Interactive-map key -> API map id (regular game mode)
KEY_TO_ID = {
    "ground-zero": "653e6760052c01c1c805532f",
    "customs": "56f40101d2720b2a4d8b45d6",
    "factory": "55f2d3fd4bdc2d5f408b4567",
    "woods": "5704e3c2d2720bac5b8b4567",
    "interchange": "5714dbc024597771384a510d",
    "shoreline": "5704e554d2720bac5b8b456e",
    "reserve": "5704e5fad2720bc05b8b4567",
    "the-lab": "5b0fc42d86f7744a585f9105",
    "lighthouse": "5704e4dad2720bb55b8b4567",
    "streets-of-tarkov": "5714dc692459777137212e12",
    "the-labyrinth": "6733700029c367a3d40b02af",
    "terminal": "65cc8f81a9aac3e77d0cfd3e",
    "icebreaker": "69af492a4819ea4ba10a69c5",
    "end-of-the-line": "6abfb97d7cf98258c40ebf11",
}

# English display names for the interactive map keys
META_EN = {
    "ground-zero": "Ground Zero", "customs": "Customs", "factory": "Factory",
    "woods": "Woods", "interchange": "Interchange", "shoreline": "Shoreline",
    "reserve": "Reserve", "the-lab": "The Lab", "lighthouse": "Lighthouse",
    "streets-of-tarkov": "Streets of Tarkov", "the-labyrinth": "The Labyrinth",
    "terminal": "Terminal", "icebreaker": "Icebreaker",
    "end-of-the-line": "End of the Line",
}

# Chinese meta (official map name comes from the zh translation table)
META = {
    "ground-zero": ("中心区", "新手区域 · 高密度任务", "低", "城市封锁区，1–20 级任务的主要舞台。"),
    "customs": ("海关", "工业区 · 经典战场", "中", "宿舍、红厂房与加油站构成主要交火区。"),
    "factory": ("工厂", "室内近战 · 快节奏", "高", "多层工业厂房，Tagilla 的主场。"),
    "woods": ("森林", "开阔林地 · 远距离", "中", "伐木场与开阔林地，Shturman 出没。"),
    "interchange": ("立交桥", "超级商场 · 室内搜刮", "中", "ULTRA 商场与地下车库，电力开关是核心机制。"),
    "shoreline": ("海岸线", "度假村 · 多区域", "中", "村庄、码头、气象站与疗养院，跨度极大。"),
    "reserve": ("储备站", "军事基地 · 地下掩体", "高", "废弃军事基地，Raider 与 Glukhar 出没。"),
    "the-lab": ("实验室", "高危室内 · 需要门卡", "极高", "TerraGroup 地下研究设施，入场成本高。"),
    "lighthouse": ("灯塔", "海岸长图 · 豪宅据点", "高", "狭长海岸地图，Rogues 驻守豪宅，Zryachiy 守着灯塔新区半岛。"),
    "streets-of-tarkov": ("塔科夫街区", "城市巷战 · 超大地图", "高", "市中心街区，任务密集，后期主战场。"),
    "the-labyrinth": ("迷宫", "地下迷宫 · 高危", "极高", "古老迷宫，陷阱与高价值战利品并存。"),
    "terminal": ("码头", "港口终端 · 新区域", "高", "港口终端站及周边区域。"),
    "icebreaker": ("破冰船", "极地船只 · 多层室内", "极高", "冰封海域的巨型破冰船，垂直战场。"),
    "end-of-the-line": ("末路", "废弃车站 · 六层立体战场", "极高", "末路是一座纵深六层的地下设施，从车站、通道延伸至 TerraGroup 层、生活层、医疗层与上层。"),
}

# Landmark label translations (community/official Chinese usage)
LABEL_ZH = {
    "Big Red": "红厂房", "Dorms": "宿舍", "New Gas": "新加油站", "Old Gas": "老加油站",
    "Fortress": "堡垒", "Crackhouse": "毒品屋", "Streamer House": "USEC 仓库",
    "Main Bridge": "主桥", "Sniper Hill": "狙击山", "Storage": "仓库区",
    "Trailer Park": "拖车停车场", "Junk Bridge": "废弃桥", "Repair Shop": "修理厂",
    "Sniper Ridge": "狙击岭", "Old Construction": "旧工地", "Skeleton": "骨架楼",
    "Warehouse 3": "3号仓库", "Warehouse 4": "4号仓库", "Warehouse 7": "7号仓库",
    "Warehouse 17": "17号仓库", "Depot": "仓库", "Military Checkpoint": "军事检查站",
    "Bus Station": "公交站", "Powerline Tower": "电塔",
    "Sawmill": "伐木场", "Scav Town": "Scav 镇", "Old Sawmill": "老伐木场",
    "Cultist Village": "邪教徒村", "USEC Camp": "USEC 营地", "Military Camp": "医疗营地",
    "Medical Camp": "医疗营地", "Military Camp (Woods)": "医疗营地",
    "Scav Camp": "Scav 营地", "Bandit Camp": "匪徒营地",
    "Ponds": "池塘", "Crash Site": "坠机点", "Checkpoint": "检查站", "Shack": "小屋",
    "Lumber": "木材堆", "Cabins": "木屋", "Bus Stop": "公交站", "Jaeger's Camp": "猎人之营地",
    "Sniper Rock": "狙击岩", "Convoy": "车队",
    "Power Station": "发电站", "Go Kart": "卡丁车场", "Four Camp": "四号营地",
    "Cargo Containers": "货运集装箱", "Wall Break": "围墙缺口", "Ramps": "坡道",
    "Oli Tower": "OLI 塔", "Idea Tower": "IDEA 塔", "Scav Camp": "Scav 营地",
    "Highway Construction": "公路施工区", "IDEA": "IDEA", "Goshan": "Goshan", "OLI": "OLI",
    "Nortex": "Nortex", "TRend": "TRend", "Mode7": "Mode7", "TTS": "TTS",
    "Book Store": "书店", "Dino Clothes": "恐龙服装店", "EMERCOM": "EMERCOM",
    "Kostin": "Kostin", "Bizarro": "Bizarro", "Spiel": "Spiel", "Voyage": "Voyage",
    "Viking": "Viking", "Mantis": "Mantis", "German": "German", "The National": "The National",
    "Brutal": "Brutal", "Kiba": "Kiba 武器店", "Pretty Lights": "Pretty Lights",
    "Telespot": "Telespot", "Revis": "Revis", "ADIK": "ADIK", "Generic": "Generic",
    "Top Brand": "Top Brand", "Sports": "Sports", "Yushka": "Yushka",
    "Rasmussen": "Rasmussen", "Avokado": "Avokado", "Boots 4 Life": "Boots 4 Life",
    "Texho": "Texho", "Dom": "Dom", "Father & Sons": "父子店", "Tarkovstar": "Tarkovstar",
    "Eastland": "Eastland", "Arena": "Arena", "Intourist": "Intourist",
    "Burger Spot": "汉堡店", "FCK": "FCK", "McDaniels": "McDaniels", "Tarducks": "Tarducks",
    "Coffee Joy": "Coffee Joy", "Jacob & Jacob": "Jacob & Jacob",
    "Sushi Huyushi": "Sushi Huyushi", "Underway": "Underway", "Burger House": "Burger House",
    "Philly Cute": "Philly Cute", "Tarbank": "Tarbank", "School": "学校",
    "Vet Clinic": "宠物诊所", "Hive": "Hive", "Family Market": "家庭超市",
    "Marked Hotel": "标记酒店", "South Hotel": "南部酒店", "Abandon Factory": "废弃工厂",
    "Diner": "餐馆", "Primorskij 49": "滨海街 49 号", "Prestigio Cafe": "Prestigio 咖啡",
    "Bilbo Coffee": "Bilbo 咖啡", "Kilmov Shopping Mall": "Klimov 商场", "Beluga": "Beluga 餐厅",
    "Cardinal Apartments": "Cardinal 公寓", "Construction": "工地", "Lexos": "Lexos 车行",
    "Sparja Grocery": "Sparja 超市", "Cinema": "电影院", "Shestyorochka": "六号超市",
    "Pinewood Hotel": "Pinewood 酒店", "Teppakot / Koener": "Teppakot / Koener",
    "Concordia": "Concordia 公寓", "Cardinal Bank": "Cardinal 银行", "LERM Expo": "LERM 展馆",
    "Sparja Express": "Sparja 便利店", "Post Office": "邮局", "Pharmacy 1": "药房 1",
    "Pharmacy 2": "药房 2", "Pharmacy 3": "药房 3", "Office": "办公室",
    "Corner Restaurant": "街角餐厅", "Zmejskij Alley": "Zmejskij 巷",
    "Kilmov St.": "Klimov 街", "Primorsky Ave.": "滨海大道", "Nikitskaya St.": "Nikitskaya 街",
    "Verhnyaya St.": "Verhnyaya 街", "Malevecha St.": "Malevecha 街",
    "Chekannaya St.": "Chekannaya 街", "Nizhnyaya St.": "Nizhnyaya 街",
    "Razvedchikov St.": "Razvedchikov 街", "Kamchatskaya St.": "Kamchatskaya 街",
    "Primorskij": "滨海街",
    "Train Yard": "火车站场", "Drug Lab": "毒品实验室", "Water Treatment": "水处理厂",
    "Plant 1": "1号厂区", "Plant 2": "2号厂区", "Plant 3": "3号厂区", "Pipes": "管道区",
    "Gunner Nest": "机枪塔", "Island": "小岛", "Cabins": "木屋", "Cottages": "小别墅",
    "Convenience": "便利店", "Red Brick": "红砖楼", "Hillside": "山坡", "Boathouses": "船屋",
    "Dead Tree": "枯树", "Pikes Peak Resort": "派克峰度假村", "Grand Chalet": "大木屋",
    "Tennis Court": "网球场", "Lightkeeper Island": "灯塔新区",
    "Parking": "停车场", "Vestibules #1": "1号门厅", "Vestibules #2": "2号门厅",
    "Main Working Area": "主工作区", "Negotiation Room": "谈判室", "Infirmary Lvl 1": "医务室 1F",
    "Infirmary Lvl 2": "医务室 2F", "Test Room": "测试室", "Server Room": "服务器房",
    "Warehouse Tunnels": "仓库隧道", "Warehouse": "仓库", "Warehouse Gate": "仓库大门",
    "Lecture Hall": "讲堂", "Recreation Area": "休息区", "Gym": "健身房",
    "Men's Locker Room": "男更衣室", "Women's Locker Room": "女更衣室",
    "Boiler Room": "锅炉房", "Security Barracks": "安保营房", "Reception": "接待处",
    "Administrative Office": "行政办公室", "Security Office": "安保办公室",
    "Security #1": "安保室 1", "Security #2": "安保室 2", "Conference Room": "会议室",
    "Cafeteria": "食堂", "Offices #1": "办公室 1", "Offices #2": "办公室 2",
    "Sterile Laboratory": "无菌实验室", "Control Room": "控制室",
    "Corridor To Building #2": "通往 2 号楼走廊", "K Buildings": "K 楼群",
    "White Queen": "白后", "White Pawn": "白兵", "Black Bishop": "黑象",
    "White Bishop": "白象", "White King": "白王", "Black Knight": "黑马", "White Knight": "白马",
    "White Rook": "白车", "Black Pawn": "黑兵", "Train Station": "火车站",
    "Barracks": "兵营", "E1 Bunkers": "E1 掩体", "E2 Bunkers": "E2 掩体",
    "Garage": "车库", "Mechanic": "机械师", "Gas Station": "加油站",
    "Shipping Yard": "货运场", "Dome": "圆顶", "Tarmac": "停机坪",
    "Office Building": "办公楼", "Main Office": "主办公室", "Breach Room": "突破房",
    "Locked Office": "上锁办公室", "North Stairs": "北楼梯", "South Stairs": "南楼梯",
    "Sky Bridge": "空中连廊", "Connector": "连接通道", "Locker Rooms": "更衣室",
    "Sinks": "水池", "Hole": "破洞", "Platform": "站台", "Servers": "服务器",
    "Med Tent": "医疗帐篷", "Silos": "筒仓", "Heli Crash": "直升机残骸", "Pit": "深坑",
    "Underground Stash": "地下藏匿点", "Scav Bunker": "Scav 掩体",
    "Blue Containers": "蓝色集装箱", "Wood Room": "木材间", "Glass Hall": "玻璃大厅",
    "Boilers": "锅炉区", "Pumping Station": "泵站", "East Halls": "东大厅",
    "Forklifts": "叉车区", "Rafters": "横梁区",
    "TerraGroup": "TerraGroup", "Skyside": "Skyside", "Fusion": "Fusion",
    "Empire": "Empire", "Capital Insight": "Capital Insight", "Nakatani": "Nakatani",
    "Elemental Global": "Elemental Global", "Oasis": "Oasis", "ASAP Winery": "ASAP 酒庄",
    "GAGRIN Hotel": "Gagarin 酒店", "M Showroom": "M 展厅", "Science Office": "科研办公室",
    "Scav Farm": "Scav 农场", "West Wing": "西楼", "East Wing": "东楼", "Admin": "行政楼",
    "Northwest Scav Bunker": "西北 Scav 掩体", "Lumber Mill": "伐木场",
    # generic geographic / landmark words remaining in the manifest
    "Bunker": "掩体", "Crane": "吊车", "Fashion Store": "服装店", "Figaro": "Figaro 餐厅",
    "Garage A": "A 区车库", "Garage B": "B 区车库", "Garage C": "C 区车库",
    "Garage D": "D 区车库", "K1": "K1 楼", "K2": "K2 楼", "K3": "K3 楼",
    "K4": "K4 楼", "K5": "K5 楼", "K6": "K6 楼", "Papillon": "Papillon 商店",
    "Pier": "码头", "Radio Tower": "无线电塔", "Resort": "疗养院",
    "SARA": "SARA 商店", "Scav Island": "Scav 岛", "Shiccos": "Shiccos 商店",
    "Swamp": "沼泽", "TECHLIGHT": "TECHLIGHT 商店", "Tank Bridge": "坦克桥",
    "Urban Clothes": "Urban 服装店", "Village": "村庄", "Weather Station": "气象站",
}

def merge_shared_extracts(extracts, tol=8.0):
    """Collapse PMC/SCAV extract pairs that are the *same* gate into one
    faction="shared" pin. Same gate = same display name reported within `tol`
    metres: the snapshot lists both sides of a two-sided exit separately
    (ex_customs_pmc_crossroads / ex_customs_scav_crossroads, 0.2 m apart).

    Differently named pairs are NOT merged even when their coordinates are
    close (ZB-1011 vs 工厂远角, 拖车停车场 vs 拖车停车场工人棚屋,
    宿舍载具撤离点 vs 老路大门): those are distinct exits that happen to
    stand next to each other, and the two sides hold different points."""
    mergeable = {"pmc", "scav"}
    out, used = [], set()
    for i, a in enumerate(extracts):
        if i in used:
            continue
        if a.get("faction") not in mergeable:
            out.append(a)
            continue
        partner = None
        for j in range(i + 1, len(extracts)):
            b = extracts[j]
            if j in used or b.get("faction") not in mergeable:
                continue
            if b["faction"] == a["faction"] or b["name"] != a["name"]:
                continue
            if math.hypot(a["x"] - b["x"], a["z"] - b["z"]) <= tol:
                partner = j
                break
        if partner is None:
            out.append(a)
            continue
        b = extracts[partner]
        used.add(partner)
        out.append({
            "name": a["name"],
            "en": a["en"],
            "faction": "shared",
            "x": round((a["x"] + b["x"]) / 2, 2),
            "z": round((a["z"] + b["z"]) / 2, 2),
        })
    return out


# Extract display names, keyed by the API's extract id (or its English name when
# the id is human-readable). The zh table (maps.zh.json) is machine translated:
# it renders "ex_customs_scav_medgate" as 17号仓库 (that is the warehouse *17*
# label next door, not the gate), leaves "ex_customs_scav_crossroads" in English
# while its PMC twin reads 十字路口, and still lists RUAF Roadblock for PMCs even
# though the game retired that PMC exit. Machine output can't be patched upstream,
# so the names players actually see are pinned here. Values are the in-game
# Chinese strings; anything not listed falls back to maps_zh -> raw name.
EXTRACT_ZH = {
    # customs
    "ex_customs_scav_medgate": "医疗楼外大门",
    "ex_customs_scav_crossroads": "十字路口",
    "ex_customs_pmc_crossroads": "十字路口",
    "RUAF Roadblock": "RUAF 路障",
    "RUAF Roadblock_scav": "RUAF 路障",
    # The API ids say "milbase" (the old, pre-rework Customs layout), but the
    # in-game string, and the map the exit actually leads to, is 储备站.
    "ex_customs_pmc_rail_milbase": "通往储备站的铁路",
    "ex_customs_scav_rail_milbase": "通往储备站的铁路",
    "ex_customs_pmc_zb1011": "ZB-1011",
    "ex_customs_pmc_zb1013": "ZB-1013",
    # woods
    "RUAF Gate": "RUAF 大门",
    # end-of-the-line: names confirmed by the interactive site's exit labels
    # and their independently calibrated positions (six-layer artwork).
    "eol_water_exit": "被淹的地下室",
    "secret_note_povod": "引路人之路",
    # reserve / others keep their official alphanumeric names
    "EXFIL_Bunker_D2": "D-2",
    "ZB-014": "ZB-014",
    "ZB-016": "ZB-016",
}

# PMC exits the game has retired but the frozen tarkov.dev snapshot still lists.
# Keyed per map, matched by English name. Removed here rather than in the JSON so
# the next snapshot rebuild doesn't resurrect them.
EXTRACT_RETIRED = {
    "customs": {"RUAF Roadblock"},
    # tarkov.dev 仍把工厂的 "Gate 2"（x 44.89 / z -53.48，东侧大厅外侧）当成 PMC
    # 撤离点，但游戏里没有这个撤离点：按两次 O 的列表里只有 0号门 / 3号门 /
    # 庭院大门 / 医疗帐篷大门 / 地下室 / 走私者小道 / 监控地堡大门 / 办公室窗户。
    # eftarkov.com 的工厂标注里「2号门」只是厂房的一道门（category 地图标注），
    # 从来不是撤离点——tarkov.dev 这条是把门当出口的陈旧数据。
    # 旁证：tarkov.help 与 thetarkovhandbook 的工厂撤离点表都没有 Gate 2，
    # tarkov.aquapado 也明确注明"去掉 1.0 改版前已消失的"（PMC 只剩 4 个）。
    "factory": {"Gate 2"},
    # 海岸线北岸崖顶只有一个撤离点「攀岩者之路」（Climber's Trail，需红叛军
    # 冰镐 + 伞绳）。tarkov.dev 把它的旧版 ID 一并留着，于是同一点在 5-18 m
    # 内画了三个菱形：
    #   RedRebel_alp (-214.3, -361.8) / Alpinist (-196.1, -360.0) / Rock Passage (-200.8, -358.3)
    # 用户 2026-12-12 按两次 O 的 PMC 撤离点列表核对：崖顶只有
    # 「攀岩者之路」一个，Alpinist（峭壁斜坡）与 Rock Passage（岩石通道）
    # 都是改版前残留。eftarkov 的标定快照在同一带也只标了一个
    # 「攀岩者之路」(-205.0, -353.7)，可作旁证。
    # CCP Temporary（临时指挥所）同理：用户 PMC 撤离点列表里没有它；
    # consolepcgaming 2026-10-25 的全地图撤离点表也没有这一项。
    # 注意「铁路桥」(Road_at_railbridge) 是另一个点，用户确认保留。
    "shoreline": {"Alpinist", "Rock Passage", "CCP Temporary"},
    # 塔科夫街区 Scav 的「墓穴入口」(scav_e2) 与「地下室入口」(scav_e6) 是
    # tarkov.dev 里同一个撤离点的两条记录，坐标逐位相同 (-249.01, 243.8)、
    # 阵营都是 scav，中文译名却不同，于是地图上同一位置叠出两行字。
    # 游戏里只有一个 Scav 专属撤离点 "Entrance to Catacombs"（墓穴入口），
    # 数据站 Scav 撤离点表（Tarkov Handbook / Norvinsk 等）也只有这一个，
    # 没有独立的「地下室入口」——那是旧译名/旧 ID 残留。
    # 按 en 名称删掉 scav_e6，保留墓穴入口；ef tarkov 标定快照同样只标了
    # 「墓穴入口」一个点，可作旁证。注意「走私者地下室入口」是另一个点，保留。
    "streets-of-tarkov": {"scav_e6"},
}

# Trader display names. The API only exposes object ids, and the translator table
# keys nicknames as "<id> Nickname", which is what used to leak hex ids into the UI.
TRADER_ZH = {
    "prapor": ("Prapor", "大老板"),
    "therapist": ("Therapist", "医生"),
    "fence": ("Fence", "商人"),
    "skier": ("Skier", "滑雪者"),
    "peacekeeper": ("Peacekeeper", "和平卫士"),
    "mechanic": ("Mechanic", "机械师"),
    "ragman": ("Ragman", "拾荒者"),
    "jaeger": ("Jaeger", "猎人"),
    "lightkeeper": ("Lightkeeper", "灯塔守护者"),
    "ref": ("Ref", "裁判"),
    "btr-driver": ("BTR Driver", "BTR 司机"),
    "radio-station": ("Radio Station", "无线电台"),
    "taran": ("Taran", "塔兰"),
    "mr-kerman": ("Mr. Kerman", "克尔曼先生"),
    "voevoda": ("Voevoda", "沃耶沃达"),
    "survivor": ("Survivor", "幸存者"),
}

# Boss / hostile-group display names, keyed by the API's "mob" identifier.
# The API leaves normalizedName empty for bosses, which is why every marker used
# to fall back to the literal string "Boss".
BOSS_ZH = {
    "bossBully": "Reshala",
    "bossKilla": "Killa",
    "bossTagilla": "Tagilla",
    "bossTagillaAgro": "Tagilla",
    "bossKojaniy": "Shturman",
    "bossZryachiy": "Zryachiy",
    "bossSanitar": "Sanitar",
    "bossGluhar": "Glukhar",
    "bossKolontay": "Kollontay",
    "bossPartisan": "Partisan",
    "bossBoar": "Kaban",
    "bossKnight": "三狗",
    "bossWedge": "Wedge",
    "bossPovadyr": "Povodyr",
    "followerPovadyr": "Povodyr 护卫",
    "bossWedgeLab": "Wedge",
    "sectantPriest": "邪教徒祭司",
    "blackDivision": "黑色军团",
    "pmcBotBlackDiv": "黑色军团",
    "bossBullyBlackDiv": "黑色军团",
    "PmcBot": "掠夺者",
    # ex-USEC units are rogues (游荡者), not "流氓" and not a USEC boss.
    # Lighthouse runs exUsecFree; Icebreaker runs ExUsec.
    "exUsecFree": "游荡者",
    "ExUsec": "游荡者",
    "Sentry": "狙击手",
    "vsRF": "俄军",
    "vsRFSniper": "俄军狙击手",
    "raider": "Raider",
    "rogue": "Rogue",
    "cultist-priest": "邪教徒祭司",
}

# The API lists one boss object per spawn variant, sometimes five times for the
# same mob (Lighthouse rogues, Reserve raiders, Icebreaker boarding party). They
# are merged into one marker per mob below; without this the map stack showed
# duplicate entries at the same spot (and Lighthouse read as a "USEC" boss).
#
# Some upstream spawnLocation tables also mix zones that are not inside the
# named boss area. The curated case is Shturman: eftarkov's Shturman marker
# calibrates to just north of the Sawmill label, and Shturman patrols that one
# compound. The upstream ZoneWoodCutter table also lists points 170-210 m to
# the south-east (USEC Camp / Scav Town side) which are not his spawn, so the
# keep-radius is tightened to 120 m.
BOSS_ZONE_FILTER = {
    "woods": {"bossKojaniy": (10.0, -3.0, 120.0)},
    # Lighthouse rogues camp at Pike Peaks chalet / Big Cabin / Tennis Court
    # (user-verified 2026-10-31). Upstream Zone_Chalet/Zone_Rocks still mix in
    # the pre-1.1.5 Water Treatment cluster and 6 points on the Zryachiy
    # peninsula (new town) - those are his cultist guards, not rogues.
    "lighthouse": {"exUsecFree": (-60.0, 40.0, 220.0)},
}

# Maps where only some boss entries are meaningful. Terminal is a "any boss may
# spawn randomly" map: the upstream table pins scattered vsRF/vsRFSniper points
# and a batch of placeholder records (spawnChance .2 on an empty Zone2ScavPort29)
# for Sanitar/Glukhar/Killa/Reshala/Tagilla - none of those are fixed spawns.
# Only the Black Division patrol positions are real data there (user decision
# 2026-11-01), so every other mob is dropped for this map.
BOSS_MOB_ALLOW = {
    "terminal": {"blackDivision"},
}


def IsHexId(value: str) -> bool:
    return len(value) == 24 and all(c in "0123456789abcdefABCDEF" for c in value)


def ZhTaskText(table: dict, en: str) -> str:
    return (table.get(en) or "").replace(" description", "").strip() or en


def _norm_text(s: str) -> str:
    return re.sub(r"[^0-9a-z\u4e00-\u9fff]+", "", (s or "").lower())


# The site renders one relation card per linked task and prefixes the link text
# with its state inside parentheses. Two vocabularies show up in the same
# snapshot: the card <i> body carries the Chinese state ("完成"/"激活"/"失败")
# while the anchor text carries the transition ("接受"/"冲突"). Both mean "this
# task is a prerequisite", so the tuple only has to keep the *shape* of the
# relation; the old filter compared against "complete"/"active" and therefore
# matched nothing at all (measured: 430 links, 0 kept).
_PREREQ_CONFLICT = "冲突"
_PREREQ_DROP = {"失败"}


def prerequisites_of(eq: dict) -> list[str]:
    """Prerequisite task ids for one eftarkov task record.

    Links flagged as a conflicting alternative (「冲突」) are deliberately
    dropped: they are mutually exclusive branches, not gates on this task.
    """
    ids: list[str] = []
    for p in eq.get("prerequisites") or []:
        pid = (p.get("id") or "").strip()
        if not IsHexId(pid):
            continue
        status = (p.get("status") or "").strip()
        label = re.match(r"^\((.*?)\)", p.get("name") or "")
        mark = status or (label.group(1).strip() if label else "")
        if mark in _PREREQ_DROP or mark == _PREREQ_CONFLICT:
            continue
        if pid not in ids:
            ids.append(pid)
    return ids


def td_points(td: dict) -> list:
    """[(map_id, x, z)] for one tarkov.dev objective: zones first, then
    findQuestItem possibleLocations (the overlay's two point sources)."""
    pts = []
    for z in td.get("zones", []) or []:
        pos = z.get("position") or {}
        if z.get("map") and "x" in pos:
            pts.append((z["map"], pos["x"], pos.get("z", 0)))
    for loc in td.get("possibleLocations", []) or []:
        if not loc.get("map"):
            continue
        for pos in loc.get("positions", []) or []:
            if "x" in pos:
                pts.append((loc["map"], pos["x"], pos.get("z", 0)))
    return pts


def align_objectives(ef_objectives: list[str], td_objs: list[dict],
                     td_zh_descs: list[str]) -> dict[int, int]:
    """Match eftarkov objective texts to tarkov.dev objectives (positional when
    the counts agree, greedy text similarity otherwise), so the coordinate
    overlay survives hand-in/optional rows that only one side lists.
    Returns {ef_index: td_index}."""
    n = len(ef_objectives)
    if not n or not td_objs:
        return {}
    if len(td_objs) == n:
        return dict(enumerate(range(n)))
    out: dict[int, int] = {}
    used: set[int] = set()
    for i, et in enumerate(ef_objectives):
        ne = _norm_text(et)
        if not ne:
            continue
        best, bi = 0.6, -1
        for j in range(len(td_objs)):
            if j in used:
                continue
            nt = _norm_text(td_zh_descs[j])
            if not nt:
                continue
            if ne == nt:
                s = 1.0
            elif ne in nt or nt in ne:
                s = 0.9
            else:
                s = len(set(ne) & set(nt)) / max(len(set(ne)), len(set(nt)))
            if s > best:
                best, bi = s, j
        if bi >= 0:
            used.add(bi)
            out[i] = bi
    return out


def load(name: str):
    """Read one tarkov.dev API snapshot from research/api/."""
    return json.loads((RES / "api" / name).read_text(encoding="utf-8"))["data"]


# eftarkov.com marker category whose labels replace the tarkov.dev landmark
# table. The site's own map page lists it as 「地图标注」 with a per-marker floor;
# those are the labels players see on eftarkov.com, so ours come from the same
# snapshot instead of the stale tarkov.dev SVG list.
SITE_LABEL_CATEGORY = "地图标注"
SITE_LABEL_SIZE = 90.0


def site_labels(key: str, site: dict | None, entry: dict,
                layers: list[dict]) -> list[dict]:
    """Every eftarkov 「地图标注」, in site edit order, on its original floor.

    The raw site pixels are rescaled to the app's normalised canvas and kept
    as Px/Py for pixel-exact placement. X/Z are the legacy locator's inverse
    at that same canvas point. There is deliberately no tarkov.dev fallback:
    an empty site table (the Labyrinth) stays empty.
    """
    if not site:
        return []
    dims = {str(f.get("key")): (f.get("width"), f.get("height"))
            for f in site.get("floors") or []}
    width, height = float(entry["width"]), float(entry["height"])
    c = {
        "xFromX": entry["affine"][0], "xFromZ": entry["affine"][1], "originX": entry["affine"][2],
        "yFromX": entry["affine"][3], "yFromZ": entry["affine"][4], "originY": entry["affine"][5],
        "correctionPoints": entry.get("correctionPoints") or [],
        "correctionPower": entry.get("correctionPower"),
        "correctionRadius": entry.get("correctionRadius"),
    }
    floor_matches: dict[str, list[int]] = {}
    for i, layer in enumerate(layers):
        floor_matches.setdefault(str(layer.get("floorKey")), []).append(i)
    out: list[dict] = []
    for mk in site.get("markers", []):
        if mk.get("category") != SITE_LABEL_CATEGORY:
            continue
        title = (mk.get("title") or "").strip()
        f = str(mk.get("floor"))
        if not title or mk.get("x") is None or mk.get("y") is None:
            continue
        fw, fh = dims.get(f, (width, height))
        if not fw or not fh:
            continue
        px = float(mk["x"]) * width / float(fw)
        py = float(mk["y"]) * height / float(fh)
        xz = geo.map_to_world(c, px, py)
        item = {
            "x": round(xz[0], 3) if xz else 0.0,
            "z": round(xz[1], 3) if xz else 0.0,
            "px": round(px, 3),
            "py": round(py, 3),
            "floorKey": f,
            "text": title,
            "en": "",
            "size": SITE_LABEL_SIZE,
        }
        matches = floor_matches.get(f, [])
        if len(matches) == 1:
            item["floor"] = matches[0]
        out.append(item)
    return out


def main() -> None:
    for d in (MAPS, TRADERS):
        d.mkdir(parents=True, exist_ok=True)

    manifest = json.loads((MAPS / "maps.json").read_text(encoding="utf-8"))
    # eftarkov.com map-marker snapshot: the sole source of 「地图标注」.
    ef_markers_path = RES / "eftarkov" / "mapmarkers.json"
    ef_markers = json.loads(ef_markers_path.read_text(encoding="utf-8")) if ef_markers_path.is_file() else None
    api_root = load("maps.json")
    api_maps = api_root["maps"]
    maps_zh = load("maps.zh.json")
    api_tasks = load("tasks.json")["tasks"]
    tasks_zh = load("tasks.zh.json")
    traders = load("traders.json")
    loot_containers = api_root.get("lootContainers") or {}
    # The frozen GraphQL task snapshot predates End of the Line. Keep its
    # still-valid objectives, and merge only the *new-map* zones from the
    # regular JSON API using objective identity (not translated descriptions
    # that are still placeholders upstream).
    eol_task_zones = json.loads(
        (RES / "eftarkov" / "end-of-the-line-tasks.json").read_text(encoding="utf-8")
    )["tasks"]
    eol_task_zones = {t["id"]: t for t in eol_task_zones}

    def eol_extra_points(td_obj: dict, task_id: str) -> list:
        """New-map zones keyed by the objective's stable API identity."""
        out = []
        for obj in (eol_task_zones.get(task_id) or {}).get("objectives", []):
            if obj.get("id") != td_obj.get("id"):
                continue
            for z in obj.get("zones", []) or []:
                pos = z.get("position") or {}
                if z.get("map") and "x" in pos:
                    out.append((z["map"], pos["x"], pos.get("z", 0)))
        return out

    id_to_key = {v: k for k, v in KEY_TO_ID.items()}

    # ---- trader avatars -------------------------------------------------
    trader_meta = []
    for tid, tr in traders.items():
        if not isinstance(tr, dict):
            continue
        slug = tr.get("normalizedName") or tid
        # Prefer the curated table: the API only gives object ids, and the
        # translator table keys nicknames as "<id> Nickname" (which used to leak
        # raw hex ids into the sidebar).
        if slug in TRADER_ZH:
            english_name, zh_name = TRADER_ZH[slug]
        else:
            raw = (tr.get("name") or "").replace(" Nickname", "").strip()
            english_name = raw if raw and not IsHexId(raw) else slug.replace("-", " ").title()
            fallback = (tasks_zh.get(tid + " Nickname") or tasks_zh.get(tid) or "")
            zh_name = fallback.replace(" Nickname", "").strip() or english_name
        target = TRADERS / f"{slug}.png"
        if not target.exists():
            # Avatars were once fetched from assets.tarkov.dev / eftarkov here;
            # the pipeline is fully offline now, so a missing PNG stays missing
            # and the app falls back to a colour dot for that trader.
            print(f"  avatar missing {slug}: not bundled, no download")
        trader_meta.append({"id": tid, "slug": slug,
                            "name": english_name, "nameZh": zh_name})

    # ---- maps ----------------------------------------------------------
    # Extra hand-curated points of interest (currently the Labyrinth puzzle
    # items, which the API does not expose as a marker category).
    poi_path = ROOT / "tools" / "poi.json"
    pois = json.loads(poi_path.read_text(encoding="utf-8")) if poi_path.exists() else {}

    # BTR stops the tarkov.dev API does not expose for every map (the
    # Lighthouse btrStops list is empty upstream). Hand-curated, same pattern
    # as poi.json above.
    btr_path = ROOT / "tools" / "btr.json"
    btr_extra = json.loads(btr_path.read_text(encoding="utf-8")) if btr_path.exists() else {}

    out_maps = []
    for entry in manifest["maps"]:
        key = entry["key"]
        mid = KEY_TO_ID.get(key)
        api = api_maps.get(mid) if mid else None
        if api is None and key == "end-of-the-line":
            # The frozen legacy GraphQL snapshot predates this map. Consume
            # the trimmed regular JSON API record instead (same positions,
            # factions, categories and raid metadata; no hand-made pins).
            api = json.loads((RES / "eftarkov" / "end-of-the-line-api.json").read_text(encoding="utf-8"))["map"]
        img_path = MAPS / entry["image"]
        with Image.open(img_path) as im:
            w, h = im.size
        aff = entry["affine"]

        name_zh = META.get(key, (key, "", "", ""))[0]
        if mid and (maps_zh.get(mid + " Name")):
            name_zh = maps_zh[mid + " Name"]
        name_en = META_EN.get(key, key)

        # Landmark labels: the site's 「地图标注」 only, with raw site pixels
        # rescaled onto this canvas. No fallback to the old tarkov.dev list.
        layers_path = MAPS / "layers" / "index.json"
        layer_index = json.loads(layers_path.read_text(encoding="utf-8")) if layers_path.is_file() else {}
        map_layers = layer_index.get(key) or []
        labels = site_labels(key, (ef_markers or {}).get(key), entry, map_layers)
        print(f"    labels {key}: eftarkov 地图标注 ({len(labels)})", flush=True)

        extracts, bosses, spawns, transits, loot = [], [], [], [], []
        btrs = []
        caches = []
        if api:
            bx0, bz0, bx1, bz1 = (entry["bounds"] if "bounds" in entry else (0, 0, 0, 0))

            def inside(p: dict) -> bool:
                return bx0 - 60 <= p.get("x", 1e18) <= bx1 + 60 and bz0 - 60 <= p.get("z", 1e18) <= bz1 + 60

            for e in api.get("extracts", []):
                pos = e["position"]
                # The API files a few Woods extracts under Ground Zero too; drop
                # anything that does not actually fall inside this map's artwork.
                if not inside(pos):
                    continue
                if e["name"] in EXTRACT_RETIRED.get(key, ()):
                    continue
                zh_name = EXTRACT_ZH.get(e["name"]) or maps_zh.get(e["name"], e["name"])
                extracts.append({
                    "name": zh_name, "en": e["name"], "faction": e.get("faction", "pmc"),
                    "x": pos["x"], "z": pos["z"],
                })
            for b in api.get("bosses", []):
                mob = b.get("mob") or ""
                allow = BOSS_MOB_ALLOW.get(key)
                if allow is not None and mob not in allow:
                    continue
                positions = []
                for loc in b.get("spawnLocations", []):
                    for p in loc.get("positions", []):
                        x, z = p["x"], p["z"]
                        zone = BOSS_ZONE_FILTER.get(key, {}).get(mob)
                        if zone and math.hypot(x - zone[0], z - zone[1]) > zone[2]:
                            continue
                        positions.append((x, z))
                if not positions:
                    continue

                chance = b.get("spawnChance", 0) or 0
                merged = next((x for x in bosses if x["mob"] == mob), None)
                if merged is None:
                    merged = {
                        "name": BOSS_ZH.get(mob)
                                or BOSS_ZH.get((b.get("normalizedName") or "").lower())
                                or mob
                                or "Boss",
                        "mob": mob,
                        "chance": chance,
                        "points": [],
                    }
                    bosses.append(merged)
                else:
                    merged["chance"] = max(merged["chance"], chance)

                seen = {(round(p["x"], 1), round(p["z"], 1)) for p in merged["points"]}
                for x, z in positions:
                    dedupe = (round(x, 1), round(z, 1))
                    if dedupe in seen:
                        continue
                    seen.add(dedupe)
                    merged["points"].append({"x": x, "z": z})

            for s in api.get("spawns", []):
                pos = s.get("position") or {}
                if "x" not in pos:
                    continue
                # The API's spawn list is the whole insertion-point pool. Points
                # flagged "player" still include the scav-side set (a scav-mode
                # player can start there, and AI scav/boss share the positions) -
                # that is ~half the pool and painted bot nests as if they were
                # PMC spawns. Keep strict PMC points only: category "player" and
                # sides pmc/all, never scav.
                cats = s.get("categories") or []
                sides = s.get("sides") or []
                if "player" not in cats or "scav" in sides:
                    continue
                spawns.append({"x": pos["x"], "z": pos["z"], "y": pos["y"], "side": "pmc"})
            for t in api.get("transits", []):
                pos = t.get("position") or {}
                if "x" not in pos:
                    continue
                dest = id_to_key.get(t.get("map", ""), "")
                transits.append({"x": pos["x"], "z": pos["z"], "dest": dest})

            for s in api.get("btrStops", []) or []:
                if "x" not in s:
                    continue
                raw_name = s.get("name") or ""
                btrs.append({"x": s["x"], "z": s["z"],
                             "name": maps_zh.get(raw_name, raw_name)})

            # Buried caches: the lootContainer table lists every loose container
            # on the map, so keep only the two the game actually buries. The
            # entry id is looked up in the global lootContainers definition table.
            # Every other lootable container becomes a categorised loot spot
            # (weapon boxes, safes, jackets, drawers, med cases, ...) which the
            # legend exposes as its own toggle group.
            for item in api.get("lootContainers", []) or []:
                pos = item.get("position") or {}
                if "x" not in pos:
                    continue
                cid = item.get("lootContainer") or ""
                definition = loot_containers.get(cid) or {}
                kind = (definition.get("normalizedName") or "").lower()
                if not kind:
                    continue
                if kind in ("buried-barrel-cache", "ground-cache"):
                    caches.append({"x": pos["x"], "z": pos["z"], "y": pos["y"], "kind": kind})
                else:
                    loot.append({"x": pos["x"], "z": pos["z"], "y": pos["y"], "kind": kind})

        # Hand table (upstream btrStops is empty for the Lighthouse). Entries
        # only land where the API has nothing nearby, so an upstream addition
        # is never shadowed by a stale pin.
        for extra in btr_extra.get(key, []):
            if any(abs(b["x"] - extra["x"]) < 25 and abs(b["z"] - extra["z"]) < 25 for b in btrs):
                continue
            btrs.append({"x": extra["x"], "z": extra["z"], "name": extra["name"]})

        meta = META.get(key, (key, "", "", ""))
        players = api.get("players") if api else entry.get("players", "")

        # A marker a little outside the artwork (Gate_o sits ~1.5 m past the
        # south edge) still belongs to this map: clamp it onto the border so it
        # stays visible. Anything far outside belongs to another zone and would
        # render as a dot floating in the black margin, so drop it.
        ia, ib = aff[4], -aff[1]
        ic = aff[1] * aff[5] - aff[4] * aff[2]
        id_, ie = -aff[3], aff[0]
        iff = aff[3] * aff[2] - aff[0] * aff[5]
        det = aff[0] * aff[4] - aff[1] * aff[3]

        def place(p: dict) -> dict | None:
            if abs(det) < 1e-12:
                return p
            px = aff[0] * p["x"] + aff[1] * p["z"] + aff[2]
            py = aff[3] * p["x"] + aff[4] * p["z"] + aff[5]
            cx = min(max(px, 0), w - 2)
            cy = min(max(py, 0), h - 2)
            if math.hypot(px - cx, py - cy) > 160:
                return None
            if (cx, cy) == (px, py):
                return p
            gx = (ia * cx + ib * cy + ic) / det
            gz = (id_ * cx + ie * cy + iff) / det
            return {**p, "x": gx, "z": gz}

        dropped = 0
        keep_extracts = []
        for e in extracts:
            placed = place(e)
            if placed is None:
                dropped += 1
            else:
                keep_extracts.append(placed)
        extracts = keep_extracts

        # An exit usable by both sides is one physical gate; the snapshot lists
        # it twice (ex_customs_pmc_crossroads + ex_customs_scav_crossroads at the
        # same metres), which drew two overlapping diamonds. Collapse each
        # PMC/SCAV pair into one "shared" pin. Different names on the same gate
        # (ZB-1011 vs 工厂远角) keep both, joined, so nothing is lost.
        extracts = merge_shared_extracts(extracts)

        keep_spawns = []
        for s in spawns:
            placed = place(s)
            if placed is None:
                dropped += 1
            else:
                keep_spawns.append(placed)
        spawns = keep_spawns

        for bz in bosses:
            keep_points = []
            for p in bz["points"]:
                placed = place(p)
                if placed is None:
                    dropped += 1
                else:
                    keep_points.append(placed)
            bz["points"] = keep_points
        bosses = [b for b in bosses if b["points"]]
        if dropped:
            print(f"    dropped {dropped} off-art marker(s) for {key}", flush=True)

        # Keep only loot spots that actually fall on the artwork.
        keep_loot = []
        for item in loot:
            placed = place(item)
            if placed is not None:
                keep_loot.append(placed)

        out_maps.append({
            "key": key,
            "name": name_zh,
            "nameEn": name_en or entry.get("nameEn") or (api or {}).get("name", ""),
            "subtitle": meta[1],
            "description": meta[3],
            "difficulty": meta[2],
            "players": players or "—",
            "raidMinutes": (api or {}).get("raidDuration") or entry.get("raidMinutes", 0),
            "image": entry["image"],
            "width": w,
            "height": h,
            "affine": aff,
            "correctionPoints": entry.get("correctionPoints") or [],
            "correctionPower": entry.get("correctionPower"),
            "correctionRadius": entry.get("correctionRadius"),
            "bounds": entry["bounds"],
            "content": entry.get("content") or [],
            "labels": labels,
            "extracts": extracts,
            "bosses": bosses,
            "spawns": spawns,
            "transits": transits,
            "btrs": btrs,
            "caches": caches,
            "loot": keep_loot,
            "pois": pois.get(key, []),
            "source": entry.get("source", ""),
            "order": entry["order"],
        })

    # ---- tasks ---------------------------------------------------------
    # Authoritative roster/text: research/eftarkov/tasks.json (the site this app
    # links to). Task ids are the same BSG ids on both sites, so the tarkov.dev
    # snapshot is only a *coordinate overlay* - it has no Chinese text authority.
    ef_path = RES / "eftarkov" / "tasks.json"
    if not ef_path.is_file():
        raise SystemExit("missing research/eftarkov/tasks.json - run: python tools/fetch_eftarkov.py --tasks")
    ef_tasks = json.loads(ef_path.read_text(encoding="utf-8"))["tasks"]
    # Faction (BEAR/USEC exclusivity) is NOT on the task pages: only the site's
    # task tree carries it (data-faction + "USEC 专属任务"). The frozen tarkov.dev
    # snapshot used to be the only source, but it predates ~10 exclusives
    # (猎虎行动 Tigr Safari among them) and marks the other faction 17/17 from
    # an older game version. Read the tree first, fall back to tarkov.dev for
    # tasks the tree does not list.
    ef_tree_path = RES / "eftarkov" / "task-tree.json"
    ef_faction: dict[str, str] = {}
    if ef_tree_path.is_file():
        ef_tree = json.loads(ef_tree_path.read_text(encoding="utf-8"))
        for t in ef_tree.get("tasks") or []:
            side = {"BEAR": "bear", "USEC": "usec"}.get((t.get("faction") or "").strip().upper(), "")
            if side and t.get("id"):
                ef_faction[t["id"]] = side
    if not any(v == "bear" for v in ef_faction.values()):
        print("warning: task-tree.json has no BEAR-tagged tasks; "
              "faction falls back to the tarkov.dev snapshot")
    zh_map_to_key = {zh_name: key for key, (zh_name, *_rest) in META.items()}

    # Site pixel -> game overlay (tools/site_calibrate.py): provides objective
    # coordinates for tasks the tarkov.dev snapshot does not cover (the 2026
    # halloween / PVE-zone batch). Maps/floors whose fit missed the leave-one-out
    # bar are absent from pxaffine.json, so those tasks simply stay pin-less
    # (宁可不标，也不编坐标). Same BSG id space as td, keyed by our map key.
    pxa_path = RES / "eftarkov" / "pxaffine.json"
    pxa = json.loads(pxa_path.read_text(encoding="utf-8"))["maps"] if pxa_path.is_file() else {}
    map_bounds = {m["key"]: m.get("bounds") for m in out_maps}

    # Guide pages now live in a content-addressed store (guides/_blobs + index.json);
    # the per-task folder layout is gone. Read the index when present, and only
    # fall back to folders for a pre-refactor checkout.
    guide_index_path = ASSETS / "guides" / "index.json"
    guide_pages_by_quest: dict[str, set[int]] = {}
    if guide_index_path.is_file():
        raw_index = json.loads(guide_index_path.read_text(encoding="utf-8")).get("pages") or {}
        for key in raw_index:
            qid, _, page = key.rpartition("/")
            if qid and page.isdigit():
                guide_pages_by_quest.setdefault(qid, set()).add(int(page))

    def local_guide_pages(quest_id: str, site_count: int) -> set[int]:
        """Page numbers safe to attach to this quest's location cards.

        The site gallery order is the bundled page order. If the bundled set has
        a different count or a gap, the two can no longer be matched
        positionally; return empty so the app falls back to the whole gallery
        rather than showing the wrong location picture. This guards the handful
        of quests whose local dump is newer/larger than the site.
        """
        if site_count <= 0:
            return set()

        if guide_pages_by_quest:
            pages = guide_pages_by_quest.get(quest_id, set())
        else:
            folder = ASSETS / "guides" / quest_id
            if not folder.is_dir():
                return set()
            pages = set()
            for f in folder.glob("*.webp"):
                if not f.stem.isdigit():
                    return set()
                pages.add(int(f.stem))

        if len(pages) != site_count or pages != set(range(site_count)):
            return set()
        return set(range(site_count))

    def card_affines(card: dict) -> list[dict]:
        """Transforms that can place this card's pixels in game space.

        For coordinates only a transform validated for this exact floor is
        trusted (see site_calibrate.py): an unknown floor yields no pin rather
        than a guessed one. For *page matching* the same map's other transforms
        are allowed as candidates, because the site relabels decks over time -
        Streets' current cards say floor 1 while only "2" was ever fitted, yet
        they land within ~1.5 m of the validated tarkov.dev pins.
        """
        entry = pxa.get(id_to_key.get(card.get("map", ""), "") or "")
        if not entry:
            return []
        exact = entry.get(str(card.get("floor"))) or entry.get("*")
        if exact:
            return [exact]
        return [aff for key, aff in entry.items() if key != "stats"]

    def project(aff: dict, card: dict) -> tuple[float, float]:
        return (aff["a"] * card["x"] + aff["b"] * card["y"] + aff["c"],
                aff["d"] * card["x"] + aff["e"] * card["y"] + aff["f"])

    def site_points(eq: dict, allowed_pages: set[int]) -> dict[int, list]:
        """{objective index (1-based card obj): [(mapKey, x, z, pages)]} from the
        task's site location cards, filtered to maps/floors with a validated
        transform and points inside the map bounds. pages are the card's own
        guide-image indexes, already checked against the local bundle."""
        pts: dict[int, list] = {}
        for card in eq.get("locations") or []:
            mkey = id_to_key.get(card.get("map", ""))
            entry = pxa.get(mkey or "")
            if not entry:
                continue
            aff = entry.get(str(card.get("floor"))) or entry.get("*")
            if not aff:
                continue
            gx, gz = project(aff, card)
            b = map_bounds.get(mkey)
            if b and not (b[0] - 40 <= gx <= b[2] + 40 and b[1] - 40 <= gz <= b[3] + 40):
                continue
            pages = tuple(sorted({
                int(p) for p in card.get("images") or []
                if isinstance(p, int) and p in allowed_pages
            }))
            pts.setdefault(int(card.get("obj", 1)), []).append(
                (mkey, round(gx, 2), round(gz, 2), pages))
        return pts

    def guide_cards(eq: dict, allowed_pages: set[int]) -> list[tuple]:
        """[(mapKey, [(x, z) candidate], pages)] for page matching only.

        Kept apart from site_points so a card whose floor never got a
        validated transform can still lend its pictures without inventing a
        coordinate that the map would then draw.
        """
        cards = []
        if not allowed_pages:
            return cards
        for card in eq.get("locations") or []:
            mkey = id_to_key.get(card.get("map", ""))
            affs = card_affines(card)
            if not mkey or not affs:
                continue
            pages = tuple(sorted({
                int(p) for p in card.get("images") or []
                if isinstance(p, int) and p in allowed_pages
            }))
            if not pages:
                continue
            cards.append((mkey, [project(aff, card) for aff in affs], pages))
        return cards

    def card_pages_by_objective(eq: dict, allowed_pages: set[int]) -> dict[int, dict[str, tuple]]:
        """{site objective (1-based): {mapKey: pages}} straight from the cards.

        The distance matching above needs a validated pixel transform, which
        some maps never get (Reserve currently has none), so their cards could
        not lend pictures at all and every pin on that map fell back to the
        whole album. A card already says which objective it belongs to, so the
        index is authoritative on its own - no coordinate has to be invented.
        """
        out: dict[int, dict[str, tuple]] = {}
        if not allowed_pages:
            return out
        for card in eq.get("locations") or []:
            mkey = id_to_key.get(card.get("map", ""))
            pages = tuple(sorted({
                int(p) for p in card.get("images") or []
                if isinstance(p, int) and p in allowed_pages
            }))
            obj = card.get("obj")
            if not mkey or not pages or not isinstance(obj, int):
                continue
            out.setdefault(obj, {}).setdefault(mkey, pages)
        return out

    out_tasks = []
    for eq in ef_tasks:
        # Coordinate overlay from the (stale) tarkov.dev snapshot, same id space.
        tdq = api_tasks.get(eq["id"]) or {}
        td_objs = tdq.get("objectives") or []
        td_descs = [ZhTaskText(tasks_zh, o.get("description", "")) for o in td_objs]

        match_index = align_objectives(eq["objectives"], td_objs, td_descs)

        objectives = []
        maps_touched: list[str] = []
        used_td: set[int] = set()

        def add_zones(pts, otype, text, keyed=False, match_pages=False, objective=None):
            zs = []
            for pt in pts:
                if len(pt) >= 4:
                    mkey_or_id, x, z, pages = pt
                else:
                    mkey_or_id, x, z = pt
                    pages = ()
                mkey = mkey_or_id if keyed else id_to_key.get(mkey_or_id)
                if not mkey:
                    continue
                if match_pages:
                    pages = nearest_site_pages(mkey, x, z, objective)
                zone = {"map": mkey, "x": x, "z": z}
                if pages:
                    zone["guidePages"] = list(pages)
                zs.append(zone)
                if mkey not in maps_touched:
                    maps_touched.append(mkey)
            if zs:
                objectives.append({"text": text, "type": otype, "zones": zs})
            return bool(zs)

        allowed_pages = local_guide_pages(eq["id"], len(eq.get("guideImages") or []))
        site = site_points(eq, allowed_pages)
        guide = guide_cards(eq, allowed_pages)
        by_obj = card_pages_by_objective(eq, allowed_pages)

        def nearest_site_pages(mkey, x, z, objective=None):
            """Pages of the closest same-map card, if it is within tolerance."""
            best = None
            best_d2 = GUIDE_MATCH_METERS * GUIDE_MATCH_METERS
            for card_mkey, points, pages in guide:
                if card_mkey != mkey:
                    continue
                for cx, cz in points:
                    dx = cx - x
                    dz = cz - z
                    d2 = dx * dx + dz * dz
                    if d2 < best_d2:
                        best_d2 = d2
                        best = pages
            if best:
                return best
            # No card matched by distance (that map has no validated pixel
            # transform at all). The objective's own card is still the right
            # answer, and it cannot be confused with a neighbour's.
            if objective is not None:
                return (by_obj.get(objective) or {}).get(mkey, ())
            return ()

        for i, text in enumerate(eq["objectives"]):
            # Only objectives with coordinates become pins. tarkov.dev first
            # (validated for a year); where it has nothing for this objective,
            # fall back to the site location card for that same objective index.
            j = match_index.get(i)
            td_here = (td_points(td_objs[j]) + eol_extra_points(td_objs[j], eq["id"])) if j is not None else []
            if j is not None and td_here:
                used_td.add(j)
                # The site card for this objective is 1-based; pass it so a map
                # without a validated transform can still resolve its pictures.
                add_zones(td_here, td_objs[j].get("type", ""), text,
                          match_pages=True, objective=i + 1)
                continue
            sp = site.get(i + 1)      # site cards are 1-based
            if sp:
                add_zones(sp, "", text, keyed=True, objective=i + 1)
        # Tarkov.dev objectives that carry zones but matched no eftarkov text
        # (eftarkov merges/splits some hand-ins): keep them with the td Chinese
        # description so map pins never regress.
        for j, td in enumerate(td_objs):
            td_here = td_points(td) + eol_extra_points(td, eq["id"])
            if j in used_td or not td_here:
                continue
            add_zones(td_here, td.get("type", ""), td_descs[j], match_pages=True)

        map_keys = list(maps_touched)
        for zh_name in eq.get("maps") or []:
            mkey = zh_map_to_key.get(zh_name)
            if mkey and mkey not in map_keys:
                map_keys.append(mkey)

        out_tasks.append({
            "id": eq["id"],
            "name": eq["name"],
            "nameEn": eq["nameEn"],
            "trader": eq["trader"],
            "level": eq.get("level", 0),
            "wiki": eq.get("source", ""),
            "maps": map_keys,
            "modes": eq.get("modes") or ["pvp"],
            # PMC 阵营：BEAR / USEC 各有一批专属任务（枪匠-AKM vs 枪匠-M4A1、
            # 纺织业、人靠衣装、猎人之路-管理者、猎虎行动 ...）。以站点任务树为
            # 准（data-faction）；tarkov.dev 旧快照缺了约 10 条后来追加的专属
            # 任务，又对少数任务给了过期阵营，只在树里没有该 id 时兜底。
            # 两边都没有 = 中立，两侧都可见。
            "faction": ef_faction.get(eq["id"]) or {
                "BEAR": "bear", "USEC": "usec"}.get(
                (tdq.get("factionName") or "").strip().upper(), ""),
            "prerequisites": prerequisites_of(eq),
            "objectives": objectives,
        })

    guide_zones = 0
    total_zones = 0
    guide_tasks = 0
    for task in out_tasks:
        task_has_pages = False
        for objective in task["objectives"]:
            for zone in objective["zones"]:
                total_zones += 1
                if zone.get("guidePages"):
                    guide_zones += 1
                    task_has_pages = True
        if task_has_pages:
            guide_tasks += 1
    print(f"[build_data] guide pages: {guide_zones}/{total_zones} zones, "
          f"{guide_tasks}/{len(out_tasks)} tasks", flush=True)
    if guide_zones == 0:
        raise SystemExit("no zone carries guidePages - refresh tasks.json "
                         "(per-card images missing?)")

    # 与 fetch_eftarkov 同理：站点有同名任务（「新起点」有 11 个），只按 name
    # 排序时并列项顺序由上游输入顺序决定，重跑会产生纯顺序抖动。用 id 做次级键。
    out_tasks.sort(key=lambda t: (t["name"], t.get("id", "")))

    # Raid-mode roster sanity: PVE and PVP each own ~30 tasks the other lacks,
    # and the season list overlaps both without being a superset (it has its
    # own ~15 variants and lacks ~30 PVP-zone ones). A snapshot that lost the
    # tags would silently show every task in every mode.
    mode_counts = {m: sum(1 for t in out_tasks if m in t["modes"])
                   for m in ("pvp", "pve", "season")}
    print("modes: " + "  ".join(f"{m}={n}" for m, n in mode_counts.items()))
    if not (mode_counts["pvp"] and mode_counts["pve"] and mode_counts["season"]):
        raise SystemExit("one of the pvp/pve/season mode lists is empty")
    season_ids = {t["id"] for t in out_tasks if "season" in t["modes"]}
    pvp_ids = {t["id"] for t in out_tasks if "pvp" in t["modes"]}
    print(f"season vs pvp: shared={len(season_ids & pvp_ids)} "
          f"pvp-only={len(pvp_ids - season_ids)} season-only={len(season_ids - pvp_ids)}")
    if not (pvp_ids - season_ids) and not (season_ids - pvp_ids):
        print("warning: 赛季与 PVP 名单完全相同，可能上游把模式丢了")

    # Faction sanity: BEAR and USEC each own a small exclusive batch (~22/23)
    # and everything else is neutral. A snapshot that lost factionName would
    # silently make the whole roster look neutral, i.e. the app's faction filter
    # would do nothing at all - the same failure mode the mode tags above guard.
    faction_counts = {f: sum(1 for t in out_tasks if t["faction"] == f)
                      for f in ("bear", "usec")}
    print("factions: " + "  ".join(f"{f}={n}" for f, n in faction_counts.items())
          + f"  neutral={sum(1 for t in out_tasks if not t['faction'])}")
    if not faction_counts["bear"] or not faction_counts["usec"]:
        raise SystemExit("no task carries a BEAR/USEC tag - the tarkov.dev "
                         "snapshot lost factionName (re-pull research/api/tasks.json)")

    # Markers live in their own file so rebaking mapdata (artwork metadata) never
    # touches task/POI points, mirroring the toolbox's split of 底图 vs 任务点位.
    markers = {m["key"]: {
        "extracts": m["extracts"],
        "bosses": m["bosses"],
        "spawns": m["spawns"],
        "transits": m["transits"],
        "btrs": m["btrs"],
        "caches": m["caches"],
        "loot": m["loot"],
        "pois": m["pois"],
    } for m in out_maps}
    # newline="" keeps LF on Windows so rebuilds don't churn every line of the
    # generated JSON (git strips CRLF on commit, hiding the real diff).
    (MAPS / "markers.json").write_text(
        json.dumps({"generatedAt": "2026-10-27", "maps": markers}, ensure_ascii=False, indent=1),
        encoding="utf-8", newline="")

    (MAPS / "mapdata.json").write_text(
        json.dumps({"generatedAt": "2026-10-27", "maps": out_maps, "traders": trader_meta},
                   ensure_ascii=False, indent=1), encoding="utf-8", newline="")
    (ASSETS / "quests.json").write_text(
        json.dumps({"generatedAt": "2026-11-01",
                    "source": "eftarkov.com tasks + tarkov.dev coordinate overlay",
                    "quests": out_tasks}, ensure_ascii=False, indent=1), encoding="utf-8", newline="")
    print(f"maps={len(out_maps)} tasks={len(out_tasks)} traders={len(trader_meta)}")


if __name__ == "__main__":
    main()
