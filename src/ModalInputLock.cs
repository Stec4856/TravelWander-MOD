using HarmonyLib;

namespace Wander
{
    /// <summary>
    /// 模态 UI 打开时屏蔽原版点击交互（火堆 / 节点地图等全屏界面）。
    ///
    /// 为什么必须在自己这边做：原版植物/战场物件的点击**不走 uGUI**，
    /// 是游戏自己的 Mouse 单例每帧用自定义 IClickable 接口检测的。
    /// 全屏 Image 只能吞 uGUI 射线，对这套自建点击完全无效 —— 实测背后 UI 照样能被点到。
    ///
    /// 之前这段逻辑挂在 BalancePatch 里，靠反射读 Wander.Plugin.ModalUiOpen：
    ///   · 只装流浪包时完全没有拦截；
    ///   · 反射一旦对不上（字段改名/加载顺序）就静默失效。
    /// 现在直接放在 Wander 内部，读自己的静态字段，不依赖任何外部插件。
    ///
    /// 做法：ModalUiOpen 为真时让 Mouse.Update 直接跳过 ——
    /// 等效于"这个时刻没有鼠标"，所有 IClickable 都不会被触发。
    /// 火堆自己的按钮走 uGUI EventSystem，不受影响。
    /// </summary>
    [HarmonyPatch(typeof(Mouse), "Update")]
    public static class Mouse_Update_ModalBlock_Patch
    {
        static bool Prefix()
        {
            try
            {
                if (Plugin.Enabled != null && !Plugin.Enabled.Value) return true;

                if (!Plugin.ModalUiOpen) return true;
                return false;
            }
            catch { return true; }
        }
    }
}