#!/usr/bin/env python3
"""Single source of truth for eftarkov artwork and the layers the app exposes.

Floors are ordered for display with the base (outdoor / site floor "1") first.
"floor" is the upstream SVG floor key, never an array index.
"""
from __future__ import annotations

MAPS = [
    "ground-zero", "customs", "factory", "woods", "interchange", "shoreline",
    "reserve", "the-lab", "lighthouse", "streets-of-tarkov", "the-labyrinth",
    "terminal", "icebreaker", "end-of-the-line",
]

SITE_IDS = {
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

# name, subtitle, difficulty, players, raid minutes, description (sidebar order).
META = {
    "ground-zero": ("零号区域", "新手区域 · 高密度任务", "低", "10–12", 20, "塔科夫市郊的封锁区，低等级玩家的任务起点，也常有老玩家进入刷任务。"),
    "customs": ("海关", "工业区 · 经典战场", "中", "10–12", 35, "塔科夫最具代表性的地图，宿舍、红厂房与加油站构成主要交火区。"),
    "factory": ("工厂", "室内近战 · 快节奏", "高", "4–6", 20, "狭小多层工业厂房，近距离交火和 Boss Tagilla 的主场。"),
    "woods": ("森林", "开阔林地 · 远距离", "中", "10–14", 40, "视野开阔的森林与伐木场，适合狙击，也容易遭遇 Shturman。"),
    "interchange": ("立交桥", "超级商场 · 室内搜刮", "中", "10–14", 40, "ULTRA 购物中心与地下停车场，室内近战和电力开关是核心机制。"),
    "shoreline": ("海岸线", "度假村 · 多区域", "中", "10–13", 40, "从村庄、码头到气象站和疗养院，跨度极大，任务线密集。"),
    "reserve": ("储备站", "军事基地 · 地下 bunker", "高", "9–12", 40, "废弃军事基地，地上地下多层结构，Raider 与 Glukhar 出没。"),
    "the-lab": ("实验室", "高危室内 · 需要门卡", "极高", "6–10", 35, "TerraGroup 地下研究设施，Raider 密集，入场成本和风险都很高。"),
    "lighthouse": ("灯塔", "海岸长图 · 水电站", "高", "9–12", 40, "狭长的海岸地图，Rogues 驻守豪宅，Zryachiy 守着灯塔新区半岛。"),
    "streets-of-tarkov": ("塔科夫街区", "城市巷战 · 超大地图", "高", "12–16", 40, "塔科夫市中心街区，建筑密集、任务极多，是后期主要战场。"),
    "the-labyrinth": ("迷宫", "地下迷宫 · 高危", "极高", "?–?", 30, "塔科夫下方的古老迷宫，陷阱、Boss 与高价值战利品并存。"),
    "terminal": ("航站楼", "机场终端 · 新区域", "高", "?–?", 40, "塔科夫国际机场航站楼及周边区域，最新加入的战术地图之一。"),
    "icebreaker": ("破冰船", "极地船只 · 多层室内", "极高", "?–?", 35, "冰封海域中的巨型破冰船，多层船舱与狭窄通道构成垂直战场。"),
    "end-of-the-line": ("末路", "废弃车站 · 六层立体战场", "极高", "4–8", 40, "末路是一座纵深六层的地下设施，从车站、通道延伸至 TerraGroup 层、生活层、医疗层与上层。"),
}

# (site floor key, old/app display name, is_base). Base is always first.
_LAYERS = {
    "ground-zero": [("1", "Ground", True), ("2", "2nd Floor", False), ("3", "3rd Floor", False), ("-1", "Garage", False)],
    "customs": [("1", "Ground", True), ("2", "2nd Floor", False), ("3", "3rd Floor", False), ("-1", "Underground", False)],
    "factory": [("1", "Ground Floor", True), ("2", "2nd Floor", False), ("3", "3rd Floor", False), ("-1", "Tunnels", False)],
    "woods": [("1", "Ground", True), ("-1", "地下1层", False)],
    "interchange": [("1", "Ground Floor", True), ("2", "2nd Floor", False), ("3", "3rd Floor", False)],
    "shoreline": [("1", "Ground", True), ("2", "2nd Floor", False), ("3", "3rd Floor", False), ("-1", "Underground", False)],
    "reserve": [("1", "Ground", True), ("2", "2nd Floor", False), ("3", "3rd Floor", False), ("4", "4th Floor", False), ("5", "5th Floor", False), ("-1", "Bunkers", False)],
    "the-lab": [("1", "First Level", True), ("2", "Second Level", False), ("-1", "Technical", False)],
    "lighthouse": [("1", "Ground", True), ("-2", "地下2层", False), ("-1", "地下1层", False), ("2", "2层", False), ("3", "3层", False)],
    "streets-of-tarkov": [("1", "Ground", True), ("2", "2nd Floor", False), ("3", "3rd Floor", False), ("4", "4th Floor", False), ("5", "5th Floor", False), ("-1", "Underground", False)],
    "the-labyrinth": [("1", "底层", True)],
    "terminal": [("1", "底层", True)],
    # Keep all 17 existing logical levels. Shared site artwork deliberately is
    # not deduplicated: changing that list is a product decision.
    "icebreaker": [("1", "Deck", True), ("1", "Infirmary", False), ("2", "Helipad", False), ("3", "Gym/Canteen", False), ("4", "Accommodation (lower)", False), ("5", "Accommodation (mid)", False), ("6", "Accommodation (upper)", False), ("7", "Officers' Deck", False), ("8", "Stairs (blocked)", False), ("9", "Bridge", False), ("10", "Bridge Roof", False), ("-4", "Control Room", False), ("-3", "Engine Room", False), ("-3", "Engine Room (upper)", False), ("-2", "Fuel Pumps (lower)", False), ("-2", "Fuel Pumps", False), ("-1", "Storage/Security", False)],
    "end-of-the-line": [("101", "车站", True), ("102", "通道", False), ("103", "TerraGroup 层", False), ("104", "生活层", False), ("105", "医疗层", False), ("106", "上层", False)],
}


def layers(key: str) -> list[tuple[str, str, bool]]:
    """(site floor key, display name, is_base), site artwork checked separately."""
    return list(_LAYERS[key])
