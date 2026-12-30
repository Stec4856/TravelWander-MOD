// EntryEngine.cs —— 神秘模式入口与队伍页
// ┌────────────────────────────────────────────────────────────────┐
// 入口与队伍页：BaseMenu.GetCol → EnsureUi → 独立 uGUI Button.onClick → Dispatch。
// 其余模块：Splash、TeamConfig、TeamLoader、难度规则。
// 红线：按钮一律挂在菜单根节点下的独立容器，绝不能挂到 Options 下
//       （会被原生"格子→按钮"映射抢走点击）。

using BepInEx.Configuration;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace Wander
{
    // ======================================================================
    public sealed class WanderHover : MonoBehaviour
    {
        public WanderHover(IntPtr ptr) : base(ptr) { }
        private Image target;
        private Button owner;
        private TextMeshProUGUI caption;
        private Color original;
        private bool lit, textOnly;
        private Sprite normalSprite,hotSprite;
        private Material localMaterial;
        internal static void BindButton(Button button,Image image,bool labels,UIButton native=null){
            var hover=button.gameObject.AddComponent<WanderHover>();
            hover.owner=button;hover.target=image;hover.textOnly=labels;
            if(!labels && image!=null){
                hover.normalSprite=image.sprite;
                if(native!=null && !native.useLight && native.highLightSprite!=null)
                    hover.hotSprite=native.highLightSprite;
                else if(native!=null && native.image!=null && native.image.material!=null){
                    hover.localMaterial=new Material(native.image.material);
                    image.material=hover.localMaterial;
                }
                Plugin.Log.LogInfo($"[按钮] {button.transform.parent.parent.name} 目标={image.name} 模式={(hover.hotSprite!=null?"替换贴图":"原生亮度")}");
            }
            var trigger=button.gameObject.AddComponent<EventTrigger>();
            void Bind(EventTriggerType type,bool on){
                var e=new EventTrigger.Entry { eventID=type, callback=new EventTrigger.TriggerEvent() };
                e.callback.AddListener(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction<BaseEventData>>(
                    new Action<BaseEventData>(_=>hover.SetLight(on))));
                trigger.triggers.Add(e);
            }
            Bind(EventTriggerType.PointerEnter,true);
            Bind(EventTriggerType.PointerExit,false);
        }
        static readonly Color HoverText=new Color32(255,234,120,255);
        // 实际最上层 UI 命中；同一帧所有按钮共享一次查询，遮挡层下不亮。
        static int hitFrame=-1;
        static GameObject hit;
        internal static GameObject TopAt(Vector2 point){
            var es=EventSystem.current;
            if(es==null)return null;
            var data=new PointerEventData(es){position=point};
            var results=new Il2CppSystem.Collections.Generic.List<RaycastResult>();
            es.RaycastAll(data,results);
            for(int i=0;i<results.Count;i++){
                var item=results[i];
                if(item.gameObject!=null && item.module!=null && item.module.TryCast<GraphicRaycaster>()!=null)return item.gameObject;
            }
            return null;
        }
        static GameObject PointerHit(){
            if(hitFrame!=Time.frameCount){
                hitFrame=Time.frameCount;
                hit=TopAt(UnityEngine.Input.mousePosition);
            }
            return hit;
        }
        private void LateUpdate(){
            if(owner==null)return;
            var top=PointerHit();
            bool inside=(top!=null ? (top==owner.gameObject || top.transform.IsChildOf(owner.transform)) : owner.isPointerInside)
                && owner.IsInteractable() && owner.isActiveAndEnabled;
            if(!textOnly && (Plugin.ModalUiOpen || Plugin.Entering))inside=false;
            if(inside!=lit)SetLight(inside);
            else if(lit && textOnly && caption!=null && caption.color!=HoverText){
                original=caption.color;caption.color=HoverText;
            }
        }
        internal void SetLight(bool on)
        {
            if(on==lit || (on && (owner==null || !owner.IsInteractable() || !gameObject.activeInHierarchy)))return;
            if(textOnly){
                if(on){
                    caption=gameObject.GetComponentInChildren<TextMeshProUGUI>(true);
                    if(caption!=null){original=caption.color;caption.color=HoverText;}
                    else {
                        target=owner.image;
                        if(target==null)return;
                        original=target.color;target.color=Color.Lerp(original,HoverText,0.35f);
                    }
                } else if(caption!=null)caption.color=original;
                else if(target!=null)target.color=original;
            } else {
                if(on && (Plugin.ModalUiOpen || Plugin.Entering))return;
                if(target!=null){
                    if(hotSprite!=null)target.sprite=on?hotSprite:normalSprite;
                    else Core.GameMaterial.SetBrightness(target,on?2f:1f);
                    target.SetMaterialDirty();
                }
            }
            lit=on;
        }
        private void OnDisable() => SetLight(false);
        private void OnDestroy(){if(localMaterial!=null)UnityEngine.Object.Destroy(localMaterial);}
    }

    // 1. MenuEntry —— 神秘菜单的「普通流浪」入口 + 队伍页
    // ======================================================================

    /// <summary>
    /// 神秘菜单的「普通流浪」入口 + 队伍页。
    ///
    /// 关键点（之前踩过的坑）：
    ///   游戏按 Options 的子物体做"格子 → 按钮"映射。按钮只要挂在 Options 下，
    ///   点击就会被映射到某个原有按钮上（点普通流浪却进了仓库就是这个原因）。
    ///   因此这里所有按钮都挂在 **菜单根节点下的独立容器** 里，脱离那套映射，
    ///   仅构建视觉节点。输入只由独立的 uGUI Button 接收。
    ///
    /// 布局（原菜单第 1 行 y=262、第 2 行 y=2，行距 260、列距 300）：
    ///   新页面第 1 行 y=262  ：四支小队
    ///   新页面第 3 行 y=-258 ：返回（第 1 格）
    ///   入口「普通流浪」在队伍页第 3 行第 1 格的位置，点开后隐藏
    /// </summary>
    internal static class MenuEntry
    {
        private const float ColStep = 300f;
        private const float RowStep = 260f;
        private const float Row1Y = 262f;
        private const int TeamsPerRow = 6;   // 队伍页每行 6 队，超出自动换到下一行

        private static TreasureMainMenu _menu;
        private static GameObject _root;
        private static Transform _options;
        private static GameObject _expedition;

        private static void SetEntriesActive(bool on)
        {
            try
            {
                if (_expedition != null) _expedition.SetActive(on);
            }
            catch { }
        }
        private static readonly List<GameObject> _teamButtons = new List<GameObject>();
        private static readonly List<GameObject> _optionButtons = new List<GameObject>();
        private static GameObject _back;

        private static GameObject _load;
        private static GameObject _continue;     // 远征选队页「继续」，占旧读取存档位置
        private static bool _expeditionTeams;   // 当前队伍页来自远征（点队伍走 Open(team)，不 End）

        internal static Transform FindChild(Transform root, string name)
        {
            if (root == null) return null;
            if (root.name == name) return root;
            foreach (var tr in root.GetComponentsInChildren<Transform>(true))
                if (tr != null && tr.name == name) return tr;
            return null;
        }

        // 菜单初始化时 Mouse.Update 不保证运行。子树可在父菜单尚未激活时创建。
        static bool building;
        internal static bool Building => building;
        internal static void EnsureUi(TreasureMainMenu menu,bool preparingTeams=false)
        {
            if (building || (ExpeditionMap.OwnsInput && !preparingTeams)) return;
            building = true;
            try
            {
                if (_menu == menu && _root != null)
                {
                    if (!_root.activeSelf && !Plugin.Entering) RestoreUi();
                    return;
                }
                Plugin.Log.LogInfo("[入口] GetCol 直接构建神秘菜单第三排");
                var options = FindChild(menu.transform, "Options");
                if (options == null) { Plugin.Log.LogWarning("[Wander] 没找到 Options"); return; }
                _menu = menu;
                _options = options;

                // 菜单重建时旧的按钮对象都已销毁，必须清空引用
                _teamButtons.Clear();
                _optionButtons.Clear();

                // 模板：仓库按钮（仅读视觉数据，不继承原生行为）
                Transform template = null;
                for (int i = 0; i < options.childCount; i++)
                {
                    var c = options.GetChild(i);
                    if (c != null && c.name == "WareHouse") { template = c; break; }
                }
                if (template == null) { Plugin.Log.LogWarning("[Wander] 没找到模板按钮"); return; }
                // 独立容器：挂在菜单根节点，不在 Options 下
                _root = new GameObject("WanderRoot.Building");
                _root.SetActive(false);
                // 离线构建，等所有控件就绪再一次挂入菜单，避免逐层触发原生布局回调。
                var rr = _root.AddComponent<RectTransform>();
                rr.anchorMin = new Vector2(0.5f, 0.5f);
                rr.anchorMax = new Vector2(0.5f, 0.5f);
                rr.pivot = new Vector2(0.5f, 0.5f);
                rr.sizeDelta = Vector2.zero;
                rr.anchoredPosition = Vector2.zero;

                _expedition = MakeButton(template, _root.transform, "WanderExpedition", "旅行：流浪", new Vector2(-770f, Row1Y - RowStep * 2f), WanderUiButton.Expedition);
                // 每行 6 队，超过 6 队自动换到下一行（12 队正好两行）。
                var teamList = TeamConfig.All;
                for (int i = 0; i < teamList.Count; i++)
                {
                    int col = i % TeamsPerRow;
                    int row = i / TeamsPerRow;
                    var go = MakeButton(template, _root.transform, "WanderTeam_" + i, teamList[i].Name,
                        new Vector2(-770f + ColStep * col, Row1Y - RowStep * row),
                        WanderUiButton.ActionTeamBase + i);
                    go.SetActive(false);
                    _teamButtons.Add(go);
                }

                // 队伍页第 3 行第 1 格：返回（默认隐藏）
                _back = MakeButton(template, _root.transform, "WanderBack", "返回",
                    new Vector2(-770f, Row1Y - RowStep * 2f), WanderUiButton.ActionBack);

                // 读取存档：小队选取页 第 3 行第 5 格
                _load = MakeButton(template, _root.transform, "WanderLoadSave", "读取存档",
                    new Vector2(-770f + ColStep * 5f, Row1Y - RowStep * 2f), WanderUiButton.ActionLoadSave);
                _teamButtons.Add(_load);          // 和队伍按钮同生命周期
                _load.SetActive(false);

                // 远征选队页：继续上次远征（替代旧读取存档位置，旧读取存档入口不动）
                _continue = MakeButton(template, _root.transform, "WanderExpeditionContinue", "继续",
                    new Vector2(-770f + ColStep * 5f, Row1Y - RowStep * 2f), WanderUiButton.ActionExpeditionContinue);
                _teamButtons.Add(_continue);
                _continue.SetActive(false);

                _back.SetActive(false);

                // 三选一方案按钮（默认隐藏）
                for (int i = 0; i < 3; i++)
                {
                    var go = MakeButton(template, _root.transform, "WanderOption_" + i, "方案" + (i + 1),
                        new Vector2(-770f + ColStep * i, Row1Y),
                        WanderUiButton.ActionOptionBase + i);
                    go.SetActive(false);
                    _optionButtons.Add(go);
                }

                _root.transform.SetParent(menu.transform, false);
                _root.transform.SetAsLastSibling();
                _root.SetActive(true);
                _root.name = "WanderRoot";
                Plugin.Log.LogInfo("[Wander] 独立 uGUI 按钮已创建（无原生仓库行为）");
            }
            catch (Exception e)
            {
                if (_root != null && _root.name == "WanderRoot.Building")
                {
                    UnityEngine.Object.Destroy(_root);
                    _root = null;
                }
                Plugin.Log.LogWarning("[Wander] 创建界面失败: " + e.GetType().Name + ": " + e.Message);
            }
            finally { building = false; }
        }

        // 只允许创建布局、图像和文字，绝不复制原生行为、碰撞体或序列化事件。
        // 保留各层相对布局：模板根只有 100×100，真正的点击范围在 Window 子节点。
        private static RectTransform VisualRect(Transform src, Transform parent, string name)
        {
            var from = src.GetComponent<RectTransform>();
            var rt = new GameObject(name).AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = from.anchorMin;
            rt.anchorMax = from.anchorMax;
            rt.pivot = from.pivot;
            rt.sizeDelta = from.sizeDelta;
            rt.anchoredPosition3D = from.anchoredPosition3D;
            rt.localScale = from.localScale;
            rt.localRotation = from.localRotation;
            return rt;
        }

        private static void DrawVisuals(Transform source, RectTransform dest, string label)
        {
            var image = source.GetComponent<Image>();
            if (image != null)
            {
                var visual = dest.gameObject.AddComponent<Image>();
                visual.sprite = image.sprite;
                visual.type = image.type;
                visual.preserveAspect = image.preserveAspect;
                visual.color = image.color;
                visual.raycastTarget = false;
            }
            var original = source.GetComponent<TextMeshProUGUI>();
            if (original != null)
            {
                var text = dest.gameObject.AddComponent<TextMeshProUGUI>();
                text.font = original.font;
                text.fontSharedMaterial = original.fontSharedMaterial;
                text.fontSize = original.fontSize;
                text.fontStyle = original.fontStyle;
                text.alignment = original.alignment;
                text.color = original.color;
                text.raycastTarget = false;
                text.text = label;
            }
        }

        // 冻结视觉层快照，按父节点在前的顺序单次构建，不递归枚举活跃层级。
        private static Image BuildLayers(Transform template, RectTransform root, string label)
        {
            var layers = new Dictionary<int, RectTransform>();
            layers.Add(template.GetInstanceID(), root);
            DrawVisuals(template, root, label);
            var native=template.GetComponentInChildren<UIButton>(true);
            var target=native!=null && native.image!=null?native.image.transform:template;
            foreach (var child in template.GetComponentsInChildren<Transform>(true))
            {
                if (child == template) continue;
                var layer = VisualRect(child, layers[child.parent.GetInstanceID()], child.name);
                layers.Add(child.GetInstanceID(), layer);
                DrawVisuals(child, layer, label);
            }
            if(layers.TryGetValue(target.GetInstanceID(),out var node) && node.GetComponent<Image>()!=null)return node.GetComponent<Image>();
            return root.GetComponent<Image>();
        }

        private static GameObject MakeButton(Transform template, Transform parent, string name,
                                             string label, Vector2 pos, int action)
        {
            Plugin.Log.LogInfo($"[入口] 构建 {name}");
            bool expedition = action == WanderUiButton.Expedition;
            var root = VisualRect(template, parent, name);
            root.anchoredPosition = pos;
            var highlight=BuildLayers(template, root, label);
            var window = FindChild(root, "Window").GetComponent<RectTransform>();
            if (expedition)
            {
                // 仅替换底图；Window 边框和 Name 层保持与其他入口一致。
                var icon = root.GetComponent<Image>();
                icon.sprite = ExpeditionMap.EntrySprite;
                icon.type = Image.Type.Simple;
                icon.color = Color.white;
            }
            // 单独的着色层负责点击和悬停，不会把贴图本来的颜色永久改掉。
            var overlay = new GameObject("Input").AddComponent<RectTransform>();
            overlay.SetParent(window, false);
            overlay.anchorMin = Vector2.zero;
            overlay.anchorMax = Vector2.one;
            overlay.offsetMin = overlay.offsetMax = Vector2.zero;
            var hit = overlay.gameObject.AddComponent<Image>();
            hit.raycastTarget = true;
            var button = overlay.gameObject.AddComponent<Button>();
            button.targetGraphic = hit;
            hit.color=Color.clear;
            button.transition=Selectable.Transition.None;
            WanderHover.BindButton(button,highlight,false,template.GetComponentInChildren<UIButton>(true));
            button.onClick.AddListener(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(
                new Action(() => {
                    if (ExpeditionMap.Returning || Plugin.ModalUiOpen || Plugin.Entering || root == null || !root.gameObject.activeInHierarchy) return;
                    Dispatch(action);
                })));
            return root.gameObject;
        }

        /// <summary>按钮动作分发。</summary>
        internal static void Dispatch(int action)
        {
            try
            {
                Plugin.Log.LogInfo("[Wander] 按钮点击 action=" + action);

                if (action == WanderUiButton.Expedition) { ExpeditionMap.OpenHome(); return; }
                if (action == WanderUiButton.ActionBack && (_expeditionTeams || (_continue != null && _continue.activeInHierarchy)))
                {
                    ClosePage();
                    ExpeditionMap.OpenHome();
                    return;
                }

                // 远征选队页：返回/继续/点队伍都先于旧 End 处理，选队前不能 End。
                if (_expeditionTeams)
                {
                    if (action == WanderUiButton.ActionExpeditionContinue)
                    {
                        if (!ExpeditionMap.HasExpedition)
                        {
                            Plugin.Log.LogWarning("[远征] 没有可继续的远征");
                            Splash.Show("没有可继续的远征");
                            return;
                        }
                        ClosePage();
                        ExpeditionMap.Open(-1);
                        return;
                    }
                    if (action >= WanderUiButton.ActionTeamBase && action < WanderUiButton.ActionOptionBase)
                    {
                        int team = action - WanderUiButton.ActionTeamBase;
                        if (team < 0 || team >= TeamConfig.All.Count) return;
                        ClosePage();
                        ExpeditionMap.Open(team);
                        return;
                    }
                }

                if (ExpeditionMap.HasExpedition) ExpeditionMap.End(); // 旧入口必须恢复旧卡包路径，包括从图鉴退出的情况
                if (action >= WanderUiButton.ActionOptionBase)
                {
                    HideOptions();
                    HideForNative();
                    Plugin.ChooseOption(action - WanderUiButton.ActionOptionBase);
                    return;
                }
                if (action >= WanderUiButton.ActionTeamBase) { PickAndEnter(action - WanderUiButton.ActionTeamBase); return; }
                else if (action == WanderUiButton.ActionOpenPage
                      || action == WanderUiButton.ActionOpenPageMid
                      || action == WanderUiButton.ActionOpenPageHard)
                {
                    // 三个入口指向同一个页面，唯一区别是难度
                    DifficultyKit.Current = action == WanderUiButton.ActionOpenPageHard ? Difficulty.Hard
                                          : action == WanderUiButton.ActionOpenPageMid ? Difficulty.Mid
                                          : Difficulty.Easy;
                    Plugin.Log.LogInfo($"[Wander] 选择难度：{DifficultyKit.Label(DifficultyKit.Current)}");
                    OpenPage();
                }
                else if (action == WanderUiButton.ActionBack) ClosePage();
                else if (action == WanderUiButton.ActionNodeMapDemo)
                {
                    // 节点地图可行性样机：键盘 F8 不牢靠时的保底入口（验证完和 NodeMapDemo 一起删）
                    Plugin.Log.LogInfo("[地图样机] 按钮触发");
                    NodeMapDemo.Toggle();
                }
                else if (action == WanderUiButton.ActionLoadSave)
                {
                    if (Plugin.Entering) return; // 不能等读档覆盖内存状态后再拦截重复点击。
                    if (!WanderSave.TryLoad()) { Plugin.Log.LogWarning("[存档] 没有可读取的存档"); return; }
                    Plugin.EnterCurrentLevel();
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Wander] 分发失败: " + e.Message); }
        }

        /// <summary>弹原生菜单前：把我们自己的界面全部隐藏，防止点到背后。</summary>
        internal static void HideForNative()
        {
            try
            {
                _expeditionTeams = false;
                if (_options != null) _options.gameObject.SetActive(false);
                SetEntriesActive(false);
                if (_back != null) _back.SetActive(false);
                foreach (var go in _teamButtons) if (go != null) go.SetActive(false);
                foreach (var go in _optionButtons) if (go != null) go.SetActive(false);
                if (_root != null) _root.SetActive(false);
                Probe.Log("[选项] 已隐藏模式界面");
            }
            catch { }
        }

        /// <summary>
        /// 把我们自己的界面恢复到「入口页」状态。
        ///
        /// 什么时候需要：
        ///   1. 取消三选一（原生 Cancel）
        ///   2. 打完一关 / 退出关卡后重新打开神秘菜单（HideForNative 之前把 _root 藏了）
        /// 只显示入口按钮，其余（队伍/返回/方案）全部收起。
        /// </summary>
        internal static void RestoreUi()
        {
            try
            {
                _expeditionTeams = false;
                if (_root != null) _root.SetActive(true);
                if (_options != null) _options.gameObject.SetActive(true);
                SetEntriesActive(true);
                if (_back != null) _back.SetActive(false);
                foreach (var go in _teamButtons) if (go != null) go.SetActive(false);
                foreach (var go in _optionButtons) if (go != null) go.SetActive(false);
                Plugin.Log.LogInfo("[界面] 已恢复到入口页");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[界面] 恢复失败: " + e.Message); }
        }

        /// <summary>取消选择时恢复界面（保持旧名字，NativeChoice 里还在调）。</summary>
        internal static void RestoreAfterCancel() => RestoreUi();

        internal static void HideOptions()
        {
            foreach (var go in _optionButtons) if (go != null) go.SetActive(false);
        }

        /// <summary>
        /// 显示/隐藏神秘菜单自带的「重置」「自动收集」（按物体名，稳定）。
        /// 只在"小队界面"里隐藏；主菜单/其它界面保持原样。
        /// </summary>
        internal static void SetMenuButtons(bool visible)
        {
            try
            {
                if (_menu == null) return;
                var reset = FindChild(_menu.transform, "Reset");
                if (reset != null) reset.gameObject.SetActive(visible);
                var autoCollect = FindChild(_menu.transform, "AutoCollect");
                if (autoCollect != null) autoCollect.gameObject.SetActive(visible);
            }
            catch { }
        }

        internal static void OpenPage()
        {
            // 保险：进过一关再回来时 _root 可能还藏着，先恢复成入口页状态
            if (_root != null && !_root.activeSelf) RestoreUi();
            _expeditionTeams = false;
            Splash.ShowRandom();   // 进入选队页面时弹一条标语
            SetMenuButtons(false);   // 小队页：藏掉原生「重置」「自动收集」
            if (_options != null) _options.gameObject.SetActive(false);
            SetEntriesActive(false);
            foreach (var go in _teamButtons) if (go != null) go.SetActive(true);
            if (_continue != null) _continue.SetActive(false);   // 旧模式只显示「读取存档」
            if (_back != null) _back.SetActive(true);
            Plugin.Log.LogInfo("[Wander] 打开队伍页");
        }

        /// <summary>远征主页进入选队：复用旧选队 UI，点队伍走 Open(team)，返回回远征主页。</summary>
        internal static bool PrepareTeams(){
            // 保持花园遮挡和输入锁，直到原菜单及其按钮可用。
            var menu=_menu;
            if(menu==null || !menu.gameObject.activeInHierarchy)
                menu=UnityEngine.Object.FindObjectOfType<TreasureMainMenu>();
            if(menu==null)menu=GameAPP.UIManager.Push(UIType.TreasureMainMenu,GameAPP.canvasUp,false).TryCast<TreasureMainMenu>();
            if(menu==null)return false;
            EnsureUi(menu,preparingTeams:true);
            bool ready=_menu==menu && menu.gameObject.activeInHierarchy && _root!=null && _root.transform.parent==menu.transform && _back!=null && _continue!=null;
            if(!ready)ExpeditionMap.KeepAboveMenu(menu);
            return ready;
        }
        internal static bool OpenExpeditionTeams()
        {
            try
            {
                if (_root == null && _menu != null) EnsureUi(_menu);
                if (_root == null)
                {
                    Plugin.Log.LogWarning("[远征] 队伍页未构建，无法打开");
                    return false;
                }
                // 保险：进过一关再回来时 _root 可能还藏着，先恢复成入口页状态
                if (!_root.activeSelf) RestoreUi();
                _expeditionTeams = true;
                Splash.ShowRandom();
                SetMenuButtons(false);
                if (_options != null) _options.gameObject.SetActive(false);
                SetEntriesActive(false);
                foreach (var go in _teamButtons) if (go != null) go.SetActive(true);
                if (_load != null) _load.SetActive(false);          // 远征页用「继续」替代「读取存档」
                if (_continue != null) _continue.SetActive(true);
                if (_back != null) _back.SetActive(true);
                Plugin.Log.LogInfo("[远征] 打开原小队选择页");
                return _continue!=null && _continue.activeInHierarchy;
            }
            catch (Exception e) { Plugin.Log.LogWarning("[远征] 打开队伍页失败: " + e.Message); return false; }
        }

        internal static void ClosePage()
        {
            _expeditionTeams = false;
            foreach (var go in _teamButtons) if (go != null) go.SetActive(false);
            if (_back != null) _back.SetActive(false);
            SetEntriesActive(true);
            if (_options != null) _options.gameObject.SetActive(true);
            SetMenuButtons(true);    // 回入口页：恢复那两个原生按钮
            Plugin.Log.LogInfo("[Wander] 关闭队伍页");
        }

        internal static void PickAndEnter(int team)
        {
            try
            {
                if (team < 0 || team >= TeamConfig.All.Count) return;
                Plugin.TeamIndex = team;
                Plugin.InWanderRun = true;
                Plugin.Log.LogInfo($"[Wander] 选队「{TeamConfig.All[team].Name}」→ 生成三选一");
                Plugin.StartNewRun();

                // 生成 3 套不同方案（方案数据统一存 Plugin.Options，NativeChoice 直接读它）
                for (int i = 0; i < Plugin.Options.Length; i++)
                {
                    Plugin.Options[i] = NodeGenerator.Make(Plugin.Chapter, Plugin.TestNodeIndex.Value);
                    var po = Plugin.Options[i];
                    if (po == null) continue;
                    var names = new StringBuilder();
                    foreach (var g in po.Groups) { if (names.Length > 0) names.Append(" + "); names.Append(g.Name); }
                    Probe.Log($"[探针/选项] {i + 1}: 场景={po.Scene} 波数={po.MaxWave} " +
                        $"普通组=[{names}] Boss={(po.BossGroup != null ? po.BossGroup.Name : "无")}");
                }

                // 直接在当前菜单里弹原生三选一（不进缓冲关）
                HideForNative();          // 把背后的按钮藏掉，页面保持干净
                NativeChoice.Show(_menu);

                // 允许取消反悔：显示原生取消按钮（点击后走 ChoiceMenu_Cancel_Patch → OnCancel → RestoreAfterCancel）
                try
                {
                    if (NativeChoice.Menu != null) NativeChoice.Menu.SetCancelable(true, true);
                    else Plugin.Log.LogWarning("[选项] Menu 为 null，未能开放取消");
                }
                catch (Exception ce) { Plugin.Log.LogWarning("[选项] 开放取消失败: " + ce.Message); }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Wander] 进关失败: " + e.Message); }
        }
    }

    // ======================================================================
    // 2. WanderUiButton —— 按钮动作编号
    // ======================================================================

    /// <summary>按钮动作编号。</summary>
    internal static class WanderUiButton
    {
        internal const int Expedition = -8;
        internal const int ActionExpeditionContinue = -9;
        internal const int ActionBack = -1;
        internal const int ActionLoadSave = -4;
        internal const int ActionOpenPage = -2;
        internal const int ActionOpenPageMid = -6;
        internal const int ActionOpenPageHard = -7;
        internal const int ActionNodeMapDemo = -5;   // 节点地图样机（临时，验证完删）
        internal const int ActionTeamBase = 100;
        internal const int ActionOptionBase = 200;   // 200+N = 选第 N 个节点方案
    }

    // ======================================================================
    // 3. Splash —— 进场闪烁标语
    // ======================================================================

    /// <summary>
    /// 进场闪烁标语（类似 MC 的 splash）：屏幕下方一行小字，几秒后淡出。
    /// 文案来自 BepInEx\config\WanderSplash.txt，一行一条；文件不存在时用内置默认。
    /// </summary>
    internal static class Splash
    {
        internal const string FileName = "WanderSplash.txt";
        private static readonly List<string> _lines = new List<string>();
        private static readonly System.Random _rng = new System.Random();

        private static readonly string[] Defaults =
        {
            "记得选取对策植物，总有运气背到倒霉三次的时候",
            "你需要去火堆处融合植物！",
            "虽然局内融合被禁用了，但是应该还有其他升级方法...试试肥料？",
            "紫卡不再需要种植在其他植物上！我们免费了！",
            "地刺可以种植在裸地上了",
            "困难的关卡环境不止你不喜欢，僵尸也不喜欢！",
            "试试不同队伍，不要摇同一种轮椅",
            "永远注意不要用完产能植物的耐久！",
            "小推车也是一种资源 好好利用它们",
            "超级机枪和狙击豌豆被平衡到了超级植物等级",
            "你必须在第三章之后才能手动合成究极植物",
            "焰光植物获得了补偿，现在他们更便宜了",
            "裂荚和机枪射手的也获得了价格补偿 但是冷却增加",
            "多个植物融合的植物冷却会增加",
            "所有蘑菇参与融合的植物有白天加价",
            "雪地植物可以让他们的上级植物克服水土不服",
            "雪地植物现在已经适应了其他地方的环境",
            "萤火阳光菇的强度太高了 现在削弱了冷却时间",
            "作为战吼丢失的补偿 部分二级植物降低冷却和消耗",
            "领袖的特殊能力被大幅度削弱了",
            "有些怪组强在前期施压 有些则是后期强怪 还有些会额外加强旗帜波次",
        };

        internal static string FilePath => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, FileName);

        internal static void Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    File.WriteAllText(FilePath,
                        string.Join("\r\n", Defaults), new UTF8Encoding(false));
                    Plugin.Log.LogInfo("[标语] 已生成默认文件: " + FilePath);
                }
                _lines.Clear();
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    string s = line.Trim();
                    if (s.Length > 0) _lines.Add(s);
                }
                Plugin.Log.LogInfo($"[标语] 载入 {_lines.Count} 条");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[标语] 载入失败: " + e.Message); }
        }

        internal static void Register()
        {
            try { ClassInjector.RegisterTypeInIl2Cpp<WanderHover>(); } catch(Exception e){Plugin.Log.LogError(e);}
            try { ClassInjector.RegisterTypeInIl2Cpp<SplashBehaviour>(); } catch { }
        }

        internal static void ShowRandom()
        {
            if (_lines.Count == 0) return;
            Show(_lines[_rng.Next(_lines.Count)],true);
        }

        static GameObject lastSlogan;
        internal static void Show(string text) => Show(text,false);
        static void Show(string text,bool slogan)
        {
            try
            {
                if (string.IsNullOrEmpty(text)) return;

                Transform parent = null;
                try { parent = (slogan || ExpeditionMap.OwnsInput) && GameAPP.canvasUp!=null && GameAPP.canvasUp.gameObject.activeInHierarchy ? GameAPP.canvasUp : GameAPP.canvas; } catch { }
                if (parent == null) return;

                TMP_FontAsset font = null;
                Material mat = null;
                try
                {
                    var sample = UnityEngine.Object.FindObjectOfType<TextMeshProUGUI>();
                    if (sample != null) { font = sample.font; mat = sample.fontSharedMaterial; }
                }
                catch { }

                if(lastSlogan!=null){lastSlogan.SetActive(false);UnityEngine.Object.Destroy(lastSlogan);lastSlogan=null;}
                var go = new GameObject("WanderSplash");
                if(slogan)lastSlogan=go;
                go.transform.SetParent(parent, false);
                var rt = go.AddComponent<RectTransform>();
                rt.anchorMin = new Vector2(0.5f, 0f);
                rt.anchorMax = new Vector2(0.5f, 0f);
                rt.pivot = new Vector2(0.5f, 0f);
                rt.sizeDelta = new Vector2(1400f, 80f);
                rt.anchoredPosition = new Vector2(0f, 120f);   // 距底边 120px，分辨率无关

                // 黑框底：半透明黑色背景板
                var bg = go.AddComponent<UnityEngine.UI.Image>();
                bg.color = new Color(0f, 0f, 0f, 0.75f);
                bg.raycastTarget = false;

                var textGo = new GameObject("text");
                textGo.transform.SetParent(go.transform, false);
                var trt = textGo.AddComponent<RectTransform>();
                trt.anchorMin = Vector2.zero;
                trt.anchorMax = Vector2.one;
                trt.offsetMin = new Vector2(12f, 8f);
                trt.offsetMax = new Vector2(-12f, -8f);

                var tmp = textGo.AddComponent<TextMeshProUGUI>();
                if (font != null) tmp.font = font;
                if (mat != null) tmp.fontSharedMaterial = mat;
                tmp.text = text;
                tmp.fontSize = 38f;
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.color = Color.white;
                tmp.raycastTarget = false;
                var b = go.AddComponent<SplashBehaviour>();
                if (b != null) b.Bind(tmp, bg, 5f);

                Plugin.Log.LogInfo("[标语] " + text);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[标语] 显示失败: " + e.Message); }
        }
    }

    public class SplashBehaviour : MonoBehaviour
    {
        public SplashBehaviour(IntPtr ptr) : base(ptr) { }

        private TextMeshProUGUI _text;
        private UnityEngine.UI.Image _bg;
        private float _life = 5f;
        private float _age;
        private const float FadeIn = 0.35f;    // 淡入时长
        private const float FadeOut = 0.9f;    // 淡出时长

        public void Bind(TextMeshProUGUI text, UnityEngine.UI.Image bg, float life)
        {
            _text = text;
            _bg = bg;
            _life = life;
        }

        private void Update()
        {
            try
            {
                _age += Time.unscaledDeltaTime;

                // 淡入 → 保持 → 淡出（和禁用融合提示同一个节奏，所以会"闪一下"）
                float a;
                if (_age < FadeIn) a = _age / FadeIn;
                else if (_age < _life - FadeOut) a = 1f;
                else a = Mathf.Clamp01((_life - _age) / FadeOut);

                if (_text != null)
                {
                    var c = _text.color;
                    c.a = a;
                    _text.color = c;
                }
                if (_bg != null)
                {
                    var b = _bg.color;
                    b.a = 0.75f * a;      // 背景板跟着一起淡，不然会剩一块黑条
                    _bg.color = b;
                }

                if (_age >= _life) UnityEngine.Object.Destroy(gameObject);
            }
            catch { }
        }
    }

    // ======================================================================
    // 4. TeamConfig / TeamLoader —— 队伍配置
    // ======================================================================

    /// <summary>
    /// 队伍配置（WanderTeam.txt）。格式：每个队伍一个 { ... } 块，
    /// 内含 id / name / unlock 与 seeds 数组（plant/suncost/cooldown/durability/info）。
    /// 只认 `seeds`：旧写法 `zombies` 不再兼容。
    /// </summary>
    internal static class TeamConfig
    {
        internal sealed class Card
        {
            internal int Plant;
            internal int SunCost = -1;
            internal float Cooldown = -1f;
            internal int Durability = -1;
            internal string Info = "";
        }

        internal sealed class Team
        {
            internal string Id = "";
            internal string Name = "";
            internal bool Unlock = true;
            internal readonly List<Card> Cards = new List<Card>();
        }

        internal static readonly List<Team> All = new List<Team>();

        internal static void Parse(string text)
        {
            All.Clear();
            if (string.IsNullOrEmpty(text)) return;

            foreach (Match b in Regex.Matches(text, "\\{(?s).*?\\n\\s*\\}"))
            {
                string s = b.Value;
                if (!s.Contains("\"seeds\"")) continue;

                var t = new Team();
                var mi = Regex.Match(s, "\"id\"\\s*:\\s*\"([^\"]*)\"");
                var mn = Regex.Match(s, "\"name\"\\s*:\\s*\"([^\"]*)\"");
                var mu = Regex.Match(s, "\"unlock\"\\s*:\\s*(true|false)");
                if (mi.Success) t.Id = mi.Groups[1].Value;
                if (mn.Success) t.Name = mn.Groups[1].Value;
                if (mu.Success) t.Unlock = mu.Groups[1].Value == "true";

                // 每个队伍固定塞两张备用卡：睡莲 + 花盆，防"地形需要但卡包里没有"
                t.Cards.Add(new Card { Plant = 12, SunCost = -1, Cooldown = -1f, Durability = 20, Info = "初始备用卡，以防你真的遇不到" });  // 睡莲
                t.Cards.Add(new Card { Plant = 27, SunCost = -1, Cooldown = -1f, Durability = 20, Info = "初始备用卡，以防你真的遇不到" });  // 花盆

                foreach (Match o in Regex.Matches(s, "\\{[^{}]*\"plant\"\\s*:\\s*(\\d+)([^{}]*)\\}"))
                {
                    var c = new Card();
                    if (!int.TryParse(o.Groups[1].Value, out c.Plant)) continue;
                    string rest = o.Value; // 耐久等配置也可写在 plant 前面

                    var mc = Regex.Match(rest, "\"suncost\"\\s*:\\s*(-?\\d+)");
                    var md = Regex.Match(rest, "\"cooldown\"\\s*:\\s*(-?[0-9.]+)");
                    var mu2 = Regex.Match(rest, "\"durability\"\\s*:\\s*(-?\\d+)");
                    var mf = Regex.Match(rest, "\"info\"\\s*:\\s*\"([^\"]*)\"");

                    if (mc.Success) int.TryParse(mc.Groups[1].Value, out c.SunCost);
                    if (md.Success) float.TryParse(md.Groups[1].Value, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out c.Cooldown);
                    if (mu2.Success) int.TryParse(mu2.Groups[1].Value, out c.Durability);
                    if (mf.Success) c.Info = mf.Groups[1].Value;

                    t.Cards.Add(c);
                }

                if (t.Cards.Count > 0) All.Add(t);
            }
        }

        internal static int Count => All.Count;
    }

    /// <summary>队伍配置加载（config\WanderTeam.txt，缺失时写默认）。</summary>
    internal static class TeamLoader
    {
        internal const string FileName = "WanderTeam.txt";
        internal const string ResourceName = "WanderTeam.txt";

        internal static string Path => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, FileName);

        internal static void Load()
        {
            try
            {
                if (!File.Exists(Path))
                {
                    string def = ReadResource();
                    if (!string.IsNullOrEmpty(def))
                    {
                        File.WriteAllText(Path, def, new UTF8Encoding(false));
                        Plugin.Log.LogInfo("[队伍] 已生成默认配置: " + Path);
                    }
                }

                string content = File.Exists(Path)
                    ? File.ReadAllText(Path)
                    : ReadResource();
                TeamConfig.Parse(content);
                Plugin.Log.LogInfo($"[队伍] 解析到 {TeamConfig.Count} 个队伍");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[队伍] 加载失败: " + e.Message); }
        }

        private static string ReadResource()
        {
            try
            {
                var asm = typeof(Plugin).Assembly;
                using (var s = asm.GetManifestResourceStream(ResourceName))
                {
                    if (s == null) return null;
                    using (var r = new StreamReader(s, Encoding.UTF8))
                        return r.ReadToEnd();
                }
            }
            catch { return null; }
        }
    }

    // ======================================================================
    // 5. Harmony 补丁
    // ======================================================================

    /// <summary>神秘菜单每次取列时检查/创建我们的入口 UI。</summary>
    [HarmonyPatch(typeof(BaseMenu), nameof(BaseMenu.GetCol))]
    public static class BaseMenu_GetCol_Patch
    {
        static void Postfix(BaseMenu __instance)
        {
            try
            {
                if (MenuEntry.Building || __instance == null || !Plugin.Enabled.Value) return;
                var tm = __instance.TryCast<TreasureMainMenu>();
                if (tm == null) return;
                if (ExpeditionMap.OwnsInput) { ExpeditionMap.KeepAboveMenu(tm); return; }
                MenuEntry.EnsureUi(tm);

            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Wander] GetCol 异常: " + e.Message);
            }
        }
    }

    // 只负责地图期间禁止原生按钮穿透，不分发任何流浪入口动作。
    [HarmonyPatch(typeof(UIButton), "OnMouseDown")]
    public static class ExpeditionNativeInputBlock
    {
        static bool Prefix() => !ExpeditionMap.Returning && !ExpeditionMap.OwnsInput && !ExpeditionMap.RewardOpen;
    }

    // ======================================================================
    // 6. 难度（Difficulty）—— 普通 / 困难 / 炼狱
    //    原 Difficulty.cs 并入本文件：它只服务于入口与选关流程。
    // ======================================================================


    /// <summary>难度档位：普通 / 困难 / 炼狱。三个入口进的是同一个页面，只有这一项不同。</summary>
    internal enum Difficulty
    {
        Easy = 0,
        Mid = 1,
        Hard = 2,
    }

    /// <summary>
    /// 难度：标签、存档 id、以及"按当前难度取档"的配置读取。
    ///
    /// 设计：六条刷怪属性 + 掉卡修正各有三档，cfg 里以 `_Mid` / `_Hard` 后缀区分，
    /// 不带后缀的是"普通"（保持老存档/老配置的语义）。
    /// </summary>
    internal static class DifficultyKit
    {
        internal static Difficulty Current = Difficulty.Easy;

        internal static string Label(Difficulty d) =>
            d == Difficulty.Hard ? "炼狱流浪" : d == Difficulty.Mid ? "困难流浪" : "普通流浪";

        /// <summary>短标签（用在关卡名前缀、日志里）：普通 / 困难 / 炼狱。</summary>
        internal static string Short(Difficulty d) =>
            d == Difficulty.Hard ? "炼狱" : d == Difficulty.Mid ? "困难" : "普通";

        internal static string Id(Difficulty d) =>
            d == Difficulty.Hard ? "hard" : d == Difficulty.Mid ? "mid" : "easy";

        internal static bool TryParse(string s, out Difficulty d)
        {
            d = Difficulty.Easy;
            if (string.IsNullOrWhiteSpace(s)) return false;
            switch (s.Trim().ToLowerInvariant())
            {
                case "hard":
                case "炼狱":
                    d = Difficulty.Hard; return true;
                case "mid":
                case "困难":
                    d = Difficulty.Mid; return true;
                case "easy":
                case "普通":
                    d = Difficulty.Easy; return true;
            }
            return false;
        }

        // ---- 难度策略（非数值杠杆） ----

        /// <summary>炼狱：每个可战斗节点都是"精英事件"（但见 EliteForCandidate：其中一个候选可以跑）。</summary>
        internal static bool IsLethalFinal() => Current == Difficulty.Hard;

        /// <summary>
        /// 第 index 个候选是不是精英。
        ///
        /// 先问"这个节点是不是精英事件"（走保底概率，三档同一套触发），
        /// 事件触发后再按难度决定**几个候选是精英**：
        ///   普通 / 困难：1 个（另外两个能跑，玩家有退路）
        ///   炼狱      ：2 个（只剩一个退路）
        ///
        /// 精英位置用节点序号固定，反复进出选关不会换位置，刷不出"全是普通"。
        /// </summary>
        internal static bool EliteForCandidate(int nodeIndex, int index, int count)
        {
            if (!Plugin.RollEliteForNode(nodeIndex)) return false;   // 不是精英事件
            if (count <= 1) return true;

            int elites = IsLethalFinal() ? 2 : 1;
            if (elites >= count) return true;

            int startAt = nodeIndex % count;
            for (int k = 0; k < elites; k++)
                if (index == (startAt + k) % count) return true;

            return false;
        }

        /// <summary>
        /// 精英事件里给几个怪组升档（tier+1）。
        ///   普通 / 困难：1 组（原版行为）
        ///   炼狱：2 组
        /// </summary>
        internal static int EliteGroupUpgrades() => IsLethalFinal() ? 2 : 1;

        /// <summary>开局第一天（第 1 章第 1 个节点）：任何难度都不出精英。</summary>
        internal static bool IsFirstDay(int nodeIndex) => Plugin.Chapter <= 1 && nodeIndex == 0;

        /// <summary>精英概率：困难沿用原值（原先的倍率配置项已移除）。</summary>
        internal static int EliteChance(int baseChance) => baseChance;

        // ---- 六条刷怪属性（按当前难度取档） ----
        internal static float BasePoints => Pick(Plugin.SpawnBasePoints, Plugin.SpawnBasePoints_Mid, Plugin.SpawnBasePoints_Hard);
        internal static float WaveStep => Pick(Plugin.SpawnWaveStep, Plugin.SpawnWaveStep_Mid, Plugin.SpawnWaveStep_Hard);
        internal static float Cap => Pick(Plugin.SpawnCap, Plugin.SpawnCap_Mid, Plugin.SpawnCap_Hard);
        internal static float BasePerDay => Pick(Plugin.SpawnBasePerChapter, Plugin.SpawnBasePerDay_Mid, Plugin.SpawnBasePerDay_Hard);
        internal static float StepPerDay => Pick(Plugin.SpawnStepPerChapter, Plugin.SpawnStepPerDay_Mid, Plugin.SpawnStepPerDay_Hard);
        internal static float CapPerDay => Pick(Plugin.SpawnCapPerChapter, Plugin.SpawnCapPerDay_Mid, Plugin.SpawnCapPerDay_Hard);

        // 章节增幅（倍率语义：value × (1 + inc × (chapter-1))）
        internal static float BaseIncrease => Pick(Plugin.SpawnBaseIncrease, Plugin.SpawnBaseIncrease_Mid, Plugin.SpawnBaseIncrease_Hard);
        internal static float StepIncrease => Pick(Plugin.SpawnStepIncrease, Plugin.SpawnStepIncrease_Mid, Plugin.SpawnStepIncrease_Hard);
        internal static float CapIncrease => Pick(Plugin.SpawnCapIncrease, Plugin.SpawnCapIncrease_Mid, Plugin.SpawnCapIncrease_Hard);

        /// <summary>
        /// 掉卡修正：非白卡（绿/蓝/紫/金）权重 ×mul，白卡权重 ÷mul。
        /// 普通 = 1.0（完全等于旧行为）。
        /// </summary>
        internal static float DropMul
        {
            get
            {
                var e = Current == Difficulty.Hard ? Plugin.DropHardMul
                      : Current == Difficulty.Mid ? Plugin.DropMidMul : null;
                float v = CfgUtil.F(e, 1f);
                return v <= 0f ? 1f : v;
            }
        }

        private static float Pick(ConfigEntry<float> easy, ConfigEntry<float> mid, ConfigEntry<float> hard)
        {
            var e = Current == Difficulty.Hard ? hard : Current == Difficulty.Mid ? mid : easy;
            return CfgUtil.F(e, CfgUtil.F(easy, 0f));
        }
    }
}
