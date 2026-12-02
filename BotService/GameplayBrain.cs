using System;
using System.Collections.Generic;
using System.Linq;
using BotContracts;

namespace BotService
{
    // Pure decisions, one unresolved command per role. No game assemblies or asset mutation here.
    internal sealed class GameplayBrain
    {
        internal readonly GameplayPlan Plan;
        internal Request Pending;
        internal bool QueryPendingEquip;
        internal string State = "Town";
        internal string HaltReason, WaitReason;
        internal int Deaths, Cycles;
        int waypoint, errors;
        bool deadSeen;
        DateTime retryAt;
        readonly Dictionary<uint,DateTime> avoided = new Dictionary<uint,DateTime>();
        Action completed;
        CandidateView focus; DateTime focusUntil; long? emptyScanStart;
        internal GameplayBrain(GameplayPlan plan) { Plan=plan; }
        // Movement reserves a target only for the bounded focus window; a slow or unsent
        // MoveTo must not exclude nearby peers indefinitely. Keep unresolved interactions owned.
        internal uint ClaimedTarget(DateTime now) { return State=="Hunt" && HaltReason==null && (Pending?.Action=="Attack" || Pending?.Action=="Loot" || now<focusUntil) ? focus?.ObjectId ?? 0 : 0; }
        internal void Complete(CommandResult result,DateTime now)
        {
            if(result.State=="Running" || result.State=="Accepted") return;
            if(result.State=="Unknown" || result.Code==Codes.NeedsObservation) { HaltReason="Command history lost; inspect before restarting."; Pending=null; return; }
            if(result.State=="Succeeded") {
                // Movement may outlast the focus TTL. Allow one bounded observation window after
                // arrival; the server still validates target identity, distance and ownership.
                if(Pending?.Action=="MoveTo" && focus!=null && Protocol.Json().Deserialize<GameplayIntent>(Pending.Payload).TargetId==focus.ObjectId) focusUntil=now.AddSeconds(3);
                errors=0; if(Pending?.Action=="Attack" || Pending?.Action=="Loot") focus=null; completed?.Invoke(); }
            else
            {
                if(Pending?.Action=="MoveTo" || Pending?.Action=="Attack" || Pending?.Action=="Loot")
                { var intent=Protocol.Json().Deserialize<GameplayIntent>(Pending.Payload); if(intent.TargetId!=0) avoided[intent.TargetId]=now.AddSeconds(10); }
                focus=null; WaitReason="Rejected:"+result.Code;
                if(++errors>=3) HaltReason="Repeated gameplay rejection: "+result.Code;
                retryAt=now.AddSeconds(2);
            }
            Pending=null; completed=null;
        }
        internal Request Decide(Observation o, DateTime now, ISet<uint> claimedTargets=null)
        {
            if(HaltReason!=null || Pending!=null || o?.Gameplay==null || now<retryAt) return null;
            foreach(var id in avoided.Where(x=>x.Value<=now).Select(x=>x.Key).ToArray()) avoided.Remove(id);
            var s=o.Gameplay; var g=Plan; WaitReason=null;
            if(State!="Hunt") emptyScanStart=null;
            if(o.Dead)
            {
                if(!deadSeen) { Deaths++; deadSeen=true; State="Town"; waypoint=0; focus=null; avoided.Clear(); }
                if(Deaths>=g.MaxDeaths) { HaltReason="Death limit reached."; return null; }
                return Command("Revive");
            }
            deadSeen=false;
            if(now.Hour<g.StartHourUtc || now.Hour>=g.EndHourUtc)
            {
                if(o.MapId==g.TownMapId && Near(o,g.TownX,g.TownY,2)) { WaitReason="OutsideActivityHours"; return null; }
                if(State!="Return") { State="Return"; waypoint=0; }
            }
            if((State=="Hunt" || State=="Outbound") && (s.Items.Any(x=>x.Ref?.Container=="Equipment" && x.MaxDurability>0 && x.Durability<x.MaxDurability/4) || o.HP*100L<=(long)s.MaxHP*g.ReturnHPPercent || s.PvPThreat || s.FreeSlots<g.MinimumFreeSlots || g.Supplies.Any(r=>Count(s,r.ItemId)<r.MinimumCount))) { State="Return"; waypoint=0; }
            if(State=="Return")
            {
                if(o.MapId==g.TownMapId && Near(o,g.TownX,g.TownY,2)) { State="Town"; waypoint=0; }
                else
                {
                    var recall=s.Items.FirstOrDefault(x=>x.ItemId==g.RecallItemId && x.Ref?.Container=="Inventory");
                    if(recall!=null && o.MapId!=g.TownMapId) return Command("Return",item:recall.Ref);
                    return Route(o,g.Inbound,g.TownMapId,g.TownX,g.TownY,()=> { State="Town"; waypoint=0; });
                }
            }
            if(State=="Town")
            {
                if(o.MapId!=g.TownMapId) { State="Return"; waypoint=0; return null; }
                var receipt=s.Mail.FirstOrDefault(m=>m.Ref!=null && m.Gold<=int.MaxValue);
                if(receipt!=null) return Command("CollectMail",new GameplayIntent{MailId=receipt.Id},Copy(receipt.Ref,(int)receipt.Gold));
                // Preserve matching listings across restarts. Reprice only after observing
                // a real listing at a different configured fixed price, using ordinary cancellation.
                var repriced=s.Listings.FirstOrDefault(l=>l.Ref!=null && g.Sales.Any(rule=>rule.Destination=="Market" && rule.ItemId==l.ItemId && rule.Price!=l.Price));
                if(repriced!=null)
                {
                    if(!s.SafeZone) { HaltReason="Consignment requires safe town coordinates."; return null; }
                    return Command("CancelConsign",new GameplayIntent{ListingId=repriced.Id},Copy(repriced.Ref,(int)repriced.Quantity));
                }
                foreach(var rule in g.Sales)
                {
                    if(rule.Destination=="Market" && s.Listings.Length>=g.MaxListings) continue;
                    var item=s.Items.FirstOrDefault(x=>x.ItemId==rule.ItemId && x.Ref?.Container=="Inventory" && !x.Locked && Count(s,x.ItemId)>rule.KeepCount);
                    if(item==null) continue;
                    int quantity=(int)Math.Min(item.Quantity,Count(s,item.ItemId)-rule.KeepCount);
                    if(rule.Destination=="NPC") { var open=Npc(o,rule.RouteKey); if(open!=null || HaltReason!=null) return open; }
                    else if(!s.SafeZone) { HaltReason="Consignment requires safe town coordinates."; return null; }
                    return Command(rule.Destination=="NPC"?"Sell":"Consign",new GameplayIntent{RouteKey=rule.RouteKey,Price=rule.Price},Copy(item.Ref,quantity));
                }
                foreach(var e in g.Equipment)
                {
                    if(s.Items.Any(x=>x.Ref?.Container=="Equipment" && x.Ref.Slot==e.Slot && x.ItemId==e.ItemId)) continue;
                    var item=s.Items.FirstOrDefault(x=>x.Ref?.Container=="Inventory" && x.ItemId==e.ItemId);
                    if(item!=null) return Command("Equip",new GameplayIntent{EquipmentSlot=e.Slot},item.Ref);
                    HaltReason="Required equipment missing; operator review required."; return null;
                }
                if(g.RepairRouteKey!=null)
                {
                    var damaged=s.Items.FirstOrDefault(x=>x.Ref?.Container=="Equipment" && x.MaxDurability>0 && x.Durability<x.MaxDurability/2);
                    if(damaged!=null) { if(damaged.RepairCost<0 || damaged.RepairCost>s.Gold-g.ReserveGold) { HaltReason="Insufficient repair reserve."; return null; } var open=Npc(o,g.RepairRouteKey); if(open!=null || HaltReason!=null) return open; return Command("Repair",item:damaged.Ref); }
                }
                foreach(var rule in g.Supplies)
                {
                    long count=Count(s,rule.ItemId); if(count>=rule.TargetCount) continue;
                    var open=Npc(o,rule.RouteKey); if(open!=null || HaltReason!=null) return open;
                    var good=s.Goods.FirstOrDefault(x=>x.Id==rule.GoodId && x.ItemId==rule.ItemId);
                    if(good==null) { HaltReason="Configured supply quote unavailable."; return null; }
                    // Match the quoted single-unit rounding of the ordinary NPC API.
                    int quantity=1;
                    if(good.UnitPrice>s.Gold-g.ReserveGold) { HaltReason="Insufficient supply reserve."; return null; }
                    return Command("Buy",new GameplayIntent{RouteKey=rule.RouteKey,GoodId=rule.GoodId,Quantity=quantity},quote:good.QuoteDigest);
                }
                if(o.HP*100L<(long)s.MaxHP*g.ResumeHPPercent) { WaitReason="Recovering"; return null; }
                if(s.PvPThreat) { WaitReason="PvPThreat"; return null; }
                if(s.FreeSlots<g.MinimumFreeSlots) { HaltReason="Inventory contains protected or unconfigured items; operator review required."; return null; }
                State="Outbound"; waypoint=0;
            }
            if(State=="Outbound") return Route(o,g.Outbound,g.HuntMapId,g.HuntX,g.HuntY,()=>{State="Hunt";waypoint=0;Cycles++;},g.HuntRadius);
            if(State=="Hunt")
            {
                if(o.MapId!=g.HuntMapId) { HaltReason="Hunt map mismatch."; return null; }
                if(focus!=null)
                {
                    var fresh=s.Candidates.FirstOrDefault(c=>c.ObjectId==focus.ObjectId);
                    if(fresh!=null) { focus=fresh; focusUntil=now.AddSeconds(3); }
                    // Immediate cells are observed first. At the old destination, do not attack
                    // an absent target from memory; crowding may hide it, so allow later discovery.
                    else if(!s.CandidatesTruncated || Near(o,focus.X,focus.Y,1)) focus=null;
                }
                if(now>=focusUntil || focus!=null && (avoided.ContainsKey(focus.ObjectId) || claimedTargets?.Contains(focus.ObjectId)==true)) focus=null;
                var available=s.Candidates.Where(c=>!avoided.ContainsKey(c.ObjectId) && claimedTargets?.Contains(c.ObjectId)!=true).OrderBy(c=>c.Kind=="Item"?0:1).ThenBy(c=>Math.Max(Math.Abs(c.X-o.X),Math.Abs(c.Y-o.Y))).ToArray();
                var target=available.FirstOrDefault(c=>Near(o,c.X,c.Y,1)) ?? focus ?? available.FirstOrDefault();
                if(target!=null && target!=focus) { focus=target; focusUntil=now.AddSeconds(3); }
                if(target!=null)
                {
                    emptyScanStart=null;
                    if(!Near(o,target.X,target.Y,1)) return Command("MoveTo",new GameplayIntent{MapId=o.MapId,X=target.X,Y=target.Y,Range=1,TargetId=target.ObjectId});
                    return Command(target.Kind=="Item"?"Loot":"Attack",new GameplayIntent{TargetId=target.ObjectId});
                }
                WaitReason="NoCandidatesInSnapshot";
                if(!Near(o,g.HuntX,g.HuntY,g.HuntRadius)) { emptyScanStart=null; return Move(g.HuntMapId,g.HuntX,g.HuntY,g.HuntRadius); }
                // A full 25x25 rotating discovery window can still miss a monster beyond
                // the view from the activity edge. Recheck from the configured center,
                // without inventing map waypoints or converging on every partial slice.
                int recoveryRange=Math.Min(2,g.HuntRadius);
                if(s.Candidates.Length!=0 || Near(o,g.HuntX,g.HuntY,recoveryRange)) emptyScanStart=null;
                else if(!emptyScanStart.HasValue || s.CandidateCursor<emptyScanStart.Value) emptyScanStart=s.CandidateCursor;
                else if(!s.CandidatesTruncated || s.CandidateCursor-emptyScanStart.Value>=625)
                { emptyScanStart=null; return Move(g.HuntMapId,g.HuntX,g.HuntY,recoveryRange); }
            }
            return null;
        }
        Request Route(Observation o,RoutePoint[] route,int map,int x,int y,Action arrived,int arrivalRange=1)
        {
            if(waypoint<route.Length)
            {
                var pt=route[waypoint];
                if(o.MapId!=pt.MapId) { HaltReason="Route map mismatch at waypoint "+waypoint; return null; }
                if(!Near(o,pt.X,pt.Y,0)) return Move(pt.MapId,pt.X,pt.Y,0);
                if(pt.NpcRouteKey!=null) return Command("NpcOpen",new GameplayIntent{RouteKey=pt.NpcRouteKey},after:()=>waypoint++);
                waypoint++; return null;
            }
            if(o.MapId!=map) { HaltReason="Route did not reach destination map."; return null; }
            if(!Near(o,x,y,arrivalRange)) return Move(map,x,y,arrivalRange);
            arrived(); return null;
        }
        Request Npc(Observation o,string key)
        {
            var route=Plan.NpcRoutes.Single(r=>r.Key==key);
            if(o.MapId!=route.MapId) { HaltReason="NPC is on another map."; return null; }
            if(!Near(o,route.X,route.Y,1)) return Move(route.MapId,route.X,route.Y,1);
            if(o.Gameplay.NpcId!=route.NpcId || o.Gameplay.PageId!=route.PageId) return Command("NpcOpen",new GameplayIntent{RouteKey=key});
            return null;
        }
        Request Move(int map,int x,int y,int range) { return Command("MoveTo",new GameplayIntent{MapId=map,X=x,Y=y,Range=range}); }
        Request Command(string action,GameplayIntent intent=null,ItemRef item=null,string quote=null,Action after=null)
        { completed=after; return new Request{Action=action,Payload=Protocol.Json().Serialize(intent??new GameplayIntent()),Item=item,QuoteDigest=quote}; }
        static bool Near(Observation o,int x,int y,int range) { return Math.Max(Math.Abs(o.X-x),Math.Abs(o.Y-y))<=range; }
        static long Count(GameplaySnapshot s,int item) { return s.Items.Where(x=>x.Ref?.Container=="Inventory" && x.ItemId==item).Sum(x=>x.Quantity); }
        static ItemRef Copy(ItemRef r,int quantity) { return new ItemRef{InstanceId=r.InstanceId,Container=r.Container,Slot=r.Slot,ExpectedAvailableQuantity=r.ExpectedAvailableQuantity,OperationQuantity=quantity,AttributeRevision=r.AttributeRevision}; }
    }
}
