using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Skin = Wander.CampfireUi;

namespace Wander
{
    internal static partial class ExpeditionMap
    {
        // 撤离选卡界面：从本次远征背包里挑要带回仓库的植物。
        // 仓库上限 432，最多只能带走 (432 - 仓库现有数量) 张；多出的留在背包里作废。
        static RectTransform extractView;
        static readonly List<WanderCard> extractLoot = new List<WanderCard>();
        static readonly HashSet<int> extractPicked = new HashSet<int>();
        static List<string> extractWarehouseSnapshot;
        static int extractPage, extractLimit;

        const int ExtractPageSize = 48;   // 12 列 × 4 行

        static TMPro.TextMeshProUGUI ExtractLabel(float x, float y, float size, string text)
        {
            var label = Label(extractView, x, y, size, text);
            label.color = Skin.ColText;
            return label;
        }

        static void ExtractButton(float x, float y, float width, string text, bool enabled, Action handler, bool active = false)
        {
            var owner = extractView;
            var bg = Box(owner, x, y, width, 54, !enabled ? new Color32(192, 190, 183, 255) : active ? Skin.ColBrown : Skin.ColBox);
            var t = Label(bg.transform, 0, 0, 24, text);
            t.rectTransform.sizeDelta = new Vector2(width - 6, 54);
            t.color = !enabled ? new Color32(103, 101, 96, 255) : active ? Skin.ColBox : Skin.ColBrownDark;
            if (!enabled) return;
            Click(bg, () => { if (owner == extractView) handler(); });
        }

        static void OpenExtractUi()
        {
            try
            {
                extractLoot.Clear();
                extractLoot.AddRange(WanderBag.Cards.Where(c => !c.Initial && c.Durability > 0));
                var data = GardenSave.Read();
                extractWarehouseSnapshot = new List<string>(data.Warehouse);
                extractLimit = Math.Max(0, GardenSave.Capacity - data.Warehouse.Count);
                extractPicked.Clear();
                for (int i = 0; i < extractLoot.Count && i < extractLimit; i++) extractPicked.Add(i);
                extractPage = 0;
                DrawExtract();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[撤离] " + e);
                Splash.Show("撤离异常：" + e.Message);
            }
        }

        static void DestroyExtractView()
        {
            if (extractView == null) return;
            extractView.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(extractView.gameObject);
            extractView = null;
        }

        static void CloseExtract()
        {
            DestroyExtractView();
            extractLoot.Clear();
            extractPicked.Clear();
            extractWarehouseSnapshot = null;
            extractPage = 0;
            if (map != null && root != null) Refresh();
        }

        static void ToggleExtract(int index)
        {
            if (!extractPicked.Remove(index))
            {
                if (extractPicked.Count >= extractLimit)
                {
                    Splash.Show(extractLimit <= 0 ? "仓库已满，不能再带植物" : $"仓库最多还能带 {extractLimit} 张");
                    return;
                }
                extractPicked.Add(index);
            }
            DrawExtract();
        }

        static void DrawExtract()
        {
            if (map == null || layout == null) return;
            DestroyExtractView();
            Skin.CaptureFont();
            var bounds = root.rect;
            extractView = Box(layout, 0, 0, bounds.width / layout.localScale.x, bounds.height / layout.localScale.y, Skin.ColBg).rectTransform;
            // 框上部对齐原火堆按钮行（y=355），底边与左下方按钮底边齐平。
            Skin.Outline(Box(extractView, 0, -38, 1640, 786, Skin.ColPanel).gameObject);

            var title = ExtractLabel(-627, 462, 37, "要带走的植物");
            title.rectTransform.sizeDelta = new Vector2(626, 80);
            var sub = ExtractLabel(-627, 410, 22, $"仓库 {(extractWarehouseSnapshot != null ? extractWarehouseSnapshot.Count : 0)} / {GardenSave.Capacity}   ·   最多带走 {extractLimit} 张");
            sub.rectTransform.sizeDelta = new Vector2(626, 50);
            sub.color = Skin.ColTextDim;

            int pages = Math.Max(1, (extractLoot.Count + ExtractPageSize - 1) / ExtractPageSize);
            extractPage = Mathf.Clamp(extractPage, 0, pages - 1);
            var info = ExtractLabel(0, 320, 24, $"已选 {extractPicked.Count} 张   ·   共 {extractLoot.Count} 张   {extractPage + 1}/{pages} 页");
            info.rectTransform.sizeDelta = new Vector2(900, 40);
            if (extractPicked.Count >= extractLimit) info.color = new Color32(180, 60, 40, 255);
            else info.color = Skin.ColTextDim;

            for (int slot = 0; slot < ExtractPageSize; slot++)
            {
                int index = extractPage * ExtractPageSize + slot;
                if (index >= extractLoot.Count) break;
                var card = extractLoot[index];
                bool picked = extractPicked.Contains(index);
                float x = -748 + slot % 12 * 136, y = 210 - slot / 12 * 160;
                Skin.CardTile(extractView, x, y, card.Type, $"{card.Durability}/{card.MaxDurability}", picked,
                    () => ToggleExtract(index), $"{card.Durability}/{card.MaxDurability}");
                var holder = extractView.GetChild(extractView.childCount - 1);
                if (!picked)
                {
                    var veil = Box(holder, 0, 0, 120, 148, new Color(.2f, .2f, .2f, .38f));
                    veil.raycastTarget = false;
                }
                var flag = Box(holder, 0, 58, 116, 26, picked ? new Color32(78, 132, 43, 240) : new Color32(120, 84, 60, 230));
                flag.raycastTarget = false;
                var flagText = Label(flag.transform, 0, 0, 17, picked ? "带走" : "留下");
                flagText.rectTransform.sizeDelta = new Vector2(112, 24);
                flagText.color = Color.white;
            }

            if (extractLoot.Count == 0)
            {
                var empty = ExtractLabel(0, 20, 26, "本次没有可带出的植物");
                empty.rectTransform.sizeDelta = new Vector2(900, 60);
                empty.color = Skin.ColTextDim;
            }

            // 翻页居中；底部一排（返回/上一页/下一页）同一基线。
            ExtractButton(-110, -392, 180, "上一页", extractPage > 0, () => { extractPage--; DrawExtract(); });
            ExtractButton(110, -392, 180, "下一页", extractPage + 1 < pages, () => { extractPage++; DrawExtract(); });
            ExtractButton(-627, -392, 220, "返回", true, CloseExtract);
            ExtractButton(683, 447, 238, "撤 离", true, ConfirmExtract, true);
        }

        static void ConfirmExtract()
        {
            try
            {
                var data = GardenSave.Read();
                if (extractWarehouseSnapshot == null || !data.Warehouse.SequenceEqual(extractWarehouseSnapshot))
                {
                    Splash.Show("仓库已变化，请重新撤离");
                    CloseExtract();
                    return;
                }
                int limit = Math.Max(0, GardenSave.Capacity - data.Warehouse.Count);
                if (extractPicked.Count > limit)
                {
                    Splash.Show($"仓库空位不足，最多带 {limit} 张");
                    return;
                }
                var kept = new List<string>();
                foreach (int i in extractPicked.OrderBy(n => n)) kept.Add(extractLoot[i].ToLine());
                if (data.Warehouse.Count + kept.Count > GardenSave.Capacity)
                    throw new InvalidOperationException("仓库超限");
                data.Warehouse.AddRange(kept);
                data.Pack.Clear();
                data.Write();
                bool taught=GuideStep>0;
                int brought = kept.Count, left = extractLoot.Count - brought;
                End();
                OpenHome();
                if(taught) GuideComplete(brought,left);
                else Splash.Show(left > 0 ? $"撤离成功，入库 {brought} 张，留下 {left} 张" : $"撤离成功，入库 {brought} 张植物");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[撤离] " + e);
                Splash.Show("撤离异常：" + e.Message);
            }
        }
    }
}
