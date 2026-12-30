using System;
using System.Collections.Generic;
using UnityEngine;

namespace Wander
{
    /// <summary>
    /// 原生交互锁：火堆（模态界面）开着时，用**游戏自己的菜单锁**把原版交互压住。
    ///
    /// 为什么之前没锁住：原生按钮是 `UIButton : MonoBehaviour`，靠 Unity 物理射线
    /// 打到 `Collider2D` 后触发 `OnMouseDown` 消息 ——
    ///   · 拦 `Mouse.Update`（自建 IClickable 轮询）没用；
    ///   · 关 `Selectable.interactable`（uGUI）也没用。
    ///
    /// 原版自己的做法在 `BaseMenu.set_Interactable`（RVA 0x7CD9C0）：
    ///     foreach (var c in collider2Ds) c.enabled = value;
    /// 即把该菜单下注册过的碰撞体整体关掉，物理射线就打不中。
    ///
    /// 所以这里直接用这个公开属性：把场上每个 `BaseMenu` 的 `Interactable` 置 false，
    /// 关闭火堆时原样恢复。不判断按钮、不拦 action、不碰业务逻辑 ——
    /// 只借用原生菜单锁，语义最干净。
    ///
    /// 唯一白名单：`MultipleChoiceMenu`（三选一菜单）。它要叠在火堆页面上让玩家点。
    /// </summary>
    internal static class NativeUiLock
    {
        private static readonly List<BaseMenu> _lockedMenus = new List<BaseMenu>();

        internal static bool Locked { get; private set; }

        /// <summary>锁住场上所有原生菜单。</summary>
        internal static void Lock()
        {
            Unlock();   // 先恢复上一轮，防止重复进入时残留

            int n = 0;
            try
            {
                foreach (var menu in UnityEngine.Object.FindObjectsOfType<BaseMenu>())
                {
                    try
                    {
                        if (menu == null) continue;

                        // 三选一：我们自己的流程要用，跳过
                        if (menu is MultipleChoiceMenu) continue;

                        if (!menu.Interactable) continue;    // 本来就锁着，不用管

                        menu.Interactable = false;
                        _lockedMenus.Add(menu);
                        n++;
                    }
                    catch { }
                }
            }
            catch (Exception e) { Plugin.Log?.LogWarning("[锁] 枚举菜单失败: " + e.Message); }

            Locked = true;
            if (n > 0) Plugin.Log?.LogInfo($"[锁] 已锁住原生菜单 {n} 个（火堆期间）");
        }

        /// <summary>恢复所有被锁住的菜单。</summary>
        internal static void Unlock()
        {
            int n = 0;
            foreach (var menu in _lockedMenus)
            {
                try
                {
                    if (menu == null) continue;
                    menu.Interactable = true;
                    n++;
                }
                catch { }
            }
            _lockedMenus.Clear();
            Locked = false;
            if (n > 0) Plugin.Log?.LogInfo($"[锁] 已恢复原生菜单 {n} 个");
        }
    }
}