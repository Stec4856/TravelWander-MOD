using System;
using UnityEngine;
namespace Wander {
    internal static partial class ExpeditionMap {
        internal static bool EnterCall {get;private set;}
        static long battleEpoch;
        static Board ownedBoard;
        internal static bool Returning => returning;
        internal static long Epoch => battleEpoch;
        internal static void AttachBoard(Board board){
            if(InBattle && !returning && board!=null && board==Board.Instance && ownedBoard==null)ownedBoard=board;
        }
        internal static bool OwnsBoard(Board board)=>InBattle && !returning && board!=null && board==ownedBoard && board==Board.Instance;
        static void RecycleBattle(string reason,bool exitBoard){
            ++battleEpoch;
            var old=ownedBoard;
            ownedBoard=null;
            if(returning && !InBattle){
                try {CoverNativeExit();}catch(Exception e){Plugin.Log.LogWarning("[远征] 回图预置失败："+e.Message);}
            }
            try {CloseRewards();}catch(Exception e){Plugin.Log.LogError("[远征] 清理结算异常 "+e);}
            try {
                if(exitBoard)Plugin.ExitBattleForRoom(reason);
                if(old!=null && old.gameObject!=null){
                    old.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(old.gameObject);
                }
            }catch(Exception e){Plugin.Log.LogError("[远征] 清理棋盘异常 "+e);}
            finally {
                battleSlots=null; BreachPending=false;
                Plugin.ClearExpeditionLevel();
                try {CampfireUi.HideBoard();}catch(Exception e){Plugin.Log.LogWarning(e.Message);}
                RestoreMenuBackground();
                Plugin.Log.LogInfo($"[远征] 已回收 {reason} 代次={battleEpoch} 编号={Plugin.CurrentLevelNumber}");
            }
        }
        // 原生退关分支会清空菜单栈并压入 ChallengeMenu（CustomLevel 的 BackToMenu/暂停退出都是这样）。
        // 直接回到地图时若把它留在栈底，之后进队伍页时 Push 只禁用一次，Garden 收起时的
        // NativeUiLock.Unlock 又会把它恢复为可交互，旧位置按钮就能穿透点击。这里把栈归一成 TreasureMainMenu。
        static void RestoreMenuBackground(){
            try {
                var mgr=GameAPP.UIManager;
                if(mgr==null)return;
                string removed="";
                for(int guard=0;guard<4;guard++){
                    var top=mgr.Peak();
                    if(top==null || top.Count==0)break;
                    TreasureMainMenu found=null;
                    foreach(var m in top){
                        if(m==null)continue;
                        var tm=m.TryCast<TreasureMainMenu>();
                        if(tm!=null){found=tm;break;}
                        if(removed.Length>0)removed+=",";
                        removed+=m.gameObject!=null?m.gameObject.name:"?";
                    }
                    if(found!=null){MenuEntry.EnsureUi(found);return;}
                    mgr.Pop();
                }
                var menu=mgr.Push(UIType.TreasureMainMenu,GameAPP.canvasUp,false).TryCast<TreasureMainMenu>();
                if(menu!=null)MenuEntry.EnsureUi(menu);
                Plugin.Log.LogInfo($"[远征] 退场菜单已归一：移除[{removed}]，重建 TreasureMainMenu");
            } catch(Exception e){Plugin.Log.LogWarning("[远征] 归一退场菜单失败："+e.Message);}
        }
        static RectTransform parked;
        static void ParkMap(){
            scroll.StopMovement();
            root.gameObject.SetActive(false);
            parked=root;root=null;
            NativeUiLock.Unlock();OwnsInput=false;Plugin.ModalUiOpen=false;
        }
        internal static void CoverNativeExit(){
            if(parked==null || !ReadyCanvas(GameAPP.canvasUp))return;
            if(parked.parent!=GameAPP.canvasUp)parked.SetParent(GameAPP.canvasUp,false);
            parked.SetAsLastSibling();
            parked.gameObject.SetActive(true);
        }
        static void DropParked(){
            if(parked!=null)UnityEngine.Object.Destroy(parked.gameObject);
            parked=null;ClearBossIcons();
        }
        // 原生栈仍按正常流程清理；在当前帧渲染之前把已存在的地图放回顶层。
        static void QueueMap(){
            pendingMapFrame=Time.frameCount+1;mapAttempts=0;
            if(map==null || InBattle || root!=null)return;
            try {
                var canvas=ReadyCanvas(GameAPP.canvasUp)?GameAPP.canvasUp:GameAPP.canvas;
                if(!ReadyCanvas(canvas))return;
                if(parked==null || layout==null || bag==null || frames[0]==null){
                    DropParked();Show(aboveMenu:true);
                }else{
                    root=parked;parked=null;
                    if(root.parent!=canvas)root.SetParent(canvas,false);
                    var bounds=canvas.GetComponent<RectTransform>().rect;
                    root.sizeDelta=bounds.size;
                    float scale=Math.Min(bounds.width/1670f,bounds.height/1040f);
                    layout.localScale=new Vector3(scale,scale,1);
                    root.SetAsLastSibling();leave=confirming=false;Select(map.Position);
                    Zoom(zoom,Vector2.zero,true);
                    root.gameObject.SetActive(true);
                    OwnsInput=true;Plugin.ModalUiOpen=true;NativeUiLock.Lock();
                }
                if(defeatNotice!=null)briefing.text=defeatNotice;
                mapAttempts=1;
                Plugin.Log.LogInfo($"[远征] 同帧接管 frame={Time.frameCount} 地块={map.Position}");
            }catch(Exception e){Plugin.Log.LogWarning("[远征] 即时回图失败，下一帧重建："+e.Message);Hide();}
        }
    }
    public partial class Plugin {
        static int expeditionNumber=19110;
        internal static int NextExpeditionNumber(){
            // 保持原有自定义关卡号段；地块热度只控制波表，不再充当关卡身份。
            expeditionNumber=expeditionNumber>=19210?19111:expeditionNumber+1;
            return expeditionNumber;
        }
        internal static void ClearExpeditionLevel(){
            InWanderRun=Entering=AllowVictory=LevelHandoffLogged=false;
            PendingNextChoice=AwaitBagClose=_advanced=_sawZombie=false;
            NativeChoice.Active=DropChoice.Active=false;
            NativeChoice.PendingIndex=NativeChoice.LastSelected=-1;
            DropChoice.PendingCard=PlantType.Nothing;
            SlotIdx.Clear();SlotBound.Clear();SlotCards.Clear();LibCards.Clear();
            CardSlotIndex.Clear();CardBinding.Clear();CoffeeDiscount.Clear();DropsToday=0;
            CurrentPlan=null;MapGroup="";InvalidateLevel();
        }
    }
}
