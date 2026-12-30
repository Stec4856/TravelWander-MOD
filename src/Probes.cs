// Probes.cs —— 探针集中处
// 职责：
//   1. Probe 工具类：所有 [探针/...] 日志的统一出口，由 [Debug] EnableProbes 一键开关。
//      补丁照常注册（运行行为不变），只是关闭时不写日志。
//   2. 纯探针补丁（只观察、不改变游戏行为）：出怪计数 / 进关参数 / 关卡配置 / 波次血量。
// 规则：
//   · 游戏功能代码里需要诊断日志时调 Probe.Log / Probe.LogOnce，不要直接 Plugin.Log。
//   · 业务日志（[卡包]/[Wander]/[存档] 等玩家要看的）不走 Probe，不受开关影响。
//   · 本文件未注册的类仅作历史保留，不要顺手注册。

using System.Collections.Generic;
using System.Text;
using HarmonyLib;

namespace Wander
{
    // ================= 探针出口 =================

    /// <summary>探针日志开关与辅助。开关读 [Debug] EnableProbes。</summary>
    internal static class Probe
    {
        internal static bool On => Plugin.EnableProbes != null && Plugin.EnableProbes.Value;

        internal static void Log(string msg)
        {
            if (!On) return;
            try { Plugin.Log?.LogInfo(msg); } catch { }
        }

        private static readonly HashSet<string> _onceKeys = new HashSet<string>();

        /// <summary>同一 key 只打一次（per-process）。</summary>
        internal static void LogOnce(string key, string msg)
        {
            if (!On) return;
            if (!_onceKeys.Add(key)) return;
            try { Plugin.Log?.LogInfo(msg); } catch { }
        }
    }

    // ================= 出怪计数 =================

    /// <summary>每波出怪计数（供"波次切换"日志引用上一波明细）。</summary>
    internal static class SpawnCounter
    {
        private static readonly Dictionary<string, int> _byType = new Dictionary<string, int>();
        private static int _count;
        private static int _detailLogged;

        internal static void OnSpawn(string type)
        {
            _count++;
            _byType[type] = _byType.TryGetValue(type, out int v) ? v + 1 : 1;

            if (_detailLogged < 60)
            {
                _detailLogged++;
                int wave = -1;
                try { if (Board.Instance != null) wave = Board.Instance.theWave; } catch { }
                Probe.Log($"[探针/出怪] 第{wave}波 生成 {type}（本波第 {_count} 只）");
            }
        }

        /// <summary>取走并清零计数，返回"共N只 [类型x数量 ...]"摘要。</summary>
        internal static string Take()
        {
            int n = _count;
            var sb = new StringBuilder();
            foreach (var kv in _byType) sb.Append(kv.Key).Append('x').Append(kv.Value).Append(' ');
            _count = 0;
            _byType.Clear();
            return $"共{n}只 [{sb.ToString().Trim()}]";
        }
    }

    [HarmonyPatch(typeof(CreateZombie), nameof(CreateZombie.SetZombie))]
    public static class CreateZombie_Count_Patch
    {
        static void Prefix(ref ZombieType theZombieType)
        {
            try { SpawnCounter.OnSpawn(theZombieType.ToString()); }
            catch { }
        }
    }

    // ================= 进关参数 =================

    /// <summary>看 EnterGame 实际收到的参数（流浪局内）。</summary>
    [HarmonyPatch(typeof(UIMgr), "EnterGame")]
    public static class UIMgr_EnterGame_Patch
    {
        static void Prefix(object[] __args)
        {
            try
            {
                if (!Plugin.InWanderRun || !Probe.On) return;
                string s = "";
                if (__args != null)
                    for (int i = 0; i < __args.Length; i++) s += $"[{i}]={__args[i]} ";
                Probe.Log("[Wander] UIMgr.EnterGame 参数: " + s);
            }
            catch { }
        }
    }

    // ================= 关卡配置 / 僵尸出生 =================

    /// <summary>
    /// 探针：僵尸出生时 dump 关卡配置 + 前 30 只僵尸的血量。
    /// 原本是 Zombie_Start_HealthProbe_Patch；局内强度递增已拆到 Zombie_StrengthPerWave_Patch（WaveEngine.cs）。
    /// </summary>
    [HarmonyPatch(typeof(Zombie), nameof(Zombie.Start))]
    public static class Zombie_Start_ConfigProbe_Patch
    {
        private static int _count;

        static void Postfix(Zombie __instance)
        {
            try
            {
                if (__instance == null) return;

                // 关闭日志时仍保留原本的前 30 只计数语义，不查询关卡和棋盘。
                bool sample = Plugin.InWanderRun && _count < 30;
                if (sample) _count++;
                if (!Probe.On) return;

                // 所有关卡都打一份配置，方便和主线对照
                try
                {
                    GameLevel.LevelData ld = null;
                    GameLevel.LevelManager.TryGetLevelData(out ld);
                    if (ld != null)
                    {
                        Probe.Log($"[探针/配置] 关卡={ld.Name} type={ld.LevelType} no={ld.LevelNumber} " +
                            $"maxWave={ld.MaxWave} cards={ld.CardCount} scene={ld.SceneType} " +
                            $"spawn={ld.SpawnZombies?.Count}");
                        var c = ld.Config;
                        if (c != null)
                        {
                            Probe.Log($"[探针/配置] 倍率: count={c.zombieCountMultiplier} " +
                                $"health={c.zombieHealthMultiplier} damage={c.zombieDamageMultiplier} " +
                                $"speed={c.zombieSpeedMultiplier} armor={c.zombieStartAmmor} " +
                                $"waveInterval={c.waveInterval} firstWave={c.firstWaveArrivedTimer}");
                        }
                    }
                }
                catch { }

                if (!sample) return;

                int wave = -1;
                try { if (Board.Instance != null) wave = Board.Instance.theWave; } catch { }

                Probe.Log($"[Wander/僵尸] 类型={__instance.theZombieType} 波次={wave} " +
                          $"血={__instance.theHealth}/{__instance.theMaxHealth} " +
                          $"护甲={__instance.theFirstArmorHealth}/{__instance.theFirstArmorMaxHealth}");
            }
            catch { }
        }
    }

    // ================= 波次血量 =================

    /// <summary>
    /// 探针：波次总血量是否包含我们刷的怪。
    /// 游戏用 Board.zombieCurrentWaveHealth 判断"本波已清空"，清空就提前刷下一波。
    /// </summary>
    [HarmonyPatch(typeof(BoardEntity), "AddWaveZombie")]
    public static class WaveHealth_AddWaveZombie_Probe
    {
        static void Postfix(int wave, Zombie zombie)
        {
            try
            {
                if (!Probe.On) return;
                var b = Board.Instance;
                if (b == null) return;
                Probe.Log($"[波血] AddWaveZombie wave={wave} 波血={b.zombieCurrentWaveHealth:F0} 总血={b.zombieTotalHealth:F0} 出生血={b.zombieSpawnHealth:F0}");
            }
            catch { }
        }
    }

    /// <summary>探针：每次真正切波时，记当时的波血和倒计时。</summary>
    [HarmonyPatch(typeof(Board), "StartNextWave")]
    public static class WaveHealth_StartNextWave_Probe
    {
        static void Postfix(Board __instance)
        {
            try
            {
                if (!Probe.On || __instance == null) return;
                Probe.Log($"[波血] StartNextWave → theWave={__instance.theWave} 波血={__instance.zombieCurrentWaveHealth:F0} 倒计时={__instance.timeUntilNextWave:F1}");
            }
            catch { }
        }
    }
}
