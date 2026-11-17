using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using BotContracts;
using Library;
using Library.SystemModels;
using Server.Envir;
using Server.DBModels;
using Server.Models;

namespace Server.Bots
{
    internal sealed partial class BotManagement
    {
        public GameplayPlan Gameplay(long id)
        {
            Owner(); if (!CanControl(id)) return null;
            var plan = accepted.Plans.Single(x => x.Key == BotIdentity.Binding(id).PlanKey).Gameplay;
            if (plan != null) ValidateGameplay(plan);
            return plan;
        }
        void ValidateGameplay(GameplayPlan p)
        {
            if (!policy.AllowGameplay || p.MapBotLimit > policy.MaxMapBots) throw new ArgumentException("Local gameplay permission/quota required.");
            foreach (var pt in p.Outbound.Concat(p.Inbound).Concat(new[] { new RoutePoint { MapId = p.HuntMapId, X = p.HuntX, Y = p.HuntY }, new RoutePoint { MapId = p.TownMapId, X = p.TownX, Y = p.TownY } }))
                ValidatePoint(pt.MapId, pt.X, pt.Y);
            foreach (var route in p.NpcRoutes)
            {
                ValidatePoint(route.MapId, route.X, route.Y);
                var npc = SEnvir.NPCInfoList.Binding.SingleOrDefault(x => x.Index == route.NpcId);
                if (!policy.NpcIds.Contains(route.NpcId) || npc?.Region?.Map?.Index != route.MapId) throw new ArgumentException("Unpermitted NPC route.");
                var visiting = new HashSet<int>(); var done = new HashSet<int>();
                Action<NPCPage> visit = null;
                visit = page =>
                {
                    if (page == null) return;
                    if (visiting.Contains(page.Index)) throw new ArgumentException("Cyclic NPC graph.");
                    if (done.Contains(page.Index)) return;
                    if (done.Count + visiting.Count >= 32 || !policy.NpcPageIds.Contains(page.Index) || page.Actions.Count > 16 || page.Checks.Count > 16 || page.Buttons.Count > 16 || page.Goods.Count > 64 || page.Types.Count > 32) throw new ArgumentException("NPC graph exceeds bounds/permission.");
                    visiting.Add(page.Index);
                    foreach (var a in page.Actions) { ValidateAction(a); if (a.ActionType == NPCActionType.Teleport && !p.Outbound.Concat(p.Inbound).Any(pt => pt.MapId == a.MapParameter1.Index && pt.X == a.IntParameter1 && pt.Y == a.IntParameter2)) throw new ArgumentException("NPC teleport must land on an explicit route point."); }
                    visit(page.SuccessPage);
                    foreach (var check in page.Checks) visit(check.FailPage);
                    foreach (var button in page.Buttons) visit(button.DestinationPage);
                    visiting.Remove(page.Index); done.Add(page.Index);
                };
                visit(npc.EntryPage);
                if (!done.Contains(route.PageId)) throw new ArgumentException("NPC destination is not reachable.");
            }
            foreach (var rule in p.Supplies)
            {
                var route = p.NpcRoutes.Single(x => x.Key == rule.RouteKey);
                var page = Globals.NPCPageList.Binding.Single(x => x.Index == route.PageId);
                var good = page.Goods.SingleOrDefault(x => x.Index == rule.GoodId);
                if (!policy.ItemIds.Contains(rule.ItemId) || good?.Item?.Index != rule.ItemId || good.Item.ItemType != ItemType.Consumable || good.Item.Shape != 0 || !GoodPrice(good, rule.TargetCount)) throw new ArgumentException("Invalid supply good/price.");
            }
            foreach (var sale in p.Sales)
                if (!policy.SaleItemIds.Contains(sale.ItemId) || sale.Price > policy.MaxMarketPrice || !SEnvir.ItemInfoList.Binding.Any(i => i.Index == sale.ItemId)) throw new ArgumentException("Unpermitted sale item/price.");
            if (p.RecallItemId != 0 && (!policy.ItemIds.Contains(p.RecallItemId) || !SEnvir.ItemInfoList.Binding.Any(x => x.Index == p.RecallItemId && x.ItemType == ItemType.Consumable && x.Shape == 2))) throw new ArgumentException("Invalid recall item.");
            foreach (var e in p.Equipment) if (!policy.ItemIds.Contains(e.ItemId)) throw new ArgumentException("Unpermitted equipment.");
        }
        void ValidatePoint(int mapId, int x, int y)
        {
            var info = SEnvir.MapInfoList.Binding.SingleOrDefault(m => m.Index == mapId);
            Map map;
            if (!policy.MapIds.Contains(mapId) || info == null || !SEnvir.Maps.TryGetValue(info, out map) || map.GetCell(x, y) == null || map.GetCell(x,y).Movements?.Count > 0) throw new ArgumentException("Unpermitted/unloaded route cell.");
        }
        void ValidateAction(NPCAction a)
        {
            if (a.ActionType == NPCActionType.TakeGold && a.IntParameter1 >= 0 && a.IntParameter1 <= policy.MaxMarketPrice) return;
            if (a.ActionType == NPCActionType.Teleport && a.MapParameter1 != null && (a.IntParameter1 != 0 || a.IntParameter2 != 0)) { ValidatePoint(a.MapParameter1.Index, a.IntParameter1, a.IntParameter2); return; }
            throw new ArgumentException("NPC action is outside gameplay permission.");
        }
        internal static bool GoodPrice(NPCGood good, long count)
        { try { decimal price = good.Rate * good.Item.Price * count; return price >= 0 && price <= 1000000000; } catch (OverflowException) { return false; } }
    }
    // Context exists only for one synchronous ordinary NPC interaction on the game thread.
    // Every automatic success/failure jump passes this guard inside the NPC's actual loop.
    internal sealed class BotNpcContext : IDisposable
    {
        [ThreadStatic] static BotNpcContext current;
        readonly PlayerObject player;
        readonly HashSet<int> allowed;
        readonly HashSet<int> visited = new HashSet<int>();
        readonly Stopwatch elapsed = Stopwatch.StartNew();
        readonly GameplayPlan plan;
        long spending; readonly long initialGold;
        internal BotNpcContext(PlayerObject p, GameplayPlan g, IEnumerable<int> pages) { if (current != null) throw new InvalidOperationException("Nested bot NPC call."); player = p; initialGold = p.Gold; plan = g; allowed = new HashSet<int>(pages); current = this; }
        internal static void Check(PlayerObject p, NPCPage page)
        {
            if (p.Character.Account.ControlMode != AccountControlMode.SystemBot) return;
            var c = current;
            if (c == null || c.player != p || c.elapsed.ElapsedMilliseconds > 10 || c.visited.Count >= 32 || !c.allowed.Contains(page.Index) || !c.visited.Add(page.Index) || page.Actions.Count > 16 || page.Checks.Count > 16 || page.Buttons.Count > 16 || page.Goods.Count > 64) throw new InvalidOperationException("Bot NPC call exceeded approved graph/budget.");
            foreach (var a in page.Actions)
            {
                if (a.ActionType == NPCActionType.TakeGold && a.IntParameter1 >= 0) { c.spending = checked(c.spending + a.IntParameter1); if (c.spending > c.initialGold - c.plan.ReserveGold) throw new InvalidOperationException("NPC spending reserve."); }
                else if (a.ActionType == NPCActionType.Teleport && a.MapParameter1 != null && (a.IntParameter1 != 0 || a.IntParameter2 != 0) && c.plan.Outbound.Concat(c.plan.Inbound).Any(pt => pt.MapId == a.MapParameter1.Index && pt.X == a.IntParameter1 && pt.Y == a.IntParameter2))
                {
                    Map destination;
                    if(!SEnvir.Maps.TryGetValue(a.MapParameter1,out destination) || destination.GetCell(a.IntParameter1,a.IntParameter2)==null || destination.GetCell(a.IntParameter1,a.IntParameter2).Movements?.Count>0) throw new InvalidOperationException("NPC teleport destination changed.");
                }
                else throw new InvalidOperationException("NPC action changed or unapproved.");
            }
        }
        public void Dispose() { current = null; }
    }
}
