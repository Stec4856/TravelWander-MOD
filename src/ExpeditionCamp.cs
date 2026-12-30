using System;
namespace Wander
{
    internal sealed class ExpeditionCamp
    {
        internal const int MaxLight=12, Fuse=2, Repair=3, Scout=4, Reinforce=6, Explore=8;
        internal readonly int Heat;
        internal int Light { get; private set; }=MaxLight;
        internal bool Scouted { get; private set; }
        internal bool Closed { get; private set; }
        internal int ReinforcementPoints => 20*Heat*Heat;
        internal ExpeditionCamp(int heat) { Heat=heat; }
        internal ExpeditionCamp(int heat,int light,bool scouted,bool closed) {
            Heat=heat; Light=Math.Max(0,Math.Min(MaxLight,light)); Scouted=scouted; Closed=closed;
        }
        internal bool Allowed(int quality) => quality>=0 && (quality<=2 || (quality<=4 && Heat>3));
        internal bool Can(int cost) => !Closed && Light>=cost && (cost==Fuse || cost==Repair || cost==Explore || cost==Reinforce || (cost==Scout && !Scouted));
        internal bool Spend(int cost) {
            if(!Can(cost)) return false;
            if(cost==Scout) Scouted=true;
            Light-=cost;return true;
        }
        internal int Recovery(int energy) => Math.Min(40-energy,Light*40/10);
        internal void Close() {Light=0;Closed=true;}
    }
    internal sealed class ExpeditionLoadout
    {
        static readonly int[] costs={10,20,50,150,250,500};
        internal int Capacity { get; private set; }
        internal int Used { get; private set; }
        internal ExpeditionLoadout(int stations=0) { Capacity=200; }
        internal void Restore(int capacity,int used) { Capacity=capacity; Used=used; }
        internal static int Cost(int quality) => quality>=0 && quality<costs.Length ? costs[quality] : -1;
        internal bool TryReserve(int quality, bool initial) {
            if(initial) return true;
            int cost=Cost(quality);
            if(cost<0 || Used+cost>Capacity) return false;
            Used+=cost;return true;
        }
    }
}
