using System;
using System.IO;
using System.Text.Json;
using UnityEngine;
using UnityEngine.UI;
using C= Wander.ExpeditionCamp;
namespace Wander {
 internal static partial class ExpeditionMap {
    // Only map checkpoints are serialized. Battle phases follow the live board.
    internal static int GuideStep;
    static RectTransform guideRoot,locateFocus,zoomFocus,campFocus;
    static readonly Image[] edges=new Image[4];
    static string guideKey;
    static float shownAt,battleUntil;
    static int guidePage;
    static readonly string[] campNames={"融合","修复","侦查","增援","探索"};
    static bool PreviewCamp=>GuideStep>=20 && GuideStep<=25;
    static int GuideTarget=>GuideStep switch {
        6=>189,8 or 10=>173,11 or 27=>157,12=>158,28 or 31=>156,33=>155,_=>-1};
    static int AfterGuideMove(int n)=>n switch {189=>7,157=>map.Day==1?12:28,158=>20,155=>34,_=>GuideStep};
    internal static void ResumeGuide(int step){
        GuideStep=step;
        if(step==0)return;
        if(map.Camp!=null)GuideStep=step>=26?26:20;
        else if(map.Position==205)GuideStep=step>=1 && step<=6?step:1;
        else if(map.Position==189)GuideStep=step==7?7:8;
        else if(map.Position==157)GuideStep=map.Day==1?12:28;
        else if(map.Position==158)GuideStep=27;
        else if(map.Position==173)GuideStep=11;
        else if(map.Position==156)GuideStep=step==33?33:32;
        else if(map.Position==155)GuideStep=34;
        else GuideStep=0;
        zoom=GuideStep>=4?1.5f:1f;
    }
    static T Template<T>(string resource){
        using var stream=typeof(ExpeditionMap).Assembly.GetManifestResourceStream(resource);
        if(stream==null)throw new IOException(resource);
        using var reader=new StreamReader(stream);
        return JsonSerializer.Deserialize<T>(reader.ReadToEnd());
    }
    static void OpenGuide(){
        if(GuideStep>0 && map!=null){ResumeGuide(GuideStep);Hide();Open(-1);return;}
        if(map!=null){Ask("开始教程会放弃当前远征，确定吗？",StartGuide);return;}
        StartGuide();
    }
    static void StartGuide(){
        try{
            var d=Template<ExpeditionSaveData>("TutorialMap.json");
            var grid=ExpeditionGrid.Restore(d);
            var deck=Template<ExpeditionCardData>("TutorialCards.json").Cards;
            if(deck.Count!=11 || deck.Exists(line=>WanderCard.Parse(line)==null))throw new FormatException("教学队伍无效");
            Hide();if(map!=null)End();
            Plugin.StartNewRun();DifficultyKit.Current=Difficulty.Easy;
            if(!WanderBag.LoadExpedition(deck))throw new FormatException("教学卡包加载失败");
            Restore(grid,d.TeamIndex);RestorePlans(d.Plans);ResumeGuide(1);
            Open(-1);ExpeditionSave.Save();
        }catch(Exception e){Plugin.Log.LogError("[教程] "+e);OpenHome();Splash.Show("教程启动失败："+e.Message);}
    }
    static void ClearGuide(){
        if(guideRoot!=null){guideRoot.gameObject.SetActive(false);UnityEngine.Object.Destroy(guideRoot.gameObject);}
        foreach(var edge in edges)if(edge!=null){edge.gameObject.SetActive(false);UnityEngine.Object.Destroy(edge.gameObject);}
        Array.Clear(edges,0,4);guideRoot=null;guideKey=null;
    }
    static void Prompt(string msg,RectTransform target=null,Action advance=null,float y=390){
        if(guideKey==msg && guideRoot!=null)return;
        ClearGuide();
        var host=InBattle?GameAPP.canvasUp:root;
        if(host==null)return;
        var bounds=host.GetComponent<RectTransform>().rect;
        var scale=Math.Min(bounds.width/1670f,bounds.height/1040f);
        if(scale<=0)throw new InvalidOperationException("教程画布无尺寸");
        guideRoot=Rect(host,"WanderGuide",0,0,bounds.width,bounds.height);
        var layer=Rect(guideRoot,"GuideLayout",0,0,1670,1040);
        layer.localScale=new Vector3(scale,scale,1);
        if(advance!=null){
            var mask=Box(layer,0,0,5000,3000,new Color(0,0,0,.16f));
            var owner=guideRoot;
            Click(mask,()=>{if(owner!=guideRoot || Time.unscaledTime-shownAt<.25f)return;ClearGuide();advance();},false);
            // Keep the native leave button accessible through map explanations.
            if(!InBattle && GuideStep>0 && map.Camp==null){
                var pause=Box(layer,599,-432,354,64,new Color32(141,77,42,255));
                Label(pause.transform,0,0,24,"暂离流浪");Click(pause,()=>{ClearGuide();leave=true;Refresh();});
            }
        }
        float height=y< -470?52:108;
        var plaque=Box(layer,InBattle?0:-95,y,1000,height,new Color32(21,37,30,246));plaque.raycastTarget=false;
        Box(plaque.transform,-496,0,6,height-6,new Color32(255,209,88,255)).raycastTarget=false;
        var caption=Label(plaque.transform,0,0,28,msg);
        caption.rectTransform.sizeDelta=new Vector2(970,height-4);caption.enableAutoSizing=true;caption.fontSizeMin=16;caption.fontSizeMax=28;
        if(target!=null){
            float w=target.rect.width,h=target.rect.height;
            for(int i=0;i<4;i++){
                float sign=i%2==0?1:-1;
                var edge=Box(target,i<2?0:sign*w/2,i<2?sign*h/2:0,i<2?w+5:5,i<2?5:h+5,Color.clear);
                edge.raycastTarget=false;edges[i]=edge;
            }
        }
        guideRoot.SetAsLastSibling();guideKey=msg;shownAt=Time.unscaledTime;
        Plugin.Log.LogInfo($"[教程] step={GuideStep} 弹窗={guideRoot.gameObject.activeInHierarchy} 尺寸={bounds.size} 内容={msg.Split((char)10)[0]}");
    }
    static void Explain(string text,int next,RectTransform target=null){
        Prompt(text+"  <color=#FFD568>（点击继续）</color>",target,()=>GuideStep=next);
    }
    static void GuideComplete(int count,int left){
        Prompt($"教程完成！本次入库 {count} 张，留下 {left} 张。\n可在大花园把带出的植物编入支援队伍。  （点击结束）",null,()=>{},0);
    }
    static void GuideCamp(){
        if(!PreviewCamp)return;
        if(GuideStep==25){
            Prompt("现在可以自由行动。休息会把剩余亮度转为体力，火堆随即熄灭。\n每个 4×4 区块只有一个火堆。  （点击继续）",null,()=>{GuideStep=26;DrawCamp();},205);
        }else Prompt("依次查看各项说明，不消耗亮度。点击「"+campNames[GuideStep-20]+"」继续",campFocus,null,-479);
    }
    static void GuideStarted(){
        if(GuideStep==0)return;
        ClearGuide();battleUntil=Time.unscaledTime+5f;
    }
    static void GuideFight(){
        if(RewardOpen || ResultPending || battlePrize!=null)return;
        if(map.Started){
            if(map.Target==173 && Time.unscaledTime<battleUntil)
                Prompt("战斗中不能融合，请在火堆升级植物。\n加载平衡包后可直接种紫卡，也可在裸地种土豆雷和地刺系列。",null,null,429);
            else ClearGuide();
            return;
        }
        if(!CanReturnFromBattle || !ReadyCanvas(GameAPP.canvasUp) || (Plugin.LibCards.Count==0 && ownedBoard==null))return;
        if(map.Target==156){Prompt("这里是热度 2 的精英战。不同热度有不同的地图池和怪组池。\n根据预览选择植物，准备好后开始战斗。",null,null,435);return;}
        if(guidePage==0)Prompt("这是选卡界面。每次远征开始时都能征召一批初始植物。\n它们不会随撤离进入仓库。  （点击继续）",null,()=>guidePage++,0);
        else if(guidePage==1)Prompt("悬停卡牌可在右侧查看耐久。每胜一场，参战卡耐久减 1。\n耐久耗尽，卡牌就会消失。  （点击继续）",null,()=>guidePage++,0);
        else Prompt("战斗不能重开。失败会撤回原地，额外扣 5 点体力，不扣耐久。\n任选植物，准备好后开始战斗。",null,null,435);
    }
    internal static bool BlockGuideStart=>GuideStep>0 && InBattle && map.Target==173 && guidePage<2 && !map.Started;
    static int guideFrame=-1;
    internal static void PumpGuide(bool immediate=false){
        if(GuideStep==0 || map==null || returning)return;
        try{
            if(!immediate && guideFrame==Time.frameCount)return;
            guideFrame=Time.frameCount;
            GuideTick();
        }catch(Exception ex){
            Plugin.Log.LogError($"[教程] 步骤 {GuideStep} 异常，解除限制：{ex}");
            GuideStep=0;ClearGuide();
            if(scroll!=null){scroll.horizontal=true;scroll.vertical=true;}
            if(map.Camp!=null && root!=null)DrawCamp();
            Splash.Show("教程提示异常，已解除操作限制");
        }
    }
    static void GuideTick(){
        if(edges[0]!=null){
            float t=Time.unscaledTime-shownAt;
            float a=Mathf.Clamp01(t*4f)*(.68f+.31f*Mathf.Sin(4f*t));
            foreach(var e in edges)if(e!=null)e.color=new Color(1f,.82f,.22f,a);
        }
        if(GuideStep==0 || map==null || returning)return;
        if(InBattle){GuideFight();return;}
        if(root==null || layout==null || !layout.gameObject.activeInHierarchy || !layout.IsChildOf(root) || map.Camp!=null || extractView!=null)return;
        if(leave || map.Finished){ClearGuide();return;}
        int n=GuideTarget;
        if(n>=0 && map.Energy<map.Cost(n)){
            Prompt("剩余体力不足以继续教程。\n点击结束本次远征，返回大花园。",null,()=>{map.Finished=true;Confirm();},0);return;
        }
        var focus=n<0?null:frames[n].rectTransform;
        switch(GuideStep){
            case 1:Prompt("欢迎来到旅行：流浪！\n让我们从地图操作开始。  （点击继续）",null,()=>GuideStep=2,0);break;
            case 2:Prompt("滚动鼠标滚轮，或点击下方加减键缩放地图。\n改变缩放比例以继续。",zoomFocus);break;
            case 3:Prompt("干得漂亮！点击下方的「找小队」定位你的位置。",locateFocus);break;
            case 4:Explain("你一定会出生在道路上。每张地图有两条道路。\n沿路移动更省体力，也更少遭遇僵尸。",5,frames[205].rectTransform);break;
            case 5:Explain("小队能探明两步以内的地块。移动时，未知区域会逐渐显现。\n选中已探明的格子，就能查看详情。",6);break;
            case 6:Prompt("选中小队上方的相邻格子，再点一次或点击右侧「移动」。\n先沿道路向上走一步。",focus);break;
            case 7:Explain("安全道路不耗体力。新地块消耗 2 点，道路减 1 点。\n右侧可查看消耗。体力归零，远征失败。",8);break;
            case 8:Prompt("道路也可能有伏击。选中上方的战斗地块。",focus);break;
            case 9:Explain("右侧会提前显示本场地图和僵尸怪组。\n根据敌人安排你的植物阵容。",10,briefing.rectTransform);break;
            case 10:Prompt("前往上方的战斗地块，迎战第一组僵尸！",focus);break;
            case 11:Prompt("沿路继续向上走，准备前往火堆。",focus);break;
            case 12:Prompt("向右进入火堆，在这里可以融合植物、修复耐久。",focus);break;
            case 27:Prompt("修整完毕！向左回到刚才的道路。",focus);break;
            case 28:Prompt("选中左边的精英地块，对比一下右侧的热度和怪组。",focus);break;
            case 29:Explain("精英战不会增加僵尸的数量，但会将其中一组替换为更强的敌人。\n小心，某些强力僵尸可能比平时更早出现！",30,briefing.rectTransform);break;
            case 30:Explain("精英战和 Boss 战的卡牌奖励更丰厚。\n击败 Boss 还有机会获得红卡！",31);break;
            case 31:Prompt("准备好后，进入左侧的精英战。",focus);break;
            case 32:Explain("每张地图初始有四个撤离点，其中两个开局可见。\n击败热度 5 的 Boss 后，原地也会生成撤离点。",33);break;
            case 33:Prompt("是时候回家了！前往左边的撤离点。",focus);break;
            case 34:Prompt(confirming?"点击「确认撤离」，按正常流程选择要带回的植物。":"抵达后还要主动撤离，才能将战利品带回仓库。\n点击「撤离并入库」。",go.GetComponent<RectTransform>());break;
        }
    }
 }
}
