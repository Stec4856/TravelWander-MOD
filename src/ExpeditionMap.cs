// ExpeditionMap.cs —— 旅行：流浪 / 正式远征地图
// ExpeditionFrameDriver：跨场景维护地图输入锁、花园时钟；正式地图空闲时才转交样机热键。
// ExpeditionMap：地图显示、地块交互与战后返回；花园页面见 GardenUi.cs。
// 插件加载时注册一次驱动。移除样机时保留驱动和 Tick 调用。

using System;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using HarmonyLib;
using TMPro;
using Il2CppInterop.Runtime;
using Tile = Wander.ExpeditionGrid.Tile;

namespace Wander
{
    public class ExpeditionFrameDriver : MonoBehaviour
    {
        public ExpeditionFrameDriver(IntPtr ptr) : base(ptr) { }

        internal static void Register()
        {
            try
            {
                Il2CppInterop.Runtime.Injection.ClassInjector.RegisterTypeInIl2Cpp<ExpeditionFrameDriver>();
                var go = new GameObject("WanderExpeditionFrameDriver");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<ExpeditionFrameDriver>();
            }
            catch (Exception e) { Plugin.Log?.LogError("[远征] 每帧驱动注册失败: " + e); }
        }

        private void Update()
        {
            try
            {
                if (!ExpeditionMap.Tick()) NodeMapDemo.CheckHotkey();
            }
            catch (Exception e) { Plugin.Log.LogWarning("[远征] 每帧更新异常: " + e.Message); }
        }

        private void OnDestroy()
        {
            Plugin.ModalUiOpen = false;
        }
    }

    [HarmonyPatch(typeof(ScrollRect), nameof(ScrollRect.OnScroll))]
    public static class ExpeditionScrollPatch
    {
        static bool Prefix(ScrollRect __instance, PointerEventData __0) => !ExpeditionMap.OnWheel(__instance,__0);
    }

    // 不跳过原生清场；只改变退出后的落点。胜利和火堆退关时没有待战目标。
    [HarmonyPatch(typeof(UIMgr), nameof(UIMgr.BackToMenu))]
    public static class ExpeditionExitPatch
    {
        internal static bool Exiting { get; private set; }
        static void Prefix(out bool __state)
        {
            __state=!Exiting && !Plugin.Entering && !ExpeditionMap.EnterCall && ExpeditionMap.CanReturnFromBattle;
            if(__state) Exiting=true;
        }
        static void Postfix(bool __state)
        {
            if(__state) ExpeditionMap.ReturnFromBattle();
        }
        static void Finalizer(bool __state)
        {
            if(__state) Exiting=false;
        }
    }

    internal static partial class ExpeditionMap
    {
        static ExpeditionGrid map;
        static RectTransform root, pawn, cursor, viewport, content;
        static ScrollRect scroll;
        static RectTransform layout, bagPanel;
        internal static bool OnWheel(ScrollRect sender, PointerEventData data)
        {
            if(!OwnsInput || sender!=scroll) return false;
            if(GuideStep>0 && (GuideStep!=2 || leave))return true;
            if(map.Camp!=null || bagPanel!=null || data==null || data.scrollDelta.y==0) return true;
            Vector2 focus=Vector2.zero;
            if(!RectTransformUtility.ScreenPointToLocalPointInRectangle(viewport,data.position,data.enterEventCamera,out focus))
                focus=Vector2.zero;
            Zoom(zoom*(data.scrollDelta.y>0 ? 1.25f : .8f),focus);PumpGuide(true);
            return true;
        }
        const float Pitch=58f, Span=Pitch*ExpeditionGrid.Size;
        static float zoom=1f;
        static TextMeshProUGUI zoomLabel;

        // 以鼠标所指的格子为缩放中心，边界处收紧到棋盘，不露出底部空白。
        static void Zoom(float factor, Vector2 focus, bool locate=false)
        {
            float next=Mathf.Clamp(factor,1f,3f);
            Vector2 pos=locate ? -frames[map.Position].rectTransform.anchoredPosition*next
                : focus+(content.anchoredPosition-focus)*(next/zoom);
            float edge=Span*(next-1f)*.5f;
            scroll.StopMovement();
            content.localScale=new Vector3(next,next,1);
            content.anchoredPosition=new Vector2(Mathf.Clamp(pos.x,-edge,edge),Mathf.Clamp(pos.y,-edge,edge));
            if(GuideStep==2 && !locate && next!=zoom) GuideStep=3;
            zoom=next;
            zoomLabel.text=$"{Mathf.RoundToInt(100*zoom)}%";
        }
        static void Control(Transform parent,float x,float width,string title,Action click)
        {
            var image=Box(parent,x,-482,width,54,new Color32(83,100,49,255));
            if(title=="找小队") locateFocus=image.rectTransform;
            if(title=="+") zoomFocus=image.rectTransform;
            Click(image,()=>{
                if(GuideStep==0){click();return;}
                if(leave)return;
                if(GuideStep==2 && (title=="+" || title=="-"))click();
                else if(GuideStep==3 && title=="找小队"){click();GuideStep=4;}
            });
            if(title=="-" || title=="+") {
                Box(image.transform,0,0,24,4,Color.white).raycastTarget=false;
                if(title=="+") Box(image.transform,0,0,4,24,Color.white).raycastTarget=false;
            } else Label(image.transform,0,0,23,title);
        }

        static readonly RawImage[] art = new RawImage[ExpeditionGrid.Count];
        static readonly Image[] frames = new Image[ExpeditionGrid.Count];
        static readonly Texture2D[] textures = new Texture2D[13];
        static readonly string[] names = {"未知","道路","普通战斗","精英战斗","火堆","撤离点","普通战斗","精英战斗","空白地块","Boss战斗"};
        static readonly Color[] heat = { new Color32(114,126,134,255), new Color32(50,191,104,255), new Color32(163,230,94,255), new Color32(255,219,73,255), new Color32(255,146,62,255), new Color32(240,78,71,255) };
        static readonly Color panel = new Color32(37,57,39,247);
        static TextMeshProUGUI status, bag, completed, difficulty, detail, action;
        internal static int BattleDifficulty => InBattle ? map.NextDifficulty : 3;
        static TMP_FontAsset font;
        static RawImage preview;
        static Button go;
        static int selected;
        static bool returning;
        static bool leave, confirming;
        static readonly NodePlan[] plans=new NodePlan[ExpeditionGrid.Count];
        static TextMeshProUGUI briefing, cancel;
        static NodePlan Plan(int n)
        {
            if(plans[n]!=null) return plans[n];
            int chapter=map.Heat[n];
            var terrain=NodeGenerator.PickChapterMap(chapter);
            int node=map.Tiles[n]==Tile.Boss ? NodeGenerator.NodesPerChapter-1 : 0;
            plans[n]=NodeGenerator.Make(chapter,node,MapGroups.Get(terrain.MapGroupId),terrain.Scene,map.Elite(n));
            ExpeditionSave.SaveMap();   // 怪组/Boss 一旦抽定就落盘，避免大退重掷
            return plans[n];
        }

        /// <summary>把已生成的节点方案（怪组/Boss/场景/精英）序列化进地图存档。</summary>
        internal static System.Collections.Generic.List<ExpeditionPlanData> CapturePlans()
        {
            var list = new System.Collections.Generic.List<ExpeditionPlanData>();
            for(int n=0;n<plans.Length;n++) {
                var p=plans[n]; if(p==null) continue;
                var d=new ExpeditionPlanData{ Node=n, Chapter=p.Chapter, NodeIndex=p.NodeIndex,
                    Scene=(int)p.Scene, MapGroupId=p.MapGroupId, MaxWave=p.MaxWave, Elite=p.Elite };
                foreach(var g in p.Groups) if(g!=null) d.GroupIds.Add(g.Id);
                if(p.BossGroup!=null) d.BossGroupId=p.BossGroup.Id;
                list.Add(d);
            }
            return list;
        }

        internal static void RestorePlans(System.Collections.Generic.List<ExpeditionPlanData> saved)
        {
            Array.Clear(plans,0,plans.Length);
            if(saved==null) return;
            foreach(var d in saved) {
                try {
                    if(d==null || d.Node<0 || d.Node>=plans.Length) continue;
                    var p=new NodePlan{ Chapter=d.Chapter, NodeIndex=d.NodeIndex, Scene=(SceneType)d.Scene,
                        MapGroupId=d.MapGroupId ?? "", MaxWave=d.MaxWave, Elite=d.Elite };
                    // 先保留所有不重复的原组，再按原位置补空缺，避免抢占后面的已存怪组。
                    if (d.GroupIds != null)
                    {
                        var missing = new System.Collections.Generic.List<(int slot, int tier)>();
                        foreach (var id in d.GroupIds)
                        {
                            var g = ResolvePlanGroup(id, p);
                            if (g == null) continue;
                            if (!p.Groups.Exists(other => NodeGenerator.SameGroup(other, g)))
                                p.Groups.Add(g);
                            else if (!id.StartsWith("base_"))
                                missing.Add((p.Groups.Count, g.Tier));
                        }
                        int inserted = 0;
                        foreach (var gap in missing)
                        {
                            var pools = MapGroups.GroupPoolsFor(p.Scene, p.MapGroupId);
                            var replacement = NodeGenerator.PickAtTier(pools, gap.tier, p.Groups, restoring: true);
                            if (replacement != null) p.Groups.Insert(gap.slot + inserted++, replacement);
                            else Plugin.Log.LogWarning($"[远征存档] 节点 {d.Node} 去重后无可用 T{gap.tier} 怪组");
                        }
                    }
                    if(!string.IsNullOrEmpty(d.BossGroupId)) p.BossGroup=ResolvePlanGroup(d.BossGroupId,p);
                    if(p.Groups.Count>0) plans[d.Node]=p;
                } catch(Exception e) { Plugin.Log.LogWarning($"[远征存档] 节点方案恢复失败 node={d?.Node}: {e.Message}"); }
            }
        }

        static ZombieGroups.Group ResolvePlanGroup(string id, NodePlan p)
        {
            if(string.IsNullOrEmpty(id)) return null;
            if(id.StartsWith("base_")) {
                var pools=MapGroups.GroupPoolsFor(p.Scene,p.MapGroupId);
                return NodeGenerator.BuildBaseGroup(pools,NodeGenerator.SegmentTier(p.NodeIndex)+(p.Chapter-1));
            }
            foreach(var g in ZombieGroups.All) if(g.Id==id) return g;
            return null;
        }
        internal static bool OwnsInput { get; private set; }
        internal static ExpeditionGrid CurrentGrid => map;
        internal static void Restore(ExpeditionGrid grid,int team){
            map=grid; Plugin.TeamIndex=team; Plugin.NewRun=false; Plugin.InWanderRun=false;
            battleSlots=null; BreachPending=false; defeatNotice=null;
            returning=false; OwnsInput=false; leave=confirming=false;
            Array.Clear(plans,0,plans.Length);
        }
        internal static bool InBattle => map!=null && map.Target>=0;

        static Sprite entrySprite;
        internal static Sprite EntrySprite {
            get {
                var t=Texture(11);
                if(entrySprite==null) entrySprite=Sprite.Create(t,new UnityEngine.Rect(0,0,t.width,t.height),new Vector2(.5f,.5f));
                return entrySprite;
            }
        }
        internal static Texture2D PawnTexture => Texture(9);
        static Texture2D Texture(int i)
        {
            if(textures[i]!=null) return textures[i];
            using var data=typeof(ExpeditionMap).Assembly.GetManifestResourceStream($"Expedition{i}.png");
            var bytes=new byte[data.Length];
            for(int offset=0;offset<bytes.Length;) {
                int n=data.Read(bytes,offset,bytes.Length-offset);
                if(n==0) throw new InvalidOperationException("地块贴图不完整");
                offset+=n;
            }
            var texture=new Texture2D(2,2);
            if(!ImageConversion.LoadImage(texture,bytes,true)) throw new InvalidOperationException("地块解码失败: "+i);
            textures[i]=texture; return texture;
        }
        static RectTransform Rect(Transform parent,string name,float x,float y,float w,float h)
        {
            var obj=new GameObject(name); var rt=obj.AddComponent<RectTransform>();
            rt.SetParent(parent,false); rt.anchorMin=rt.anchorMax=rt.pivot=new Vector2(.5f,.5f);
            rt.sizeDelta=new Vector2(w,h); rt.anchoredPosition=new Vector2(x,y); return rt;
        }
        static Image Box(Transform parent,float x,float y,float w,float h,Color color)
        {
            var img=Rect(parent,"panel",x,y,w,h).gameObject.AddComponent<Image>();img.color=color;return img;
        }
        static RawImage Picture(Transform parent,float x,float y,float size)
        {
            var img=Rect(parent,"art",x,y,size,size).gameObject.AddComponent<RawImage>();img.raycastTarget=false;return img;
        }
        static TextMeshProUGUI Label(Transform parent,float x,float y,float size,string text)
        {
            var t=Rect(parent,"label",x,y,390,120).gameObject.AddComponent<TextMeshProUGUI>();
            if(font!=null) t.font=font;
            t.alignment=TextAlignmentOptions.Center; t.fontSize=size; t.color=new Color32(255,244,213,255); t.text=text; t.raycastTarget=false;return t;
        }
        static Button Click(Image image,Action handler,bool menu=true)
        {
            var button=image.gameObject.AddComponent<Button>();button.targetGraphic=image;
            if(menu && image.color.a>0f){
                var colors=button.colors;
                colors.highlightedColor=colors.pressedColor=colors.selectedColor=colors.normalColor;
                button.colors=colors;
                WanderHover.BindButton(button,null,true);
            }
            var owner=image.gameObject;
            button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityEngine.Events.UnityAction>(new Action(()=>{if(owner!=null && owner.activeInHierarchy && !returning && !ExpeditionCustomExit.Pending){handler();if(GuideStep>0 && !InBattle)PumpGuide(true);}})));return button;
        }
        internal static void Open(int team)
        {
            if(root!=null || Plugin.Entering || returning || NodeMapDemo.IsOpen) return;
            if(team>=0 && map!=null) {
                OpenHome();
                Ask("开始新流浪将放弃当前远征，确定吗？",()=>{Hide();End();Open(team);});
                return;
            }
            if(map==null) {
                if(team<0)return;
                zoom=1f;
                map=new ExpeditionGrid(Environment.TickCount);
                Plugin.StartNewRun(); Plugin.TeamIndex=team; DifficultyKit.Current=Difficulty.Easy;
                ExpeditionSave.SaveMap();   // 地图生成即落盘，避免大退后重掷地图
                try {
                    var data=GardenSave.Read();data.CheckSupport(data.Support);
                    WanderBag.EnsureTeamCards(Plugin.TeamIndex,Plugin.TestDeck,true,true);
                    Plugin.NewRun=false;
                    Show();
                    WanderBag.DeploySupport(data);
                    try { bag.text=$"背包    {BagCount} 张    查看"; }
                    catch(Exception e){ Plugin.Log.LogWarning("[支援] 背包计数刷新失败："+e.Message); }
                    ExpeditionSave.Save();
                    return;
                } catch(Exception e){
                    Plugin.Log.LogError("[支援] 开局失败："+e);End();OpenHome();Splash.Show("开局失败："+e.Message);return;
                }
            } else if(InBattle) { ReturnFromBattle(); return; }
            Show();
            if(map.Camp!=null) DrawCamp();
        }
        static void Show(bool aboveMenu=false)
        {
            try {
                var canvas=GameAPP.canvasUp;
                if(aboveMenu && !ReadyCanvas(canvas))canvas=GameAPP.canvas;
                if(!ReadyCanvas(canvas))throw new InvalidOperationException("地图画布未就绪");
                var bounds=canvas.GetComponent<RectTransform>().rect;
                float scale=Math.Min(bounds.width/1670f,bounds.height/1040f);
                var sample=UnityEngine.Object.FindObjectOfType<TextMeshProUGUI>();
                if(sample!=null) font=sample.font;
                root=Rect(canvas,"Expedition",0,0,bounds.width,bounds.height);root.SetAsLastSibling();
                var grass=root.gameObject.AddComponent<RawImage>();grass.texture=Texture(10);
                grass.texture.wrapMode=TextureWrapMode.Repeat;
                float repeat=224f*scale;
                grass.uvRect=new UnityEngine.Rect(0,0,bounds.width/repeat,bounds.height/repeat);
                grass.raycastTarget=true;
                var board=Rect(root,"layout",0,0,1670,1040);board.localScale=new Vector3(scale,scale,1);
                layout=board;
                // 左栏只留位置，不响应点击。地图和右栏分开，缩放不会移动操作区。
                Box(board,-699,0,240,1010,new Color32(33,58,34,148)).raycastTarget=false;
                var holder=Rect(board,"BoardControls",-91,0,Span,1040);
                Box(holder,0,42,Span+16,Span+16,new Color32(58,40,26,255));
                viewport=Rect(holder,"Viewport",0,42,Span,Span);
                viewport.gameObject.AddComponent<Image>().color=new Color32(27,45,32,255);
                viewport.gameObject.AddComponent<RectMask2D>();
                scroll=viewport.gameObject.AddComponent<ScrollRect>();
                content=Rect(viewport,"Tiles",0,0,Span,Span);
                if(GuideStep>0){scroll.horizontal=false;scroll.vertical=false;}
                scroll.viewport=viewport;scroll.content=content;scroll.inertia=false;
                scroll.movementType=ScrollRect.MovementType.Clamped;scroll.scrollSensitivity=0f;

                cursor=Box(content,0,0,Pitch,Pitch,new Color32(255,242,157,255)).rectTransform;
                for(int i=0;i<ExpeditionGrid.Count;i++) {
                    int cell=i;
                    float x=(i%ExpeditionGrid.Size+.5f)*Pitch-Span/2;
                    float y=Span/2-(i/ExpeditionGrid.Size+.5f)*Pitch;
                    frames[i]=Box(content,x,y,54,54,heat[0]);
                    art[i]=Picture(frames[i].transform,0,0,48);
                    Click(frames[i],()=>{
                        if(bagPanel!=null || InBattle || root==null) return;
                        // 只看是否再次点中已选相邻格，不限制两次点击的间隔。
                        if(GuideStep>0 && (leave || cell!=GuideTarget || GuideTarget<0))return;
                        if(cell==selected && !leave && !confirming && map.CanMove(cell)) Confirm();
                        else { Select(cell); if(GuideStep==8)GuideStep=9;else if(GuideStep==28)GuideStep=29; }
                    },false);
                }
                pawn=Picture(content,0,0,34).rectTransform; pawn.GetComponent<RawImage>().texture=PawnTexture;
                Box(holder,0,-482,Span,62,panel);
                Label(holder,-260,-482,21,"拖动地图   ·   滚轮缩放");
                Control(holder,-30,62,"-",()=>Zoom(zoom/1.25f,Vector2.zero));
                zoomLabel=Label(holder,62,-482,21,"");
                Control(holder,154,62,"+",()=>Zoom(zoom*1.25f,Vector2.zero));
                Control(holder,253,108,"全图",()=>Zoom(1,Vector2.zero));
                Control(holder,385,135,"找小队",()=>Zoom(Math.Max(zoom,1.5f),Vector2.zero,true));
                Zoom(zoom,Vector2.zero,true);
                var side=Box(board,599,0,440,1010,panel).transform;
                Box(side,0,460,392,56,new Color32(86,112,45,255));
                status=Label(side,0,460,28,"");
                var bagButton=Box(side,0,396,392,56,new Color32(116,77,41,255));
                bag=Label(bagButton.transform,0,0,26,"");
                Click(bagButton,()=>{if(GuideStep==0)ShowBag(0);});
                completed=Label(side,0,335,24,"");
                difficulty=Label(side,0,292,24,"");
                preview=Picture(side,0,169,174); detail=Label(side,0,29,24,"");
                briefing=Label(side,0,-139,23,"");briefing.rectTransform.sizeDelta=new Vector2(410,238);
                briefing.enableAutoSizing=true; briefing.fontSizeMin=15;briefing.fontSizeMax=24;
                var main=Box(side,0,-317,354,76,new Color32(92,139,40,255));
                go=Click(main,Confirm);action=Label(main.transform,0,0,30,"");
                var close=Box(side,0,-432,354,64,new Color32(141,77,42,255));
                cancel=Label(close.transform,0,0,24,"暂离流浪"); Click(close,()=>{
                    if(confirming || leave) {Select(selected);return;}
                    leave=true;Refresh();
                });
                leave=false;Select(map.Position);
                if(!root.gameObject.activeInHierarchy || root.rect.width<=0 || root.rect.height<=0)
                    throw new InvalidOperationException("大地图未激活");
                OwnsInput = true;
                Plugin.ModalUiOpen = true;
                NativeUiLock.Lock();
                if(GuideStep>0){Plugin.Log.LogInfo($"[教程] 打开地图 step={GuideStep} returning={returning}");PumpGuide(true);}
                Plugin.Log.LogInfo($"[远征] 地图接管输入：原生锁={NativeUiLock.Locked}，战后={returning}");
            } catch { Hide();throw; }
        }
        static void Select(int n) { selected=n;leave=confirming=false;Refresh(); }
        static void Refresh()
        {
            var m=map; int n=selected;
            for(int i=0;i<ExpeditionGrid.Count;i++) {
                var visible=m.Known[i]?m.Tiles[i]:Tile.Unknown;
                art[i].texture=Texture(visible==Tile.Boss?(int)Tile.Clear:(int)visible);
                UpdateBossIcon(i,visible==Tile.Boss);
                frames[i].color=heat[m.Known[i]?m.Heat[i]:0];
            }
            cursor.anchoredPosition=frames[n].rectTransform.anchoredPosition;
            pawn.anchoredPosition=frames[m.Position].rectTransform.anchoredPosition+new Vector2(0,5);
            status.text=$"体力    {m.Energy} / 40";
            bag.text=$"背包    {BagCount} 张    查看";
            completed.text=$"已完成战斗    {m.BattlesCompleted}";
            difficulty.text="当前难度    "+(m.NextDifficulty==5?"炼狱":m.NextDifficulty==4?"困难":"普通");
            difficulty.color=m.NextDifficulty==3 ? heat[2] : heat[m.NextDifficulty];
            preview.texture=art[n].texture;
            UpdateBossPreview(n);
            bool here=n==m.Position; Tile t=m.Known[n]?m.Tiles[n]:Tile.Unknown;
            string info=m.Known[n]?$"热度 {m.Heat[n]}   ·   {names[(int)t]}":"未探明区域";
            detail.text=leave?"暂离后可在选队页继续\n当前远征将保留":m.Finished?"体力耗尽，远征结束":info+"\n"+(here?"小队当前位置":m.Distance(n)!=1?"非相邻地块":$"移动消耗 {m.Cost(n)}  ·  剩余 {m.Energy-m.Cost(n)}");
            action.text=leave?"确认暂离":m.Finished?"返回菜单":here?(t==Tile.Exit?"撤离并入库":t==Tile.Fire?"进入火堆":"当前位置"):m.Distance(n)!=1?"不可直达":m.Energy==m.Cost(n)?"体力将耗尽":m.Fight(n)?"前往战斗":"移动";
            cancel.text=confirming || leave?"取消":"暂离流浪";
            briefing.text=leave || m.Finished?"":m.Known[n] && m.Fight(n)?
                NativeChoice.Describe(Plan(n)).Replace("——怪组——", "\n——怪组——"):
                "单击查看，再点同一格前往\n仅可前往上下左右相邻格";
            if(confirming) {action.text="确认撤离"; briefing.text="非初始卡带回植物仓库";}
            go.interactable=leave || m.Finished || (here && (t==Tile.Exit || t==Tile.Fire)) || m.CanMove(n);
        }
        internal static bool HasExpedition => map!=null;
        static int BagCount => WanderBag.Cards.Count;
        static void CloseBag()
        {
            if(bagPanel==null) return;
            bagPanel.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(bagPanel.gameObject);bagPanel=null;
        }
        static void ShowBag(int page)
        {
            CloseBag();scroll.StopMovement();
            const int perPage=24;
            int total=BagCount, pages=Math.Max(1,(total+perPage-1)/perPage);
            bagPanel=Box(layout,0,0,1670,1040,new Color32(10,20,10,220)).rectTransform;
            var sheet=Box(bagPanel,0,0,1490,950,panel).rectTransform;
            Label(sheet,-505,414,22,$"出征战备  {map.Loadout.Used}/{map.Loadout.Capacity}  ·  初始免费");
            Label(sheet,0,414,32,$"远征背包   ·   {total} 张");
            var back=Box(sheet,603,414,208,58,new Color32(141,77,42,255));
            Label(back.transform,0,0,24,"返回地图");Click(back,CloseBag);
            Label(sheet,0,-413,23,$"{page+1} / {pages}");
            for(int dir=-1;dir<=1;dir+=2) {
                int next=page+dir;
                var btn=Box(sheet,dir*213,-413,182,56,new Color32(90,122,52,255));
                Click(btn,()=>ShowBag(next)).interactable=next>=0 && next<pages;
                Label(btn.transform,0,0,22,dir<0?"上一页":"下一页");
            }
            if(total==0) Label(sheet,0,0,29,"背包为空");
            for(int slot=0;slot<perPage && page*perPage+slot<total;slot++) {
                var c=WanderBag.Cards[page*perPage+slot];
                var tile=QualityTile(sheet,(slot%8-3.5f)*178,235-slot/8*234,168,222,c.Type);
                var card=CampfireUi.TryEmbedNativeCard(tile,c.Type,150,148,34);
                if(card!=null) foreach(var collider in card.GetComponentsInChildren<Collider2D>(true)) collider.enabled=false;
                var name=CardText(tile,-56,21,CampfireUi.NameOf(c.Type));
                name.rectTransform.sizeDelta=new Vector2(164,34);name.enableAutoSizing=true;name.fontSizeMin=11;name.fontSizeMax=21;
                CardText(tile,-87,18,(c.Initial?"初始 · ":"")+$"耐久 {c.Durability}/{c.MaxDurability}");
            }
        }
        static void Hide()
        {
            ClearGuide();storeClock=null;remainingLabel=refreshLabel=null;
            DestroyCampView();
            DestroyExtractView();
            ClearBossIcons();
            CloseBag();
            if(root!=null) {root.gameObject.SetActive(false);UnityEngine.Object.Destroy(root.gameObject);root=null;}
            if (!OwnsInput) return;
            NativeUiLock.Unlock();
            Plugin.ModalUiOpen = false;
            OwnsInput = false;
        }
        static TreasureMainMenu coveredMenu;
        internal static void KeepAboveMenu(TreasureMainMenu menu)
        {
            if(root==null || menu==coveredMenu) return;
            coveredMenu=menu;
            root.SetAsLastSibling();
            NativeUiLock.Lock();
        }
        internal static void End()
        {
            if(map==null) return;
            Hide();DropParked();ResetCampState();GuideStep=0;map=null;Plugin.InWanderRun=false;
            ExpeditionSave.Clear();
            battleSlots=null;BreachPending=false;defeatNotice=null;
            Array.Clear(plans,0,plans.Length);
            WanderBag.Load();
            if(coveredMenu!=null) MenuEntry.EnsureUi(coveredMenu);
            coveredMenu=null;
            MenuEntry.RestoreUi();
        }
        static void Confirm()
        {
            if(returning || root==null || map==null || InBattle || map.Camp!=null) return;
            int n=selected;
            if(map.Finished) {SafeGarden(()=>{var save=GardenSave.Read();save.Pack.Clear();save.Write();End();OpenHome();});return;}
            if(leave) {if(GuideStep>0){ResumeGuide(GuideStep);ExpeditionSave.Save();}Hide();OpenHome();return;}
            if(GuideStep>0 && (GuideStep==34 ? n!=155 : n!=GuideTarget || GuideStep==8 || GuideStep==28))return;
            bool exit=n==map.Position && map.Tiles[n]==Tile.Exit;
            if(exit && !confirming) {confirming=true;Refresh();return;}
            confirming=false;
            if(exit) {ClearGuide();Extract();return;}
            if(n==map.Position) {if(map.EnterCamp()) StartCamp();return;}
            if(!map.CanMove(n)) return;
            map.Move(n);
            if(GuideStep>0){ClearGuide();if(!InBattle && !map.Finished){GuideStep=AfterGuideMove(n);Zoom(1.5f,Vector2.zero,true);}}
            if(!InBattle) {if(map.Finished) ExpeditionSave.Clear();Refresh();if(map.EnterCamp()) StartCamp();return;}
            battleSlots=null;BreachPending=false;defeatNotice=null;
            try {
                guidePage=0; ++battleEpoch;ownedBoard=null;Plugin.ClearExpeditionLevel();
                Plugin.Chapter=map.Heat[n]; Plugin.FloorIndex=0; // Boss 由计划挂载，不额外垫六天预算
                Plugin.CurrentPlan=Plan(n);
                Plugin.MapGroup=Plugin.CurrentPlan.MapGroupId;
                var timer=System.Diagnostics.Stopwatch.StartNew(); ParkMap(); MenuEntry.HideForNative(); long parkMs=timer.ElapsedMilliseconds;
                EnterCall=true;
                try { Plugin.EnterCurrentLevel(); }
                finally { EnterCall=false; }
                Plugin.Log.LogInfo($"[远征耗时] 编号={Plugin.CurrentLevelNumber} 收图={parkMs}ms 进关同步={timer.ElapsedMilliseconds-parkMs}ms");
            } catch(Exception e) {
                Plugin.Log.LogError("[远征] 进关失败: "+e);map.CancelBattle();returning=true;try{RecycleBattle("进关失败",true);}finally{QueueMap();}
                
            }
        }
        static int[] battleSlots;
        static string defeatNotice;
        internal static bool BreachPending { get; private set; }
        internal static void MarkBattleStarted()
        {
            if(!CanReturnFromBattle || map.Started || RewardOpen) return;
            battleSlots=new int[Plugin.SlotIdx.Count];
            Plugin.SlotIdx.CopyTo(battleSlots);
            map.StartBattle(); GuideStarted();
            Plugin.Log.LogInfo($"[远征] 正式开战，锁定 {battleSlots.Length} 张参战卡");
        }
        internal static void QueueBreach()
        {
            if(ResultPending || RewardOpen || BreachPending) return;
            BreachPending=true;
            Plugin.Log.LogInfo("[远征] 进家判负，等待退出物理回调");
        }
        internal static void FinishBreach()
        {
            if(!BreachPending) return;
            if(InBattle && !returning) ReturnFromBattle(exitBoard:true);
            else if(!InBattle) BreachPending=false;
        }
        internal static bool ReturningFromExit { get; private set; }
        internal static bool CanReturnFromBattle => InBattle && Plugin.InWanderRun && !returning && !OwnsInput;

        internal static void ReturnFromBattle(bool exitBoard=false)
        {
            // 退关与神秘菜单重建可能在同一调用栈中。先消费目标，保证只退一次体力。
            if(!InBattle || returning || OwnsInput) return;
            returning=ReturningFromExit=true;
            try {
                ClearGuide();int target=map.Target;
                bool lost=BreachPending || map.Started;
                string reason=BreachPending?"僵尸进家":lost?"主动投降":"选卡退出";
                if(lost && map.LoseBattle()) {
                    defeatNotice=$"{reason} · 体力 -{ExpeditionGrid.DefeatCost}\n"+(map.Finished?"体力耗尽，远征失败":"已撤回，参战卡耐久不变");
                } else map.CancelBattle();
                if(lost) ExpeditionSave.Save();   // 战斗失败检查点
                RecycleBattle(reason,exitBoard);
                Plugin.Log.LogInfo($"[远征] {reason} {target} → {map.Position}，体力={map.Energy}，未清格");
            } catch(Exception e) {
                Plugin.Log.LogError("[远征] 主动退关回图失败: "+e);
                MenuEntry.RestoreUi();
            } finally { ReturningFromExit=false;QueueMap(); }
        }
        static bool ReadyCanvas(Transform canvas){
            if(canvas==null || !canvas.gameObject.activeInHierarchy)return false;
            var rect=canvas.GetComponent<RectTransform>();
            var renderer=canvas.GetComponentInParent<Canvas>();
            return rect!=null && rect.rect.width>0 && rect.rect.height>0 && renderer!=null && renderer.isActiveAndEnabled;
        }
        static int pendingMapFrame=-1, mapAttempts;
        internal static void Victory()
        {
            if(!InBattle || returning)return;
            returning=true;
            Plugin.Log.LogInfo($"[远征] 奖励完成，返回地块 {map.Target}");
            map.Win();battleSlots=null;if(GuideStep>0){ClearGuide();GuideStep=map.Position==173?11:32;}
            ExpeditionSave.Save();   // 战斗结算检查点

            try { RecycleBattle("远征胜利",true); }
            finally { QueueMap(); }
        }
        // 同帧回图，下一帧核验。这里绝不重新发奖或计胜。
        internal static void FinishVictoryMap(){
            if(pendingMapFrame<0 || Time.frameCount<pendingMapFrame)return;
            pendingMapFrame=-1;
            try {
                if(map==null || InBattle){returning=false;return;}
                if(!ReadyCanvas(GameAPP.canvasUp) && root==null && mapAttempts<10)throw new InvalidOperationException("等待顶层画布");
                if(root==null || !OwnsInput){
                    if(++mapAttempts>60)throw new InvalidOperationException("地图对象未保留");
                    DropParked();Show(aboveMenu:true);
                    if(defeatNotice!=null)briefing.text=defeatNotice;
                    pendingMapFrame=Time.frameCount+1;return;
                }
                if(!root.gameObject.activeInHierarchy || !ReadyCanvas(root.parent) ||
                   (ReadyCanvas(GameAPP.canvasUp) && root.parent!=GameAPP.canvasUp))
                    throw new InvalidOperationException("战后画布已切换");
                root.SetAsLastSibling();
                // 退场时原生菜单可能延迟重排；用背包按钮中心确认地图实际接收点击。
                var canvas=root.GetComponentInParent<Canvas>();
                Canvas.ForceUpdateCanvases();
                var point=RectTransformUtility.WorldToScreenPoint(canvas.renderMode==RenderMode.ScreenSpaceOverlay?null:canvas.worldCamera,bag.transform.position);
                var top=WanderHover.TopAt(point);
                if(top==null || !top.transform.IsChildOf(root)){
                    if(mapAttempts==1)Plugin.Log.LogWarning($"[远征] 回图命中异常：{(top==null?"无":top.name)}");
                    if(++mapAttempts<60){pendingMapFrame=Time.frameCount+1;return;}
                    throw new InvalidOperationException("背包位置持续无法命中地图");
                }
                Plugin.Log.LogInfo($"[远征] 大地图已激活：画布={root.parent.name} 尺寸={root.rect.size} 地块={map.Position} 命中={top.name}");
                defeatNotice=null;returning=false;
            } catch(Exception e){
                Hide();
                if(++mapAttempts<60){pendingMapFrame=Time.frameCount+1;return;}
                returning=false;NativeUiLock.Unlock();Plugin.ModalUiOpen=false;
                Plugin.Log.LogError("[远征] 回图失败，已解锁，选队页继续："+e);
                MenuEntry.RestoreUi();
            }
        }
        internal static bool Tick()
        {
            // 原生画布被切换或销毁时，不把锁留给下一张菜单。
            if (OwnsInput && (root == null || !root.gameObject.activeInHierarchy)) Hide();
            PumpGuide();UpdateStoreClock();
            return map!=null;
        }
    }
}
