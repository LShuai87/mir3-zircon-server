using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using BotContracts;
using Library;
using Library.SystemModels;
using Server.DBModels;
using Server.Envir;
using Server.Models;
using C = Library.Network.ClientPackets;

namespace Server.Bots
{
    internal sealed partial class BotWorld
    {
        sealed class SearchStep : IComparable<SearchStep>
        {
            internal readonly Point Point; internal readonly int Cost, Remaining;
            internal SearchStep(Point point,int cost,Point goal,int range)
            { Point=point; Cost=cost; Remaining=Math.Max(0,Distance(point,goal)-range); }
            public int CompareTo(SearchStep other)
            {
                int result=(Cost+Remaining).CompareTo(other.Cost+other.Remaining);
                if(result==0) result=Remaining.CompareTo(other.Remaining);
                if(result==0) result=Point.Y.CompareTo(other.Point.Y);
                return result==0?Point.X.CompareTo(other.Point.X):result;
            }
        }
        sealed class Work
        {
            internal Request Request; internal CommandResult Result; internal GameplayIntent Intent; internal GameplayPlan Plan;
            internal DateTime Deadline; internal bool Attacked; internal DateTime? BlockedUntil;
            internal readonly SortedSet<SearchStep> Open = new SortedSet<SearchStep>();
            internal readonly Dictionary<Point,int> Costs = new Dictionary<Point,int>();
            internal readonly Dictionary<Point, Point> Parents = new Dictionary<Point, Point>();
            internal Queue<Point> Path; internal Point Origin, Goal; internal int Expansions, Replans;
            internal DateTime NextTrace; internal int TraceEvents, Steps, NullCells, MovementCells, OccupiedCells;
            internal readonly List<object> Occupancy = new List<object>();
        }
        readonly Dictionary<long, Work> work = new Dictionary<long, Work>();
        readonly Dictionary<long, GameplayPlan> rolePlans = new Dictionary<long, GameplayPlan>();
        readonly Dictionary<long, long> scans = new Dictionary<long, long>();
        readonly Dictionary<long, int> mailScans = new Dictionary<long, int>();
        public bool PrepareGameplaySpawn(long id, GameplayPlan plan)
        {
            Owner();
            if (roles.ContainsKey(id)) return true;
            if (rolePlans.Count(x => x.Key != id && x.Value.HuntMapId == plan.HuntMapId && roles.ContainsKey(x.Key)) >= plan.MapBotLimit) return false;
            rolePlans[id] = plan; return true;
        }
        public void Enrich(BotBindingView b)
        {
            Owner(); var o=Observe(b.CharacterId,false); b.WorldState=o.State; b.MapId=o.MapId; b.X=o.X; b.Y=o.Y; b.HP=o.HP; Runtime role;
            if(!roles.TryGetValue(b.CharacterId,out role) || role.Player==null) return;
            b.Gold=role.Player.Gold; b.FreeSlots=role.Player.Inventory.Count(i=>i==null); b.Listings=role.Player.Character.Account.Auctions.Count; b.TargetId=role.TargetId; b.Activity=role.Activity; b.Reason=role.ActivityReason;
        }
        static int Distance(Point a, Point b) { return Math.Max(Math.Abs(a.X-b.X), Math.Abs(a.Y-b.Y)); }
        static string Revision(UserItem i)
        { return BotCoordinator.Digest(new { Id = i.Index, Info = i.Info.Index, i.Count, i.Flags, i.CurrentDurability, i.MaxDurability, i.Level, i.Experience, i.Colour, Price = i.Info.Price, i.Info.CanSell, i.Info.CanRepair, i.Info.CanTrade, i.Info.SellRate, i.Info.Durability, BaseStats = i.Info.Stats.Values.Select(s => new { s.Key, s.Value }).ToArray(), EffectiveStats = i.Stats.Values.Select(s => new { s.Key, s.Value }).ToArray(), i.ExpireTime, i.SpecialRepairCoolDown, i.ResetCoolDown, Stats = i.AddedStats.Select(s => new { s.Stat, s.Amount, s.StatSource }).OrderBy(s => s.Stat).ThenBy(s => s.StatSource).ThenBy(s => s.Amount).ToArray() }); }
        static ItemRef Reference(UserItem i, string container, int slot)
        { return i.Count > int.MaxValue ? null : new ItemRef { InstanceId = i.Index.ToString(System.Globalization.CultureInfo.InvariantCulture), Container = container, Slot = slot, ExpectedAvailableQuantity = (int)i.Count, OperationQuantity = 1, AttributeRevision = Revision(i) }; }
        static InventoryView View(UserItem i, string container, int slot)
        { return new InventoryView { Ref = Reference(i, container, slot), ItemId = i.Info.Index, Quantity = i.Count, Durability = i.CurrentDurability, MaxDurability = i.MaxDurability, Locked = (i.Flags & (UserItemFlags.Locked|UserItemFlags.Bound|UserItemFlags.Marriage|UserItemFlags.QuestItem|UserItemFlags.Worthless)) != 0 || i.UserTask != null, SalePrice = i.Price(1), RepairCost = i.RepairCost(false) }; }
        GameplaySnapshot Snapshot(PlayerObject p)
        {
            var s = new GameplaySnapshot { MaxHP = p.Stats[Stat.Health], MP = p.CurrentMP, Gold = p.Gold, FreeSlots = p.Inventory.Count(i => i == null), SafeZone = p.InSafeZone, PvPThreat = SEnvir.Now < p.PvPTime.AddSeconds(10),
                NpcId = p.NPC?.NPCInfo.Index ?? 0, PageId = p.NPCPage?.Index ?? 0, AttackReadyMs = (int)Math.Max(0, Math.Min(60000, (p.AttackTime-SEnvir.Now).TotalMilliseconds)), MoveReadyMs = (int)Math.Max(0, Math.Min(60000, (p.MoveTime-SEnvir.Now).TotalMilliseconds)) };
            Work w; if (work.TryGetValue(p.Character.Index, out w)) { s.Activity = w.Request.Action; s.Reason = w.Result.Code; }
            s.Items = p.Inventory.Select((i,n) => i == null ? null : View(i,"Inventory",n)).Concat(p.Equipment.Select((i,n) => i == null ? null : View(i,"Equipment",n))).Where(i => i != null).ToArray();
            s.Listings = p.Character.Account.Auctions.Where(a => a.Item != null).Take(16).Select(a => new ListingView { Id = a.Index, ItemId = a.Item.Info.Index, Quantity = a.Item.Count, Price = a.Price, Ref = Reference(a.Item,"Auction",a.Index) }).ToArray();
            var receipts = new List<MailView>(); int mailCursor; mailScans.TryGetValue(p.Character.Index,out mailCursor); var mails = p.Character.Account.Mail;
            for (int n = 0; n < Math.Min(128,mails.Count) && receipts.Count < 16; n++)
            {
                var mail = mails[mailCursor % mails.Count]; mailCursor = (mailCursor + 1) % mails.Count;
                if (mail.Sender != "Market Place" || mail.Items.Count > 16) continue;
                foreach (var item in mail.Items) if (item.Info.Effect == ItemEffect.Gold && item.Count > 0 && receipts.Count < 16) receipts.Add(new MailView { Id = mail.Index, Ref = Reference(item,"Mail",item.Slot), Gold = item.Count });
            }
            mailScans[p.Character.Index] = mailCursor; s.Mail = receipts.ToArray();
            GameplayPlan configured; rolePlans.TryGetValue(p.Character.Index, out configured);
            if (p.NPCPage != null && p.NPCPage.Goods.Count <= 64 && configured != null) s.Goods = p.NPCPage.Goods.Where(g => g.Item != null && configured.Supplies.Any(rule => rule.GoodId == g.Index && rule.ItemId == g.Item.Index) && BotManagement.GoodPrice(g,1)).Select(g => new GoodView { Id = g.Index, ItemId = g.Item.Index, UnitPrice = (long)(g.Rate*g.Item.Price), QuoteDigest = Quote(p,g,1) }).Take(32).ToArray();
            var candidates = new List<CandidateView>(); long cursor; scans.TryGetValue(p.Character.Index, out cursor);
            // Reserve part of the existing budget for immediate interactions, and the rest for
            // rotating discovery. A partial distant slice must not hide a drop at the player's feet.
            int visits = 0, cells = 0;
            for(int y=-1;y<=1 && candidates.Count<8;y++) for(int x=-1;x<=1 && candidates.Count<8;x++)
            {
                cells++; var cell=p.CurrentMap.GetCell(p.CurrentLocation.X+x,p.CurrentLocation.Y+y);
                if(cell?.Objects==null) continue;
                for(int n=0;n<Math.Min(8,cell.Objects.Count) && candidates.Count<8;n++)
                { visits++; AddCandidate(p,cell.Objects[(int)((cursor/625*8+n)%cell.Objects.Count)],candidates); }
            }
            // Shared ceilings remain 128 cells, 128 objects and 16 candidates per snapshot.
            while (cells < 128 && visits < 128 && candidates.Count < 16)
            {
                int cellIndex = (int)(cursor % 625); long slice = cursor / 625;
                var cell = p.CurrentMap.GetCell(p.CurrentLocation.X + cellIndex % 25 - 12, p.CurrentLocation.Y + cellIndex / 25 - 12);
                if (cell?.Objects != null)
                    for (int n = 0; n < Math.Min(8, cell.Objects.Count) && visits < 128 && candidates.Count < 16; n++)
                    { visits++; AddCandidate(p,cell.Objects[(int)((slice*8+n)%cell.Objects.Count)],candidates); }
                cells++; cursor++;
            }
            scans[p.Character.Index] = s.CandidateCursor = cursor;
            s.Candidates = candidates.ToArray(); s.CandidatesTruncated = true; return s;
        }
        static void AddCandidate(PlayerObject p,MapObject ob,List<CandidateView> candidates)
        {
            if(candidates.Any(c=>c.ObjectId==ob.ObjectID)) return;
            var mob=ob as MonsterObject; var drop=ob as ItemObject;
            if(mob!=null && mob.PetOwner==null && p.CanAttackTarget(mob)) candidates.Add(new CandidateView{ObjectId=ob.ObjectID,Kind="Monster",X=ob.CurrentLocation.X,Y=ob.CurrentLocation.Y});
            else if(drop?.Item!=null && (drop.Account==null || drop.Account==p.Character.Account)) candidates.Add(new CandidateView{ObjectId=ob.ObjectID,Kind="Item",X=ob.CurrentLocation.X,Y=ob.CurrentLocation.Y,ItemId=drop.Item.Info.Index,Quantity=drop.Item.Count});
        }
        static string Quote(PlayerObject p, NPCGood g, int count)
        { return BotCoordinator.Digest(new { Npc = p.NPC?.NPCInfo.Index, Page = p.NPCPage?.Index, Good = g.Index, Item = g.Item.Index, g.Rate, g.Item.Price, Count = count }); }
        public void CancelGameplay(long id)
        {
            Owner(); Work w;
            if (work.TryGetValue(id,out w)) { w.Result.State = "Canceled"; w.Result.Code = Codes.LeaseExpired; work.Remove(id); }
            Runtime role; if (roles.TryGetValue(id,out role)) role.Player?.StopInternalIntentions();
        }
        static void End(Work w, bool success, string code = Codes.Ok)
        { w.Result.State = success ? "Succeeded" : "Rejected"; w.Result.Code = code; }
        public void ExecuteGameplay(Request r, CommandResult result, GameplayPlan plan)
        {
            Owner(); Runtime role;
            if (plan == null || !roles.TryGetValue(r.CharacterId,out role) || role.Closing || role.Player?.Node == null) { result.State = "Rejected"; result.Code = Codes.RoleNotReady; return; }
            if (work.ContainsKey(r.CharacterId)) { result.State = "Rejected"; result.Code = Codes.Busy; return; }
            var intent = string.IsNullOrEmpty(r.Payload) ? new GameplayIntent() : Protocol.Json().Deserialize<GameplayIntent>(r.Payload);
            if (intent == null) throw new ArgumentException("Missing intent.");
            var w = new Work { Request = r, Result = result, Intent = intent, Plan = plan, Deadline = SEnvir.Now.AddSeconds(15) };
            role.Activity=r.Action; role.ActivityReason="Running"; role.TargetId=intent.TargetId;
            work.Add(r.CharacterId,w);
            NavigationTrace(role.Player,w,"start");
            if (r.Action != "MoveTo" && r.Action != "Attack") TickGameplay(r.CharacterId);
        }
        public void TickGameplay(long id)
        {
            Owner(); Work w; if (!work.TryGetValue(id,out w)) return;
            Runtime role;
            try
            {
                if (!roles.TryGetValue(id,out role) || role.Closing || role.Player?.Node == null) End(w,false,Codes.RoleNotReady);
                else if (SEnvir.Now >= w.Deadline) { role.Player.StopInternalIntentions(); End(w,false,"TimedOut"); }
                else { NavigationTrace(role.Player,w,"progress"); Step(role.Player,w); }
            }
            catch (Exception ex) { if (roles.TryGetValue(id,out role)) role.Player?.StopInternalIntentions(); End(w,false,Codes.NeedsObservation); SEnvir.Log("Bot gameplay " + id + ": " + ex.GetType().Name + ": " + ex.Message); }
            if (w.Result.State != "Running") { NavigationTrace(roles.TryGetValue(id,out role)?role.Player:null,w,"end"); work.Remove(id); if(roles.TryGetValue(id,out role)) role.ActivityReason=w.Result.State+":"+w.Result.Code; w.Result.Observation = Observe(id,false); }
        }
        void Step(PlayerObject p, Work w)
        {
            var i = w.Intent; var g = w.Plan;
            if (p.Dead && w.Request.Action != "Revive") { End(w,false,"Dead"); return; }
            switch (w.Request.Action)
            {
                case "MoveTo":
                    if (i.MapId != p.CurrentMap.Info.Index || i.Range < 0 || (i.Range > 2 && !(i.TargetId == 0 && i.MapId == g.HuntMapId && i.X == g.HuntX && i.Y == g.HuntY && i.Range == g.HuntRadius)) || !AllowedMap(g,i.MapId) || Distance(p.CurrentLocation,new Point(i.X,i.Y)) > 48 || p.CurrentMap.GetCell(i.X,i.Y) == null) { End(w,false,Codes.Forbidden); return; }
                    // A selected monster can walk beside us while the cached route still leads
                    // to its old position. Finish movement only; the service must observe again
                    // and submit Attack/Loot through their ordinary authoritative checks.
                    if (Distance(p.CurrentLocation,new Point(i.X,i.Y)) <= i.Range || TargetInReach(p,i)) { End(w,true); return; }
                    Navigate(p,w); return;
                case "Attack":
                    if (w.Attacked) { if (p.ActionList.Count == 0) End(w,true); return; }
                    var mob = FindNearby(p,i.TargetId) as MonsterObject;
                    if (mob == null || mob.PetOwner != null || !p.CanAttackTarget(mob) || Distance(p.CurrentLocation,mob.CurrentLocation) != 1 || SEnvir.Now < p.PvPTime.AddSeconds(10) || i.Magic != null && i.Magic != "None") { End(w,false,Codes.Forbidden); return; }
                    if (!p.CanAttack) return;
                    p.Attack(Functions.DirectionFromPoint(p.CurrentLocation,mob.CurrentLocation),MagicType.None); w.Attacked = true; return;
                case "Loot":
                    var drop = FindNearby(p,i.TargetId) as ItemObject;
                    if (drop?.Item == null || Distance(p.CurrentLocation,drop.CurrentLocation) > 1 || drop.Account != null && drop.Account != p.Character.Account) { End(w,false,Codes.Forbidden); return; }
                    drop.PickUpItem(p); End(w,drop.Node == null); return;
                case "Revive":
                    if (!p.Dead) { End(w,true); return; } p.TownRevive(); End(w,!p.Dead); return;
                case "NpcOpen": OpenNpc(p,w); return;
                case "CancelConsign":
                    var listing = p.Character.Account.Auctions.FirstOrDefault(a => a.Index == i.ListingId);
                    if (!p.InSafeZone || listing?.Item == null || !Matches(listing.Item,w.Request.Item,"Auction",i.ListingId) || !g.Sales.Any(s => s.ItemId == listing.Item.Info.Index && s.Destination == "Market")) { End(w,false,Codes.ItemChanged); return; }
                    long listedBefore=listing.Item.Count;
                    p.MarketPlaceCancelConsign(new C.MarketPlaceCancelConsign { Index = i.ListingId, Count = w.Request.Item.OperationQuantity });
                    End(w,(listing.Item?.Count ?? 0)==listedBefore-w.Request.Item.OperationQuantity); return;
                case "CollectMail":
                    var mail = p.Character.Account.Mail.FirstOrDefault(m => m.Index == i.MailId);
                    var goldItem = mail?.Items.FirstOrDefault(x => x.Slot == w.Request.Item?.Slot);
                    if (!p.InSafeZone || mail?.Sender != "Market Place" || goldItem?.Info.Effect != ItemEffect.Gold || !Matches(goldItem,w.Request.Item,"Mail",goldItem.Slot) || p.Gold > long.MaxValue - goldItem.Count || w.Request.Item.OperationQuantity != goldItem.Count) { End(w,false,Codes.ItemChanged); return; }
                    long beforeGold = p.Gold, mailGold = goldItem.Count;
                    p.MailGetItem(new C.MailGetItem { Index = i.MailId, Slot = goldItem.Slot }); End(w,p.Gold == beforeGold + mailGold); return;
                case "Buy": Buy(p,w); return;
                default: ItemAction(p,w); return;
            }
        }
        static bool AllowedMap(GameplayPlan g,int map) { return map == g.HuntMapId || map == g.TownMapId || g.Outbound.Concat(g.Inbound).Any(x => x.MapId == map); }
        static bool TargetInReach(PlayerObject p,GameplayIntent intent)
        {
            if(intent.TargetId==0) return false;
            var target=FindNearby(p,intent.TargetId);
            if(target==null || Distance(p.CurrentLocation,target.CurrentLocation)>intent.Range) return false;
            var mob=target as MonsterObject;
            return mob!=null && mob.PetOwner==null && p.CanAttackTarget(mob);
        }
        static MapObject FindNearby(PlayerObject p,uint target)
        {
            // Bounded cell lookup rather than a world/visible-object list scan.
            for (int y=-1;y<=1;y++) for (int x=-1;x<=1;x++) { var cell=p.CurrentMap.GetCell(p.CurrentLocation.X+x,p.CurrentLocation.Y+y); if (cell?.Objects == null || cell.Objects.Count > 128) continue; foreach (var ob in cell.Objects) if (ob.ObjectID == target) return ob; }
            return null;
        }
        static bool Matches(UserItem item,ItemRef r,string container,int slot)
        { return r != null && item != null && r.Container == container && r.Slot == slot && r.InstanceId == item.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) && r.ExpectedAvailableQuantity == item.Count && r.OperationQuantity > 0 && r.OperationQuantity <= item.Count && r.AttributeRevision == Revision(item); }
        static CellLinkInfo Link(ItemRef r) { return new CellLinkInfo { GridType = r.Container == "Equipment" ? GridType.Equipment : GridType.Inventory, Slot = r.Slot, Count = r.OperationQuantity }; }
        static bool Dialog(PlayerObject p,GameplayPlan g,string key,NPCDialogType type)
        { var route = g.NpcRoutes.FirstOrDefault(x => x.Key == key); return route != null && p.NPC?.NPCInfo.Index == route.NpcId && p.NPCPage?.Index == route.PageId && p.NPCPage.DialogType == type && p.NPC.CurrentMap == p.CurrentMap && Distance(p.CurrentLocation,p.NPC.CurrentLocation) <= 3; }
        void Buy(PlayerObject p,Work w)
        {
            var i=w.Intent; var g=w.Plan;
            var rule=g.Supplies.FirstOrDefault(s=>s.GoodId==i.GoodId && s.RouteKey==i.RouteKey);
            if (rule == null || i.Quantity < 1 || i.Quantity > rule.TargetCount || !Dialog(p,g,i.RouteKey,NPCDialogType.BuySell)) { End(w,false,Codes.Forbidden); return; }
            var good=p.NPCPage.Goods.FirstOrDefault(x=>x.Index==i.GoodId && x.Item?.Index==rule.ItemId);
            if (good == null || !BotManagement.GoodPrice(good,i.Quantity) || i.Quantity > good.Item.StackSize || w.Request.QuoteDigest != Quote(p,good,1)) { End(w,false,Codes.ItemChanged); return; }
            long before=p.Inventory.Where(x=>x?.Info.Index==rule.ItemId).Sum(x=>x.Count);
            long cost=(long)(good.Rate*good.Item.Price*i.Quantity);
            if (before+i.Quantity > rule.TargetCount || cost > p.Gold-g.ReserveGold) { End(w,false,Codes.Forbidden); return; }
            p.NPCBuy(new C.NPCBuy { Index=i.GoodId,Amount=i.Quantity });
            End(w,p.Inventory.Where(x=>x?.Info.Index==rule.ItemId).Sum(x=>x.Count)==before+i.Quantity);
        }
        void ItemAction(PlayerObject p,Work w)
        {
            var r=w.Request.Item; var i=w.Intent; var g=w.Plan;
            UserItem[] items=r?.Container=="Inventory"?p.Inventory:r?.Container=="Equipment"?p.Equipment:null;
            if (items == null || r.Slot < 0 || r.Slot >= items.Length || !Matches(items[r.Slot],r,r.Container,r.Slot)) { End(w,false,Codes.ItemChanged); return; }
            var item=items[r.Slot]; var link=Link(r);
            switch(w.Request.Action)
            {
                case "Return":
                    if (r.Container!="Inventory" || item.Info.Index!=g.RecallItemId || r.OperationQuantity!=1 || item.Info.Shape!=2 || item.Info.ItemType!=ItemType.Consumable) { End(w,false,Codes.Forbidden); return; }
                    if (SEnvir.Now<p.AutoPotionTime || SEnvir.Now<p.UseItemTime) return;
                    long oldCount=item.Count; p.ItemUse(link); End(w,item.Count<oldCount || items[r.Slot]!=item); return;
                case "Equip":
                    if (r.Container!="Inventory" || r.OperationQuantity!=1 || i.EquipmentSlot<0 || i.EquipmentSlot>=p.Equipment.Length || !g.Equipment.Any(e=>e.ItemId==item.Info.Index && e.Slot==i.EquipmentSlot)) { End(w,false,Codes.Forbidden); return; }
                    p.ItemMove(new C.ItemMove { FromGrid=GridType.Inventory,ToGrid=GridType.Equipment,FromSlot=r.Slot,ToSlot=i.EquipmentSlot }); End(w,p.Equipment[i.EquipmentSlot]==item); return;
                case "Repair":
                    long cost=item.RepairCost(false); int oldDura=item.CurrentDurability;
                    if (!Dialog(p,g,g.RepairRouteKey,NPCDialogType.Repair) || cost<0 || cost>p.Gold-g.ReserveGold || r.OperationQuantity!=1 || !item.Info.CanRepair) { End(w,false,Codes.Forbidden); return; }
                    p.NPCRepair(new C.NPCRepair { Links=new List<CellLinkInfo>{link} }); End(w,item.CurrentDurability>oldDura); return;
                case "Sell":
                case "Consign":
                    var sale=g.Sales.FirstOrDefault(s=>s.ItemId==item.Info.Index && s.Destination==(w.Request.Action=="Sell"?"NPC":"Market"));
                    long total=p.Inventory.Where(x=>x?.Info.Index==item.Info.Index).Sum(x=>x.Count);
                    if (r.Container!="Inventory" || sale==null || item.UserTask!=null || (item.Flags&(UserItemFlags.Locked|UserItemFlags.Marriage|UserItemFlags.Bound|UserItemFlags.QuestItem|UserItemFlags.Worthless))!=0 || total-r.OperationQuantity<sale.KeepCount || g.Supplies.Any(s=>s.ItemId==item.Info.Index) || g.Equipment.Any(e=>e.ItemId==item.Info.Index) || item.Info.Index==g.RecallItemId) { End(w,false,Codes.Forbidden); return; }
                    long before=item.Count;
                    if (w.Request.Action=="Sell")
                    {
                        long price=item.Price(r.OperationQuantity);
                        if (!Dialog(p,g,sale.RouteKey,NPCDialogType.BuySell) || !item.Info.CanSell || p.NPCPage.Types.Count>0 && !p.NPCPage.Types.Any(t=>t.ItemType==item.Info.ItemType) || price<0 || p.Gold>long.MaxValue-price) { End(w,false,Codes.Forbidden); return; }
                        p.NPCSell(new List<CellLinkInfo>{link});
                    }
                    else
                    {
                        if (!p.InSafeZone || i.Price!=sale.Price || p.Character.Account.Auctions.Count>=g.MaxListings || i.Price>int.MaxValue) { End(w,false,Codes.Forbidden); return; }
                        p.MarketPlaceConsign(new C.MarketPlaceConsign { Link=link,Price=(int)i.Price,Message="" });
                    }
                    End(w,p.Inventory[r.Slot]!=item || item.Count<before); return;
                default: End(w,false,Codes.Unsupported); return;
            }
        }
        void OpenNpc(PlayerObject p,Work w)
        {
            var route=w.Plan.NpcRoutes.FirstOrDefault(r=>r.Key==w.Intent.RouteKey);
            if (route==null || p.CurrentMap.Info.Index!=route.MapId) { End(w,false,Codes.Forbidden); return; }
            var npc=p.CurrentMap.NPCs.FirstOrDefault(n=>n.NPCInfo.Index==route.NpcId);
            if (npc==null || Distance(p.CurrentLocation,npc.CurrentLocation)>3) { End(w,false,Codes.Forbidden); return; }
            var pages=new HashSet<int>(); var open=new Queue<NPCPage>(); open.Enqueue(npc.NPCInfo.EntryPage);
            while(open.Count>0)
            {
                var page=open.Dequeue(); if(page==null || !pages.Add(page.Index)) continue;
                if(pages.Count>32 || page.Checks.Count>16 || page.Buttons.Count>16) { End(w,false,Codes.Forbidden); return; }
                open.Enqueue(page.SuccessPage); foreach(var check in page.Checks) open.Enqueue(check.FailPage); foreach(var button in page.Buttons) open.Enqueue(button.DestinationPage);
            }
            var beforeLocation=p.CurrentLocation; var beforeMap=p.CurrentMap; long beforeGold=p.Gold;
            try
            {
                using(new BotNpcContext(p,w.Plan,pages))
                {
                    p.NPCCall(npc.ObjectID);
                    foreach(int button in route.Buttons) { if(p.NPC!=npc) break; p.NPCButton(button); }
                }
                bool moved=p.CurrentMap!=beforeMap || p.CurrentLocation!=beforeLocation;
                bool expected=p.NPC==npc && p.NPCPage?.Index==route.PageId || moved && w.Plan.Outbound.Concat(w.Plan.Inbound).Any(pt=>pt.MapId==p.CurrentMap.Info.Index && pt.X==p.CurrentLocation.X && pt.Y==p.CurrentLocation.Y);
                End(w,expected,!expected && (moved || p.Gold!=beforeGold) ? Codes.NeedsObservation : Codes.Ok);
            }
            catch { p.NPC=null; p.NPCPage=null; throw; }
        }
        // At most 96 intermediate records plus one terminal record per command. Disabled by default.
        static void NavigationTrace(PlayerObject p,Work w,string stage,Point? cellPoint=null,string reason=null)
        {
            if(!BotDiagnostics.BotRuntimeTrace.Enabled || w.Request.Action!="MoveTo") return;
            if(stage=="progress" && SEnvir.Now<w.NextTrace) return;
            try
            {
            if(stage!="end" && w.TraceEvents>=96) return;
            w.NextTrace=SEnvir.Now.AddSeconds(1); w.TraceEvents++;
            var cell=cellPoint.HasValue && p?.CurrentMap!=null?p.CurrentMap.GetCell(cellPoint.Value):null;
            BotDiagnostics.BotRuntimeTrace.Event("navigation-"+stage,operation:w.Request.Action,role:w.Request.CharacterId,
                detail:Protocol.Json().Serialize(new { sequence=w.Request.CommandSeq, commandId=w.Request.CommandId,
                    clock=SEnvir.Now.ToString("O"), deadline=w.Deadline.ToString("O"), remainingMs=(w.Deadline-SEnvir.Now).TotalMilliseconds,
                    position=p==null?(Point?)null:p.CurrentLocation, goal=new Point(w.Intent.X,w.Intent.Y), range=w.Intent.Range,target=w.Intent.TargetId,
                    targetPosition=p?.CurrentMap==null?null:FindNearby(p,w.Intent.TargetId)?.CurrentLocation.ToString(),
                    canMove=p!=null && p.CanMove, moveReadyMs=p==null?0:(p.MoveTime-SEnvir.Now).TotalMilliseconds,
                    actionReadyMs=p==null?0:(p.ActionTime-SEnvir.Now).TotalMilliseconds,
                    steps=w.Steps,expansions=w.Expansions,replans=w.Replans,open=w.Open.Count,visited=w.Parents.Count,
                    pathCount=w.Path==null?-1:w.Path.Count,path=w.Path==null?null:w.Path.Take(8).ToArray(),
                    blockedUntil=w.BlockedUntil, reason, state=w.Result.State,code=w.Result.Code,
                    rejectedCells=new { absent=w.NullCells,movement=w.MovementCells,occupied=w.OccupiedCells }, searchOccupancy=w.Occupancy.ToArray(),
                    cellPoint,movements=cell?.Movements?.Count,objects=cell?.Objects?.Count,
                    arrivalOccupancy=(stage=="end" || reason=="Unreachable") && p?.CurrentMap!=null?
                        Enumerable.Range(-1,3).SelectMany(y=>Enumerable.Range(-1,3).Select(x=>new Point(w.Intent.X+x,w.Intent.Y+y)))
                        .Where(pt=>Distance(pt,new Point(w.Intent.X,w.Intent.Y))<=w.Intent.Range).Take(9)
                        .Select(pt=>new {point=pt,walkable=Walkable(p.CurrentMap.GetCell(pt),p),
                            objects=p.CurrentMap.GetCell(pt)?.Objects?.Take(4).Select(o=>new {id=o.ObjectID,type=o.GetType().Name,dead=o.Dead,blocking=o.Blocking}).ToArray()}).ToArray():null,
                    occupants=cell?.Objects?.Take(8).Select(o=>new {id=o.ObjectID,type=o.GetType().Name,dead=o.Dead,blocking=o.Blocking,location=o.CurrentLocation}).ToArray() }));
            }
            catch(Exception) { /* Evidence collection must not change gameplay results. */ }
        }
        void Navigate(PlayerObject p,Work w)
        {
            var goal=new Point(w.Intent.X,w.Intent.Y);
            if (w.Path!=null)
            {
                if (!p.CanMove) return;
                if(w.Path.Count==0) { End(w,Distance(p.CurrentLocation,goal)<=w.Intent.Range); return; }
                var next=w.Path.Peek(); var cell=p.CurrentMap.GetCell(next);
                if(Distance(p.CurrentLocation,next)!=1) { Replan(p,w,"Blocked","path-discontinuity",next); return; }
                if(!Walkable(cell,p)) { WaitForOccupancy(p,w,"Blocked",next); return; }
                if(w.BlockedUntil!=null) NavigationTrace(p,w,"occupancy-cleared",next);
                w.BlockedUntil=null;
                p.Move(Functions.DirectionFromPoint(p.CurrentLocation,next),1);
                if(p.CurrentLocation==next) { w.Path.Dequeue(); w.Steps++; NavigationTrace(p,w,"move",next); }
                else Replan(p,w,"Blocked","move-refused",next);
                return;
            }
            if(w.Parents.Count==0)
            {
                w.Origin=p.CurrentLocation; w.Goal=goal; w.Open.Add(new SearchStep(w.Origin,0,goal,w.Intent.Range)); w.Costs.Add(w.Origin,0); w.Parents.Add(w.Origin,w.Origin);
                NavigationTrace(p,w,"search-start");
            }
            for(int n=0;n<64 && w.Open.Count>0;n++)
            {
                var step=w.Open.Min; w.Open.Remove(step); var pt=step.Point; if(++w.Expansions>4096) { End(w,false,"PathBudget"); return; }
                if(Distance(pt,goal)<=w.Intent.Range)
                {
                    var path=new Stack<Point>(); while(pt!=w.Origin) { path.Push(pt); pt=w.Parents[pt]; } w.Path=new Queue<Point>(path);
                    NavigationTrace(p,w,"path-ready"); return;
                }
                for(int y=-1;y<=1;y++) for(int x=-1;x<=1;x++)
                {
                    if(x==0 && y==0) continue; var next=new Point(pt.X+x,pt.Y+y);
                    int previousCost; int cost=step.Cost+1;
                    if(Distance(next,w.Origin)>48 || w.Costs.TryGetValue(next,out previousCost) && previousCost<=cost) continue;
                    var cell=p.CurrentMap.GetCell(next);
                    if(!Walkable(cell,p))
                    {
                        if(BotDiagnostics.BotRuntimeTrace.Enabled)
                        {
                            if(cell==null) w.NullCells++; else if(cell.Movements!=null && cell.Movements.Count>0) w.MovementCells++; else w.OccupiedCells++;
                            if(cell!=null && w.Occupancy.Count<4) w.Occupancy.Add(new {point=next,objects=cell.Objects?.Take(4).Select(o=>new {id=o.ObjectID,type=o.GetType().Name,blocking=o.Blocking,dead=o.Dead}).ToArray()});
                        }
                        continue;
                    }
                    // Chebyshev distance is consistent for the ordinary eight-way, one-cell move.
                    // Replace the old frontier entry before improving its predecessor/cost.
                    if(w.Costs.TryGetValue(next,out previousCost)) w.Open.Remove(new SearchStep(next,previousCost,goal,w.Intent.Range));
                    w.Costs[next]=cost; w.Parents[next]=pt; w.Open.Add(new SearchStep(next,cost,goal,w.Intent.Range));
                }
            }
            if(w.Open.Count==0) WaitForOccupancy(p,w,"Unreachable");
        }
        static void WaitForOccupancy(PlayerObject p,Work w,string code="Blocked",Point? point=null)
        {
            // The original command deadline also bounds these waits. A cleared next cell
            // resumes the same path immediately; an exhausted search uses a bounded retry.
            if(w.BlockedUntil==null) { w.BlockedUntil=SEnvir.Now.AddMilliseconds(500); NavigationTrace(p,w,"occupancy-wait",point,code); return; }
            if(SEnvir.Now<w.BlockedUntil.Value) return;
            Replan(p,w,code,"occupancy-wait-expired",point);
        }
        static void Replan(PlayerObject p,Work w,string code="Blocked",string reason=null,Point? point=null)
        {
            // Two fresh searches are allowed; the original deadline and cumulative expansions remain.
            ++w.Replans; NavigationTrace(p,w,"replan",point,reason);
            if(w.Replans>2) { End(w,false,code); return; }
            w.BlockedUntil=null; w.Path=null; w.Open.Clear(); w.Parents.Clear(); w.Costs.Clear(); w.Occupancy.Clear();
        }
        static bool Walkable(Cell cell,PlayerObject p)
        { return cell!=null && (cell.Movements==null || cell.Movements.Count==0) && (cell.Objects==null || cell.Objects.Count<=128 && !cell.IsBlocking(p,true)); }
    }
}
