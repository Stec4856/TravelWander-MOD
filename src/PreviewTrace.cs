using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Wander
{
    // 只读：不重新生成波表，不调创建函数，不修改原生集合；同一关卡号重复进关用序号区分。
    internal static class PreviewTrace
    {
        static int serial, due=-1, boardId, calls;
        static bool active;
        static GameLevel.LevelData submittedLevel;
        static readonly HashSet<int> expected=new HashSet<int>();
        static readonly Dictionary<int,int> models=new Dictionary<int,int>();
        static readonly HashSet<int> requested=new HashSet<int>();
        static string Tag => $"[预览监听#{serial}]";
        internal static bool Active => active && Plugin.InWanderRun;
        static string Ids(IEnumerable<int> ids) => "["+string.Join(",",ids.OrderBy(x=>x))+"]";
        internal static void Reset() { active=false;submittedLevel=null;due=-1;models.Clear();expected.Clear();requested.Clear(); }
        internal static void Begin(NodePlan plan, GameLevel.LevelData level)
        {
            Reset();
            if(!Plugin.InWanderRun || plan==null) return;
            try {
                serial++;calls=0;boardId=0;
                var groups=new List<ZombieGroups.Group>(plan.Groups);
                if(plan.BossGroup!=null) groups.Add(plan.BossGroup);
                foreach(var g in groups) foreach(var e in g.Entries) expected.Add(e.Zombie);
                submittedLevel=level;
                active=true;
                Plugin.Log.LogInfo($"{Tag} 关卡={Plugin.CurrentLevelNumber} 场景={plan.Scene} 组="+string.Join("; ",groups.Select(g=>g.Name+Ids(g.Entries.Select(e=>e.Zombie)))));
                var submitted=new List<int>();var pool=level.SpawnZombies;
                for(int i=0;i<pool.Count;i++) submitted.Add((int)pool[i]);
                var waves=new HashSet<int>();var ordered=level.OrderedSpawns;
                if(ordered!=null) for(int i=0;i<ordered.Count;i++) {
                    var row=ordered[i].zombies;
                    if(row!=null) for(int j=0;j<row.Count;j++) waves.Add((int)row[j]);
                }
                Plugin.Log.LogInfo($"{Tag} SpawnZombies=[{string.Join(",",submitted)}] 提交缺失={Ids(expected.Except(submitted))} 波表去重={Ids(waves)} 未入波表={Ids(expected.Except(waves))}");
            } catch(Exception e) { Warn("提交",e); }
        }
        static void Warn(string stage,Exception e) => Plugin.Log.LogWarning($"{Tag} {stage}读取失败: {e.Message}");
        internal static void Native(string stage)
        {
            if(!Active) return;
            try {
                var pool=submittedLevel.SpawnZombies;
                var now=new List<int>();
                if(pool!=null) for(int i=0;i<pool.Count;i++) now.Add((int)pool[i]);
                Plugin.Log.LogInfo($"{Tag} {stage} 回读原关卡 SpawnZombies={Ids(now)} 缺失={Ids(expected.Except(now))}");
                var types=InitZombieList.zombieTypeList;var spawns=InitZombieList.zombieToSpawns;
                var check=new HashSet<int>(expected){6,7,9,37};
                string Set(Il2CppSystem.Collections.Generic.HashSet<ZombieType> set) => set==null?"null":$"总{set.Count} 命中{Ids(check.Where(id=>set.Contains((ZombieType)id)))}";
                Plugin.Log.LogInfo($"{Tag} {stage} zombieTypeList={Set(types)} zombieToSpawns={Set(spawns)}");
            } catch(Exception e) { Warn(stage,e); }
        }
        internal static void Created(ZombieType type,GameObject obj,Transform parent,Vector2 pos)
        {
            if(!Active) return;
            try {
                int id=(int)type;requested.Add(id);calls++;
                if(obj!=null) models[obj.GetInstanceID()]=id;
                if(calls<=64 || (calls<=128 && (id==6 || id==7 || id==9 || id==37)))
                    Plugin.Log.LogInfo($"{Tag} 创建 ID={id}({type}) 父级={(parent==null?"null":parent.name)} 坐标={pos} 结果="+(obj==null?"null":$"{obj.name}#{obj.GetInstanceID()} 激活={obj.activeInHierarchy}"));
                due=Time.frameCount+5;
            } catch(Exception e) { Warn("模型",e); }
        }
        internal static void Schedule(string stage)
        {
            if(!Active) return;
            try { Native(stage);due=Time.frameCount+10; } catch(Exception e) { Warn(stage,e); }
        }
        internal static void Tick(Board board)
        {
            if(!Active || due<0 || Time.frameCount<due) return;
            due=-1;Snapshot(board,"延迟快照");
        }
        internal static void Snapshot(Board board,string stage)
        {
            if(!Active) return;
            try {
                if(board==null || board.boardEntity==null) {Plugin.Log.LogInfo($"{Tag} {stage} 无棋盘实体");return;}
                if(boardId!=0 && boardId!=board.GetInstanceID()) return;
                boardId=board.GetInstanceID();
                var items=board.boardEntity.zombiePreviews;
                if(items==null) {Plugin.Log.LogInfo($"{Tag} {stage} zombiePreviews=null");return;}
                var details=new List<string>();var retained=new HashSet<int>();
                for(int i=0;i<items.Count;i++) {
                    var obj=items[i];if(obj==null){details.Add("null");continue;}
                    int key=obj.GetInstanceID();string label="?";
                    if(models.TryGetValue(key,out int id)) {label=id.ToString();retained.Add(id);}
                    details.Add($"{label}:{obj.name}#{key}/{(obj.activeInHierarchy?"开":"关")}");
                }
                Plugin.Log.LogInfo($"{Tag} {stage} 创建次数={calls} 未请求={Ids(expected.Except(requested))} 棋盘未匹配={Ids(expected.Except(retained))} zombiePreviews({items.Count})={string.Join(",",details)}");
            } catch(Exception e) { Warn(stage,e); }
        }
    }
    [HarmonyPatch(typeof(InitZombieList),"InitZombie")]
    public static class PreviewInitTrace { static void Postfix() => PreviewTrace.Schedule("原生名单初始化后"); }
    [HarmonyPatch(typeof(CreateZombie),"CreateZombiePreview")]
    public static class PreviewModelTrace {
        static void Postfix(ZombieType __0,Transform __2,Vector2 __3,GameObject __result) => PreviewTrace.Created(__0,__result,__2,__3);
    }
    [HarmonyPatch(typeof(InGameUI),"Start")]
    public static class PreviewUiTrace { static void Postfix() => PreviewTrace.Schedule("选卡界面启动"); }
    [HarmonyPatch(typeof(InGameUI),"OnLookZombieButtonClicked")]
    public static class PreviewLookTrace { static void Postfix() => PreviewTrace.Schedule("查看僵尸"); }
    [HarmonyPatch(typeof(InGameUI),"OnStartBattleButtonClick")]
    public static class PreviewStartTrace { static void Prefix() { if(PreviewTrace.Active) PreviewTrace.Snapshot(Board.Instance,"开战前"); } }
}
