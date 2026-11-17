using System;
using System.Linq;

namespace BotContracts
{
    public static class BotActions
    {
        public static readonly string[] All = { "Inspect", "Spawn", "Despawn", "MoveTo", "Attack", "Loot", "Equip", "Return", "Revive", "NpcOpen", "Buy", "Repair", "Sell", "Consign", "CancelConsign", "CollectMail" };
    }
    // B supports explicit, bounded routes and a warrior's ordinary melee attacks.
    public sealed class GameplayPlan
    {
        public int HuntMapId { get; set; }
        public int HuntX { get; set; }
        public int HuntY { get; set; }
        // Chebyshev radius for activity arrival and idle return; explicit route points stay exact.
        public int HuntRadius { get; set; } = 6;
        public int TownMapId { get; set; }
        public int TownX { get; set; }
        public int TownY { get; set; }
        public RoutePoint[] Outbound { get; set; } = new RoutePoint[0];
        public RoutePoint[] Inbound { get; set; } = new RoutePoint[0];
        public NpcRoute[] NpcRoutes { get; set; } = new NpcRoute[0];
        public SupplyRule[] Supplies { get; set; } = new SupplyRule[0];
        public SaleRule[] Sales { get; set; } = new SaleRule[0];
        public EquipmentRule[] Equipment { get; set; } = new EquipmentRule[0];
        public string RepairRouteKey { get; set; }
        public int RecallItemId { get; set; }
        public int MaxListings { get; set; } = 8;
        public long ReserveGold { get; set; } = 100;
        public int ReturnHPPercent { get; set; } = 30;
        public int ResumeHPPercent { get; set; } = 80;
        public int MinimumFreeSlots { get; set; } = 5;
        public int MapBotLimit { get; set; } = 1;
        public int MaxDeaths { get; set; } = 3;
        public int StartHourUtc { get; set; }
        public int EndHourUtc { get; set; } = 24;
        public void Validate()
        {
            if (HuntRadius < 1 || HuntRadius > 12 || HuntMapId < 1 || TownMapId < 1 || HuntX < 0 || HuntY < 0 || TownX < 0 || TownY < 0 ||
                Outbound == null || Inbound == null || Outbound.Length > 32 || Inbound.Length > 32 || NpcRoutes == null || NpcRoutes.Length > 16 ||
                Supplies == null || Supplies.Length > 8 || Sales == null || Sales.Length > 32 || Equipment == null || Equipment.Length > 16 ||
                MaxListings < 1 || MaxListings > 16 || ReserveGold < 0 || ReserveGold > 1000000000 || ReturnHPPercent < 1 || ReturnHPPercent > 90 ||
                ResumeHPPercent <= ReturnHPPercent || ResumeHPPercent > 100 || MinimumFreeSlots < 1 || MinimumFreeSlots > 48 || MapBotLimit < 1 || MapBotLimit > 64 ||
                MaxDeaths < 1 || MaxDeaths > 10 || RecallItemId < 0 || StartHourUtc < 0 || EndHourUtc > 24 || StartHourUtc >= EndHourUtc)
                throw new ArgumentException("Invalid bounded gameplay plan.");
            foreach (var r in NpcRoutes)
                if (r == null || !BotConfiguration.Key(r.Key) || r.NpcId < 1 || r.PageId < 1 || r.MapId < 1 || r.X < 0 || r.Y < 0 || r.Buttons == null || r.Buttons.Length > 8)
                    throw new ArgumentException("Invalid NPC route.");
            if (NpcRoutes.Select(r => r.Key).Distinct().Count() != NpcRoutes.Length) throw new ArgumentException("Duplicate NPC route.");
            Func<string, bool> route = key => NpcRoutes.Any(r => r.Key == key);
            foreach (var p in Outbound.Concat(Inbound)) if (p == null || p.MapId < 1 || p.X < 0 || p.Y < 0 || p.NpcRouteKey != null && !route(p.NpcRouteKey)) throw new ArgumentException("Invalid route point.");
            foreach (var s in Supplies) if (s == null || s.ItemId < 1 || s.GoodId < 1 || s.MinimumCount < 0 || s.TargetCount < 1 || s.TargetCount > 1000 || s.MinimumCount > s.TargetCount || !route(s.RouteKey)) throw new ArgumentException("Invalid supply rule.");
            foreach (var s in Sales) if (s == null || s.ItemId < 1 || s.KeepCount < 0 || s.KeepCount > 1000000 || (s.Destination != "NPC" && s.Destination != "Market") || s.Destination == "NPC" && !route(s.RouteKey) || s.Destination == "Market" && (s.Price < 1 || s.Price > 1000000000)) throw new ArgumentException("Invalid sale rule.");
            foreach (var e in Equipment) if (e == null || e.ItemId < 1 || e.Slot < 0 || e.Slot > 15) throw new ArgumentException("Invalid equipment rule.");
            if (Equipment.Select(e => e.Slot).Distinct().Count() != Equipment.Length || Supplies.Select(s => s.ItemId).Distinct().Count() != Supplies.Length || Sales.Select(s => s.ItemId).Distinct().Count() != Sales.Length ||
                Sales.Any(s => Supplies.Any(p => p.ItemId == s.ItemId) || Equipment.Any(e => e.ItemId == s.ItemId) || s.ItemId == RecallItemId) || RepairRouteKey != null && !route(RepairRouteKey))
                throw new ArgumentException("Overlapping protected inventory or duplicate rules.");
        }
    }
    public sealed class RoutePoint { public int MapId { get; set; } public int X { get; set; } public int Y { get; set; } public string NpcRouteKey { get; set; } }
    public sealed class NpcRoute { public string Key { get; set; } public int NpcId { get; set; } public int PageId { get; set; } public int MapId { get; set; } public int X { get; set; } public int Y { get; set; } public int[] Buttons { get; set; } = new int[0]; }
    public sealed class SupplyRule { public int ItemId { get; set; } public int GoodId { get; set; } public string RouteKey { get; set; } public int MinimumCount { get; set; } public int TargetCount { get; set; } }
    public sealed class SaleRule { public int ItemId { get; set; } public string Destination { get; set; } public string RouteKey { get; set; } public long Price { get; set; } public int KeepCount { get; set; } }
    public sealed class EquipmentRule { public int ItemId { get; set; } public int Slot { get; set; } }
    public sealed class GameplayIntent
    {
        public int MapId { get; set; } public int X { get; set; } public int Y { get; set; } public int Range { get; set; }
        public uint TargetId { get; set; } public string Magic { get; set; } public string RouteKey { get; set; }
        public int GoodId { get; set; } public int Quantity { get; set; } public int EquipmentSlot { get; set; }
        public long Price { get; set; } public int ListingId { get; set; } public int MailId { get; set; }
    }
    public sealed class GameplaySnapshot
    {
        public int MaxHP { get; set; } public int MP { get; set; } public long Gold { get; set; }
        public int FreeSlots { get; set; } public bool SafeZone { get; set; } public bool PvPThreat { get; set; }
        public string Activity { get; set; } public string Reason { get; set; }
        public int NpcId { get; set; } public int PageId { get; set; }
        public int AttackReadyMs { get; set; } public int MoveReadyMs { get; set; }
        public bool CandidatesTruncated { get; set; } public long CandidateCursor { get; set; }
        public CandidateView[] Candidates { get; set; } = new CandidateView[0];
        public InventoryView[] Items { get; set; } = new InventoryView[0];
        public ListingView[] Listings { get; set; } = new ListingView[0];
        public MailView[] Mail { get; set; } = new MailView[0];
        public GoodView[] Goods { get; set; } = new GoodView[0];
    }
    public sealed class CandidateView { public uint ObjectId { get; set; } public string Kind { get; set; } public int X { get; set; } public int Y { get; set; } public int ItemId { get; set; } public long Quantity { get; set; } }
    public sealed class InventoryView
    {
        public ItemRef Ref { get; set; } public int ItemId { get; set; } public long Quantity { get; set; }
        public int Durability { get; set; } public int MaxDurability { get; set; } public bool Locked { get; set; }
        public long SalePrice { get; set; } public long RepairCost { get; set; }
    }
    public sealed class ListingView { public int Id { get; set; } public int ItemId { get; set; } public long Quantity { get; set; } public long Price { get; set; } public ItemRef Ref { get; set; } }
    public sealed class MailView { public int Id { get; set; } public ItemRef Ref { get; set; } public long Gold { get; set; } }
    public sealed class GoodView { public int Id { get; set; } public int ItemId { get; set; } public long UnitPrice { get; set; } public string QuoteDigest { get; set; } }
}
