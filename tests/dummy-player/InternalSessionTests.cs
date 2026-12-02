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
using System.Threading.Tasks;
using BotContracts;
using Library;
using Library.MirDB;
using Library.Network;
using Library.SystemModels;
using MirDB;
using Server.Bots;
using Server.DBModels;
using Server.Envir;
using Server.Envir.Translations;
using Server.Models;
using S = Library.Network.ServerPackets;
using C = Library.Network.ClientPackets;
using G = Library.Network.GeneralPackets;

internal static class InternalSessionTests
{
    static int checks;
    static Session database;
    static Map map;
    static SafeZoneInfo safe;
    static CharacterInfo bot, human;
    static readonly DateTime origin = DateTime.UtcNow;
    static void Assert(bool value, string text)
    { if (!value) throw new Exception("FAIL: " + text); checks++; Console.WriteLine("ok " + text); }
    static string Id() { return Guid.NewGuid().ToString("N"); }
    static CharacterInfo Role(string name, AccountControlMode mode, int x)
    {
        var account = SEnvir.AccountInfoList.CreateNewObject(); account.EMailAddress = name + "@fixture.invalid";
        account.Password = new byte[64]; account.Activated = true; account.ControlMode = mode;
        var role = SEnvir.CharacterInfoList.CreateNewObject(); role.Account = account;
        role.CharacterName = name; role.Class = MirClass.Warrior; role.Level = 10;
        role.CurrentMap = map.Info; role.CurrentLocation = new Point(x, 8); role.BindPoint = safe;
        role.CurrentHP = 1000; role.CurrentMP = 100;
        if (mode == AccountControlMode.SystemBot)
        {
            var binding = SEnvir.BotCharacterInfoList.CreateNewObject(); binding.Character = role; binding.ServiceId = "fixture";
            binding.InstanceKey = name; binding.ProfileKey = "fixture"; binding.PlanKey = "manual"; binding.SeedRevision = "seed-1";
            binding.ProvisioningRequestId = Id(); binding.Enabled = true; binding.ProvisionState = BotProvisionState.Ready;
            binding.Capabilities = "Inspect,Spawn,Despawn";
        }
        return role;
    }
    internal static void Initialize(string root)
    {
        database = new Session(SessionMode.Both, Path.Combine(root, "Database") + Path.DirectorySeparatorChar,
            Path.Combine(root, "Backup") + Path.DirectorySeparatorChar) { BackUp = false };
        var get = typeof(Session).GetMethods().Single(m => m.Name == "GetCollection" && m.IsGenericMethodDefinition);
        foreach (var field in typeof(SEnvir).GetFields(BindingFlags.Static | BindingFlags.Public))
            if (field.FieldType.IsGenericType && field.FieldType.GetGenericTypeDefinition() == typeof(DBCollection<>))
                field.SetValue(null, get.MakeGenericMethod(field.FieldType.GetGenericArguments()).Invoke(database, null));
        typeof(SEnvir).GetField("Session", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, database);
        Config.BotServiceId = "fixture";
        SEnvir.Now = origin; SEnvir.Random = new Random(31);
        SEnvir.TopRankings = new HashSet<CharacterInfo>(); SEnvir.Rankings = new LinkedList<CharacterInfo>();
        ConfigReader.ConfigObjects[typeof(EnglishMessages)] = new EnglishMessages();
        Config.AllowStartGame = true; Config.AllowLogin = true; Config.RelogDelay = TimeSpan.Zero;
        Config.MapPath = Path.Combine(root, "Map") + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(Config.MapPath);
        var info = SEnvir.MapInfoList.CreateNewObject(); info.FileName = "fixture"; info.Description = "A1 isolated terrain";
        const int width = 24, height = 24;
        byte[] terrain = new byte[28 + width * height / 4 * 3 + width * height * 14];
        terrain[22] = width; terrain[24] = height;
        int offset = 28 + width * height / 4 * 3;
        for (int cell = 0; cell < width * height; cell++) terrain[offset + cell * 14] = 3;
        File.WriteAllBytes(Config.MapPath + "fixture.map", terrain);
        map = new Map(info); map.Load(); SEnvir.Maps.Add(info, map);
        var region = SEnvir.MapRegionList.CreateNewObject(); region.Map = info; region.PointRegion = new[] { new Point(4, 4) }; region.CreatePoints(width);
        safe = SEnvir.SafeZoneInfoList.CreateNewObject(); safe.BindRegion = region; safe.StartClass = RequiredClass.Warrior; safe.ValidBindPoints.Add(new Point(4, 4));
        var stats = SEnvir.BaseStatList.CreateNewObject(); stats.Class = MirClass.Warrior; stats.Level = 1; stats.Health = 1000; stats.Mana = 100; stats.Accuracy = 100;
        bot = Role("SystemWarrior", AccountControlMode.SystemBot, 8);
        human = Role("HumanWarrior", AccountControlMode.Human, 9);
        Assert(map.ValidCells.Count == width * height, "real map loader reads temporary terrain");
    }
    static SConnection Network(CharacterInfo character, out TcpClient peer)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        peer = new TcpClient(); peer.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var accepted = listener.AcceptTcpClient(); listener.Stop();
        var connection = new SConnection(accepted); connection.Account = character.Account;
        character.Account.Connection = connection;
        SEnvir.Connections.Add(connection);
        int count; SEnvir.IPCount.TryGetValue(connection.IPAddress, out count); SEnvir.IPCount[connection.IPAddress] = count + 1;
        return connection;
    }
    static Request Register() { return new Request { ServiceId = "fixture", Operation = "Register", ProcessInstanceId = Id(), RegistrationRequestId = Id() }; }
    static Request Owned(Request register, Response active, string operation, LeaseView lease = null)
    {
        return new Request { ServiceId = "fixture", Operation = operation, ProcessInstanceId = register.ProcessInstanceId,
            ServerRunId = active.ServerRunId, ServiceSessionId = active.ServiceSessionId, CharacterId = bot.Index,
            Generation = lease == null ? 0 : lease.Generation, FencingToken = lease == null ? null : lease.FencingToken };
    }
    static Request Command(Request register, Response active, LeaseView lease, string action, long sequence)
    {
        var r = Owned(register, active, "Command", lease); r.Action = action; r.CommandSeq = sequence;
        r.CommandId = Protocol.CommandId(lease.FencingToken, sequence); return r;
    }
    static void Offline(string label)
    {
        Assert(bot.Player == null && bot.Account.Connection == null && SEnvir.Players.All(p => p.Character != bot) &&
            SEnvir.Objects.All(p => !(p is PlayerObject) || ((PlayerObject)p).Character != bot) &&
            map.Objects.All(p => !(p is PlayerObject) || ((PlayerObject)p).Character != bot) &&
            map.ValidCells.All(c => c.Objects == null || c.Objects.All(p => !(p is PlayerObject) || ((PlayerObject)p).Character != bot)), label);
    }
    static void DirectLifecycle()
    {
        bool rejected = false;
        try { new SConnection(human.Account); } catch (InvalidOperationException) { rejected = true; }
        Assert(rejected && human.Account.Connection == null, "internal constructor refuses Human identity");
        var idle = new SConnection(bot.Account);
        Assert(idle.IsInternal && idle.Connected && idle.SendList == null && idle.ReceiveList == null && idle.Language != null && idle.Stage == GameStage.Select, "internal session constructs without socket or personal queues");
        for (int n = 0; n < 10000; n++) { idle.Enqueue(new G.Ping()); idle.Process(); }
        Assert(!SEnvir.Connections.Contains(idle) && SEnvir.IPCount.Count == 0 && idle.TotalBytesSent == 0, "internal packets/process skip network accounting and timeout");
        idle.Disconnect(); idle.Disconnect(); Assert(!idle.Connected && bot.Account.Connection == null, "idle close is idempotent");
        var world = new BotWorld();
        Assert(!world.CanControl(human.Index), "world refuses Human character");
        Assert(world.Spawn(bot.Index), "real PlayerObject spawn succeeds");
        var player = bot.Player; var connection = player.Connection;
        Assert(player.Node != null && map.Objects.Contains(player) && map.Players.Contains(player) && player.CurrentCell.Objects.Contains(player) && SEnvir.Players.Contains(player), "spawn binds global/map/cell/account collections");
        Assert(player.Stats[Stat.Health] == 1000 && player.CurrentHP == 1000 && connection.Stage == GameStage.Game, "normal stats, health and game stage initialize");
        Assert(world.Spawn(bot.Index) && bot.Player == player && SEnvir.Players.Count == 1, "repeated spawn never duplicates entity");
        TcpClient humanPeer; var network = Network(human, out humanPeer);
        SEnvir.StartGame(new C.StartGame { CharacterIndex = human.Index }, network);
        var person = human.Player;
        Assert(person != null && network.SendList.Any(p => p is S.StartGame) && person.VisibleObjects.Contains(player), "real socket human receives normal login projection and sees bot");
        Assert(player.CurrentCell.IsBlocking(person, false), "bot blocks human movement through its cell");
        SEnvir.Now = player.CellTime.AddSeconds(1); // Normal spawn overlap grace expires before collision checks.
        Point oldLocation = person.CurrentLocation;
        network.Process(new C.Move { Direction = MirDirection.Left, Distance = 1 });
        Assert(person.CurrentLocation == oldLocation, "human movement cannot enter bot occupied cell");
        SEnvir.Now = SEnvir.Now.AddSeconds(1);
        network.Process(new C.Move { Direction = MirDirection.Right, Distance = 1 });
        Assert(person.CurrentLocation == new Point(oldLocation.X + 1, oldLocation.Y), "normal human move dispatch remains functional");
        person.AttackMode = AttackMode.All;
        Assert(person.CanAttackTarget(player), "normal PvP target rules allow human to attack bot");
        int hp = player.CurrentHP; player.Attacked(person, 20, Element.None, false, true, false, true);
        Assert(player.CurrentHP < hp && network.SendList.Any(p => p is S.ObjectStruck), "real damage reduces bot HP and broadcasts to human");
        int humanHP = person.CurrentHP;
        for (int attempt = 0; attempt < 10 && person.CurrentHP == humanHP; attempt++)
            person.Attacked(player, 10, Element.None, false, true, false, true);
        Assert(person.CurrentHP < humanHP && network.SendList.OfType<S.ObjectStruck>().Any(p => p.ObjectID == person.ObjectID), "normal human damage and own struck broadcast remain functional");
        int publicCount = SEnvir.Connections.Count, ipCount = SEnvir.IPCount[network.IPAddress];
        player.SetUpObserver(network);
        Assert(network.Observed == null && connection.Observers.Count == 0, "internal player refuses direct observer attachment");
        player.ActionList.Add(new DelayedAction(SEnvir.Now.AddSeconds(30), ActionType.Move, MirDirection.Down, 1));
        player.ActionList.Add(new DelayedAction(SEnvir.Now.AddSeconds(30), ActionType.DelayedAttackDamage, person, 1, Element.None, false, false, false, false));
        Assert(!world.Cleanup(bot.Index) && world.Observe(bot.Index).State == "Closing" && player.Node != null, "combat logout retains ordinary attackable entity until safe point");
        Assert(player.ActionList.Count == 1 && player.ActionList[0].Type == ActionType.DelayedAttackDamage, "cleanup cancels intentions while retaining launched damage");
        hp = player.CurrentHP; player.Attacked(person, 20, Element.None, false, true, false, false);
        Assert(player.CurrentHP < hp && person.CanAttackTarget(player), "closing bot still takes normal damage");
        var fight = map.Info.Fight; map.Info.Fight = FightSetting.Safe;
        for (int attempt = 0; attempt < 10 && !player.Dead; attempt++)
            player.Attacked(person, 2000, Element.None, false, true, false, true); // Ordinary hit/block RNG remains active.
        Assert(player.Dead && player.CurrentHP <= 0 && player.Node != null, "closing bot can die through normal damage pipeline");
        map.Info.Fight = fight;
        person.GroupInvitation = player; person.TradePartnerRequest = player;
        SEnvir.Now = SEnvir.Now.AddSeconds(11);
        Assert(world.Cleanup(bot.Index), "combat cleanup reaches normal logout deadline");
        connection.Disconnect();
        Assert(person.GroupInvitation == null && person.TradePartnerRequest == null, "final logout clears invitations received during combat grace");
        Assert(SEnvir.Connections.Count == publicCount && SEnvir.IPCount[network.IPAddress] == ipCount && connection.SendList == null, "bot close leaves human connection/IP count and no send queue");
        Offline("normal logout removes bot bindings and world membership");
        // Observer regression on a normal player, using another real accepted socket.
        TcpClient observerPeer; var observerCharacter = Role("Observer", AccountControlMode.Human, 12); var observer = Network(observerCharacter, out observerPeer);
        person.SetUpObserver(observer);
        Assert(observer.Observed == network && network.Observers.Contains(observer) && observer.Stage == GameStage.Observer, "human observer attachment remains supported");
        network.Enqueue(new S.ObjectStruck { ObjectID = person.ObjectID });
        Assert(observer.SendList.Any(p => p is S.ObjectStruck), "normal observer forwarding remains supported");
        person.CombatTime = SEnvir.Now;
        network.Process(new C.Logout());
        Assert(!person.Dead && network.Stage == GameStage.Game && network.Player == person && !network.SendList.Any(p => p is S.GameLogout),
            "a living player cannot return to character selection during recent combat");
        VerifyDeathRecap(person, observer);
        Assert(person.Dead && person.CombatTime == SEnvir.Now, "logout fixture died while still in the combat lock");
        byte[] logoutRequest = new C.Logout().GetPacketBytes();
        humanPeer.GetStream().Write(logoutRequest, 0, logoutRequest.Length);
        Assert(SpinWait.SpinUntil(() => network.ReceiveList.TryPeek(out var packet) && packet is C.Logout, 5000),
            "server decoded the real logout request from the socket");
        network.Process();
        humanPeer.ReceiveTimeout = 5000;
        short logoutReplyId = BitConverter.ToInt16(new S.GameLogout { Characters = new List<SelectInfo>() }.GetPacketBytes(), 4);
        S.GameLogout logout = null;
        using (var reader = new BinaryReader(humanPeer.GetStream(), System.Text.Encoding.UTF8, true))
        {
            while (logout == null)
            {
                int length = reader.ReadInt32();
                byte[] bytes = BitConverter.GetBytes(length).Concat(reader.ReadBytes(length - 4)).ToArray();
                // Other queued world packets need client-side reference data to deserialize.
                if (BitConverter.ToInt16(bytes, 4) == logoutReplyId)
                    logout = (S.GameLogout)Packet.ReceivePacket(bytes, out _);
            }
        }
        Assert(network.Connected && network.Stage == GameStage.Select && network.Player == null && human.Player == null && !map.Players.Contains(person) && observer.Observed == null &&
            logout.Characters.Any(role => role.CharacterIndex == human.Index),
            "a dead player immediately returns to character selection without disconnecting");
        SEnvir.StartGame(new C.StartGame { CharacterIndex = human.Index }, network);
        Assert(network.Stage == GameStage.Game && network.Player != null && !network.Player.Dead, "same connection can enter the character again after death logout");
        observer.Disconnect(); observer.Disconnect(); observerPeer.Close();
        network.Disconnect(); network.Disconnect(); humanPeer.Close();
        Assert(SEnvir.Connections.Count == 0 && SEnvir.IPCount.Values.All(n => n == 0) && human.Player == null, "real socket logout and observer cleanup retain accounting");
        for (int cycle = 0; cycle < 12; cycle++) { Assert(world.Spawn(bot.Index), "repeat spawn " + cycle); Assert(world.Cleanup(bot.Index), "repeat logout " + cycle); }
        Offline("repeated lifecycle leaves no residual entity");
        var savedPlayers = SEnvir.Players;
        SEnvir.Players = null;
        var earlyFailure = new BotWorld();
        Assert(!earlyFailure.Spawn(bot.Index) && !earlyFailure.CanControl(bot.Index), "pre-binding failure keeps ownership while rollback dependency is unavailable");
        SEnvir.Players = savedPlayers;
        Assert(earlyFailure.Cleanup(bot.Index), "failed rollback retries after dependency recovers");
        Offline("pre-binding partial insertion rolls back");
        var savedRankings = SEnvir.TopRankings; SEnvir.TopRankings = null;
        var lateFailure = new BotWorld();
        Assert(!lateFailure.Spawn(bot.Index), "actual OnSpawned exception after bindings is rejected");
        SEnvir.TopRankings = savedRankings;
        Offline("late OnSpawned exception rolls back all bindings");
        Assert(lateFailure.CanControl(bot.Index), "failed spawn can be safely reacquired");
        var corruptItem = SEnvir.UserItemList.CreateNewObject(); corruptItem.Character = bot; corruptItem.Slot = Globals.EquipmentOffSet + 1000;
        Assert(!world.Spawn(bot.Index), "constructor failure from invalid equipment is rejected");
        Offline("constructor failure releases account/session without world residue"); corruptItem.Delete();
        var valid = bot.CurrentMap; var bind = bot.BindPoint;
        bot.CurrentMap = null; bot.BindPoint = null; SEnvir.SafeZoneInfoList.Binding.Clear();
        Assert(!world.Spawn(bot.Index), "missing map/bindpoint rejects spawn"); Offline("failed pre-world spawn clears account/session");
        SEnvir.SafeZoneInfoList.Binding.Add(bind); bot.BindPoint = bind; bot.CurrentMap = valid;
        bool threadRejected = Task.Run(() => { try { world.CanControl(bot.Index); return false; } catch (InvalidOperationException) { return true; } }).Result;
        Assert(threadRejected, "world rejects mutation/read from transport thread");
    }

    static void VerifyDeathRecap(PlayerObject victim, SConnection observer)
    {
        var connection = victim.Connection;
        var attackerRole = Role("DeathAttacker", AccountControlMode.Human, 6);
        TcpClient attackerPeer;
        var attackerConnection = Network(attackerRole, out attackerPeer);
        SEnvir.StartGame(new C.StartGame { CharacterIndex = attackerRole.Index }, attackerConnection);
        var attacker = attackerRole.Player;
        var monsterInfo = SEnvir.MonsterInfoList.CreateNewObject();
        monsterInfo.MonsterName = "FixtureBeast"; monsterInfo.Level = 1; monsterInfo.Stats[Stat.Health] = 100;
        var monster = MonsterObject.GetMonster(monsterInfo);
        var fight = map.Info.Fight;
        map.Info.Fight = FightSetting.Safe;
        monster.Spawn(map.Info, new Point(7, 6));
        Assert(attacker != null && monster.Node != null, "world fixtures for real damage and recap");

        Action<MapObject, int> hit = (source, damage) =>
        {
            int hp = victim.CurrentHP;
            for (int attempt = 0; attempt < 20 && victim.CurrentHP == hp; attempt++)
                victim.Attacked(source, damage, Element.None, false, true, false, false);
        };
        Func<int, S.DeathRecap> recap = start =>
        {
            var packets = connection.SendList.Skip(start).Where(p => p is S.ObjectDied || p is S.DeathRecap).ToArray();
            Assert(victim.Dead && packets.Length == 2 && packets[0] is S.ObjectDied && packets[1] is S.DeathRecap,
                "exactly one death broadcast precedes the victim-only recap");
            return (S.DeathRecap)packets[1];
        };

        victim.SetHP(2);
        victim.Stats[Stat.ItemReviveTime] = 60;
        int before = connection.SendList.Count;
        victim.ChangeHP(-10, monster);
        Assert(!victim.Dead && !connection.SendList.Skip(before).Any(p => p is S.ObjectDied || p is S.DeathRecap),
            "equipment's instant protection does not produce a death or recap");
        victim.Stats[Stat.ItemReviveTime] = 0;
        victim.Stats[Stat.ProtectionRing] = 1;
        victim.SetMP(100);
        before = connection.SendList.Count;
        victim.ChangeHP(-10, monster);
        Assert(!victim.Dead && !connection.SendList.Skip(before).Any(p => p is S.ObjectDied || p is S.DeathRecap),
            "fully absorbed damage does not produce a death or recap");
        victim.Stats[Stat.ProtectionRing] = 0;

        before = connection.SendList.Count;
        hit(attacker, 10);
        Assert(!victim.Dead && victim.CurrentHP < victim.Stats[Stat.Health], "nonlethal player hit applies");
        victim.SetHP(0);
        Assert(victim.Dead && connection.SendList.Skip(before).Any(p => p is S.ObjectDied) &&
            !connection.SendList.Skip(before).Any(p => p is S.DeathRecap), "unknown death does not blame the previous nonlethal attacker");
        connection.Process(new C.TownRevive());

        before = connection.SendList.Count;
        hit(attacker, 2000);
        var report = recap(before);
        Assert(report.SourceKind == S.DeathSourceKind.Player && report.SourceName == attackerRole.CharacterName, "direct player kill names the player");
        connection.Process(new C.TownRevive());

        before = connection.SendList.Count;
        victim.SetHP(1);
        victim.ApplyPoison(new Poison { Owner = attacker, Value = 10, Type = PoisonType.Green, TickTime = SEnvir.Now });
        victim.ProcessPoison();
        Assert(victim.CurrentHP == 1 && !victim.Dead, "existing nonlethal poison floor is preserved");
        victim.ApplyPoison(new Poison { Owner = attacker, Value = 10, Type = PoisonType.Infection, TickTime = SEnvir.Now });
        victim.ProcessPoison();
        report = recap(before);
        Assert(report.CauseKind == S.DeathCauseKind.DamageOverTime && report.EffectKind == PoisonType.Infection && report.SourceName == attackerRole.CharacterName,
            "infection attributes the lethal tick to its real source");
        connection.Process(new C.TownRevive());

        monster.PetOwner = attacker;
        before = connection.SendList.Count;
        hit(monster, 2000);
        report = recap(before);
        Assert(report.SourceKind == S.DeathSourceKind.Pet && report.SourceName == monsterInfo.MonsterName && report.SourceOwnerName == attackerRole.CharacterName,
            "pet recap names both the pet and its owner");
        connection.Process(new C.TownRevive());

        monster.PetOwner = null;
        before = connection.SendList.Count;
        hit(monster, 2000);
        report = recap(before);
        var decoded = Packet.ReceivePacket(report.GetPacketBytes(), out var trailing) as S.DeathRecap;
        Assert(trailing.Length == 0 && decoded != null && decoded.ObjectID == victim.ObjectID && decoded.CauseKind == S.DeathCauseKind.DirectDamage &&
            decoded.SourceKind == S.DeathSourceKind.Monster && decoded.SourceName == monsterInfo.MonsterName && decoded.MapName == map.Info.Description,
            "monster recap roundtrips with the victim ID, source, and map");
        Assert(observer.SendList.OfType<S.ObjectDied>().Any(p => p.ObjectID == victim.ObjectID) &&
            attackerConnection.SendList.OfType<S.ObjectDied>().Any(p => p.ObjectID == victim.ObjectID) &&
            !observer.SendList.Any(p => p is S.DeathRecap) && !attackerConnection.SendList.Any(p => p is S.DeathRecap),
            "observers and other players see the death broadcast but never the recap");
        monster.Despawn();
        attackerConnection.Disconnect(); attackerPeer.Close();
        map.Info.Fight = fight;
    }
    static void ProtocolLifecycle()
    {
        long now = 0; var world = new BotWorld();
        var controller = new BotCoordinator("fixture", () => now, world, new BotLimits { ServiceTimeoutMs = 2000, LeaseTimeoutMs = 500 }); controller.Ready();
        var registration = Register(); var active = controller.Execute(registration);
        Assert(active.Code == Codes.Ok && bot.Player == null, "registration alone never creates or spawns characters");
        var lease = controller.Execute(Owned(registration, active, "Acquire")).Lease;
        Assert(lease != null && bot.Player == null && bot.Account.Connection == null, "acquire only reserves control");
        var spawn = Command(registration, active, lease, "Spawn", 1); var accepted = controller.Execute(spawn);
        Assert(accepted.Results[0].State == "Succeeded" && accepted.Results[0].Observation.State == "Online", "fenced Spawn returns actual execution result");
        var entity = bot.Player;
        Assert(controller.Execute(spawn).Results[0].State == "Succeeded" && bot.Player == entity && SEnvir.Players.Count == 1, "lost-response retry returns cached result without duplicate spawn");
        spawn.Payload = "changed"; Assert(controller.Execute(spawn).Code == Codes.Conflict, "same command ID with changed payload conflicts"); spawn.Payload = null;
        entity.CombatTime = SEnvir.Now;
        var despawn = Command(registration, active, lease, "Despawn", 2);
        Assert(controller.Execute(despawn).Results[0].State == "Running" && bot.Player == entity, "Despawn reports Running during combat grace");
        var duplicate = controller.Execute(despawn);
        Assert(duplicate.Results[0].State == "Running", "duplicate pending Despawn retains one operation");
        Assert(controller.Execute(Command(registration, active, lease, "Despawn", 3)).Results[0].Code == Codes.Busy &&
            controller.Execute(Command(registration, active, lease, "Spawn", 4)).Results[0].Code == Codes.Busy, "pending cleanup refuses competing lifecycle commands");
        SEnvir.Now = SEnvir.Now.AddSeconds(11); controller.Tick();
        var results = Owned(registration, active, "Results", lease); results.CommandIds = new[] { despawn.CommandId };
        var completed = controller.Execute(results);
        Assert(completed.Results[0].State == "Succeeded" && completed.Results[0].Observation.State == "Offline", "pending result becomes terminal only after actual logout");
        Offline("remote Despawn removes actual entity");
        Assert(controller.Execute(Command(registration, active, lease, "Spawn", 5)).Results[0].State == "Succeeded", "new intent can spawn after completed logout");
        entity = bot.Player; entity.CombatTime = SEnvir.Now;
        now = 400; Assert(controller.Execute(Owned(registration, active, "Heartbeat")).Code == Codes.Ok, "service heartbeat remains independent");
        now = 501; controller.Tick();
        Assert(world.Observe(bot.Index).State == "Closing" && bot.Player == entity, "role lease expires even with healthy service heartbeat");
        Assert(controller.Execute(Owned(registration, active, "RenewLease", lease)).Code == Codes.LeaseExpired &&
            controller.Execute(spawn).Code == Codes.LeaseExpired, "late lease renewal and delayed Spawn rejected");
        Assert(controller.Execute(Owned(registration, active, "Acquire")).Lease == null && controller.Execute(Register()).Code == Codes.ServiceOccupied, "cleanup fence blocks reacquire and competing process");
        SEnvir.Now = SEnvir.Now.AddSeconds(11); controller.Tick();
        Offline("expired lease cleans real role at safe point");
        var next = controller.Execute(Owned(registration, active, "Acquire")).Lease;
        Assert(next != null && next.Generation > lease.Generation && next.FencingToken != lease.FencingToken, "safe reacquire advances generation and fence");
        Assert(controller.Execute(Command(registration, active, lease, "Spawn", 6)).Code == Codes.LeaseExpired, "old fence cannot control newly acquired role");
        Assert(controller.Execute(Command(registration, active, next, "Spawn", 1)).Results[0].State == "Succeeded", "new fence controls one real entity");
        bot.Player.CombatTime = SEnvir.Now;
        controller.Revoke(); controller.Tick();
        Assert(controller.Execute(Command(registration, active, next, "Spawn", 2)).Code == Codes.SessionExpired && controller.Execute(Register()).Code == Codes.ServiceOccupied, "local revoke rejects old service and holds occupancy until logout");
        SEnvir.Now = SEnvir.Now.AddSeconds(11); controller.Tick();
        var replacement = Register(); var newActive = controller.Execute(replacement);
        Assert(newActive.Code == Codes.Ok, "new process registers after cleanup safe point");
        var replacementLease = controller.Execute(Owned(replacement, newActive, "Acquire")).Lease;
        now += 2100; // Simulated partition / game-thread pause: both deadlines have passed.
        Assert(controller.Execute(Command(replacement, newActive, replacementLease, "Spawn", 1)).Code == Codes.SessionExpired && bot.Player == null, "post-stall command checks deadlines before mutation");
        controller.Drain(); world.Shutdown();
        Offline("protocol fault suite leaves no actual role");
        // Failure after Node removal must retry both account bindings and player-list membership.
        Assert(world.Spawn(bot.Index), "spawn for interrupted teardown");
        // Reproduce an interrupted Despawn: spatial membership/Node removed, player/account bindings remain.
        var partial = bot.Player; partial.CurrentMap = null; partial.CurrentCell = null;
        partial.Node.List.Remove(partial.Node); partial.Node = null;
        Assert(world.Cleanup(bot.Index), "teardown retry clears membership after Node was already removed");
        Offline("interrupted teardown leaves no player-list residue");
        Assert(world.Spawn(bot.Index), "spawn for final shutdown"); bot.Player.CombatTime = SEnvir.Now;
        world.Shutdown(); Offline("final shutdown performs normal StopGame without remaining game ticks");
    }
    const string token = "fixture-local-token-12345678901234567890";
    static string Endpoint()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        return "http://127.0.0.1:" + port + "/bot/v1/";
    }
    static Response Http(string endpoint, Request request)
    {
        var http = (HttpWebRequest)WebRequest.Create(endpoint); http.Proxy = null; http.Method = "POST";
        http.Timeout = 6000; http.ReadWriteTimeout = 6000; http.Headers["Authorization"] = "Bearer " + token;
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(Protocol.Json().Serialize(request));
        http.ContentType = "application/json"; http.ContentLength = bytes.Length;
        using (var output = http.GetRequestStream()) output.Write(bytes, 0, bytes.Length);
        WebResponse response;
        try { response = http.GetResponse(); }
        catch (WebException ex) { if (ex.Response == null) throw; response = ex.Response; }
        using (response) using (var reader = new StreamReader(response.GetResponseStream()))
            return Protocol.Json().Deserialize<Response>(reader.ReadToEnd());
    }
    static void PumpUntil(Action pump, Func<bool> condition, string label, int timeout = 12000)
    {
        var wait = Stopwatch.StartNew();
        while (!condition())
        {
            pump(); if (wait.ElapsedMilliseconds > timeout) throw new Exception("Timed out: " + label);
            Thread.Sleep(3);
        }
        pump();
    }
    static Response Call(Action pump, string endpoint, Request request)
    {
        var task = Task.Run(() => Http(endpoint, request)); PumpUntil(pump, () => task.IsCompleted, request.Operation);
        return task.GetAwaiter().GetResult();
    }
    sealed class ServiceProcess : IDisposable
    {
        public readonly Process Process;
        public readonly ConcurrentQueue<string> Lines = new ConcurrentQueue<string>();
        public ServiceProcess(string executable)
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(executable) };
            start.EnvironmentVariables["ZIRCON_BOT_TOKEN"] = token;
            Process = new Process { StartInfo = start };
            Process.OutputDataReceived += (s, e) => { if (e.Data != null) Lines.Enqueue(e.Data); };
            Process.ErrorDataReceived += (s, e) => { if (e.Data != null) Lines.Enqueue(e.Data); };
            Process.Start(); Process.BeginOutputReadLine(); Process.BeginErrorReadLine();
        }
        public bool Has(string text) { return Lines.Any(line => line.Contains(text)); }
        public void Send(string command) { Process.StandardInput.WriteLine(command); Process.StandardInput.Flush(); }
        public void Dispose()
        {
            if (!Process.HasExited) { Process.Kill(); Process.WaitForExit(3000); }
            Process.Dispose();
        }
    }
    static void FailedSpawnResult()
    {
        var world = new BotWorld();
        var coordinator = new BotCoordinator("fixture", () => 0, world, new BotLimits()); coordinator.Ready();
        var registration = Register(); var active = coordinator.Execute(registration);
        var lease = coordinator.Execute(Owned(registration, active, "Acquire")).Lease;
        var savedPlayers = SEnvir.Players; SEnvir.Players = null;
        var spawn = Command(registration, active, lease, "Spawn", 1);
        Response failed;
        try { failed = coordinator.Execute(spawn); }
        finally { SEnvir.Players = savedPlayers; }
        Assert(failed.Results[0].State == "Running" && failed.Results[0].Observation.State == "Closing", "failed Spawn retains nonterminal result until rollback actually completes");
        var query = Owned(registration, active, "Results", lease); query.CommandIds = new[] { spawn.CommandId };
        var result = coordinator.Execute(query).Results[0];
        Assert(result.State == "Rejected" && result.Code == Codes.RoleNotReady && result.Observation.State == "Offline", "failed Spawn result becomes rejected after rollback safe point");
        Assert(coordinator.Execute(spawn).Results[0].State == "Rejected" && bot.Player == null, "failed Spawn retry returns final rejection without respawn");
        Offline("failed remote Spawn leaves no role"); coordinator.Drain(); world.Shutdown();
    }
    static void ActivateHostFixture(BotCoordinator coordinator, Request registration, Response active)
    {
        var p = new BotProfile { Key = "fixture", SeedRevision = "seed-1", Class = 0, Gender = 0, Level = 10, MapId = map.Info.Index, BindId = safe.Index,
            X = 8, Y = 8, Items = new ItemSeed[0], Magics = new MagicSeed[0], Potions = new PotionSetting[0] };
        var b = BotIdentity.Binding(bot.Index); b.SeedDigest = BotManagement.SeedDigest(p); b.ConfigurationVersion = null; b.ConfigurationDigest = null;
        var config = new BotConfiguration { Version = "a1-host", Profiles = new[] { p }, Plans = new[] { new BotPlan { Key = "manual", Capabilities = new[] { "Inspect", "Spawn", "Despawn" } } },
            Instances = new[] { new BotInstance { Key = b.InstanceKey, Name = bot.CharacterName, ProfileKey = "fixture", PlanKey = "manual", ProvisioningRequestId = b.ProvisioningRequestId } } };
        var request = Owned(registration, active, "ActivateConfiguration"); request.Configuration = config; request.ConfigurationDigest = BotCoordinator.Digest(config);
        var reply = coordinator.Execute(request); if (reply.Code != Codes.Ok) throw new Exception("A1 host fixture config: " + reply.Code + " " + reply.Message);
    }
    static void HostLifecycle()
    {
        var oldEnabled = Config.BotGatewayEnabled; var oldPrefix = Config.BotGatewayPrefix;
        var oldService = Config.BotServiceId; var oldTokenEnvironment = Config.BotTokenEnvironment;
        var oldPolicy = Config.BotProvisionPolicyPath;
        Config.BotProvisionPolicyPath = Path.Combine(Environment.CurrentDirectory, "a1-host-policy.json");
        File.WriteAllText(Config.BotProvisionPolicyPath, Protocol.Json().Serialize(new BotProvisionPolicy { ServiceId = "fixture", MapIds = new[] { map.Info.Index }, BindIds = new[] { safe.Index } }));
        const string tokenEnvironment = "ZIRCON_A1_HOST_FIXTURE_TOKEN";
        Environment.SetEnvironmentVariable(tokenEnvironment, token);
        try
        {
            Config.BotGatewayEnabled = true; Config.BotGatewayPrefix = Endpoint();
            Config.BotServiceId = "fixture"; Config.BotTokenEnvironment = tokenEnvironment;
            BotHost.Start();
            var coordinator = (BotCoordinator)typeof(BotHost).GetField("coordinator", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            Assert(coordinator != null && coordinator.Status.GatewayState == "Ready", "actual BotHost starts dedicated gateway");
            var registration = Register(); var active = coordinator.Execute(registration);
            ActivateHostFixture(coordinator, registration, active);
            var lease = coordinator.Execute(Owned(registration, active, "Acquire")).Lease;
            Assert(coordinator.Execute(Command(registration, active, lease, "Spawn", 1)).Results[0].State == "Succeeded", "actual BotHost uses real world adapter");
            bot.Player.CombatTime = SEnvir.Now;
            Config.BotGatewayEnabled = false; BotHost.Pump();
            Assert(bot.Player != null && coordinator.Status.GatewayState == "Draining", "host disable revokes control and retains combat entity during cleanup");
            Config.BotGatewayEnabled = true; SEnvir.Now = SEnvir.Now.AddSeconds(11); BotHost.Pump();
            Offline("host keeps cleaning after local config is toggled back");
            Assert(coordinator.Execute(Register()).Code == Codes.Draining, "closed host requires restart before accepting a new controller");
            BotHost.Stop();
            BotHost.Start();
            coordinator = (BotCoordinator)typeof(BotHost).GetField("coordinator", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            registration = Register(); active = coordinator.Execute(registration);
            ActivateHostFixture(coordinator, registration, active);
            lease = coordinator.Execute(Owned(registration, active, "Acquire")).Lease;
            Assert(coordinator.Execute(Command(registration, active, lease, "Spawn", 1)).Results[0].State == "Succeeded", "host restart admits a new service session");
            bot.Player.CombatTime = SEnvir.Now; BotHost.BeginDrain(); BotHost.Stop();
            Offline("actual host final stop clears role before final save");
        }
        finally
        {
            BotHost.Stop(); Config.BotGatewayEnabled = oldEnabled; Config.BotGatewayPrefix = oldPrefix;
            Config.BotServiceId = oldService; Config.BotTokenEnvironment = oldTokenEnvironment; Config.BotProvisionPolicyPath = oldPolicy;
            Environment.SetEnvironmentVariable(tokenEnvironment, null);
        }
    }
    static void IndependentProcesses(string executable)
    {
        string endpoint = Endpoint();
        File.WriteAllText(executable + ".config", "<configuration><appSettings><add key='Endpoint' value='" + endpoint +
            "'/><add key='ServiceId' value='fixture'/><add key='TokenEnvironment' value='ZIRCON_BOT_TOKEN'/></appSettings></configuration>");
        var watch = Stopwatch.StartNew(); long offset = 0;
        var world = new BotWorld(); var limits = new BotLimits();
        var controller = new BotCoordinator("fixture", () => watch.ElapsedMilliseconds + offset, world, limits); controller.Ready();
        DateTime gameBase = SEnvir.Now;
        using (var gateway = new BotGateway(endpoint, token, "fixture", controller, limits, watch))
        {
            gateway.Start();
            Action pump = () => { SEnvir.Now = gameBase.AddMilliseconds(watch.ElapsedMilliseconds); gateway.Pump(); };
            // Real HTTP response ignored after execution, followed by the identical logical command.
            var registration = Register(); var active = Call(pump, endpoint, registration);
            var lease = Call(pump, endpoint, Owned(registration, active, "Acquire")).Lease;
            var command = Command(registration, active, lease, "Spawn", 1);
            Call(pump, endpoint, command); var first = bot.Player;
            Assert(Call(pump, endpoint, command).Results[0].State == "Succeeded" && bot.Player == first && SEnvir.Players.Count == 1, "HTTP lost-result retry executes Spawn only once on real world");
            Call(pump, endpoint, Owned(registration, active, "Unregister")); Offline("HTTP unregister performs actual logout");
            // Leave HTTP work unclaimed beyond its admission deadline, then resume the game thread.
            registration = Register(); active = Call(pump, endpoint, registration);
            lease = Call(pump, endpoint, Owned(registration, active, "Acquire")).Lease;
            command = Command(registration, active, lease, "Spawn", 1);
            var delayed = Task.Run(() => Http(endpoint, command));
            Thread.Sleep(2400);
            PumpUntil(pump, () => delayed.IsCompleted, "unclaimed HTTP command timeout");
            Assert(delayed.GetAwaiter().GetResult().Code == Codes.Busy && bot.Player == null, "game-thread stall cancels expired unclaimed Spawn without entity");
            Assert(Call(pump, endpoint, command).Results[0].State == "Succeeded", "unaccepted timed-out command may be retried with identical ID");
            Call(pump, endpoint, Owned(registration, active, "Unregister"));
            using (var service = new ServiceProcess(executable))
            {
                PumpUntil(pump, () => service.Has("Registered:"), "independent BotService registration");
                Assert(bot.Player == null, "independently deployed service registers after server without auto-spawn");
                service.Send("acquire " + bot.Index); service.Send("spawn " + bot.Index); service.Send("observe " + bot.Index);
                PumpUntil(pump, () => bot.Player != null && service.Has("Online"), "independent service spawn and observe");
                Assert(bot.Account.Connection.IsInternal && SEnvir.Connections.Count == 0, "independent process controls real socketless PlayerObject");
                // Cross several heartbeat periods; automatic renew keeps the real lease, independent of observations.
                var pause = Stopwatch.StartNew();
                PumpUntil(pump, () => pause.ElapsedMilliseconds >= 11000, "independent lease renewal");
                Assert(bot.Player != null && world.Observe(bot.Index).State == "Online", "service remains active across repeated heartbeat/lease-renew cycles");
                var other = Call(pump, endpoint, Register());
                Assert(other.Code == Codes.ServiceOccupied, "competing process cannot replace independently running service");
                service.Send("despawn " + bot.Index);
                PumpUntil(pump, () => bot.Player == null && service.Has("Offline"), "independent service despawn");
                service.Send("spawn " + bot.Index); PumpUntil(pump, () => bot.Player != null, "independent service respawn");
                service.Send("quit"); PumpUntil(pump, () => service.Process.HasExited && bot.Player == null, "independent graceful quit");
                Assert(service.Process.ExitCode == 0, "independent graceful quit unregisters and logs out actual role");
            }
            Offline("first service exit leaves server running and world empty");
            using (var killed = new ServiceProcess(executable))
            {
                PumpUntil(pump, () => killed.Has("Registered:"), "service restart without server restart");
                killed.Send("acquire " + bot.Index); killed.Send("spawn " + bot.Index);
                PumpUntil(pump, () => bot.Player != null, "restarted service spawn");
                bot.Player.CombatTime = SEnvir.Now;
                killed.Process.Kill(); killed.Process.WaitForExit(3000);
                offset += 11000; pump();
                Assert(world.Observe(bot.Index).State == "Closing" && bot.Player != null, "real process kill revokes service/lease while preserving combat logout grace");
                Assert(Call(pump, endpoint, Register()).Code == Codes.ServiceOccupied, "process kill cannot bypass cleanup occupancy");
                gameBase = gameBase.AddSeconds(11); pump();
                Offline("killed process role cleaned at safe point without server restart");
            }
            using (var restarted = new ServiceProcess(executable))
            {
                PumpUntil(pump, () => restarted.Has("Registered:"), "new process after killed controller cleanup");
                restarted.Send("acquire " + bot.Index); restarted.Send("spawn " + bot.Index);
                PumpUntil(pump, () => bot.Player != null, "new process regains real role");
                Assert(SEnvir.Players.Count == 1, "restart/reacquire maintains one entity");
                restarted.Send("quit"); PumpUntil(pump, () => restarted.Process.HasExited && bot.Player == null, "last service quit");
            }
        }
        world.Shutdown(); Offline("cross-process faults leave no world residue");
    }
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length != 3) throw new ArgumentException("Explicit fixture root/marker/service executable required.");
            string root = Path.GetFullPath(args[0]);
            if (!root.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(root).StartsWith("ZirconBotInternalTests-", StringComparison.Ordinal) ||
                File.ReadAllText(Path.Combine(root, ".fixture")) != args[1]) throw new ArgumentException("Refusing non-fixture root.");
            Initialize(root); DirectLifecycle(); ProtocolLifecycle(); FailedSpawnResult(); HostLifecycle(); IndependentProcesses(args[2]);
            Console.WriteLine("PASS: " + checks + " real internal-session/lifecycle assertions. All data/terrain isolated."); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); foreach (string log in SEnvir.DisplayLogs) Console.Error.WriteLine(log); return 1; }
    }
}
