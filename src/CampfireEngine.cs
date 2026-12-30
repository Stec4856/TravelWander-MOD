// CampfireEngine.cs —— 火堆房间（逻辑 + 界面，原 CampfireRoom.cs / CampfireUi.cs 合并）
// ┌────────────────────────────────────────────────────────────────┐
// │ 1. CampfireRoom  逻辑层：进入 / 三个功能规则 / Finish 推进节点    │
// │ 2. CampfireUi    界面层：自绘全屏（暖米色底，三段式布局）         │
// ├────────────────────────────────────────────────────────────────┤
// │ 火堆是我们自己造的"非战斗房间"：每章 2 个（第 2 关后、第 4 关后）， │
// │ 进去不建棋盘。三个功能：                                         │
// │   融合：选两张卡 → 查游戏自己的 MixData → 有配方才合成            │
// │   修复：选一张卡 → 耐久上限提到 10（只升不降）+ 修满              │
// │   探索：按当前章节稀有度抽 5 张卡，选 1 张进卡包                  │
// │ 融合 / 修复 / 探索 每场火堆只能选一个执行（帐篷遗物可全用）。      │
// └────────────────────────────────────────────────────────────────┘
// 流程：战斗清空 → Plugin.AfterDrop → Plugin.BeginNextChoice
//       → 若当前节点是火堆则进来 → 玩家操作 → Finish() 推进节点 → 继续三选一。

using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Il2CppInterop.Runtime;

namespace Wander
{

    internal enum FirePane { Main, Fuse, Repair, Explore }

    internal static class CampfireUi
    {
        // ================= 色号（截图取样自《诸神图鉴》） =================
        // 注意：浅米白 #F9F0D6 是**选项框**的颜色，不是页面底色；
        // 页面底色是更深的 #E6D6B6。把这两个搞反会让整个界面发亮。
        internal static readonly Color ColBg = Hex(0xE6D6B6);        // 页面底色 深米黄
        internal static readonly Color ColPanel = Hex(0xEFE2C1);     // 面板底
        internal static readonly Color ColBox = Hex(0xF9F0D6);       // 选项框 浅米白
        private static readonly Color ColBoxLight = Hex(0xFAF2DF);  // 面板内浅块
        internal static readonly Color ColFooter = Hex(0xECDAB9);    // 底栏
        internal static readonly Color ColBrown = Hex(0x7D4922);     // 主棕（选中标签/主按钮）
        internal static readonly Color ColBrownDark = Hex(0x6D4726);// 深棕
        internal static readonly Color ColText = Hex(0x6D3F1C);      // 正文棕
        internal static readonly Color ColTextDim = Hex(0x8A6F45);   // 弱化文字
        private static readonly Color ColLabelText = Hex(0x372A1C);// 卡片标签条上的深字
        internal static readonly Color ColLine = Hex(0xD8C6A2);      // 分割线
        internal static readonly Color ColGold = Hex(0xC08A2E);      // 选中描边
        private static readonly Color ColDanger = Hex(0xB4552F);    // 警告

        private static Color Hex(int rgb) => new Color(
            ((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);

        // ================= 布局常量 =================
        private const float HeaderH = 92f;
        private const float TabsH = 72f;
        private const float FooterH = 50f;
        private const float Pad = 24f;

        private const int BagCols = 4;
        private const int BagRows = 4;
        private const float TileW = 122f;
        private const float TileH = 150f;
        private const float TileGap = 10f;
        private const float LabelH = 28f;

        // ================= 运行状态 =================
        private static GameObject _root;
        private static RectTransform _header;
        private static RectTransform _tabs;
        private static RectTransform _body;
        private static RectTransform _footer;
        private static TMP_FontAsset _font;
        private static Material _fontMat;

        private static FirePane _pane = FirePane.Main;
        private static WanderCard _slotA;
        private static WanderCard _slotB;
        private static WanderCard _repairCard;
        private static readonly List<PlantType> _explore = new List<PlantType>();
        private static string _exploreSummary = "";
        private static int _bagPage;
        private static bool _usedFuse, _usedRepair, _usedExplore;

        internal static bool IsOpen => _root != null;

        // ================= 开关 =================

        /// <summary>
        /// 每进一次火堆都要清掉上一次的回合状态。
        /// 这些字段是 static（界面类只活一份），不清就会串场：
        /// 上一堆探索过 → 这一堆一进去就显示"已经探索过了"，三个操作全被锁死。
        /// </summary>
        private static void ResetSessionState()
        {
            _slotA = null;
            _slotB = null;
            _repairCard = null;
            _explore.Clear();
            _exploreSummary = "";
            _bagPage = 0;
            _usedFuse = false;
            _usedRepair = false;
            _usedExplore = false;
            Finishing = false;          // 新一场火堆：允许再次点「下一天」
        }

        /// <summary>
        /// 已经点过「下一天」。
        ///
        /// 为什么必须有这个标记：点完会弹原生三选一（canvasUp），
        /// 而火堆页面在我们自己的 canvas 上 —— 原生菜单**管不到我们的按钮**，
        /// 「下一天」仍然可点，连点就会 FloorIndex 连加、反复过天（实测恶性 BUG）。
        /// 所以点下的瞬间把自身交互整体关掉，并把标记立起来做二次保险。
        /// </summary>
        internal static bool Finishing;


        /// <summary>关掉火堆页面自身的全部交互（不销毁，仍作为三选一的背景）。</summary>
        internal static void BlockInput()
        {
            try
            {
                if (_root == null) return;

                var cg = _root.GetComponent<CanvasGroup>();
                if (cg == null) cg = _root.AddComponent<CanvasGroup>();
                if (cg != null)
                {
                    cg.blocksRaycasts = false;   // 鼠标/触摸不再命中本页
                    cg.interactable = false;
                }

                // 只关 CanvasGroup：按钮自身的 interactable 代表"这个操作还能不能用"，
                // 一改就会把锁定状态（融合/修复/探索）搞乱，恢复时也还原不回去。
                Plugin.Log.LogInfo("[火堆] 已锁死自身交互（blocksRaycasts=false），等待三选一");
            }
            catch (Exception e) { Plugin.Log?.LogWarning("[火堆] 锁交互失败: " + e.Message); }
        }



        internal static void Open()
        {
            if (_root != null) return;
            ResetSessionState();
            CaptureFont();

            // 挂普通 canvas（不是 canvasUp）：
            // 火堆页面要当"背景"用 —— 游戏原生菜单（三选一等）画在 canvasUp 上，
            // 会自然盖在我们上面。第一次做反了挂去 canvasUp，结果把原生菜单全压住。
            Transform canvas = null;
            try { canvas = GameAPP.canvas; } catch { }
            if (canvas == null)
            {
                Plugin.Log.LogError("[火堆] GameAPP.canvas 为空，无法建界面");
                return;
            }

            _root = new GameObject("WanderCampfire");
            _root.transform.SetParent(canvas, false);
            _root.transform.SetAsLastSibling();
            var rr = _root.AddComponent<RectTransform>();
            Stretch(rr);

            // 锁交互：火堆开着时屏蔽原版点击（Mouse.Update 拦截读这个标记）
            Plugin.ModalUiOpen = true;

            // 火堆期间隐藏战场（这是"退出关卡后"的界面，不该看到背后的战场残留）
            // 注意：退关已经在 BeginNextChoice 里做过（棋盘由游戏销毁），
            // 这里只是兜底——读档落在火堆上、或退关不彻底时补一刀。不销毁棋盘，只 SetActive。
            HideBoard();

            // 不透明底：盖住世界画面，并吞掉点击
            var bg = Box(_root.transform, "bg", ColBg);
            Stretch(bg);
            bg.GetComponent<Image>().raycastTarget = true;

            // 顶部标题栏
            _header = Strip(_root.transform, "header", 0f, HeaderH, true);
            // 标签行
            _tabs = Strip(_root.transform, "tabs", HeaderH, TabsH, true);
            // 底部提示
            _footer = Strip(_root.transform, "footer", 0f, FooterH, false);
            // 主体
            var bodyGo = new GameObject("body");
            bodyGo.transform.SetParent(_root.transform, false);
            _body = bodyGo.AddComponent<RectTransform>();
            _body.anchorMin = Vector2.zero;
            _body.anchorMax = Vector2.one;
            _body.pivot = new Vector2(0.5f, 0.5f);
            _body.offsetMin = new Vector2(Pad, FooterH + 6f);
            _body.offsetMax = new Vector2(-Pad, -(HeaderH + TabsH + 6f));

            DrawHeader();
            DrawFooter();
            Plugin.Log.LogInfo("[火堆] 自绘界面已打开");
            Rebuild();

            // 锁原生 uGUI（HUD/卡槽等在 canvasUp 上，全屏背景挡不住）
            NativeUiLock.Lock();
        }

        internal static void Close()
        {
            Plugin.ModalUiOpen = false;
            NativeUiLock.Unlock();
            if (_root != null)
            {
                UnityEngine.Object.Destroy(_root);
                _root = null;
            }
            _header = null; _tabs = null; _body = null; _footer = null;
            Plugin.Log.LogInfo("[火堆] 自绘界面已关闭");
        }

        internal static void CaptureFont()
        {
            if (_font != null) return;
            try
            {
                var sample = UnityEngine.Object.FindObjectOfType<TextMeshProUGUI>();
                if (sample != null) { _font = sample.font; _fontMat = sample.fontSharedMaterial; }
            }
            catch { }
        }

        // ================= 重建 =================

        private static void Rebuild()
        {
            if (_body == null) return;
            ClearChildren(_tabs);
            ClearChildren(_body);
            DrawTabs();
            DrawBody();
        }

        // ---------- 顶部：标题 + 下一天 ----------

        private static void DrawHeader()
        {
            Text(_header, "旅 行 火 堆", 40, TextAlignmentOptions.Left,
                new Vector2(0f, 0.5f), new Vector2(Pad, 0f), new Vector2(600f, 56f), ColBrownDark, TextAnchorSide.Left);

            Text(_header, CampfireRoom.TentRelic ? "帐篷生效　·　融合、修复和探索均可使用" : "融合 / 修复 / 探索　·　每场只能选其一", 22, TextAlignmentOptions.Left,
                new Vector2(0f, 0.5f), new Vector2(Pad, -30f), new Vector2(700f, 30f), ColTextDim, TextAnchorSide.Left);

            HLine(_header, -1f, ColLine);
        }

        // ---------- 标签行 ----------

        private struct TabDef
        {
            internal string Label;
            internal FirePane Pane;
            internal bool Enabled;
        }

        private static void DrawTabs()
        {
            bool locked = ActionLocked();
            var defs = new List<TabDef>
            {
                new TabDef { Label = "融合", Pane = FirePane.Fuse,    Enabled = !locked && WanderBag.Cards.Count >= 2 },
                new TabDef { Label = "修复", Pane = FirePane.Repair,  Enabled = !locked && WanderBag.Cards.Count >= 1 },
                new TabDef { Label = "探索", Pane = FirePane.Explore, Enabled = !locked },
                new TabDef { Label = "图鉴", Pane = FirePane.Main,    Enabled = true },   // 特殊：点了直接开图鉴
            };

            float totalW = _tabs.rect.width;
            int n = defs.Count;

            // 「下一天」钉死在标签行最右侧，选项往左排——不再放顶栏右上角（那里会被遮一半）
            const float nextW = 180f, nextH = 56f;
            float availW = totalW - Pad * 2f - nextW - 12f;
            float tabW = Mathf.Min(240f, availW / n - 8f);
            float startX = Pad;

            for (int i = 0; i < n; i++)
            {
                var d = defs[i];
                bool active = (d.Label != "图鉴") && d.Pane == _pane;
                float x = startX + i * (tabW + 8f);

                var go = Box(_tabs, "tab_" + d.Label, active ? ColBrown : ColBox);
                var rt = go;
                rt.anchorMin = new Vector2(0f, 0f);
                rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0f, 0.5f);
                rt.offsetMin = new Vector2(x, 10f);
                rt.offsetMax = new Vector2(x + tabW, -10f);

                var img = go.GetComponent<Image>();
                img.raycastTarget = true;
                var btn = go.gameObject.AddComponent<Button>();
                btn.targetGraphic = img;

                if (d.Label == "图鉴")
                {
                    btn.onClick.AddListener(Callback(OpenAlmanac, "图鉴"));
                }
                else if (d.Enabled)
                {
                    var pane = d.Pane;
                    btn.onClick.AddListener(Callback(() => { if (_pane == pane) return; _pane = pane; Rebuild(); }, d.Label));
                }
                else
                {
                    btn.interactable = false;
                }

                Color txtCol = active ? Color.white : (d.Enabled ? ColBrownDark : ColTextDim);
                Text(go.transform, d.Label, 28, TextAlignmentOptions.Center,
                    new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(tabW - 8f, 44f), txtCol);
            }

            // 下一天：标签行最右端，和选项同一行（选项右边）
            var ngo = Box(_tabs, "tab_next", ColBrown);
            var nrt = ngo;
            nrt.anchorMin = new Vector2(1f, 0f);
            nrt.anchorMax = new Vector2(1f, 1f);
            nrt.pivot = new Vector2(1f, 0.5f);
            nrt.offsetMin = new Vector2(-(Pad + nextW), 10f);
            nrt.offsetMax = new Vector2(-Pad, -10f);
            var nimg = ngo.GetComponent<Image>();
            nimg.raycastTarget = true;
            var nbtn = ngo.gameObject.AddComponent<Button>();
            nbtn.targetGraphic = nimg;
            nbtn.interactable = true;
            var ncb = Callback(() => CampfireRoom.Finish(), "下一天");
            if (ncb != null) nbtn.onClick.AddListener(ncb);
            Text(ngo.transform, "下一天", 28, TextAlignmentOptions.Center,
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(nextW - 8f, nextH), ColBg);

            HLine(_tabs, -1f, ColLine);
        }

        private static bool ActionLocked()
        {
            if (CampfireRoom.TentRelic) return false;
            return _usedFuse || _usedRepair || _usedExplore;
        }

        // ---------- 主体 ----------

        private static void DrawBody()
        {
            const float leftRatio = 0.40f;

            var leftPanel = Box(_body, "leftPanel", ColPanel);
            var lr = leftPanel;
            lr.anchorMin = new Vector2(0f, 0f);
            lr.anchorMax = new Vector2(leftRatio, 1f);
            lr.offsetMin = Vector2.zero;
            lr.offsetMax = new Vector2(-12f, 0f);
            Outline(leftPanel.gameObject);

            var rightPanel = Box(_body, "rightPanel", ColPanel);
            var rr = rightPanel;
            rr.anchorMin = new Vector2(leftRatio, 0f);
            rr.anchorMax = new Vector2(1f, 1f);
            rr.offsetMin = new Vector2(12f, 0f);
            rr.offsetMax = Vector2.zero;
            Outline(rightPanel.gameObject);

            if (_pane == FirePane.Fuse || _pane == FirePane.Repair) DrawBag(lr);
            else DrawLeftInfo(lr);

            switch (_pane)
            {
                case FirePane.Fuse:
                    DrawFuseRight(rr);
                    break;
                case FirePane.Repair:
                    DrawRepairRight(rr);
                    break;
                case FirePane.Explore:
                    DrawExploreRight(rr);
                    break;
                default:
                    DrawHelp(lr, rr);
                    break;
            }
        }

        // ---------- 左：背包 ----------

        private static void DrawBag(RectTransform panel, bool selectable = true)
        {
            var cards = AliveCards();
            float w = panel.rect.width, h = panel.rect.height;
            const float top = 76f, bottom = 68f;
            int cols = Mathf.Clamp(Mathf.FloorToInt((w - 24f + TileGap) / (TileW + TileGap)), 1, BagCols);
            int rows = Mathf.Clamp(Mathf.FloorToInt((h - top - bottom + TileGap) / (TileH + TileGap)), 1, BagRows);
            int capacity = cols * rows;
            int pages = Math.Max(1, (cards.Count + capacity - 1) / capacity);
            _bagPage = Mathf.Clamp(_bagPage, 0, pages - 1);
            int from = _bagPage * capacity, to = Math.Min(cards.Count, from + capacity);
            Text(panel, "背包", 30, TextAlignmentOptions.Left, new Vector2(0f, 1f),
                new Vector2(16f, -36f), new Vector2(80f, 40f), ColBrownDark, TextAnchorSide.Left);
            Text(panel, $"共 {cards.Count} 张　{_bagPage + 1}/{pages} 页", 20, TextAlignmentOptions.Right,
                new Vector2(1f, 1f), new Vector2(-16f, -36f), new Vector2(Mathf.Max(1f, w - 120f), 40f), ColTextDim, TextAnchorSide.Right);

            float x0 = -(cols - 1) * (TileW + TileGap) / 2f;
            float y0 = h / 2f - top - TileH / 2f;
            for (int i = from; i < to; i++)
            {
                int slot = i - from;
                var c = cards[i];
                bool sel = selectable && (ReferenceEquals(c, _slotA) || ReferenceEquals(c, _slotB) || ReferenceEquals(c, _repairCard));
                Action click = selectable ? (Action)(() => OnBagClick(c)) : null;
                string durability = $"{c.Durability}/{c.MaxDurability}";
                CardTile(panel, x0 + slot % cols * (TileW + TileGap), y0 - slot / cols * (TileH + TileGap),
                    c.Type, durability, sel, click, cornerText: durability);
            }
            if (cards.Count == 0)
                Text(panel, "卡包是空的", 24, TextAlignmentOptions.Center, new Vector2(0.5f, 0.5f), Vector2.zero,
                    new Vector2(w, 40f), ColTextDim);
            if (pages <= 1) return;
            float bw = Mathf.Min(160f, Mathf.Max(1f, (w - 40f) / 2f));
            float dx = bw / 2f + 4f;
            NativeButton(panel, "上一页", new Vector2(0.5f, 0f), new Vector2(-dx, 34f), bw, 44f,
                ColBox, () => { _bagPage = (_bagPage + pages - 1) % pages; Rebuild(); }, true, ButtonKind.Normal);
            NativeButton(panel, "下一页", new Vector2(0.5f, 0f), new Vector2(dx, 34f), bw, 44f,
                ColBox, () => { _bagPage = (_bagPage + 1) % pages; Rebuild(); }, true, ButtonKind.Normal);
        }

        private static void OnBagClick(WanderCard card)
        {
            if (_pane == FirePane.Fuse)
            {
                if (ReferenceEquals(card, _slotA)) { _slotA = null; }
                else if (ReferenceEquals(card, _slotB)) { _slotB = null; }
                else if (_slotA == null) { _slotA = card; }
                else if (_slotB == null) { _slotB = card; }
                else { _slotA = card; }
            }
            else if (_pane == FirePane.Repair)
            {
                _repairCard = ReferenceEquals(card, _repairCard) ? null : card;
            }
            Rebuild();
        }

        private static void DrawLeftInfo(RectTransform panel) => DrawBag(panel, false);

        // ---------- 右：融合 ----------

        private static void DrawFuseRight(RectTransform panel)
        {
            Header(panel, "融合", "将两张卡牌融合为次级卡");

            float cy = panel.rect.height / 2f - 150f;
            SlotOrEmpty(panel, -100f, cy, _slotA, "材料 1");
            SlotOrEmpty(panel, 100f, cy, _slotB, "材料 2");

            PlantType result = PlantType.Nothing;
            bool hasRecipe = false;
            string hint;
            if (_slotA != null && _slotB != null)
            {
                hasRecipe = CampfireRoom.TryRecipe(_slotA.Type, _slotB.Type, out result);
                hint = hasRecipe ? "配方命中，可以融合" : "这两株没有融合配方";
            }
            else hint = "从左边背包点两张卡牌";

            Text(panel, "↓", 34, TextAlignmentOptions.Center, new Vector2(0.5f, 0.5f),
                new Vector2(0f, cy - 130f), new Vector2(80f, 40f), ColTextDim);

            if (hasRecipe)
            {
                CampfireRoom.FuseStats(_slotA, _slotB, out int dur, out int max);
                CardTile(panel, 0f, cy - 250f, result, $"耐久 {dur}/{max}", false, null);
            }
            else
            {
                EmptySlot(panel, 0f, cy - 250f, "结果预览");
            }

            Text(panel, hint, 22, TextAlignmentOptions.Center, new Vector2(0.5f, 0.5f),
                new Vector2(0f, cy - 350f), new Vector2(420f, 32f), hasRecipe || _slotA == null || _slotB == null ? ColTextDim : ColDanger);

            NativeButton(panel, "确认融合", new Vector2(0.5f, 0f), new Vector2(-100f, 90f), 200f, 58f,
                hasRecipe ? ColBrown : ColLine, hasRecipe ? (Action)ConfirmFuse : null, hasRecipe, ButtonKind.Primary);
            NativeButton(panel, "清空", new Vector2(0.5f, 0f), new Vector2(130f, 90f), 120f, 58f,
                ColBox, () => { _slotA = null; _slotB = null; Rebuild(); }, _slotA != null || _slotB != null, ButtonKind.Normal);
        }

        private static void ConfirmFuse()
        {
            if (_slotA == null || _slotB == null) return;
            if (ActionLocked()) { Rebuild(); return; }   // 探索/修复已用掉时，不能只靠灰按钮拦
            PlantType result;
            if (!CampfireRoom.TryRecipe(_slotA.Type, _slotB.Type, out result)) { Rebuild(); return; }
            CampfireRoom.DoFuse(_slotA, _slotB, result);
            _usedFuse = true;
            _slotA = null; _slotB = null;
            _pane = FirePane.Main;
            Rebuild();
        }

        // ---------- 右：修复 ----------

        private static void DrawRepairRight(RectTransform panel)
        {
            Header(panel, "修复", $"选一张卡：耐久上限提到 {CampfireRoom.RepairCap} 并修满");

            float cy = panel.rect.height / 2f - 150f;
            SlotOrEmpty(panel, 0f, cy, _repairCard, "选择要修复的卡");

            string hint = _repairCard == null
                ? "从左边背包点一张卡"
                : $"耐久 {_repairCard.Durability}/{_repairCard.MaxDurability} → " +
                  $"{Math.Max(_repairCard.MaxDurability, CampfireRoom.RepairCap)}/{Math.Max(_repairCard.MaxDurability, CampfireRoom.RepairCap)}";
            Text(panel, hint, 24, TextAlignmentOptions.Center, new Vector2(0.5f, 0.5f),
                new Vector2(0f, cy - 150f), new Vector2(440f, 60f), ColText);
            Text(panel, $"上限已经高于 {CampfireRoom.RepairCap} 的卡不会降低耐久", 20, TextAlignmentOptions.Center,
                new Vector2(0.5f, 0.5f), new Vector2(0f, cy - 205f), new Vector2(460f, 30f), ColTextDim);

            bool ok = _repairCard != null;
            NativeButton(panel, "确认修复", new Vector2(0.5f, 0f), new Vector2(-100f, 90f), 200f, 58f,
                ok ? ColBrown : ColLine, ok ? (Action)ConfirmRepair : null, ok, ButtonKind.Primary);
            NativeButton(panel, "清空", new Vector2(0.5f, 0f), new Vector2(130f, 90f), 120f, 58f,
                ColBox, () => { _repairCard = null; Rebuild(); }, ok, ButtonKind.Normal);
        }

        private static void ConfirmRepair()
        {
            if (_repairCard == null) return;
            if (ActionLocked()) { Rebuild(); return; }   // 同上：执行入口硬校验，不只靠灰按钮
            CampfireRoom.ApplyRepair(_repairCard);
            _usedRepair = true;
            _repairCard = null;
            _pane = FirePane.Main;
            Rebuild();
        }

        // ---------- 右：探索 ----------

        private static void DrawExploreRight(RectTransform panel)
        {
            if (_usedExplore)
            {
                Header(panel, "探索", "本次火堆已经探索过了");
                Text(panel, _exploreSummary, 24, TextAlignmentOptions.Top,
                    new Vector2(0f, 1f), new Vector2(30f, -170f), new Vector2(panel.rect.width - 60f, 300f),
                    ColText, TextAnchorSide.Left);
                return;
            }

            Header(panel, "探索", $"按第 {Plugin.Chapter} 章的稀有度获得5张卡牌");

            Text(panel, "点下面的按钮就抽卡并全部入包。",
                24, TextAlignmentOptions.Center, new Vector2(0.5f, 0.5f), new Vector2(0f, 40f),
                new Vector2(panel.rect.width - 80f, 140f), ColText);

            NativeButton(panel, "开始探索", new Vector2(0.5f, 0f), new Vector2(0f, 120f), 320f, 66f,
                ColBrown, DoExplore, true, ButtonKind.Primary);
        }

        /// <summary>探索：抽 5 张直接入包（不预览、不二次确认），消耗本次行动。</summary>
        private static void DoExplore()
        {
            if (ActionLocked()) { Rebuild(); return; }   // 执行入口硬校验
            try
            {
                _explore.Clear();
                int bonus = (Plugin.CurrentPlan != null && Plugin.CurrentPlan.BossGroup != null) ? 2 : 0;
                int guard = 0;
                while (_explore.Count < 5 && guard++ < 500)
                {
                    var t = PlantTraits.RollDrop(Plugin.Chapter, bonus);
                    if (t == PlantType.Nothing) break;
                    if (_explore.Contains(t)) continue;
                    _explore.Add(t);
                }
                if (_explore.Count == 0)
                {
                    Plugin.Log.LogWarning("[火堆] 探索没有抽到任何卡（特性表为空？）");
                    return;
                }

                // 奖励先只进内存，不落盘：进下一关时由 EnterCurrentLevel 统一提交。
                // 这样在火堆里大退，这一堆拿到的卡一并作废（当天白打），刷不出来。
                foreach (var t in _explore) WanderBag.AddNew(t);
                _usedExplore = true;

                var names = new List<string>();
                foreach (var t in _explore) names.Add(NameOf(t));
                _exploreSummary = "已获得（全部进背包）：\n\n· " + string.Join("\n· ", names);

                Plugin.Log.LogInfo($"[火堆] 探索：{_explore.Count} 张全部入包 [{string.Join(",", names)}]，卡包 {WanderBag.Cards.Count} 张");
                Rebuild();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[火堆] 探索失败: " + e.Message);
            }
        }

        // ---------- 主菜单说明 ----------

        private static void DrawHelp(RectTransform left, RectTransform right)
        {
            Header(right, "火堆", ActionLocked() ? "本次火堆已经用过一次行动，可以直接下一天" : "选一个操作开始");

            string locked = ActionLocked() ? "\n\n（本次行动已用，直接点右上「下一天」继续）" : "";
            Text(right,
                "融合：选两张卡按融合配方合成一张新卡牌，耐久取更大值\n\n" +
                "修复：把一张卡的耐久上限提到 10 并修满耐久\n\n" +
                "探索：按当前章节稀有度抽 5 张卡，直接进背包" + locked,
                24, TextAlignmentOptions.TopLeft, new Vector2(0f, 1f), new Vector2(30f, -140f),
                new Vector2(right.rect.width - 60f, 400f), ColText, TextAnchorSide.Left);
        }

        // ---------- 底部 ----------

        private static void DrawFooter()
        {
            HLine(_footer, 1f, ColLine);
            string tip = CampfireRoom.TentRelic
                ? "遗物「帐篷」生效中：本场火堆可以执行全部操作"
                : "每场火堆只能执行一个操作　·　点右上「下一天」继续";
            Text(_footer, tip, 20, TextAlignmentOptions.Right, new Vector2(1f, 0.5f), new Vector2(-Pad, 0f),
                new Vector2(900f, 30f), ColTextDim, TextAnchorSide.Right);
        }

        // ======================================================================
        // 战场的隐藏/还原 —— 火堆期间藏棋盘，弹三选一时还原
        // ======================================================================

        private static bool _boardHidden;
        private static bool _hudHidden;

        internal static void HideBoard()
        {
            try
            {
                var board = Board.Instance;
                if (board != null && board.gameObject != null && board.gameObject.activeSelf)
                {
                    board.gameObject.SetActive(false);
                    _boardHidden = true;
                }

                // 关卡 HUD（卡槽/阳光/波次）在 InGameUI 上，不在棋盘上 —— 只藏棋盘盖不住它们
                var ui = InGameUI.Instance;
                if (ui != null && ui.gameObject != null && ui.gameObject.activeSelf)
                {
                    ui.gameObject.SetActive(false);
                    _hudHidden = true;
                }
                Plugin.Log.LogInfo($"[火堆] 已隐藏战场（棋盘={_boardHidden} HUD={_hudHidden}）");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[火堆] 隐藏战场失败: " + e.Message); }
        }

        /// <summary>还原战场：原生三选一需要战场当背景。由 NativeChoice.Show 调用。</summary>
        internal static void RestoreBoard()
        {
            try
            {
                if (!_boardHidden && !_hudHidden) return;
                var board = Board.Instance;
                if (board != null && board.gameObject != null && !board.gameObject.activeSelf)
                    board.gameObject.SetActive(true);
                var ui = InGameUI.Instance;
                if (ui != null && ui.gameObject != null && !ui.gameObject.activeSelf)
                    ui.gameObject.SetActive(true);
                _boardHidden = false;
                _hudHidden = false;
                Plugin.Log.LogInfo("[火堆] 已还原战场与 HUD");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[火堆] 还原战场失败: " + e.Message); }
        }

        /// <summary>进关/离开前强制还原（不进三选一的兜底路径用）。</summary>
        internal static void EnsureBoardVisible()
        {
            if (_boardHidden || _hudHidden) RestoreBoard();
        }


        // ================= 图鉴 =================

        private static void OpenAlmanac()
        {
            try
            {
                // 先关掉火堆页面再开图鉴。
                //
                // 为什么必须关：火堆根节点建在 GameAPP.canvas 上，并且 SetAsLastSibling ——
                // 它会**压在原生图鉴上面**，于是图鉴界面里点到的其实是我们的按钮
                // （实测：图鉴里能点穿到火堆页）。
                // 图鉴是原生全屏菜单，进去之后本来也回不到火堆（返回只能回主菜单），
                // 所以直接关干净，让原生图鉴独占交互。
                Plugin.Log.LogInfo("[火堆] 打开图鉴：先关闭火堆页面，避免压在图鉴上方");
                Close();
                CampfireRoom.Active = false;

                UIMgr.EnterAlmanac();
            }
            catch (Exception e) { Plugin.Log.LogWarning("[火堆] 打开图鉴失败: " + e.Message); }
        }

        // ======================================================================
        // 组件工厂
        // ======================================================================

        private enum ButtonKind { Normal, Primary }

        private static UnityEngine.Events.UnityAction Callback(Action a, string tag)
        {
            try { return DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(new System.Action(a)); }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[火堆] 回调创建失败({tag}): {e.Message}");
                return null;
            }
        }

        private static void Header(RectTransform panel, string title, string sub)
        {
            Text(panel, title, 30, TextAlignmentOptions.Left, new Vector2(0f, 1f), new Vector2(24f, -44f),
                new Vector2(400f, 40f), ColBrownDark, TextAnchorSide.Left);
            Text(panel, sub, 21, TextAlignmentOptions.Left, new Vector2(0f, 1f), new Vector2(24f, -78f),
                new Vector2(panel.rect.width - 48f, 28f), ColTextDim, TextAnchorSide.Left);
        }

        internal static void CardTile(RectTransform panel, float x, float y, PlantType type, string subText,
                                     bool selected, Action onClick, string cornerText = null)
        {
            // 卡槽不画背景：只留一个透明点击区，视觉完全交给游戏原生卡面 + 底部标签条。
            // 选中态才描一圈金边。
            var holder = Box(panel, "tile_" + (int)type, selected ? ColGold : new Color(0f, 0f, 0f, 0f));
            var rt = holder;
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(TileW, TileH);
            rt.anchoredPosition = new Vector2(x, y);
            if (selected) Outline(holder.gameObject);

            var img = holder.GetComponent<Image>();
            img.raycastTarget = true;

            if (onClick != null)
            {
                var btn = holder.gameObject.AddComponent<Button>();
                btn.targetGraphic = img;
                var cb = Callback(onClick, "card");
                if (cb != null) btn.onClick.AddListener(cb);
            }

            // 三行分区（从下往上）：标签条 LabelH → 耐久行 DurH → 卡面剩余高度
            float durH = 22f;
            float artH = TileH - LabelH - durH - 6f;
            float artCenterY = -TileH / 2f + LabelH + durH + 6f + artH / 2f;

            // 卡面：游戏原生卡（自带图标、卡框）
            var cu = TryEmbedNativeCard(holder, type, TileW - 10f, artH, artCenterY);

            // 卡面阳光位是我们的自定义数值（融合出来的卡没有"正确价格"可言），
            // 所以直接覆写卡面文本框：有 cornerText 就用它（耐久），没有就隐藏这行字。
            try
            {
                if (cu != null && cu.text != null)
                {
                    if (!string.IsNullOrEmpty(cornerText)) cu.text.text = cornerText;
                    else cu.text.gameObject.SetActive(false);
                }
            }
            catch { }

            // 底部标签条：浅米底 + 深字（照图鉴卡片）
            var label = Box(holder, "label", ColBox);
            var lr = label;
            lr.anchorMin = new Vector2(0f, 0f);
            lr.anchorMax = new Vector2(1f, 0f);
            lr.pivot = new Vector2(0.5f, 0f);
            lr.offsetMin = Vector2.zero;
            lr.offsetMax = new Vector2(0f, LabelH);
            Text(label, NameOf(type), 19, TextAlignmentOptions.Center, new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(TileW - 8f, LabelH - 4f), ColLabelText);

            // 耐久：放在标签条正上方（下移，避开卡面上的阳光消耗）
            if (!string.IsNullOrEmpty(subText))
            {
                Text(holder, subText, 16, TextAlignmentOptions.Center, new Vector2(0.5f, 0f),
                    new Vector2(0f, LabelH + 11f), new Vector2(TileW - 6f, durH), ColText);
            }
        }

        internal static void EmptySlot(RectTransform panel, float x, float y, string label)
        {
            var go = Box(panel, "slotEmpty", ColBox);
            var rt = go;
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(TileW, TileH);
            rt.anchoredPosition = new Vector2(x, y);
            Text(go.transform, label, 20, TextAlignmentOptions.Center, new Vector2(0.5f, 0.5f), Vector2.zero,
                new Vector2(TileW - 12f, TileH), ColTextDim);
        }

        private static void SlotOrEmpty(RectTransform panel, float x, float y, WanderCard card, string emptyLabel)
        {
            if (card != null)
            {
                CardTile(panel, x, y, card.Type, $"{card.Durability}/{card.MaxDurability}", true, null,
                    cornerText: $"{card.Durability}/{card.MaxDurability}");
                return;
            }
            EmptySlot(panel, x, y, emptyLabel);
        }

        /// <summary>把游戏原生卡面嵌进格子（禁用其组件，只当贴图用）。centerY 为卡面中心相对格子中心的 y。</summary>
        internal static CardUI TryEmbedNativeCard(RectTransform parent, PlantType type, float w, float h, float centerY)
        {
            try
            {
                var cu = Lawnf.CreateCard(type, Vector3.zero);
                if (cu == null) return null;

                var go = cu.gameObject;
                go.transform.SetParent(parent, false);

                var rt = go.GetComponent<RectTransform>();
                if (rt != null)
                {
                    float cardH = rt.rect.height > 1f ? rt.rect.height : 140f;
                    float cardW = rt.rect.width > 1f ? rt.rect.width : 100f;
                    float scale = Mathf.Min((h - 4f) / cardH, (w - 4f) / cardW);
                    if (scale > 2f) scale = 2f;
                    if (scale <= 0f) scale = 0.9f;
                    rt.localScale = new Vector3(scale, scale, 1f);
                    rt.anchoredPosition = new Vector2(0f, centerY);
                }
                else
                {
                    go.transform.localScale = new Vector3(0.9f, 0.9f, 1f);
                }

                try { cu.enabled = false; } catch { }
                try
                {
                    foreach (var im in go.GetComponentsInChildren<Image>(true))
                        if (im != null) im.raycastTarget = false;
                }
                catch { }

                Probe.LogOnce("firecard-ok-" + (int)type, "[火堆] 造卡面成功 " + type);
                return cu;
            }
            catch (Exception e)
            {
                Probe.LogOnce("firecard-fail-" + (int)type, "[火堆] 造卡面失败: " + e.Message);
                return null;
            }
        }

        // ---------- 基础件 ----------

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        /// <summary>贴顶/贴底的横条。top=true 时从父顶部算起。</summary>
        private static RectTransform Strip(Transform parent, string name, float offset, float h, bool fromTop)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            if (fromTop)
            {
                rt.anchorMin = new Vector2(0f, 1f);
                rt.anchorMax = new Vector2(1f, 1f);
                rt.pivot = new Vector2(0.5f, 1f);
                rt.offsetMin = new Vector2(0f, -(offset + h));
                rt.offsetMax = new Vector2(0f, -offset);
            }
            else
            {
                rt.anchorMin = new Vector2(0f, 0f);
                rt.anchorMax = new Vector2(1f, 0f);
                rt.pivot = new Vector2(0.5f, 0f);
                rt.offsetMin = new Vector2(0f, offset);
                rt.offsetMax = new Vector2(0f, offset + h);
            }
            return rt;
        }

        private static RectTransform Box(Transform parent, string name, Color col)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            var img = go.AddComponent<Image>();
            img.color = col;
            return rt;
        }

        internal static void Outline(GameObject go)
        {
            try
            {
                var o = go.AddComponent<Outline>();
                o.effectColor = ColLine;
                o.effectDistance = new Vector2(1f, -1f);
            }
            catch { }
        }

        private static void HLine(Transform parent, float y, Color col)
        {
            var go = Box(parent, "hline", col);
            var rt = go;
            rt.anchorMin = new Vector2(0f, y < 0f ? 0f : 1f);
            rt.anchorMax = new Vector2(1f, y < 0f ? 0f : 1f);
            rt.pivot = new Vector2(0.5f, y < 0f ? 0f : 1f);
            rt.offsetMin = new Vector2(0f, y < 0f ? 0f : -2f);
            rt.offsetMax = new Vector2(0f, y < 0f ? 2f : 0f);
            rt.anchoredPosition = new Vector2(0f, y);
        }

        private static GameObject NativeButton(Transform parent, string label, Vector2 anchor, Vector2 pos,
                                               float w, float h, Color col, Action onClick, bool interactable,
                                               ButtonKind kind)
        {
            var go = Box(parent, "btn_" + label, interactable ? col : ColLine);
            var rt = go;
            rt.anchorMin = anchor;
            rt.anchorMax = anchor;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = pos;

            var img = go.GetComponent<Image>();
            img.raycastTarget = true;

            var btn = go.gameObject.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.interactable = interactable;
            if (interactable && onClick != null)
            {
                var cb = Callback(onClick, label);
                if (cb != null) btn.onClick.AddListener(cb);
            }

            Color txtCol = interactable ? (kind == ButtonKind.Primary ? ColBg : ColBrownDark) : ColTextDim;
            Text(go.transform, label, Math.Min(26f, h * 0.44f), TextAlignmentOptions.Center,
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(w - 10f, h - 4f), txtCol);
            return go.gameObject;
        }

        private enum TextAnchorSide { Center, Left, Right }

        private static TextMeshProUGUI Text(Transform parent, string text, float size, TextAlignmentOptions align,
                                            Vector2 anchor, Vector2 pos, Vector2 area, Color col,
                                            TextAnchorSide side = TextAnchorSide.Center)
        {
            var go = new GameObject("text");
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchor;
            rt.anchorMax = anchor;
            rt.pivot = new Vector2(side == TextAnchorSide.Left ? 0f : side == TextAnchorSide.Right ? 1f : 0.5f,
                                   anchor.y == 1f ? 1f : anchor.y == 0f ? 0f : 0.5f);
            rt.sizeDelta = area;
            rt.anchoredPosition = pos;

            var tmp = go.AddComponent<TextMeshProUGUI>();
            if (_font != null) tmp.font = _font;
            if (_fontMat != null) tmp.fontSharedMaterial = _fontMat;
            tmp.text = text;
            tmp.fontSize = size;
            tmp.alignment = align;
            tmp.color = col;
            tmp.raycastTarget = false;
            return tmp;
        }

        private static void ClearChildren(Transform parent)
        {
            if (parent == null) return;
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                var c = parent.GetChild(i);
                if (c == null) continue;
                c.SetParent(null, false);
                UnityEngine.Object.Destroy(c.gameObject);
            }
        }

        // ================= 小工具 =================

        private static List<WanderCard> AliveCards()
        {
            var list = new List<WanderCard>();
            foreach (var c in WanderBag.Cards) if (c != null && c.Durability > 0) list.Add(c);
            return list;
        }

        internal static string NameOf(PlantType t)
        {
            try { return Lawnf.GetName(t); } catch { return t.ToString(); }
        }
    }


    internal static class CampfireRoom
    {
        /// <summary>修复后的耐久上限（只升不降，已经更高的卡不会被削弱）。</summary>
        internal const int RepairCap = 10;

        /// <summary>
        /// 遗物「帐篷」占位接口：true 时火堆的融合/修复/探索可以全部执行，
        /// false（默认）时每次火堆只能选一个执行。
        /// 遗物系统做出来以后，由遗物结算在进火堆时把它置真。
        /// </summary>
        internal static bool TentRelic = false;

        /// <summary>火堆进行中。</summary>
        internal static bool Active;

        internal static void Enter()
        {
            if (!Plugin.InWanderRun) return;
            if (Active) { Plugin.Log.LogInfo("[火堆] 已在火堆里，忽略重复进入"); return; }

            Active = true;
            Plugin.Log.LogInfo($"[火堆] 进入火堆房间（节点 {Plugin.FloorIndex}，第{Plugin.Chapter}章）");
            CampfireUi.Open();
        }

        /// <summary>
        /// 离开火堆的操作区：火堆本身占一个节点，推进一格。
        /// 三选一用游戏原生 MultipleChoiceMenu（弹在火堆页面之上），不走自绘。
        /// </summary>
        internal static void Finish()
        {
            // 防连点：点过一次就锁死，原生菜单管不到我们的按钮，只能自己管
            if (CampfireUi.Finishing)
            {
                Plugin.Log.LogInfo("[火堆] 「下一天」已点过，忽略重复点击");
                return;
            }
            CampfireUi.Finishing = true;
            CampfireUi.BlockInput();

            // 存档点在**火堆之后**：先把节点推进掉，再落盘。
            //
            // 顺序不能反。原来先存后推进，存下来的是"还在火堆"的状态 ——
            // 读档会回到火堆、奖励已经在包里，等于白拿一次（可以反复刷）。
            // 先推进再存，存档里就是"火堆已经过去了"，读档直接从下一关开始。
            //
            // 对应的代价（设计意图）：在火堆里大退，最后一次存档仍是当天进关时那份，
            // 这一天等于白打 —— 必须重打当天。
            Plugin.FloorIndex++;

            // 存档点统一放在「进关」那一刻（Plugin.EnterCurrentLevel 里的 WanderSave.Save），
            // 火堆这里不再落盘。于是：
            //   · 在火堆大退 → 最后一次存档仍是"当天进关时"，当天白打，奖励带不走；
            //   · 离开火堆后正常选关进图 → 进关时落盘，存档点自然就在火堆之后。
            Plugin.Log.LogInfo($"[火堆] 离开操作区，下一节点 index={Plugin.FloorIndex} → 弹原生三选一");
            Plugin.BeginNextChoice();
        }

        // ================= 融合 =================

        /// <summary>查融合表：两个方向都试（配方表分有序/无序两种）。</summary>
        internal static bool TryRecipe(PlantType a, PlantType b, out PlantType result)
        {
            result = PlantType.Nothing;
            try
            {
                if (MixData.TryGetMix(a, b, out result, false) && result != PlantType.Nothing) return true;
                // 有序配方反过来也认一次，避免"材料顺序不同就判无配方"
                if (MixData.TryGetMix(b, a, out result, false) && result != PlantType.Nothing) return true;
            }
            catch (Exception e) { Plugin.Log.LogWarning("[火堆] 查融合表失败: " + e.Message); }
            result = PlantType.Nothing;
            return false;
        }

        /// <summary>真正执行融合：删两张材料、造一张新卡、立刻落盘。</summary>
        /// <summary>
        /// 融合产物的耐久：**取两者较高**（不是平均）。
        ///
        /// 只在这一个地方实现 —— 预览和实际结算都调它。
        /// 之前两处各写一遍，改规则时必漏一处（预览 5/5、合完 3/3 这种）。
        /// </summary>
        internal static void FuseStats(WanderCard a, WanderCard b, out int dur, out int max)
        {
            dur = Math.Max(1, Math.Max(a.Durability, b.Durability));
            max = Math.Max(1, Math.Max(a.MaxDurability, b.MaxDurability));
            if (max < dur) max = dur;
        }

        internal static void DoFuse(WanderCard a, WanderCard b, PlantType result)
        {
            FuseStats(a, b, out int dur, out int max);

            int durA = a.Durability, maxA = a.MaxDurability;
            int durB = b.Durability, maxB = b.MaxDurability;

            WanderBag.Cards.Remove(a);
            WanderBag.Cards.Remove(b);
            WanderBag.AddCard(result, dur, max);
            // 同上：暂存，进下一关再落盘

            Plugin.Log.LogInfo($"[火堆] 融合 {CampfireUi.NameOf(a.Type)}({durA}/{maxA}) + " +
                               $"{CampfireUi.NameOf(b.Type)}({durB}/{maxB}) → " +
                               $"{CampfireUi.NameOf(result)}({dur}/{max})，卡包剩 {WanderBag.Cards.Count} 张");
        }

        // ================= 修复 =================

        internal static void ApplyRepair(WanderCard card)
        {
            int beforeMax = card.MaxDurability;
            int beforeDur = card.Durability;

            if (card.MaxDurability < RepairCap) card.MaxDurability = RepairCap;
            card.Durability = card.MaxDurability;
            // 原地改耐久不会经过 AddCard/Remove，不会自动置脏 —— 必须手动标，
            // 否则进下一关时 Commit() 看到 Dirty=false 就不写盘，等于白修。
            WanderBag.Dirty = true;

            Plugin.Log.LogInfo($"[火堆] 修复 {CampfireUi.NameOf(card.Type)}：" +
                               $"耐久 {beforeDur}/{beforeMax} → {card.Durability}/{card.MaxDurability}");
        }
    }
}
