// BaseConfig.cs —— 插件配置层
// 职责：声明全部 ConfigEntry 静态字段、启动时 Config.Bind 绑定默认值、打印一遍生效配置。
// 入口：Plugin.Load() 第一件事调用 BindConfig()，之后各模块一律通过 Plugin.Xxx.Value 读取。
// 注意：
//   · 分组名 / 键名 / 默认值 / 绑定顺序就是产品行为 —— BepInEx 按绑定顺序写 cfg 文件，
//     调整顺序会把玩家的 Wander.cfg 重排，非必要不动。
//   · cfg 里已有键时以 cfg 为准，改这里的默认值对老玩家不生效（坑 1）。

using BepInEx.Configuration;

namespace Wander
{
    /// <summary>配置读取兜底：entry 为 null（未绑上）时用 fallback，避免各模块各写一份。</summary>
    internal static class CfgUtil
    {
        internal static float F(ConfigEntry<float> e, float fallback) => e != null ? e.Value : fallback;
    }

    public partial class Plugin
    {
        // ================= 总开关 =================
        public static ConfigEntry<bool> Enabled;

        // ================= Wander 组 =================
        public static ConfigEntry<float> StrengthPerWave;
        public static ConfigEntry<float> ZombieCountMultiplier;

        /// <summary>卡牌进场时的初始冷却：>=0 直接设成该值（0=就绪），<0 = 满冷却。</summary>
        public static ConfigEntry<float> InitialCooldown;

        /// <summary>按特性表品质给卡面上色（false = 完全不动卡面）。</summary>
        public static ConfigEntry<bool> RarityCardBg;

        // ---- 波次点数曲线（每波出怪量由"点数预算"决定） ----
        //   点数 = min(上限, 基础 + 涨幅×(波次-1))
        //   基础 = SpawnBasePoints + SpawnBasePerDay × 天数
        //   涨幅 = SpawnWaveStep   + SpawnStepPerDay × 天数
        //   上限 = SpawnCap        + SpawnCapPerDay  × 天数
        public static ConfigEntry<float> SpawnBasePoints;
        public static ConfigEntry<float> SpawnWaveStep;
        public static ConfigEntry<float> SpawnCap;
        public static ConfigEntry<float> SpawnBasePerChapter;
        public static ConfigEntry<float> SpawnStepPerChapter;
        public static ConfigEntry<float> SpawnCapPerChapter;

        // ---- 难度档位：六条刷怪属性的「困难 / 炼狱」两档 ----
        //   不带后缀的是「普通」，语义与老版本一致（老 cfg 不用改）。
        public static ConfigEntry<float> SpawnBasePoints_Mid, SpawnBasePoints_Hard;
        public static ConfigEntry<float> SpawnWaveStep_Mid, SpawnWaveStep_Hard;
        public static ConfigEntry<float> SpawnCap_Mid, SpawnCap_Hard;
        public static ConfigEntry<float> SpawnBasePerDay_Mid, SpawnBasePerDay_Hard;
        public static ConfigEntry<float> SpawnStepPerDay_Mid, SpawnStepPerDay_Hard;
        public static ConfigEntry<float> SpawnCapPerDay_Mid, SpawnCapPerDay_Hard;
        public static ConfigEntry<float> SpawnBaseIncrease;
        public static ConfigEntry<float> SpawnStepIncrease;
        public static ConfigEntry<float> SpawnCapIncrease;
        // 章节增幅也分三档（倍率语义：value × (1 + inc × (chapter-1))）
        public static ConfigEntry<float> SpawnBaseIncrease_Mid, SpawnBaseIncrease_Hard;
        public static ConfigEntry<float> SpawnStepIncrease_Mid, SpawnStepIncrease_Hard;
        public static ConfigEntry<float> SpawnCapIncrease_Mid, SpawnCapIncrease_Hard;
        public static ConfigEntry<float> FlagRampPerFlag;
        public static ConfigEntry<float> SpawnEarlyScale;
        public static ConfigEntry<float> FlagWaveFactor;

        // ---- 掉卡品质权重（c = 章节 + Boss 加成，Boss 关 +2） ----
        //   白 = DropWhiteBase   - (c-1) * DropWhiteStep
        //   绿 = DropGreenBase   - (c-1) * DropGreenStep
        //   蓝 = DropBlueBase    + (c-1) * DropBlueStep
        //   紫 = max(0, c - DropPurpleFrom) * DropPurpleStep
        //   金 = max(0, c - DropGoldFrom)   * DropGoldStep
        /// <summary>掉卡修正：非白卡权重 ×倍率、白卡 ÷倍率（普通 = 1）。</summary>
        public static ConfigEntry<float> DropMidMul, DropHardMul;

        public static ConfigEntry<float> DropWhiteBase, DropWhiteStep;
        public static ConfigEntry<float> DropGreenBase, DropGreenStep;
        public static ConfigEntry<float> DropBlueBase, DropBlueStep;
        public static ConfigEntry<float> DropPurpleFrom, DropPurpleStep;
        public static ConfigEntry<float> DropGoldFrom, DropGoldStep;

        /// <summary>
        /// 指定植物的掉卡权重倍率，格式 "植物ID:倍率,植物ID:倍率"。
        /// 例：向日葵(1) 出率翻三倍 → "1:3"。只影响同品质池子内部的抽取比例。
        /// </summary>
        public static ConfigEntry<string> DropBoost;

        // ================= Debug 组 =================
        public static ConfigEntry<bool> BlockVictory;
        public static ConfigEntry<bool> TestChapterOnly;
        public static ConfigEntry<bool> TestMode;
        public static ConfigEntry<int> TestNodeIndex;

        /// <summary>探针日志总开关：false 时所有 [探针/...] 静默（补丁仍在，只是不写日志）。发布时关掉。</summary>
        public static ConfigEntry<bool> EnableProbes;

        /// <summary>绑定所有配置项（顺序与历史版本保持一致，勿重排）。</summary>
        internal void BindConfig()
        {
            Enabled = Config.Bind("General", "Enabled", true, "总开关");

            // ---- Debug ----
            BlockVictory = Config.Bind("Debug", "BlockVictory", true,
                "拦截原生胜利/奖杯");
            TestChapterOnly = Config.Bind("Debug", "TestChapterOnly", false,
                "测试用：只打一章就通关；false = 5 章全部打完");
            TestMode = Config.Bind("Debug", "TestMode", false,
                "测试模式：只有普僵、只有 5 波、走原生出怪");
            TestNodeIndex = Config.Bind("Debug", "TestNodeIndex", 0,
                "调试用：进入时使用的节点序号（0 起）。0~2 = 单组；3~4 = 弱+强 两组");
            EnableProbes = Config.Bind("Debug", "EnableProbes", true,
                "探针日志开关（[探针/...] 系列）。发布时关 false");

            // ---- Spawn ----
            SpawnBasePoints = Config.Bind("Spawn", "SpawnBasePoints", 1.0f, "普通：每波点数：基础（第 0 天）");
            SpawnWaveStep = Config.Bind("Spawn", "SpawnWaveStep", 0.5f, "普通：每波点数：每波涨幅");
            SpawnCap = Config.Bind("Spawn", "SpawnCap", 15f, "普通：每波点数：单波上限");
            
            SpawnBasePerChapter = Config.Bind("Spawn", "SpawnBasePerDay", 0.10f, "普通：每波点数：每天基础 +多少");
            SpawnStepPerChapter = Config.Bind("Spawn", "SpawnStepPerDay", 0.05f, "普通：每波点数：每天涨幅 +多少");
            SpawnCapPerChapter = Config.Bind("Spawn", "SpawnCapPerDay", 1.5f, "普通：每波点数：每天上限 +多少");

            SpawnBaseIncrease = Config.Bind("Spawn", "SpawnBaseIncrease", 0.01f, "普通：每升一章，基础点数 +多少（加算)");
            SpawnStepIncrease = Config.Bind("Spawn", "SpawnStepIncrease", 0.005f, "普通：每升一章，每波涨幅 +多少（加算）");
            SpawnCapIncrease = Config.Bind("Spawn", "SpawnCapIncrease", 0.20f, "普通：每升一章，单波上限 +多少（加算)");
            // ---- 难度：六条刷怪属性的困难/炼狱档 ----
            SpawnBasePoints_Mid = Config.Bind("Spawn", "SpawnBasePoints_Mid", 1.20f, "困难：每波点数基础");
            SpawnWaveStep_Mid = Config.Bind("Spawn", "SpawnWaveStep_Mid", 0.80f, "困难：每波点数涨幅");
            SpawnCap_Mid = Config.Bind("Spawn", "SpawnCap_Mid", 20f, "困难：单波点数上限");

            SpawnBasePerDay_Mid = Config.Bind("Spawn", "SpawnBasePerDay_Mid", 0.12f, "困难：每天基础 +多少");
            SpawnStepPerDay_Mid = Config.Bind("Spawn", "SpawnStepPerDay_Mid", 0.08f, "困难：每天涨幅 +多少");
            SpawnCapPerDay_Mid = Config.Bind("Spawn", "SpawnCapPerDay_Mid", 2.0f, "困难：每天上限 +多少");

            SpawnBaseIncrease_Mid = Config.Bind("Spawn", "SpawnBaseIncrease_Mid", 0.02f, "困难：每升一章，基础点数 +多少（加算)");
            SpawnStepIncrease_Mid = Config.Bind("Spawn", "SpawnStepIncrease_Mid", 0.01f, "困难：每升一章，每波涨幅 +多少（加算）");
            SpawnCapIncrease_Mid = Config.Bind("Spawn", "SpawnCapIncrease_Mid", 0.35f, "困难：每升一章，单波上限 +多少（加算)");

            SpawnBasePoints_Hard = Config.Bind("Spawn", "SpawnBasePoints_Hard", 1.50f, "炼狱：每波点数基础");
            SpawnWaveStep_Hard = Config.Bind("Spawn", "SpawnWaveStep_Hard", 1.00f, "炼狱：每波点数涨幅");
            SpawnCap_Hard = Config.Bind("Spawn", "SpawnCap_Hard", 20f, "炼狱：单波点数上限");

            SpawnBasePerDay_Hard = Config.Bind("Spawn", "SpawnBasePerDay_Hard", 0.15f, "炼狱：每天基础 +多少");
            SpawnStepPerDay_Hard = Config.Bind("Spawn", "SpawnStepPerDay_Hard", 0.10f, "炼狱：每天涨幅 +多少");
            SpawnCapPerDay_Hard = Config.Bind("Spawn", "SpawnCapPerDay_Hard", 2.5f, "炼狱：每天上限 +多少");

            SpawnBaseIncrease_Hard = Config.Bind("Spawn", "SpawnBaseIncrease_Hard", 0.025f, "炼狱：每升一章，基础点数 +多少（加算)");
            SpawnStepIncrease_Hard = Config.Bind("Spawn", "SpawnStepIncrease_Hard", 0.0125f, "炼狱：每升一章，每波涨幅 +多少（加算）");
            SpawnCapIncrease_Hard = Config.Bind("Spawn", "SpawnCapIncrease_Hard", 0.5f, "炼狱：每升一章，单波上限 +多少（加算)");

            FlagRampPerFlag = Config.Bind("Spawn", "FlagRampPerFlag", 0.1f, "每过一面旗，整关总刷怪量 +多少倍率");
            FlagWaveFactor = Config.Bind("Spawn", "FlagWaveFactor", 1.5f,
                "非 Boss 关的旗帜波（每 10 波）出怪额倍率：在单波上限之上再乘这个值（1 = 不加压）");

            // ---- Drop ----
            //DropMidMul = Config.Bind("Drop", "DropMidMul", 1.00f, "困难：掉卡修正（非白卡×此值、白卡÷此值）");
            //DropHardMul = Config.Bind("Drop", "DropHardMul", 1.00f, "炼狱：掉卡修正（非白卡×此值、白卡÷此值）");
            //这个先不做 卡牌构建砍卡牌概率太伤了 --Stec

            DropWhiteBase = Config.Bind("Drop", "DropWhiteBase", 500f, "白卡权重基数");
            DropWhiteStep = Config.Bind("Drop", "DropWhiteStep", 80f, "白卡权重每章减少");
            DropGreenBase = Config.Bind("Drop", "DropGreenBase", 300f, "绿卡权重基数");
            DropGreenStep = Config.Bind("Drop", "DropGreenStep", 50f, "绿卡权重每章减少");
            DropBlueBase = Config.Bind("Drop", "DropBlueBase", 0f, "蓝卡权重基数");
            DropBlueStep = Config.Bind("Drop", "DropBlueStep", 65f, "蓝卡权重每章增加");
            DropPurpleFrom = Config.Bind("Drop", "DropPurpleFrom", 3f, "紫卡从第几章开始出现（c 超过它才有权重）");
            DropPurpleStep = Config.Bind("Drop", "DropPurpleStep", 25f, "紫卡权重每章增加");
            DropGoldFrom = Config.Bind("Drop", "DropGoldFrom", 3f, "金卡从第几章开始出现");
            DropGoldStep = Config.Bind("Drop", "DropGoldStep", 10f, "金卡权重每章增加");
            DropBoost = Config.Bind("Drop", "DropBoost",
                " 1223:4,1224:4,1225:4,1226:4,1265:4,1481:4,1482:4,1483:4,35:2,12:2,1140:8,31:2,2:2,211:4,1:8,1000:8,1002:8,1006:8,1009:8,1014:8,1031:8,1033:8,1077:8,1111:8,1154:8,1184:8,1187:8,1245:8,1246:8,1304:8,1308:8,1324:8,1325:8,1326:8,1348:8,1419:8,1510:8,905:8,929:8,934:8,963:8,974:8,988:8",
                "指定植物掉卡权重倍率，格式 植物ID:倍率，逗号分隔（默认：向日葵系 23 种全部 3 倍）");

            // ---- Wander ----
            StrengthPerWave = Config.Bind("Wander", "StrengthPerWave", 0f,
                "局内强度递增：每过一波，僵尸本体血量/护甲 +15%（0 = 关闭）");
            RarityCardBg = Config.Bind("Wander", "RarityCardBg", true, "按稀有度改卡面底色（只写 cardBgType，不重绘卡面）");
            InitialCooldown = Config.Bind("Wander", "InitialCooldown", 999f,
                "卡牌初始冷却：999 = 进场直接就绪（默认）；-1 = 进场满冷却；0 = 从头开始转");
            ZombieCountMultiplier = Config.Bind("Wander", "ZombieCountMultiplier", 20.0f,
                "每波出怪量的倍率（BoardConfig.zombieCountMultiplier）");
        }

        /// <summary>启动时把关键配置打一遍日志（位置与历史版本一致：所有 Loader 跑完之后）。</summary>
        internal void LogConfigSummary()
        {
            Log.LogInfo($"[配置] TestMode={TestMode?.Value} TestChapterOnly={TestChapterOnly?.Value}");
        }
    }
}
