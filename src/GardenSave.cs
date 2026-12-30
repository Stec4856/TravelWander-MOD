// GardenSave.cs —— 旅行：流浪 / 大花园数据与交易
// 职责：保存仓库、卡包、支援队伍和商店库存，处理买卖与出队。
// 内容地图：
//   · ShopCardDurability：商店新卡的满耐久，预览和实际入库共用。
//   · SupportCost / CheckSupport：核对支援名单、卡片状态与预算。
//   · Deploy / Reinforce：从仓库调卡，分别用于开局支援和途中增援。
//   · Trade：买入时创建新卡，卖出时维护仓库及支援索引。
//   · Locks / DropLock：锁定索引，删卡时同步平移；锁定卡禁止出售。
//   · BulkPick / SellBulk：一键出售白卡/绿卡（品质 0/1），排除锁定与支援中。
// 已入库卡片的耐久由 WanderCard 单独保存，不随商店设置变化。

using System;
using System.IO;
using System.Text.Json;
using System.Collections.Generic;
using System.Linq;
namespace Wander {
    internal sealed class GardenSave {
        // 调整商店新卡耐久只改这里，不影响初始队伍和战利品。
        internal const int ShopCardDurability = 5;

        public GardenSave() {}
        public int Version {get;set;}=1;
        public List<string> Warehouse {get;set;}=new List<string>();
        public List<string> Pack {get;set;}=new List<string>();
        public List<int> Support {get;set;}=new List<int>();
        // 锁定的仓库索引：被锁定的卡不能单卖也不能被一键出售；随删卡同步平移。
        public List<int> Locks {get;set;}=new List<int>();
        // 仓库删除一格后调用：去掉该格锁并平移后面的锁索引。
        void DropLock(int removed){
            Locks.Remove(removed);
            for(int j=0;j<Locks.Count;j++)if(Locks[j]>removed)Locks[j]--;
        }
        internal const int SupportSlots=12, SupportLimit=200;
        internal int SupportCost(List<int> picks,int slots=SupportSlots){
            if(picks==null || picks.Count>slots || picks.Distinct().Count()!=picks.Count) return -1;
            int sum=0;
            foreach(int i in picks){
                if(i<0 || i>=Warehouse.Count)return -1;
                var card=WanderCard.Parse(Warehouse[i]);
                if(card==null || card.Durability<=0 || Price(card.Type)<=0)return -1;
                sum+=Price(card.Type);
            }
            return sum;
        }
        internal void CheckSupport(List<int> picks){
            int cost=SupportCost(picks);
            if(cost<0 || cost>SupportLimit)throw new InvalidOperationException("请重新配置支援队伍");
        }
        internal void Deploy(List<WanderCard> team){
            CheckSupport(Support);
            long id=team.Count==0?1:team.Max(c=>c.Id)+1;
            foreach(int i in Support){
                var card=WanderCard.Parse(Warehouse[i]);card.Id=id++;card.Initial=false;team.Add(card);
            }
            foreach(int i in Support.OrderByDescending(n=>n)){Warehouse.RemoveAt(i);DropLock(i);}
            Support.Clear();Pack=team.Select(c=>c.ToLine()).ToList();Write();
        }
        internal int Reinforce(List<WanderCard> team,List<int> picks,int budget,long nextId){
            int cost=SupportCost(picks,Capacity);
            if(cost<=0 || cost>budget || picks.Any(Support.Contains))throw new InvalidOperationException("增援名单无效或超过战备");
            var batch=picks.Select(i=>WanderCard.Parse(Warehouse[i])).ToList();
            foreach(var card in batch){card.Id=nextId++;card.Initial=false;}
            foreach(int i in picks.OrderByDescending(n=>n)){
                Warehouse.RemoveAt(i);DropLock(i);
                for(int j=0;j<Support.Count;j++)if(Support[j]>i)Support[j]--;
            }
            Pack=team.Concat(batch).Select(c=>c.ToLine()).ToList();Write();
            team.AddRange(batch);return cost;
        }
        public int[] Stock {get;set;}=Array.Empty<int>();
        public int Refreshes {get;set;}=3;
        public long Clock {get;set;}=DateTime.UtcNow.Ticks;
        internal const int Capacity=432;
        internal const long Period=TimeSpan.TicksPerHour*6;
        static string FileName=>Path.Combine(SaveInfo.GetDataPath(),"Wander.json");
        internal static GardenSave Read(){
            var file=FileName;
            if(!File.Exists(file)) return new GardenSave();
            var s=JsonSerializer.Deserialize<GardenSave>(File.ReadAllText(file));
            if(s==null || s.Version!=1 || s.Warehouse==null || s.Warehouse.Count>Capacity || s.Pack==null || s.Stock==null || (s.Stock.Length!=0 && s.Stock.Length!=8) || s.Refreshes<0 || s.Refreshes>3 || s.Clock<=0 || s.Warehouse.Any(x=>WanderCard.Parse(x)==null)) throw new InvalidDataException("流浪存档格式错误，未覆盖原档");
            // 旧档没有 Locks 字段时保留空表；越界/重复索引直接清理，不判坏档。
            s.Locks??=new List<int>();
            s.Locks=s.Locks.Where(i=>i>=0 && i<s.Warehouse.Count).Distinct().ToList();
            return s;
        }
        internal void Write(){
            var file=FileName;var tmp=file+".tmp";
            var text=JsonSerializer.Serialize(this);
            File.WriteAllText(tmp,text);
            if(File.Exists(file)) File.Replace(tmp,file,file+".bak"); else File.Move(tmp,file);
        }
        internal void Refill(long now){
            if(Refreshes==3)return;
            long count=(now-Clock)/Period;
            if(count<=0)return;
            Refreshes=(int)Math.Min(3L,Refreshes+count);
            Clock=Refreshes==3?now:Clock+count*Period;
        }
        internal long SecondsLeft(long now){
            Refill(now);
            if(Refreshes==3)return 0;
            long left=Period-Math.Max(0,now-Clock);
            return (left+TimeSpan.TicksPerSecond-1)/TimeSpan.TicksPerSecond;
        }
        internal void Roll(bool refresh){
            long now=DateTime.UtcNow.Ticks;Refill(now);
            if(refresh && Refreshes==0)throw new InvalidOperationException("刷新次数不足");
            var next=new int[8];var prior=DifficultyKit.Current;
            try {
                DifficultyKit.Current=Difficulty.Easy;
                for(int i=0;i<8;i++){
                    var t=PlantTraits.RollDrop(2,0);
                    if(t==PlantType.Nothing || Price(t)<=0)throw new InvalidOperationException("商店掉落池无效");
                    next[i]=(int)t;
                }
            } finally {DifficultyKit.Current=prior;}
            if(refresh){if(Refreshes==3)Clock=now;Refreshes--;}
            Stock=next;Write();
        }
        internal static int Price(PlantType t)=>ExpeditionLoadout.Cost(PlantTraits.Quality(t));
        internal void Trade(bool buy,int index,string expected){
            var save=SaveInfo.Instance;
            if(save==null || !save.playerSavingAllowed)throw new InvalidOperationException("当前不可保存金币");
            int old=TreasureData.treasureMoney,delta;
            if(buy){
                if(Warehouse.Count>=Capacity)throw new InvalidOperationException("仓库已满");
                if(Stock[index]==-1 || Stock[index].ToString()!=expected)throw new InvalidOperationException("商品已变更");
                var type=(PlantType)Stock[index];int price=Price(type);
                if(price<=0 || old<price)throw new InvalidOperationException("金币不足或定价无效");
                // 新卡满耐久入库。后续消耗只减少当前值，不降低上限。
                var purchasedCard = new WanderCard
                {
                    Type = type,
                    Durability = ShopCardDurability,
                    MaxDurability = ShopCardDurability
                };
                Warehouse.Add(purchasedCard.ToLine());
                Stock[index]=-1;delta=-price;
            } else {
                if(Warehouse[index]!=expected)throw new InvalidOperationException("卡片已变更");
                delta=Price(WanderCard.Parse(expected).Type)/2;
                if(delta<=0)throw new InvalidOperationException("该植物暂未定价");
                if(Support.Contains(index))throw new InvalidOperationException("已装配，请先从支援队伍卸下");
                if(Locks.Contains(index))throw new InvalidOperationException("这张卡已锁定，无法出售");
                Warehouse.RemoveAt(index);DropLock(index);
                for(int j=0;j<Support.Count;j++)if(Support[j]>index)Support[j]--;
            }
            int balance=checked(old+delta);
            Write();
            try {TreasureData.treasureMoney=balance;save.SavePlayerData();}
            catch {TreasureData.treasureMoney=old;File.Copy(FileName+".bak",FileName,true);throw;}
        }
        // 一键出售的候选：白卡/绿卡（品质 0/1），排除锁定、支援中与无价卡。
        internal List<int> BulkPick(){
            var picks=new List<int>();
            for(int i=0;i<Warehouse.Count;i++){
                if(Support.Contains(i) || Locks.Contains(i))continue;
                var card=WanderCard.Parse(Warehouse[i]);
                int q=PlantTraits.Quality(card.Type);
                if((q==0 || q==1) && Price(card.Type)/2>0)picks.Add(i);
            }
            return picks;
        }
        // 批量卖出白卡/绿卡：一次落盘、一次金币结算，失败回滚与 Trade 相同。
        internal int SellBulk(out int sold){
            var save=SaveInfo.Instance;
            if(save==null || !save.playerSavingAllowed)throw new InvalidOperationException("当前不可保存金币");
            var picks=BulkPick();
            sold=picks.Count;
            if(sold==0)throw new InvalidOperationException("没有可出售的白卡/绿卡");
            int old=TreasureData.treasureMoney;
            int delta=picks.Sum(i=>Price(WanderCard.Parse(Warehouse[i]).Type)/2);
            foreach(int i in picks.OrderByDescending(n=>n)){
                Warehouse.RemoveAt(i);DropLock(i);
                for(int j=0;j<Support.Count;j++)if(Support[j]>i)Support[j]--;
            }
            int balance=checked(old+delta);
            Write();
            try {TreasureData.treasureMoney=balance;save.SavePlayerData();}
            catch {TreasureData.treasureMoney=old;File.Copy(FileName+".bak",FileName,true);throw;}
            return delta;
        }
    }
}
