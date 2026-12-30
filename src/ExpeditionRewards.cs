using System;
using UnityEngine;
using UnityEngine.UI;
using Tile = Wander.ExpeditionGrid.Tile;

namespace Wander
{
    internal static partial class ExpeditionMap
    {
        static readonly System.Random lootRandom=new System.Random();
        static RectTransform rewardRoot;
        static PlantType[] rewards;
        static bool applied, busy;
        internal static bool RewardOpen => rewardRoot!=null;
        static readonly Color[] qualityColors={new Color32(229,224,198,255),new Color32(114,196,70,255),new Color32(65,164,218,255),new Color32(180,107,218,255),new Color32(242,178,40,255),new Color32(225,55,52,255)};

        static RectTransform QualityTile(Transform parent,float x,float y,float w,float h,PlantType type,bool selected=false)
        {
            int q=PlantTraits.Quality(type);
            Color fill=qualityColors[q>=0 && q<qualityColors.Length?q:0];
            Color edge=new Color(fill.r*.51f,fill.g*.51f,fill.b*.51f,1f);
            if(selected) Box(parent,x,y,w+6,h+6,new Color32(255,238,122,255)).raycastTarget=false;
            var frame=Box(parent,x,y,w,h,edge);
            return Box(frame.transform,0,0,w-16,h-16,fill).rectTransform;
        }
        static TMPro.TextMeshProUGUI CardText(Transform parent,float y,float size,string text)
        {
            var label=Label(parent,0,y,size,text);
            label.color=new Color32(36,26,23,255);
            return label;
        }
        static PrizeMgr battlePrize;
        static LevelResultMenu resultMenu;
        static PlantDamageMenu damageMenu;
        internal static bool ResultPending {get;private set;}
        internal static void ShowTrophy(Board board)
        {
            if(!OwnsBoard(board) || RewardOpen || battlePrize!=null) return;
            battlePrize=Lawnf.SetAward(board,Vector2.zero,false,false);
            if(battlePrize==null) throw new InvalidOperationException("未生成原生奖杯");
            board.over=true;
            if(GuideStep>0 && map.Target==173)Prompt("干得漂亮！点击奖杯宣告胜利。",null,null,420);
            Plugin.Log.LogInfo("[战利品] 已清场，等待点击原生奖杯");
        }
        internal static bool HandlePrize(PrizeMgr trophy)
        {
            if(!InBattle || battlePrize==null || trophy!=battlePrize) return true;
            if(ResultPending || busy || RewardOpen)return false;
            ResultPending=true;if(GuideStep>0)ClearGuide();
            try {
                trophy.isLand=true;
                trophy.isClicked=true;
                GameAPP.PlaySound(84);
                if(trophy.transform.childCount>1)trophy.transform.GetChild(1).gameObject.SetActive(true);
                trophy.StartCoroutine(trophy.MoveAndScaleObject());
            } catch(Exception e){Plugin.Log.LogError("[远征] 奖杯动画异常："+e);FinishPrize(trophy);}
            return false;
        }
        internal static bool FinishPrize(PrizeMgr trophy){
            if(!InBattle || battlePrize==null || trophy!=battlePrize)return true;
            if(!ResultPending || resultMenu!=null || RewardOpen)return false;
            try {
                var board=Board.Instance;
                board.boardStatistics.GameOver(GameResult.Victory);
                LevelResultMenu.boardStatistics=board.boardStatistics;
                resultMenu=GameAPP.UIManager.Push(UIType.LevelResultMenu,GameAPP.canvasUp,false).TryCast<LevelResultMenu>();
                resultMenu.damageReporter=board.damageReporter;
                trophy.gameObject.SetActive(false);
                BindSettlement(resultMenu);
                if(GuideStep>0 && map.Target==173)Prompt("点击左下方「结算」，也可以先看看植物的战斗表现。",null,null,425);
                Plugin.Log.LogInfo("[远征] 奖杯动画结束，展示原生战斗统计");
            } catch(Exception e){Plugin.Log.LogError("[远征] 统计页异常："+e);OpenLoot();}
            return false;
        }
        internal static void DamageReady(PlantDamageMenu menu){
            if(!ResultPending || !InBattle || resultMenu==null || menu.damageReporter?.Pointer!=resultMenu.damageReporter?.Pointer)return;
            damageMenu=menu;
            try {BindSettlement(menu);} catch(Exception e){Plugin.Log.LogError("[远征] 伤害统计按钮绑定失败："+e);}
        }
        static void BindSettlement(BaseMenu menu){
            var node=menu.transform.Find("Goback");
            if(node==null)throw new InvalidOperationException(menu.name+"/Goback 不存在");
            var button=node.GetComponent<UIButton>();
            var label=node.Find("text")?.GetComponent<TMPro.TextMeshProUGUI>();
            if(button==null || label==null)throw new InvalidOperationException(menu.name+"/Goback 缺少原生按钮或文字");
            var click=new UnityEngine.Events.UnityEvent();
            long epoch=battleEpoch;
            click.AddListener(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(new Action(()=>{if(epoch==battleEpoch && !returning && menu!=null)OpenLoot();})));
            button.clickEvent=click;
            label.text="结算";
            Plugin.Log.LogInfo("[远征] 已接管 "+menu.name+"/Goback");
        }
        static void OpenLoot(){
            if(!ResultPending || !InBattle || busy || RewardOpen)return;
            busy=true;
            RectTransform page=null;
            try {
                var canvas=GameAPP.canvasUp;
                var area=canvas.GetComponent<RectTransform>().rect;
                rewardRoot=Rect(canvas,"WanderRewards",0,0,area.width,area.height);
                rewardRoot.SetAsLastSibling();
                rewardRoot.gameObject.AddComponent<Image>().color=new Color(0,0,0,.25f);
                Plugin.ModalUiOpen=true;
                NativeUiLock.Lock();
                bool boss=map.Tiles[map.Target]==Tile.Boss, elite=map.Elite(map.Target);
                if(rewards==null) {
                    int bonus=ExpeditionLoot.Bonus(boss,elite);
                    var batch=new PlantType[ExpeditionLoot.Count(lootRandom,boss,elite)];
                    for(int i=0;i<batch.Length;i++) {
                        batch[i]=PlantTraits.RollDrop(map.Heat[map.Target],bonus,boss);
                        if(batch[i]==PlantType.Nothing) throw new InvalidOperationException("植物掉落池为空");
                    }
                    rewards=batch;
                }
                // 只取资源引用，不创建结果菜单的统计脚本、碰撞体或返回事件。
                var prefab=Resources.Load<GameObject>("ui/prefabs/levelresultmenu");
                var bg=prefab.transform.Find("Background").GetComponent<Image>();
                var original=prefab.transform.Find("Goback").GetComponent<Image>();
                var bounds=rewardRoot.rect;
                float scale=Math.Min(bounds.width/1920f,bounds.height/1080f);
                var background=Box(rewardRoot,0,0,bounds.width,bounds.height,Color.white);
                page=background.rectTransform;
                background.sprite=bg.sprite; background.type=bg.type;
                var sheet=Rect(page,"Loot",0,0,1920,1080);sheet.localScale=new Vector3(scale,scale,1);
                for(int i=0;i<rewards.Length;i++) {
                    var type=rewards[i];
                    var slot=QualityTile(sheet,ExpeditionLoot.X(i,rewards.Length),ExpeditionLoot.Y(i,rewards.Length),192,282,type);
                    var card=CampfireUi.TryEmbedNativeCard(slot,type,172,203,32);
                    if(card!=null) foreach(var hit in card.GetComponentsInChildren<Collider2D>(true)) hit.enabled=false;
                    var text=CardText(slot,-82,23,CampfireUi.NameOf(type));
                    text.rectTransform.sizeDelta=new Vector2(176,40);text.enableAutoSizing=true;text.fontSizeMin=12;text.fontSizeMax=23;
                    CardText(slot,-115,20,"耐久 1/1");
                }
                var button=Box(sheet,0,-382,375,90,Color.white);
                button.sprite=original.sprite;button.type=original.type;
                var caption=Label(button.transform,0,0,33,"返回");
                Click(button,()=>Collect(caption));
                if(GuideStep>0 && map.Target==173)Prompt("战利品与地块有关，热度越高，奖励通常越好。\n点击返回。成功撤离后，可把战利品带回仓库。",button.rectTransform,null,435);
                Plugin.Log.LogInfo($"[战利品] {map.Tiles[map.Target]} 数量={rewards.Length} 红权重={ExpeditionLoot.RedWeight(Plugin.Chapter+2,boss)}");
            } catch(Exception e) {
                HideRewardPanel();
                if(resultMenu==null && battlePrize!=null){ResultPending=false;battlePrize.isClicked=false;battlePrize.gameObject.SetActive(true);}
                Plugin.Log.LogError("[战利品] 打开奖励失败："+e);
            } finally {busy=false;}
        }
        static void Collect(TMPro.TextMeshProUGUI caption)
        {
            if(busy || !InBattle || !RewardOpen || rewards==null) return;
            busy=true;
            try {
                if(!applied) {
                    CardSettlement.SettleDurability(battleSlots);
                    foreach(var type in rewards) WanderBag.AddCard(type,1,1);
                    applied=true;
                }
                // 写盘失败只重试保存，不重复扣卡、发奖或重抽。
                WanderBag.Commit();
                if(WanderBag.Dirty) {caption.text="保存失败，点击重试";return;}
                Victory();
            } finally {busy=false;}
        }
        static void HideRewardPanel()
        {
            if(rewardRoot!=null) {
                rewardRoot.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(rewardRoot.gameObject);
                NativeUiLock.Unlock();Plugin.ModalUiOpen=false;
            }
            rewardRoot=null;
        }
        static void CloseRewards()
        {
            HideRewardPanel();
            ResultPending=false;
            var damage=damageMenu;var result=resultMenu;var prize=battlePrize;
            damageMenu=null;resultMenu=null;battlePrize=null;rewards=null;applied=false;
            void Detach(BaseMenu menu,bool force){
                if(menu==null)return;
                try {menu.transform.Find("Goback")?.GetComponent<UIButton>()?.clickEvent?.RemoveAllListeners();}
                catch(Exception e){Plugin.Log.LogWarning("[远征] 解绑统计按钮："+e.Message);}
                try {if(force || menu.gameObject.activeInHierarchy)menu.PopMenu();}
                catch(Exception e){Plugin.Log.LogWarning("[远征] 统计退栈："+e.Message);}
                if(menu!=null)menu.gameObject.SetActive(false);
            }
            Detach(damage,false);Detach(result,true);
            if(!ReferenceEquals(result,null))LevelResultMenu.boardStatistics=null;
            if(prize!=null){prize.gameObject.SetActive(false);UnityEngine.Object.Destroy(prize.gameObject);}
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(PrizeMgr), nameof(PrizeMgr.GoBack))]
    internal static class ExpeditionPrizeFinish {
        static bool Prefix(PrizeMgr __instance)=>ExpeditionMap.FinishPrize(__instance);
    }
    [HarmonyLib.HarmonyPatch(typeof(PlantDamageMenu), "Start")]
    internal static class ExpeditionDamageReady {
        static void Postfix(PlantDamageMenu __instance)=>ExpeditionMap.DamageReady(__instance);
    }
    [HarmonyLib.HarmonyPatch(typeof(PrizeMgr), nameof(PrizeMgr.Clicked))]
    internal static class ExpeditionPrizeClick
    {
        static bool Prefix(PrizeMgr __instance) => ExpeditionMap.HandlePrize(__instance);
    }
}
