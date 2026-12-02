using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using BotContracts;
using BotDiagnostics;
using Library;
using Library.MirDB;
using MirDB;
using Library.SystemModels;
using Server.Bots;
using Server.DBModels;
using Server.Envir;
using Server.Models;
using C=Library.Network.ClientPackets;

internal static partial class GameplayTests
{
    static int checks; static long sequence, clock;
    static BotWorld world; static BotManagement manager; static BotCoordinator coordinator;
    static Request registration; static Response session; static LeaseView lease;
    static BotConfiguration configuration; static BotProvisionPolicy policy; static GameplayPlan plan;
    static Map map; static CharacterInfo character; static ItemInfo loot,npcLoot,potion,weapon,gold;
    static NPCPage shop,repair; static NPCObject merchant,smith; static NPCGood good;
    static string root,executable;
    static PlayerObject P { get { return character.Player; } }
    static void Assert(bool b,string message) { if(!b) throw new Exception("FAIL: "+message); checks++; Console.WriteLine("ok "+message); }
    static string Id() { return Guid.NewGuid().ToString("N"); }
    static Request Owned(string op,long id=0) { return new Request{ServiceId="fixture",Operation=op,ProcessInstanceId=registration.ProcessInstanceId,ServerRunId=session.ServerRunId,ServiceSessionId=session.ServiceSessionId,CharacterId=id==0?character.Index:id,Generation=lease?.Generation??0,FencingToken=lease?.FencingToken}; }
    static void Tick(int ms=200)
    {
        clock+=ms; SEnvir.Now=SEnvir.Now.AddMilliseconds(ms);
        foreach(var p in SEnvir.Players.ToArray())
            for(int n=p.ActionList.Count-1;n>=0;n--) if(p.ActionList[n].Time<=SEnvir.Now) { var action=p.ActionList[n]; p.ActionList.RemoveAt(n); p.ProcessAction(action); }
        coordinator.Tick();
        if(session!=null) { coordinator.Execute(Owned("Heartbeat")); if(lease!=null) coordinator.Execute(Owned("RenewLease")); }
    }
    static CommandResult Command(string action,GameplayIntent intent=null,ItemRef item=null,string quote=null,bool wait=true)
    {
        var r=Owned("Command"); r.CommandSeq=++sequence; r.CommandId=Protocol.CommandId(lease.FencingToken,sequence); r.Action=action; r.Payload=Protocol.Json().Serialize(intent??new GameplayIntent()); r.Item=item; r.QuoteDigest=quote;
        var reply=coordinator.Execute(r); Assert(reply.Code==Codes.Ok && reply.Results?.Length==1,"receipt "+action);
        var result=reply.Results[0];
        for(int n=0;wait && result.State=="Running" && n<90;n++) Tick();
        return result;
    }
    static void Success(CommandResult r,string message) { Assert(r.State=="Succeeded",message+" state="+r.State+" code="+r.Code); }
    static ItemInfo Item(string name,ItemType type,int price,int stack=100)
    {
        var i=SEnvir.ItemInfoList.CreateNewObject(); i.ItemName=name; i.ItemType=type; i.Price=price; i.SellRate=1; i.StackSize=stack; i.Weight=1; i.CanSell=true; i.RequiredClass=RequiredClass.Warrior; i.RequiredGender=RequiredGender.Male; i.RequiredType=RequiredType.Level; i.RequiredAmount=1; i.StatsChanged(); return i;
    }
    static NPCObject Npc(string name,NPCPage page,int x,int y)
    {
        var region=SEnvir.MapRegionList.CreateNewObject(); region.Map=map.Info; region.PointRegion=new[]{new Point(x,y)}; region.CreatePoints(24);
        var info=SEnvir.NPCInfoList.CreateNewObject(); info.NPCName=name; info.EntryPage=page; info.Region=region;
        var npc=new NPCObject{NPCInfo=info}; Assert(npc.Spawn(map.Info,new Point(x,y)),"real NPC spawn "+name); return npc;
    }
    static void Setup()
    {
        InternalSessionTests.Initialize(root); map=SEnvir.Maps.Values.Single();
        foreach(var stats in SEnvir.BaseStatList.Binding) { stats.BagWeight=10000; stats.WearWeight=10000; stats.HandWeight=10000; }
        var db=(Session)typeof(SEnvir).GetField("Session",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null); Globals.NPCPageList=db.GetCollection<NPCPage>();
        loot=Item("FixtureMarketLoot",ItemType.Ore,20); npcLoot=Item("FixtureNpcLoot",ItemType.Ore,10);
        potion=Item("FixturePotion",ItemType.Consumable,3); potion.CanAutoPot=true;
        var hp=db.GetCollection<ItemInfoStat>().CreateNewObject(); hp.Item=potion; hp.Stat=Stat.Health; hp.Amount=100; potion.StatsChanged();
        weapon=Item("FixtureSword",ItemType.Weapon,2000,1); weapon.Durability=10000; weapon.CanRepair=true;
        var dc=db.GetCollection<ItemInfoStat>().CreateNewObject(); dc.Item=weapon; dc.Stat=Stat.MinDC; dc.Amount=1000;
        dc=db.GetCollection<ItemInfoStat>().CreateNewObject(); dc.Item=weapon; dc.Stat=Stat.MaxDC; dc.Amount=1000; weapon.StatsChanged();
        gold=Item("Gold",ItemType.Nothing,0,int.MaxValue); gold.Effect=ItemEffect.Gold; SEnvir.GoldInfo=gold;
        shop=Globals.NPCPageList.CreateNewObject(); shop.DialogType=NPCDialogType.BuySell; shop.Say="fixture shop";
        repair=Globals.NPCPageList.CreateNewObject(); repair.DialogType=NPCDialogType.Repair; repair.Say="fixture repair";
        var type=db.GetCollection<NPCType>().CreateNewObject(); type.Page=repair; type.ItemType=ItemType.Weapon;
        good=db.GetCollection<NPCGood>().CreateNewObject(); good.Page=shop; good.Item=potion; good.Rate=1;
        merchant=Npc("FixtureMerchant",shop,6,4); smith=Npc("FixtureSmith",repair,6,5);
        var safe=SEnvir.SafeZoneInfoList.Binding.Single(); for(int y=1;y<=9;y++) for(int x=1;x<=9;x++) map.GetCell(x,y).SafeZone=safe;
        plan=new GameplayPlan{HuntMapId=map.Info.Index,HuntX=12,HuntY=12,TownMapId=map.Info.Index,TownX=4,TownY=4,ReserveGold=5,MinimumFreeSlots=5,
            Outbound=new[]{new RoutePoint{MapId=map.Info.Index,X=4,Y=4}},
            NpcRoutes=new[]{new NpcRoute{Key="shop",NpcId=merchant.NPCInfo.Index,PageId=shop.Index,MapId=map.Info.Index,X=5,Y=4},new NpcRoute{Key="repair",NpcId=smith.NPCInfo.Index,PageId=repair.Index,MapId=map.Info.Index,X=5,Y=5}},
            Supplies=new[]{new SupplyRule{ItemId=potion.Index,GoodId=good.Index,RouteKey="shop",MinimumCount=1,TargetCount=3}},
            Sales=new[]{new SaleRule{ItemId=loot.Index,Destination="Market",Price=15},new SaleRule{ItemId=npcLoot.Index,Destination="NPC",RouteKey="shop"}},
            Equipment=new[]{new EquipmentRule{ItemId=weapon.Index,Slot=(int)EquipmentSlot.Weapon}},RepairRouteKey="repair"};
        configuration=new BotConfiguration{Version="b-v1",Profiles=new[]{new BotProfile{Key="warrior",SeedRevision="seed1",Class=0,Gender=0,Level=10,Gold=500,MapId=map.Info.Index,BindId=safe.Index,X=4,Y=4,
            Items=new[]{new ItemSeed{ItemId=potion.Index,Count=3,Slot=0},new ItemSeed{ItemId=weapon.Index,Count=1,Slot=1}},Magics=new MagicSeed[0],Potions=new[]{new PotionSetting{Kind="HP",Slot=0,ItemId=potion.Index,Threshold=500}}}},
            Plans=new[]{new BotPlan{Key="farm",Capabilities=BotActions.All,Gameplay=plan}},Instances=new[]{"alpha","beta"}.Select(k=>new BotInstance{Key=k,Name="BFarm"+k,ProfileKey="warrior",PlanKey="farm",ProvisioningRequestId=Id()}).ToArray()};
        policy=new BotProvisionPolicy{ServiceId="fixture",AllowCreation=true,AllowGameplay=true,MaxLevel=10,MaxGold=500,MapIds=new[]{map.Info.Index},BindIds=new[]{safe.Index},ItemIds=new[]{potion.Index,weapon.Index},NpcIds=new[]{merchant.NPCInfo.Index,smith.NPCInfo.Index},NpcPageIds=new[]{shop.Index,repair.Index},SaleItemIds=new[]{loot.Index,npcLoot.Index}};
        manager=new BotManagement(policy,SEnvir.BotCheckpoint);
        var pre=manager.Execute(new Request{Operation="Preflight",Configuration=configuration},true); Assert(pre.Code==Codes.Ok,"gameplay config validates real maps/NPC/goods: "+pre.Message);
        var active=manager.Execute(new Request{Operation="ActivateConfiguration",Configuration=configuration,ConfigurationDigest=pre.ConfigurationDigest},true); Assert(active.Code==Codes.Ok,"gameplay config activated");
        foreach(var i in configuration.Instances) Assert(manager.Execute(new Request{Operation="Provision",InstanceKey=i.Key,ProvisioningRequestId=i.ProvisioningRequestId,ConfigurationDigest=active.ConfigurationDigest},true).Code==Codes.Ok,"provision "+i.Key);
        character=SEnvir.BotCharacterInfoList.Binding.Single(b=>b.InstanceKey=="alpha").Character;
        world=new BotWorld(); coordinator=new BotCoordinator("fixture",()=>clock,world,new BotLimits{ResultCapacity=4},manager); coordinator.Ready();
        registration=new Request{Operation="Register",ServiceId="fixture",ProcessInstanceId=Id(),RegistrationRequestId=Id()}; session=coordinator.Execute(registration); Assert(session.Code==Codes.Ok,"register gameplay controller");
        lease=coordinator.Execute(Owned("Acquire")).Lease; Assert(lease!=null,"acquire gameplay role");
        Success(Command("Spawn"),"spawn ordinary internal player");
    }
    static InventoryView Ref(ItemInfo info,string container="Inventory") { return world.Observe(character.Index).Gameplay.Items.First(i=>i.ItemId==info.Index && i.Ref?.Container==container); }
    static UserItem Gain(ItemInfo info,long count,UserItemFlags flags=UserItemFlags.None)
    { var item=SEnvir.CreateFreshItem(info); item.Count=count; item.Flags=flags; P.GainItem(item); return item; }
    static void Move(int x,int y,int range=0) { Success(Command("MoveTo",new GameplayIntent{MapId=map.Info.Index,X=x,Y=y,Range=range}),"bounded ordinary movement to "+x+","+y); }
    static void Validation()
    {
        foreach(var name in new[]{"bots.example.json","bots.gameplay.example.json"})
        { var example=Protocol.Json().Deserialize<BotConfiguration>(File.ReadAllText(Path.Combine(root,name))); example.Validate(); Assert(true,"shipped example passes structural validation: "+name); }
        var bad=Protocol.Json().Deserialize<BotConfiguration>(Protocol.Json().Serialize(configuration)); bad.Version="bad-loop";
        shop.SuccessPage=shop; Assert(manager.Execute(new Request{Operation="Preflight",Configuration=bad},true).Code==Codes.Invalid,"cyclic NPC graph fails preflight");
        bool blocked=false; try{merchant.NPCCall(P,shop);}catch(InvalidOperationException){blocked=true;} Assert(blocked,"ordinary internal NPC loop rejects calls without approved context"); shop.SuccessPage=null;
        var db=(Session)typeof(SEnvir).GetField("Session",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
        var gift=db.GetCollection<NPCAction>().CreateNewObject(); gift.Page=shop; gift.ActionType=NPCActionType.GiveGold; gift.IntParameter1=100;
        long before=P.Gold; Assert(manager.Execute(new Request{Operation="Preflight",Configuration=bad},true).Code==Codes.Invalid,"NPC GiveGold cannot become farming income");
        Assert(Command("NpcOpen",new GameplayIntent{RouteKey="shop"}).State=="Rejected" && P.Gold==before,"runtime blocks changed unauthorized NPC actions before gift"); gift.Delete();
        shop.SuccessPage=shop; blocked=false;
        try { using(new BotNpcContext(P,plan,new[]{shop.Index})) merchant.NPCCall(P,shop); } catch(InvalidOperationException) { blocked=true; }
        Assert(blocked,"actual ordinary NPC loop detects repeat within approved context"); shop.SuccessPage=null;
        Move(5,4);
        var fee=db.GetCollection<NPCAction>().CreateNewObject(); fee.Page=shop; fee.ActionType=NPCActionType.TakeGold; fee.IntParameter1=2;
        before=P.Gold; Success(Command("NpcOpen",new GameplayIntent{RouteKey="shop"}),"approved ordinary NPC fee executes"); Assert(P.Gold==before-2,"NPC fee debits ordinary gold");
        var teleport=db.GetCollection<NPCAction>().CreateNewObject(); teleport.Page=shop; teleport.ActionType=NPCActionType.Teleport; teleport.MapParameter1=map.Info; teleport.IntParameter1=4; teleport.IntParameter2=4;
        before=P.Gold; Success(Command("NpcOpen",new GameplayIntent{RouteKey="shop"}),"approved fee and explicit-route NPC teleport execute"); Assert(P.Gold==before-2 && P.CurrentLocation==new Point(4,4),"ordinary teleport reaches approved point with one fee"); teleport.Delete(); fee.Delete();
        teleport=db.GetCollection<NPCAction>().CreateNewObject(); teleport.Page=shop; teleport.ActionType=NPCActionType.Teleport; teleport.MapParameter1=map.Info; teleport.IntParameter1=plan.HuntX-1; teleport.IntParameter2=plan.HuntY-1;
        Assert(manager.Execute(new Request{Operation="Preflight",Configuration=bad},true).Code==Codes.Invalid,"activity area does not authorize new NPC teleport landing points");
        var location=P.CurrentLocation;
        Assert(Command("NpcOpen",new GameplayIntent{RouteKey="shop"}).State=="Rejected" && P.CurrentLocation==location,"runtime rejects teleport inside activity area without an explicit route point"); teleport.Delete();
        var beta=SEnvir.BotCharacterInfoList.Binding.Single(b=>b.InstanceKey=="beta").Character;
        var acquire=Owned("Acquire",beta.Index); var held=coordinator.Execute(acquire).Lease;
        var spawn=Owned("Command",beta.Index); spawn.Generation=held.Generation; spawn.FencingToken=held.FencingToken; spawn.CommandSeq=1; spawn.CommandId=Protocol.CommandId(held.FencingToken,1); spawn.Action="Spawn";
        Assert(coordinator.Execute(spawn).Results[0].Code==Codes.Busy && beta.Player==null,"server enforces hunt map quota even if controller bypasses scheduler");
        var release=Owned("Release",beta.Index); release.Generation=held.Generation; release.FencingToken=held.FencingToken; coordinator.Execute(release);
    }
    static void Assets()
    {
        Success(Command("Equip",new GameplayIntent{EquipmentSlot=(int)EquipmentSlot.Weapon},Ref(weapon).Ref),"ordinary warrior equipment");
        Move(5,4); Success(Command("NpcOpen",new GameplayIntent{RouteKey="shop"}),"approved shop entry uses real NPC call");
        var source=Gain(npcLoot,3); var stale=Ref(npcLoot).Ref; source.Count=4;
        long before=P.Gold; var rejected=Command("Sell",new GameplayIntent{RouteKey="shop"},stale);
        Assert(rejected.Code==Codes.ItemChanged && source.Count==4 && P.Gold==before,"changed stack cannot be sold using stale item ref");
        var sell=Owned("Command"); sell.CommandSeq=++sequence; sell.CommandId=Protocol.CommandId(lease.FencingToken,sequence); sell.Action="Sell"; sell.Payload=Protocol.Json().Serialize(new GameplayIntent{RouteKey="shop"}); sell.Item=Ref(npcLoot).Ref; sell.Item.OperationQuantity=2;
        Success(coordinator.Execute(sell).Results[0],"ordinary NPC sale succeeds"); long soldGold=P.Gold;
        Success(coordinator.Execute(sell).Results[0],"same sale envelope returns original receipt"); Assert(P.Gold==soldGold && source.Count==2,"duplicate sale creates no gold or item delta");
        sell.Item.OperationQuantity=1; Assert(coordinator.Execute(sell).Code==Codes.Conflict,"changed body with identical command ID rejected");
        source.Flags|=UserItemFlags.Locked; Assert(Command("Sell",item:Ref(npcLoot).Ref).State=="Rejected" && source.Count==2,"locked sale item preserved"); source.Flags=UserItemFlags.None;
        var supply=P.Inventory.First(x=>x?.Info==potion); supply.Count=1;
        var goodsDb=(Session)typeof(SEnvir).GetField("Session",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
        var unrelatedGoods=new List<NPCGood>();
        for(int n=0;n<32;n++) { var extra=goodsDb.GetCollection<NPCGood>().CreateNewObject(); extra.Page=shop; extra.Item=npcLoot; extra.Rate=1; unrelatedGoods.Add(extra); }
        good.Page=null; good.Page=shop;
        Assert(shop.Goods.IndexOf(good)==32,"configured supply is beyond first 32 shop goods");
        var quotes=world.Observe(character.Index).Gameplay.Goods;
        Assert(quotes.Length<=8 && quotes.Any(x=>x.Id==good.Index),"bounded snapshot retains configured supplies regardless of shop order");
        var quote=quotes.Single(x=>x.Id==good.Index);
        foreach(var extra in unrelatedGoods) extra.Delete();
        Success(Command("Buy",new GameplayIntent{RouteKey="shop",GoodId=good.Index,Quantity=2},quote:quote.QuoteDigest),"ordinary supply purchase");
        Assert(P.Inventory.Where(x=>x?.Info==potion).Sum(x=>x.Count)==3 && P.Gold==soldGold-6,"supply item and gold deltas match ordinary price");
        good.Rate=2; Assert(Command("Buy",new GameplayIntent{RouteKey="shop",GoodId=good.Index,Quantity=1},quote:quote.QuoteDigest).Code==Codes.ItemChanged,"stale NPC quote rejected"); good.Rate=1;
        Move(5,5); Success(Command("NpcOpen",new GameplayIntent{RouteKey="repair"}),"open real repair page");
        var sword=P.Equipment[(int)EquipmentSlot.Weapon]; sword.CurrentDurability=1000; before=P.Gold; long repairCost=sword.RepairCost(false);
        Success(Command("Repair",item:Ref(weapon,"Equipment").Ref),"ordinary repair succeeds"); Assert(sword.CurrentDurability>1000 && P.Gold==before-repairCost,"repair uses ordinary durability and gold rules");
        var item=Gain(loot,3); var marketRef=Ref(loot).Ref; marketRef.OperationQuantity=2;
        Success(Command("Consign",new GameplayIntent{Price=15},marketRef),"ordinary market consignment"); Assert(P.Character.Account.Auctions.Count==1 && item.Count==1,"consign transfers actual inventory quantity");
        var listing=world.Observe(character.Index).Gameplay.Listings.Single(); listing.Ref.OperationQuantity=1;
        Success(Command("CancelConsign",new GameplayIntent{ListingId=listing.Id},listing.Ref),"partial own listing cancellation"); Assert(P.Character.Account.Auctions.Single().Item.Count==1,"listing remainder preserved");
        HumanBuy();
        FullBagCancellation();
    }
    static void FullBagCancellation()
    {
        var saleRef=Ref(loot).Ref;
        Success(Command("Consign",new GameplayIntent{Price=15},saleRef),"listing for full-bag cancellation");
        var listing=world.Observe(character.Index).Gameplay.Listings.Single();
        var previousCounts=P.Inventory.Where(x=>x?.Info==loot).ToDictionary(x=>x,x=>x.Count);
        foreach(var item in previousCounts.Keys) item.Count=loot.StackSize;
        var fillers=new List<UserItem>();
        for(int slot=0;slot<P.Inventory.Length;slot++) if(P.Inventory[slot]==null)
        { var filler=SEnvir.CreateFreshItem(npcLoot); filler.Count=npcLoot.StackSize; filler.Character=character; filler.Slot=slot; P.Inventory[slot]=filler; fillers.Add(filler); }
        P.RefreshWeight();
        Assert(!P.CanGainItems(false,new ItemCheck(loot,1,UserItemFlags.None,TimeSpan.Zero)),"full inventory cannot receive canceled listing");
        long before=character.Account.Mail.SelectMany(m=>m.Items).Where(x=>x.Info==loot).Sum(x=>x.Count);
        Success(Command("CancelConsign",new GameplayIntent{ListingId=listing.Id},listing.Ref),"ordinary full-bag cancel succeeds via mail");
        Assert(character.Account.Auctions.Count==0 && character.Account.Mail.SelectMany(m=>m.Items).Where(x=>x.Info==loot).Sum(x=>x.Count)==before+1,"canceled listing transfers exactly once to ordinary mail");
        Assert(Command("CancelConsign",new GameplayIntent{ListingId=listing.Id},listing.Ref).State=="Rejected" && character.Account.Mail.SelectMany(m=>m.Items).Where(x=>x.Info==loot).Sum(x=>x.Count)==before+1,"removed listing cannot create a second cancellation mail");
        foreach(var filler in fillers) { P.Inventory[filler.Slot]=null; filler.Delete(); }
        foreach(var previous in previousCounts) previous.Key.Count=previous.Value;
        P.RefreshWeight();
    }
    static void HumanBuy()
    {
        var human=SEnvir.CharacterInfoList.Binding.Single(c=>c.Account.ControlMode==AccountControlMode.Human);
        var networkMethod=typeof(InternalSessionTests).GetMethod("Network",BindingFlags.Static|BindingFlags.NonPublic); object[] args={human,null}; var con=(SConnection)networkMethod.Invoke(null,args); var peer=(TcpClient)args[1];
        var baseline=BotHost.CountPopulation();
        SEnvir.StartGame(new C.StartGame{CharacterIndex=human.Index},con); var person=human.Player; Assert(person!=null,"real socket human buyer spawns");
        var population=BotHost.CountPopulation(); Assert(population.HumanPlayers==baseline.HumanPlayers+1 && population.BotPlayers==baseline.BotPlayers && population.BotPlayers==1,"management counts socket humans separately from internal bots");
        var watcher=SEnvir.CharacterInfoList.CreateNewObject(); watcher.Account=SEnvir.AccountInfoList.CreateNewObject(); watcher.Account.Password=new byte[64]; watcher.Account.EMailAddress="observer@fixture.invalid"; watcher.CharacterName="FixtureObserver";
        object[] watcherArgs={watcher,null}; var observer=(SConnection)networkMethod.Invoke(null,watcherArgs); var watcherPeer=(TcpClient)watcherArgs[1];
        observer.Stage=GameStage.Observer; observer.Observed=con; con.Observers.Add(observer);
        population=BotHost.CountPopulation(); Assert(population.Observers==baseline.Observers+1 && population.HumanPlayers==baseline.HumanPlayers+1,"observation connections are not counted as additional player entities");
        observer.Disconnect(); watcherPeer.Close(); Assert(BotHost.CountPopulation().Observers==baseline.Observers,"disconnected observers leave management population counts");
        person.Teleport(map,new Point(4,5)); person.NPCCall(merchant.ObjectID); Assert(person.NPC==merchant && person.NPCPage==shop,"ordinary human NPC entry remains available without bot traversal context"); person.Gold=100; var listing=character.Account.Auctions.Single(); con.MPSearchResults.Add(listing);
        person.MarketPlaceBuy(new C.MarketPlaceBuy{Index=listing.Index,Count=1});
        Assert(person.Gold==85 && person.Inventory.Any(x=>x?.Info==loot) && character.Account.Auctions.Count==0,"human buys bot listing through ordinary market path");
        var receipt=world.Observe(character.Index).Gameplay.Mail.Single(); receipt.Ref.OperationQuantity=(int)receipt.Gold; long before=P.Gold;
        Success(Command("CollectMail",new GameplayIntent{MailId=receipt.Id},receipt.Ref),"bot collects ordinary market sale mail"); Assert(P.Gold==before+receipt.Gold,"market proceeds reach spendable gold after ordinary tax");
        person.CombatTime=DateTime.MinValue; con.Disconnect(); peer.Close();
    }
    static MonsterObject Monster(int x,int y)
    {
        var info=SEnvir.MonsterInfoList.CreateNewObject(); info.MonsterName="FixtureMob"; info.Level=1; info.Stats[Stat.Health]=1; info.Experience=0; info.MoveDelay=1000; info.AttackDelay=1000;
        var db=(Session)typeof(SEnvir).GetField("Session",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null); var drop=db.GetCollection<DropInfo>().CreateNewObject(); drop.Monster=info; drop.Item=npcLoot; drop.Chance=1; drop.Amount=1;
        var mob=new MonsterObject{MonsterInfo=info}; Assert(mob.Spawn(map.Info,new Point(x,y)),"real monster spawned with ordinary drop table"); return mob;
    }
    static void BoundsAndRecovery()
    {
        var drops=new List<ItemObject>(); var seen=new HashSet<uint>();
        for(int n=0;n<24;n++) { var item=SEnvir.CreateFreshItem(npcLoot); var d=new ItemObject{Item=item,ExpireTime=SEnvir.Now.AddHours(1)}; Assert(d.Spawn(map.Info,P.CurrentLocation),"crowded candidate fixture spawn"); drops.Add(d); }
        var distant=new ItemObject{Item=SEnvir.CreateFreshItem(npcLoot),ExpireTime=SEnvir.Now.AddHours(1)};
        Assert(distant.Spawn(map.Info,new Point(P.CurrentLocation.X<12?P.CurrentLocation.X+6:P.CurrentLocation.X-6,P.CurrentLocation.Y<12?P.CurrentLocation.Y+6:P.CurrentLocation.Y-6)),"distant candidate coexists with crowded local drops");
        for(int n=0;n<30;n++) { var view=world.Observe(character.Index).Gameplay;
            Assert(view.Candidates.Any(c=>drops.Any(d=>d.ObjectID==c.ObjectId)),"nearby candidates remain visible across partial distant slices");
            Assert(view.Candidates.Select(c=>c.ObjectId).Distinct().Count()==view.Candidates.Length,"local and rotating discovery do not duplicate candidates"); Assert(view.Candidates.Length<=16 && view.CandidatesTruncated,"candidate snapshot remains bounded"); foreach(var c in view.Candidates) seen.Add(c.ObjectId); }
        Assert(drops.All(d=>seen.Contains(d.ObjectID)),"rotating crowded-cell cursor eventually includes every candidate");
        Assert(seen.Contains(distant.ObjectID),"local priority preserves distant rotating discovery under crowding"); distant.Despawn();
        var owner=SEnvir.CharacterInfoList.Binding.First(c=>c.Account.ControlMode==AccountControlMode.Human).Account; drops[0].Account=owner;
        for(int n=0;n<6;n++) Assert(world.Observe(character.Index).Gameplay.Candidates.All(c=>c.ObjectId!=drops[0].ObjectID),"nearby snapshots exclude another account's protected loot");
        Assert(Command("Loot",new GameplayIntent{TargetId=drops[0].ObjectID}).State=="Rejected","other account loot ownership is enforced");
        foreach(var d in drops) d.Despawn();
        var supply=P.Inventory.First(x=>x?.Info==potion); long count=supply.Count, coins=P.Gold; supply.Count=1; P.Gold=plan.ReserveGold+2;
        Move(5,4); Success(Command("NpcOpen",new GameplayIntent{RouteKey="shop"}),"supply reserve test opens shop"); var q=world.Observe(character.Index).Gameplay.Goods.Single(x=>x.Id==good.Index);
        Assert(Command("Buy",new GameplayIntent{RouteKey="shop",GoodId=good.Index,Quantity=1},quote:q.QuoteDigest).State=="Rejected" && P.Gold==plan.ReserveGold+2 && supply.Count==1,"insufficient reserve cannot buy or change assets"); supply.Count=count; P.Gold=coins;
        var thing=Gain(npcLoot,1); var stale=Ref(npcLoot).Ref; npcLoot.SellRate=2;
        Assert(Command("Sell",item:stale).Code==Codes.ItemChanged,"item definition price revision invalidates sale reference"); npcLoot.SellRate=1;
        var simple=new GameplayPlan{TownMapId=1,TownX=4,TownY=4,HuntMapId=1,HuntX=12,HuntY=12,MaxDeaths=2};
        var snapshot=new Observation{MapId=1,X=12,Y=12,HP=100,Gameplay=new GameplaySnapshot{MaxHP=100,FreeSlots=40}};
        var brain=new BotService.GameplayBrain(simple); brain.State="Hunt"; snapshot.Gameplay.PvPThreat=true; brain.Decide(snapshot,new DateTime(2026,11,16,12,0,0,DateTimeKind.Utc)); Assert(brain.State=="Return","PvP threat switches to retreat without attacking human");
        brain=new BotService.GameplayBrain(simple); snapshot.Dead=true; Assert(brain.Decide(snapshot,DateTime.UtcNow)?.Action=="Revive","first death requests ordinary revival"); snapshot.Dead=false; snapshot.Gameplay.PvPThreat=false; brain.Decide(snapshot,DateTime.UtcNow); snapshot.Dead=true; Assert(brain.Decide(snapshot,DateTime.UtcNow)==null && brain.HaltReason!=null,"death limit stops repeated revival");
        brain=new BotService.GameplayBrain(simple); brain.Pending=new Request{Action="Sell"}; brain.Complete(new CommandResult{State="Rejected",Code=Codes.NeedsObservation},DateTime.UtcNow); Assert(brain.HaltReason!=null && brain.Pending==null,"ambiguous asset outcome halts instead of generating new sale ID");
        simple.StartHourUtc=8; simple.EndHourUtc=9; snapshot.Dead=false; brain=new BotService.GameplayBrain(simple); brain.State="Hunt"; brain.Decide(snapshot,new DateTime(2026,11,16,12,0,0,DateTimeKind.Utc)); Assert(brain.State=="Return","outside UTC activity window returns to town");
        Move(4,4);
        var crowd=new List<NPCObject>();
        for(int y=11;y<=13;y++) for(int x=11;x<=13;x++) { var occupant=new NPCObject{NPCInfo=merchant.NPCInfo}; Assert(occupant.Spawn(map.Info,new Point(x,y)),"crowded center occupant spawns"); occupant.CellTime=SEnvir.Now; crowd.Add(occupant); }
        Assert(crowd.All(c=>c.CurrentCell.IsBlocking(P,true)),"all center cells retain ordinary collision");
        Success(Command("MoveTo",new GameplayIntent{MapId=map.Info.Index,X=plan.HuntX,Y=plan.HuntY,Range=plan.HuntRadius}),"activity arrival succeeds with all nine old arrival cells occupied");
        Assert(Functions.InRange(P.CurrentLocation,new Point(plan.HuntX,plan.HuntY),plan.HuntRadius) && !Functions.InRange(P.CurrentLocation,new Point(plan.HuntX,plan.HuntY),1),"arrival stops inside configured area without overlapping the crowded center");
        var areaLocation=P.CurrentLocation;
        foreach(var intent in new[]{
            new GameplayIntent{MapId=map.Info.Index,X=13,Y=12,Range=plan.HuntRadius},
            new GameplayIntent{MapId=map.Info.Index,X=12,Y=12,Range=plan.HuntRadius,TargetId=123},
            new GameplayIntent{MapId=map.Info.Index,X=12,Y=12,Range=plan.HuntRadius+1}})
            Assert(Command("MoveTo",intent).State=="Rejected" && P.CurrentLocation==areaLocation,"expanded arrival range cannot authorize an arbitrary point, target or radius");
        foreach(var occupant in crowd) occupant.Despawn();
        // A distant open route must not spend several ticks flooding unrelated cells:
        // by then the ordinary crowd can invalidate its first step before movement starts.
        Move(4,20); Tick(1000);
        var directed=Command("MoveTo",new GameplayIntent{MapId=map.Info.Index,X=20,Y=4,Range=1},wait:false);
        Tick();
        var directedWorks=(System.Collections.IDictionary)typeof(BotWorld).GetField("work",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(world);
        var directedWork=directedWorks[(long)character.Index];
        var directedPath=(Queue<Point>)directedWork.GetType().GetField("Path",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(directedWork);
        Assert(directedPath!=null && directedPath.Count==15,"open diagonal approach produces the shortest route within one 64-expansion tick");
        Assert((int)directedWork.GetType().GetField("Expansions",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(directedWork)<=64,"directed search preserves per-tick expansion limit");
        for(int n=0;directed.State=="Running" && n<85;n++) Tick();
        Success(directed,"bounded directed route executes ordinary movement to authorized range");
        Move(12,12); P.PvPTime=SEnvir.Now; Assert(world.Observe(character.Index).Gameplay.PvPThreat,"snapshot interprets PvPTime as last hit, not expiry"); P.PvPTime=DateTime.MinValue;
        // Install an obstacle on the already planned next step, while an ordinary detour remains open.
        var detour=Command("MoveTo",new GameplayIntent{MapId=map.Info.Index,X=18,Y=12},wait:false);
        var works=(System.Collections.IDictionary)typeof(BotWorld).GetField("work",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(world);
        object navigation=null; Queue<Point> path=null;
        for(int n=0;n<20 && (path==null || path.Count==0);n++)
        {
            Tick(); navigation=works[(long)character.Index];
            if(navigation!=null) path=(Queue<Point>)navigation.GetType().GetField("Path",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(navigation);
        }
        Assert(path!=null && path.Count>0,"dynamic detour fixture intercepts a pending cached path");
        var originalDeadline=(DateTime)navigation.GetType().GetField("Deadline",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(navigation);
        var initialExpansions=(int)navigation.GetType().GetField("Expansions",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(navigation);
        var blockedPoint=path.Peek(); var blocker=new NPCObject{NPCInfo=merchant.NPCInfo};
        Assert(blocker.Spawn(map.Info,blockedPoint),"transient path blocker spawns");
        blocker.CellTime=SEnvir.Now; // Mature occupancy: do not test inside the ordinary 300ms spawn overlap grace.
        Assert(map.GetCell(blockedPoint).IsBlocking(P,true),"transient blocker has effective ordinary collision");
        int detourTicks=0;
        while(detour.State=="Running" && detourTicks++<70) { Tick(); Assert(P.CurrentLocation!=blockedPoint,"ordinary detour never overlaps blocker"); }
        Success(detour,"cached path replans around new occupancy without replacing command");
        Assert((int)navigation.GetType().GetField("Replans",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(navigation)>0,"detour actually consumed bounded replan budget");
        Assert((int)navigation.GetType().GetField("Expansions",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(navigation)>=initialExpansions && (int)navigation.GetType().GetField("Expansions",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(navigation)<=4096,"replans preserve cumulative search budget");
        Assert((DateTime)navigation.GetType().GetField("Deadline",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(navigation)==originalDeadline,"replans do not extend original command deadline");
        blocker.Despawn(); Move(12,12); Tick(1000);
        var brief=Command("MoveTo",new GameplayIntent{MapId=map.Info.Index,X=18,Y=12},wait:false);
        navigation=null; path=null;
        for(int n=0;n<20 && (path==null || path.Count==0);n++)
        {
            Tick(); navigation=works[(long)character.Index];
            if(navigation!=null) path=(Queue<Point>)navigation.GetType().GetField("Path",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(navigation);
        }
        Assert(path!=null && path.Count>0,"brief occupancy fixture intercepts a cached path");
        originalDeadline=(DateTime)navigation.GetType().GetField("Deadline",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(navigation);
        var waitingAt=P.CurrentLocation; blockedPoint=path.Peek(); blocker=new NPCObject{NPCInfo=merchant.NPCInfo};
        Assert(blocker.Spawn(map.Info,blockedPoint),"brief occupancy blocker spawns"); blocker.CellTime=SEnvir.Now;
        Tick();
        Assert(brief.State=="Running" && P.CurrentLocation==waitingAt && (int)navigation.GetType().GetField("Replans",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(navigation)==0,"brief ordinary collision waits without overlapping or consuming a replan");
        Tick(200); blocker.Despawn(); Tick(50);
        Assert(P.CurrentLocation==blockedPoint && (int)navigation.GetType().GetField("Replans",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(navigation)==0,"cleared next cell immediately resumes the same cached path inside the wait window");
        for(int n=0;brief.State=="Running" && n<70;n++) Tick();
        Success(brief,"brief occupant does not force a replacement command or search");
        Assert((DateTime)navigation.GetType().GetField("Deadline",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(navigation)==originalDeadline,"occupancy waiting never extends the command deadline");
        Move(12,12);
        var moving=Command("MoveTo",new GameplayIntent{MapId=map.Info.Index,X=18,Y=12},wait:false); Tick(); Tick();
        var walls=new List<NPCObject>(); for(int y=-1;y<=1;y++) for(int x=-1;x<=1;x++) if(x!=0 || y!=0) { var wall=new NPCObject{NPCInfo=merchant.NPCInfo}; if(wall.Spawn(map.Info,new Point(P.CurrentLocation.X+x,P.CurrentLocation.Y+y))) walls.Add(wall); }
        for(int n=0;moving.State=="Running" && n<40;n++) Tick(); Assert(moving.State=="Rejected","dynamic obstacle terminates movement within bounded work"); foreach(var wall in walls) wall.Despawn();
    }
    static void TargetArrival()
    {
        Move(12,12);
        var target=Monster(18,12); var other=Monster(13,12);
        var approach=Command("MoveTo",new GameplayIntent{MapId=map.Info.Index,X=18,Y=12,Range=1,TargetId=target.ObjectID},wait:false);
        Tick(); Assert(approach.State=="Running","a different adjacent monster cannot complete target movement");
        other.Despawn(); var location=P.CurrentLocation;
        Assert(target.Teleport(map,new Point(location.X+1,location.Y)),"selected monster moves beside player before old destination");
        Tick(); Success(approach,"selected nearby target completes movement before stale destination");
        Assert(P.CurrentLocation==location && !target.Dead && P.ActionList.Count==0,"target arrival neither moves again nor attacks automatically");
        Assert(Command("MoveTo",new GameplayIntent{MapId=map.Info.Index+1,X=18,Y=12,Range=1,TargetId=target.ObjectID}).State=="Rejected","nearby target does not bypass map authorization");
        Assert(Command("MoveTo",new GameplayIntent{MapId=map.Info.Index,X=18,Y=12,Range=3,TargetId=target.ObjectID}).State=="Rejected","nearby target does not bypass arrival-range authorization");
        target.PetOwner=P;
        var petMove=Command("MoveTo",new GameplayIntent{MapId=map.Info.Index,X=18,Y=12,Range=1,TargetId=target.ObjectID},wait:false);
        Tick(); Assert(petMove.State=="Running","player-owned pet cannot trigger target arrival");
        target.PetOwner=null; Assert(target.Teleport(map,new Point(P.CurrentLocation.X+1,P.CurrentLocation.Y)),"selected ordinary monster remains locally reachable");
        Tick(); Success(petMove,"ordinary target arrival resumes without replacing command"); target.Despawn();
    }
    static void Combat()
    {
        Move(12,12); var mob=Monster(13,12); Tick(1100);
        var attack=Command("Attack",new GameplayIntent{TargetId=mob.ObjectID},wait:false); Assert(attack.State=="Running","attack receipt does not claim damage at acceptance");
        for(int n=0;attack.State=="Running" && n<25;n++) Tick();
        Success(attack,"ordinary delayed melee finishes"); Assert(mob.Dead,"normal warrior melee kills real monster");
        var drops=map.Objects.OfType<ItemObject>().Where(d=>d.Item?.Info==npcLoot).ToArray(); Assert(drops.Length>0,"normal monster death creates actual world loot");
        var drop=drops[0]; Move(drop.CurrentLocation.X,drop.CurrentLocation.Y,1); long count=P.Inventory.Where(i=>i?.Info==npcLoot).Sum(i=>i.Count);
        Success(Command("Loot",new GameplayIntent{TargetId=drop.ObjectID}),"ordinary loot pickup"); Assert(P.Inventory.Where(i=>i?.Info==npcLoot).Sum(i=>i.Count)>count && drop.Node==null,"world drop transfers into real inventory exactly once");
        Assert(Command("Loot",new GameplayIntent{TargetId=drop.ObjectID}).State=="Rejected","second pickup cannot duplicate removed drop");
        var pet=Monster(P.CurrentLocation.X+1,P.CurrentLocation.Y); pet.PetOwner=P; Assert(!P.CanAttackTarget(pet),"bot cannot attack player-owned pets even in All mode"); pet.PetOwner=null; pet.Despawn();
        var moving=Command("MoveTo",new GameplayIntent{MapId=map.Info.Index,X=20,Y=20},wait:false);
        for(int n=0;n<12;n++) Command("Inspect"); Assert(moving.State=="Running","running movement receipt retained past result cache capacity");
        var position=P.CurrentLocation; coordinator.Execute(Owned("Release")); for(int n=0;n<12;n++) Tick(1000); Assert(moving.State=="Canceled" && character.Player==null,"release cancels pending move and cleans ordinary role");
        lease=coordinator.Execute(Owned("Acquire")).Lease; sequence=0; Success(Command("Spawn"),"reacquire after cleanup");
        P.TownRevive(); P.Dead=true; P.CurrentHP=0; Success(Command("Revive"),"ordinary death recovery"); Assert(!P.Dead && P.CurrentLocation==new Point(4,4),"revive returns to actual bind point");
    }
    static void EmptyHuntRecovery()
    {
        var g=new GameplayPlan{TownMapId=1,TownX=4,TownY=4,HuntMapId=1,HuntX=12,HuntY=12,HuntRadius=6};
        var now=new DateTime(2026,11,17,12,0,0,DateTimeKind.Utc);
        var o=new Observation{MapId=1,X=18,Y=7,HP=100,Gameplay=new GameplaySnapshot{MaxHP=100,FreeSlots=40,CandidatesTruncated=true,CandidateCursor=100}};
        var b=new BotService.GameplayBrain(g){State="Hunt"};
        Assert(b.Decide(o,now)==null,"first empty edge snapshot waits for rotating discovery");
        o.Gameplay.CandidateCursor=724; Assert(b.Decide(o,now.AddSeconds(1))==null,"partial discovery cannot trigger empty-area recovery");
        o.Gameplay.CandidateCursor=725; var request=b.Decide(o,now.AddSeconds(2));
        Assert(request?.Action=="MoveTo","full empty discovery at activity edge returns toward configured observation point");
        var intent=Protocol.Json().Deserialize<GameplayIntent>(request.Payload);
        Assert(intent.MapId==g.HuntMapId && intent.X==g.HuntX && intent.Y==g.HuntY && intent.Range==2 && intent.TargetId==0,"empty-area recovery uses known authorized center and ordinary two-cell arrival");
        b.Pending=request; Assert(b.Decide(o,now.AddSeconds(3))==null,"recovery never replaces an unresolved movement command");
        b.Complete(new CommandResult{State="Succeeded",Code=Codes.Ok},now.AddSeconds(4));
        o.X=12; o.Y=12; o.Gameplay.CandidateCursor=2000;
        Assert(b.Decide(o,now.AddSeconds(5))==null,"empty center stays still rather than inventing an off-map patrol point");
        o.X=18; o.Y=7; b=new BotService.GameplayBrain(g){State="Hunt"};
        b.Decide(o,now); o.Gameplay.CandidateCursor=1; Assert(b.Decide(o,now.AddSeconds(1))==null,"reset observation cursor restarts discovery window");
        o.Gameplay.CandidateCursor=625; Assert(b.Decide(o,now.AddSeconds(2))==null,"reset cursor still requires a whole new discovery window");
        o.Gameplay.Candidates=new[]{new CandidateView{ObjectId=777,Kind="Monster",X=18,Y=8}};
        Assert(b.Decide(o,now.AddSeconds(3))?.Action=="Attack","fresh local combat preempts empty-area recovery");
        b=new BotService.GameplayBrain(g){State="Hunt"}; o.Gameplay.Candidates=new CandidateView[0]; o.Gameplay.CandidateCursor=100; b.Decide(o,now);
        o.Gameplay.CandidateCursor=725; o.Gameplay.Candidates=new[]{new CandidateView{ObjectId=777,Kind="Monster",X=18,Y=8}};
        Assert(b.Decide(o,now.AddSeconds(1),new HashSet<uint>{777})==null,"reserved candidates do not count as an empty discovery window");
        o.Gameplay.Candidates=new CandidateView[0]; o.Gameplay.CandidateCursor=1350;
        Assert(b.Decide(o,now.AddSeconds(2))==null,"visible reserved candidate resets previous empty-area progress");
    }
    static void BrainPolicy()
    {
        var p=new GameplayPlan{TownMapId=1,TownX=4,TownY=4,HuntMapId=1,HuntX=12,HuntY=12,
            Sales=new[]{new SaleRule{ItemId=77,Destination="Market",Price=20}}};
        var at=new DateTime(2026,11,17,12,0,0,DateTimeKind.Utc);
        var reference=new ItemRef{InstanceId="stock",Container="Auction",Slot=17,ExpectedAvailableQuantity=3,OperationQuantity=1,AttributeRevision="revision"};
        var observation=new Observation{MapId=1,X=4,Y=4,HP=100,Gameplay=new GameplaySnapshot{MaxHP=100,SafeZone=true,FreeSlots=40,
            Listings=new[]{new ListingView{Id=17,ItemId=77,Quantity=3,Price=15,Ref=reference}}}};
        var brain=new BotService.GameplayBrain(p); var command=brain.Decide(observation,at);
        Assert(command?.Action=="CancelConsign" && Protocol.Json().Deserialize<GameplayIntent>(command.Payload).ListingId==17 && command.Item.OperationQuantity==3 && reference.OperationQuantity==1,"old-price listing is canceled by immutable full-quantity reference before repricing");
        brain.Pending=command; Assert(brain.Decide(observation,at)==null,"reprice cancellation remains the only unresolved intent");
        brain.Complete(new CommandResult{State="Rejected",Code=Codes.ItemChanged},at); Assert(brain.Decide(observation,at.AddSeconds(1))==null && brain.WaitReason=="Rejected:"+Codes.ItemChanged,"concurrent sale of repriced listing backs off and preserves rejection reason");
        observation.Gameplay.Listings[0].Price=20; brain=new BotService.GameplayBrain(p);
        Assert(brain.Decide(observation,at)?.Action=="MoveTo" && brain.State=="Outbound","matching persisted listings are preserved across controller restart");
        observation.Gameplay.Listings[0].Price=15; observation.Gameplay.SafeZone=false; brain=new BotService.GameplayBrain(p);
        Assert(brain.Decide(observation,at)==null && brain.HaltReason!=null,"automatic repricing requires ordinary safe town context");
        observation.Gameplay.Listings=new ListingView[0]; observation.Gameplay.SafeZone=true; observation.X=12; observation.Y=12; brain=new BotService.GameplayBrain(p); brain.State="Hunt";
        Assert(brain.Decide(observation,at)==null && brain.WaitReason=="NoCandidatesInSnapshot","empty bounded candidate view reports an ordinary wait");
        observation.Gameplay.CandidatesTruncated=true;
        observation.Gameplay.Candidates=new[]{new CandidateView{ObjectId=123,Kind="Monster",X=18,Y=18}};
        brain=new BotService.GameplayBrain(p){State="Hunt"}; command=brain.Decide(observation,at); brain.Pending=command;
        Assert(command?.Action=="MoveTo","target chase begins outside melee range");
        brain.Complete(new CommandResult{State="Succeeded",Code=Codes.Ok},at.AddSeconds(6));
        observation.X=17; observation.Y=17; observation.Gameplay.Candidates=new CandidateView[0];
        Assert(brain.Decide(observation,at.AddSeconds(7))==null && brain.WaitReason=="NoCandidatesInSnapshot","arrival drops an unobserved stale melee target instead of attacking from memory");
        observation.Gameplay.Candidates=new[]{new CandidateView{ObjectId=124,Kind="Monster",X=18,Y=17}};
        Assert(Protocol.Json().Deserialize<GameplayIntent>(brain.Decide(observation,at.AddSeconds(8)).Payload).TargetId==124,"arrival selects a fresh melee target after the old target disappears");
        observation.Gameplay.Candidates=new CandidateView[0];
        Assert(brain.Decide(observation,at.AddSeconds(12))==null && brain.ClaimedTarget(at.AddSeconds(12))==0,"unrefreshed arrival focus still expires within a bounded window");
        observation.X=12; observation.Y=12; observation.Gameplay.Candidates=new[]{new CandidateView{ObjectId=125,Kind="Monster",X=18,Y=18}};
        brain=new BotService.GameplayBrain(p){State="Hunt"}; brain.Pending=brain.Decide(observation,at);
        brain.Complete(new CommandResult{State="Succeeded",Code=Codes.Ok},at.AddSeconds(6));
        observation.X=15; observation.Y=15; observation.Gameplay.Candidates=new CandidateView[0];
        Assert(Protocol.Json().Deserialize<GameplayIntent>(brain.Decide(observation,at.AddSeconds(7)).Payload).TargetId==125,"partial distant absence retains bounded pursuit after long movement");
        observation.Gameplay.Candidates=new[]{new CandidateView{ObjectId=126,Kind="Monster",X=15,Y=16}};
        Assert(Protocol.Json().Deserialize<GameplayIntent>(brain.Decide(observation,at.AddSeconds(8)).Payload).TargetId==126,"fresh melee candidate preempts distant pursuit");
        observation.Gameplay.Candidates=new[]{new CandidateView{ObjectId=127,Kind="Monster",X=15,Y=16},new CandidateView{ObjectId=128,Kind="Monster",X=16,Y=15}};
        brain=new BotService.GameplayBrain(p){State="Hunt"};
        command=brain.Decide(observation,at,new HashSet<uint>{127});
        Assert(Protocol.Json().Deserialize<GameplayIntent>(command.Payload).TargetId==128,"service-local claim skips another brain's nearby target");
        Assert(brain.ClaimedTarget(at.AddSeconds(1))==128 && brain.ClaimedTarget(at.AddSeconds(4))==0,"idle advisory claim expires with bounded focus");
        brain.Pending=command;
        Assert(brain.ClaimedTarget(at.AddSeconds(6))==128,"unresolved command retains advisory claim beyond focus TTL");
        brain.Complete(new CommandResult{State="Succeeded",Code=Codes.Ok},at.AddSeconds(6));
        Assert(brain.ClaimedTarget(at.AddSeconds(6))==0,"successful attack releases advisory claim");
        brain.Decide(observation,at,new HashSet<uint>{127});
        command=brain.Decide(observation,at.AddSeconds(1),new HashSet<uint>{128});
        Assert(Protocol.Json().Deserialize<GameplayIntent>(command.Payload).TargetId==127,"a newly claimed focus is relinquished for an available target");
        brain.HaltReason="Operator stopped.";
        Assert(brain.ClaimedTarget(at.AddSeconds(1))==0,"halted brain cannot reserve a target");
        brain.HaltReason=null; brain.State="Return";
        Assert(brain.ClaimedTarget(at.AddSeconds(1))==0,"returning brain cannot reserve a hunt target");
        observation.X=12; observation.Y=12;
        observation.Gameplay.Candidates=new[]{new CandidateView{ObjectId=129,Kind="Monster",X=18,Y=18}};
        brain=new BotService.GameplayBrain(p){State="Hunt"}; command=brain.Decide(observation,at); brain.Pending=command;
        Assert(command.Action=="MoveTo" && brain.ClaimedTarget(at.AddMilliseconds(2999))==129 && brain.ClaimedTarget(at.AddSeconds(3))==0,"pending movement claim expires at the focus deadline");
        Assert(ReferenceEquals(brain.Pending,command) && brain.Decide(observation,at.AddSeconds(6))==null,"movement claim expiry preserves the sole unresolved command");
        brain.Complete(new CommandResult{State="Running",Code=Codes.Ok},at.AddSeconds(6));
        Assert(brain.ClaimedTarget(at.AddSeconds(6))==0 && ReferenceEquals(brain.Pending,command),"Running movement receipt does not renew expired advisory ownership");
        brain.Complete(new CommandResult{State="Succeeded",Code=Codes.Ok},at.AddSeconds(7));
        Assert(brain.ClaimedTarget(at.AddSeconds(7))==129 && brain.ClaimedTarget(at.AddSeconds(10))==0,"successful long movement opens only the existing bounded arrival window");
        var areaPlan=new GameplayPlan{TownMapId=1,TownX=4,TownY=4,HuntMapId=1,HuntX=12,HuntY=12};
        Assert(Protocol.Json().Deserialize<GameplayPlan>("{}").HuntRadius==6,"omitted activity radius uses documented default six");
        foreach(int invalidRadius in new[]{0,13}) { areaPlan.HuntRadius=invalidRadius; bool invalid=false; try { areaPlan.Validate(); } catch(ArgumentException) { invalid=true; } Assert(invalid,"activity radius outside one through twelve is rejected"); }
        areaPlan.HuntRadius=6; areaPlan.Validate();
        observation.X=6; observation.Y=6; observation.Gameplay.Candidates=new CandidateView[0];
        brain=new BotService.GameplayBrain(areaPlan){State="Outbound"};
        Assert(brain.Decide(observation,at)==null && brain.State=="Hunt" && brain.Cycles==1,"arrival at area boundary enters hunt without requiring the occupied center");
        Assert(brain.Decide(observation,at)==null && brain.WaitReason=="NoCandidatesInSnapshot","empty snapshot inside activity area waits without center convergence");
        observation.X=5;
        var areaIntent=Protocol.Json().Deserialize<GameplayIntent>(brain.Decide(observation,at).Payload);
        Assert(areaIntent.X==12 && areaIntent.Y==12 && areaIntent.Range==6 && areaIntent.TargetId==0,"idle return outside area uses only the configured bounded destination");
        areaPlan.Outbound=new[]{new RoutePoint{MapId=1,X=11,Y=11,NpcRouteKey="gate"}};
        observation.X=6; brain=new BotService.GameplayBrain(areaPlan){State="Outbound"};
        var routeIntent=Protocol.Json().Deserialize<GameplayIntent>(brain.Decide(observation,at).Payload);
        Assert(brain.State=="Outbound" && routeIntent.X==11 && routeIntent.Y==11 && routeIntent.Range==0,"being inside area cannot skip an exact explicit waypoint");
        observation.X=11; observation.Y=11; command=brain.Decide(observation,at); brain.Pending=command;
        Assert(command.Action=="NpcOpen" && brain.State=="Outbound" && brain.Decide(observation,at)==null,"waypoint NPC must finish before activity arrival");
        brain.Complete(new CommandResult{State="Succeeded",Code=Codes.Ok},at);
        Assert(brain.Decide(observation,at)==null && brain.State=="Hunt","successful route NPC permits subsequent activity arrival");
        areaPlan.HuntRadius=1; areaPlan.Outbound=new RoutePoint[0]; observation.X=6; observation.Y=6;
        brain=new BotService.GameplayBrain(areaPlan){State="Outbound"};
        Assert(Protocol.Json().Deserialize<GameplayIntent>(brain.Decide(observation,at).Payload).Range==1 && brain.State=="Outbound","explicit radius one preserves legacy arrival distance");
        observation.MapId=2; brain=new BotService.GameplayBrain(areaPlan){State="Hunt"};
        Assert(brain.Decide(observation,at)==null && brain.HaltReason!=null,"coordinate proximity on another map never grants activity arrival"); observation.MapId=1;
        observation.X=4; observation.Y=4; p.EndHourUtc=12; brain=new BotService.GameplayBrain(p);
        Assert(brain.Decide(observation,at)==null && brain.WaitReason=="OutsideActivityHours","activity window wait has an explicit operator reason");
    }
    static void BatchPolicy()
    {
        var p=new GameplayPlan{StartHourUtc=8,EndHourUtc=18};
        var batch=new BotService.PlanBatch("farm",p,new long[]{1,2,3},2);
        var brains=new Dictionary<long,BotService.GameplayBrain>(); var leases=new Dictionary<long,LeaseView>();
        var at=new DateTime(2026,11,17,12,0,0,DateTimeKind.Utc);
        Assert(batch.Next(at,brains,leases)?.CharacterId==1 && batch.Next(at,brains,leases).Start,"batch enrolls the first existing role without provisioning");
        brains[1]=new BotService.GameplayBrain(p); leases[1]=new LeaseView();
        Assert(batch.Next(at,brains,leases)?.CharacterId==2,"batch advances a single next role per step");
        brains[2]=new BotService.GameplayBrain(p); leases[2]=new LeaseView();
        Assert(batch.Next(at,brains,leases)==null,"batch target does not fill additional configured instances");
        batch.Count=1; var step=batch.Next(at,brains,leases);
        Assert(step?.CharacterId==2 && !step.Start,"lowering target stops excess roles before replacing anyone");
        batch.Stopping.Add(2); Assert(batch.Next(at,brains,leases)==null,"unacknowledged release cannot cause target reduction to stop remaining roles");
        brains.Remove(2); Assert(batch.Next(at,brains,leases)?.CharacterId==2 && !batch.Next(at,brains,leases).Start,"release without a brain is retried while lease remains");
        leases.Remove(2); Assert(batch.Next(at,brains,leases)==null && !batch.Stopping.Contains(2),"confirmed release settles batch membership");
        var end=at.AddHours(6); Assert(batch.Next(end,brains,leases)?.CharacterId==1 && !batch.Next(end,brains,leases).Start,"activity end is exclusive and schedules ordinary offline cleanup");
        brains.Clear(); leases.Clear(); Assert(batch.Next(end,brains,leases)==null,"outside activity hours does not start a role");
        batch.Suppressed.Add(1); Assert(batch.Next(at,brains,leases)==null,"failed or manually stopped role is not automatically restarted or replaced");
        batch.Suppressed.UnionWith(new long[]{2,3}); Assert(batch.Next(at,brains,leases)==null,"all halted roles remain blocked until explicit operator reenable");
        batch.Suppressed.Clear(); Assert(batch.Next(at,brains,leases)?.CharacterId==1,"explicit reenable makes a reviewed role eligible again");
        var faulted=new BotService.GameplayBrain(p){HaltReason="Unresolved command"}; batch.Stop(1,faulted);
        Assert(batch.Suppressed.Contains(1) && faulted.HaltReason=="Unresolved command","scheduled offline cleanup preserves existing fault and manual-review requirement");
        batch.Suppressed.Clear(); var uncertain=new BotService.GameplayBrain(p){Pending=new Request{Action="Sell"}}; batch.Stop(1,uncertain);
        Assert(batch.Suppressed.Contains(1),"timed shutdown with unresolved asset command cannot silently resume next window");
        batch.Suppressed.Clear(); batch.Stop(1,new BotService.GameplayBrain(p){Pending=new Request{Action="MoveTo"}});
        Assert(!batch.Suppressed.Contains(1),"ordinary timed movement cancellation remains eligible next activity window");
    }
    static void DispatchPolicy()
    {
        Assert(CombatFailureSummary(null)==null,"successful combat report has no failure summary");
        Assert(Protocol.Json().Serialize(new {failure=CombatFailureSummary(new string('x',70000))}).Length<65536 && CombatFailureSummary(new string('x',70000)).Length==4096,"oversized combat failure remains serializable without changing the wire JSON limit");
        Assert(BotService.GameplayCadence.Delay(true,0,0)==50,"fast active loop retains bounded idle pacing");
        Assert(BotService.GameplayCadence.Delay(true,0,17)==33,"active loop subtracts actual work from its interval");
        Assert(BotService.GameplayCadence.Delay(true,0,50)==0,"interval boundary returns directly to maintenance");
        Assert(BotService.GameplayCadence.Delay(true,0,200)==0 && BotService.GameplayCadence.Delay(true,0,4000)==0,"slow gameplay and transport work add no fixed sleep");
        Assert(BotService.GameplayCadence.Delay(false,0,200)==2000,"lease-free service keeps the idle reconnect interval");
        Assert(BotService.GameplayCadence.Delay(true,1,4000,true)==250 && BotService.GameplayCadence.Delay(false,4,4000,true)==250,"live session transport reconciliation retries before the next maintenance deadline");
        Assert(BotService.GameplayCadence.Delay(true,1,4000)==2000 && BotService.GameplayCadence.Delay(true,4,0)==8000,"transport failures retain retry backoff even with leases");
        long clock=0; bool maintenance=false;
        var budget=new BotService.GameplayBudget(()=>clock,()=>maintenance);
        int requests=0; while(budget.Take()) requests++;
        Assert(requests==32 && !budget.Take(),"dispatch request ceiling stops new HTTP work");
        budget=new BotService.GameplayBudget(()=>clock,()=>maintenance); clock=200;
        Assert(!budget.Take(),"dispatch yields at the slice time boundary");
        clock=0; budget=new BotService.GameplayBudget(()=>clock,()=>maintenance); maintenance=true;
        Assert(!budget.Take(),"due heartbeat or lease renewal preempts gameplay HTTP"); maintenance=false;
        var at=new DateTime(2026,11,17,12,0,0,DateTimeKind.Utc);
        var p=new GameplayPlan{TownMapId=1,TownX=4,TownY=4,HuntMapId=1,HuntX=12,HuntY=12};
        var o=new Observation{MapId=1,X=12,Y=12,HP=100,Gameplay=new GameplaySnapshot{MaxHP=100,FreeSlots=40,
            Candidates=new[]{new CandidateView{Kind="Monster",ObjectId=9,X=12,Y=13}}}};
        var observe=new Request{Operation="Observe",CharacterIds=new long[]{1}};
        var sent=new List<Request>(); long seq=0; string state="Succeeded",code=Codes.Ok; bool lose=false,yield=false;
        Func<Request,Request> envelope=r=>{r.Operation="Command";r.CommandSeq=++seq;r.CommandId="dispatch-"+seq;return r;};
        Func<Request,Response> send=r=>{
            if(yield && r.Operation=="Command") return null;
            sent.Add(r); if(lose && r.Operation=="Command") throw new System.Net.WebException("lost response");
            return r.Operation=="Observe"?new Response{Code=Codes.Ok,Observations=new[]{o}}:
                new Response{Code=code,Results=new[]{new CommandResult{CommandId=r.CommandId,State=state,Code=Codes.Ok}}};
        };
        Func<ISet<uint>> claims=()=>new HashSet<uint>();
        var brain=new BotService.GameplayBrain(p){State="Outbound"};
        BotService.GameplayDispatch.Visit(brain,observe,send,envelope,claims,()=>at);
        Assert(sent.Count==2 && sent[0]==observe && sent[1].Action=="Attack" && brain.Cycles==1,"area arrival and first attack dispatch in the same bounded visit");
        Assert(brain.Pending==null,"immediate terminal receipt resolves without waiting another role round");
        sent.Clear(); brain=new BotService.GameplayBrain(p){State="Hunt"}; state="Running";
        BotService.GameplayDispatch.Visit(brain,observe,send,envelope,claims,()=>at); var pending=brain.Pending;
        Assert(pending!=null && sent.Count==2,"new running command remains the sole pending envelope");
        string payload=Protocol.Json().Serialize(pending); sent.Clear();
        BotService.GameplayDispatch.Visit(brain,observe,send,envelope,claims,()=>at);
        Assert(sent.Count==1 && sent[0]==pending && Protocol.Json().Serialize(brain.Pending)==payload,"running replay keeps identity sequence and payload without observing or issuing another command");
        lose=true; bool lost=false; try { BotService.GameplayDispatch.Visit(brain,observe,send,envelope,claims,()=>at); } catch(System.Net.WebException) {lost=true;}
        Assert(lost && brain.Pending==pending && Protocol.Json().Serialize(pending)==payload,"lost response preserves the exact unresolved envelope"); lose=false;
        state="Succeeded";sent.Clear();
        BotService.GameplayDispatch.Visit(brain,observe,send,envelope,claims,()=>at);
        Assert(sent.Count==3 && sent[0]==pending && sent[1]==observe && sent[2].CommandSeq==pending.CommandSeq+1,"old terminal receipt permits one fresh observation and at most one new command");
        brain=new BotService.GameplayBrain(p){State="Hunt"}; yield=true;sent.Clear();
        BotService.GameplayDispatch.Visit(brain,observe,send,envelope,claims,()=>at); pending=brain.Pending;
        Assert(sent.Count==1 && pending!=null,"yield between decision and dispatch retains the prepared envelope");
        yield=false;state="Running";sent.Clear();
        BotService.GameplayDispatch.Visit(brain,observe,send,envelope,claims,()=>at);
        Assert(sent.Count==1 && sent[0]==pending,"prepared command resumes through the exact same envelope");
        foreach(string unresolved in new[]{Codes.Unknown,Codes.Conflict,Codes.Forbidden,Codes.Invalid})
        {
            brain=new BotService.GameplayBrain(p){State="Hunt",Pending=envelope(new Request{Action="Attack"})};code=unresolved;sent.Clear();
            BotService.GameplayDispatch.Visit(brain,observe,send,envelope,claims,()=>at);
            Assert(brain.HaltReason!=null && sent.Count==1,"unresolved "+unresolved+" stops before observation or another command");
        }
        code=Codes.Ok;state="Unknown";brain=new BotService.GameplayBrain(p){State="Hunt",Pending=envelope(new Request{Action="Attack"})};sent.Clear();
        BotService.GameplayDispatch.Visit(brain,observe,send,envelope,claims,()=>at);
        Assert(brain.HaltReason!=null && brain.Pending==null && sent.Count==1,"unknown terminal history halts immediately without reading or deciding again");
        code=Codes.LeaseExpired;brain=new BotService.GameplayBrain(p){State="Hunt",Pending=envelope(new Request{Action="Attack"})};sent.Clear();
        Assert(BotService.GameplayDispatch.Visit(brain,observe,send,envelope,claims,()=>at) && sent.Count==1,"expired command lease reports lost control without further work");
        code=Codes.Ok;state="Rejected";brain=new BotService.GameplayBrain(p){State="Hunt"};sent.Clear();
        for(int n=0;n<3;n++) BotService.GameplayDispatch.Visit(brain,observe,send,envelope,claims,()=>at.AddSeconds(12*n));
        Assert(brain.HaltReason!=null && sent.Count(r=>r.Operation=="Command")==3,"same-visit dispatch preserves the three ordinary rejection halt threshold");
        brain=new BotService.GameplayBrain(p){State="Hunt"};sent.Clear();state="Succeeded";
        BotService.GameplayDispatch.Visit(brain,observe,send,envelope,()=>new HashSet<uint>{9},()=>at);
        Assert(sent.Count==1 && brain.WaitReason=="NoCandidatesInSnapshot","advisory claims still exclude another active brain target");
        p.Outbound=Enumerable.Range(0,8).Select(n=>new RoutePoint{MapId=1,X=12,Y=12}).ToArray();
        brain=new BotService.GameplayBrain(p){State="Outbound"};sent.Clear();
        BotService.GameplayDispatch.Visit(brain,observe,send,envelope,claims,()=>at);
        Assert(brain.State=="Outbound" && sent.Count==1,"pure waypoint progress is limited to four steps per observation");
    }
    internal static void EquipReceiptPolicy()
    {
        var original=new Request{Version=Protocol.Version,Operation="Command",Action="Equip",CommandId="fence:2",CommandSeq=2,
            ServiceId="fixture",ProcessInstanceId="process",ServerRunId="run",ServiceSessionId="session",CharacterId=42,
            Generation=3,FencingToken="fence",Item=new ItemRef{InstanceId="weapon"},Payload="{}"};
        var brain=new BotService.GameplayBrain(null){Pending=original};
        var observe=new Request{Operation="Observe"};
        var sent=new List<Request>();
        bool Visit(Func<Request,Response> reply) => BotService.GameplayDispatch.Visit(brain,observe,
            r=>{sent.Add(r);return reply(r);},r=>throw new Exception("Unexpected new command"),()=>new HashSet<uint>(),()=>DateTime.UtcNow);
        Response Receipt(string state) => new Response{Code=Codes.Ok,Results=new[]{new CommandResult{CommandId=original.CommandId,State=state}}};
        bool ExactQuery(Request q) => q.Operation=="Results" && q.CommandIds?.Length==1 && q.CommandIds[0]==original.CommandId &&
            q.Version==original.Version && q.ServiceId==original.ServiceId && q.ProcessInstanceId==original.ProcessInstanceId &&
            q.ServerRunId==original.ServerRunId && q.ServiceSessionId==original.ServiceSessionId && q.CharacterId==original.CharacterId &&
            q.Generation==original.Generation && q.FencingToken==original.FencingToken && q.Action==null && q.Item==null &&
            q.Payload==null && q.CommandId==null && q.CommandSeq==0;

        Visit(_=>null);
        Visit(_=>new Response{Code=Codes.Busy});
        bool timeout=false;
        try { Visit(_=>throw new WebException("lost Equip receipt",WebExceptionStatus.Timeout)); }
        catch(WebException ex) when(ex.Status==WebExceptionStatus.Timeout) { timeout=true; }
        Assert(timeout && brain.Pending==original && sent.Count==3 && sent.All(r=>r==original),"unsent or rejected Equip admission can still send the exact original envelope");
        sent.Clear();
        Visit(_=>null);
        Visit(_=>new Response{Code=Codes.Busy});
        Visit(_=>Receipt("Running"));
        Assert(brain.Pending==original && brain.HaltReason==null && sent.Count==3 && sent.All(ExactQuery),"uncertain Equip uses only the original scope and exact ID through yielded, Busy and Running queries");
        sent.Clear();
        Visit(r=>r.Operation=="Results"?Receipt("Succeeded"):null);
        Assert(brain.Pending==null && brain.HaltReason==null && sent.Count==2 && ExactQuery(sent[0]) && sent[1]==observe,"confirmed Equip clears pending and permits a fresh observation");

        foreach(var unknown in new[]{new Response{Code=Codes.Unknown},Receipt("Unknown"),new Response{Code=Codes.Ok}})
        {
            brain=new BotService.GameplayBrain(null){Pending=original};sent.Clear();
            Visit(_=>unknown);
            Assert(brain.Pending==original && brain.HaltReason==null && sent.SequenceEqual(new[]{original}),"explicit Unknown or missing Equip receipt defers to one read-only reconciliation");
            Visit(_=>Receipt("Unknown"));
            Visit(_=>throw new Exception("Unknown result must stop dispatch"));
            Assert(brain.HaltReason!=null && sent.Count==2 && ExactQuery(sent[1]),"unknown Equip history halts without replay or new decisions");
        }
        foreach(var expired in new[]{Codes.SessionExpired,Codes.LeaseExpired})
        {
            brain=new BotService.GameplayBrain(null){Pending=original};sent.Clear();
            Visit(_=>new Response{Code=Codes.Unknown});
            Assert(Visit(_=>new Response{Code=expired}) && brain.Pending==original && sent.Count==2 && ExactQuery(sent[1]),"Equip query reports "+expired+" without executing or confirming the command");
        }
    }
    static void BrainLoop()
    {
        var brain=new BotService.GameplayBrain(plan); int cycles=0;
        // Drive the exact standalone service decision class against real world snapshots and executor.
        for(int n=0;n<160 && cycles<2;n++)
        {
            var next=brain.Decide(world.Observe(character.Index),DateTime.UtcNow);
            if(next!=null)
            {
                brain.Pending=next;
                var result=Command(next.Action,Protocol.Json().Deserialize<GameplayIntent>(next.Payload),next.Item,next.QuoteDigest);
                brain.Complete(result,DateTime.UtcNow.AddSeconds(3));
            }
            if(brain.State=="Hunt")
            {
                cycles++; if(cycles<2) { P.CurrentHP=1; var nextReturn=brain.Decide(world.Observe(character.Index),DateTime.UtcNow.AddSeconds(3));
                    if(nextReturn!=null) { brain.Pending=nextReturn; brain.Complete(Command(nextReturn.Action,Protocol.Json().Deserialize<GameplayIntent>(nextReturn.Payload),nextReturn.Item,nextReturn.QuoteDigest),DateTime.UtcNow.AddSeconds(3)); }
                    P.CurrentHP=P.Stats[Stat.Health]; }
            }
            Tick();
        }
        Assert(cycles>=2 && brain.HaltReason==null,"service brain completes town supply/equip/sell then hunt/return/hunt cycle: "+brain.HaltReason);
        coordinator.Execute(Owned("Release")); Tick(11000); lease=null;
    }
    sealed class Service : IDisposable
    {
        internal readonly Process Process; readonly ConcurrentQueue<string> output = new ConcurrentQueue<string>();
        internal Service(string arguments = "", bool fixture = false)
        {
            Process = new Process { StartInfo = new ProcessStartInfo(executable, arguments) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true } };
            Process.OutputDataReceived += (s, e) => { if (e.Data != null) output.Enqueue(e.Data); }; Process.ErrorDataReceived += (s, e) => { if (e.Data != null) output.Enqueue(e.Data); };
            Process.Start(); Process.BeginOutputReadLine(); Process.BeginErrorReadLine();
        }
        internal bool Has(string text) { return output.Any(s => s.Contains(text)); }
        internal int Count(string text) { return output.Count(s => s.Contains(text)); }
        internal void Send(string text) { BotRuntimeTrace.Event("fixture-input", role: Process.Id, detail: text.Split(' ')[0]); Process.StandardInput.WriteLine(text); Process.StandardInput.Flush(); }
        public void Dispose() { if (!Process.HasExited) { Process.Kill(); Process.WaitForExit(3000); } File.WriteAllText(Path.Combine(root,"service-"+Process.Id+".log"),ToString()); Process.Dispose(); }
        public override string ToString() { return string.Join(Environment.NewLine, output); }
    }
    static void Until(Action pump, Func<bool> done, string description, Service service = null)
    {
        BotRuntimeTrace.Event("fixture-until-begin", detail: description);
        var clock = Stopwatch.StartNew(); while (!done() && clock.ElapsedMilliseconds < 20000) { pump(); Thread.Sleep(10); }
        BotRuntimeTrace.Event("fixture-until-end", detail: description);
        if (!done()) throw new Exception("Timeout: " + description + Environment.NewLine + service); Assert(true, description);
    }
    sealed class FaultProxy : IDisposable
    {
        readonly HttpListener listener=new HttpListener(); readonly string target; readonly bool injectFaults;
        internal Action<Request,Response> Trace;
        internal volatile bool HoldStartList;
        internal volatile int StartListBusyRemaining, StartAcquireBusyRemaining, StartListBusyInjected, StartAcquireBusyInjected;
        internal volatile bool DropActivationReply, DropCompletedRelease, HeartbeatUnknown, StartAcquireUnknown;
        internal volatile bool DropActivationBeforeForward;
        internal volatile int ActivationsDroppedBeforeForward, ActivationRecoveryQueries;
        internal volatile int ActivationRequests, ActivationRepliesDropped, CompletedReleasesDropped, HeartbeatUnknownInjected, ActivationUnknownReplies;
        readonly Stopwatch timelineClock=Stopwatch.StartNew(); readonly ConcurrentQueue<string> timeline=new ConcurrentQueue<string>();
        void Record(string text) { timeline.Enqueue(timelineClock.ElapsedMilliseconds+" utc="+DateTime.UtcNow.ToString("O")+" qpc="+Stopwatch.GetTimestamp()+" "+text); while(timeline.Count>256) { string ignored; timeline.TryDequeue(out ignored); } }
        internal string DroppedId; internal bool ReleaseDropped, ReleaseBusy; internal int Replays, Requests; internal long Bytes,MaxBytes; internal readonly ConcurrentQueue<double> Latencies=new ConcurrentQueue<double>();
        internal FaultProxy(string prefix,string destination,bool injectFaults=true) { this.injectFaults=injectFaults; target=destination; listener.Prefixes.Add(prefix); listener.Start(); System.Threading.Tasks.Task.Run((Action)Loop); }
        void Loop()
        {
            while(listener.IsListening)
            {
                HttpListenerContext context; try { context=listener.GetContext(); } catch { return; }
                string traceId=BotRuntimeTrace.Correlation(context.Request.Headers[BotRuntimeTrace.Header]);
                BotRuntimeTrace.Event("proxy-received",traceId);
                try
                {
                    string body=null; if(context.Request.HttpMethod=="POST") using(var reader=new StreamReader(context.Request.InputStream)) body=reader.ReadToEnd();
                    var request=body==null?null:Protocol.Json().Deserialize<Request>(body); var watch=Stopwatch.StartNew();
                    Record("begin id="+traceId+" "+request?.Operation+" role="+request?.CharacterId+" action="+request?.Action);
                    if(request?.Operation=="ActivateConfiguration") ActivationRequests++;
                    if(request?.Operation=="List" && ActivationsDroppedBeforeForward>0) ActivationRecoveryQueries++;
                    if(request?.Operation=="ActivateConfiguration" && DropActivationBeforeForward)
                    { DropActivationBeforeForward=false; ActivationsDroppedBeforeForward++; context.Response.ContentLength64=0; context.Response.Close(); continue; }
                    if(request?.Operation=="Heartbeat" && HeartbeatUnknown)
                    {
                        HeartbeatUnknown=false; HeartbeatUnknownInjected++;
                        var unknown=System.Text.Encoding.UTF8.GetBytes(Protocol.Json().Serialize(new Response {Code=Codes.Unknown}));
                        context.Response.StatusCode=503; context.Response.ContentType="application/json"; context.Response.ContentLength64=unknown.Length;
                        context.Response.OutputStream.Write(unknown,0,unknown.Length); context.Response.Close(); continue;
                    }
                    if(request?.Operation=="List" && (HoldStartList || StartListBusyRemaining>0) || request?.Operation=="Acquire" && StartAcquireBusyRemaining>0)
                    {
                        if(request.Operation=="List") { if(StartListBusyRemaining>0) StartListBusyRemaining--; StartListBusyInjected++; }
                        else { StartAcquireBusyRemaining--; StartAcquireBusyInjected++; }
                        Record("injected Busy "+request.Operation);
                        var busy=System.Text.Encoding.UTF8.GetBytes(Protocol.Json().Serialize(new Response {Code=Codes.Busy}));
                        context.Response.ContentType="application/json"; context.Response.ContentLength64=busy.Length; context.Response.OutputStream.Write(busy,0,busy.Length); context.Response.Close(); continue;
                    }
                    if(injectFaults && request?.Operation=="Release" && !ReleaseDropped) { ReleaseDropped=true; context.Response.ContentLength64=0; context.Response.Close(); continue; }
                    if(injectFaults && request?.Operation=="Release" && !ReleaseBusy) { ReleaseBusy=true; var busy=System.Text.Encoding.UTF8.GetBytes(Protocol.Json().Serialize(new Response {Code=Codes.Busy})); context.Response.ContentType="application/json"; context.Response.ContentLength64=busy.Length; context.Response.OutputStream.Write(busy,0,busy.Length); context.Response.Close(); continue; }
                    var http=(HttpWebRequest)WebRequest.Create(target); http.Method=context.Request.HttpMethod; http.Headers["Authorization"]=context.Request.Headers["Authorization"]; http.Timeout=4000; http.ReadWriteTimeout=4000; http.Proxy=null;
                    if(traceId!=null) http.Headers[BotRuntimeTrace.Header]=traceId;
                    BotRuntimeTrace.Event("proxy-forward-begin",traceId,request?.Operation,request?.CharacterId??0);
                    if(body!=null) { var bytes=System.Text.Encoding.UTF8.GetBytes(body); http.ContentType="application/json"; http.ContentLength=bytes.Length; using(var stream=http.GetRequestStream()) stream.Write(bytes,0,bytes.Length); }
                    HttpWebResponse response; try { response=(HttpWebResponse)http.GetResponse(); } catch(WebException ex) { if(ex.Response==null) throw; response=(HttpWebResponse)ex.Response; }
                    byte[] data; using(response) using(var output=new MemoryStream()) { response.GetResponseStream().CopyTo(output); data=output.ToArray(); context.Response.StatusCode=(int)response.StatusCode; }
                    BotRuntimeTrace.Event("proxy-forward-end",traceId,request?.Operation,request?.CharacterId??0);
                    Requests++; Bytes+=data.Length; MaxBytes=Math.Max(MaxBytes,data.Length); Latencies.Enqueue(watch.Elapsed.TotalMilliseconds);
                    Record("end id="+traceId+" "+request?.Operation+" "+Protocol.Json().Deserialize<Response>(System.Text.Encoding.UTF8.GetString(data)).Code+" duration="+watch.ElapsedMilliseconds);
                    var reply=Protocol.Json().Deserialize<Response>(System.Text.Encoding.UTF8.GetString(data));
                    Trace?.Invoke(request,reply);
                    if(request?.Operation=="ActivateConfiguration" && reply.Code==Codes.Unknown) ActivationUnknownReplies++;
                    if(request?.Operation=="ActivateConfiguration" && reply.Code==Codes.Ok && DropActivationReply)
                    { DropActivationReply=false; ActivationRepliesDropped++; context.Response.ContentLength64=0; context.Response.Close(); continue; }
                    if(request?.Operation=="Release" && reply.Code==Codes.Ok && DropCompletedRelease)
                    { DropCompletedRelease=false; CompletedReleasesDropped++; context.Response.ContentLength64=0; context.Response.Close(); continue; }
                    if(request?.Operation=="Acquire" && reply.Code==Codes.Ok && StartAcquireUnknown)
                    {
                        StartAcquireUnknown=false;
                        data=System.Text.Encoding.UTF8.GetBytes(Protocol.Json().Serialize(new Response {Code=Codes.Unknown}));
                        context.Response.StatusCode=503;
                    }
                    if(request?.CommandId==DroppedId && DroppedId!=null) Replays++;
                    if(injectFaults && request?.Action=="Sell" && DroppedId==null && Protocol.Json().Deserialize<Response>(System.Text.Encoding.UTF8.GetString(data)).Results?.FirstOrDefault()?.State=="Succeeded")
                    { DroppedId=request.CommandId; context.Response.ContentLength64=0; context.Response.Close(); continue; }
                    context.Response.ContentType="application/json"; context.Response.ContentLength64=data.Length; context.Response.OutputStream.Write(data,0,data.Length); context.Response.Close();
                }
                catch(Exception ex) { BotRuntimeTrace.Event("proxy-error",traceId,detail:ex is WebException?((WebException)ex).Status.ToString():ex.GetType().Name); Record("error id="+traceId+" "+ex); Console.WriteLine("PROXY ERROR: "+ex); try { context.Response.Abort(); } catch { } }
            }
        }
        public void Dispose() { listener.Close(); File.WriteAllLines(Path.Combine(root,"proxy-timeline-"+Guid.NewGuid().ToString("N")+".log"),timeline); }
    }
    static string Endpoint()
    {
        var socket=new TcpListener(IPAddress.Loopback,0); socket.Start(); int port=((IPEndPoint)socket.LocalEndpoint).Port; socket.Stop();
        return "http://127.0.0.1:"+port+"/bot/v1/";
    }
    static void Processes()
    {
        string endpoint=Endpoint(), proxyEndpoint=Endpoint(), token=new string('q',40), configPath=Path.Combine(root,"b-bots.json");
        Environment.SetEnvironmentVariable("ZIRCON_B_FIXTURE_TOKEN",token);
        File.WriteAllText(executable+".config","<configuration><appSettings><add key=\"Endpoint\" value=\""+proxyEndpoint+"\"/><add key=\"ServiceId\" value=\"fixture\"/><add key=\"TokenEnvironment\" value=\"ZIRCON_B_FIXTURE_TOKEN\"/></appSettings></configuration>");
        File.WriteAllText(configPath,Protocol.Json().Serialize(configuration));
        var timer=Stopwatch.StartNew(); var origin=SEnvir.Now; session=null; lease=null;
        bool slowCheckpoint=false, rejectCheckpoint=false; int delayedCheckpoints=0; Service activationService=null;
        manager=new BotManagement(policy,()=>
        {
            if(rejectCheckpoint) return false;
            if(slowCheckpoint)
            {
                delayedCheckpoints++;
                Assert(activationService.Count("Configuration active:")==1,"new configuration is not active before the delayed checkpoint");
                Thread.Sleep(2400);
                Assert(activationService.Count("Configuration active:")==1,"gateway Unknown never activates a configuration before durable commit");
            }
            return SEnvir.BotCheckpoint();
        });
        world=new BotWorld(); coordinator=new BotCoordinator("fixture",()=>timer.ElapsedMilliseconds,world,new BotLimits(),manager); coordinator.Ready();
        using(var gateway=new BotGateway(endpoint,token,"fixture",coordinator,new BotLimits(),timer,message=>SEnvir.Log(message)))
        using(var proxy=new FaultProxy(proxyEndpoint,endpoint))
        {
            gateway.Start(); Action pump=()=> { SEnvir.Now=origin.AddMilliseconds(timer.ElapsedMilliseconds); foreach(var p in SEnvir.Players.ToArray()) for(int n=p.ActionList.Count-1;n>=0;n--) if(p.ActionList[n].Time<=SEnvir.Now) { var a=p.ActionList[n]; p.ActionList.RemoveAt(n); p.ProcessAction(a); } gateway.Pump(); };
            using(var service=new Service())
            {
                Until(pump,()=>service.Has("Registered:"),"independent gameplay process registers after server",service);
                proxy.DropActivationReply=true;
                service.Send("reload "+configPath); Until(pump,()=>service.Has("Configuration active:"),"independent process activates B configuration",service);
                Assert(proxy.ActivationRepliesDropped==1 && proxy.ActivationRequests==1,"lost activation reply reconciles committed digest without resubmitting activation");
                activationService=service;
                var changed=Protocol.Json().Deserialize<BotConfiguration>(Protocol.Json().Serialize(configuration)); changed.Version="b-t204-recovery";
                File.WriteAllText(configPath,Protocol.Json().Serialize(changed)); slowCheckpoint=true;
                service.Send("reload "+configPath);
                Until(pump,()=>service.Count("Configuration active:")==2,"slow durable activation reconciles the gateway Unknown receipt",service);
                slowCheckpoint=false;
                Assert(delayedCheckpoints==1 && proxy.ActivationUnknownReplies==1 && proxy.ActivationRequests==2,"slow checkpoint commits once and activates only after accepted digest is observed");
                var rejected=Protocol.Json().Deserialize<BotConfiguration>(Protocol.Json().Serialize(changed)); rejected.Version="b-t204-rejected";
                File.WriteAllText(configPath,Protocol.Json().Serialize(rejected)); rejectCheckpoint=true;
                service.Send("reload "+configPath);
                Until(pump,()=>service.Has("Persistence checkpoint busy."),"failed checkpoint rejects activation",service);
                rejectCheckpoint=false;
                var accepted=manager.Execute(new Request{Operation="List"},true);
                Assert(service.Count("Configuration active:")==2 && accepted.ConfigurationVersion==changed.Version && accepted.ConfigurationDigest==BotCoordinator.Digest(changed),"failed checkpoint preserves accepted version and digest without local activation");
                var retry=Protocol.Json().Deserialize<BotConfiguration>(Protocol.Json().Serialize(changed)); retry.Version="b-t204-explicit-retry";
                File.WriteAllText(configPath,Protocol.Json().Serialize(retry)); proxy.DropActivationBeforeForward=true;
                service.Send("reload "+configPath);
                Until(pump,()=>proxy.ActivationRecoveryQueries>=2,"lost unaccepted activation reconciles through read-only queries",service);
                Assert(proxy.ActivationsDroppedBeforeForward==1 && proxy.ActivationRequests==4 && service.Count("Configuration active:")==2,"uncertain activation is never resubmitted automatically");
                File.WriteAllText(configPath,Protocol.Json().Serialize(changed)); service.Send("reload "+configPath);
                Until(pump,()=>service.Has("Retry the same pending configuration"),"different digest cannot replace an unresolved activation",service);
                File.WriteAllText(configPath,Protocol.Json().Serialize(retry)); service.Send("reload "+configPath);
                Until(pump,()=>service.Count("Configuration active:")==3,"explicit same-digest reload recovers an activation lost before execution",service);
                Assert(proxy.ActivationRequests==5,"only the explicit same-digest retry resubmits activation");
                proxy.HeartbeatUnknown=true;
                Until(pump,()=>proxy.HeartbeatUnknownInjected==1,"heartbeat uncertainty injected before role startup",service);
                proxy.StartListBusyRemaining=1; proxy.StartAcquireBusyRemaining=1; proxy.StartAcquireUnknown=true;
                service.Send("run "+character.Index); Until(pump,()=>P!=null && service.Has("Gameplay started:"),"explicit run retains startup intent across List and Acquire Busy then spawns B role over HTTP",service);
                Assert(proxy.StartListBusyInjected==1 && proxy.StartAcquireBusyInjected==1 && !proxy.StartAcquireUnknown && service.Count("Gameplay started:")==1,"startup Busy and unknown Acquire retries produce exactly one gameplay brain");
                Assert(service.Count("Registered:")==1 && !service.Has("Session lost:"),"uncertain heartbeat keeps the original session and configuration");
                // Real monster and drop rules, controlled by the actual independent service executable.
                var mob=Monster(13,12);
                Until(pump,()=>mob.Dead,"independent process travels and kills actual wild monster",service);
                Until(pump,()=>P.Inventory.Any(i=>i?.Info==npcLoot),"independent process picks ordinary combat drop",service);
                long before=P.Gold, saleCredit=P.Inventory.First(i=>i?.Info==npcLoot).Price(1); P.CurrentHP=1;
                Until(pump,()=>P.CurrentLocation.X<10 && P.CurrentLocation.Y<10,"low HP causes independent return to town",service); P.CurrentHP=P.Stats[Stat.Health];
                Until(pump,()=>P.Gold>before && !P.Inventory.Any(i=>i?.Info==npcLoot),"independent return sells real combat loot at NPC",service);
                Until(pump,()=>proxy.Replays>0,"lost successful sale response reuses identical command ID",service);
                Assert(P.Gold==before+saleCredit,"sale replay credits gold exactly once");
                Until(pump,()=>Functions.InRange(P.CurrentLocation,new Point(plan.HuntX,plan.HuntY),plan.HuntRadius),"independent service reaches configured activity area for next hunt cycle",service);
                service.Send("stop "+character.Index); Until(pump,()=>character.Player==null,"stop releases lease and performs ordinary offline cleanup",service);
                Assert(proxy.ReleaseDropped,"stop reconciles a release request lost before execution");
                Assert(proxy.ReleaseBusy,"stop retries a busy release until ordinary offline cleanup completes");
                proxy.HoldStartList=true; int busyBefore=proxy.StartListBusyInjected;
                service.Send("run "+character.Index); Until(pump,()=>proxy.StartListBusyInjected>busyBefore,"pending explicit run waits on a busy binding query",service);
                service.Send("reload "+configPath); Until(pump,()=>service.Has("cancel pending runs before reload"),"pending run blocks configuration switching",service);
                service.Send("stop "+character.Index); Until(pump,()=>service.Has("Pending run cancelled: "+character.Index),"stop cancels a pending explicit run",service);
                proxy.HoldStartList=false; for(int n=0;n<80;n++) { pump(); Thread.Sleep(10); }
                Assert(P==null && service.Count("Gameplay started:")==1,"cancelled run never resumes when gateway recovers");
                proxy.HoldStartList=true; busyBefore=proxy.StartListBusyInjected;
                service.Send("run "+character.Index); Until(pump,()=>proxy.StartListBusyInjected>busyBefore,"second pending run reaches busy gateway",service);
                service.Send("stop-all"); Until(pump,()=>service.Has("Pending runs cancelled: 1"),"stop-all clears pending explicit startup intent",service);
                proxy.HoldStartList=false; for(int n=0;n<80;n++) { pump(); Thread.Sleep(10); }
                Assert(P==null && service.Count("Gameplay started:")==1,"stop-all prevents deferred role resurrection");
                // Enrollment List succeeds; the next role startup List and Acquire each reject once.
                bool planFaultsArmed=false; int planBusyBefore=proxy.StartListBusyInjected, planAcquireBefore=proxy.StartAcquireBusyInjected;
                proxy.Trace=(request,response)=>{ if(!planFaultsArmed && request?.Operation=="List" && response.Code==Codes.Ok) { planFaultsArmed=true; proxy.StartListBusyRemaining=1; proxy.StartAcquireBusyRemaining=1; } };
                service.Send("plan-start farm 1"); Until(pump,()=>P!=null && service.Has("Plan enabled:"),"explicit plan retries busy role startup without permanent suppression",service);
                proxy.Trace=null; Assert(planFaultsArmed && proxy.StartListBusyInjected==planBusyBefore+1 && proxy.StartAcquireBusyInjected==planAcquireBefore+1,"plan enrollment preserves its role after transient List and Acquire Busy");
                service.Send("reload "+configPath); Until(pump,()=>service.Has("Stop plans and wait"),"armed plan blocks configuration switching even between role starts",service);
                service.Send("stop "+character.Index); Until(pump,()=>P==null,"individual stop suppresses automatic plan restart",service);
                for(int n=0;n<240;n++) { pump(); Thread.Sleep(10); }
                Assert(P==null,"plan never reenrolls manually stopped role without explicit reenable");
                service.Send("plan-start farm 1"); Until(pump,()=>P!=null,"explicit plan reenable restarts reviewed role",service);
                service.Send("plan-stop farm"); Until(pump,()=>P==null,"plan-stop reduces target and releases role",service);
                service.Send("plan-start farm 1"); Until(pump,()=>P!=null,"plan can be explicitly enabled after offline cleanup",service);
                proxy.DropCompletedRelease=true;
                service.Send("stop-all"); Until(pump,()=>P==null,"stop-all cancels gameplay and releases every controlled role",service);
                service.Send("run "+character.Index); Until(pump,()=>P!=null,"explicit run can restart stopped role",service);
                Assert(proxy.CompletedReleasesDropped==1,"explicit restart reconciles a lost completed release without dropping the new intent");
                service.Process.Kill(); service.Process.WaitForExit(3000);
                Until(pump,()=>character.Player==null,"killed independent service loses lease and role is cleaned",service);
            }
            using(var replacement=new Service())
            {
                Until(pump,()=>replacement.Has("Registered:"),"replacement service registers after old session expiry",replacement);
                for(int n=0;n<30;n++) { pump(); Thread.Sleep(10); }
                Assert(P==null && !replacement.Has("Gameplay started:"),"replacement process never recreates or automatically resumes role");
                replacement.Send("quit"); Until(pump,()=>replacement.Process.HasExited,"replacement service exits cleanly",replacement);
            }
            var latency=proxy.Latencies.OrderBy(x=>x).ToArray();
            string metrics=Protocol.Json().Serialize(new { roles=1,requests=proxy.Requests,responseBytes=proxy.Bytes,maxResponseBytes=proxy.MaxBytes,p95Milliseconds=latency.Length==0?0:latency[(int)((latency.Length-1)*0.95)],lostResponseReplays=proxy.Replays,elapsedMilliseconds=timer.ElapsedMilliseconds });
            File.WriteAllText(Path.Combine(root,"process-metrics.json"),metrics); Console.WriteLine("PROCESS METRICS: "+metrics);
        }
        world.Shutdown();
    }
    static void Capacity()
    {
        var over=Protocol.Json().Deserialize<BotConfiguration>(Protocol.Json().Serialize(configuration)); over.Instances=Enumerable.Range(0,100).Select(n=>new BotInstance{Key="over"+n,Name="OverLimit"+n,ProfileKey="warrior",PlanKey="farm",ProvisioningRequestId="d"+n.ToString("x31")}).ToArray();
        Assert(manager.Execute(new Request{Operation="Preflight",Configuration=over},true).Code==Codes.Invalid,"100-role tier rejected by explicit 64-instance policy, without starting roles");
        Environment.SetEnvironmentVariable("ZIRCON_B_FIXTURE_TOKEN",new string('q',40));
        foreach(int count in new[]{10,50})
        {
            policy.MaxBots=64; policy.MaxMapBots=50;
            var config=Protocol.Json().Deserialize<BotConfiguration>(Protocol.Json().Serialize(configuration)); config.Version="capacity-"+count;
            config.Plans[0].Gameplay.MapBotLimit=50;
            config.Instances=Enumerable.Range(0,count).Select(n=>n<2?config.Instances[n]:new BotInstance{Key="cap"+n,Name="BCapacity"+n,ProfileKey="warrior",PlanKey="farm",ProvisioningRequestId="c"+n.ToString("x31")}).ToArray();
            manager=new BotManagement(policy,SEnvir.BotCheckpoint);
            var pre=manager.Execute(new Request{Operation="Preflight",Configuration=config},true); Assert(pre.Code==Codes.Ok,"capacity "+count+" configuration preflights");
            Assert(manager.Execute(new Request{Operation="ActivateConfiguration",Configuration=config,ConfigurationDigest=pre.ConfigurationDigest},true).Code==Codes.Ok,"capacity configuration activates");
            foreach(var instance in config.Instances) { var provision=manager.Execute(new Request{Operation="Provision",InstanceKey=instance.Key,ProvisioningRequestId=instance.ProvisioningRequestId,ConfigurationDigest=pre.ConfigurationDigest},true); if(provision.Code!=Codes.Ok) throw new Exception("capacity provision "+provision.Code+" "+provision.Message); }
            var ids=config.Instances.Select(i=>SEnvir.BotCharacterInfoList.Binding.Single(b=>b.InstanceKey==i.Key).Character.Index).ToArray();
            string endpoint=Endpoint(), proxyEndpoint=Endpoint(),token=new string('q',40);
            File.WriteAllText(executable+".config","<configuration><appSettings><add key=\"Endpoint\" value=\""+proxyEndpoint+"\"/><add key=\"ServiceId\" value=\"fixture\"/><add key=\"TokenEnvironment\" value=\"ZIRCON_B_FIXTURE_TOKEN\"/></appSettings></configuration>");
            var timer=Stopwatch.StartNew(); var origin=SEnvir.Now; var slices=new List<double>();
            world=new BotWorld(); coordinator=new BotCoordinator("fixture",()=>timer.ElapsedMilliseconds,world,new BotLimits(),manager); coordinator.Ready();
            using(var gateway=new BotGateway(endpoint,token,"fixture",coordinator,new BotLimits(),timer,message=>Console.WriteLine("GATEWAY: "+message)))
            using(var proxy=new FaultProxy(proxyEndpoint,endpoint))
            using(var service=new Service())
            {
                gateway.Start();
                var fixtureProcess=Process.GetCurrentProcess();
                Action pump=()=>
                {
                    SEnvir.Now=origin.AddMilliseconds(timer.ElapsedMilliseconds);
                    var cpu=fixtureProcess.TotalProcessorTime; int collections=GC.CollectionCount(2);
                    var watch=Stopwatch.StartNew(); gateway.Pump(); double gatewayMs=watch.Elapsed.TotalMilliseconds;
                    foreach(var p in SEnvir.Players.ToArray()) p.StartProcess();
                    double sliceMs=watch.Elapsed.TotalMilliseconds; slices.Add(sliceMs);
                    if(sliceMs>100) Console.WriteLine("CAPACITY SLOW SLICE: roles="+SEnvir.Players.Count+" ms="+sliceMs+" gatewayMs="+gatewayMs+" hostCpuMs="+(fixtureProcess.TotalProcessorTime-cpu).TotalMilliseconds+" gen2Collections="+(GC.CollectionCount(2)-collections)+" requests="+proxy.Requests);
                };
                Until(pump,()=>service.Has("Registered:"),"capacity service registers",service);
                foreach(int id in ids) { service.Send("acquire "+id); service.Send("spawn "+id); }
                Until(pump,()=>ids.All(id=>SEnvir.CharacterInfoList.Binding.Single(c=>c.Index==id).Player!=null),count+" ordinary internal roles online through independent service",service);
                var host=Process.GetCurrentProcess(); var hostCpu=host.TotalProcessorTime; var botCpu=service.Process.TotalProcessorTime; int gen0=GC.CollectionCount(0),gen1=GC.CollectionCount(1),gen2=GC.CollectionCount(2); long start=timer.ElapsedMilliseconds;
                foreach(int id in ids) service.Send("observe "+id);
                while(timer.ElapsedMilliseconds-start<12000) { pump(); Thread.Sleep(10); }
                Assert(ids.All(id=>SEnvir.CharacterInfoList.Binding.Single(c=>c.Index==id).Player!=null),count+" leases survive renewal window with ordinary player processing");
                Assert(!service.Has("Lease lost:") && !service.Has("NotConnected:") && !service.Has("Session lost:"),count+" roles have no session/renewal/transport failures");
                var save=Stopwatch.StartNew(); Assert(SEnvir.BotCheckpoint(),"capacity full isolated MirDB checkpoint"); save.Stop();
                var ordered=slices.OrderBy(x=>x).ToArray(); var latencies=proxy.Latencies.OrderBy(x=>x).ToArray(); host.Refresh(); service.Process.Refresh();
                var metric=new {roles=count,serverGC=System.Runtime.GCSettings.IsServerGC,gen0Collections=GC.CollectionCount(0)-gen0,gen1Collections=GC.CollectionCount(1)-gen1,gen2Collections=GC.CollectionCount(2)-gen2,mode="idle-online-observe-renew",durationMilliseconds=timer.ElapsedMilliseconds-start,requests=proxy.Requests,maxResponseBytes=proxy.MaxBytes,responseBytes=proxy.Bytes,p95RoundTripMilliseconds=latencies[(int)((latencies.Length-1)*0.95)],p95PlayerAndGatewaySliceMilliseconds=ordered[(int)((ordered.Length-1)*0.95)],maxPlayerAndGatewaySliceMilliseconds=ordered.Last(),hostCpuMilliseconds=(host.TotalProcessorTime-hostCpu).TotalMilliseconds,botCpuMilliseconds=(service.Process.TotalProcessorTime-botCpu).TotalMilliseconds,hostWorkingSet=host.WorkingSet64,botWorkingSet=service.Process.WorkingSet64,checkpointMilliseconds=save.Elapsed.TotalMilliseconds};
                string json=Protocol.Json().Serialize(metric); File.WriteAllText(Path.Combine(root,"capacity-"+count+".json"),json); Console.WriteLine("CAPACITY METRICS: "+json);
                service.Send("quit"); Until(pump,()=>service.Process.HasExited,"capacity process unregisters cleanly",service);
                Until(pump,()=>ids.All(id=>SEnvir.CharacterInfoList.Binding.Single(c=>c.Index==id).Player==null),"capacity roles clean up after unregister",service);
            }
            world.Shutdown();
        }
    }
    public static int Main(string[] args)
    {
        try
        {
            if(args.Length!=3 && !(args.Length==4 && (args[3]=="--capacity-only" || args[3]=="--functional-only" || args[3]=="--teardown-only")) && !(args.Length==6 && args[3]=="--combat-only")) throw new ArgumentException("Fixture root/marker/service executable required."); root=Path.GetFullPath(args[0]); executable=args[2];
            if(!root.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root).StartsWith("ZirconBotGameplayTests-",StringComparison.Ordinal) || File.ReadAllText(Path.Combine(root,".fixture"))!=args[1]) throw new ArgumentException("Refusing nonfixture path.");
            Console.WriteLine("FIXTURE RUNTIME: serverGC="+System.Runtime.GCSettings.IsServerGC+" processors="+Environment.ProcessorCount+" CLR="+Environment.Version);
            if(args.Length==6 && (!int.TryParse(args[4],out combatRoles) || combatRoles<1 || combatRoles>50 || !int.TryParse(args[5],out combatSeconds) || combatSeconds<15 || combatSeconds>300)) throw new ArgumentException("Combat roles 1..50 and seconds 15..300 required.");
            Setup(); if(args.Length==3 || args[3]=="--functional-only") { Validation(); Assets(); BoundsAndRecovery(); TargetArrival(); Combat(); BrainPolicy(); EmptyHuntRecovery(); BatchPolicy(); DispatchPolicy(); EquipReceiptPolicy(); BrainLoop(); world.Shutdown(); Processes(); } else world.Shutdown();
            if(args.Length==3 || args[3]=="--capacity-only") Capacity();
            if(args.Length==4 && args[3]=="--teardown-only") TeardownRegression();
            if(args.Length==6) CombatLoad();
            Console.WriteLine("PASS: "+checks+" B gameplay assertions using isolated real maps, rules and assets."); return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); foreach(var line in SEnvir.DisplayLogs) Console.Error.WriteLine(line); return 1; }
    }
}
