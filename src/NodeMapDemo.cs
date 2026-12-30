// NodeMapDemo.cs —— 节点地图可行性验证样机（静态数据，不接流程）
//
// 目的：验证"我们自己画的节点地图"到底能不能看、能不能点，
//       在给玩家看实物之前不投入流程改造。
//
// 打开方式：神秘菜单里按键盘 F8（样机热键，验证完即删）。
//
// 结构：每层 2~3 个节点的分支 DAG，节点类型按尖塔语义着色：
//   战斗 / 精英 / 火堆 / 宝箱 / 问号 / Boss
// 点节点 → 右侧展开详情（地形 + 怪组，数据是演示写死的）。
// 所有绘制都走 CampfireUi 同款组件（Box/Text/原生按钮），
// 不依赖任何美术资源 —— 这也是在验证"无资源能做到什么程度"。

using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Il2CppInterop.Runtime;

namespace Wander
{
    internal static class NodeMapDemo
    {
        // ---- 配色（与火堆同系） ----
        private static readonly Color ColBg = new Color(0.902f, 0.839f, 0.714f, 1f);
        private static readonly Color ColPanel = new Color(0.937f, 0.886f, 0.757f, 1f);
        private static readonly Color ColBrown = new Color(0.49f, 0.286f, 0.133f, 1f);
        private static readonly Color ColBrownDark = new Color(0.427f, 0.278f, 0.149f, 1f);
        private static readonly Color ColText = new Color(0.42f, 0.247f, 0.11f, 1f);
        private static readonly Color ColDim = new Color(0.54f, 0.435f, 0.27f, 1f);
        private static readonly Color ColLine = new Color(0.847f, 0.776f, 0.635f, 1f);
        private static readonly Color ColEdge = new Color(0.65f, 0.52f, 0.36f, 1f);

        private static readonly Color ColBattle = new Color(0.86f, 0.76f, 0.58f, 1f);
        private static readonly Color ColElite = new Color(0.72f, 0.34f, 0.22f, 1f);
        private static readonly Color ColFire = new Color(0.85f, 0.45f, 0.20f, 1f);
        private static readonly Color ColChest = new Color(0.80f, 0.62f, 0.28f, 1f);
        private static readonly Color ColEvent = new Color(0.45f, 0.55f, 0.72f, 1f);
        private static readonly Color ColBoss = new Color(0.42f, 0.20f, 0.16f, 1f);

        private static GameObject _root;
        private static RectTransform _detail;
        private static TMP_FontAsset _font;
        private static Material _fontMat;

        internal static bool IsOpen => _root != null;

        // 样机不再注册常驻组件，正式地图未运行时由 ExpeditionFrameDriver 转发。
        internal static void CheckHotkey()
        {
            if (!Input.GetKeyDown(KeyCode.F8)) return;
            Plugin.Log.LogInfo("[地图样机] 收到 F8");
            Toggle();
        }

        // ================= 演示数据（写死，验证用） =================

        private enum NT { Battle, Elite, Fire, Chest, Event, Boss }
        private class DemoNode
        {
            internal NT Type;
            internal int Layer;
            internal float LaneY;       // 0~1 纵向位置
            internal readonly List<int> Next = new List<int>();
            internal string Scene = "白天";
            internal string Groups = "通用-压制战术";
            internal string Extra = "";
        }

        private static readonly List<DemoNode> Nodes = new List<DemoNode>();
        private static int _selected = -1;

        private static void BuildDemoData()
        {
            Nodes.Clear();
            // 层 0（起）
            Nodes.Add(new DemoNode { Type = NT.Battle, Layer = 0, LaneY = 0.5f, Scene = "白天", Groups = "经典-快攻小队", Next = { 1, 2 } });
            // 层 1
            Nodes.Add(new DemoNode { Type = NT.Battle, Layer = 1, LaneY = 0.25f, Scene = "黑夜", Groups = "经典-橄榄球", Next = { 3, 4 } });
            Nodes.Add(new DemoNode { Type = NT.Elite,  Layer = 1, LaneY = 0.75f, Scene = "白天", Groups = "通用-压制战术", Extra = "精英：怪组 tier+1", Next = { 4, 5 } });
            // 层 2
            Nodes.Add(new DemoNode { Type = NT.Fire,   Layer = 2, LaneY = 0.15f, Extra = "融合 / 修复 / 探索", Next = { 6 } });
            Nodes.Add(new DemoNode { Type = NT.Battle, Layer = 2, LaneY = 0.50f, Scene = "泳池", Groups = "水下-海豚突击", Next = { 6, 7 } });
            Nodes.Add(new DemoNode { Type = NT.Chest,  Layer = 2, LaneY = 0.85f, Extra = "白拿 20 积分 + 一次植物选择", Next = { 7 } });
            // 层 3
            Nodes.Add(new DemoNode { Type = NT.Battle, Layer = 3, LaneY = 0.30f, Scene = "白天", Groups = "通用-巨型麻烦", Next = { 8, 9 } });
            Nodes.Add(new DemoNode { Type = NT.Event,  Layer = 3, LaneY = 0.72f, Extra = "？？？", Next = { 9 } });
            // 层 4（Boss 前火堆）
            Nodes.Add(new DemoNode { Type = NT.Fire,   Layer = 4, LaneY = 0.50f, Extra = "Boss 前最后一次修整", Next = { 10 } });
            // 层 5（Boss）
            Nodes.Add(new DemoNode { Type = NT.Boss,   Layer = 5, LaneY = 0.50f, Scene = "黑夜", Groups = "Boss：巡视领主", Extra = "血量 ×0.5", Next = { } });
        }

        // ================= 开关 =================

        internal static void Toggle()
        {
            if (_root != null) { Close(); return; }
            Open();
        }

        internal static void Open()
        {
            if (_root != null) return;
            CaptureFont();

            // 必须挂 canvasUp（顶层画布）：神秘菜单和游戏 HUD 都在这里，
            // 挂普通 canvas 会被它们整个压住 —— 之前"按 F8 没反应"就是开着但看不见。
            Transform canvas = null;
            try { canvas = GameAPP.canvasUp; } catch { }
            if (canvas == null)
            {
                try { canvas = GameAPP.canvas; } catch { }
            }
            if (canvas == null) return;

            BuildDemoData();
            _selected = -1;

            // 锁交互：打开期间屏蔽原版点击（和火堆同一套机制）
            Plugin.ModalUiOpen = true;

            _root = new GameObject("WanderNodeMapDemo");
            _root.transform.SetParent(canvas, false);
            _root.transform.SetAsLastSibling();
            var rr = _root.AddComponent<RectTransform>();
            Stretch(rr);

            var bg = Box(_root.transform, "bg", ColBg);
            Stretch(bg);
            bg.GetComponent<Image>().raycastTarget = true;

            // 标题栏
            Text(_root.transform, "旅行：流浪　·　章节地图（可行性验证样机 · 数据为演示）", 34,
                TextAlignmentOptions.Left, new Vector2(0f, 1f), new Vector2(30f, -48f),
                new Vector2(1100f, 48f), ColBrownDark, AnchorSide.Left);
            Text(_root.transform, "点节点查看详情　·　再按 F8 关闭", 22,
                TextAlignmentOptions.Right, new Vector2(1f, 1f), new Vector2(-30f, -48f),
                new Vector2(700f, 40f), ColDim, AnchorSide.Right);

            // 详情面板（右侧）
            var dp = Box(_root.transform, "detail", ColPanel);
            _detail = dp;
            dp.anchorMin = new Vector2(1f, 0f);
            dp.anchorMax = new Vector2(1f, 1f);
            dp.pivot = new Vector2(1f, 0.5f);
            dp.offsetMin = new Vector2(-340f, 90f);
            dp.offsetMax = new Vector2(-20f, -90f);

            DrawMap();
            Plugin.Log.LogInfo("[地图样机] 已打开");
        }

        internal static void Close()
        {
            Plugin.ModalUiOpen = false;
            if (_root != null)
            {
                UnityEngine.Object.Destroy(_root);
                _root = null;
            }
            Plugin.Log.LogInfo("[地图样机] 已关闭");
        }

        private static void CaptureFont()
        {
            if (_font != null) return;
            try
            {
                var sample = UnityEngine.Object.FindObjectOfType<TextMeshProUGUI>();
                if (sample != null) { _font = sample.font; _fontMat = sample.fontSharedMaterial; }
            }
            catch { }
        }

        // ================= 绘制 =================

        private static RectTransform _mapArea;

        private static void DrawMap()
        {
            // 地图区：左侧 2/3，右侧 1/3 留给详情
            var area = new GameObject("mapArea");
            area.transform.SetParent(_root.transform, false);
            _mapArea = area.AddComponent<RectTransform>();
            _mapArea.anchorMin = new Vector2(0f, 0f);
            _mapArea.anchorMax = new Vector2(0.78f, 1f);
            _mapArea.pivot = new Vector2(0.5f, 0.5f);
            _mapArea.offsetMin = new Vector2(20f, 30f);
            _mapArea.offsetMax = new Vector2(0f, -90f);

            float areaW = Mathf.Max(600f, Screen.width * 0.78f - 20f);
            float areaH = Mathf.Max(400f, Screen.height - 120f);

            int maxLayer = 0;
            foreach (var n in Nodes) if (n.Layer > maxLayer) maxLayer = n.Layer;

            // 坐标计算：X 按层均分，Y 按 LaneY
            var pos = new Vector2[Nodes.Count];
            for (int i = 0; i < Nodes.Count; i++)
            {
                var n = Nodes[i];
                float x = -areaW / 2f + 70f + n.Layer * (areaW - 160f) / Mathf.Max(1, maxLayer);
                float y = (n.LaneY - 0.5f) * (areaH - 140f);
                pos[i] = new Vector2(x, y);
            }

            // 先画连线（在节点底下）
            for (int i = 0; i < Nodes.Count; i++)
                foreach (var j in Nodes[i].Next)
                    if (j >= 0 && j < Nodes.Count)
                        DrawEdge(pos[i], pos[j]);

            // 再画节点
            for (int i = 0; i < Nodes.Count; i++)
            {
                var n = Nodes[i];
                DrawNode(i, pos[i], n);
            }

            DrawDetail();
        }

        private static void DrawEdge(Vector2 a, Vector2 b)
        {
            // 细矩形连线：中点定位 + 旋转。Unity UI Image 支持 rotation。
            var go = Box(_mapArea, "edge", ColEdge);
            var rt = go;
            float dx = b.x - a.x, dy = b.y - a.y;
            float len = Mathf.Sqrt(dx * dx + dy * dy);
            float angle = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.sizeDelta = new Vector2(len, 3f);
            rt.anchoredPosition = new Vector2(a.x, a.y);
            rt.localRotation = Quaternion.Euler(0f, 0f, angle);
        }

        private static void DrawNode(int index, Vector2 pos, DemoNode n)
        {
            Color col;
            string icon;
            switch (n.Type)
            {
                case NT.Elite: col = ColElite; icon = "精"; break;
                case NT.Fire: col = ColFire; icon = "火"; break;
                case NT.Chest: col = ColChest; icon = "箱"; break;
                case NT.Event: col = ColEvent; icon = "？"; break;
                case NT.Boss: col = ColBoss; icon = "Boss"; break;
                default: col = ColBattle; icon = "战"; break;
            }

            var go = Box(_mapArea, "node" + index, col);
            var rt = go;
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            bool big = n.Type == NT.Boss;
            rt.sizeDelta = new Vector2(big ? 120f : 76f, big ? 120f : 76f);
            rt.anchoredPosition = pos;
            // 圆形感：UI 没有现成圆角，用 Outline 描边假装
            Outline(go.gameObject);

            var img = go.GetComponent<Image>();
            img.raycastTarget = true;
            var btn = go.gameObject.AddComponent<Button>();
            btn.targetGraphic = img;
            int idx = index;
            var cb = Callback(() => { _selected = idx; RedrawDetail(); }, "node");
            if (cb != null) btn.onClick.AddListener(cb);

            Text(go.transform, icon, big ? 30f : 26f, TextAlignmentOptions.Center,
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(rt.sizeDelta.x - 6f, rt.sizeDelta.y - 6f),
                big ? ColBg : ColBg);

            if (_selected == index)
            {
                var ring = Box(go.transform, "ring", ColBrown);
                var rrt = ring;
                rrt.anchorMin = Vector2.zero;
                rrt.anchorMax = Vector2.one;
                rrt.offsetMin = new Vector2(-5f, -5f);
                rrt.offsetMax = new Vector2(5f, 5f);
                ring.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
                Outline(ring.gameObject);
            }
        }

        private static void DrawDetail()
        {
            if (_detail == null) return;
            Text(_detail, "节点详情", 28, TextAlignmentOptions.Left,
                new Vector2(0f, 1f), new Vector2(20f, -44f), new Vector2(260f, 40f), ColBrownDark, AnchorSide.Left);

            if (_selected < 0 || _selected >= Nodes.Count)
            {
                Text(_detail, "点一个节点查看\n\n· 地形\n· 怪组\n· 节点类型奖励", 22,
                    TextAlignmentOptions.TopLeft, new Vector2(0f, 1f), new Vector2(20f, -90f),
                    new Vector2(280f, 300f), ColDim, AnchorSide.Left);
                return;
            }
            RedrawDetail();
        }

        private static void RedrawDetail()
        {
            // 详情区重建
            for (int i = _detail.childCount - 1; i >= 0; i--)
            {
                var c = _detail.GetChild(i);
                if (c == null) continue;
                c.SetParent(null, false);
                UnityEngine.Object.Destroy(c.gameObject);
            }

            Text(_detail, "节点详情", 28, TextAlignmentOptions.Left,
                new Vector2(0f, 1f), new Vector2(20f, -44f), new Vector2(260f, 40f), ColBrownDark, AnchorSide.Left);

            if (_selected < 0 || _selected >= Nodes.Count) return;
            var n = Nodes[_selected];

            string typeName;
            switch (n.Type)
            {
                case NT.Elite: typeName = "精英战斗"; break;
                case NT.Fire: typeName = "火堆"; break;
                case NT.Chest: typeName = "宝箱"; break;
                case NT.Event: typeName = "？？？"; break;
                case NT.Boss: typeName = "Boss 战"; break;
                default: typeName = "普通战斗"; break;
            }

            string body =
                "类型：" + typeName + "\n\n" +
                "地形：" + n.Scene + "\n\n" +
                "怪组：" + n.Groups + "\n\n" +
                (string.IsNullOrEmpty(n.Extra) ? "" : n.Extra + "\n\n") +
                "（演示数据，验证用）";

            Text(_detail, body, 22, TextAlignmentOptions.TopLeft,
                new Vector2(0f, 1f), new Vector2(20f, -90f), new Vector2(280f, 420f), ColText, AnchorSide.Left);

            if (n.Type == NT.Battle || n.Type == NT.Elite || n.Type == NT.Boss)
            {
                var go = Box(_detail, "enter", ColBrown);
                var rt = go;
                rt.anchorMin = new Vector2(0.5f, 0f);
                rt.anchorMax = new Vector2(0.5f, 0f);
                rt.pivot = new Vector2(0.5f, 0f);
                rt.sizeDelta = new Vector2(220f, 56f);
                rt.anchoredPosition = new Vector2(0f, 30f);
                var img = go.GetComponent<Image>();
                img.raycastTarget = true;
                var btn = go.gameObject.AddComponent<Button>();
                btn.targetGraphic = img;
                Text(go.transform, "进入（演示）", 24, TextAlignmentOptions.Center,
                    new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(210f, 50f), ColBg);
            }
        }

        // ================= 组件工厂（与 CampfireUi 同款，独立一份避免耦合） =================

        private enum AnchorSide { Center, Left, Right }

        private static UnityEngine.Events.UnityAction Callback(Action a, string tag)
        {
            try { return DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(new System.Action(a)); }
            catch { return null; }
        }

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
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

        private static void Outline(GameObject go)
        {
            try
            {
                var o = go.AddComponent<Outline>();
                o.effectColor = ColLine;
                o.effectDistance = new Vector2(1.5f, -1.5f);
            }
            catch { }
        }

        private static TextMeshProUGUI Text(Transform parent, string text, float size, TextAlignmentOptions align,
                                            Vector2 anchor, Vector2 pos, Vector2 area, Color col,
                                            AnchorSide side = AnchorSide.Center)
        {
            var go = new GameObject("text");
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchor;
            rt.anchorMax = anchor;
            rt.pivot = new Vector2(side == AnchorSide.Left ? 0f : side == AnchorSide.Right ? 1f : 0.5f,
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
    }
}
