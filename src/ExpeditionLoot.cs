using System;
namespace Wander
{
    internal static class ExpeditionLoot
    {
        internal static int RedWeight(int tier,bool boss) => boss ? Math.Max(0,5*(tier-4)) : 0;
        internal static int Bonus(bool boss,bool elite) => boss?2:elite?1:0;
        internal static int Count(Random random,bool boss,bool elite) => boss || elite ? random.Next(8,13) : random.Next(6,9);
        internal static int Columns(int total,int row) => Math.Min(6,total-row*6);
        internal static float X(int index,int total) => (index%6-(Columns(total,index/6)-1)*.5f)*206f;
        internal static float Y(int index,int total) => (total<=6?60f:214f)-index/6*310f;
    }
}
