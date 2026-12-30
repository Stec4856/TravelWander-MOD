using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using C = Wander.ExpeditionCamp;
using Skin = Wander.CampfireUi;

namespace Wander
{
    [HarmonyPatch(typeof(Almanac),"Awake")]
    public static class CampAlmanacOpened
    {
        static void Postfix(Almanac __instance) => ExpeditionMap.TrackCampAlmanac(__instance);
    }

    internal static partial class ExpeditionMap
    {
        static RectTransform campView;
        static int campPage, mode;
        static WanderCard first,second;
        static readonly List<WanderCard> found=new List<WanderCard>();
        static string message;
        static C Fire => map?.Camp;
        static bool reading, bookClosed;
        static Almanac book;
        static TMPro.TextMeshProUGUI CampLabel(float x,float y,float size,string text)
        {
            var label=Label(campView,x,y,size,text);
            label.color=Skin.ColText;
            return label;
        }
        static void StartCamp()
        {
            scroll.StopMovement();campPage=mode=0;first=second=null;found.Clear();
            message="选择营地行动，剩余亮度可用于休息。";
            DrawCamp();
        }
        static void DestroyCampView()
        {
            if(campView==null) return;
            campView.gameObject.SetActive(false);UnityEngine.Object.Destroy(campView.gameObject);campView=null;
        }
        static void CampButton(float x,float y,float width,string text,bool enabled,Action handler,bool active=false)
        {
            var owner=campView;
            if(PreviewCamp) enabled=GuideStep<25 && y==355 && text.StartsWith(campNames[GuideStep-20]);
            var bg=Box(owner,x,y,width,54,!enabled?new Color32(192,190,183,255):active?Skin.ColBrown:Skin.ColBox);
            var t=Label(bg.transform,0,0,24,text);t.rectTransform.sizeDelta=new Vector2(width-6,54);
            t.color=!enabled?new Color32(103,101,96,255):active?Skin.ColBox:Skin.ColBrownDark;
            if(!enabled) return;
            if(PreviewCamp) campFocus=bg.rectTransform;
            Click(bg,()=>{if(owner==campView && Fire!=null && !reading) handler();});
        }
        static bool Repairable(WanderCard c) => c!=null && c.Durability<5 && WanderBag.Cards.Contains(c);
        static void CardView(float x,float y,WanderCard c,Action select=null,bool dim=false)
        {
            bool picked=c==first || c==second;
            var owner=campView;
            string durability=$"{c.Durability}/{c.MaxDurability}";
            Skin.CardTile(owner,x,y,c.Type,durability,picked,null,durability);
            var holder=owner.GetChild(owner.childCount-1);
            foreach(var col in holder.GetComponentsInChildren<Collider2D>(true)) col.enabled=false;
            var veil=Box(holder,0,0,122,150,dim?new Color(.48f,.46f,.41f,.48f):Color.clear);
            if(!PreviewCamp && select!=null && !dim) Click(veil,()=>{if(owner==campView && !reading && Fire!=null) select();});
        }
        static void Choose(WanderCard card)
        {
            if(mode==C.Repair) first=first==card?null:card;
            else if(mode==C.Fuse) {
                if(first==card) {first=second;second=null;}
                else if(second==card) second=null;
                else if(first==null) first=card;
                else second=card;
            }
            DrawCamp();
        }
        static void Pane(int action)
        {
            if(!PreviewCamp && !Fire.Can(action)) return;
            if(action==C.Reinforce){
                try {stock=GardenSave.Read();stockPage=0;reinforcements.Clear();}
                catch(Exception e){Splash.Show("仓库读取失败："+e.Message);return;}
            }
            if(PreviewCamp) GuideStep++;
            first=second=null;mode=action;message="";DrawCamp();
        }
        static void DrawCamp()
        {
            if(Fire==null || layout==null) return;
            DestroyCampView();
            Skin.CaptureFont();
            // 设计区沿用地图坐标，底色填满宽屏左右留边。
            var bounds=root.rect;
            campView=Box(layout,0,0,bounds.width/layout.localScale.x,bounds.height/layout.localScale.y,Skin.ColBg).rectTransform;
            Skin.Outline(Box(campView,-485,-75,646,770,Skin.ColPanel).gameObject);
            Skin.Outline(Box(campView,331,-75,946,770,Skin.ColPanel).gameObject);
            Box(campView,0,397,1620,2,Skin.ColLine);
            Box(campView,0,316,1620,2,Skin.ColLine);
            Box(campView,0,-494,1670,50,Skin.ColFooter);
            CampLabel(-627,462,37,"旅 行 火 堆");
            CampLabel(-627,418,21,$"第 {map.Day} 天   ·   热度 {Fire.Heat}").color=Skin.ColTextDim;
            CampLabel(-190,460,27,$"亮度   {Fire.Light} / 12");
            for(int i=0;i<12;i++) Box(campView,-355+i*30,423,25,12,i<Fire.Light?Skin.ColGold:Skin.ColLine);
            CampLabel(320,449,26,$"体力   {map.Energy} / 40");
            var foot=CampLabel(0,-494,20,$"休息将耗尽剩余亮度，恢复 {Fire.Recovery(map.Energy)} 点体力并进入下一天。离开后火堆熄灭。");
            foot.rectTransform.sizeDelta=new Vector2(1580,44);
            CampButton(683,447,238,"图鉴",true,OpenCampAlmanac);
            CampButton(683,355,238,$"休息   +{Fire.Recovery(map.Energy)} 体力",true,FinishCamp,true);
            CampButton(-686,355,235,"融合  2",Fire.Can(C.Fuse) && BagCount>=2,()=>Pane(C.Fuse),mode==C.Fuse);
            CampButton(-421,355,235,"修复  3",Fire.Can(C.Repair) && WanderBag.Cards.Exists(Repairable),()=>Pane(C.Repair),mode==C.Repair);
            CampButton(-156,355,235,Fire.Scouted?"侦查  已使用":"侦查  4",Fire.Can(C.Scout),()=>Pane(C.Scout),mode==C.Scout);
            CampButton(109,355,235,"增援  6",Fire.Can(C.Reinforce),()=>Pane(C.Reinforce),mode==C.Reinforce);
            CampButton(374,355,235,"探索  8",Fire.Can(C.Explore),()=>Pane(C.Explore),mode==C.Explore);
            const int pageSize=16;
            int pages=Math.Max(1,(BagCount+pageSize-1)/pageSize);
            campPage=Math.Min(campPage,pages-1);
            CampLabel(-721,273,28,"背包");
            CampLabel(-333,273,21,$"共 {BagCount} 张　{campPage+1}/{pages} 页").color=Skin.ColTextDim;
            for(int i=0;i<pageSize && i+campPage*pageSize<BagCount;i++) {
                var card=WanderBag.Cards[i+campPage*pageSize];
                CardView(-683+i%4*132,163-i/4*160,card,mode==C.Fuse || mode==C.Repair?(Action)(()=>Choose(card)):null,mode==C.Repair && !Repairable(card));
            }
            if(pages>1) {
                CampButton(-574,-421,160,"上一页",campPage>0,()=>{campPage--;DrawCamp();});
                CampButton(-396,-421,160,"下一页",campPage+1<pages,()=>{campPage++;DrawCamp();});
            }
            DrawCampAction(); GuideCamp();
        }
        static void Hint(float y,string text,float size=25)
        {
            var line=CampLabel(331,y,size,text);line.rectTransform.sizeDelta=new Vector2(898,112);
        }
        static void DrawCampAction()
        {
            if(mode==C.Fuse) {
                Hint(252,"选择两张材料   ·   紫色和金色产物需要热度 4 以上");
                if(first!=null) CardView(205,105,first); else Skin.EmptySlot(campView,205,105,"材料 1");
                if(second!=null) CardView(457,105,second); else Skin.EmptySlot(campView,457,105,"材料 2");
                CampLabel(331,-18,32,"↓");
                PlantType result=PlantType.Nothing;
                bool recipe=first!=null && second!=null && CampfireRoom.TryRecipe(first.Type,second.Type,out result);
                int q=recipe?PlantTraits.Quality(result):-1;
                bool allowed=recipe && Fire.Allowed(q);
                if(recipe) {
                    CampfireRoom.FuseStats(first,second,out int dur,out int max);
                    CardView(331,-145,new WanderCard{Type=result,Durability=dur,MaxDurability=max});
                }
                else Skin.EmptySlot(campView,331,-145,"结果预览");
                Hint(-301,second==null?"点击左侧卡牌选择或取消材料":!recipe?"未找到融合配方":q==5?"红卡不能通过融合获得":q<0?"产物未登记品质":!allowed?"当前火堆热度不足":"确认后消耗两张材料");
                CampButton(225,-401,214,"确认融合  2",allowed && Fire.Can(C.Fuse),FuseAtCamp,true);
                CampButton(450,-401,136,"清空",first!=null || second!=null,()=>Pane(C.Fuse));
            } else if(mode==C.Repair) {
                Hint(211,"修复   ·   选择一张植物，提升并恢复至 5/5");
                if(first!=null) CardView(331,5,first); else Skin.EmptySlot(campView,331,5,"选择植物");
                Hint(-172,first==null?"满耐久植物不可选择":$"{first.Durability}/{first.MaxDurability}  →  5/5");
                CampButton(225,-401,214,"确认修复  3",Repairable(first) && Fire.Can(C.Repair),RepairAtCamp,true);
                CampButton(450,-401,136,"清空",first!=null,()=>Pane(C.Repair));
            } else if(mode==C.Scout) {
                Hint(86,"侦查周边");Hint(-13,"揭示以火堆为中心的 7 × 7 区域，不清除战斗。\n每座火堆只能使用一次。");
                CampButton(331,-190,300,"确认侦查  4",Fire.Can(C.Scout),()=>{
                    if(!map.ScoutCamp()) return;
                    mode=0;message="侦查完成，已更新地图情报。";DrawCamp();
                },true);
            } else if(mode==C.Reinforce) {
                DrawReinforce();
            } else if(mode==C.Explore) {
                Hint(55,$"探索热度 {Fire.Heat} 区域");Hint(-35,"获得 12 张随机植物，耐久均为 1/1。");
                CampButton(331,-205,300,"确认探索  8",Fire.Can(C.Explore),ExploreCamp,true);
            } else if(found.Count>0) {
                Hint(235,"探索收获   ·   已加入背包");
                for(int i=0;i<found.Count;i++) CardView(-44+i%6*150,62-i/6*214,found[i]);
                Hint(-365,message,22);
            } else {
                Hint(180,message,26);
                Hint(36,"融合、修复可重复使用，侦查每堆一次。\n探索可获得 12 张 1/1 植物。");
                Hint(-110,$"增援预算  {Fire.ReinforcementPoints} 点   ·   从植物仓库调入背包");
                Hint(-270,"休息消耗所有剩余亮度，每点恢复 10% 最大体力。\n离开后火堆熄灭，进入下一天。");
            }
        }
        static GardenSave stock;
        static int stockPage;
        static readonly List<int> reinforcements=new List<int>();
        static void DrawReinforce(){
            int pages=Math.Max(1,(stock.Warehouse.Count+17)/18);
            int cost=stock.SupportCost(reinforcements,GardenSave.Capacity);
            bool valid=cost>0 && cost<=Fire.ReinforcementPoints && Fire.Can(C.Reinforce);
            CampLabel(92,268,26,$"植物仓库   {stockPage+1}/{pages}");
            var total=CampLabel(526,268,24,$"已选 {reinforcements.Count} 张   战备 {cost}/{Fire.ReinforcementPoints}");
            if(cost>Fire.ReinforcementPoints)total.color=new Color32(188,48,32,255);
            if(stock.Warehouse.Count==0)Hint(-20,"仓库暂无植物，可在大花园商店购买。");
            for(int i=0;i<18;i++){
                int index=stockPage*18+i;if(index>=stock.Warehouse.Count)break;
                var card=WanderCard.Parse(stock.Warehouse[index]);int price=GardenSave.Price(card.Type);
                bool picked=reinforcements.Contains(index),reserved=stock.Support.Contains(index);
                bool blocked=reserved || price<=0 || card.Durability<=0;
                float x=-44+i%6*150,y=153-i/6*186;
                CardView(x,y,card,()=>{
                    if(!reinforcements.Remove(index))reinforcements.Add(index);
                    DrawCamp();
                },blocked);
                var strip=Box(campView,x,y-89,122,26,picked?leaf:ink);
                strip.raycastTarget=false;
                GardenText(strip.transform,0,0,118,18,reserved?"支援预留":blocked?"不可用":(picked?"已选 ":"战备 ")+price);
            }
            CampButton(-30,-407,141,"上一页",stockPage>0,()=>{stockPage--;DrawCamp();});
            CampButton(128,-407,141,"下一页",stockPage+1<pages,()=>{stockPage++;DrawCamp();});
            CampButton(313,-407,144,"清空",reinforcements.Count>0,()=>{reinforcements.Clear();DrawCamp();});
            CampButton(607,-407,320,cost>Fire.ReinforcementPoints?"战备超额":"确认增援  6",valid,ConfirmReinforce,true);
        }
        static void ConfirmReinforce(){
            if(mode!=C.Reinforce || !Fire.Can(C.Reinforce))return;
            int cost;
            try {
                var data=GardenSave.Read();
                if(!data.Warehouse.SequenceEqual(stock.Warehouse) || !data.Support.SequenceEqual(stock.Support)){
                    Pane(C.Reinforce);Splash.Show("仓库已变化，请重新选择");return;
                }
                cost=WanderBag.Reinforce(data,reinforcements,Fire.ReinforcementPoints);
            } catch(Exception e){Plugin.Log.LogError("[火堆增援] "+e);Splash.Show("增援失败，未扣亮度");return;}
            Fire.Spend(C.Reinforce);
            int count=reinforcements.Count;reinforcements.Clear();stock=null;found.Clear();
            campPage=(BagCount-1)/16;
            CompleteAction($"增援完成，已调入 {count} 张植物，消耗 {cost} 战备。");
        }
        static void CompleteAction(string summary)
        {
            first=second=null;mode=0;message=summary;WanderBag.Commit();
            if(WanderBag.Dirty) message="保存失败，休息时重试。";
            DrawCamp();
        }
        static void FuseAtCamp()
        {
            if(first==null || second==null || first==second || !WanderBag.Cards.Contains(first) || !WanderBag.Cards.Contains(second)) return;
            if(!CampfireRoom.TryRecipe(first.Type,second.Type,out var t) || !Fire.Allowed(PlantTraits.Quality(t)) || !Fire.Spend(C.Fuse)) return;
            CampfireRoom.DoFuse(first,second,t);found.Clear();CompleteAction("融合完成："+CampfireUi.NameOf(t));
        }
        static void RepairAtCamp()
        {
            if(!Repairable(first) || !Fire.Spend(C.Repair)) return;
            first.Durability=first.MaxDurability=5;WanderBag.Dirty=true;
            CompleteAction("修复完成："+CampfireUi.NameOf(first.Type)+"  5/5");
        }
        static void ExploreCamp()
        {
            if(!Fire.Can(C.Explore)) return;
            var batch=new PlantType[12];
            for(int i=0;i<batch.Length;i++) {
                batch[i]=PlantTraits.RollDrop(Fire.Heat,0);
                if(batch[i]==PlantType.Nothing) {mode=0;message="掉落池为空，未扣亮度。";DrawCamp();return;}
            }
            if(!Fire.Spend(C.Explore)) return;
            found.Clear();foreach(var t in batch) found.Add(WanderBag.AddCard(t,1,1));
            CompleteAction("探索完成");
        }
        static void FinishCamp()
        {
            WanderBag.Commit();if(WanderBag.Dirty) {mode=0;message="保存失败，请再点休息。";DrawCamp();return;}
            map.Rest();if(GuideStep>0) GuideStep=27;DestroyCampView();found.Clear();first=second=null;Select(map.Position);
            ExpeditionSave.Save();   // 火堆后检查点
            Plugin.Log.LogInfo($"[远征火堆] 已离开，第{map.Day}天，体力{map.Energy}，胜场{map.BattlesCompleted}");
        }
        static void OpenCampAlmanac()
        {
            reading=true;bookClosed=false;book=null;
            Hide();
            try {UIMgr.EnterAlmanac();}
            catch(Exception e) {Plugin.Log.LogError("[远征火堆] 图鉴打开失败："+e);bookClosed=true;}
        }
        static void ResetCampState()
        {
            reading=bookClosed=false;book=null;found.Clear();first=second=null;mode=campPage=0;
        }
        internal static void TrackCampAlmanac(Almanac a) {if(reading) book=a;}
        internal static void BookPopped(BaseMenu m) {if(reading && book!=null && m==book) bookClosed=true;}
        internal static void CheckCampAlmanac()
        {
            if(!reading || (!bookClosed && (ReferenceEquals(book,null) || book!=null))) return;
            reading=false;book=null;bookClosed=false;
            if(Fire==null) return;
            try {Show();DrawCamp();} catch(Exception e) {Plugin.Log.LogError("[远征火堆] 图鉴返回失败："+e);}
        }
    }
}
