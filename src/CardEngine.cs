// CardEngine.cs —— 卡包数据与卡组界面
// ┌────────────────────────────────────────────────────────────────┐
// │ 目录（区域顺序固定，找东西先看这里）                              │
// │   1. WanderCard      卡数据模型（植物/耐久/自定义价冷/描述）      │
// │   2. WanderBag       卡包存档（WanderCards.txt 读写/发卡/提交）   │
// │   3. PlantTraits     特性表（WanderPlantTraits.txt：价/冷/夜雪/品质）│
// │   4. CoffeeDiscount  咖啡豆撤加价记录                            │
// │   5. 卡面绑定三件套   CardBinding / CardSlotIndex / CardIdentity   │
// │   6. CardPricing     定价（基础价 + 夜雪加价 + 咖啡减免）          │
// │   7. CardRarity      品质底色                                   │
// │   8. CardSettlement  耐久结算                                   │
// │   9. CardTooltipBehaviour 悬停提示                              │
// │  10. Harmony 补丁     建组 → 卡面属性 → 悬停 → 进/出槽 →         │
// │                       卡池屏蔽 → 重选按钮隐藏 → 咖啡豆            │
// └────────────────────────────────────────────────────────────────┘
// 调用链：WanderBag.Load → SeedLibrary_AddOurGroup_Patch 建「流浪卡包」分组
//         → CardCustomStats_Patch 定价 → SlotCard_Add_Patch 记录 SlotIdx/SlotCards
//         → Plugin.CheckClear 结算扣耐久 → WanderBag.PurgeBroken。
// 红线：
//   · 耐久只存 WanderBag，完全不碰游戏侧 Durability（碰了会被游戏按"剩余种植次数"收卡）。
//   · 解析结果不回写 WanderCard（否则一次解析就把"用表"语义固化进存档）。
//   · 加卡只标脏，进下一关 Commit 才落盘（防选完卡强退白嫖）；扣耐久立刻落盘（防强退躲耐久）。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Wander
{
    // ======================================================================
    // 1. WanderCard —— 卡数据模型
    // ======================================================================

    /// <summary>一张卡：植物 + 耐久 + 可选的自定义价/冷却/描述。</summary>
    internal sealed class WanderCard
    {
        public long Id;
        public PlantType Type;
        public int Durability;
        public int MaxDurability;
        public int Cost = -1;        // -1 = 用特性表；>=0 自定义（0 = 免费）
        public float Cooldown = -1f; // -1 = 用特性表
        public string Info = "";
        public bool Initial;         // 初始队伍发放（含兜底队伍）标记；其他途径默认 false

        public string ToLine() =>
            $"{Id}|{(int)Type}|{Durability}|{MaxDurability}|{Cost}|{Cooldown:0.##}|{Info}|{(Initial ? 1 : 0)}";

        public static WanderCard Parse(string line)
        {
            var p = line.Split('|');
            if (p.Length < 4) return null;
            if (!long.TryParse(p[0], out long id)) return null;
            if (!int.TryParse(p[1], out int type)) return null;
            if (!int.TryParse(p[2], out int dur)) return null;
            if (!int.TryParse(p[3], out int max)) return null;

            var c = new WanderCard { Id = id, Type = (PlantType)type, Durability = dur, MaxDurability = max };
            if (p.Length > 4 && int.TryParse(p[4], out int cost)) c.Cost = cost;
            if (p.Length > 5 && float.TryParse(p[5], NumberStyles.Float,
                    CultureInfo.InvariantCulture, out float cd)) c.Cooldown = cd;
            if (p.Length > 6)
            {
                // 末列为 Initial；旧 7 列存档没有这一列，按 false 读。
                int infoEnd = p.Length;
                if (p.Length > 7 && (p[p.Length - 1] == "0" || p[p.Length - 1] == "1"))
                {
                    c.Initial = p[p.Length - 1] == "1";
                    infoEnd = p.Length - 1;
                }
                c.Info = string.Join("|", p, 6, infoEnd - 6);
            }
            return c;
        }
    }

    // ======================================================================
    // 2. WanderBag —— 卡包存档
    // ======================================================================

    /// <summary>我们的卡包：独立存档，不与花圃/神秘混用。</summary>
    internal static class WanderBag
    {
        internal static readonly List<WanderCard> Cards = new List<WanderCard>();
        private static long _nextId = 1;

        internal const int DefaultDurability = 5;

        internal static string FilePath => Path.Combine(Paths.ConfigPath, "WanderCards.txt");

        internal static bool Dirty;   // 有未落盘的改动（新卡/扣耐久），等进下一关时统一提交

        internal static bool Load()
        {
            try
            {
                // 全部解析成功再替换内存，避免读盘异常后用半副牌继续开局。
                var loaded = new List<WanderCard>();
                long nextId = 1;
                foreach (var line in ExpeditionMap.HasExpedition ? GardenSave.Read().Pack.ToArray() : File.ReadAllLines(FilePath))
                {
                    string s = line.Trim();
                    if (s.Length == 0 || s.StartsWith("#")) continue;
                    var c = WanderCard.Parse(s);
                    if (c == null) throw new FormatException($"第 {loaded.Count + 1} 张卡格式无效");
                    loaded.Add(c);
                    if (c.Id >= nextId) nextId = c.Id + 1;
                }
                Cards.Clear();
                Cards.AddRange(loaded);
                _nextId = nextId;
                Dirty = false;
                Plugin.Log.LogInfo($"[卡包] 载入 {Cards.Count} 张卡");
                return true;
            }
            catch (FileNotFoundException)
            {
                // 首次运行或旧档无卡包，仍由进关入口按队伍补建。
                Cards.Clear();
                _nextId = 1;
                Dirty = false;
                return true;
            }
            catch (Exception e) { Plugin.Log.LogWarning("[卡包] 载入失败: " + e.Message); return false; }
        }

        /// <summary>读回远征专用卡组存档（WanderExpeditionCards.txt 的逐行内容）。</summary>
        internal static bool LoadExpedition(IEnumerable<string> lines)
        {
            try
            {
                var loaded = new List<WanderCard>();
                long nextId = 1;
                foreach (var line in lines)
                {
                    string s = line?.Trim();
                    if (string.IsNullOrEmpty(s) || s.StartsWith("#")) continue;
                    var c = WanderCard.Parse(s);
                    if (c == null) throw new FormatException("远征卡组格式无效");
                    loaded.Add(c);
                    if (c.Id >= nextId) nextId = c.Id + 1;
                }
                Cards.Clear();
                Cards.AddRange(loaded);
                _nextId = nextId;
                Dirty = false;
                Plugin.Log.LogInfo($"[卡包] 远征存档载入 {Cards.Count} 张卡");
                return true;
            }
            catch (Exception e) { Plugin.Log.LogWarning("[卡包] 远征卡组装载失败: " + e.Message); return false; }
        }

        internal static void Save()
        {
            try
            {
                var lines = new List<string> { "# id|植物|耐久|最大耐久|阳光|冷却|描述（-1 = 用原生）|初始(0/1)" };
                foreach (var c in Cards) lines.Add(c.ToLine());
                if (ExpeditionMap.HasExpedition) { var data=GardenSave.Read(); lines.RemoveAt(0); data.Pack=lines; data.Write(); }
                else File.WriteAllLines(FilePath, lines, new UTF8Encoding(false));
                Dirty = false;
            }
            catch (Exception e) { Plugin.Log.LogWarning("[卡包] 保存失败: " + e.Message); }
        }

        /// <summary>把内存里的卡包改动落盘（进下一关时调用，和 WanderSave 同步提交）。</summary>
        internal static void Commit()
        {
            if (Dirty) Save();
        }

        /// <summary>把 ID 重排成连续的 1..N（只在卡槽为空时调用）。</summary>
        internal static void Reindex()
        {
            try
            {
                long id = 1;
                foreach (var c in Cards) c.Id = id++;
                _nextId = id;
                Plugin.Log.LogInfo($"[卡包] ID 已重排为 1..{Cards.Count}");
            }
            catch { }
        }

        /// <summary>新增一张卡（掉落用）。</summary>
        internal static void AddNew(PlantType type)
        {
            try
            {
                Cards.Add(new WanderCard { Id = _nextId++, Type = type, Durability = DefaultDurability, MaxDurability = DefaultDurability });
                Dirty = true;   // 不立刻落盘：防"选完卡强退白嫖"，等进下一关时提交
            }
            catch (Exception e) { Plugin.Log.LogWarning("[卡包] 加卡失败: " + e.Message); }
        }

        /// <summary>
        /// 按指定耐久加一张卡（火堆融合用）。
        /// 与 <see cref="AddNew"/> 不同：这里由玩家主动操作产生，调用方会立刻 Save()，不走"延后提交"。
        /// </summary>
        internal static WanderCard AddCard(PlantType type, int durability, int maxDurability)
        {
            var c = new WanderCard
            {
                Id = _nextId++,
                Type = type,
                Durability = durability,
                MaxDurability = maxDurability,
            };
            Cards.Add(c);
            Dirty = true;
            return c;
        }

        internal static int Reinforce(GardenSave data,List<int> picks,int budget){
            int cost=data.Reinforce(Cards,picks,budget,_nextId);
            _nextId+=picks.Count;Dirty=false;return cost;
        }
        internal static void DeploySupport(GardenSave data){
            var cards=new List<WanderCard>(Cards);
            data.Deploy(cards);
            Cards.Clear();Cards.AddRange(cards);_nextId=Cards.Count+1;Dirty=false;
        }

        /// <summary>删掉耐久归零的卡，返回删除数量。</summary>
        internal static int PurgeBroken()
        {
            try
            {
                int before = Cards.Count;
                Cards.RemoveAll(c => c.Durability <= 0);
                int removed = before - Cards.Count;
                if (removed > 0) Dirty = true;   // 只记脏，进下一关时统一提交
                return removed;
            }
            catch { return 0; }
        }

        /// <summary>
        /// 按队伍配置发卡。
        /// freshStart = true  仅"新开一局"：清空旧卡包后按队伍重建（会覆盖 WanderCards.txt）。
        /// freshStart = false 读档/继续：只在卡包为空时补建，已有卡包一律保留 —— 绝不覆盖存档。
        /// </summary>
        internal static void EnsureTeamCards(int teamIndex, PlantType[] fallbackDeck, bool freshStart, bool deferSave=false)
        {
            try
            {
                if (freshStart)
                {
                    Plugin.Log.LogInfo($"[卡包] 新开局：清空旧卡包，按队伍「{teamIndex}」重建");
                    Cards.Clear();
                    _nextId = 1;
                }
                else if (Cards.Count > 0)
                {
                    Plugin.Log.LogInfo($"[卡包] 读档：保留已有 {Cards.Count} 张卡");
                    return;
                }

                var team = (teamIndex >= 0 && teamIndex < TeamConfig.All.Count) ? TeamConfig.All[teamIndex] : null;

                if (team != null)
                {
                    foreach (var cc in team.Cards)
                    {
                        int dur = cc.Durability > 0 ? cc.Durability : DefaultDurability;
                        Cards.Add(new WanderCard
                        {
                            Id = _nextId++,
                            Type = (PlantType)cc.Plant,
                            Durability = dur,
                            MaxDurability = dur,
                            Cost = cc.SunCost,
                            Cooldown = cc.Cooldown,
                            Info = cc.Info ?? "",
                            Initial = true,
                        });
                    }
                    if(!deferSave) Save();
                    Plugin.Log.LogInfo($"[卡包] 按配置发放队伍「{team.Name}」{Cards.Count} 张卡");
                    return;
                }

                foreach (var t in fallbackDeck)
                {
                    int dur = DefaultDurability;
                    Cards.Add(new WanderCard { Id = _nextId++, Type = t, Durability = dur, MaxDurability = dur, Initial = true });
                }
                if(!deferSave) Save();
                Plugin.Log.LogInfo($"[卡包] 初始发放 {fallbackDeck.Length} 张卡（默认耐久 {DefaultDurability}）");
            }
            catch (Exception e) { if(deferSave)throw; Plugin.Log.LogWarning("[卡包] 初始发卡失败: " + e.Message); }
        }
    }

    // ======================================================================
    // 3. PlantTraits —— 特性表
    // ======================================================================

    /// <summary>
    /// 手写的植物特性表：BepInEx\config\WanderPlantTraits.txt
    /// 列：ID|枚举名|中文名|阳光|冷却|夜加|雪加|稀有度（表里没有的按 0|0 处理）
    /// </summary>
    internal static class PlantTraits
    {
        internal const string FileName = "WanderPlantTraits.txt";
        internal const string ResourceName = "WanderPlantTraits.txt";

        private static readonly HashSet<int> _night = new HashSet<int>();
        private static readonly HashSet<int> _snow = new HashSet<int>();
        private static readonly HashSet<int> _pot = new HashSet<int>();       // 花盆类：永远不加价
        private static readonly Dictionary<int, int> _quality = new Dictionary<int, int>();   // id → 品质(-1=取不到 0白..5红)
        private static readonly Dictionary<int, int> _cost = new Dictionary<int, int>();       // id → 表里的基础阳光
        private static readonly Dictionary<int, float> _cd = new Dictionary<int, float>();      // id → 表里的冷却（秒）

        internal static string FilePath => Path.Combine(BepInEx.Paths.ConfigPath, FileName);

        internal static void Load()
        {
            try
            {
                _night.Clear();
                _snow.Clear();
                _pot.Clear();
                _quality.Clear();
                _cost.Clear();
                _cd.Clear();
                if (!File.Exists(FilePath))
                {
                    // 首次运行：把内置表写到 config，之后就以文件为准（方便手改）
                    string builtin = ReadResource();
                    if (!string.IsNullOrEmpty(builtin))
                    {
                        try
                        {
                            File.WriteAllText(FilePath, builtin, new UTF8Encoding(false));
                            Plugin.Log.LogInfo("[特性表] 已从内置数据生成 " + FilePath);
                        }
                        catch (Exception we) { Plugin.Log.LogWarning("[特性表] 生成失败: " + we.Message); }
                    }
                }
                if (!File.Exists(FilePath))
                {
                    Plugin.Log.LogWarning("[特性表] 未找到 " + FilePath + "，夜加/雪加全部按 0 处理");
                    return;
                }

                int rows = 0;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var s = line.Trim();
                    if (s.Length == 0 || s[0] == '#') continue;
                    var p = s.Split('|');
                    if (p.Length < 7) continue;
                    if (!int.TryParse(p[0].Trim(), out int id)) continue;
                    if (p[5].Trim() == "1") _night.Add(id);
                    if (p[6].Trim() == "1") _snow.Add(id);
                    if (p.Length >= 3 && p[2].Contains("花盆")) _pot.Add(id);
                    if (p.Length >= 4 && int.TryParse(p[3].Trim(), out int baseSun) && baseSun >= 0) _cost[id] = baseSun;   // 0 = 免费，也要记
                    if (p.Length >= 5 && float.TryParse(p[4].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float cdv) && cdv >= 0f) _cd[id] = cdv;
                    if (p.Length >= 8)
                    {
                        if (int.TryParse(p[7].Trim(), out int q)) _quality[id] = q;
                    }
                    rows++;
                }
                int white = 0, green = 0, blue = 0, purple = 0, gold = 0, red = 0, junk = 0;
                foreach (var q in _quality.Values)
                {
                    switch (q)
                    {
                        case 0: white++; break;
                        case 1: green++; break;
                        case 2: blue++; break;
                        case 3: purple++; break;
                        case 4: gold++; break;
                        case 5: red++; break;
                        default: junk++; break;
                    }
                }
                Plugin.Log.LogInfo($"[特性表] 载入 {rows} 行：夜加 {_night.Count} 个、雪加 {_snow.Count} 个；" +
                                   $"品质 白{white} 绿{green} 蓝{blue} 紫{purple} 金{gold} 红{red} 取不到{junk}");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[特性表] 载入失败: " + e.Message); }
        }

        internal static bool IsNight(PlantType t) => _night.Contains((int)t);
        internal static bool IsSnowPlant(PlantType t) => _snow.Contains((int)t);

        /// <summary>花盆类（名字含"花盆"）：永不参与加价，否则裸地/屋顶关卡没法用。</summary>
        internal static bool IsPot(PlantType t) => _pot.Contains((int)t);

        /// <summary>
        /// 特性表里的基础阳光。
        ///   表里有记录（包括 0）→ 直接返回，**0 就是免费**；
        ///   表里没有这株     → 返回 -1（"不知道"，定价直接放弃，不再回退原生）。
        /// 定价只用表里的值，避免游戏侧的咖啡降价把我们的基础价带走。
        /// </summary>
        internal static int BaseCost(PlantType t) => _cost.TryGetValue((int)t, out int c) ? c : -1;

        /// <summary>特性表里的冷却（秒）；表里没有返回 -1。</summary>
        internal static float Cd(PlantType t) => _cd.TryGetValue((int)t, out float cd) ? cd : -1f;

        /// <summary>品质：-1=取不到，0白 1绿 2蓝 3紫 4金 5红；表里没有按 -1。</summary>
        internal static int Quality(PlantType t) => _quality.TryGetValue((int)t, out int q) ? q : -1;

        /// <summary>按品质权重抽一株植物（掉卡用）。chapter 从 1 起，bonus = 精英/Boss 加成。</summary>
        internal static PlantType RollDrop(int chapter, int bonus, bool expeditionBoss = false)
        {
            int c = chapter + bonus;
            if (c < 1) c = 1;

            // 品质权重（c = 章节 + Boss 加成），全部走配置 [Drop]
            var weights = new int[6];
            weights[0] = (int)(CfgUtil.F(Plugin.DropWhiteBase, 500f) - (c - 1) * CfgUtil.F(Plugin.DropWhiteStep, 80f));
            weights[1] = (int)(CfgUtil.F(Plugin.DropGreenBase, 300f) - (c - 1) * CfgUtil.F(Plugin.DropGreenStep, 50f));
            weights[2] = (int)(CfgUtil.F(Plugin.DropBlueBase, 0f) + (c - 1) * CfgUtil.F(Plugin.DropBlueStep, 65f));
            weights[3] = (int)((c - CfgUtil.F(Plugin.DropPurpleFrom, 3f)) * CfgUtil.F(Plugin.DropPurpleStep, 25f));
            weights[4] = (int)((c - CfgUtil.F(Plugin.DropGoldFrom, 3f)) * CfgUtil.F(Plugin.DropGoldStep, 10f));
            weights[5] = ExpeditionLoot.RedWeight(c, expeditionBoss); // 仅远征 Boss 战利品

            // 难度修正：非白卡 ×DropMul、白卡 ÷DropMul（普通 = 1，完全等于旧行为）
            float dm = DifficultyKit.DropMul;
            if (dm != 1.0f)
            {
                for (int i = 1; i <= 4; i++) weights[i] = (int)(weights[i] * dm);
                weights[0] = (int)(weights[0] / dm);
            }

            for (int i = 0; i < weights.Length; i++) if (weights[i] < 0) weights[i] = 0;

            int total = 0;
            foreach (var w in weights) total += w;
            if (total <= 0) return PlantType.Nothing;

            // 抽品质
            int roll = _rng.Next(total);
            int pick = 5;
            for (int i = 0; i < weights.Length; i++)
            {
                if (roll < weights[i]) { pick = i; break; }
                roll -= weights[i];
            }

            // 该品质没有植物就往低品质退，再按 DropBoost 倍率加权抽一株
            EnsureBoost();
            for (int q = pick; q >= 0; q--)
            {
                var ids = new List<int>();
                foreach (var kv in _quality) if (kv.Value == q) ids.Add(kv.Key);
                if (ids.Count == 0) continue;

                float totalW = 0f;
                foreach (var id in ids) totalW += BoostOf(id);
                double r = _rng.NextDouble() * totalW;
                foreach (var id in ids)
                {
                    r -= BoostOf(id);
                    if (r <= 0) return (PlantType)id;
                }
                return (PlantType)ids[ids.Count - 1];
            }
            return PlantType.Nothing;
        }

        /// <summary>某株植物的掉卡权重倍率（配置 DropBoost，未配置 = 1）。</summary>
        private static float BoostOf(int id) => _boostMap.TryGetValue(id, out float m) ? m : 1f;

        // ---- 指定植物的掉卡权重倍率（配置 DropBoost，格式 "1:3,1033:2"）----
        private static string _boostRaw;
        private static readonly Dictionary<int, float> _boostMap = new Dictionary<int, float>();

        private static void EnsureBoost()
        {
            try
            {
                string raw = Plugin.DropBoost != null ? Plugin.DropBoost.Value : "";
                if (raw == _boostRaw) return;
                _boostRaw = raw;
                _boostMap.Clear();
                if (string.IsNullOrEmpty(raw)) return;
                foreach (var part in raw.Split(','))
                {
                    var kv = part.Split(':');
                    if (kv.Length != 2) continue;
                    if (!int.TryParse(kv[0].Trim(), out int pid)) continue;
                    if (!float.TryParse(kv[1].Trim(), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out float mul)) continue;
                    if (mul > 0f) _boostMap[pid] = mul;
                }
                Plugin.Log.LogInfo($"[掉卡] 权重倍率: {raw}（解析 {_boostMap.Count} 条）");
            }
            catch { }
        }

        private static readonly System.Random _rng = new System.Random();

        private static string ReadResource()
        {
            try
            {
                var asm = typeof(PlantTraits).Assembly;
                using (var s = asm.GetManifestResourceStream(ResourceName))
                {
                    if (s == null) return null;
                    using (var r = new StreamReader(s, Encoding.UTF8))
                        return r.ReadToEnd();
                }
            }
            catch { return null; }
        }
    }

    // ======================================================================
    // 4. CoffeeDiscount —— 咖啡豆撤加价记录（只对本关生效）
    // ======================================================================

    /// <summary>咖啡豆（211）撤掉的加价：本局内这些植物类型不再 +75（种一次永久）。</summary>
    internal static class CoffeeDiscount
    {
        private static readonly HashSet<int> _types = new HashSet<int>();

        internal static bool Has(PlantType t) => _types.Contains((int)t);
        internal static void Mark(PlantType t) => _types.Add((int)t);
        internal static void Clear() => _types.Clear();

        internal static string Serialize()
        {
            var parts = new List<string>();
            foreach (var v in _types) parts.Add(v.ToString());
            return string.Join(",", parts);
        }

        internal static void Load(string csv)
        {
            _types.Clear();
            if (string.IsNullOrEmpty(csv)) return;
            foreach (var s in csv.Split(','))
                if (int.TryParse(s.Trim(), out int v)) _types.Add(v);
        }
    }

    // ======================================================================
    // 5. 卡面绑定三件套 —— CardUI 对象 ↔ 卡包下标
    // ======================================================================

    /// <summary>卡面(CardUI) ↔ 卡包实例(WanderCard) 的绑定表（耐久显示与结算共用）。</summary>
    internal static class CardBinding
    {
        private static readonly Dictionary<IntPtr, WanderCard> _map = new Dictionary<IntPtr, WanderCard>();

        internal static void Bind(CardUI card, WanderCard data)
        {
            try
            {
                if (card == null || data == null) return;
                _map[card.Pointer] = data;
            }
            catch { }
        }

        internal static WanderCard Get(CardUI card)
        {
            try
            {
                if (card == null) return null;
                return _map.TryGetValue(card.Pointer, out var c) ? c : null;
            }
            catch { return null; }
        }

        internal static void Clear() => _map.Clear();
    }

    /// <summary>
    /// 建卡对象 → 卡包下标 的精确索引。
    ///
    /// 为什么不用 `List.IndexOf`：IL2CPP 的对象比较不是纯引用比较，
    /// 同种植物的两张卡会返回同一个下标（实测：两张向日葵都解析成下标1）。
    /// 这里用 native pointer 当键，同一个对象必然命中，不同对象必然不同。
    /// </summary>
    internal static class CardSlotIndex
    {
        private static readonly Dictionary<IntPtr, int> _byPtr = new Dictionary<IntPtr, int>();

        internal static void Clear() => _byPtr.Clear();

        internal static void Register(CardUI cu, int bagIndex)
        {
            try
            {
                if (cu == null) return;
                _byPtr[cu.Pointer] = bagIndex;
            }
            catch { }
        }

        internal static int Lookup(CardUI cu)
        {
            try
            {
                if (cu == null) return -1;
                return _byPtr.TryGetValue(cu.Pointer, out int idx) ? idx : -1;
            }
            catch { return -1; }
        }
    }

    /// <summary>
    /// 统一的"这张 CardUI 是卡包第几张"解析。进槽 / 出槽都走这里，
    /// 避免各处复制粘贴、顺序不一致（历史上耐久扣错卡的根源之一）。
    /// 优先级：对象指针 → 建卡对象 IndexOf → CardBinding 绑定 → 同类型"未进槽"兜底。
    /// ⚠ IL2CPP 的 List.IndexOf 对同类型对象会撞车，所以对象指针永远排第一。
    /// how：0=指针 1=IndexOf 2=绑定 3=类型兜底 -1=没找到（日志用）。
    /// </summary>
    internal static class CardIdentity
    {
        internal static int Resolve(CardUI card, out int how)
        {
            how = -1;
            if (card == null) return -1;

            int idx = CardSlotIndex.Lookup(card);
            if (idx >= 0) { how = 0; return idx; }

            idx = Plugin.LibCards.IndexOf(card);
            if (idx >= 0) { how = 1; return idx; }

            var bound = CardBinding.Get(card);
            if (bound != null)
            {
                idx = WanderBag.Cards.IndexOf(bound);
                if (idx >= 0) { how = 2; return idx; }
            }

            for (int i = 0; i < WanderBag.Cards.Count; i++)
            {
                if (WanderBag.Cards[i].Type != card.thePlantType) continue;
                if (Plugin.SlotIdx.Contains(i)) continue;
                how = 3;
                return i;
            }
            return -1;
        }
    }

    // ======================================================================
    // 6. CardPricing —— 定价
    // ======================================================================

    /// <summary>卡面定价：基础价（卡包配置优先，其次特性表）+ 手写特性表的加价（只加一次）。</summary>
    internal static class CardPricing
    {
        /// <summary>当前/即将进入的场景（选卡界面时 Board 还不存在，用当前计划）。</summary>
        internal static SceneType CurrentScene()
        {
            try
            {
                if (Plugin.InWanderRun && Plugin.CurrentPlan != null) return Plugin.CurrentPlan.Scene;
                if (Board.Instance != null) return Board.Instance.sceneType;
            }
            catch { }
            return SceneType.Day;
        }

        internal static bool IsNightScene(SceneType scene) =>
            scene == SceneType.Night || scene == SceneType.NightPool || scene == SceneType.NightRoof
            || scene == SceneType.Night_6 || scene == SceneType.SnowPool_night
            || scene == SceneType.RoofPool_night || scene == SceneType.NightSnow
            || scene == SceneType.NightWinter || scene == SceneType.Travel_roof_night;

        internal static bool IsSnowScene(SceneType scene) =>
            scene == SceneType.Snow || scene == SceneType.Snow_6 || scene == SceneType.SnowPool
            || scene == SceneType.SnowPool_night || scene == SceneType.NightSnow || scene == SceneType.NightWinter;

        /// <summary>
        /// 这株植物在当前场景会不会被我们加价：
        ///   夜加=1 且非夜晚   → 加
        ///   雪加=0 且雪地     → 加
        ///   花盆              → 永不加
        /// 咖啡只对"确实被加过价"的植物降价 75。
        /// </summary>
        internal static bool WouldMarkup(PlantType type, SceneType scene)
        {
            try
            {
                if (PlantTraits.IsPot(type)) return false;
                if (PlantTraits.IsNight(type) && !IsNightScene(scene)) return true;
                if (!PlantTraits.IsSnowPlant(type) && IsSnowScene(scene)) return true;
            }
            catch { }
            return false;
        }

        internal static void Apply(CardUI cu, WanderCard wc = null)
        {
            try
            {
                if (cu == null) return;
                if (wc == null) wc = CardBinding.Get(cu);

                int baseCost = -1;
                if (wc != null && wc.Cost >= 0) baseCost = wc.Cost;   // 存档/队伍配置优先
                if (baseCost < 0) baseCost = PlantTraits.BaseCost(cu.thePlantType);   // 没有配置才查特性表
                if (baseCost < 0) return;

                var scene = CurrentScene();
                bool isNight = IsNightScene(scene);
                bool isSnow = IsSnowScene(scene);
                bool mush = PlantTraits.IsNight(cu.thePlantType);
                bool snowPlant = PlantTraits.IsSnowPlant(cu.thePlantType);
                bool add = WouldMarkup(cu.thePlantType, scene);   // 花盆永不加价已含在内

                // 咖啡豆：本关内撤掉我们的加价（= 降价 75，回到原价）。
                // 只看我们自己的标记，不读 cu.theSeedCost（建卡默认 100，会把大价压成 100）。
                bool coffee = CoffeeDiscount.Has(cu.thePlantType);

                int price = baseCost + (add && !coffee ? 75 : 0);
                if (price < 0) price = 0;

                cu.theSeedCost = price;
                if(!ExpeditionMap.InBattle) Plugin.Log.LogInfo($"[卡包] 定价 {cu.thePlantType} 基础={baseCost} 夜={isNight} 雪={isSnow} 夜加={mush} 雪加={snowPlant} 咖啡={coffee} → {price}");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[卡包] 定价异常: " + e.Message); }
        }
    }

    // ======================================================================
    // 7. CardRarity —— 品质底色
    // ======================================================================

    /// <summary>
    /// 按稀有度给卡面定底色 —— **只写 `cardBgType` 这一个字段**。
    ///
    /// 教训：早先还调了 `ChangeCardSprite()`，那是"整套卡面重绘"，会把等级星一起画出来，
    /// 导致种下去的植物带等级。现在完全不动 thePlantLevel / SetLevel / ChangeCardSprite，
    /// 只改底色枚举；若卡面不刷新，靠游戏自己重建卡面时生效。
    /// 开关：配置 RarityCardBg。
    /// </summary>
    internal static class CardRarity
    {
        internal static void Apply(CardUI cu, PlantType type)
        {
            try
            {
                if (cu == null) return;
                if (Plugin.RarityCardBg != null && !Plugin.RarityCardBg.Value) return;

                int q = PlantTraits.Quality(type);
                if (q < 0) q = 0;   // 表里没定义 → 按 0（白）处理

                // CardBgType 的 0~7 其实是颜色（不是场景！）：
                //   0 绿  1 紫  2 蓝  3 靛  4 橙  5 青  6 渐变金  7 彩
                //   8 White  9 Gold  10 Purple  11 Red
                CardBgType want;
                switch (q)
                {
                    case 1: want = CardBgType.Default; break;   // 绿
                    case 2: want = CardBgType.Pool; break;      // 蓝
                    case 3: want = CardBgType.Purple; break;    // 紫
                    case 4: want = CardBgType.Gold; break;      // 金
                    case 5: want = CardBgType.Red; break;       // 红
                    default: want = CardBgType.White; break;    // 0 / 未定义 = 白
                }
                cu.cardBgType = want;
                try { cu.SetImage(want); } catch { }   // 只写字段不会换图，必须调 SetImage
                if(!ExpeditionMap.InBattle) Plugin.Log.LogInfo($"[卡面] {type} 品质={q} → {want}");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[卡面] 稀有度底色失败: " + e.Message); }
        }
    }

    // ======================================================================
    // 8. CardSettlement —— 耐久结算
    // ======================================================================

    /// <summary>
    /// 耐久结算：一天打完时按「带进关卡的卡包下标」各扣 1 点耐久，删掉归零的卡并重排 ID。
    /// 由 Plugin.CheckClear 在弹掉卡菜单之前调用。
    /// </summary>
    internal static class CardSettlement
    {
        internal static void SettleDurability(IEnumerable<int> battleSlots=null)
        {
            try
            {
                // 对照日志（探针）：卡槽下标 → 卡包里的卡 → 建卡时那张卡是什么植物
                // 三者不一致就说明"进槽时记的下标"跟实际带进来的卡对不上
                if (Probe.On)
                {
                    foreach (var idx in Plugin.SlotIdx)
                    {
                        try
                        {
                            string bagInfo = "越界";
                            if (idx >= 0 && idx < WanderBag.Cards.Count && WanderBag.Cards[idx] != null)
                            {
                                var c = WanderBag.Cards[idx];
                                bagInfo = $"id={c.Id} 植物={c.Type} 耐久={c.Durability}/{c.MaxDurability}";
                            }
                            string libInfo = "无";
                            if (idx >= 0 && idx < Plugin.LibCards.Count && Plugin.LibCards[idx] != null)
                                libInfo = Plugin.LibCards[idx].thePlantType.ToString();
                            string slotInfo = "-";
                            if (idx >= 0 && idx < Plugin.SlotCards.Count && Plugin.SlotCards[idx] != null)
                                slotInfo = Plugin.SlotCards[idx].thePlantType.ToString();
                            Probe.Log($"[结算对照] 下标{idx}: 卡包[{bagInfo}] 建卡[{libInfo}] 卡槽[{slotInfo}]");
                        }
                        catch { }
                    }
                }

                int worn = 0;
                var deducted = new HashSet<long>();
                foreach (var idx in battleSlots ?? Plugin.SlotIdx)   // 退关时原生可能已经清掉卡槽，按开战快照扣
                {
                    try
                    {
                        if (idx < 0 || idx >= WanderBag.Cards.Count) continue;
                        var wc = WanderBag.Cards[idx];
                        if (wc == null || wc.Durability <= 0) continue;
                        if (!deducted.Add(wc.Id)) continue;
                        wc.Durability--;
                        worn++;
                        Plugin.Log.LogInfo($"[卡包] 扣 第{idx + 1}张 id={wc.Id} → {wc.Durability}/{wc.MaxDurability}");
                    }
                    catch { }
                }
                int purgedNow = WanderBag.PurgeBroken();   // 1) 删耐久 0 的卡（内部会按需保存）
                WanderBag.Reindex();                       // 2) 重排 ID（卡槽此时已清空）
                // 结算结果只进内存：真正的落盘点在"选关进下一关"（EnterCurrentLevel）。
                // 这样 进关 → 结算 → 火堆 → 选关 全流程共用一个存档点，
                // 火堆里也能正常看到扣完耐久的卡，而中途大退等于当天白打。
                WanderBag.Dirty = true;
                Plugin.SlotIdx.Clear();     // 结算完清空下标
                Plugin.Log.LogInfo($"[卡包] 结算：扣 {worn} 张、销毁 {purgedNow} 张、卡包剩 {WanderBag.Cards.Count} 张");
            }
            catch (Exception we) { Plugin.Log.LogWarning("[卡包] 扣耐久失败: " + we.Message); }
        }
    }

    // ======================================================================
    // 9. CardTooltipBehaviour —— 悬停提示
    // ======================================================================

    /// <summary>悬停卡片显示耐久。</summary>
    public class CardTooltipBehaviour : MonoBehaviour
    {
        public CardTooltipBehaviour(IntPtr ptr) : base(ptr) { }

        private static CardTooltipBehaviour _instance;
        private TextMeshProUGUI _text;
        private RectTransform _rect;
        private static readonly Vector2 TipPosition = new Vector2(150f, 275f);

        internal static void Register()
        {
            try { ClassInjector.RegisterTypeInIl2Cpp<CardTooltipBehaviour>(); } catch { }
        }

        internal static void Show(CardUI card, PlantType type)
        {
            try
            {
                // 阶段判定：只有"选植物/准备"阶段才显示
                try
                {
                    if (GameAPP.theGameStatus != GameStatus.Selecting)
                    {
                        Probe.Log($"[悬停] 不显示：状态={GameAPP.theGameStatus}（只有 Selecting 才显示）");
                        Hide(); return;
                    }
                }
                catch { }
                var lib = SeedLibrary.Instance;
                if (lib == null)
                {
                    Probe.Log("[悬停] 不显示：SeedLibrary.Instance 为空");
                    Hide(); return;
                }

                string content = BuildText(card, type);
                if (string.IsNullOrEmpty(content))
                {
                    Probe.Log($"[悬停] 不显示：没绑定到卡（type={type}）");
                    return;
                }

                if (_instance == null && !Create())
                {
                    Probe.Log("[悬停] 不显示：tooltip 创建失败（GameAPP.canvas 为空？）");
                    return;
                }
                Probe.Log($"[悬停] 显示：{content.Replace("\n", " / ")}");

                _instance._text.text = content;
                _instance.gameObject.SetActive(true);
                if (_instance._rect != null) _instance._rect.anchoredPosition = TipPosition;
            }
            catch (Exception e) { Probe.Log("[悬停] 异常: " + e.Message); }
        }

        // 悬停期间持续校正位置；隐藏后 Unity 不再调度该组件的 Update。
        private void Update()
        {
            if (_rect != null) _rect.anchoredPosition = TipPosition;
        }

        internal static void Hide()
        {
            try
            {
                if (_instance != null)
                {
                    _instance.gameObject.SetActive(false);
                }
            }
            catch { }
        }

        private static bool Create()
        {
            try
            {
                Transform parent = null;
                try { parent = GameAPP.canvas; } catch { }
                if (parent == null) return false;

                var go = new GameObject("WanderCardTip");
                go.transform.SetParent(parent, false);
                var rt = go.AddComponent<RectTransform>();
                // 回到中心锚点（这个游戏的画布左上角不可见），位置整体右移约 2.5 个字宽
                rt.anchorMin = new Vector2(0.5f, 0.5f);
                rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = new Vector2(460f, 110f);
                rt.anchoredPosition = TipPosition;

                var bg = go.AddComponent<Image>();
                bg.color = new Color(0f, 0f, 0f, 0.5f);
                bg.raycastTarget = false;

                var textGo = new GameObject("text");
                textGo.transform.SetParent(go.transform, false);
                var trt = textGo.AddComponent<RectTransform>();
                trt.anchorMin = new Vector2(0f, 0f);
                trt.anchorMax = new Vector2(1f, 1f);
                trt.offsetMin = new Vector2(12f, 6f);
                trt.offsetMax = new Vector2(-12f, -6f);

                var tmp = textGo.AddComponent<TextMeshProUGUI>();
                try
                {
                    var sample = UnityEngine.Object.FindObjectOfType<TextMeshProUGUI>();
                    if (sample != null) { tmp.font = sample.font; tmp.fontSharedMaterial = sample.fontSharedMaterial; }
                }
                catch { }
                tmp.fontSize = 28f;
                tmp.alignment = TextAlignmentOptions.TopLeft;
                tmp.color = Color.white;
                tmp.raycastTarget = false;

                _instance = go.AddComponent<CardTooltipBehaviour>();
                _instance._rect = rt;
                _instance._text = tmp;
                return true;
            }
            catch { return false; }
        }

        private static string BuildText(CardUI card, PlantType type)
        {
            // 优先用"这张卡对象的精确绑定"，不要按植物类型找 ——
            // 同种植物的两张卡会显示成同一张的耐久，看起来就像"扣错卡"。
            WanderCard hit = null;
            if (card != null) hit = CardBinding.Get(card);
            if (hit == null && card != null)
            {
                int idx = CardSlotIndex.Lookup(card);
                if (idx >= 0 && idx < WanderBag.Cards.Count) hit = WanderBag.Cards[idx];
            }
            if (hit == null && card != null)
            {
                int idx = Plugin.LibCards.IndexOf(card);
                if (idx >= 0 && idx < WanderBag.Cards.Count) hit = WanderBag.Cards[idx];
            }
            if (hit == null)
                foreach (var c in WanderBag.Cards)
                    if (c.Type == type) { hit = c; break; }   // 最后兜底（仅克隆卡会走到）
            if (hit == null) return null;
            string s = $"耐久：{hit.Durability}/{hit.MaxDurability}";
            if (hit.Initial) s += "\n【初始】队伍自带卡";
            if (!string.IsNullOrEmpty(hit.Info)) s += "\n" + hit.Info;
            return s;
        }

    }

    // ======================================================================
    // 10. Harmony 补丁
    // ======================================================================

    // ---- 建组与卡面属性 ----

    /// <summary>选卡界面里追加一个"流浪卡包"分组，内容取自我们的卡包。</summary>
    [HarmonyPatch(typeof(SeedLibrary), "InitCardGroup")]
    public static class SeedLibrary_AddOurGroup_Patch
    {
        private const string GroupName = "流浪卡包";
        private static Transform _ownedContainer;

        private static void ClearGroup()
        {
            // Unity 延迟到帧末销毁。先停用并移出旧容器，避免同帧按名称找到旧页。
            var old = _ownedContainer;
            if (old != null)
            {
                old.gameObject.SetActive(false);
                old.SetParent(null, false);
                UnityEngine.Object.Destroy(old.gameObject);
            }
            _ownedContainer = null;
            CardTooltipBehaviour.Hide();
            Plugin.LibCards.Clear();
            Plugin.SlotIdx.Clear();
            Plugin.SlotCards.Clear();
            Plugin.SlotBound.Clear();
            CardSlotIndex.Clear();
            CardBinding.Clear();
        }

        /// <summary>把已建好的卡面刷新成卡包里的最新耐久。</summary>
        internal static void RefreshCardFaces()
        {
            try
            {
                int n = Math.Min(Plugin.LibCards.Count, WanderBag.Cards.Count);
                for (int i = 0; i < n; i++)
                {
                    var cu = Plugin.LibCards[i];
                    var wc = WanderBag.Cards[i];
                    if (cu == null || wc == null) continue;

                    CardBinding.Bind(cu, wc);
                    CardPricing.Apply(cu, wc);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[卡包] 刷新失败: " + e.Message); }
        }

        static void Postfix(SeedLibrary __instance)
        {
            try
            {
                if (!Plugin.InWanderRun) return;
                if (__instance == null) return;

                var buildTimer=System.Diagnostics.Stopwatch.StartNew();ClearGroup();

                int purged = WanderBag.PurgeBroken();
                if (purged > 0) Plugin.Log.LogInfo($"[卡包] 销毁耐久归零的卡 {purged} 张");

                if (WanderBag.Cards.Count == 0) return;
                var container = __instance.CreateCardContainer(GroupName);
                if (container == null) throw new InvalidOperationException("流浪卡包容器创建失败");
                _ownedContainer = container;

                // 原生一页最多 6×9 = 54 张（SeedLibrary.pageSize = 54）。
                // 超过就必须新建页面，交给原生「上一页/下一页」按钮切换；
                // 否则多出来的卡会被挤到页面外或直接不显示。
                const int PageSize = 54;
                Transform curPage = null;
                var pages = new System.Collections.Generic.List<Transform>();

                for (int i = 0; i < WanderBag.Cards.Count; i++)
                {
                    if (i % PageSize == 0)
                    {
                        curPage = __instance.CreateCardPage(container);
                        if (curPage == null) throw new InvalidOperationException("选卡页创建失败");
                        pages.Add(curPage);
                    }

                    {
                        var wc = WanderBag.Cards[i];

                        var cu = __instance.CreateCard(wc.Type, curPage);
                        Plugin.LibCards.Add(cu);   // 即使 null 也占位，保证下标与卡包一一对应
                        CardBinding.Bind(cu, wc);   // Bind 内部有 null 防护
                        if (cu != null)
                        {
                            try { cu.theNumberInCardSort = (int)wc.Id; } catch { }   // 只挂身份标识，不动游戏 Durability
                            CardSlotIndex.Register(cu, i);
                        }

                        // 冷却：队伍配置(>=0) → 特性表 → 原生（-1 不回写，保持"用原生"语义）
                        float cardCd = wc.Cooldown;   // 存档/队伍配置优先
                        if (cardCd < 0f) cardCd = PlantTraits.Cd(wc.Type);   // 没有配置才查特性表

                        // 价格/稀有度统一走 CardPricing / CardRarity
                        if (cu != null) CardPricing.Apply(cu, wc);
                        if (cu != null) CardRarity.Apply(cu, wc.Type);
                        if (cu != null && cardCd > 0f)
                        {
                            cu.fullCD = cardCd;
                            // 初始冷却：>=0 直接设（0=进场就绪）；<0 满冷却
                            float cd0 = Plugin.InitialCooldown != null ? Plugin.InitialCooldown.Value : 0f;
                            try { cu.CD = cd0 < 0f ? cardCd : cd0; } catch { }
                            if(!ExpeditionMap.InBattle) Plugin.Log.LogInfo($"[冷却] {wc.Type} 配置={wc.Cooldown} 解析={cardCd} → fullCD={cu.fullCD} CD={cu.CD}");
                        }
                        else if (cu != null)
                        {
                            if(!ExpeditionMap.InBattle) Plugin.Log.LogInfo($"[冷却] {wc.Type} 没解析出来（配置={wc.Cooldown}）→ 不写 CD");
                        }
                    }
                }

                Plugin.Log.LogInfo($"[选卡] 已重建「流浪卡包」: {Plugin.LibCards.Count} 张卡，{pages.Count} 页，造卡={buildTimer.ElapsedMilliseconds}ms");

                // 只保留我们这一组：其它分组按钮全部隐藏
                try
                {
                    var buttons = __instance.buttons;
                    if (buttons != null)
                    {
                        int hidden = 0;
                        var e = buttons.GetEnumerator();
                        while (e.MoveNext())
                        {
                            var kv = e.Current;
                            if (kv.Key != "流浪卡包" && kv.Value != null && kv.Value.gameObject != null)
                            {
                                kv.Value.gameObject.SetActive(false);
                                hidden++;
                            }
                        }
                        Plugin.Log.LogInfo($"[选卡] 已隐藏其它分组按钮 {hidden} 个");
                    }
                }
                catch (Exception he) { Plugin.Log.LogWarning("[选卡] 隐藏其它分组失败: " + he.Message); }

                // 仅在重建时归第一页，后续翻页仍由原生 Page 控制。
                __instance.ShowCards(GroupName);
                for (int p = pages.Count - 1; p >= 0; p--)
                    pages[p].gameObject.SetActive(p == 0);
                RefreshCardFaces();
            }
            catch (Exception e) { Plugin.Log.LogWarning("[选卡] 重建分组失败: " + e); }
        }
    }

    /// <summary>每张卡面 Start 时应用定价 / 底色 / 冷却（只处理「流浪卡包」容器里的卡）。</summary>
    [HarmonyPatch(typeof(CardUI), "Start")]
    public static class CardCustomStats_Patch
    {
        static void Postfix(CardUI __instance)
        {
            try
            {
                if (__instance == null) return;

                // 只处理「流浪卡包」容器里的卡（原生容器名）
                bool ours = false;
                try
                {
                    var tr = __instance.transform;
                    while (tr != null)
                    {
                        if (tr.name != null && tr.name.Contains("流浪卡包")) { ours = true; break; }
                        tr = tr.parent;
                    }
                }
                catch { }
                if (!ours) return;

                var wc = CardBinding.Get(__instance);
                CardPricing.Apply(__instance, wc);
                CardRarity.Apply(__instance, __instance.thePlantType);
                if (wc != null)
                {
                    float cd = wc.Cooldown;   // 存档优先
                    if (cd < 0f) cd = PlantTraits.Cd(__instance.thePlantType);   // 没有配置才查特性表
                    if (cd > 0f)
                    {
                        __instance.fullCD = cd;
                        float cd0 = Plugin.InitialCooldown != null ? Plugin.InitialCooldown.Value : 0f;
                        try { __instance.CD = cd0 < 0f ? cd : cd0; } catch { }
                    }
                }
            }
            catch { }
        }
    }

    // ---- 悬停 ----

    [HarmonyPatch(typeof(CardUI), "OnMouseEnter")]
    public static class CardHover_Enter
    {
        static void Postfix(CardUI __instance)
        {
            try
            {
                if (__instance == null) return;
                CardTooltipBehaviour.Show(__instance, __instance.thePlantType);
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(CardUI), "OnMouseExit")]
    public static class CardHover_Exit
    {
        static void Postfix() { try { CardTooltipBehaviour.Hide(); } catch { } }
    }

    // ---- 进 / 出卡槽 ----

    [HarmonyPatch(typeof(CardSlotManager), "AddCard")]
    public static class SlotCard_Add_Patch
    {
        static void Postfix(CardSlotManager __instance, CardUI card)
        {
            try
            {
                if (!Plugin.InWanderRun) return;   // 非流浪局（普通冒险/神秘模式）不许动玩家的卡
                if (card == null) return;
                if (Plugin.SlotCards.Contains(card)) return;
                Plugin.SlotCards.Add(card);

                // 统一解析"这张卡是卡包第几张"（指针 → IndexOf → 绑定 → 类型兜底），见 CardIdentity
                int idx = CardIdentity.Resolve(card, out int how);

                // 重选塞进来的默认卡：卡包里没有这种植物 → 当场移除
                bool inBag = false;
                foreach (var c in WanderBag.Cards) if (c.Type == card.thePlantType) { inBag = true; break; }
                if (!inBag)
                {
                    Plugin.Log.LogWarning($"[选卡] 卡包外卡牌 {card.thePlantType} → 移除");
                    try { if (__instance != null) __instance.RemoveCard(card, true); } catch { }
                    Plugin.SlotCards.Remove(card);
                    return;
                }

                if (idx >= 0 && idx < WanderBag.Cards.Count && Plugin.SlotIdx.Add(idx))
                    Plugin.Log.LogInfo($"[卡包] 进槽 第{idx + 1}张 id={WanderBag.Cards[idx].Id} 植物={WanderBag.Cards[idx].Type} 方式={how}");
                else if (idx >= 0)
                    Plugin.Log.LogWarning($"[卡包] 进槽失败（下标{idx} 已在集合里或越界）植物={card.thePlantType}");
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(CardSlotManager), "RemoveCard")]
    public static class SlotCard_Remove_Patch
    {
        static void Postfix(CardUI card)
        {
            try
            {
                if (card == null) return;
                Plugin.SlotCards.Remove(card);
                var bound = CardBinding.Get(card);
                if (bound != null) Plugin.SlotBound.Remove(bound);

                // 关键：从卡槽拿走时，必须把 SlotIdx 里那个下标也删掉，
                // 否则"放进去又拿出来"的卡仍然会被结算扣耐久。统一走 CardIdentity。
                int idx = CardIdentity.Resolve(card, out _);
                if (idx >= 0)
                {
                    bool removed = Plugin.SlotIdx.Remove(idx);
                    Plugin.Log.LogInfo($"[卡包] 出槽 下标{idx} 植物={card.thePlantType} 移除记录={(removed ? "是" : "否")}");
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// 点「一起摇滚吧」那一刻的钩子。
    /// 远征在这里保存参战卡槽快照，原生退关清空卡槽后仍可按原名单结算战损。
    /// </summary>
    [HarmonyPatch(typeof(SeedLibrary), "OnStartGame")]
    public static class SnapshotSlots_Patch
    {
        static bool Prefix()=>!ExpeditionMap.BlockGuideStart;
        static void Postfix()
        {
            try
            {
                if(!ExpeditionMap.BlockGuideStart) ExpeditionMap.MarkBattleStarted();
                Plugin.Log.LogInfo($"[卡包] 卡槽定稿：{Plugin.SlotIdx.Count} 张");
            }
            catch { }
        }
    }

    // ---- 卡池屏蔽与重选按钮 ----

    /// <summary>屏蔽默认卡池（神秘自带分组），避免重选卡牌从默认池抽卡。</summary>
    [HarmonyPatch(typeof(SeedLibrary), "SetNormalCards")]
    public static class NoDefaultPool_Patch
    {
        static bool Prefix() { try { return !Plugin.InWanderRun; } catch { return true; } }
    }

    [HarmonyPatch(typeof(SeedLibrary), "SetColorfulCards")]
    public static class NoDefaultColorful_Patch
    {
        static bool Prefix() { try { return !Plugin.InWanderRun; } catch { return true; } }
    }

    /// <summary>
    /// 隐藏「重选上次卡牌」按钮（物体名 ReselectCard）。
    /// 它不在 SeedLibrary 子级里，所以全局按名字找；由 SeedLibrary.ShowCards 后置触发。
    /// </summary>
    internal static class ReselectButtonHide
    {
        private static bool _logged;

        internal static void Hide()
        {
            // 只在流浪局隐藏：普通冒险/其它模式的选卡界面保持原样
            try { if (!Plugin.InWanderRun) return; } catch { return; }

            try
            {
                int hidden = 0;
                foreach (var tr in UnityEngine.Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (tr == null || tr.name != "ReselectCard") continue;
                    if (!tr.gameObject.activeSelf) continue;
                    tr.gameObject.SetActive(false);
                    hidden++;
                }
                if (hidden > 0 && !_logged)
                {
                    _logged = true;
                    Plugin.Log.LogInfo($"[选卡] 已隐藏 ReselectCard（共 {hidden} 个）");
                }
            }
            catch { }

            HideDeckButtons();
        }

        /// <summary>
        /// 隐藏「自定义卡组」入口（物体名 CustomCards）。
        ///
        /// 走的是和 ReselectCard 完全一样的路子：**按物体名找、直接 SetActive(false)**，
        /// 不做文字匹配 —— 原版 UI 的文字会被本地化/改写法，名字才是稳定的锚点。
        ///
        /// 为什么必须摘掉：它是原版选卡界面的附属功能，在流浪局里点了会把我们的卡包
        /// 换掉/存坏，和「重选上次卡牌」是同一类事故。
        ///
        /// 保存卡组是它内部的一步（没有独立物体名），入口一隐藏就整体不可达。
        /// </summary>
        internal static readonly string[] HideNames =
        {
            "CustomCards",        // 自定义卡组主入口
            "CustomCardGroup",    // 自定义卡组（分组形态）
            "SaveCards",          // 保存卡组
            "SaveCardGroup",
        };

        /// <summary>名字里带这些片段的也一并隐藏（原版同类按钮不止一个）。</summary>
        internal static readonly string[] HideNameFragments =
        {
            "CustomCard",         // CustomCards / CustomCardGroup / CustomCardButton…
            "SaveCard",
        };

        internal static void HideDeckButtons()
        {
            // 只在流浪局里隐藏：普通冒险的选卡界面对应功能要保留原样。
            try { if (!Plugin.InWanderRun) return; } catch { return; }

            try
            {
                int hidden = 0;
                foreach (var tr in UnityEngine.Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (tr == null) continue;

                    string nm = tr.name;
                    if (string.IsNullOrEmpty(nm)) continue;

                    bool hit = false;
                    foreach (var n in HideNames)
                        if (nm == n) { hit = true; break; }

                    if (!hit)
                    {
                        foreach (var f in HideNameFragments)
                            if (nm.Contains(f)) { hit = true; break; }
                    }
                    if (!hit) continue;

                    if (!tr.gameObject.activeSelf) continue;

                    try { tr.gameObject.SetActive(false); hidden++; } catch { }
                }

                if (hidden > 0 && !_loggedDeck)
                {
                    _loggedDeck = true;
                    Plugin.Log?.LogInfo($"[选卡] 已隐藏 CustomCards（共 {hidden} 个）");
                }
            }
            catch { }
        }

        private static bool _loggedDeck;
    }

    [HarmonyPatch(typeof(SeedLibrary), "ShowCards")]
    public static class ReselectHide_ShowCards_Patch
    {
        static void Postfix() => ReselectButtonHide.Hide();
    }

    // ---- 咖啡豆 ----

    /// <summary>
    /// 替换咖啡豆原生的 AnimDie 降费事件：原生会对同格植物对应的 CardUI 直接做
    /// theSeedCost -= 75（按 snowAddCost/nightAddCost/isExtra 叠加并清标记），
    /// 我们只认自己的加价记录，所以在这里整段接管：先按本关加价表标记撤价、刷新卡面，
    /// 再补掉原本 AnimDie 开头的 Die(Default) 自毁，不让原生再动 theSeedCost。
    /// </summary>
    [HarmonyPatch(typeof(CoffeeBean), "AnimDie")]
    public static class CoffeeBean_Apply_Patch
    {
        internal const int CoffeeBeanId = 211;

        static bool Prefix(CoffeeBean __instance)
        {
            if (__instance == null) return true;
            if (!Plugin.InWanderRun) return true;   // 非流浪模式保留原生咖啡豆
            try
            {
                ApplyDiscount(__instance);
                __instance.Die(Plant.DieReason.Default);   // 原生 AnimDie 开头就是这一句
            }
            catch (Exception e) { Plugin.Log.LogWarning("[咖啡] 处理失败: " + e.Message); }
            return false;   // 吞掉原生降费
        }

        private static void ApplyDiscount(CoffeeBean bean)
        {
            int row = bean.thePlantRow;
            int col = bean.thePlantColumn;
            var scene = CardPricing.CurrentScene();   // 只有"确实被加价过"的植物才降 75
            foreach (var p in UnityEngine.Object.FindObjectsOfType<Plant>())
            {
                try
                {
                    if (p == null) continue;
                    if ((int)p.thePlantType == CoffeeBeanId) continue;
                    if (p.thePlantRow != row || p.thePlantColumn != col) continue;
                    if (!CardPricing.WouldMarkup(p.thePlantType, scene))
                    {
                        Plugin.Log.LogInfo($"[咖啡] {p.thePlantType} 本关没被加价 → 不用降价");
                        continue;
                    }
                    if (CoffeeDiscount.Has(p.thePlantType)) continue;
                    CoffeeDiscount.Mark(p.thePlantType);
                    Plugin.Log.LogInfo($"[咖啡] {p.thePlantType} 加价已撤销（仅本关）");
                }
                catch { }
            }
            RefreshOurCards();
        }

        /// <summary>把场上所有"我们的卡"重新定价一遍。</summary>
        private static void RefreshOurCards()
        {
            try
            {
                foreach (var cu in UnityEngine.Object.FindObjectsOfType<CardUI>())
                {
                    try
                    {
                        if (cu == null) continue;
                        var wc = CardBinding.Get(cu);
                        if (wc == null) continue;
                        CardPricing.Apply(cu, wc);
                    }
                    catch { }
                }
            }
            catch { }
        }
    }
}
