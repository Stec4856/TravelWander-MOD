// GardenUi.cs —— 旅行：流浪 / 大花园界面（ExpeditionMap 的一部分）
// 职责：绘制商店与仓库，接收购买、出售操作；交易和存档交给 GardenSave。
// 内容地图：
//   · GardenText / Plank / GardenButton：文字、木牌和按钮。
//   · DrawGarden：绘制花园页面，交易后重新读取数据并刷新。
//   · DrawWarehouse：仓库格子；锁定模式点卡上锁，一键出售白/绿卡带二次确认。
//   · UpdateStoreClock：由正式地图的每帧更新驱动商店倒计时。
// 耐久来源：商店预览用 ShopCardDurability，仓库用每张卡自己的当前值和上限。

using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
namespace Wander {
    internal static partial class ExpeditionMap {
        static RectTransform garden;
        static bool quickSale;
        static bool lockMode;
        static int shelf;
        static readonly Color ink=new Color32(58,37,26,255), wood=new Color32(130,78,43,255),leaf=new Color32(78,132,43,255);
        static TextMeshProUGUI GardenText(Transform p,float x,float y,float width,float size,string caption){
            var t=Label(p,x,y,size,caption);t.rectTransform.sizeDelta=new Vector2(width,size*2.6f);
            t.enableAutoSizing=true;t.fontSizeMin=size*.55f;t.fontSizeMax=size;t.fontStyle=FontStyles.Bold;return t;
        }
        static Image Plank(Transform p,float x,float y,float w,float h,Color color){
            var edge=Box(p,x,y-3,w+10,h+14,ink).transform;
            var face=Box(edge,0,3,w,h,color);
            Box(face.transform,0,h/2-4,w-4,6,new Color(1,.9f,.52f,.42f)).raycastTarget=false;
            Box(face.transform,0,4-h/2,w-4,7,new Color(.2f,.08f,0,.32f)).raycastTarget=false;
            foreach(int k in new[]{-1,1})Box(face.transform,k*(w/2-13),0,7,7,new Color32(231,181,94,255)).raycastTarget=false;
            return face;
        }
        static void GardenButton(Transform p,float x,float y,float w,float h,string caption,Action handler,bool green=false){
            var face=Plank(p,x,y,w,h,green?leaf:wood);
            GardenText(face.transform,0,0,w-42,Math.Min(36,h*.45f),caption);
            Click(face,()=>SafeGarden(handler));
        }
        static void SafeGarden(Action handler){
            try {handler();} catch(Exception ex){Plugin.Log.LogError("[大花园] "+ex);Splash.Show(ex.Message);}
        }
        static void Ask(string prompt,Action yes){
            var mask=Box(garden,0,0,5000,3000,new Color(0,0,0,.62f)).gameObject;
            var frame=Plank(mask.transform,0,0,790,315,wood).transform;
            GardenText(frame,0,61,735,32,prompt);
            void Close(){mask.SetActive(false);UnityEngine.Object.Destroy(mask);}
            GardenButton(frame,-160,-73,234,72,"取消",Close);
            GardenButton(frame,160,-73,234,72,"确定",()=>{Close();yes();},true);
        }
        static void LeaveGarden(){
            Hide();
            if(coveredMenu!=null)MenuEntry.EnsureUi(coveredMenu);
            coveredMenu=null;
            MenuEntry.RestoreUi();
        }
        internal static void OpenHome(){
            if(Plugin.Entering || returning || NodeMapDemo.IsOpen || InBattle)return;
            SafeGarden(()=>DrawGarden(0));
        }
        static void DrawGarden(int view){
            var data=GardenSave.Read();
            if(view==2){if(data.Stock.Length==0)data.Roll(false);data.Refill(DateTime.UtcNow.Ticks);}
            if(root!=null)Hide();
            try {
                var canvas=GameAPP.canvasUp;var bounds=canvas.GetComponent<RectTransform>().rect;
                var sample=UnityEngine.Object.FindObjectOfType<TextMeshProUGUI>();if(sample!=null)font=sample.font;
                root=Rect(canvas,"WanderGarden",0,0,bounds.width,bounds.height);root.SetAsLastSibling();
                root.gameObject.AddComponent<RawImage>().texture=Texture(10);
                garden=Rect(root,"Garden",0,0,1920,1080);
                float scale=Math.Min(bounds.width/1920f,bounds.height/1080f);garden.localScale=new Vector3(scale,scale,1);
                garden.gameObject.AddComponent<RawImage>().texture=Texture(12);
                if(view!=0) Box(garden,0,0,1920,1080,new Color(.09f,.16f,.04f,.72f));
                OwnsInput=true;Plugin.ModalUiOpen=true;NativeUiLock.Lock();
                var title=Plank(garden,-692,471,440,82,wood);
                GardenText(title.transform,0,0,390,39,view==0?"旅行：流浪":view==1?"植物仓库":"流浪商店");
                var wallet=Plank(garden,534,471,424,80,ink);
                GardenText(wallet.transform,0,0,385,34,"金币："+TreasureData.treasureMoney).color=new Color32(255,219,83,255);
                GardenButton(garden,-801,-462,216,76,"返回",()=>{if(view==0){LeaveGarden();}else OpenHome();});
                if(view==1){DrawWarehouse(data);return;}
                if(view==2){DrawStore(data);return;}
                var sign=Plank(garden,0,272,504,109,wood);
                GardenText(sign.transform,0,0,450,60,"大 花 园");
                var banner=Plank(garden,0,167,392,68,ink);
                GardenText(banner.transform,0,0,340,32,"基地施工中").color=new Color32(255,205,48,255);
                GardenButton(garden,843,471,146,65,"重置",()=>Ask("清空本次远征、植物仓库和商店？\n神秘金币与原生进度不变。",()=>{
                    new GardenSave().Write();Hide();End();shelf=0;quickSale=false;lockMode=false;OpenHome();
                }));
                GardenButton(garden,-765,-338,285,91,"植物仓库",()=>{quickSale=false;lockMode=false;shelf=0;DrawGarden(1);});
                GardenButton(garden,-456,-338,244,91,"商店",()=>DrawGarden(2));
                GardenButton(garden,706,-187,400,85,GuideStep>0?"继续教程":"新手教程",OpenGuide);
                GardenButton(garden,706,-302,400,90,"支援队伍   "+data.Support.Count+"/12",()=>StartSupport(data));
                GardenButton(garden,706,-438,400,117,"开始流浪",()=>{
                    if(!MenuEntry.PrepareTeams()){Splash.Show("小队菜单未就绪");return;}
                    Hide();coveredMenu=null;
                    if(!MenuEntry.OpenExpeditionTeams())OpenHome();
                },true);
            } catch {Hide();throw;}
        }
        static void GardenCard(RectTransform tile,PlantType type,float w,float h,float y){
            var card=CampfireUi.TryEmbedNativeCard(tile,type,w,h,y);
            if(card!=null)foreach(var hit in card.GetComponentsInChildren<Collider2D>(true))hit.enabled=false;
        }
        static GardenSave storeClock;
        static TextMeshProUGUI remainingLabel,refreshLabel;
        static long displayedSeconds;
        static void UpdateStoreClock(){
            if(storeClock==null || remainingLabel==null || refreshLabel==null)return;
            long left=storeClock.SecondsLeft(DateTime.UtcNow.Ticks);
            if(left==displayedSeconds)return;
            displayedSeconds=left;
            refreshLabel.text=$"刷新商品   {storeClock.Refreshes}/3";
            remainingLabel.text=left==0?"刷新次数已满":$"距离下次刷新   {left/3600:00}:{left/60%60:00}:{left%60:00}";
            if(left==0)storeClock=null;
        }
        static void DrawStore(GardenSave data){
            for(int i=0;i<8;i++){
                int slot=i;float x=(i%4-1.5f)*389,y=202-i/4*404;
                var frame=Plank(garden,x,y,337,372,wood).transform;
                int id=data.Stock[i];if(id==-1){GardenText(frame,0,0,300,36,"已售出");continue;}
                var t=(PlantType)id;int price=GardenSave.Price(t);
                var tile=QualityTile(frame,0,63,186,212,t);GardenCard(tile,t,166,196,0);
                // 货架只保存植物类型，预览按购买时的满耐久显示。
                int full = GardenSave.ShopCardDurability;
                GardenText(frame, 0, -65, 301, 26, $"{CampfireUi.NameOf(t)}  {full}/{full}");
                var strip=Box(frame,-61,-133,171,60,ink);
                GardenText(strip.transform,0,0,165,23,"售价："+price).color=new Color32(255,225,127,255);
                GardenButton(frame,90,-133,106,60,"购买",()=>{
                    GardenSave.Read().Trade(true,slot,id.ToString());DrawGarden(2);
                },true);
            }
            var timer=Box(garden,213,-471,475,70,ink);
            remainingLabel=GardenText(timer.transform,0,0,458,30,"");
            var face=Plank(garden,682,-471,391,77,leaf);
            refreshLabel=GardenText(face.transform,0,0,349,34,"");
            Click(face,()=>SafeGarden(()=>{GardenSave.Read().Roll(true);DrawGarden(2);}));
            storeClock=data;displayedSeconds=-1;UpdateStoreClock();
        }
        static void DrawWarehouse(GardenSave data){
            GardenText(garden,-65,468,500,31,$"已存放  {data.Warehouse.Count} / 432");
            for(int i=0;i<72;i++){
                int index=shelf*72+i;float x=(i%12-5.5f)*150,y=333-i/12*134;
                if(index>=data.Warehouse.Count){Box(garden,x,y,139,125,new Color(.15f,.11f,.04f,.57f));continue;}
                string line=data.Warehouse[index];var card=WanderCard.Parse(line);var t=card.Type;
                var tile=QualityTile(garden,x,y,139,125,t);
                // 内框 123×109：左侧卡面，右侧名称、耐久，底栏独立显示售价。
                var portrait=Rect(tile,"Portrait",-32,14,56,77);
                GardenCard(portrait,t,56,77,0);
                var name=GardenText(tile,29,28,61,18,CampfireUi.NameOf(t));
                name.rectTransform.sizeDelta=new Vector2(61,46);name.color=ink;
                // 仓库显示每张卡实际保存的耐久，不使用商店预览值。
                var durability=GardenText(tile,29,-10,61,17,$"{card.Durability}/{card.MaxDurability}");
                durability.rectTransform.sizeDelta=new Vector2(61,24);durability.color=ink;
                int price=GardenSave.Price(t)/2;
                var strip=Box(tile,0,-40,123,29,ink);strip.raycastTarget=false;
                var sale=GardenText(strip.transform,0,0,119,18,$"售价：{price}");
                sale.rectTransform.sizeDelta=new Vector2(119,28);sale.color=new Color32(255,225,127,255);
                bool locked=data.Locks.Contains(index);
                if(locked){
                    var mark=Box(tile,-32,41,56,20,ink);mark.raycastTarget=false;
                    GardenText(mark.transform,0,0,52,13,"已锁定").color=new Color32(255,225,127,255);
                }
                if(lockMode){
                    // 锁定模式：点卡切换锁定状态，不触发任何出售。
                    Click(Box(tile,0,0,139,125,Color.clear),()=>SafeGarden(()=>{
                        var fresh=GardenSave.Read();
                        if(!fresh.Locks.Remove(index))fresh.Locks.Add(index);
                        fresh.Write();DrawGarden(1);
                    }));continue;
                }
                if(data.Support.Contains(index)){
                    var tag=Box(tile,29,-10,64,24,leaf);
                    GardenText(tag.transform,0,0,60,16,"支援中");
                    Click(Box(tile,0,0,139,125,Color.clear),()=>Splash.Show("请先在支援队伍中卸下这张卡"));continue;
                }
                Click(Box(tile,0,0,139,125,Color.clear),()=>SafeGarden(()=>{
                    if(GardenSave.Read().Locks.Contains(index)){Splash.Show("这张卡已锁定，无法出售");return;}
                    void Sell(){GardenSave.Read().Trade(false,index,line);DrawGarden(1);}
                    if(quickSale)Sell();else Ask($"出售「{CampfireUi.NameOf(t)}」？\n获得 {price} 金币",Sell);
                }));
            }
            // 底栏从左到右：返回(-801) / 锁定(-561) / 一键出售(-253，与快捷出售同规格 352×73) / 快捷出售(131) / 翻页。
            GardenButton(garden,-561,-462,200,73,"锁定："+(lockMode?"开":"关"),()=>{lockMode=!lockMode;if(lockMode)quickSale=false;DrawGarden(1);},lockMode);
            GardenButton(garden,-253,-462,352,73,"一键出售白卡绿卡",()=>{
                var fresh=GardenSave.Read();var picks=fresh.BulkPick();
                if(picks.Count==0){Splash.Show("没有可出售的白卡/绿卡");return;}
                int gold=picks.Sum(i=>GardenSave.Price(WanderCard.Parse(fresh.Warehouse[i]).Type)/2);
                // 一键出售固定弹二次确认，不受快捷出售开关影响。
                Ask($"一键出售全部白卡/绿卡？\n共 {picks.Count} 张，获得 {gold} 金币（锁定、支援中除外）",()=>{
                    int gained=GardenSave.Read().SellBulk(out int sold);
                    Splash.Show($"已出售 {sold} 张，获得 {gained} 金币");
                    DrawGarden(1);
                });
            },true);
            GardenButton(garden,131,-462,352,73,"快捷出售："+(quickSale?"开":"关"),()=>{quickSale=!quickSale;if(quickSale)lockMode=false;DrawGarden(1);},quickSale);
            GardenButton(garden,458,-462,200,73,"上一页",()=>{if(shelf>0){shelf--;DrawGarden(1);}});
            GardenText(garden,635,-462,122,30,$"{shelf+1}/6");
            GardenButton(garden,809,-462,200,73,"下一页",()=>{if(shelf<5){shelf++;DrawGarden(1);}});
        }
        static void Extract(){
            OpenExtractUi();
        }
    }
}
