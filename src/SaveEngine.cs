// SaveEngine.cs —— 进度存档
// 职责：把 章 / 天 / 队伍 / 关卡编号 / 怪组 写进 WanderSave.txt，并在「读取存档」时还原成 NodePlan。
// 调用链：Plugin.EnterCurrentLevel → WanderSave.Save；MenuEntry.Dispatch(ActionLoadSave) → WanderSave.TryLoad
//         → 回填 Plugin.Chapter / FloorIndex / TeamIndex / CurrentLevelNumber / CurrentPlan → Plugin.EnterCurrentLevel。
// 说明：怪组按 id 从 ZombieGroups.All 反查，存档里没有有效怪组时读取失败并返回 false。

using BepInEx;
using System.Collections.Generic;
using System.IO;
using System;
using System.Text;

namespace Wander
{
/// <summary>存档：记录当前进度（章/天/队伍/关卡/怪组），用于"读取存档"继续。</summary>
    internal static class WanderSave
    {
        internal static string FilePath => Path.Combine(Paths.ConfigPath, "WanderSave.txt");

        internal static void Save()
        {
            try
            {
                var plan = Plugin.CurrentPlan;
                if (plan == null) return;

                var ids = new List<string>();
                foreach (var g in plan.Groups) ids.Add(g.Id);

                var lines = new List<string>
                {
                    "# 旅行流浪存档（自动生成）",
                    $"chapter={Plugin.Chapter}",
                    $"difficulty={DifficultyKit.Id(DifficultyKit.Current)}",
                    $"elitepity={Plugin.ElitePity}",
                    $"elite={(plan.Elite ? 1 : 0)}",
                    $"chapterlocked={(Plugin.ChapterPlan != null ? 1 : 0)}",
                    $"floor={Plugin.FloorIndex}",
                    $"team={Plugin.TeamIndex}",
                    $"map={Plugin.MapGroup}",
                    $"scene={(int)plan.Scene}",
                    $"maxwave={plan.MaxWave}",
                    $"groups={string.Join(",", ids)}",
                    $"boss={(plan.BossGroup != null ? plan.BossGroup.Id : "")}",
                };
                File.WriteAllLines(FilePath, lines, new UTF8Encoding(false));
                Plugin.Log.LogInfo($"[存档] 已保存：第{Plugin.Chapter}章 第{Plugin.FloorIndex + 1}天 队伍{Plugin.TeamIndex}");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[存档] 保存失败: " + e.Message); }
        }

        internal static bool Exists() => File.Exists(FilePath);

        /// <summary>读档并把进度恢复到 Plugin 状态，返回是否成功。</summary>
        internal static bool TryLoad()
        {
            try
            {
                if (!File.Exists(FilePath)) return false;
                var kv = new Dictionary<string, string>();
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    string s = line.Trim();
                    if (s.Length == 0 || s.StartsWith("#")) continue;
                    int eq = s.IndexOf('=');
                    if (eq <= 0) continue;
                    kv[s.Substring(0, eq)] = s.Substring(eq + 1);
                }

                int chapter = kv.TryGetValue("chapter", out var cs) && int.TryParse(cs, out int c) ? c : 1;
                int floor = kv.TryGetValue("floor", out var fs) && int.TryParse(fs, out int f) ? f : 0;
                int team = kv.TryGetValue("team", out var ts) && int.TryParse(ts, out int t) ? t : 0;
                // level 不再从存档读：它由 (chapter, floor) 唯一决定，避免两处打架。
                // 老存档里的 level 行直接忽略。
                int scene = kv.TryGetValue("scene", out var ss) && int.TryParse(ss, out int sc) ? sc : 0;
                int maxWave = kv.TryGetValue("maxwave", out var ms) && int.TryParse(ms, out int mw) ? mw : Plugin.MaxWaveForChapter(chapter);

                var groups = new List<ZombieGroups.Group>();
                if (kv.TryGetValue("groups", out var gs))
                    foreach (var id in gs.Split(','))
                        foreach (var g in ZombieGroups.All)
                            if (g.Id == id.Trim()) { groups.Add(g); break; }

                ZombieGroups.Group boss = null;
                if (kv.TryGetValue("boss", out var bs) && !string.IsNullOrEmpty(bs))
                    foreach (var g in ZombieGroups.All)
                        if (g.Id == bs.Trim()) { boss = g; break; }

                if (groups.Count == 0) { Plugin.Log.LogWarning("[存档] 存档里没有有效怪组"); return false; }

                // 读档 = 回到"上一次选关进关"那一刻：卡包也从磁盘重读，
                // 把内存里未提交的改动（当天扣的耐久、火堆奖励）一并丢掉。
                // 不重读的话，菜单读档会保留"已扣耐久"的内存状态，再打一遍就多扣一次。
                string map = kv.TryGetValue("map", out var mp) ? mp.Trim() : "classic";
                int levelNumber = Plugin.LevelNumberFor(chapter, floor);
                int elitePity = kv.TryGetValue("elitepity", out var ep) && int.TryParse(ep, out int pity) ? pity : 0;
                var difficulty = kv.TryGetValue("difficulty", out var df) && DifficultyKit.TryParse(df, out var diff)
                    ? diff : Difficulty.Easy;

                var plan = new NodePlan
                {
                    Chapter = chapter,
                    NodeIndex = floor,
                    Scene = (SceneType)scene,
                    MaxWave = maxWave,
                    BossGroup = boss,
                    // 保底概率不能推出已掷结果；旧档缺字段时沿用原来的普通关语义。
                    Elite = kv.TryGetValue("elite", out var elite) && elite.Trim() == "1",
                };
                // 基础组是代码里按地图构造的，不在 ZombieGroups.All 里，
                // 读档按 id 反查永远查不到它 → 必须在这里重新补回来，
                // 否则读档后的关卡完全没有普僵/路障/铁桶（表现为"打很久看不到普僵"）。
                plan.MapGroupId = map;
                int baseTier = NodeGenerator.SegmentTier(floor) + (chapter - 1);
                // 用场景对应的"池词条"重建 —— 裸地泳池是 bare+pool 两个词条，
                // 只按 MapGroupId 重建会丢掉泳池那三个基础怪。
                var basePools = MapGroups.GroupPoolsFor(plan.Scene, plan.MapGroupId);
                plan.Groups.Add(NodeGenerator.BuildBaseGroup(basePools, baseTier));
                foreach (var g in groups) plan.Groups.Add(g);

                // 方案和卡包都能读取后才清理上一局的闸门、待处理菜单和精英缓存。
                if (!WanderBag.Load()) return false;
                Plugin.ResetPerRun();
                Plugin.Chapter = chapter;
                Plugin.FloorIndex = floor;
                Plugin.TeamIndex = team;
                Plugin.CurrentLevelNumber = levelNumber;
                Plugin.InWanderRun = true;
                Plugin.NewRun = false;
                Plugin.MapGroup = map;
                Plugin.ElitePity = elitePity;
                DifficultyKit.Current = difficulty;
                Plugin.CurrentPlan = plan;

                // 本章锁定方案：存过就还原，读档后不再重新弹选关。
                // 没存（章初/老存档）就置空，让玩家正常选一次。
                if (kv.TryGetValue("chapterlocked", out var cl) && cl.Trim() == "1")
                    Plugin.ChapterPlan = plan;
                else
                    Plugin.ChapterPlan = null;
                Plugin.Log.LogInfo($"[存档] 已读取：第{chapter}章 第{floor + 1}天 队伍{team} 关卡{Plugin.CurrentLevelNumber} " +
                                    $"难度={DifficultyKit.Label(DifficultyKit.Current)} 组={plan.GroupNames}");
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[存档] 读取失败: " + e.Message);
                return false;
            }
        }

        internal static void Delete()
        {
            try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
        }
    }

}
