using System;
using UnityEngine;
using UnityEngine.UI;
using Tile = Wander.ExpeditionGrid.Tile;

namespace Wander
{
    internal static partial class ExpeditionMap
    {
        static readonly RectTransform[] bossIcons=new RectTransform[ExpeditionGrid.Count];
        static RectTransform bossPreview;
        static int previewIndex=-1;
        static Sprite circle;
        static RectTransform BossIcon(Transform parent,int n,float size)
        {
            var layer=Rect(parent,"Boss",0,0,48,48);
            layer.localScale=new Vector3(size/48,size/48,1);
            if(circle==null) {
                var t=PawnTexture;
                circle=Sprite.Create(t,new UnityEngine.Rect(0,0,t.width,t.height),new Vector2(.5f,.5f));
            }
            var rim=Box(layer,0,5,34,34,Color.white);
            rim.sprite=circle;rim.raycastTarget=false;
            rim.gameObject.AddComponent<Mask>().showMaskGraphic=false;
            Box(rim.transform,0,0,34,34,new Color32(122,28,23,255)).raycastTarget=false;
            var group=Plan(n).BossGroup;
            if(group!=null && group.Entries.Count>0) {
                var face=group.Entries.FindLast(e=>e.Spawn=="end") ?? group.Entries[group.Entries.Count-1];
                var id=(ZombieType)face.Zombie;
                var sprites=GameAPP.resourcesManager.zombieSprites;
                if(sprites!=null && sprites.ContainsKey(id) && sprites[id]!=null) {
                    var portrait=Box(rim.transform,0,0,30,30,Color.white);
                    portrait.sprite=sprites[id];portrait.preserveAspect=true;portrait.raycastTarget=false;
                } else {
                    Label(rim.transform,0,0,13,"B").rectTransform.sizeDelta=new Vector2(28,28);
                    Plugin.Log.LogWarning($"[远征] 头像未登记：{group.Name} {id}");
                }
            }
            Box(layer,0,-19,48,10,new Color32(52,22,18,255)).raycastTarget=false;
            Label(layer,0,-19,7,"Boss战斗").rectTransform.sizeDelta=new Vector2(48,11);
            return layer;
        }
        static void UpdateBossIcon(int n,bool visible)
        {
            if(!visible && bossIcons[n]==null) return;
            if(bossIcons[n]==null) bossIcons[n]=BossIcon(art[n].transform,n,48);
            bossIcons[n].gameObject.SetActive(visible);
        }
        static void UpdateBossPreview(int n)
        {
            if(n==previewIndex) return;
            if(bossPreview!=null) UnityEngine.Object.Destroy(bossPreview.gameObject);
            previewIndex=n;
            if(map.Known[n] && map.Tiles[n]==Tile.Boss) bossPreview=BossIcon(preview.transform,n,174);
        }
        static void ClearBossIcons()
        {
            Array.Clear(bossIcons,0,bossIcons.Length);previewIndex=-1;bossPreview=null;
        }
    }
}
