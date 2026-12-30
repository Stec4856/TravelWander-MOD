using System.Collections.Generic;

namespace Wander
{
    /// <summary>远征卡组存档 DTO（WanderCard.json），结构与 Wander.json 一致：Version + 列表。</summary>
    public sealed class ExpeditionCardData
    {
        public int Version { get; set; } = 1;
        public List<string> Cards { get; set; } = new List<string>();
    }

    /// <summary>远征关卡信息存档 DTO（WanderSave.json）。卡组另存 WanderCard.json。</summary>
    public sealed class ExpeditionSaveData
    {
        public int Version { get; set; } = 1;
        public int TutorialStep { get; set; }
        public int TeamIndex { get; set; } = -1;
        public int Position { get; set; }
        public int Energy { get; set; }
        public int Target { get; set; } = -1;
        public bool Finished { get; set; }
        public int BattlesCompleted { get; set; }
        public int Day { get; set; } = 1;
        public int[] Heat { get; set; }
        public bool[] Road { get; set; }
        public bool[] Known { get; set; }
        public bool[] Visited { get; set; }
        public int[] Tiles { get; set; }
        public int LoadoutUsed { get; set; }
        public int LoadoutCapacity { get; set; } = 200;
        public int CampHeat { get; set; } = -1;
        public int CampLight { get; set; }
        public bool CampScouted { get; set; }
        public bool CampClosed { get; set; }

        /// <summary>已生成过的节点方案（怪组/Boss/场景/精英），避免大退后重掷。</summary>
        public List<ExpeditionPlanData> Plans { get; set; } = new List<ExpeditionPlanData>();
    }

    public sealed class ExpeditionPlanData
    {
        public int Node { get; set; }
        public int Chapter { get; set; }
        public int NodeIndex { get; set; }
        public int Scene { get; set; }
        public string MapGroupId { get; set; } = "";
        public int MaxWave { get; set; }
        public bool Elite { get; set; }
        public List<string> GroupIds { get; set; } = new List<string>();
        public string BossGroupId { get; set; } = "";
    }
}
