using HarmonyLib;
using UnityEngine;
using System;

namespace Wander
{
    // 只接管原生已判定为失败的进家，避开免死、图腾等前置处理。
    [HarmonyPatch(typeof(GameLose), "HandleGameLose")]
    public static class ExpeditionBreach
    {
        static bool Prefix(Board __0)
        {
            if (!ExpeditionMap.CanReturnFromBattle || __0==null || Board.Instance!=__0) return true;
            ExpeditionMap.QueueBreach();
            return false;
        }
    }

    // 注意：不要再拦 InGameUI.OnMainMenuButtonClick。它按用途是「呼出暂停菜单」，
    // 手机端也用它打开菜单；把它当退关会让主菜单按钮直接变投降。
    // 「返回页面」走原生退关流程（InGameBtn / 暂停页退出），最终都会创建 CustomMenu，
    // 由下面的 ExpeditionCustomExit 捕获后统一按流浪的投降/选卡退出结算。

    // 暂停页的确认退出可绕过 BackToMenu，直接创建 CustomMenu。
    // Awake 时菜单尚未完成入栈，等原生 GameAPP 更新再弹出这个确切的实例。
    [HarmonyPatch(typeof(CustomMenu), "Awake")]
    public static class ExpeditionCustomExit
    {
        static CustomMenu pending;
        internal static bool Pending => !ReferenceEquals(pending,null);
        static long epoch;
        static void Postfix(CustomMenu __instance)
        {
            if (Plugin.Entering || ExpeditionMap.EnterCall || !(ExpeditionMap.CanReturnFromBattle || ExpeditionMap.ReturningFromExit || ExpeditionMap.Returning)) return;
            pending=__instance;epoch=ExpeditionMap.Epoch;
            try {
                var group=__instance.GetComponent<CanvasGroup>() ?? __instance.gameObject.AddComponent<CanvasGroup>();
                group.alpha=0f;group.interactable=false;group.blocksRaycasts=false;
                ExpeditionMap.CoverNativeExit();
            }catch(Exception e){Plugin.Log.LogWarning("[远征] 隐藏退场菜单异常："+e.Message);}
            Plugin.Log.LogInfo($"[远征] 捕获退关目标 CustomMenu frame={Time.frameCount}");
        }
        internal static void Finish()
        {
            if (ReferenceEquals(pending,null)) return;
            var menu=pending;
            pending=null;
            if(epoch!=ExpeditionMap.Epoch && !ExpeditionMap.Returning)return;
            if (!ExpeditionMap.CanReturnFromBattle && !ExpeditionMap.OwnsInput && !ExpeditionMap.Returning) return;
            try {
                if (menu!=null && menu.gameObject.activeInHierarchy) menu.PopMenu();
            } catch(Exception e) { Plugin.Log.LogError("[远征] 自定义菜单退场异常："+e); }
            finally {
                if (epoch==ExpeditionMap.Epoch && ExpeditionMap.CanReturnFromBattle) ExpeditionMap.ReturnFromBattle();
                Plugin.Log.LogInfo($"[远征] 已处理自定义菜单，地图接管={ExpeditionMap.OwnsInput}");
            }
        }
    }

    [HarmonyPatch(typeof(GameAPP), "Update")]
    public static class ExpeditionExitFrame
    {
        static void Postfix() { ExpeditionMap.FinishVictoryMap(); ExpeditionMap.FinishBreach(); ExpeditionCustomExit.Finish(); ExpeditionMap.CheckCampAlmanac(); ExpeditionMap.PumpGuide(); }
    }

    [HarmonyPatch(typeof(InGameUI), "PauseGame")]
    public static class ExpeditionRewardPauseBlock
    {
        static bool Prefix() => !ExpeditionMap.ResultPending && !ExpeditionMap.RewardOpen;
    }

    [HarmonyPatch(typeof(PauseMenu), "Awake")]
    public static class ExpeditionPauseRules
    {
        static void Postfix(PauseMenu __instance)
        {
            if (!ExpeditionMap.CanReturnFromBattle) return;
            if (__instance.btnRestart!=null) __instance.btnRestart.SetActive(false);
            if (__instance.checkRestart!=null) __instance.checkRestart.SetActive(false);
            Plugin.Log.LogInfo("[远征] 暂停菜单：已禁用重新开始");
        }
    }

    [HarmonyPatch(typeof(PauseMenu_Btn), "Restart")]
    public static class ExpeditionBlockRestart
    {
        static bool Prefix() => !ExpeditionMap.CanReturnFromBattle;
    }
}
