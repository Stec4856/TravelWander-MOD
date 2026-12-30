// Plugin.cs —— 插件入口（BepInEx 6 / IL2CPP）
// ┌────────────────────────────────────────────────────────────────┐
// │ 职责：版本常量、日志、跨模块共享状态、Load() 补丁注册表。         │
// │ 内容地图：                                                      │
// │   · 运行状态     InWanderRun / Chapter / FloorIndex / CurrentPlan│
// │   · 卡槽集合     LibCards / SlotIdx / SlotBound / SlotCards      │
// │   · 天数/队伍    Floors / MaxWaveForChapter / TeamIndex / TestDeck│
// │   · Load()       补丁注册（顺序与历史版本一致，勿重排）           │
// │ 分散在别处的流程：                                              │
// │   RoomEngine（三选一/进关/清场/状态机）  EntryEngine（入口菜单）  │
// │   WaveEngine（怪组与关卡）  CardEngine（卡包与卡面）              │
// │   SaveEngine（存档）  BaseConfig（配置）  Probes（探针）          │
// │   CampfireRoom/Ui（火堆房间）                                    │
// └────────────────────────────────────────────────────────────────┘

using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace Wander
{
    /// <summary>
    /// 旅行：流浪。
    ///
    /// 关卡接管的关键：游戏有自定义关卡注册表 LevelRegistry.TryGetLevel(LevelType, int, out LevelData)。
    /// 我们拦截它，游戏来要 (CustomLevel, 19111..19210) 时返回自己造的关卡数据（场景/波数/出怪/预设卡全由我们控制）。
    /// </summary>
    [BepInPlugin(Guid, Name, Version)]
    public partial class Plugin : BasePlugin
    {
        public const string Guid = "mymod.wander";
        public const string Name = "Travel Wander";
        public const string Version = "1.0.0";
        public const string BuildStamp = "12-04 18:00";

        public static new ManualLogSource Log;

        // ======================================================================
        // 运行状态（跨模块共享）
        // ======================================================================

        /// <summary>是否处于流浪局内。进关置真，进非流浪关卡复位（UIMgr_LeaveWander_Patch）。</summary>
        public static bool InWanderRun;

        /// <summary>
        /// 模态 UI 是否开着（火堆/节点地图这类全屏界面）。
        /// BalancePatch 的 Mouse.Update 拦截读这个：开着时屏蔽原版点击，
        /// 防止全屏 UI 背后的战场/菜单被误触。打开时置真、关闭时置假。
        ///
        /// ⚠ 复位红线：这个标记一旦卡住为 true，整个游戏等于没有鼠标（卡死）。
        /// 任何打开它的 UI 必须在关闭路径复位；此外场景切换/进关时由
        /// Plugin.ResetModalState() 强制清零 —— 标记的可靠性不能依赖
        /// "每个界面都记得关"，必须有强制兜底。
        /// </summary>
        public static bool ModalUiOpen;

        /// <summary>强制复位模态标记与所有全屏 UI 的打开状态。进关/换场景时调用。</summary>
        internal static void ResetModalState()
        {
            if (!ModalUiOpen) return;
            ModalUiOpen = false;
            Log.LogInfo("[Wander] 强制复位模态 UI 标记（防卡死兜底）");
        }

        /// <summary>最后一天：放开原生胜利（奖杯/结算）。</summary>
        public static bool AllowVictory;

        /// <summary>关卡交接日志只打一次（TryGetLevel 每帧都会被调）。</summary>
        public static bool LevelHandoffLogged;

        /// <summary>当前大关（1 起）。</summary>
        public static int Chapter = 1;

        /// <summary>本章选定的地图组 id（空 = 还没选，选关时会给三个组让玩家挑）。</summary>
        internal static string MapGroup = "";

        /// <summary>当前节点已完成的层数（= 节点索引，一章 7 节点）。</summary>
        internal static int FloorIndex;

        internal static bool NewRun = true;      // 下一次进关是否属于"新开局"
        internal static bool Entering;

        /// <summary>背包关闭后是否要进关（等原生背包关掉再进）。</summary>
        internal static bool AwaitBagClose;

        /// <summary>掉卡选完、等菜单关闭后再弹下一关三选一。</summary>
        internal static bool PendingNextChoice;

        /// <summary>本关是否已经推进过（防止重复触发）。只在真正进入新关卡时重置。</summary>
        internal static bool _advanced;

        /// <summary>三选一的三套节点方案（NativeChoice 直接读这里，不另存副本）。</summary>
        internal static readonly NodePlan[] Options = new NodePlan[3];

        /// <summary>当前节点的生成结果（场景/僵尸组/波次/血量倍率）。</summary>
        internal static NodePlan CurrentPlan;

        internal static int CurrentLevelNumber = 19111;

        internal static bool IsOursLevel(int n) => n >= 19111 && n <= 19210;

        // ======================================================================
        // 卡槽 / 卡包（CardEngine 与 RoomEngine 共用）
        // ======================================================================

        /// <summary>本关放进卡槽的卡。</summary>
        internal static readonly List<CardUI> LibCards = new List<CardUI>();   // 建卡顺序 = 卡包顺序

        internal static readonly HashSet<int> SlotIdx = new HashSet<int>();   // 带进关卡的卡包下标

        internal static readonly List<WanderCard> SlotBound = new List<WanderCard>();

        internal static readonly List<CardUI> SlotCards = new List<CardUI>();   // 进关锁，防重复 EnterGame

        // ======================================================================
        // 天数 / 队伍
        // ======================================================================

        /// <summary>本局总天数：一章 7 节点（4 战 + 2 火堆 + 1 Boss）× 章数。测试模式只打一章。</summary>
        internal static int Floors => (TestChapterOnly != null && TestChapterOnly.Value)
            ? NodeGenerator.NodesPerChapter
            : NodeGenerator.DaysPerChapter * 5;   // 火堆不占天数

        /// <summary>旗帜数 = 大关数 + 1；旗间波次按 3/4/5/5/6。</summary>
        public static int MaxWaveForChapter(int chapter)
        {
            // 游戏硬规则：每 10 波一个超大波，且波数不能低于 10
            // 大关 N → 旗帜数 = N+1 → 波数 = (N+1) * 10
            int flags = chapter + 1;
            return flags * 10;
        }

        /// <summary>当前队伍（-1 = 未选）。</summary>
        public static int TeamIndex = -1;

        // ======================================================================
        // 精英关：递进概率
        //
        // 规则（用户定）：
        //   · 每个普通战斗节点生成时掷一次：当前累积概率 % 出精英
        //   · 没出精英 → 概率 +25%
        //   · 出了精英（玩家打完精英关）→ 归零重计
        //   · 火堆 / Boss 节点不掷、也不累计（4 战 1 章的规模下保证大概率出一次）
        // ======================================================================

        /// <summary>当前累积的精英概率（百分数，0~100）。跨局在 ResetPerRun 清零。</summary>
        internal static int ElitePity;

        /// <summary>已掷过的节点结果缓存：节点索引 → 是否精英。防止三选一三个方案各掷一次。</summary>
        private static readonly Dictionary<int, bool> _eliteRolled = new Dictionary<int, bool>();

        /// <summary>
        /// 节点生成时调用：这个节点是不是精英。
        /// 同一节点只掷一次（结果缓存），三选一的三个方案共享同一结果 ——
        /// 玩家不能靠反复进出选关刷"这关是不是精英"，概率也不会被三次判定刷高三倍。
        /// 归零在玩家真正打完精英关之后（CheckClear 里做）。
        /// </summary>
        internal static bool RollEliteForNode(int nodeIndex)
        {
            // 火堆 / Boss 不参与精英判定
            if (NodeGenerator.IsCampfireNode(nodeIndex)) return false;
            if (NodeGenerator.IsBossNode(nodeIndex)) return false;
            if (TestMode != null && TestMode.Value) return false;
            if (DifficultyKit.IsFirstDay(nodeIndex)) return false;   // 第一天不精英（三档统一）

            bool elite;
            if (_eliteRolled.TryGetValue(nodeIndex, out elite)) return elite;

            // 三档共用同一套触发：保底概率。炼狱不额外强制，只在"事件真的触发"时改变内部形态。
            if (ElitePity >= 100)
            {
                elite = true;   // 必出：累计到 100% 还没出过精英
            }
            else
            {
                int chance = DifficultyKit.EliteChance(ElitePity);
                elite = NodeGenerator.Rng.Next(100) < chance;
            }

            if (!elite) ElitePity += 25;
            // 出了不归零：归零在 CheckClear（玩家真的打完这场精英）时做。
            // 这样"掷出精英后强退"，下次回来概率保持高位，精英迟早会出现，符合设计意图。

            _eliteRolled[nodeIndex] = elite;
            if (elite) Log.LogInfo($"[Wander] 节点 {nodeIndex} 掷出精英（当前累计概率 {ElitePity}%）");
            return elite;
        }

        /// <summary>精英关打完后调用：计数归零（在 CheckClear 里）。</summary>
        internal static void ConsumeElitePity()
        {
            if (ElitePity <= 0) return;
            Log.LogInfo($"[Wander] 精英关已攻克，精英计数归零（原 {ElitePity}%）");
            ElitePity = 0;
        }

        /// <summary>跨局重置精英缓存（ResetPerRun 调用）。</summary>
        internal static void ResetEliteState()
        {
            ElitePity = 0;
            _eliteRolled.Clear();
        }

        /// <summary>进场卡组 = 选中队伍在 WanderTeam.txt 里配置的卡。</summary>
        public static PlantType[] TestDeck
        {
            get
            {
                try
                {
                    if (TeamConfig.All.Count == 0) return new PlantType[0];
                    int idx = TeamIndex >= 0 && TeamIndex < TeamConfig.All.Count ? TeamIndex : 0;
                    var cards = TeamConfig.All[idx].Cards;
                    var arr = new PlantType[cards.Count];
                    for (int i = 0; i < cards.Count; i++) arr[i] = (PlantType)cards[i].Plant;
                    return arr;
                }
                catch { return new PlantType[0]; }
            }
        }

        // ======================================================================
        // Load —— 补丁注册表
        // ⚠ 注册顺序与历史版本保持一致：Harmony 对同一目标方法的多个补丁按注册顺序执行，
        //    重排可能改变"探针先记血量、功能后改血量"这类隐含时序。分组注释只为阅读。
        // ======================================================================

        public override void Load()
        {
            Log = base.Log;
            BindConfig();

            Log.LogInfo($"{Name} v{Version} (构建 {BuildStamp}) loading...");
            var harmony = new Harmony(Guid);

            // ---- 独立入口与模态输入锁（EntryEngine） ----
            Patch(harmony, typeof(BaseMenu_GetCol_Patch));             // 神秘菜单改名/建队伍页
            Patch(harmony, typeof(ExpeditionNativeInputBlock));
            Patch(harmony, typeof(ExpeditionScrollPatch));
            Patch(harmony, typeof(ExpeditionExitPatch));
            Patch(harmony, typeof(ExpeditionBreach));
            Patch(harmony, typeof(ExpeditionCustomExit));
            Patch(harmony, typeof(ExpeditionExitFrame));
            Patch(harmony, typeof(ExpeditionPauseRules));
            Patch(harmony, typeof(ExpeditionRewardPauseBlock));
            Patch(harmony, typeof(ExpeditionBlockRestart));
            Patch(harmony, typeof(Mouse_Update_ModalBlock_Patch));   // 火堆/模态 UI 期间屏蔽原版点击

            // ---- 选卡界面（CardEngine） ----
            Patch(harmony, typeof(SeedLibrary_AddOurGroup_Patch));
            Patch(harmony, typeof(NoDefaultPool_Patch));        // 屏蔽默认普通卡池
            Patch(harmony, typeof(NoDefaultColorful_Patch));    // 屏蔽默认彩色卡池

            // ---- 僵尸出生链（顺序敏感：探针记录 → 强度放大 → 波血累加） ----
            Patch(harmony, typeof(Zombie_Start_ConfigProbe_Patch));     // 探针：关卡配置/血量
            Patch(harmony, typeof(WaveHealth_AddWaveZombie_Probe));     // 临时：波次血量
            Patch(harmony, typeof(WaveHealth_StartNextWave_Probe));     // 临时：切波时机
            Patch(harmony, typeof(ZombieWaveHealth_Patch));             // 修复：本波血量计入我们刷的怪

            // ---- 卡面交互（CardEngine） ----
            Patch(harmony, typeof(CardHover_Enter));
            Patch(harmony, typeof(CardHover_Exit));
            Patch(harmony, typeof(ReselectHide_ShowCards_Patch));
            Patch(harmony, typeof(SlotCard_Add_Patch));
            Patch(harmony, typeof(SlotCard_Remove_Patch));
            Patch(harmony, typeof(CoffeeBean_Apply_Patch));      // 咖啡豆撤加价
            Patch(harmony, typeof(CardCustomStats_Patch));

            // ---- 火堆 / 图鉴 交界处诊断标签（只打日志） ----
            Patch(harmony, typeof(Campfire_Enter_Tag));
            Patch(harmony, typeof(Campfire_Close_Tag));
            Patch(harmony, typeof(Almanac_OnBackEnter_Tag));
            Patch(harmony, typeof(CampAlmanacOpened));

            // ---- 流程钩子（RoomEngine） ----
            Patch(harmony, typeof(Board_UnlockEnter_Patch));
            Patch(harmony, typeof(UIMgr_LeaveWander_Patch));
            Patch(harmony, typeof(Board_Start_LockDifficulty_Patch)); // 难度锁
            Patch(harmony, typeof(Board_Update_WaveWatch_Patch));     // 波次/旗帜/探针
            Patch(harmony, typeof(ChoiceMenu_Confirm_Patch));         // 监听「选择」
            Patch(harmony, typeof(ChoiceMenu_Cancel_Patch));          // 监听「取消」
            Patch(harmony, typeof(ChoiceMenu_SelectWindow_Patch));    // 监听选中项
            Patch(harmony, typeof(ChoiceMenu_OnSelect_Patch));        // 监听 OnSelect
            Patch(harmony, typeof(Board_NoVictory_Patch));            // 关掉胜利条件（否则每帧空引用）
            Patch(harmony, typeof(ChoiceMenu_PopMenu_Patch));         // 监听菜单关闭
            Patch(harmony, typeof(SnapshotSlots_Patch));
            Patch(harmony, typeof(TheButton_PointerClick_Patch));     // 选项卡片上的 TheButton
            Patch(harmony, typeof(BoardVictory_Win_Patch));           // 禁止弹奖杯
            Patch(harmony, typeof(CustomVictory_Check_Patch));        // 禁止自定义关胜利判定
            Patch(harmony, typeof(ExpeditionPrizeFinish));
            Patch(harmony, typeof(ExpeditionDamageReady));
            Patch(harmony, typeof(ExpeditionPrizeClick));
            Patch(harmony, typeof(LevelTrophy_Block_Patch));          // 非最终关 Boss 不弹奖杯

            // ---- 关卡与出怪（WaveEngine） ----
            Patch(harmony, typeof(Zombie_Size_Patch));                // 按组配置僵尸体型
            Patch(harmony, typeof(Zombie_SpawnMult_Patch));           // SetZombie 返回即套用倍率（覆盖技能召唤）
            Patch(harmony, typeof(Zombie_SpawnMultMind_Patch));       // SetZombieWithMindControl 同
            Patch(harmony, typeof(UltimateSword_StartMult_Patch));    // 244 究极万年不化骨 override Start
            Patch(harmony, typeof(ZombieData_PlanMult_Patch));        // 按组设置僵尸血量倍率
            Patch(harmony, typeof(Zombie_StrengthPerWave_Patch));     // 局内强度递增（默认关）
            Patch(harmony, typeof(CreateZombie_Count_Patch));         // 出怪计数（探针）
            Patch(harmony, typeof(LevelRegistry_TryGetLevel_Patch));  // 提供我们造的关卡
            Patch(harmony, typeof(LevelData_SpawnConfig_Patch));      // 补 SpawnConfig（NewZombieUpdate 需要）
            Patch(harmony, typeof(WaveManager_GetMaxWave_Patch));     // 波数

            Patch(harmony, typeof(PreviewInitTrace));
            Patch(harmony, typeof(PreviewModelTrace));
            Patch(harmony, typeof(PreviewUiTrace));
            Patch(harmony, typeof(PreviewLookTrace));
            Patch(harmony, typeof(PreviewStartTrace));

            // ---- 进关参数探针 ----
            Patch(harmony, typeof(UIMgr_EnterGame_Patch));            // 进关参数探针

            GroupLoader.Load();
            TeamLoader.Load();
            WanderBag.Load();
            PlantTraits.Load();
            ExpeditionSave.Load();   // 有远征存档则恢复关卡与卡组，供选队页「继续」
            CardTooltipBehaviour.Register();
            Splash.Register();
            Splash.Load();
            ExpeditionFrameDriver.Register(); // 正式地图输入锁与商店倒计时，不能随 F8 样机删除

            LogConfigSummary();
            Log.LogInfo($"{Name} loaded.");
        }

        private static void Patch(Harmony harmony, Type t)
        {
            try { harmony.PatchAll(t); Log.LogInfo("[Patch] OK   " + t.Name); }
            catch (Exception e) { Log.LogError("[Patch] FAIL " + t.Name + ": " + e.Message); }
        }
    }
}
