using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Wander
{
    /// <summary>
    /// 远征存读档：卡组与关卡信息分别写到 SaveInfo.GetDataPath()（与 Wander.json 同目录）。
    /// Save() 是给各检查点（战斗失败 / 火堆 / 战斗结算）统一调用的公开方法。
    /// </summary>
    public static class ExpeditionSave
    {
        internal const int CurrentVersion = 1;
        internal static string MapFile => Path.Combine(SaveInfo.GetDataPath(), "WanderSave.json");
        internal static string CardsFile => Path.Combine(SaveInfo.GetDataPath(), "WanderCard.json");

        static void WriteAtomic(string path, string text)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
            else File.Move(tmp, path);
        }

        static ExpeditionSaveData Capture(ExpeditionGrid grid)
        {
            var d = new ExpeditionSaveData
            {
                Version = CurrentVersion,
                TutorialStep = ExpeditionMap.GuideStep,
                TeamIndex = Plugin.TeamIndex,
                Position = grid.Position,
                Energy = grid.Energy,
                Target = -1,
                Finished = grid.Finished,
                BattlesCompleted = grid.BattlesCompleted,
                Day = grid.Day,
                Heat = (int[])grid.Heat.Clone(),
                Road = (bool[])grid.Road.Clone(),
                Known = (bool[])grid.Known.Clone(),
                Visited = (bool[])grid.Visited.Clone(),
                Tiles = grid.Tiles.Select(t => (int)t).ToArray(),
                LoadoutUsed = grid.Loadout.Used,
                LoadoutCapacity = grid.Loadout.Capacity,
            };
            if (grid.Camp != null)
            {
                d.CampHeat = grid.Camp.Heat;
                d.CampLight = grid.Camp.Light;
                d.CampScouted = grid.Camp.Scouted;
                d.CampClosed = grid.Camp.Closed;
            }
            d.Plans = ExpeditionMap.CapturePlans();
            return d;
        }

        /// <summary>
        /// 只写地图/关卡字段（地块、热度、道路、已探索、位置、体力、天数、营地、Loadout、节点方案 Plans）
        /// 到 WanderSave.json，不碰 WanderCard.json 与 GardenSave。
        /// 新图生成后、以及第一次生成某个节点的怪组/Boss 后调用。
        /// </summary>
        public static void SaveMap()
        {
            try
            {
                var grid = ExpeditionMap.CurrentGrid;
                if (grid == null) return;
                if (grid.Finished) { Clear(); return; }
                WriteAtomic(MapFile, JsonSerializer.Serialize(Capture(grid)));
                Plugin.Log.LogInfo($"[远征地图] 已保存：第{grid.Day}天 地块={grid.Position} 体力={grid.Energy} 方案={ExpeditionMap.CapturePlans().Count}");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[远征地图] 保存失败：" + e.Message); }
        }

        /// <summary>保存当前远征：关卡信息与卡组分别落盘，并同步 GardenSave.Pack。</summary>
        public static void Save()
        {
            try
            {
                var grid = ExpeditionMap.CurrentGrid;
                if (grid == null) return;
                if (grid.Finished) { Clear(); return; }
                var d = Capture(grid);
                WriteAtomic(MapFile, JsonSerializer.Serialize(d));
                var cardData = new ExpeditionCardData { Version = CurrentVersion };
                foreach (var c in WanderBag.Cards) cardData.Cards.Add(c.ToLine());
                WriteAtomic(CardsFile, JsonSerializer.Serialize(cardData));
                WanderBag.Save();   // 同步 GardenSave.Pack，保持旧路径一致
                Plugin.Log.LogInfo($"[远征存档] 已保存：第{grid.Day}天 地块={grid.Position} 体力={grid.Energy} 胜场={grid.BattlesCompleted} 卡={WanderBag.Cards.Count}");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[远征存档] 保存失败：" + e.Message); }
        }

        /// <summary>启动时读取远征存档（关卡信息 + 卡组）；无档返回 false。</summary>
        public static bool Load()
        {
            try
            {
                if (!File.Exists(MapFile)) return false;
                var d = JsonSerializer.Deserialize<ExpeditionSaveData>(File.ReadAllText(MapFile));
                if (d == null) throw new FormatException("存档为空");
                var grid = ExpeditionGrid.Restore(d);
                ExpeditionCardData cardData = null;
                if (File.Exists(CardsFile))
                {
                    cardData = JsonSerializer.Deserialize<ExpeditionCardData>(File.ReadAllText(CardsFile));
                    if (cardData == null || cardData.Version != CurrentVersion || cardData.Cards == null)
                        throw new InvalidDataException("远征卡组存档格式错误");
                }
                List<string> deck = cardData != null ? cardData.Cards : null;
                if (deck == null)
                {
                    try { deck = GardenSave.Read().Pack.ToList(); } catch { }
                }
                if (deck == null) throw new FileNotFoundException("缺少远征卡组存档");
                if (!WanderBag.LoadExpedition(deck)) throw new InvalidDataException("远征卡组存档无效");
                ExpeditionMap.Restore(grid, d.TeamIndex);
                ExpeditionMap.RestorePlans(d.Plans);
                ExpeditionMap.ResumeGuide(d.TutorialStep);
                Plugin.Log.LogInfo($"[远征存档] 已载入：第{grid.Day}天 地块={grid.Position} 体力={grid.Energy} 胜场={grid.BattlesCompleted} 卡={WanderBag.Cards.Count}");
                return true;
            }
            catch (Exception e) { Plugin.Log.LogWarning("[远征存档] 载入失败：" + e.Message); return false; }
        }

        /// <summary>远征结束/撤离/重开时删除远征存档（不触碰 GardenSave 的仓库与商店）。</summary>
        public static void Clear()
        {
            try
            {
                foreach (var path in new[] { MapFile, CardsFile })
                {
                    if (File.Exists(path)) File.Delete(path);
                    if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
                    if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp");
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[远征存档] 清理失败：" + e.Message); }
        }
    }
}
