using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
namespace Wander {
    internal static partial class ExpeditionMap {
        static void StartSupport(GardenSave data){
            var picks=new List<int>(data.Support);
            int page=0;
            var sheet=Box(garden,0,0,1920,1080,new Color(.09f,.15f,.04f,.96f)).rectTransform;
            var left=Plank(sheet,-462,37,910,930,wood).rectTransform;
            var right=Plank(sheet,472,37,870,930,wood).rectTransform;
            GardenText(left,0,420,800,34,"植物仓库  ·  点击装配或卸下");
            GardenText(right,0,420,800,34,"支援队伍  ·  点击卸下");
            GardenButton(sheet,-796,-470,222,67,"返回",OpenHome);
            RectTransform list=null,team=null;
            void Remove(RectTransform rt){if(rt!=null){rt.gameObject.SetActive(false);UnityEngine.Object.Destroy(rt.gameObject);}}
            void Toggle(int index){
                if(!picks.Remove(index)){
                    if(picks.Count>=GardenSave.SupportSlots){Splash.Show("最多装配 12 张卡");return;}
                    picks.Add(index);
                }
                Draw();
            }
            void Slot(RectTransform host,float x,float y,int index,bool large){
                float w=large?183:137,h=large?175:121;
                if(index>=data.Warehouse.Count || index<0){Box(host,x,y,w,h,ink);return;}
                var card=WanderCard.Parse(data.Warehouse[index]);bool chosen=!large && picks.Contains(index);
                var tile=QualityTile(host,x,y,w,h,card.Type,chosen);
                var portrait=Rect(tile,"Plant",large?-37:-29,15,large?89:55,large?125:73);
                GardenCard(portrait,card.Type,portrait.sizeDelta.x,portrait.sizeDelta.y,0);
                float tx=large?45:28;
                var name=GardenText(tile,tx,large?37:27,large?72:57,large?22:17,CampfireUi.NameOf(card.Type));
                name.rectTransform.sizeDelta=new Vector2(large?72:57,large?74:47);name.color=ink;
                GardenText(tile,tx,large?-17:-10,large?73:57,large?20:16,$"{card.Durability}/{card.MaxDurability}").color=ink;
                int cost=GardenSave.Price(card.Type);
                var strip=Box(tile,0,large?-60:-38,w-16,large?36:28,chosen?leaf:ink);
                GardenText(strip.transform,0,0,w-20,large?22:17,chosen?"已装配":cost>0?"战备 "+cost:"未定价");
                Click(Box(tile,0,0,w,h,Color.clear),()=>SafeGarden(()=>Toggle(index)));
            }
            void Draw(){
                Remove(list);Remove(team);
                list=Rect(left,"Warehouse",0,0,910,930);
                team=Rect(right,"Support",0,0,870,930);
                for(int i=0;i<36;i++)Slot(list,(i%6-2.5f)*148,313-i/6*130,page*36+i,false);
                for(int i=0;i<12;i++)Slot(team,(i%4-1.5f)*201,283-i/4*191,i<picks.Count?picks[i]:-1,true);
                GardenButton(list,-233,-428,186,52,"上一页",()=>{if(page>0){page--;Draw();}});
                GardenText(list,0,-428,210,25,$"{page+1} / 12");
                GardenButton(list,233,-428,186,52,"下一页",()=>{if(page<11){page++;Draw();}});
                int cost=data.SupportCost(picks);bool ok=cost>=0 && cost<=GardenSave.SupportLimit;
                GardenText(team,0,-236,800,26,"开新远征时随队出发，继续已有远征不带入");
                var total=GardenText(team,0,-307,800,34,$"支援 {picks.Count}/12     战备 "+(cost<0?"无效":cost+" / 200"));
                if(!ok)total.color=new Color32(255,150,120,255);
                var face=Plank(team,0,-395,494,83,ok?leaf:ink);
                GardenText(face.transform,0,0,455,32,ok?"确认装配":cost<0?"卡牌不可用":"战备超额  +"+(cost-200));
                Click(face,()=>SafeGarden(()=>{
                    var current=GardenSave.Read();
                    if(!current.Warehouse.SequenceEqual(data.Warehouse))throw new InvalidOperationException("仓库已变化，请返回后重新装配");
                    current.CheckSupport(picks);current.Support=new List<int>(picks);current.Write();OpenHome();
                })).interactable=ok;
            }
            Draw();
        }
    }
}
