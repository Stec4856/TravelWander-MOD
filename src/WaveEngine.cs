// WaveEngine.cs —— 怪组解析与关卡生成
// ┌────────────────────────────────────────────────────────────────┐
// │ 目录（区域顺序固定，找东西先看这里）                              │
// │   1. ZombieGroups    怪组数据模型 + WanderGroups/Bosses.txt 解析 │
// │   2. NodePlan        一关的方案（场景/怪组/波次/体型）            │
// │   3. MapGroups       地图组（经典/陆地/水池/裸地/雪地/沙漠）      │
// │   4. NodeGenerator   节点生成器（抽场景/抽怪组/挂 Boss/校验）     │
// │   5. GroupLoader     数据文件加载（缺文件时从内置资源生成）       │
// │   6. WavePicker      每波点数预算与抽取                           │
// │   7. Plugin 部分类   关卡数据组装（LevelData 缓存与构建）         │
// │   8. Harmony 补丁    按执行顺序排列：关卡交接 → SpawnConfig →    │
// │                      波数 → 血量倍率 → 锁难度 → 出生修正          │
// └────────────────────────────────────────────────────────────────┘
// 调用链：GroupLoader.Load → NodeGenerator.Make → Plugin.Options
//         → LevelRegistry_TryGetLevel_Patch → BuildLevelData → OrderedSpawns/SpawnConfig
//         → Board_Start_LockDifficulty_Patch 锁难度。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using HarmonyLib;

namespace Wander
{
    // ======================================================================
    // 1. ZombieGroups —— 怪组数据模型 + 解析
    // ======================================================================

    /// <summary>
    /// 僵尸组数据模型 + 解析。
    ///
    /// 普通组格式（玩家给的原样）：
    /// {
    ///   "id": "frontyard_00", "name": "前院-三人组", "tier": 1,
    ///   "zombies": [
    ///     { "zombie": 0, "budgetCost": 1, "rollThreshold": 50000.0 },
    ///     { "zombie": 2, "budgetCost": 2, "rollThreshold": 35000.0 }
    ///   ]
    /// }
    ///
    /// 兼容：末尾多余逗号、条目之间漏写逗号（我们按 { } 块扫描，不依赖逗号）。
    /// </summary>
    internal static class ZombieGroups
    {
        internal class Entry
        {
            internal int Zombie;
            internal int BudgetCost = 1;
            internal float RollThreshold = 10000f;
            internal int Count = 1;            // 仅 boss 组用（可为负，配合 Increase 让前几面旗不刷）
            internal int Increase = 0;         // 仅 boss 组用：每面旗数量递增（第 i 面旗 = Count + Increase*i）
            internal float Mult = 1f;          // 仅 boss 组用
            internal string Spawn = "";        // flag / end / 空=普通池
            internal int MinWave = 1;          // 最小刷新波次
            internal int FlagSpawn = 0;        // 旗帜波刷新量（0 = 不额外刷）
            internal float Size = 1f;          // 该僵尸的体型倍率（1 = 原样）

            public override string ToString() =>
                $"{Zombie}(cost={BudgetCost},roll={RollThreshold:0.##}{(Count > 1 ? $",n={Count}" : "")}{(Mult != 1f ? $",×{Mult:0.##}" : "")}{(Spawn != "" ? "," + Spawn : "")})";
        }

        internal class Group
        {
            internal string Id = "";
            internal string Name = "";
            internal int Tier = 1;
            internal readonly List<Entry> Entries = new List<Entry>();

            /// <summary>限定地图组（空 = 任何地图都能出现）。值见 MapGroups 的 id：classic/land/pool/bare/snow/desert。</summary>
            internal readonly List<string> Maps = new List<string>();

            internal bool AllowedOn(string mapId)
            {
                if (Maps.Count == 0) return true;
                if (string.IsNullOrEmpty(mapId)) return true;
                return Maps.Contains(mapId);
            }

            /// <summary>
            /// 多词条版本：任一地图词条匹配即可。
            /// 用于"裸地泳池"这类同时属于两个地形的场景（bare + pool）。
            /// </summary>
            internal bool AllowedOnAny(string[] mapIds)
            {
                if (Maps.Count == 0) return true;
                if (mapIds == null || mapIds.Length == 0) return true;
                foreach (var m in mapIds)
                    if (Maps.Contains(m)) return true;
                return false;
            }

            /// <summary>Boss 组：条目里带 spawn/count/mult 的算 Boss 组。</summary>
            internal bool FromBossFile;   // 来自 WanderBosses.txt

            internal bool IsBoss
            {
                get
                {
                    if (FromBossFile) return true;
                    foreach (var e in Entries)
                        if (!string.IsNullOrEmpty(e.Spawn) || e.Count > 1 || e.Mult != 1f) return true;
                    return false;
                }
            }

            public override string ToString()
            {
                var parts = new List<string>();
                foreach (var e in Entries) parts.Add(e.ToString());
                return $"{Id} [{Name}] tier={Tier}: {string.Join(", ", parts)}";
            }
        }

        /// <summary>普通怪组（不含 Boss 组）。抽取普通怪只用这个列表。</summary>
        internal static readonly List<Group> Normal = new List<Group>();

        /// <summary>Boss 组（只来自 WanderBosses.txt）。Boss 波单独压进去，不参与普通抽组。</summary>
        internal static readonly List<Group> Bosses = new List<Group>();

        /// <summary>两者合计（只用于日志/统计）。</summary>
        internal static readonly List<Group> All = new List<Group>();

        internal static int Parse(string text, bool fromBossFile = false)
        {
            if (!fromBossFile) { Normal.Clear(); All.Clear(); } else { Bosses.Clear(); All.RemoveAll(g => g.IsBoss); }
            if (string.IsNullOrEmpty(text)) return 0;

            foreach (Match b in Regex.Matches(text, "\\{(?s).*?\\n\\s*\\}"))
            {
                string s = b.Value;
                if (!s.Contains("\"zombies\"")) continue;

                var g = new Group { FromBossFile = fromBossFile };
                var mId = Regex.Match(s, "\"id\"\\s*:\\s*\"([^\"]+)\"");
                var mName = Regex.Match(s, "\"name\"\\s*:\\s*\"([^\"]+)\"");
                var mTier = Regex.Match(s, "\"tier\"\\s*:\\s*(\\d+)");
                if (mId.Success) g.Id = mId.Groups[1].Value;
                if (mName.Success) g.Name = mName.Groups[1].Value;
                if (mTier.Success) int.TryParse(mTier.Groups[1].Value, out g.Tier);

                // "maps": ["pool", "night"] —— 限定只在某些地图组出现；不写 = 通用
                var mMaps = Regex.Match(s, "\"maps\"\\s*:\\s*\\[([^\\]]*)\\]");
                if (mMaps.Success)
                {
                    foreach (Match m in Regex.Matches(mMaps.Groups[1].Value, "\"([^\"]+)\""))
                        g.Maps.Add(m.Groups[1].Value.Trim());
                }

                foreach (Match o in Regex.Matches(s, "\\{[^{}]*\"zombie\"\\s*:\\s*(\\d+)([^{}]*)\\}"))
                {
                    var e = new Entry();
                    if (!int.TryParse(o.Groups[1].Value, out e.Zombie)) continue;

                    string rest = o.Groups[2].Value;
                    var mc = Regex.Match(rest, "\"budgetCost\"\\s*:\\s*(\\d+)");
                    var mr = Regex.Match(rest, "\"rollThreshold\"\\s*:\\s*([0-9.]+)");
                    var mn = Regex.Match(rest, "\"count\"\\s*:\\s*(-?\\d+)");
                    var mm = Regex.Match(rest, "\"mult\"\\s*:\\s*([0-9.]+)");
                    var ms = Regex.Match(rest, "\"spawn\"\\s*:\\s*\"(\\w+)\"");
                    var mw = Regex.Match(rest, "\"minWave\"\\s*:\\s*(\\d+)");
                    var msz = Regex.Match(rest, "\"size\"\\s*:\\s*([0-9.]+)");
                    if (msz.Success) float.TryParse(msz.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out e.Size);
                    var mf = Regex.Match(rest, "\"flagSpawn\"\\s*:\\s*(\\d+)");

                    if (mc.Success) int.TryParse(mc.Groups[1].Value, out e.BudgetCost);
                    if (mr.Success) float.TryParse(mr.Groups[1].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out e.RollThreshold);
                    if (mn.Success) int.TryParse(mn.Groups[1].Value, out e.Count);
                    var mi2 = Regex.Match(rest, "\"increase\"\\s*:\\s*\"?(-?\\d+)");
                    if (mi2.Success) int.TryParse(mi2.Groups[1].Value, out e.Increase);
                    if (mm.Success) float.TryParse(mm.Groups[1].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out e.Mult);
                    if (ms.Success) e.Spawn = ms.Groups[1].Value;
                    if (mw.Success) int.TryParse(mw.Groups[1].Value, out e.MinWave);
                    if (mf.Success) int.TryParse(mf.Groups[1].Value, out e.FlagSpawn);

                    g.Entries.Add(e);
                }

                // 纯名单形式："zombies": [0, 2, 4]
                if (g.Entries.Count == 0)
                {
                    var lm = Regex.Match(s, "\"zombies\"\\s*:\\s*\\[([^\\]]*)\\]");
                    if (lm.Success)
                    {
                        foreach (var part in lm.Groups[1].Value.Split(','))
                        {
                            string v = part.Trim().Trim('"');
                            if (int.TryParse(v, out int id))
                                g.Entries.Add(new Entry { Zombie = id });
                        }
                    }
                }

                if (g.Entries.Count > 0)
                {
                    All.Add(g);
                    if (g.IsBoss) Bosses.Add(g); else Normal.Add(g);
                }
            }
            return All.Count;
        }

        /// <summary>
        /// Boss 组在某一波的追加刷怪。`flag` 与 `end` 共用同一套数量公式：
        ///   数量 = count + increase × (第几面旗 - 1)，负数/0 = 不刷
        ///   区别只在"出现在哪些波"：flag → 每 10 波；end → 最后一波（旗号按 maxWave/10 算）
        /// 不占点数（与 flagSpawn 一样是额外追加）。
        /// </summary>
        internal static void AppendBossWave(Group g, List<int> result, int wave, int maxWave)
        {
            if (g == null || result == null) return;
            foreach (var e in g.Entries)
            {
                int amount = BossAmountAt(e, wave, maxWave);
                for (int i = 0; i < amount; i++)
                {
                    result.Add(e.Zombie);
                    Enqueue(wave, e.Zombie, e.Mult, e.Size);   // 每一次出生单独记账
                }
            }
        }

        /// <summary>某条 Boss 条目在这一波刷几只（flag / end 共用公式）。</summary>
        private static int BossAmountAt(Entry e, int wave, int maxWave)
        {
            int flagIndex;                                  // 第几面旗（0 起）
            if (e.Spawn == "end")
            {
                if (wave != maxWave) return 0;
                flagIndex = Math.Max(0, maxWave / 10 - 1);
            }
            else if (e.Spawn == "flag")
            {
                if (wave % 10 != 0) return 0;
                flagIndex = wave / 10 - 1;
            }
            else return 0;

            int amount = e.Count + e.Increase * flagIndex;
            return amount > 0 ? amount : 0;
        }

        // ================= 出生队列：让 mult / size 按"每一次出生"独立 =================
        //
        // 旧做法是在 GetZombieData / Zombie.Start 里"按类型回查关卡"，同一类型只能用同一个值。
        // 现在改成：抽波次的时候就把该次出生的 mult/size 记进队列，出生时按 (波次, 类型) 出队，
        // 于是"同一类型这批 ×0.5、下一批 ×1.5"能分开，size 也能每次单独随机。

        internal struct SpawnMeta
        {
            internal float Mult;
            internal float Size;
        }

        private static readonly Dictionary<long, Queue<SpawnMeta>> _pending = new Dictionary<long, Queue<SpawnMeta>>();

        private static long Key(int wave, int zombie) => ((long)wave << 32) | (uint)zombie;

        internal static void Enqueue(int wave, int zombie, float mult, float size)
        {
            try
            {
                long k = Key(wave, zombie);
                if (!_pending.TryGetValue(k, out var q)) { q = new Queue<SpawnMeta>(); _pending[k] = q; }
                q.Enqueue(new SpawnMeta { Mult = mult, Size = size });
            }
            catch { }
        }

        // 波次和类型只在同一份波表内唯一，退关时未消费的记录不能留给下一关。
        internal static void ClearPending() => _pending.Clear();

        /// <summary>出生时出队；没有记录返回 false（回退到旧的按类型查询）。</summary>
        internal static bool TryDequeue(int wave, int zombie, out SpawnMeta meta)
        {
            meta = default;
            try
            {
                long key = Key(wave, zombie);
                if (_pending.TryGetValue(key, out var q) && q.Count > 0)
                {
                    meta = q.Dequeue();
                    if (q.Count == 0) _pending.Remove(key);
                    return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>Boss 组：某个僵尸的血量倍率（没配返回 0）。</summary>
        internal static float BossHealthMult(Group g, int zombie)
        {
            if (g == null) return 0f;
            foreach (var e in g.Entries)
                if (e.Zombie == zombie && e.Mult > 0f && Math.Abs(e.Mult - 1f) > 0.001f) return e.Mult;
            return 0f;
        }

        /// <summary>
        /// 某个僵尸在本关所有普通组里的血量倍率（没配返回 0）。
        /// 与 BossHealthMult 同一套语义：条目写了 mult 且 != 1 才生效。
        /// 同一个僵尸出现在多个组里时取**第一个命中的**——普通组是并列关系不是叠加，
        /// 数据表作者负责别把同一个僵尸的 mult 写进多个组里打架。
        /// </summary>
        internal static float HealthMultInGroups(List<Group> groups, int zombie)
        {
            if (groups == null) return 0f;
            foreach (var g in groups)
            {
                if (g == null) continue;
                foreach (var e in g.Entries)
                    if (e.Zombie == zombie && e.Mult > 0f && Math.Abs(e.Mult - 1f) > 0.001f) return e.Mult;
            }
            return 0f;
        }
    }

    // ======================================================================
    // 2. NodePlan —— 一关的方案
    // ======================================================================

    internal class NodePlan
    {
        internal int Chapter = 1;
        internal int NodeIndex;
        internal SceneType Scene = SceneType.Day;
        internal string MapGroupId = "";      // 这一关属于哪个地图组（cross-chapter 选择用）
        internal int MaxWave = 10;
        internal List<ZombieGroups.Group> Groups = new List<ZombieGroups.Group>();
        internal ZombieGroups.Group BossGroup;

        /// <summary>精英关：第一组随机怪 tier+1，掉卡数量+1、稀有度+1。</summary>
        internal bool Elite;

        /// <summary>这个僵尸在本关的体型倍率（组 / Boss 组里配了 size 才不是 1）。</summary>
        internal float SizeOf(int zombieId)
        {
            foreach (var g in Groups)
                foreach (var e in g.Entries)
                    if (e.Zombie == zombieId && e.Size > 0f && Math.Abs(e.Size - 1f) > 0.001f) return e.Size;
            if (BossGroup != null)
                foreach (var e in BossGroup.Entries)
                    if (e.Zombie == zombieId && e.Size > 0f && Math.Abs(e.Size - 1f) > 0.001f) return e.Size;
            return 1f;
        }

        internal string GroupNames
        {
            get
            {
                var names = new List<string>();
                foreach (var g in Groups) names.Add(g.Name);
                if (BossGroup != null) names.Add("Boss:" + BossGroup.Name);
                return string.Join(" + ", names);
            }
        }

        public override string ToString() =>
            $"第{Chapter}章 第{NodeIndex + 1}关 场景={Scene} 波数={MaxWave} [{GroupNames}]";
    }

    // ======================================================================
    // 4. NodeGenerator —— 节点生成器
    // ======================================================================

    /// <summary>
    /// 节点生成器。一章 7 节点（4 战 + 2 火堆 + 1 Boss）：
    ///   0 战1  1 战2  2 火堆  3 战3  4 战4  5 火堆  6 Boss
    /// 火堆不进战斗，由 RoomEngine 的 BeginNextChoice 分流到 CampfireRoom。
    /// </summary>
    internal static class NodeGenerator
    {
        internal const int NodesPerChapter = 7;

        /// <summary>火堆节点：第 2 关后、第 4 关后各一个（Boss 前再补一次发育）。</summary>
        internal static bool IsCampfireNode(int nodeIndex) => nodeIndex == 2 || nodeIndex == 5;

        /// <summary>每章的火堆节点数。</summary>
        internal const int CampfireNodesPerChapter = 2;

        /// <summary>一章实际天数：7 个节点 - 2 个火堆 = 5 天。</summary>
        internal static int DaysPerChapter => NodesPerChapter - CampfireNodesPerChapter;

        /// <summary>
        /// 节点序号 → "天"序号（0 起）。火堆**不单独占一天**，算前一天的尾巴：
        ///   n=0→0  n=1→1  n=2(火堆)→1  n=3→2  n=4→3  n=5(火堆)→3  n=6(老板)→4
        /// 显示用 x-(DayIndex+1)。
        /// </summary>
        internal static int DayIndex(int nodeIndex)
        {
            int campfires = (nodeIndex >= 2 ? 1 : 0) + (nodeIndex >= 5 ? 1 : 0);
            int d = nodeIndex - campfires;
            return d < 0 ? 0 : d;
        }

        private static readonly SceneType[] Chapter1Scenes = { SceneType.Day, SceneType.Night };
        internal static readonly Random Rng = new Random();

        internal static int SegmentTier(int nodeIndex) => nodeIndex / NodesPerChapter + 1;   // 章内同档；Boss 关只是多挂 Boss 组，不升档

        internal static bool IsBossNode(int nodeIndex) => nodeIndex == NodesPerChapter - 1;

        /// <summary>
        /// 生成 n 个**关卡**候选（三选一用）：每个候选抽一个不同的地图组，
        /// 组只决定出怪池；地形和出怪系数由地图自己决定（SceneModifiers）。
        ///
        /// 2026-12-07：取代原来的「先选地形、再选关」两步流程。
        /// 精英判定仍然按节点出一次，三个候选共享同一结果 —— 玩家没法靠反复进出刷新。
        /// </summary>
        internal static NodePlan[] MakeCandidates(int chapter, int nodeIndex, int count)
        {
            if (count <= 0) count = 1;
            var groups = MapGroups.Pick(chapter, count);
            var list = new List<NodePlan>();

            for (int i = 0; i < count; i++)
            {
                var g = (groups != null && i < groups.Count) ? groups[i] : MapGroups.Get(Plugin.MapGroup);
                // 逐候选决定精英（炼狱 = 两个精英 + 一个退路）
                list.Add(Make(chapter, nodeIndex, g, (SceneType)(-1), DifficultyKit.EliteForCandidate(nodeIndex, i, count)));
            }
            return list.ToArray();
        }

        /// <summary>
        /// 定本章地图：随机挑一个地图组 + 该组里的一个场景。
        /// 章初调一次，之后本章所有三选一都共用这一张图（只有出怪不同）。
        /// </summary>
        internal static NodePlan PickChapterMap(int chapter)
        {
            var groups = MapGroups.Pick(chapter, 1);
            var g = (groups != null && groups.Count > 0) ? groups[0] : MapGroups.Get(Plugin.MapGroup);
            var scenes = (g != null && g.Scenes.Length > 0) ? g.Scenes : Chapter1Scenes;

            return new NodePlan
            {
                Chapter = chapter,
                MapGroupId = g != null ? g.Id : "classic",
                Scene = scenes[Rng.Next(scenes.Length)],
                MaxWave = Plugin.MaxWaveForChapter(chapter),
            };
        }

        /// <summary>
        /// 只锚定**地图**的候选（第二阶段出怪之前那一屏）：
        /// 每个候选只带场景 + 地图组，不抽怪组 —— 玩家选完地图，再单独选出怪方案。
        /// </summary>
        internal static NodePlan[] MakeMapCandidates(int chapter, int nodeIndex, int count)
        {
            if (count <= 0) count = 1;
            var groups = MapGroups.Pick(chapter, count);
            var list = new List<NodePlan>();

            for (int i = 0; i < count; i++)
            {
                var g = (groups != null && i < groups.Count) ? groups[i] : MapGroups.Get(Plugin.MapGroup);
                var scenes = (g != null && g.Scenes.Length > 0) ? g.Scenes : Chapter1Scenes;
                list.Add(new NodePlan
                {
                    Chapter = chapter,
                    NodeIndex = nodeIndex,
                    MaxWave = Plugin.MaxWaveForChapter(chapter),
                    MapGroupId = g != null ? g.Id : "classic",
                    Scene = scenes[Rng.Next(scenes.Length)],
                });
            }
            return list.ToArray();
        }

        internal static NodePlan Make(int chapter, int nodeIndex) => Make(chapter, nodeIndex, MapGroups.Get(Plugin.MapGroup));

        internal static NodePlan Make(int chapter, int nodeIndex, MapGroup mapGroup,
                                      SceneType forcedScene = (SceneType)(-1), bool? eliteOverride = null)
        {
            var plan = new NodePlan
            {
                Chapter = chapter,
                NodeIndex = nodeIndex,
                MaxWave = Plugin.MaxWaveForChapter(chapter),   // 与游戏一致：10 波一面旗
            };

            var scenes = mapGroup != null && mapGroup.Scenes.Length > 0 ? mapGroup.Scenes : Chapter1Scenes;
            // 第二轮（选出怪）必须沿用玩家已经选定的地图，不能重新抽场景
            plan.Scene = (int)forcedScene >= 0 ? forcedScene : scenes[Rng.Next(scenes.Length)];
            plan.MapGroupId = mapGroup != null ? mapGroup.Id : "classic";

            int t = SegmentTier(nodeIndex) + (chapter - 1);   // 章节越高，允许的怪组越强

            // 精英判定：只判定一次，贴在节点上 —— 三选一的三个方案共享同一结果，
            // 玩家不能靠反复进出选关来刷"这关是不是精英"。
            plan.Elite = eliteOverride.HasValue ? eliteOverride.Value : Plugin.RollEliteForNode(nodeIndex);

            bool test = Plugin.TestMode != null && Plugin.TestMode.Value;
            string mapId = plan.MapGroupId;
            // 抽怪用的池：可能是多个词条（裸地泳池 = bare + pool）。
            // MapGroupId 保持原值（地形显示/出怪倍率/存档都不变），只有池子换。
            string[] poolIds = MapGroups.GroupPoolsFor(plan.Scene, mapId);
            string poolTag = string.Join("+", poolIds);

            // 基础组：每张地图一套写死的垫底出怪（强怪组不用再塞杂兵，不参与精英替换）。
            // 多词条场景会合并各池的基础怪（裸地基础怪 + 泳池三个救生圈）。
            plan.Groups.Add(BuildBaseGroup(poolIds, t));

            // 精英关：前 N 组随机怪向上拿一档（tier+1）。基础组是写死的杂兵，不算在内。
            //   N = 1（普通/困难，原版行为）；N = 2（炼狱）—— 由 DifficultyKit 决定。
            int eliteUpgrades = plan.Elite ? DifficultyKit.EliteGroupUpgrades() : 0;

            const int GroupCount = 3;
            for (int i = 0; i < GroupCount; i++)
            {
                int wantTier = (i < eliteUpgrades) ? t + 1 : t;
                var g = PickAtTier(poolIds, wantTier, plan.Groups);

                if (g != null) plan.Groups.Add(g);
                else Plugin.Log.LogWarning($"[怪组] tier {wantTier} 没有可用组（池={poolTag}，地形={mapId}，检查 WanderGroups.txt）" +
                                           (plan.Elite && i == 0 ? "（精英首组）" : ""));
            }

            // 泳池保底：pool 池的关卡至少塞一组泳池专属怪组（2026-12-29）。
            EnsurePoolGroup(poolIds, plan.Groups, t);

            // Boss 关（每章最后一天）常开 Boss 组；测试模式不挂（只刷 1 只普僵）
            if (IsBossNode(nodeIndex) && !test) plan.BossGroup = PickBoss(poolIds, t);

            return plan;
        }

        /// <summary>
        /// 生成期校验：每一波至少要有 1 条可用条目（minWave 过滤后）。
        /// 不补救 —— 只把"配置写错"这件事在生成阶段就暴露出来，运行时不再兜底。
        /// </summary>
        private static void Validate(NodePlan plan)
        {
            try
            {
                var bad = new List<int>();
                for (int w = 1; w <= plan.MaxWave; w++)
                {
                    bool any = false;
                    foreach (var g in plan.Groups)
                    {
                        foreach (var e in g.Entries)
                            if (e.MinWave <= w) { any = true; break; }
                        if (any) break;
                    }
                    if (!any) bad.Add(w);
                }
                if (bad.Count > 0)
                    Plugin.Log.LogWarning($"[怪组] 有 {bad.Count} 波没有可用条目（检查 tier / minWave / maps）: 第 {string.Join(",", bad)} 波");
            }
            catch { }
        }

        /// <summary>
        /// 基础组（写死）：按地图词条合并固定的垫底出怪。
        /// 目的：怪组数据里可以只写强怪，不用为了"打得下去"再塞普通僵尸。
        ///   通用（经典/陆地/裸地/沙漠）：普通 / 路障 / 铁桶
        ///   泳池：救生圈 / 路障救生圈 / 铁桶救生圈
        ///   雪地：雪地普通僵尸
        ///
        /// 多词条场景（裸地泳池 = bare + pool）会把各池基础怪并在一起：
        /// 既保留裸地的陆战杂兵，又补上泳池三个基础怪。同一僵尸只加一次。
        /// 不占"随机组"名额，固定排在第 0 个。
        /// </summary>
        internal static ZombieGroups.Group BuildBaseGroup(string[] poolIds, int tier)
        {
            if (poolIds == null || poolIds.Length == 0) poolIds = new[] { "classic" };

            // 名字用地图组的中文名拼起来（MapGroups 里有对照），不要直接把 id 拼进去
            var names = new List<string>();
            foreach (var id in poolIds)
                names.Add(MapGroups.Get(id)?.Name ?? id);

            var g = new ZombieGroups.Group
            {
                Id = "base_" + string.Join("_", poolIds),
                Name = "基础-" + string.Join("+", names),
                Tier = tier,
            };

            var added = new HashSet<int>();
            foreach (var poolId in poolIds)
                foreach (var e in BaseEntriesFor(poolId))
                    if (added.Add(e.Zombie)) g.Entries.Add(e);

            return g;
        }

        /// <summary>单个地图词条的基础出怪条目。</summary>
        private static List<ZombieGroups.Entry> BaseEntriesFor(string mapId)
        {
            var list = new List<ZombieGroups.Entry>();
            switch (mapId)
            {
                case "pool":
                    list.Add(MakeEntry(11, 1, 3500f, 1));   // 救生圈
                    list.Add(MakeEntry(12, 2, 2000f, 1));   // 路障救生圈
                    list.Add(MakeEntry(13, 3, 1000f, 3));   // 铁桶救生圈
                    break;

                case "snow":
                    list.Add(MakeEntry(84, 1, 5000f, 1));   // 雪地普通僵尸
                    break;

                default:
                    list.Add(MakeEntry(0, 1, 6500f, 1));    // 普通
                    list.Add(MakeEntry(2, 2, 3000f, 1));    // 路障
                    list.Add(MakeEntry(4, 4, 1500f, 3));    // 铁桶（第 3 波起）
                    break;
            }
            return list;
        }

        private static ZombieGroups.Entry MakeEntry(int zombie, int budgetCost, float rollThreshold, int minWave)
            => new ZombieGroups.Entry
            {
                Zombie = zombie,
                BudgetCost = budgetCost,
                RollThreshold = rollThreshold,
                MinWave = minWave,
            };

        // 同一场内按编号和显示名去重。不同配置对象可能共用编号，精英跨档也可能同名。
        internal static bool SameGroup(ZombieGroups.Group a, ZombieGroups.Group b)
        {
            return ReferenceEquals(a, b) ||
                (!string.IsNullOrWhiteSpace(a.Id) && string.Equals(a.Id.Trim(), b.Id?.Trim(), StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(a.Name) && string.Equals(a.Name.Trim(), b.Name?.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// 抽一个普通怪组：tier 必须精确相等 + 任一地图词条允许 + 未被排除。
        /// 没有候选就返回 null（不做兜底 —— 怪组表是手写的，写错就该暴露）。
        /// </summary>
        internal static ZombieGroups.Group PickAtTier(string[] poolIds, int tier, List<ZombieGroups.Group> exclude, bool restoring = false)
        {
            var idx = new List<ZombieGroups.Group>();
            foreach (var g in ZombieGroups.Normal)          // 只看普通组，Boss 组不在这里
            {
                if (g.Tier != tier || !g.AllowedOnAny(poolIds)) continue;
                if (exclude.Exists(other => SameGroup(other, g))) continue;
                // 同名不同 ID 的变体都可参与首抽；抽中其一后，仅在本关排除同名组。
                // 候选池只合并重复 ID，避免表中靠后的合法变体永远抽不到。
                if (!string.IsNullOrWhiteSpace(g.Id) && idx.Exists(other =>
                    string.Equals(other.Id?.Trim(), g.Id.Trim(), StringComparison.OrdinalIgnoreCase))) continue;
                idx.Add(g);
            }
            if (idx.Count == 0) return null;
            // 旧存档补位使用稳定顺序，避免反复读档重抽。
            return restoring ? idx[0] : idx[Rng.Next(idx.Count)];
        }

        /// <summary>
        /// 泳池保底（2026-12-29）：泳池地图组的三组随机怪里，必须至少有一组是"泳池专属组"
        /// （配置里 maps 含 pool，通用组 maps 为空不算）。基础组只有三个救生圈杂兵，排在第 0 位，不参与。
        /// 换组从最后一组开始，避免动到精英升档的前几组；表里确实没有可用 pool 组时只报 warning。
        /// </summary>
        internal static void EnsurePoolGroup(string[] poolIds, List<ZombieGroups.Group> groups, int tier)
        {
            bool isPool = false;
            if (poolIds != null) foreach (var id in poolIds) if (id == "pool") isPool = true;
            if (!isPool || groups == null || groups.Count < 2) return;
            for (int i = 1; i < groups.Count; i++)
                if (groups[i] != null && groups[i].Maps.Contains("pool")) return;

            for (int i = groups.Count - 1; i >= 1; i--)
            {
                var g = PickPoolGroup(groups[i] != null ? groups[i].Tier : tier, groups);
                if (g == null) continue;
                Plugin.Log.LogInfo($"[怪组] 泳池保底：第 {i} 组「{groups[i]?.Name}」→「{g.Name}」(tier {g.Tier})");
                groups[i] = g;
                return;
            }
            Plugin.Log.LogWarning("[怪组] 泳池保底失败：WanderGroups.txt 里没有可替换的 pool 专属组");
        }

        /// <summary>抽一个 pool 专属组：Maps 必须含 pool。先同档，再逐档向下、向上找。</summary>
        private static ZombieGroups.Group PickPoolGroup(int tier, List<ZombieGroups.Group> exclude)
        {
            for (int step = 0; step <= 6; step++)
            {
                var tryTiers = step == 0 ? new[] { tier } : new[] { tier - step, tier + step };
                foreach (int t in tryTiers)
                {
                    if (t < 1) continue;
                    var idx = new List<ZombieGroups.Group>();
                    foreach (var g in ZombieGroups.Normal)
                    {
                        if (g.Tier != t || !g.Maps.Contains("pool")) continue;
                        if (exclude.Exists(other => SameGroup(other, g))) continue;
                        if (!string.IsNullOrWhiteSpace(g.Id) && idx.Exists(other =>
                            string.Equals(other.Id?.Trim(), g.Id.Trim(), StringComparison.OrdinalIgnoreCase))) continue;
                        idx.Add(g);
                    }
                    if (idx.Count > 0) return idx[Rng.Next(idx.Count)];
                }
            }
            return null;
        }

        /// <summary>抽一个 Boss 组：只取 tier ≤ 章档里最高的一档（同章节难度）。</summary>
        private static ZombieGroups.Group PickBoss(string[] poolIds, int maxTier)
        {
            var idx = new List<ZombieGroups.Group>();
            int best = -1;
            foreach (var g in ZombieGroups.Bosses)
            {
                if (!g.AllowedOnAny(poolIds)) continue;
                if (g.Tier > maxTier) continue;

                if (g.Tier > best) { best = g.Tier; idx.Clear(); }
                if (g.Tier == best) idx.Add(g);
            }
            if (idx.Count == 0) return null;
            return idx[Rng.Next(idx.Count)];
        }
    }

    // ======================================================================
    // 5. GroupLoader —— 数据文件加载
    // ======================================================================

    internal static class GroupLoader
    {
        internal const string FileName = "WanderGroups.txt";
        internal const string BossFileName = "WanderBosses.txt";
        internal const string ResourceName = "WanderGroups.txt";
        internal const string BossResourceName = "WanderBosses.txt";

        internal static string Path => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, FileName);

        internal static void Load()
        {
            try
            {
                // ---- 普通怪组 ----
                if (!File.Exists(Path))
                {
                    string builtin = ReadResource();
                    if (!string.IsNullOrEmpty(builtin))
                    {
                        File.WriteAllText(Path, builtin, new UTF8Encoding(false));
                        Plugin.Log.LogInfo("[僵尸组] 已生成默认文件: " + Path);
                    }
                }

                string groupText = File.Exists(Path) ? File.ReadAllText(Path) : ReadResource();
                int normalGroupCount = ZombieGroups.Parse(groupText);

                // ---- Boss 组（独立文件）----
                string bossPath = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, BossFileName);
                if (!File.Exists(bossPath))
                {
                    string bossBuiltin = ReadResource(BossResourceName);
                    File.WriteAllText(bossPath, string.IsNullOrEmpty(bossBuiltin) ? BossHeader : bossBuiltin,
                        new UTF8Encoding(false));
                    Plugin.Log.LogInfo("[僵尸组] 已生成 Boss 文件: " + bossPath);
                }

                string bossText = File.ReadAllText(bossPath);
                int bossGroupCount = ZombieGroups.Parse(bossText, true);

                Plugin.Log.LogInfo($"[僵尸组] 普通组 {normalGroupCount} 个（{Path}）");
                Plugin.Log.LogInfo($"[僵尸组] Boss 组 {bossGroupCount} 个（{bossPath}）");
                foreach (var group in ZombieGroups.All) Plugin.Log.LogInfo($"[僵尸组] {group}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[僵尸组] 加载失败: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>Boss 文件表头（只列当前真正在用的字段）。</summary>
        private static readonly string BossHeader =
            "# Boss 组：只在【旗帜波】和【最后一波】刷" + Environment.NewLine +
            "# 字段：id=组ID  name=名称  tier=强度档" + Environment.NewLine +
            "#       zombies: zombie=僵尸ID  count=数量  mult=血量倍率  spawn=flag(每10波)/end(最后一波)" + Environment.NewLine +
            "#                increase=每面旗数量递增：第 i 面旗刷 count+increase*i（count 可为负 → 前面几面旗不刷）" + Environment.NewLine;

        private static string ReadResource(string name = null)
        {
            try
            {
                var asm = typeof(GroupLoader).Assembly;
                using (var s = asm.GetManifestResourceStream(name ?? ResourceName))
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
    // 6. WavePicker —— 每波点数预算与抽取
    // ======================================================================

    /// <summary>
    /// 【接管刷怪】决定每一波出哪些僵尸。
    ///
    /// 职责边界：
    ///   本类只负责"某一波刷什么"（点数预算 + 权重抽取 + 旗帜波额外刷新）；
    ///   关卡数据组装（波数/场景/卡数/OrderedSpawns 包装）在 Plugin.BuildLevelData 里，
    ///   那边只调用 PickWaveZombies 拿名单。
    /// </summary>
    internal static class WavePicker
    {
        /// <summary>按点数规则抽一波的僵尸名单。</summary>
        internal static List<int> PickWaveZombies(NodePlan plan, int wave)
        {
            var result = new List<int>();
            try
            {
                if (plan == null) return result;

                double budget = Budget(plan, wave);

                var entries = EntriesFor(plan, wave);
                if (entries.Count == 0) return result;   // 生成期已校验并告警，运行时不兜底

                // 按预算反复抽，直到买不起（买不起就空波，不再"至少给一只"）
                while (true)
                {
                    var pick = WeightedPick(entries, budget);
                    if (pick == null) break;
                    result.Add(pick.Zombie);
                    ZombieGroups.Enqueue(wave, pick.Zombie, pick.Mult, pick.Size);   // 每次出生独立
                    budget -= Math.Max(1, pick.BudgetCost);
                }

                // 旗帜波：额外刷新（flagSpawn，不占点数）
                // 同样受 minWave 限制：还没到该条目的最小波次就不刷
                if (wave % 10 == 0)
                {
                    foreach (var g in plan.Groups)
                    {
                        foreach (var en in g.Entries)
                        {
                            if (en.MinWave > wave) continue;
                            for (int i = 0; i < en.FlagSpawn; i++)
                            {
                                result.Add(en.Zombie);
                                ZombieGroups.Enqueue(wave, en.Zombie, en.Mult, en.Size);
                            }
                        }
                    }
                }

                // Boss：旗帜波/最后一波，走同一套 wave 语义（不占点数）
                ZombieGroups.AppendBossWave(plan.BossGroup, result, wave, plan.MaxWave);

                // 探针：本波"计划名单" vs 实际出生名单，用来查基础组为什么没出现
                if(!ExpeditionMap.InBattle && Probe.On) Probe.Log($"[探针/计划] 第{wave}波 预算={budget:F0} 名单=[{string.Join(",", result)}] 候选={entries.Count}");
                if (!ExpeditionMap.InBattle && Probe.On && wave == 1)
                {
                    var detail = new StringBuilder();
                    foreach (var e in entries)
                        detail.Append(e.Zombie).Append("(w").Append(e.RollThreshold).Append(",mv").Append(e.MinWave).Append(") ");
                    Probe.Log("[探针/计划] 候选明细: " + detail);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[出怪] 抽取失败: " + e.Message); }
            return result;
        }

        /// <summary>
        /// 该波的点数预算：曲线（配置 [Spawn]）→ 乘地图组系数 → 向下取整。
        /// 公式：min(上限, 基础 + 涨幅×(波次-1))，三项都随天数增长。
        /// </summary>
        private static double Budget(NodePlan plan, int wave)
        {
            // 累计天数（跨章节累加）：2-1 = 6，而不是回到 0
            double day = (Plugin.Chapter - 1) * NodeGenerator.NodesPerChapter + Plugin.FloorIndex;
            // 三项都按章做线性增长：第 N 章 ×(1 + Increase×(N-1))
            double chk = Plugin.Chapter - 1;
            // 六条刷怪属性按当前难度取档（普通/困难/炼狱）
            double baseP = (DifficultyKit.BasePoints + DifficultyKit.BasePerDay * day)
                           * (1.0 + DifficultyKit.BaseIncrease * chk);
            double stepP = (DifficultyKit.WaveStep + DifficultyKit.StepPerDay * day)
                           * (1.0 + DifficultyKit.StepIncrease * chk);
            double capP = (DifficultyKit.Cap + DifficultyKit.CapPerDay * day)
                          * (1.0 + DifficultyKit.CapIncrease * chk);

            // 关卡内的"总刷怪倍率"：每过一面旗 +FlagRampPerFlag。
            // 前期减压靠基础数值本身（SpawnBasePoints / SpawnWaveStep）压低，不再额外乘整关系数。
            int flagsPassed = (wave - 1) / 10;
            double waveRamp = 1.0 + CfgUtil.F(Plugin.FlagRampPerFlag, 0.1f) * flagsPassed;

            double budget = Math.Min(capP, (baseP + stepP * (wave - 1)) * waveRamp);

            // 旗帜波加压：非 Boss 关的旗帜波，在单波上限之上再乘一个系数。
            // 放在上限之后乘——否则后期预算本来就被 cap 压住，旗帜波会完全加了等于没加。
            if (wave % 10 == 0 && plan.BossGroup == null)
                budget *= CfgUtil.F(Plugin.FlagWaveFactor, 1.5f);

            // 地图组出怪系数：裸地 ×0.8、雪地/沙漠 ×0.65，向下取整，最低 1
            double factor = SceneModifiers.SpawnFactor(plan.Scene);
            if (factor < 1.0 && factor > 0)
            {
                budget = Math.Floor(budget * factor);
                if (budget < 1) budget = 1;
            }
            return budget;
        }

        /// <summary>本波可用的怪条目（受 minWave 限制）。</summary>
        private static List<ZombieGroups.Entry> EntriesFor(NodePlan plan, int wave)
        {
            var entries = new List<ZombieGroups.Entry>();
            foreach (var g in plan.Groups)
                foreach (var e in g.Entries)
                    if (e.MinWave <= wave) entries.Add(e);
            return entries;
        }

        /// <summary>
        /// 在预算内按权重抽一条；抽不到返回 null（预算不够 / 没有正权重条目）。
        /// 约定：rollThreshold &lt;= 0 的条目**不参与随机抽取**（只靠 flagSpawn / Boss 波等额外路径出现）。
        /// </summary>
        private static ZombieGroups.Entry WeightedPick(List<ZombieGroups.Entry> entries, double budget)
        {
            var pool = new List<ZombieGroups.Entry>();
            double total = 0;
            foreach (var e in entries)
            {
                if (e.RollThreshold <= 0f) continue;      // 权重 0/负 = 不随机抽（留给 flagSpawn）
                int cost = Math.Max(1, e.BudgetCost);     // 0 会被当成免费导致死循环
                if (cost > budget) continue;

                pool.Add(e);
                total += e.RollThreshold;
            }
            if (pool.Count == 0) return null;

            var rng = NodeGenerator.Rng;   // 复用同一个随机源，避免同帧同种子
            double roll = rng.NextDouble() * total;
            foreach (var e in pool)
            {
                roll -= e.RollThreshold;
                if (roll <= 0) return e;
            }
            return pool[pool.Count - 1];
        }
    }

    // ======================================================================
    // 7. Plugin 部分类 —— 关卡数据组装
    // ======================================================================

    public partial class Plugin
    {
        private static GameLevel.LevelData _cachedLevel;

        /// <summary>
        /// 把本关关卡数据交给游戏。游戏每帧都会来取，所以缓存一份，换关时由 InvalidateLevel() 清掉。
        /// </summary>
        internal static GameLevel.LevelData GetLevelData()
        {
            if (_cachedLevel == null) _cachedLevel = BuildLevelData();
            return _cachedLevel;
        }

        /// <summary>换关/换天时清缓存（下次取会重建）。</summary>
        internal static void InvalidateLevel()
        {
            PreviewTrace.Reset();
            _cachedLevel = null;
            ZombieGroups.ClearPending();
            LevelData_SpawnConfig_Patch.Invalidate();
        }

        /// <summary>
        /// 组装关卡数据：场景 / 波数 / 卡数 / 出怪倍率 / OrderedSpawns。
        /// 每波刷什么交给 WavePicker，这里只负责包成游戏要的结构。
        /// </summary>
        internal static GameLevel.LevelData BuildLevelData()
        {
            var d = new GameLevel.LevelData();
            d.Name = LevelNames.Title(Chapter, NodeGenerator.DayIndex(FloorIndex));   // 火堆不占天数
            d.LevelType = LevelType.CustomLevel;
            d.LevelNumber = CurrentLevelNumber;

            var plan = CurrentPlan;
            bool test = TestMode != null && TestMode.Value;

            d.SceneType = plan != null ? plan.Scene : SceneType.Day;
            d.MaxWave = plan != null ? plan.MaxWave : MaxWaveForChapter(Chapter);
            d.CardCount = 14;

            try
            {
                d.Config = new GameLevel.BoardConfig();
                d.Config.zombieCountMultiplier = ZombieCountMultiplier.Value;
                Log.LogInfo($"[Wander] 每波出怪量倍率 = {d.Config.zombieCountMultiplier}");
            }
            catch (Exception e) { Log.LogWarning("[Wander] BoardConfig: " + e.Message); }

            // ---- 测试模式：不绕弯，直接 1 波 1 普僵收工 ----
            if (test)
            {
                d.MaxWave = 1;
                var one = new Il2CppSystem.Collections.Generic.List<OrderedSpawn>();
                var os = new OrderedSpawn();
                os.wave = 1;
                var zs = new Il2CppSystem.Collections.Generic.List<ZombieType>();
                zs.Add(ZombieType.NormalZombie);
                os.zombies = zs;
                one.Add(os);
                d.OrderedSpawns = one;
                d.SpawnZombies = new Il2CppSystem.Collections.Generic.List<ZombieType>();
                d.SpawnZombies.Add(ZombieType.NormalZombie);   // 预览用
                Log.LogInfo("[测试模式] 1 波，1 只普僵（原生池只用于预览）");
                return d;
            }

            // ---- 原生出怪池：**要填**，因为游戏的"出怪预览"读它 ----
            //      实际刷怪由下面的 OrderedSpawns 接管，这个池不会真的刷怪。
            var pool = new Il2CppSystem.Collections.Generic.List<ZombieType>();
            var seen = new HashSet<int>();
            if (plan != null)
            {
                foreach (var g in plan.Groups)
                    foreach (var e in g.Entries)
                        if (seen.Add(e.Zombie)) pool.Add((ZombieType)e.Zombie);
                if (plan.BossGroup != null)
                    foreach (var e in plan.BossGroup.Entries)
                        if (seen.Add(e.Zombie)) pool.Add((ZombieType)e.Zombie);
            }
            if (pool.Count == 0) Log.LogWarning("[Wander] 本关没有可预览的僵尸（怪组为空？）");
            d.SpawnZombies = pool;

            // ---- 每一波出什么 ----
            if (plan != null)
            {
                try
                {
                    var ordered = new Il2CppSystem.Collections.Generic.List<OrderedSpawn>();
                    for (int w = 1; w <= d.MaxWave; w++)
                    {
                        var os = new OrderedSpawn();
                        os.wave = w;
                        var list = new Il2CppSystem.Collections.Generic.List<ZombieType>();
                        // 普通怪 + Boss 都在 WavePicker 里产生（Boss 由组内 spawn/count 决定波次）
                        foreach (int id in WavePicker.PickWaveZombies(plan, w)) list.Add((ZombieType)id);

                        os.zombies = list;
                        ordered.Add(os);
                    }
                    d.OrderedSpawns = ordered;
                    Log.LogInfo($"[Wander] 接管波次 {d.MaxWave} 条（点数制抽取）");
                }
                catch (Exception e)
                {
                    ZombieGroups.ClearPending(); // 未成功提交的波表不能给实际出生提供属性。
                    Log.LogWarning("[Wander] OrderedSpawns 设置失败: " + e.Message);
                }
            }

            // ---- 探针：关卡实际配置 ----
            Probe.Log($"[探针/关卡] {d.Name} 场景={d.SceneType} 波数={d.MaxWave} 卡槽={d.CardCount}");
            if (plan != null)
                Probe.Log($"[探针/关卡] 组: {plan.GroupNames}");
            PreviewTrace.Begin(plan,d);

            return d;
        }
    }

    // ======================================================================
    // 8. Harmony 补丁（按执行顺序：关卡交接 → 数据补齐 → 数值改写 → 出生修正）
    // ======================================================================

    /// <summary>游戏来要关卡数据时，把我们的关卡塞回去。</summary>
    [HarmonyPatch(typeof(GameLevel.LevelRegistry), "TryGetLevel")]
    public static class LevelRegistry_TryGetLevel_Patch
    {
        static void Postfix(LevelType levelType, int levelNumber,
                            ref GameLevel.LevelData levelData, ref bool __result)
        {
            try
            {
                if (!Plugin.InWanderRun) return;
                if (levelType != LevelType.CustomLevel) return;

                // 只接管我们的编号；无条件覆盖（存档里可能已有同号关卡）
                if (ExpeditionMap.InBattle && levelNumber!=Plugin.CurrentLevelNumber) return;
                if (!Plugin.IsOursLevel(levelNumber))
                {
                    Plugin.Log.LogInfo("[Wander] 游戏查询 CustomLevel " + levelNumber + "，不是我们的，放行");
                    return;
                }

                levelData = Plugin.GetLevelData();
                __result = true;
                if (!Plugin.LevelHandoffLogged)
                {
                    Plugin.LevelHandoffLogged = true;
                    Plugin.Log.LogInfo("[Wander] 已把自定义关卡交给游戏（后续不再打印）");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Wander] TryGetLevel 异常: " + e.Message);
            }
        }
    }

    /// <summary>补 SpawnConfig：原生 NewZombieUpdate 需要这张表（Boss 不进，走 OrderedSpawns）。</summary>
    [HarmonyPatch(typeof(GameLevel.LevelData), "get_SpawnConfig")]
    public static class LevelData_SpawnConfig_Patch
    {
        private static SpawnZombieConfig _config;

        internal static void Invalidate() { _config = null; }

        internal static SpawnZombieConfig Build()
        {
            if (_config != null) return _config;

            var cfg = new SpawnZombieConfig();
            var dict = new Il2CppSystem.Collections.Generic.Dictionary<ZombieType, Il2CppSystem.ValueTuple<int, int>>();

            // 按本关抽到的怪组生成：僵尸类型 → (最小波次, 权重)
            var plan = Plugin.CurrentPlan;
            if (plan != null)
            {
                foreach (var g in plan.Groups)
                    foreach (var e in g.Entries)
                    {
                        var zt = (ZombieType)e.Zombie;
                        int roll = Math.Max(1, (int)e.RollThreshold);
                        dict[zt] = new Il2CppSystem.ValueTuple<int, int>(1, roll);
                    }

                // Boss 不进原生池：它由 AppendBossWave 追加到 OrderedSpawns（旗帜波/最后一波）。
                // 塞进原生池会让 Boss 变成"第 1 波起的普通怪"（Boss 条目没有 rollThreshold）。
            }

            if (dict.Count == 0)
                dict[ZombieType.NormalZombie] = new Il2CppSystem.ValueTuple<int, int>(1, 50000);

            cfg.minWaveSpawnConfig = dict;
            _config = cfg;

            Plugin.Log.LogInfo($"[Wander] 出怪限制: {dict.Count} 种僵尸（按本关怪组生成）");
            return _config;
        }

        static void Postfix(GameLevel.LevelData __instance, ref SpawnZombieConfig __result)
        {
            try
            {
                if (!Plugin.InWanderRun) return;
                if (__result != null) return;          // 游戏自己有配置就不动
                if (__instance == null) return;
                if (__instance.LevelType != LevelType.CustomLevel) return;
                if (!Plugin.IsOursLevel(__instance.LevelNumber)) return;
                if (ExpeditionMap.InBattle && __instance.LevelNumber!=Plugin.CurrentLevelNumber) return;

                __result = Build();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Wander] SpawnConfig 补丁异常: " + e.Message);
            }
        }
    }

    /// <summary>波数由 WaveManager.GetMaxWave 现算，按章节波数改写。</summary>
    [HarmonyPatch(typeof(WaveManager), nameof(WaveManager.GetMaxWave))]
    public static class WaveManager_GetMaxWave_Patch
    {
        static void Postfix(LevelType levelType, int level, ref int __result)
        {
            try
            {
                if (!Plugin.InWanderRun) return;
                if (levelType != LevelType.CustomLevel) return;
                if (!Plugin.IsOursLevel(level) || (ExpeditionMap.InBattle && level!=Plugin.CurrentLevelNumber)) return;

                int target = Plugin.TestMode != null && Plugin.TestMode.Value
                    ? 1
                    : Plugin.MaxWaveForChapter(Plugin.Chapter);
                Plugin.Log.LogInfo($"[Wander] 波数改写: {__result} -> {target} " +
                    (Plugin.TestMode != null && Plugin.TestMode.Value
                        ? "(测试模式)"
                        : $"(第{Plugin.Chapter}章 第{Plugin.FloorIndex + 1}/{Plugin.Floors}层)"));
                __result = target;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Wander] 波数改写异常: " + e.Message);
            }
        }
    }

    /// <summary>
    /// 按当前节点的怪组设置血量倍率（ZombieData 出口，只对本关生效）。普通组与 Boss 组都生效。
    ///
    /// ⚠ 共享引用坑（已实锤）：
    ///   GetZombieData 返回的是全局静态字典 zombieDataDic 里的**同一引用**，
    ///   直接改 __result 会把倍率**永久写进共享字典** —— 下一章再乘一次，跨章滚雪球
    ///   （第3章×3 后字典里就是 300，第4章从 300 起乘变 900）。
    ///   ResetLog() 只清日志去重，没有任何还原作用。
    ///   所以必须先克隆再改克隆体，共享字典里的原值保持不动。
    /// </summary>
    [HarmonyPatch(typeof(ZombieDataManager), "GetZombieData")]
    public static class ZombieData_PlanMult_Patch
    {
        private static readonly HashSet<int> _loggedTypes = new HashSet<int>();

        internal static void ResetLog() { _loggedTypes.Clear(); }

        static void Postfix(ZombieType zombieType, ZombieDataManager.ZombieData __result)
        {
            try
            {
                if (!Plugin.InWanderRun) return;
                if (__result == null) return;
                var plan = Plugin.CurrentPlan;
                if (plan == null) return;

                // 2026-12-07：血量倍率改到 Zombie.Start 按"每一次出生"应用（见 Zombie_Size_Patch），
                // 这里不再按类型乘，否则会二次应用。
                return;

                #pragma warning disable CS0162
                float mult = ZombieGroups.BossHealthMult(plan.BossGroup, (int)zombieType);
                string src = "Boss";
                if (mult <= 0f)
                {
                    mult = ZombieGroups.HealthMultInGroups(plan.Groups, (int)zombieType);
                    src = "组";
                }
                if (mult <= 0f) return;
                if (mult <= 0.01f || Math.Abs(mult - 1f) < 0.001f) return;
                #pragma warning restore CS0162

                if (!_loggedTypes.Add((int)zombieType)) return;
                Probe.Log($"[探针/倍率] 僵尸{(int)zombieType} 血量 ×{mult:0.##} → {__result.theMaxHealth}（{src}）");

                // 克隆后再改：共享字典里的原始数据不被污染，跨章不累积
                var copy = new ZombieDataManager.ZombieData(__result);
                copy.theMaxHealth = (int)(copy.theMaxHealth * mult);
                copy.theFirstArmorMaxHealth = (int)(copy.theFirstArmorMaxHealth * mult);
                copy.theSecondArmorMaxHealth = (int)(copy.theSecondArmorMaxHealth * mult);
                __result = copy;
            }
            catch { }
        }
    }

    /// <summary>
    /// 锁难度：跟旅行炼狱一样，进场后不能改。我们锁 3（0 起算第四档）。
    /// 顺带打开旅行植物开关（boardTag 是 struct：取副本→改→写回）。
    /// </summary>
    [HarmonyPatch(typeof(Board), nameof(Board.Start))]
    public static class Board_Start_LockDifficulty_Patch
    {
        static void Postfix(Board __instance)
        {
            try
            {
                if (__instance == null) return;
                if (!Plugin.InWanderRun) return;

                ExpeditionMap.AttachBoard(__instance);
                Plugin.Entering = false;
                __instance.lockedDifficulty = ExpeditionMap.BattleDifficulty;

                // 允许携带旅行模式植物（火红莲女王 / 狙击等）：我们的关卡不走自定义关卡 JSON，
                // BoardTag 的开关默认 false → 卡片灰掉不可选。
                try
                {
                    var bt = __instance.boardTag;
                    bt.enableTravelPlant = true;
                    bt.enableAllTravelPlant = true;
                    __instance.boardTag = bt;
                    Plugin.Log.LogInfo("[Wander] 已开启旅行植物（boardTag.enableAllTravelPlant）");
                }
                catch (Exception ex) { Plugin.Log.LogWarning("[Wander] 开启旅行植物失败: " + ex.Message); }
                Plugin.Log.LogInfo($"[Wander] 难度已锁定 = {__instance.lockedDifficulty}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Wander] 锁难度失败: " + e.Message);
            }
        }
    }

    // ---- 僵尸出生时的修正（同一个 Zombie.Start，各自独立职责） ----

    /// <summary>
    /// 僵尸体型：只对"配了 size 的怪组条目"生效（同一个僵尸在不同组里可以不同大小）。
    /// 数据写在 WanderGroups.txt / WanderBosses.txt 的 zombies 条目上：
    ///     { "zombie": 87, "count": 5, "mult": 1, "spawn": "end", "size": 1.5 }
    /// </summary>
    [HarmonyPatch(typeof(Zombie), "Start")]
    public static class Zombie_Size_Patch
    {
        static readonly HashSet<int> _applied = new HashSet<int>();

        static void Postfix(Zombie __instance)
        {
            Apply(__instance, false);
        }

        /// <summary>
        /// 对单只僵尸应用当前关卡的倍率/体型。CreateZombie.SetZombie 后也会调用一次，
        /// 覆盖不走 Zombie.Start 的生成路径（如 244 这类被技能批量召唤出来的僵尸）。
        /// </summary>
        internal static void Apply(Zombie __instance, bool requireHealth = true)
        {
            try
            {
                if (!Plugin.InWanderRun) return;
                if (__instance == null) return;

                int instanceId;
                try { instanceId = __instance.GetInstanceID(); } catch { return; }
                if (_applied.Contains(instanceId)) return;

                long initialMaxHp = 0;
                try { initialMaxHp = __instance.theMaxHealth; } catch { }
                if (requireHealth && initialMaxHp <= 0) return;

                var plan = Plugin.CurrentPlan;
                int type = (int)__instance.theZombieType;

                int wave = -1;
                try { if (Board.Instance != null) wave = Board.Instance.theWave; } catch { }

                float mult = 1f, size = 1f;
                // 优先：这一次出生的独立记录（抽波次时就写好了）
                if (ZombieGroups.TryDequeue(wave, type, out var meta))
                {
                    mult = meta.Mult > 0f ? meta.Mult : 1f;
                    size = meta.Size > 0f ? meta.Size : 1f;
                }
                else if (plan != null)
                {
                    // 回退：旧的按类型查关卡（没走我们出怪路径的僵尸）
                    size = plan.SizeOf(type);
                    mult = ZombieGroups.BossHealthMult(plan.BossGroup, type);
                    if (mult <= 0f) mult = ZombieGroups.HealthMultInGroups(plan.Groups, type);
                    if (mult <= 0f) mult = 1f;
                }

                // ---- 血量倍率 ----
                if (Math.Abs(mult - 1f) > 0.001f && mult > 0f)
                {
                    try
                    {
                        long maxHp = __instance.theMaxHealth;
                        if (maxHp > 0)
                        {
                            long hp = Math.Max(1L, (long)(maxHp * mult));
                            __instance.theMaxHealth = hp;
                            __instance.theHealth = hp;
                        }
                    }
                    catch { }
                    try
                    {
                        int a1 = __instance.theFirstArmorMaxHealth;
                        if (a1 > 0)
                        {
                            int na = Math.Max(1, (int)(a1 * mult));
                            __instance.theFirstArmorMaxHealth = na;
                            __instance.theFirstArmorHealth = na;
                        }
                    }
                    catch { }
                    try
                    {
                        int a2 = __instance.theSecondArmorMaxHealth;
                        if (a2 > 0)
                        {
                            int na = Math.Max(1, (int)(a2 * mult));
                            __instance.theSecondArmorMaxHealth = na;
                            __instance.theSecondArmorHealth = na;
                        }
                    }
                    catch { }
                }

                // ---- 体型 ----
                if (size > 0f && Math.Abs(size - 1f) > 0.001f)
                {
                    var tr = __instance.transform;
                    if (tr != null)
                    {
                        var s = tr.localScale;
                        tr.localScale = new UnityEngine.Vector3(s.x * size, s.y * size, s.z * size);
                    }
                }

                _applied.Add(instanceId);
                if (ZombieSizeLog.Add(type))
                    Plugin.Log.LogInfo($"[出生修正] {__instance.theZombieType} 血量×{mult:0.##} 体型×{size:0.##}");
            }
            catch { }
        }
    }

    /// <summary>
    /// 所有走 CreateZombie.SetZombie 的生成路径（含 Boss 技能一次召唤几十只的情况）
    /// 在返回时就套用血量倍率/体型；不依赖具体僵尸类是否 override Start 或 Start 调用时序。
    /// </summary>
    [HarmonyPatch(typeof(CreateZombie), "SetZombie")]
    public static class Zombie_SpawnMult_Patch
    {
        static void Postfix(Zombie __result)
        {
            if (__result == null) return;
            Zombie_Size_Patch.Apply(__result, true);
        }
    }

    [HarmonyPatch(typeof(CreateZombie), "SetZombieWithMindControl")]
    public static class Zombie_SpawnMultMind_Patch
    {
        static void Postfix(Zombie __result)
        {
            if (__result == null) return;
            Zombie_Size_Patch.Apply(__result, true);
        }
    }

    /// <summary>244 究极万年不化骨 override 了 Start；直接补一层，保证 4 阶段 Boss 也吃到倍率。</summary>
    [HarmonyPatch(typeof(UltimateSwordZombie), "Start")]
    public static class UltimateSword_StartMult_Patch
    {
        static void Postfix(UltimateSwordZombie __instance)
        {
            if (__instance == null) return;
            Zombie_Size_Patch.Apply(__instance, false);
        }
    }

    /// <summary>体型日志去重：同一类型只打一次（避免每次刷怪刷屏）。</summary>
    internal static class ZombieSizeLog
    {
        private static readonly HashSet<int> _logged = new HashSet<int>();

        internal static bool Add(int zombieId)
        {
            lock (_logged) return _logged.Add(zombieId);
        }
    }

    /// <summary>
    /// 局内强度递增（[Wander] StrengthPerWave，默认 0 = 关）：
    /// 僵尸出生时按波次放大本体血 + 护甲。
    /// 原来混在 Zombie_Start_HealthProbe_Patch 里，已拆出 —— 探针只管看，功能单独成补丁。
    /// </summary>
    [HarmonyPatch(typeof(Zombie), nameof(Zombie.Start))]
    public static class Zombie_StrengthPerWave_Patch
    {
        static void Postfix(Zombie __instance)
        {
            try
            {
                if (!Plugin.InWanderRun) return;
                if (__instance == null) return;

                float step = Plugin.StrengthPerWave != null ? Plugin.StrengthPerWave.Value : 0f;
                if (step <= 0f) return;

                int wave = -1;
                try { if (Board.Instance != null) wave = Board.Instance.theWave; } catch { }
                if (wave <= 1) return;

                float factor = 1f + (wave - 1) * step;
                try
                {
                    long newMax = (long)(__instance.theMaxHealth * factor);
                    __instance.theMaxHealth = newMax;
                    __instance.theHealth = newMax;

                    if (__instance.theFirstArmorMaxHealth > 0)
                    {
                        int a1 = (int)(__instance.theFirstArmorMaxHealth * factor);
                        __instance.theFirstArmorMaxHealth = a1;
                        __instance.theFirstArmorHealth = a1;
                    }
                    if (__instance.theSecondArmorMaxHealth > 0)
                    {
                        int a2 = (int)(__instance.theSecondArmorMaxHealth * factor);
                        __instance.theSecondArmorMaxHealth = a2;
                        __instance.theSecondArmorHealth = a2;
                    }

                    Plugin.Log.LogInfo($"[Wander/强度] 第{wave}波 ×{factor:F2}: " +
                                       $"血={newMax} 护甲={__instance.theFirstArmorMaxHealth}");
                }
                catch (Exception e) { Plugin.Log.LogWarning("[Wander] 强度递增失败: " + e.Message); }
            }
            catch { }
        }
    }

    /// <summary>
    /// 让游戏的"本波剩余血量"把我们刷的怪算进去。
    ///
    /// 背景：关卡用 OrderedSpawns 交给游戏刷怪，但游戏的 BoardEntity.AddWaveZombie
    /// （把僵尸登记进本波血量）从来不会被调用 → Board.zombieCurrentWaveHealth 一直是 0
    /// → 游戏每次都判定"本波已清空"，于是一波接一波地极限刷新。
    ///
    /// 做法：僵尸出生（Zombie.Start）时，把它的最大血量加进 Board.zombieCurrentWaveHealth。
    /// 只影响流浪局，其它模式不碰。
    /// </summary>
    [HarmonyPatch(typeof(Zombie), nameof(Zombie.Start))]
    public static class ZombieWaveHealth_Patch
    {
        private static readonly HashSet<int> _logged = new HashSet<int>();

        static void Postfix(Zombie __instance)
        {
            try
            {
                if (!Plugin.InWanderRun) return;
                if (__instance == null) return;

                var b = Board.Instance;
                if (b == null) return;

                long hp = 0;
                try { hp = __instance.theMaxHealth; } catch { }
                if (hp <= 0) return;

                float before = 0f;
                try { before = b.zombieCurrentWaveHealth; } catch { }
                b.zombieCurrentWaveHealth = before + hp;

                // 别刷屏：每波只记一次累计
                int wave = 0;
                try { wave = b.theWave; } catch { }
                if (_logged.Add(wave))
                    Plugin.Log.LogInfo(
                        $"[波血修复] 第{wave}波 已计入本波血量：{before:F0} → {b.zombieCurrentWaveHealth:F0}（本次 +{hp}）");
            }
            catch { }
        }
    }
}
