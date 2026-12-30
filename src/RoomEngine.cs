// RoomEngine.cs —— 关卡流程与房间选择
// ┌────────────────────────────────────────────────────────────────┐
// │ 目录（区域顺序固定，找东西先看这里）                              │
// │   1. 名称表        SceneNames / LevelNames / PlantNames         │
// │   2. MapGroups     地图组（自 WaveEngine 迁入）                   │
// │   3. 菜单工具      ChoiceMenuKit（回调创建 / 菜单查找与销毁）     │
// │   4. NativeChoice  三选一（选关 / 地形）                         │
// │   5. DropChoice    掉卡五选一                                   │
// │   6. Plugin 部分类  流程状态机                                   │
// │   7. Harmony 补丁   按生命周期排列                               │
// └────────────────────────────────────────────────────────────────┘
// 调用链：MenuEntry.PickAndEnter → NativeChoice.Show → PopMenu 事后钩子 → ChooseOption
//         → EnterCurrentLevel → CheckClear → 扣耐久 → DropChoice → AfterDrop → BeginNextChoice。

using System;
using System.Collections.Generic;
using System.Text;
using GameLevel.EventNodes;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace Wander
{
    // ======================================================================
    // 1. 名称表 —— 所有"把枚举/数字翻译成人话"的唯一来源
    // ======================================================================

    /// <summary>场景 → 中文名 的唯一来源（RoomEngine / EntryEngine 都调这里）。</summary>
    internal static class SceneNames
    {
        internal static string Of(SceneType s)
        {
            switch (s)
            {
                case SceneType.Day: return "白天";
                case SceneType.Night: return "黑夜";
                case SceneType.Day_6: return "六路白天";
                case SceneType.Night_6: return "六路黑夜";
                case SceneType.River: return "大河奔流";

                case SceneType.Pool: return "泳池";
                case SceneType.NightPool: return "迷雾泳池";
                case SceneType.ReversalPool: return "反转水池";
                case SceneType.BigPool: return "大型水池";

                case SceneType.Travel_roof: return "裸地";
                case SceneType.Travel_roof_night: return "黑夜裸地";
                case SceneType.Roof_Pool: return "泳池裸地";

                case SceneType.Snow_6: return "六路雪地";
                case SceneType.LavaPool: return "熔岩泳池";
                case SceneType.Desert: return "沙漠";

                default: return s.ToString();
            }
        }
    }

    /// <summary>
    /// 关卡命名唯一入口。
    ///   Title：关卡标题（"旅行流浪 2-3"）—— 游戏内关卡名，WaveEngine 建关卡时用
    ///   Scene：场景中文名（"白天"）—— 选关界面 / 入口页展示用
    /// </summary>
    internal static class LevelNames
    {
        /// <summary>关卡名：`（难度）旅行流浪 x-x`，例如「（困难）旅行流浪 2-3」。</summary>
        internal static string Title(int chapter, int floorIndex) =>
            ExpeditionMap.InBattle ? "旅行流浪" :
            $"（{DifficultyKit.Short(DifficultyKit.Current)}）旅行流浪 {chapter}-{floorIndex + 1}";

        internal static string Scene(SceneType s) => SceneNames.Of(s);
    }

    /// <summary>植物 → 中文名（游戏 Lawnf 取名，失败退回枚举名）。</summary>
    internal static class PlantNames
    {
        internal static string Of(PlantType t)
        {
            try { return Lawnf.GetName(t); } catch { return t.ToString(); }
        }
    }

    // ======================================================================
    // 2. MapGroups —— 地图组（自 WaveEngine 迁入：归属跟"选择"走，不只跟"消费"走）
    // ======================================================================

    internal sealed class MapGroup
    {
        internal readonly string Id;
        internal readonly string Name;
        internal readonly int MinChapter;
        internal readonly SceneType[] Scenes;

        /// <summary>出怪量倍率（点数预算 × 这个系数，再向下取整）。</summary>
        internal readonly double SpawnFactor;

        internal MapGroup(string id, string name, int minChapter, double spawnFactor, params SceneType[] scenes)
        {
            Id = id; Name = name; MinChapter = minChapter; SpawnFactor = spawnFactor; Scenes = scenes;
        }

        public override string ToString() => Name;
    }

    internal static class MapGroups
    {
        internal static readonly List<MapGroup> All = new List<MapGroup>
        {
            new MapGroup("classic", "——经典——", 1, 1.00, SceneType.Day, SceneType.Night, SceneType.River),
            new MapGroup("land",    "——陆地——", 1, 1.00, SceneType.Day_6, SceneType.Night_6),
            new MapGroup("pool",    "【水路】河道", 1, 1.00, SceneType.Pool, SceneType.NightPool, SceneType.ReversalPool, SceneType.Roof_Pool), // 暂停抽取 BigPool，保留名称和倍率映射
            new MapGroup("bare",    "【水路】裸地", 1, 0.80, SceneType.Travel_roof, SceneType.Travel_roof_night),
            new MapGroup("snow",    "——雪地——", 4, 0.50, SceneType.Snow_6),
            new MapGroup("desert",  "——沙漠——", 4, 0.65, SceneType.LavaPool, SceneType.Desert),   // 见下方 Disabled：当前不参与抽取
        };

        /// <summary>
        /// 暂时停用抽取的地图组（2026-12-29：沙漠移出地图池）。
        /// 只挡 Available() 里的新抽取；组定义与 SceneModifiers 系数原样保留，
        /// 旧档里已经生成的沙漠节点仍能用 MapGroups.Get("desert") 解析、正常显示与出怪。
        /// 要恢复：从集合里删掉 "desert"。
        /// </summary>
        internal static readonly HashSet<string> Disabled = new HashSet<string> { "desert" };

        /// <summary>
        /// 某场景实际用来抽怪组的池子 id。
        /// 2026-12-07：裸地泳池（Roof_Pool）已并入 pool 组，原来那张 bare+pool 的特例表删掉了，
        /// 现在一张图只属于一个组，不再有"多词条合并"。
        /// </summary>
        internal static string[] GroupPoolsFor(SceneType scene, string mapId)
        {
            return new[] { mapId };
        }

        internal static MapGroup Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var g in All) if (g.Id == id) return g;
            return null;
        }

        /// <summary>本章可用的地图组。</summary>
        internal static List<MapGroup> Available(int chapter)
        {
            var list = new List<MapGroup>();
            if (chapter <= 1) { list.Add(Get("classic")); return list; }
            foreach (var g in All)
            {
                if (g.Id == "classic") continue;          // 经典组只属于第 1 章
                if (Disabled.Contains(g.Id)) continue;    // 停用的组（当前：沙漠）不进池子
                if (chapter >= g.MinChapter) list.Add(g);
            }
            return list;
        }

        /// <summary>随机抽 n 个不重复的可用组（不足则全给）。</summary>
        internal static List<MapGroup> Pick(int chapter, int n)
        {
            var pool = Available(chapter);
            var picked = new List<MapGroup>();
            while (pool.Count > 0 && picked.Count < n)
            {
                int i = NodeGenerator.Rng.Next(pool.Count);
                picked.Add(pool[i]);
                pool.RemoveAt(i);
            }
            return picked;
        }
    }

    /// <summary>
    /// 怪物修正表 —— 按**地图**（SceneType），不按地图组。
    ///
    /// 2026-12-07 拆分：难度修正从"组"下放到"图"。初值直接继承拆分前的组系数；
    /// 一张图以前若属于多个组（裸地泳池：bare 0.8 / pool 1.0），**取更低**的那个，
    /// 保证拆分后出怪量不会变多。
    ///
    /// 目前只有"出怪点数系数"一个字段；以后要加血量/速度/精英率等，往这里加。
    /// </summary>
    internal static class SceneModifiers
    {
        private static readonly Dictionary<SceneType, double> SpawnFactors = new Dictionary<SceneType, double>
        {
            // 经典 / 陆地：原本都是 1.00
            { SceneType.Day, 1.00 },
            { SceneType.Night, 1.00 },
            { SceneType.River, 1.00 },
            { SceneType.Day_6, 1.00 },
            { SceneType.Night_6, 1.00 },

            // 水路：原本 1.00；裸地泳池并入后取两边更低的 0.80
            { SceneType.Pool, 1.00 },
            { SceneType.NightPool, 1.00 },
            { SceneType.ReversalPool, 1.00 },
            { SceneType.BigPool, 1.00 },
            { SceneType.Roof_Pool, 0.80 },

            // 裸地：0.80
            { SceneType.Travel_roof, 0.80 },
            { SceneType.Travel_roof_night, 0.80 },

            // 雪地 / 沙漠
            { SceneType.Snow_6, 0.50 },
            { SceneType.LavaPool, 0.65 },
            { SceneType.Desert, 0.65 },
        };

        /// <summary>该地图的出怪点数系数（未登记按 1）。</summary>
        internal static double SpawnFactor(SceneType scene)
            => SpawnFactors.TryGetValue(scene, out var v) ? v : 1.0;
    }

    // ======================================================================
    // 2. 菜单工具 —— 原生 MultipleChoiceMenu 的公共操作
    // ======================================================================

    internal static class ChoiceMenuKit
    {
        /// <summary>IL2CPP 委托包装：System.Action → UnityAction。失败返回 null 并打日志。</summary>
        internal static UnityEngine.Events.UnityAction MakeCallback(Action action, string tag)
        {
            try
            {
                return DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(new System.Action(action));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[{tag}] 回调创建失败: {e.Message}");
                return null;
            }
        }

        /// <summary>当前打开的 MultipleChoiceMenu（没有则 null）。</summary>
        internal static MultipleChoiceMenu FindOpen()
        {
            try { return UnityEngine.Object.FindObjectOfType<MultipleChoiceMenu>(); }
            catch { return null; }
        }

        /// <summary>
        /// 彻底销毁当前打开的三选一菜单对象。
        /// 必须做 —— 原生 PopMenu 只把它从栈里弹出，对象还在，会叠在下一个界面上。
        /// </summary>
        internal static void DestroyOpenMenu(string logTag)
        {
            try
            {
                var m = FindOpen();
                if (m != null && m.gameObject != null)
                {
                    try { m.ClearOptions(); } catch { }
                    m.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(m.gameObject);
                    Plugin.Log.LogInfo($"[{logTag}] 已销毁菜单对象");
                }
            }
            catch { }
        }
    }

    // ======================================================================
    // 3. NativeChoice —— 三选一（选关 / 地形）
    // ======================================================================

    /// <summary>
    /// 用游戏原生的 MultipleChoiceMenu 做"进入关卡前的三选一"。
    ///
    /// 流程：
    ///   TypedChoiceMenuNode.ShowMenu(list) 打开原生菜单
    ///   → 玩家点选项 → 回调只记 PendingIndex
    ///   → 菜单真正关闭（BaseMenu.PopMenu 后置）→ OnMenuClosed → Plugin.OnChoiceConfirmed
    /// 方案数据统一存 Plugin.Options，这里不另存一份。
    /// </summary>
    internal static class NativeChoice
    {
        internal static bool Active;

        /// <summary>历史字段：地形选择步骤已删除（2026-12-07），保留只为不破坏旧编译路径，恒为 false。</summary>
        internal static bool TerrainMode;

        /// <summary>当前这一屏是不是"只选地图"（第 2 章起的第二阶段会切回 false）。</summary>
        internal static bool MapPicking;
        internal static MultipleChoiceMenu Menu;
        internal static int PickedIndex = -1;

        /// <summary>最近一次 SelectWindow 的项（OnSelect 时 currentSelect 可能还没更新，用它兜底）。</summary>
        internal static int LastSelected = -1;

        /// <summary>已选中、等待菜单关闭后处理的方案序号（-1 = 无）。</summary>
        internal static int PendingIndex = -1;

        internal static void OnSelectWindow(int index)
        {
            LastSelected = index;
            Probe.Log($"[选项] SelectWindow({index})");
        }

        internal static void Show(BaseMenu opener)
        {
            try
            {
                Probe.Log($"[探针/菜单] START 选关 status={GameAPP.theGameStatus}");
                PickedIndex = -1;
                Active = true;

                // 火堆期间不再把战场放回来：三选一只叠在火堆页面上，
                // 背后不露出关卡画面（用户要求"只放出三选一"）。
                // 真正的还原在进战斗那一步（ChooseOption → EnterCurrentLevel）。

                var options = Plugin.Options;
                var node = new TypedChoiceMenuNode();
                var list = new Il2CppSystem.Collections.Generic.List<MultipleChoiceOptionData>();
                for (int i = 0; i < options.Length; i++)
                {
                    var p = options[i];
                    string text = Describe(p);
                    int picked = i;
                    var cb = ChoiceMenuKit.MakeCallback(() => OnOptionPicked(picked), "选项");

                    var data = new MultipleChoiceOptionData("", text, cb, PlantType.Peashooter, ZombieType.NormalZombie);
                    list.Add(data);
                    Probe.Log($"[选项] 第{i + 1}项: {text.Replace('\n', '/')}");
                }

                node.ShowMenu(list, false, 0, true, options.Length);
                Probe.Log("[选项] 已调用 ShowMenu");

                Menu = ChoiceMenuKit.FindOpen();
                if (Menu != null)
                {
                    try { Menu.SetCancelable(false); } catch { }
                }
                Probe.Log("[选项] MultipleChoiceMenu 实例: " + (Menu != null ? "找到" : "没找到"));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[选项] 打开失败: " + e.GetType().Name + ": " + e.Message);
                Active = false;
            }
        }

        /// <summary>有本章锁定方案时以它为准，否则用候选自己的场景。</summary>
        private static SceneType LockedSceneOr(SceneType fallback)
        {
            try
            {
                if (Plugin.ChapterPlan != null) return Plugin.ChapterPlan.Scene;
            }
            catch { }
            return fallback;
        }

        internal static string Describe(NodePlan p)
        {
            if (p == null) return "?";
            var sb = new StringBuilder();

            // 第一阶段（只锚地图）：没有怪组，卡片只显示地图
            if (p.Groups == null || p.Groups.Count == 0)
            {
                sb.Append("—选择关卡—").Append('\n');
                sb.Append("关卡：");                    // 标题一行
                sb.Append(LevelNames.Scene(LockedSceneOr(p.Scene))).Append('\n');   // 地图名单独一行
                return sb.ToString().TrimEnd('\n');
            }

            sb.Append(p.Elite ? "—精英战斗—" : p.BossGroup != null ? "—Boss战斗—" : "—普通战斗—").Append('\n');
            // 2026-12-07：三选一改成一关一图，卡片直接显示地图名 + 出怪系数（难度已下放到图）
            sb.Append("关卡：");
            sb.Append(LevelNames.Scene(LockedSceneOr(p.Scene)));
            sb.Append("——怪组——\n");
            // 基础组是垫底用的，不显示（上面"关卡："已经说明地形了）
            foreach (var g in p.Groups)
                if (!g.Id.StartsWith("base_")) sb.Append(g.Name).Append('\n');
            if (p.BossGroup != null) sb.Append("Boss：").Append(p.BossGroup.Name);
            return sb.ToString().TrimEnd('\n');
        }

        internal static void OnOptionPicked(int index)
        {
            try
            {
                // 只记录，让游戏自己把菜单正常关掉
                PendingIndex = index;
                Probe.Log($"[探针/菜单] OPTION 选关 选了 {index + 1}");
                Probe.Log($"[选项] 回调执行 → 第{index + 1}项（等待菜单自行关闭）");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[选项] 回调异常: " + e.Message); }
        }

        /// <summary>菜单真正关闭后由 PopMenu 补丁调用：这时才进关。</summary>
        internal static void OnMenuClosed()
        {
            try
            {
                if (PendingIndex < 0) return;
                int idx = PendingIndex;
                PendingIndex = -1;
                Active = false;

                ChoiceMenuKit.DestroyOpenMenu("选项");
                Probe.Log($"[探针/菜单] END 选关 → 方案 {idx + 1}");

                Plugin.OnChoiceConfirmed(idx);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[选项] OnMenuClosed 异常: " + e.Message); }
        }

        /// <summary>记录要进入的方案，延迟到菜单关闭后再进关。</summary>
        internal static void EnterImmediately(int index)
        {
            try
            {
                Active = false;
                Probe.Log($"[选项] 立即进入方案 {index + 1}");
                Plugin.ChooseOption(index);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[选项] EnterImmediately 异常: " + e.Message); }
        }

        /// <summary>判断被点击的按钮属于原生菜单的第几个选项；不是则返回 -1。</summary>
        internal static int IndexOfWindow(UIButton btn)
        {
            try
            {
                if (!Active) return -1;
                if (btn == null) return -1;
                var menu = Menu != null ? Menu : ChoiceMenuKit.FindOpen();
                if (menu == null) return -1;

                var windows = menu.windows;
                if (windows == null || windows.Count == 0) return -1;

                // 卡片本身就是 BaseWindow(=UIButton)，也可能是它子物体上的按钮
                for (int i = 0; i < windows.Count; i++)
                {
                    var w = windows[i];
                    if (w == null) continue;
                    if (w == btn) return i;
                    try { if (w.gameObject == btn.gameObject) return i; } catch { }
                    try
                    {
                        var tr = btn.transform;
                        while (tr != null)
                        {
                            if (tr.gameObject == w.gameObject) return i;
                            tr = tr.parent;
                        }
                    }
                    catch { }
                }
                return -1;
            }
            catch { return -1; }
        }

        /// <summary>由 UIButton 拦截调用：点中了某个选项。</summary>
        internal static void OnWindowClicked(int index)
        {
            try
            {
                if (!Active) return;
                Probe.Log($"[选项] 卡片点击 → 第{index + 1}项");
                EnterImmediately(index);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[选项] 卡片点击异常: " + e.Message); }
        }

        /// <summary>菜单内部 OnSelect（点某个选项）时调用。</summary>
        internal static void OnSelect(string source)
        {
            try
            {
                if (!Active) return;
                var menu = Menu != null ? Menu : ChoiceMenuKit.FindOpen();
                if (menu == null) { Probe.Log($"[选项] {source}: 菜单为空"); return; }

                var sel = menu.currentSelect;
                var windows = menu.windows;
                int idx = -1;
                if (sel != null && windows != null)
                    for (int i = 0; i < windows.Count; i++)
                        if (windows[i] == sel) { idx = i; break; }

                Probe.Log($"[选项] {source}: sel={(sel != null)} idx={idx} last={LastSelected}");
                if (idx < 0) idx = LastSelected;
                if (idx < 0) return;

                EnterImmediately(idx);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[选项] OnSelect 异常: " + e.Message); }
        }

        /// <summary>点「选择」时由补丁调用：找出选中的是哪一项。</summary>
        internal static void OnConfirm(MultipleChoiceMenu menu)
        {
            try
            {
                if (!Active) return;
                if (menu == null) return;

                int idx = -1;
                var sel = menu.currentSelect;
                var windows = menu.windows;
                if (sel != null && windows != null)
                {
                    for (int i = 0; i < windows.Count; i++)
                        if (windows[i] == sel) { idx = i; break; }
                }

                Probe.Log($"[选项] Confirm: sel={(sel != null)} idx={idx} windows={(windows != null ? windows.Count : -1)}");

                if (idx < 0) return;

                EnterImmediately(idx);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[选项] OnConfirm 异常: " + e.Message); }
        }

        /// <summary>点「取消」时由补丁调用。</summary>
        internal static void OnCancel()
        {
            try
            {
                // 火堆是自绘界面，不经过原生菜单的取消流程
                // （三选一用 SetCancelable(false)，本来就没有取消入口）
                if (CampfireRoom.Active) return;

                // 放宽闸门：不管 Active 之前是什么，收到 Cancel 都恢复界面（否则会永久隐藏）
                bool wasActive = Active;
                Active = false;
                if (wasActive) Plugin.Log.LogInfo("[选项] Cancel");
                MenuEntry.RestoreAfterCancel();
            }
            catch { }
        }
    }

    // ======================================================================
    // 4. DropChoice —— 掉卡五选一
    // ======================================================================

    /// <summary>关卡结束后 5 选 1 掉卡，选中给一张新卡（写法与 NativeChoice 一致）。</summary>
    internal static class DropChoice
    {
        internal static bool Active;

        internal static PlantType PendingCard = PlantType.Nothing;

        internal static void Show()
        {
            Probe.Log($"[探针/菜单] START 掉卡 status={GameAPP.theGameStatus}");
            try
            {
                if (ChoiceMenuKit.FindOpen() != null)
                {
                    Plugin.Log.LogWarning("[掉卡] 已有菜单存在，跳过本次创建");
                    return;
                }
                var picks = new List<PlantType>();
                int guard = 0;
                // 权重按大关给品质：白 500-(c-1)*80 / 绿 300-(c-1)*50 / 蓝 (c-1)*65 /
                //                紫 (c-3)*25 / 金 (c-3)*10；Boss 关 +2 视为关卡数
                int bonus = (Plugin.CurrentPlan != null && Plugin.CurrentPlan.BossGroup != null) ? 2 : 0;
                // 精英关稀有度 +1（与 Boss 的 +2 是同一套 bonus 机制；精英不与 Boss 同节点，不叠加）
                if (Plugin.CurrentPlan != null && Plugin.CurrentPlan.Elite) bonus += 1;
                int chapter = Plugin.Chapter;
                while (picks.Count < 5 && guard++ < 500)
                {
                    var t = PlantTraits.RollDrop(chapter, bonus);
                    if (t == PlantType.Nothing) break;
                    if (!picks.Contains(t)) picks.Add(t);
                }
                if (picks.Count == 0) return;

                var node = new TypedChoiceMenuNode();
                var list = new Il2CppSystem.Collections.Generic.List<MultipleChoiceOptionData>();
                foreach (var t in picks)
                {
                    var picked = t;
                    string title = PlantNames.Of(picked);
                    var cb = ChoiceMenuKit.MakeCallback(() => OnPicked(picked), "掉卡");
                    list.Add(new MultipleChoiceOptionData(title, "", cb, picked, ZombieType.Nothing));
                }

                Active = true;
                node.ShowMenu(list, false, 0, true, picks.Count);
                Plugin.Log.LogInfo($"[掉卡] 5 选 1: {string.Join(", ", picks)}");
                var m = ChoiceMenuKit.FindOpen();
                if (m != null) { try { m.SetCancelable(false); } catch { } }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[掉卡] 弹出失败: " + e.Message); }
        }

        private static void OnPicked(PlantType t)
        {
            try
            {
                // 只记账，等菜单关闭后再处理（菜单不能叠菜单）
                Active = false;
                PendingCard = t;
                Plugin.PendingNextChoice = true;
                Probe.Log($"[探针/菜单] OPTION 掉卡 选了 {t}");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[掉卡] 记录失败: " + e.Message); }
        }

        /// <summary>菜单关闭后调用：发卡 + 进下一关三选一。</summary>
        internal static void FinishPending()
        {
            try
            {
                Probe.Log($"[掉卡] FinishPending PendingCard={PendingCard}");
                if (PendingCard == PlantType.Nothing) return;
                var t = PendingCard;
                PendingCard = PlantType.Nothing;
                WanderBag.AddNew(t);
                Plugin.Log.LogInfo($"[掉卡] 获得 {t}，卡包现有 {WanderBag.Cards.Count} 张");
                Plugin.AfterDrop();    // 已确认栈内无菜单，直接开下一个
            }
            catch (Exception e) { Plugin.Log.LogWarning("[掉卡] 结算失败: " + e.Message); }
        }
    }

    // ======================================================================
    // 5. Plugin 部分类 —— 流程状态机
    // ======================================================================

    public partial class Plugin
    {
        private static bool _sawZombie;

        /// <summary>
        /// 开新的一局（选完队伍时调用）。
        ///
        /// ⚠ 局内状态几乎全是 static，**跨局必须在这里一次清干净** ——
        /// 漏一个就会出现"一进去就是 2-1""一进场直接判胜"这类怪 bug。
        /// 以后新增任何局内静态状态，都加到下面的 ResetPerRun 里，不要再散着写。
        /// </summary>
        internal static void StartNewRun()
        {
            ResetPerRun();

            Log.LogInfo($"[Wander] 新开局：第 {Chapter} 章 第 {FloorIndex + 1} 天，地图组={MapGroup}");
        }

        /// <summary>
        /// 关卡号：**由 (章, 节点) 唯一决定**，不再存进存档。
        ///
        /// 旧写法 `19111 + FloorIndex % 100` 有个硬伤：只取章内节点，
        /// 于是 1-2 和 2-2 拿到同一个号（19112），游戏若按关卡号缓存数据就会串。
        /// 现在按"章 × 每章节点数 + 节点"排，全流程唯一：
        ///     1-1=19111  1-2=19112 … 2-1=19118  2-2=19119 …
        /// 14 章 × 7 节点 = 98 个号，正好塞进 19111..19210 这个区间。
        /// </summary>
        internal static int LevelNumberFor(int chapter, int floor)
        {
            int n = 19111 + ((chapter - 1) * NodeGenerator.NodesPerChapter + floor);
            if (n < 19111) n = 19111;
            if (n > 19210) n = 19210;
            return n;
        }

        /// <summary>跨局重置：所有"只属于一局"的静态状态。</summary>
        internal static void ResetPerRun()
        {
            // ---- 进度 ----
            NewRun = true;
            Chapter = 1;
            FloorIndex = 0;
            MapGroup = "classic";      // 第 1 章固定经典组
            CurrentLevelNumber = 19111;

            // ---- 流程闸门（残留会直接卡死流程）----
            AllowVictory = false;      // 上一局打通过会残留 → 新局直接判胜
            Entering = false;
            _advanced = false;
            _sawZombie = false;
            AwaitBagClose = false;
            PendingNextChoice = false;

            // ---- 关卡/选关 ----
            CurrentPlan = null;
            ClearChapterPlan();        // 本章地图/出怪锁定：新开一局必须清，否则沿用上一局的地图
            for (int i = 0; i < Options.Length; i++) Options[i] = null;
            NativeChoice.Active = false;

            // ---- 卡槽 / 卡包界面 ----
            SlotIdx.Clear();
            SlotBound.Clear();
            SlotCards.Clear();
            LibCards.Clear();
            CardSlotIndex.Clear();
            CardBinding.Clear();

            // ---- 定价 ----
            DropsToday = 0;
            CoffeeDiscount.Clear();
            ResetEliteState();

            // ---- 场景/地表缓存 ----
            InvalidateLevel();
        }

        private static bool EntryInProgress()
        {
            if (!Entering) return false;
            Log.LogInfo("[Wander] 正在进关，忽略重复请求");
            return true;
        }

        internal static void EnterCurrentLevel()
        {
            // 清界面也可能触发关菜单回调，必须在任何副作用之前占住入口。
            if (EntryInProgress()) return;
            Entering = true;
            try
            {
                PrepareAndEnterLevel();
            }
            catch
            {
                Entering = false;
                throw;
            }
        }

        private static void PrepareAndEnterLevel()
        {
            InvalidateLevel();
            InWanderRun = true;

            // 要进战斗了：强制复位模态标记 + 收掉所有全屏 UI（防卡死兜底，不依赖各界面自觉关）
            ResetModalState();
            CampfireUi.EnsureBoardVisible();
            if (CampfireRoom.Active)
            {
                CampfireUi.Close();
                CampfireRoom.Active = false;
            }

            // 当前节点是火堆（读档/存档落在火堆上时会走到）→ 不建棋盘，直接开火堆房间
            if (NodeGenerator.IsCampfireNode(FloorIndex))
            {
                CampfireRoom.Enter();
                Entering = false; // 火堆不建棋盘，不会触发战斗的进关解锁。
                return;
            }

            ZombieData_PlanMult_Patch.ResetLog();
            _advanced = false;
            _sawZombie = false;
            DropsToday = 0;      // 新的一天重置掉卡次数
            CoffeeDiscount.Clear();   // 咖啡豆只对本关生效：进新关卡就清空
            SlotCards.Clear();   // 新的一天：卡槽记录清零

            if (NewRun)
            {
                FloorIndex = 0;          // 新开局 = 第 1 天
                NewRun = false;
                WanderBag.EnsureTeamCards(TeamIndex, TestDeck, true);   // 只有新局才按队伍发卡
            }
            else if (WanderBag.Cards.Count == 0)
            {
                WanderBag.EnsureTeamCards(TeamIndex, TestDeck, false);  // 卡包意外为空才补建（不覆盖存档）
            }

            // 每天一个编号：游戏眼里是全新关卡，植物/阳光/割草机全部重置
            CurrentLevelNumber = ExpeditionMap.InBattle ? NextExpeditionNumber() : LevelNumberFor(Chapter, FloorIndex);

            WanderBag.Commit();   // 卡包和存档同步提交：选卡后强退不会再白嫖
            if (!ExpeditionMap.InBattle) WanderSave.Save(); // 远征不覆盖旧章节存档

            try
            {
                var old = Board.Instance;
                if (old != null && old.gameObject != null)
                {
                    Log.LogInfo("[Wander] 销毁旧棋盘: " + old.gameObject.name);
                    UnityEngine.Object.Destroy(old.gameObject);
                }
            }
            catch (Exception e) { Log.LogWarning("[Wander] 销毁旧棋盘失败: " + e.Message); }

            Log.LogInfo($"[Wander] 进入关卡编号 {CurrentLevelNumber}（第{FloorIndex + 1}/{Floors}天）");
            UIMgr.EnterGame(LevelType.CustomLevel, CurrentLevelNumber, 0,
                LevelNames.Title(Chapter, NodeGenerator.DayIndex(FloorIndex)));
        }

        /// <summary>选中第 i 个方案并进关。</summary>
        internal static void ChooseOption(int i)
        {
            try
            {
                if (i < 0 || i >= Options.Length || Options[i] == null) return;
                if (EntryInProgress()) return;
                CurrentPlan = Options[i];
                // 统一由进关入口在加锁后收起火堆，避免重复回调先改写方案。

                // 只记录这一关用的出怪池标签（MapGroup 不再有"章级"含义，仅作最近一次的显示/存档兼容）
                if (!string.IsNullOrEmpty(CurrentPlan.MapGroupId))
                    MapGroup = CurrentPlan.MapGroupId;
                Log.LogInfo($"[Wander] 选择方案 {i + 1}: {CurrentPlan}");

                EnterCurrentLevel();
            }
            catch (Exception e) { Log.LogError("[Wander] 进入方案失败: " + e.Message); }
        }

        /// <summary>本章锁定的关卡方案：章初选一次，本章 5 场战斗（含 Boss）全部沿用。</summary>
        internal static NodePlan ChapterPlan;
        internal static void ClearChapterPlan() { ChapterPlan = null; }

        /// <summary>
        /// 三选一确认。
        ///   第 1 章：老模式，一次选完（地图 + 出怪一起锁）。
        ///   第 2 章起：两段式 —— 先选地图（只锚定地形），确认后再弹出怪三选一。
        /// </summary>
        internal static void OnChoiceConfirmed(int idx)
        {
            try
            {
                var picked = idx >= 0 && idx < Options.Length ? Options[idx] : null;

                // 章初的"只选关卡组"这一屏：候选里没有怪组，不能直接进关。
                // 选中 = 锁定本章地图，然后**立刻接着弹出怪三选一**。
                if (Chapter > 1 && NativeChoice.MapPicking && picked != null)
                {
                    ChapterPlan = new NodePlan
                    {
                        Chapter = Chapter,
                        NodeIndex = picked.NodeIndex,
                        Scene = picked.Scene,
                        MapGroupId = picked.MapGroupId,
                        MaxWave = picked.MaxWave,
                    };
                    Log.LogInfo($"[Wander] 本章地图已锁定：{LevelNames.Scene(picked.Scene)}" +
                                $"（{picked.MapGroupId}）→ 继续选出怪");
                    NativeChoice.MapPicking = false;
                    BeginNextChoice();          // 同一节点重新弹一屏，这次只选出怪
                    return;
                }

                ChooseOption(idx);
            }
            catch (Exception e) { Log.LogWarning("[Wander] 确认选项失败: " + e.Message); }
        }

        internal static void ExitBattleForRoom(string room)
        {
            if (Board.Instance == null) return;
            Log.LogInfo($"[Wander] {room}：先退出当前关卡");
            try { UIMgr.BackToMenu(); }
            catch (Exception e) { Log.LogError($"[Wander] {room}退关失败: {e}"); }
        }

        internal static void BeginNextChoice()
        {
            try
            {
                // 火堆节点：不进战斗，直接开火堆房间（第 2 关后 / 第 4 关后）
                if (NodeGenerator.IsCampfireNode(FloorIndex))
                {
                    // 火堆是"退出关卡后"的界面：先把这一关彻底退掉
                    // （棋盘/HUD 全部由游戏自己销毁，不用我们藏），再开火堆。
                    // 点火堆 Finish 后直接弹三选一，选完进下一关会重建棋盘。
                    // 只在"战场上"时才需要退（战斗中走过来）；读档落在火堆上时本来就不在战场。
                    ExitBattleForRoom("火堆节点");
                    CampfireRoom.Enter();
                    return;
                }


                int nodeIdx = FloorIndex % NodeGenerator.NodesPerChapter;

                // ---- 第 1 章：老模式，三个候选各自随机地图（本章不锁定） ----
                if (Chapter <= 1)
                {
                    NativeChoice.TerrainMode = false;
                    NativeChoice.MapPicking = false;

                    var cands = NodeGenerator.MakeCandidates(Chapter, nodeIdx, Options.Length);
                    for (int i = 0; i < Options.Length; i++)
                        Options[i] = i < cands.Length ? cands[i] : NodeGenerator.Make(Chapter, nodeIdx);

                    NativeChoice.Show(null);
                    Log.LogInfo("[Wander] 第一章：老模式三选一（每项各自随机地图）");
                    return;
                }

                // ---- 新章节开局（Boss 战后第一个节点）：地形三选一，由玩家决定本章地图 ----
                // 三个候选是**不同地形**，选中哪个，本章就用哪张图。
                if (ChapterPlan == null && nodeIdx == 0)
                {
                    NativeChoice.TerrainMode = false;
                    NativeChoice.MapPicking = true;      // 这一屏只显示"地图/关卡组"，不显示怪组

                    var maps = NodeGenerator.MakeMapCandidates(Chapter, nodeIdx, Options.Length);
                    for (int i = 0; i < Options.Length; i++)
                        Options[i] = i < maps.Length ? maps[i] : NodeGenerator.PickChapterMap(Chapter);

                    NativeChoice.Show(null);
                    Log.LogInfo($"[Wander] 第{Chapter}章开局：只选关卡组（选中后定本章地图）");
                    return;
                }

                // ---- 本章其余节点：沿用已定地图，三个候选只有出怪不同 ----
                if (ChapterPlan == null)
                {
                    ChapterPlan = NodeGenerator.PickChapterMap(Chapter);
                    Log.LogInfo($"[Wander] 第{Chapter}章地图已确定：{LevelNames.Scene(ChapterPlan.Scene)}" +
                                $"（{ChapterPlan.MapGroupId}），本章每天共用");
                }

                var mg = MapGroups.Get(ChapterPlan.MapGroupId);

                NativeChoice.TerrainMode = false;
                NativeChoice.MapPicking = false;

                for (int i = 0; i < Options.Length; i++)
                    Options[i] = NodeGenerator.Make(Chapter, nodeIdx, mg, ChapterPlan.Scene,
                        DifficultyKit.EliteForCandidate(nodeIdx, i, Options.Length));

                NativeChoice.Show(null);
                Log.LogInfo($"[Wander] 第{Chapter}章 第{nodeIdx + 1}天选关" +
                            $"（地图锁定：{LevelNames.Scene(ChapterPlan.Scene)}）");
                return;
            }
            catch (Exception e) { Log.LogWarning("[Wander] 弹三选一失败: " + e.Message); }
        }

        /// <summary>掉卡结算后：普通关两次、精英关三次选卡，之后进下一关三选一。</summary>
        internal static void AfterDrop()
        {
            try
            {
                // 精英关多掉一张：普通 2 次、精英 3 次（bonus 的稀有度加成在 RollDrop 里另算）
                bool elite = CurrentPlan != null && CurrentPlan.Elite;
                int total = elite ? 3 : 2;

                Probe.Log($"[掉卡] AfterDrop 进入 DropsToday={DropsToday}/{total} 精英={elite}");
                DropsToday++;                       // 先计数再判断
                if (DropsToday < total) { DropChoice.Show(); return; }
                BeginNextChoice();
            }
            catch (Exception e) { Log.LogWarning("[掉卡] AfterDrop 失败: " + e.Message); }
        }

        internal static int DropsToday;

        internal static void CheckClear(Board board)
        {
            try
            {
                if (board == null) return;

                // 推进标记只在"真正进入新关卡"(EnterCurrentLevel) 时重置，
                // 这里绝不能按棋盘对象重置——换关瞬间新旧棋盘交替会让它反复触发。
                if (_advanced || ExpeditionMap.BreachPending) return;

                int maxWave = board.theMaxWave;
                int wave = board.theWave;

                // 见过敌人后，末波前不再逐帧跨 IL2CPP 遍历整张棋盘。
                bool finalWave = maxWave > 0 && wave >= maxWave;
                if (_sawZombie && (!finalWave || NativeChoice.Active)) return;
                var arr = board.zombieArray;
                if (arr == null) return; // 棋盘切换时拿不到列表不代表场上已清空。
                int count = arr.Count;
                for (int i = 0; i < count; i++)
                {
                    var z = arr[i];
                    if (z == null || z.theHealth <= 0 || z.isMindControlled) continue;
                    _sawZombie = true;
                    return;
                }
                if (!_sawZombie) return;

                _advanced = true;
                int floorDone = FloorIndex + 1;
                int floors = Floors;
                Log.LogInfo($"[Wander] 第{floorDone}/{floors}层清空（波次={wave}/{maxWave} 活僵尸=0）");

                // 一天结束 = 最后一旗清空（僵尸数归零那一帧）
                if (!ExpeditionMap.InBattle) FloorIndex = floorDone;
                if (FloorIndex >= NodeGenerator.NodesPerChapter)
                {
                    Chapter++;
                    FloorIndex = 0;
                    MapGroup = "";
                    ClearChapterPlan();   // 新章节：清空本章关卡，下一章重新选一次
                    Log.LogInfo($"[Wander] 第 {Chapter - 1} 章结束 → 第 {Chapter} 章");
                }

                if (!ExpeditionMap.InBattle && floorDone >= Floors)
                {
                    // 天数打满 = 通关，不再弹三选一
                    Log.LogInfo($"[Wander] 第{floorDone}/{Floors}天结束 → 全部天数完成，放开原生胜利");
                    AllowVictory = true;
                    try { var bd2 = Board.Instance; if (bd2 != null) bd2.SetVictoryCondition(); } catch (Exception ve) { Log.LogWarning("[Wander] 触发胜利失败: " + ve.Message); }
                    return;
                }

                if (ExpeditionMap.InBattle)
                {
                    try { ExpeditionMap.ShowTrophy(board); }
                    catch { _advanced = false; throw; }
                    return;
                }
                // 只扣卡槽里实际带进来的卡（结算细节见 CardEngine 的 CardSettlement）
                CardSettlement.SettleDurability();
                // 精英关攻克：精英计数归零（在弹掉卡前做，掉了卡也算打完）
                if (CurrentPlan != null && CurrentPlan.Elite) ConsumeElitePity();
                KillTrophy();
                Log.LogInfo("[Wander] 清场 → 弹掉卡 5 选 1");
                DropChoice.Show();      // 过关：5 选 1 掉卡
            }
            catch (Exception e) { Log.LogWarning("[Wander] CheckClear 异常: " + e.Message); }
        }

        /// <summary>删掉场上刷出来的奖杯物件。</summary>
        internal static void KillTrophy(bool quiet = false)
        {
            try
            {
                var all = UnityEngine.Object.FindObjectsOfType<UnityEngine.Transform>();
                if (all == null) return;
                int killed = 0;
                foreach (var tr in all)
                {
                    if (tr == null) continue;
                    string n = tr.name ?? "";
                    if (n.IndexOf("trophy", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    UnityEngine.Object.Destroy(tr.gameObject);
                    killed++;
                }
                if (killed > 0 || !quiet) Log.LogInfo($"[Wander] 删除奖杯物件 {killed} 个");

                // 名字没对上时，列出可疑对象帮我们找真名（探针）
                if (killed == 0 && Probe.On)
                {
                    int shown = 0;
                    foreach (var tr in all)
                    {
                        if (tr == null) continue;
                        string n = tr.name ?? "";
                        if (n.IndexOf("cup", StringComparison.OrdinalIgnoreCase) < 0
                            && n.IndexOf("gold", StringComparison.OrdinalIgnoreCase) < 0
                            && n.IndexOf("杯", StringComparison.Ordinal) < 0
                            && n.IndexOf("Trophy", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        Probe.Log($"[探针/奖杯] 候选: {n}");
                        if (++shown >= 10) break;
                    }
                    Probe.Log($"[探针/奖杯] 候选共 {shown} 个");
                }
            }
            catch (Exception e) { Log.LogWarning("[Wander] 删奖杯失败: " + e.Message); }
        }
    }

    // ======================================================================
    // 6. Harmony 补丁
    // ======================================================================

    // ---- 菜单交互（Confirm / Cancel / SelectWindow / OnSelect / PopMenu / TheButton） ----

    /// <summary>监听原生菜单的「选择」。</summary>
    [HarmonyPatch(typeof(MultipleChoiceMenu), "Confirm")]
    public static class ChoiceMenu_Confirm_Patch
    {
        static void Postfix(MultipleChoiceMenu __instance)
        {
            try { NativeChoice.OnConfirm(__instance); } catch { }
        }
    }

    /// <summary>监听原生菜单的「取消」。</summary>
    [HarmonyPatch(typeof(MultipleChoiceMenu), "Cancel")]
    public static class ChoiceMenu_Cancel_Patch
    {
        static void Postfix()
        {
            try { NativeChoice.OnCancel(); } catch { }
        }
    }

    /// <summary>监听原生菜单选中了第几项。</summary>
    [HarmonyPatch(typeof(MultipleChoiceMenu), "SelectWindow")]
    public static class ChoiceMenu_SelectWindow_Patch
    {
        static void Prefix(int index)
        {
            try { NativeChoice.OnSelectWindow(index); } catch { }
        }
    }

    [HarmonyPatch(typeof(MultipleChoiceMenu), "OnSelect")]
    public static class ChoiceMenu_OnSelect_Patch
    {
        static void Postfix()
        {
            try { NativeChoice.OnSelect("OnSelect"); } catch { }
        }
    }

    [HarmonyPatch(typeof(BaseMenu), "PopMenu")]
    public static class ChoiceMenu_PopMenu_Patch
    {
        static void Prefix(BaseMenu __instance)
        {
            try
            {
                string name = __instance != null && __instance.gameObject != null ? __instance.gameObject.name : "?";
                ExpeditionMap.BookPopped(__instance);
                Probe.Log("[选项] PopMenu: " + name);
                if (Plugin.AwaitBagClose && name.IndexOf("Bag", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Plugin.AwaitBagClose = false;
                    Plugin.Log.LogInfo("[Wander] 背包关闭 → 进关");
                    Plugin.EnterCurrentLevel();
                }
            }
            catch { }
        }

        static void Postfix(BaseMenu __instance)
        {
            try
            {
                string name = __instance != null && __instance.gameObject != null ? __instance.gameObject.name : "?";
                if (name.IndexOf("MultipleChoiceMenu", StringComparison.OrdinalIgnoreCase) < 0) return;
                NativeChoice.OnMenuClosed();

                // 掉卡：照三选一的做法——先彻底销毁菜单对象，再发卡/继续
                if (Plugin.PendingNextChoice)
                {
                    Plugin.PendingNextChoice = false;
                    ChoiceMenuKit.DestroyOpenMenu("掉卡");
                    DropChoice.FinishPending();
                }
            }
            catch { }
        }
    }

    /// <summary>选项卡片上的 TheButton 点击：认出来就走我们的选项。</summary>
    [HarmonyPatch(typeof(TheButton), "OnPointerClick")]
    public static class TheButton_PointerClick_Patch
    {
        static bool Prefix(TheButton __instance)
        {
            try
            {
                if (!NativeChoice.Active) return true;
                if (__instance == null) return true;

                string go = __instance.gameObject != null ? __instance.gameObject.name : "?";
                Probe.Log("[选项] TheButton 点击: " + go);

                // 沿父节点找卡片
                UnityEngine.Transform tr = __instance.transform;
                while (tr != null)
                {
                    var w = tr.GetComponent<BaseWindow>();
                    if (w != null)
                    {
                        int idx = NativeChoice.IndexOfWindow(w);
                        Probe.Log($"[选项] 找到卡片 window，index={idx}");
                        if (idx >= 0)
                        {
                            NativeChoice.OnWindowClicked(idx);
                            return false;
                        }
                    }
                    tr = tr.parent;
                }
                return true;
            }
            catch (Exception e)
            {
                try { Plugin.Log.LogWarning("[选项] TheButton 异常: " + e.Message); } catch { }
                return true;
            }
        }
    }

    // ---- 胜利拦截（最后一天由 AllowVictory 放行） ----

    /// <summary>流浪模式下关掉原生胜利条件，避免弹奖杯回菜单。</summary>
    [HarmonyPatch(typeof(Board), "SetVictoryCondition")]
    public static class Board_NoVictory_Patch
    {
        static bool Prefix()
        {
            try
            {
                if (Plugin.AllowVictory) return true;   // 最后一天放行
                if (!Plugin.InWanderRun) return true;
                return !(Plugin.BlockVictory != null && Plugin.BlockVictory.Value);
            }
            catch { return true; }
        }
    }

    /// <summary>禁止原生胜利（弹奖杯）。</summary>
    [HarmonyPatch(typeof(GameLevel.BoardVictory), "Win")]
    public static class BoardVictory_Win_Patch
    {
        static bool Prefix()
        {
            try { return !(Plugin.InWanderRun && Plugin.BlockVictory != null && Plugin.BlockVictory.Value); } catch { return true; }
        }
    }

    /// <summary>
    /// 非最终关的 Boss：**生成即销毁奖杯**。
    ///
    /// 之前只在 CheckClear（波次全清）里删奖杯，问题有两个：
    ///   · Boss 通常在中途就死，奖杯从那一刻一直挂到清场；
    ///   · 有些关清场判定不触发（例如最后一波未到但 Boss 已死），奖杯就留在屏幕上。
    /// 实测 2-5（每章 Boss 关）都会跳奖杯。
    ///
    /// 这里挂在 LevelTrophy 自己的初始化上 —— 谁生成就销毁谁，
    /// 只有 AllowVictory（最后一天）才放行。
    /// </summary>
    [HarmonyPatch(typeof(NewPVZ.LevelTrophy), "Initialize")]
    public static class LevelTrophy_Block_Patch
    {
        static void Postfix(NewPVZ.LevelTrophy __instance)
        {
            try
            {
                if (__instance == null) return;
                if (!Plugin.InWanderRun) return;
                if (Plugin.AllowVictory) return;         // 最后一天：正常给奖杯

                Plugin.Log.LogInfo("[Wander] 非最终关的 Boss：销毁奖杯物件（不弹胜利）");
                UnityEngine.Object.Destroy(__instance.gameObject);
            }
            catch { }
        }
    }

    /// <summary>禁止自定义关的胜利判定。</summary>
    [HarmonyPatch(typeof(GameLevel.CustomVictory), "Check")]
    public static class CustomVictory_Check_Patch
    {
        static bool Prefix()
        {
            try { return !(Plugin.InWanderRun && Plugin.BlockVictory != null && Plugin.BlockVictory.Value); } catch { return true; }
        }
    }

    // ---- Board 钩子 ----

    /// <summary>关卡建立成功 → 解除进关锁（Board.Start 每关必经）。</summary>
    [HarmonyPatch(typeof(Board), nameof(Board.Start))]
    public static class Board_UnlockEnter_Patch
    {
        static void Postfix()
        {
            try { Plugin.Entering = false; } catch { }
        }
    }

    /// <summary>
    /// 每帧看门：通关判定（CheckClear）+ 波次切换/大波倒计时探针。
    /// 注意 CheckClear 必须放在探针早退之前，否则非流浪局也罢了，流浪局探针 return 会连通关判定一起跳过。
    /// </summary>
    [HarmonyPatch(typeof(Board), "Update")]
    public static class Board_Update_WaveWatch_Patch
    {
        private static int _lastWave = -1;
        private static bool _lastHuge;
        private static float _lastCountDown = -999f;

        static void Postfix(Board __instance)
        {
            try
            {
                if (__instance == null) return;

                // ---- 通关判定：每次 Update 都检查，必须放在探针早退之前 ----
                if (Plugin.InWanderRun && (!ExpeditionMap.HasExpedition || ExpeditionMap.OwnsBoard(__instance))) Plugin.CheckClear(__instance);
                PreviewTrace.Tick(__instance);

                // ---- 以下全是探针，关闭时直接省掉 ----
                if (!Probe.On) return;

                int wave = __instance.theWave;
                bool huge = __instance.isHugeWave;

                float cd = __instance.hugeWaveCountDown;
                if (Math.Abs(cd - _lastCountDown) > 0.5f)
                {
                    _lastCountDown = cd;
                    Probe.Log($"[探针/倒计时] 波次={wave} hugeWaveCountDown={cd:F1} huge={huge}");
                }

                bool waveChanged = wave != _lastWave;
                bool hugeChanged = huge != _lastHuge;
                if (!waveChanged && !hugeChanged) return;

                _lastWave = wave;
                _lastHuge = huge;

                string lpInfo = "?";
                try
                {
                    var lp = LevelProgress.Instance;
                    if (lp != null)
                        lpInfo = $"configured={lp.configuredFlagCount} flagCount={lp.flagCount} list={lp.flags?.Count}";
                }
                catch { }

                string prevCount = SpawnCounter.Take();
                Probe.Log($"[探针/波] 波次={wave} max={__instance.theMaxWave} huge={huge} " +
                          $"点数={__instance.currentRoundPoint} 上一波={prevCount} 旗帜[{lpInfo}]");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[探针] 波次异常: " + e.Message);
            }
        }
    }

    // ---- UIMgr ----

    /// <summary>进入非流浪关卡时立刻复位流浪标记，避免我们的选卡补丁影响其它模式。</summary>
    [HarmonyPatch(typeof(UIMgr), "EnterGame")]
    public static class UIMgr_LeaveWander_Patch
    {
        static void Prefix(LevelType levelType, int levelNumber)
        {
            try
            {
                if (levelType == LevelType.CustomLevel && Plugin.IsOursLevel(levelNumber)) return;
                // 换场景/换模式：强制复位模态标记（防卡死兜底）
                Plugin.ResetModalState();
                if (Plugin.InWanderRun) Plugin.Log.LogInfo("[Wander] 进入非流浪关卡，复位流浪标记");
                Plugin.InWanderRun = false;
                Plugin.SlotIdx.Clear();
                Plugin.SlotBound.Clear();
                Plugin.SlotCards.Clear();
            }
            catch { }
        }
    }
}
