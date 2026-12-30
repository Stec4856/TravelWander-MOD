// CampfireAlmanacProbe.cs —— 火堆 / 图鉴 交界处的诊断标签
// 职责：只打日志，不改变任何游戏行为。
//
// 为什么需要：
//   从火堆打开图鉴后，返回时交互会漏到原生 UI 上（点穿）。
//   怀疑是「返回时火堆没有重新接管交互」——但没有证据链，先埋三个点：
//     · 进火堆   CampfireRoom.Enter
//     · 出火堆   CampfireUi.Close
//     · 图鉴返回 Almanac.OnBackEnter
//   三个点都带同一套状态字段，日志按时间排下来就能看出是谁没接上。
//
// 关于"热储存的标签"：
//   这里只在事件发生时打一行，不缓存任何字符串/对象引用。
//   大退（回主菜单或退游戏）时进程内这些临时字符串自然被回收，没有泄漏风险。

using HarmonyLib;

namespace Wander
{
    /// <summary>统一的火堆状态快照，避免每处各拼一份。</summary>
    internal static class CampfireTag
    {
        internal static string Snapshot()
        {
            int floor = -1;
            bool isCampfireNode = false;
            try
            {
                floor = Plugin.FloorIndex;
                isCampfireNode = NodeGenerator.IsCampfireNode(floor);
            }
            catch { }

            bool active = false, isOpen = false, modal = false, inRun = false;
            try { active = CampfireRoom.Active; } catch { }
            try { isOpen = CampfireUi.IsOpen; } catch { }
            try { modal = Plugin.ModalUiOpen; } catch { }
            try { inRun = Plugin.InWanderRun; } catch { }

            return $"第{Plugin.Chapter}章 FloorIndex={floor} 火堆节点={isCampfireNode} " +
                   $"Active={active} IsOpen={isOpen} ModalUiOpen={modal} InWanderRun={inRun}";
        }
    }

    /// <summary>进火堆：在 CampfireUi.Open 之后打一行。</summary>
    [HarmonyPatch(typeof(CampfireRoom), nameof(CampfireRoom.Enter))]
    public static class Campfire_Enter_Tag
    {
        static void Postfix()
        {
            try { Plugin.Log?.LogInfo("[火堆] >>> 进入火堆 | " + CampfireTag.Snapshot()); }
            catch { }
        }
    }

    /// <summary>出火堆：在 Close 之后打一行（此时 _root 已销毁、锁已放开）。</summary>
    [HarmonyPatch(typeof(CampfireUi), nameof(CampfireUi.Close))]
    public static class Campfire_Close_Tag
    {
        static void Postfix()
        {
            try { Plugin.Log?.LogInfo("[火堆] <<< 离开火堆 | " + CampfireTag.Snapshot()); }
            catch { }
        }
    }

    /// <summary>
    /// 图鉴返回：这是"点穿"发生的那一帧。
    ///
    /// 期望：如果 FloorIndex 还停在火堆节点（火堆节点= True），
    ///       那返回后必须有人重新接管交互；否则 ModalUiOpen=False + 原生 collider 全开 = 点穿。
    /// 如果 火堆节点= False，说明火堆本来就该结束，问题在别处（不是重开没做）。
    /// </summary>
    [HarmonyPatch(typeof(Almanac), nameof(Almanac.OnBackEnter))]
    public static class Almanac_OnBackEnter_Tag
    {
        static void Postfix()
        {
            try { Plugin.Log?.LogInfo("[火堆] <-- 图鉴返回 OnBackEnter | " + CampfireTag.Snapshot()); }
            catch { }
        }
    }
}
