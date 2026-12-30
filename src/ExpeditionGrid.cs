using System;
using System.Linq;
namespace Wander
{
    internal sealed class ExpeditionGrid
    {
        internal enum Tile { Unknown, Road, Battle, Elite, Fire, Exit, Ambush, Blockade, Clear, Boss }
        internal const int Size = 16, Count = Size * Size, Sector = 4;
        static int Region(int n) => Y(n)/Sector*(Size/Sector)+X(n)/Sector;
        internal static int TurnTenths(int step) => Math.Max(0,step-8);
        internal readonly int[] Heat = new int[Count];
        internal readonly bool[] Road = new bool[Count], Known = new bool[Count], Visited = new bool[Count];
        internal readonly Tile[] Tiles = new Tile[Count];
        internal int Position, Energy = 40, Target = -1;
        internal bool Finished;
        internal int BattlesCompleted { get; private set; }
        // 只影响下一战的原生难度，不改变怪组、预算档或章节进度。
        internal int NextDifficulty => BattlesCompleted>=40 ? 5 : BattlesCompleted>=20 ? 4 : 3;
        static int X(int n) => n % Size;
        static int Y(int n) => n / Size;
        internal int Distance(int n) => Math.Abs(X(n)-X(Position))+Math.Abs(Y(n)-Y(Position));
        internal bool Explored(int n) => Visited[n] || Tiles[n]==Tile.Road || Tiles[n]==Tile.Clear;
        internal int Cost(int n) => (Explored(n) ? 1 : 2) - (Road[n] ? 1 : 0);
        internal bool Fight(int n) => Tiles[n] == Tile.Boss || Tiles[n] == Tile.Battle || Tiles[n] == Tile.Elite || Tiles[n] == Tile.Ambush || Tiles[n] == Tile.Blockade;
        internal bool Elite(int n) => Tiles[n] == Tile.Elite || Tiles[n] == Tile.Blockade;
        readonly Random rng;
        readonly int[] cells = Enumerable.Range(0,Count).ToArray();
        // 读档专用：不跑生成器，所有随机字段由 Restore 直接回填（生成后玩法不再使用 rng）。
        ExpeditionGrid() { rng=new Random(0); }
        internal static ExpeditionGrid Restore(ExpeditionSaveData d) {
            if(d==null) throw new FormatException("存档为空");
            if(d.Version!=1) throw new FormatException("存档版本不符");
            if(d.Heat==null || d.Road==null || d.Known==null || d.Visited==null || d.Tiles==null ||
               d.Heat.Length!=Count || d.Road.Length!=Count || d.Known.Length!=Count ||
               d.Visited.Length!=Count || d.Tiles.Length!=Count) throw new FormatException("地图数组长度无效");
            for(int i=0;i<Count;i++) {
                if(d.Heat[i]<1 || d.Heat[i]>5) throw new FormatException("热度越界");
                if(d.Tiles[i]<0 || d.Tiles[i]>(int)Tile.Boss) throw new FormatException("地块类型越界");
            }
            if(d.Position<0 || d.Position>=Count) throw new FormatException("位置越界");
            if(d.Energy<0 || d.Energy>40) throw new FormatException("体力越界");
            var g=new ExpeditionGrid();
            Array.Copy(d.Heat,g.Heat,Count);
            Array.Copy(d.Road,g.Road,Count);
            Array.Copy(d.Known,g.Known,Count);
            Array.Copy(d.Visited,g.Visited,Count);
            for(int i=0;i<Count;i++) g.Tiles[i]=(Tile)d.Tiles[i];
            g.Position=d.Position; g.Energy=d.Energy;
            g.Target=-1; g.Started=false;   // 只在非战斗检查点写盘
            g.Finished=d.Finished;
            g.BattlesCompleted=Math.Max(0,d.BattlesCompleted);
            g.Day=Math.Max(1,d.Day);
            if(d.CampHeat>=0) g.Camp=new ExpeditionCamp(d.CampHeat,d.CampLight,d.CampScouted,d.CampClosed);
            g.Loadout.Restore(d.LoadoutCapacity>0?d.LoadoutCapacity:200,Math.Max(0,d.LoadoutUsed));
            return g;
        }
        internal ExpeditionGrid(int seed)
        {
            rng = new Random(seed);
            // 连续热点叠加低频扰动，再按面积切层，不逐格掷热度。
            int a=rng.Next(Count), b=rng.Next(Count); double phase=rng.NextDouble()*6.28;
            double Field(int n,int p) => Math.Exp(-(Math.Pow(X(n)-X(p),2)+Math.Pow(Y(n)-Y(p),2))/24);
            var order=cells.OrderByDescending(n=>Field(n,a)+.78*Field(n,b)+.08*Math.Sin(X(n)*.63+phase)*Math.Cos(Y(n)*.57)).ToArray();
            // 3:3:2:2:1 的最大余数分配：70、70、47、46、23。
            for(int i=0;i<Count;i++) Heat[order[i]]=i<23?5:i<69?4:i<116?3:i<186?2:1;
            // 热度不变；无法同时满足投放、火堆和撤离条件时才重排道路。
            for(int attempt=0;;attempt++) {
                if(attempt==128) throw new InvalidOperationException("无法生成合法撤离布局，种子="+seed);
                DrawRoadPair();
                var spawn=Shuffle();
                int index=Array.FindIndex(spawn,n=>Road[n] && Heat[n]==1);
                if(index<0) continue;
                Position=spawn[index];
                Array.Clear(Tiles,0,Count);
                foreach(var group in cells.Where(n=>!Road[n]).GroupBy(Region)) {
                    var legal=group.ToArray();
                    Tiles[legal[rng.Next(legal.Length)]]=Tile.Fire;
                }
                // Boss 是战斗，不参与初始撤离点的间距/道路约束。
                if(!PlaceBosses() || !PlaceExits()) continue;
                break;
            }
            foreach(int n in Shuffle()) {
                if(Tiles[n]!=Tile.Unknown) continue;
                if(Road[n]) Tiles[n]=n==Position || rng.Next(3)!=0 ? Tile.Road : rng.Next(6)==0?Tile.Blockade:Tile.Ambush;
                else Tiles[n]=rng.Next(6)==0?Tile.Elite:Tile.Battle;
            }
            Reveal();
        }
        static int SquareDistance(int a,int b) => Math.Max(Math.Abs(X(a)-X(b)),Math.Abs(Y(a)-Y(b)));
        bool PlaceBosses()
        {
            for(int h=3;h<=5;h++) {
                int count=7-h;
                var choices=Shuffle().Where(n=>Heat[n]==h && !Road[n] && Tiles[n]==Tile.Unknown).Take(count).ToArray();
                if(choices.Length!=count) return false;
                foreach(int n in choices) Tiles[n]=Tile.Boss;
            }
            return true;
        }
        bool PlaceExits()
        {
            var roads=cells.Where(n=>Road[n]).ToArray();
            bool Available(int n) => !Road[n] && Tiles[n]==Tile.Unknown;
            // 所有撤离点离最近道路至少 2 格（含对角），仍可能被道路上的 2 格视野发现。
            var eligible=Shuffle().Where(n=>Available(n) && roads.All(r=>SquareDistance(n,r)>=2)).ToArray();
            var exits=new int[4];
            // 从随机顺序中回溯选满四点，全部遵守 5×5 互斥；再随机公开两个。
            bool Pick(int start,int count) {
                if(count==exits.Length) return true;
                for(int i=start;i<=eligible.Length-(exits.Length-count);i++) {
                    int n=eligible[i];
                    bool fits=true;
                    for(int k=0;k<count;k++) if(SquareDistance(n,exits[k])<=2) {fits=false;break;}
                    if(!fits) continue;
                    exits[count]=n;
                    if(Pick(i+1,count+1)) return true;
                }
                return false;
            }
            if(!Pick(0,0)) return false;
            exits=exits.OrderBy(n=>rng.Next()).ToArray();
            for(int i=0;i<exits.Length;i++) {
                Tiles[exits[i]]=Tile.Exit;
                Known[exits[i]]=i>=2;
            }
            return true;
        }
        int[] Shuffle() => cells.OrderBy(n=>rng.Next()).ToArray();
        void DrawRoadPair()
        {
            var a=new int[2*Size];var b=new int[2*Size];
            for(int pair=0;;pair++) {
                // 只重抽路径，不消耗特殊地块的重排次数。兜底为相隔至少8格的直路。
                bool straight=pair==128;
                int edge=rng.Next(4);
                int na=DrawRoad(a,edge,straight?rng.Next(1,4):rng.Next(1,Size-1),straight);
                int nb=DrawRoad(b,straight?edge:rng.Next(4),straight?rng.Next(Size-4,Size-1):rng.Next(1,Size-1),straight);
                bool fits=true;
                for(int i=0;i<na && fits;i++) for(int j=0;j<nb;j++)
                    if(SquareDistance(a[i],b[j])<=7){fits=false;break;}
                if(!fits)continue;
                Array.Clear(Road,0,Count);
                for(int i=0;i<na;i++) Road[a[i]]=true;
                for(int i=0;i<nb;i++) Road[b[i]]=true;
                return;
            }
        }
        int DrawRoad(int[] path,int edge,int lane,bool straight)
        {
            int length=0;
            int x=edge<2?lane:edge==2?0:Size-1, y=edge>=2?lane:edge==0?0:Size-1;
            int dx=edge<2?0:edge==2?1:-1, dy=edge>=2?0:edge==0?1:-1;
            bool turned=straight; path[length++]=y*Size+x;
            for(int step=1;;step++) {
                x+=dx; y+=dy; path[length++]=y*Size+x;
                if(x==0 || y==0 || x==Size-1 || y==Size-1) return length;
                if(!turned && TurnTenths(step)>0 && rng.Next(10)<TurnTenths(step)) {
                    int side=rng.Next(2)*2-1; (dx,dy)=(dy*side,dx*side); turned=true;
                }
            }
        }
        void Reveal() {
            Visited[Position]=true;
            foreach(int i in cells) if(Distance(i)<=2) Known[i]=true;
        }
        internal int Day { get; private set; }=1;
        internal ExpeditionCamp Camp { get; private set; }
        internal readonly ExpeditionLoadout Loadout=new ExpeditionLoadout();
        internal bool CanMove(int n) => Camp==null && !Finished && Target<0 && Distance(n)==1 && Energy>=Cost(n);
        internal void Move(int n) {
            if(!CanMove(n)) return;
            Energy-=Cost(n);
            if(Energy==0) { Finished=true; return; }
            if(Fight(n)) { Target=n; return; }
            Position=n; Reveal();
        }
        internal bool Started { get; private set; }
        internal const int DefeatCost=5;
        internal void StartBattle() { if(Target>=0) Started=true; }
        internal bool LoseBattle() {
            if(Target<0) return false;
            Energy=Math.Max(0,Energy-DefeatCost);
            Finished=Energy==0;
            Target=-1; Started=false;
            return true;
        }
        internal void CancelBattle() {
            if(Target<0 || Started) return;
            Energy+=Cost(Target); Target=-1;
        }
        internal void Win() {
            if(Target<0) return;
            Position=Target; Target=-1; Started=false; BattlesCompleted++;
            bool extraction=Tiles[Position]==Tile.Boss && Heat[Position]==5;
            Tiles[Position]=extraction?Tile.Exit:Road[Position]?Tile.Road:Tile.Clear;
            Reveal();
        }
        internal bool EnterCamp() {
            if(Finished || Target>=0 || Tiles[Position]!=Tile.Fire || Camp!=null) return false;
            Camp=new ExpeditionCamp(Heat[Position]);return true;
        }
        internal bool ScoutCamp() {
            if(Camp==null || !Camp.Spend(ExpeditionCamp.Scout)) return false;
            foreach(int i in cells) if(SquareDistance(i,Position)<=3) Known[i]=true;
            return true;
        }
        internal void Rest() {
            if(Camp==null) return;
            Energy+=Camp.Recovery(Energy);Camp.Close();Camp=null;
            Tiles[Position]=Tile.Clear;Day++;
        }
    }
}
