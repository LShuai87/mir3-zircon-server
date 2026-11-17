using System;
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
using Library;
using Library.MirDB;
using Library.SystemModels;
using MirDB;
using Server.Bots;
using Server.DBModels;
using Server.Envir;
using Server.Envir.Translations;
using Server.Models;

internal static class ProvisioningTests
{
    static int checks;
    static string root, marker, executable;
    static BotProvisionPolicy policy;
    static BotConfiguration config;
    static BotManagement management;
    static int hpId, mpId, magicId;
    static void Assert(bool pass, string text) { if (!pass) throw new Exception("FAIL: " + text); checks++; Console.WriteLine("ok " + text); }
    static string Id() { return Guid.NewGuid().ToString("N"); }
    static BotConfiguration Copy() { return Protocol.Json().Deserialize<BotConfiguration>(Protocol.Json().Serialize(config)); }
    static Response Manage(string operation, BotConfiguration c = null, string instance = null, string requestId = null, string digest = null)
    { return management.Execute(new Request { Operation = operation, Configuration = c, ConfigurationDigest = digest, InstanceKey = instance, ProvisioningRequestId = requestId }, true); }
    static string Activate(BotConfiguration c)
    {
        var preflight = Manage("Preflight", c); Assert(preflight.Code == Codes.Ok, "server preflight accepts " + c.Version + ": " + preflight.Message);
        var activated = Manage("ActivateConfiguration", c, digest: preflight.ConfigurationDigest);
        Assert(activated.Code == Codes.Ok && activated.ConfigurationDigest == preflight.ConfigurationDigest, "both sides agree on accepted digest " + c.Version + ": " + activated.Message);
        config = c; return activated.ConfigurationDigest;
    }
    static BotBindingView Provision(string key, string digest)
    {
        var i = config.Instances.Single(x => x.Key == key);
        var result = Manage("Provision", instance: key, requestId: i.ProvisioningRequestId, digest: digest);
        Assert(result.Code == Codes.Ok && result.Binding?.ProvisionState == "Ready", "provision Ready " + key + ": " + result.Message);
        return result.Binding;
    }
    static CharacterInfo Character(long id) { return SEnvir.CharacterInfoList.Binding.Single(x => x.Index == id); }
    static Session Session { get { return (Session)typeof(SEnvir).GetField("Session", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null); } }
    static void BindSession(Session session)
    {
        var get = typeof(Session).GetMethods().Single(m => m.Name == "GetCollection" && m.IsGenericMethodDefinition);
        foreach (var field in typeof(SEnvir).GetFields(BindingFlags.Static | BindingFlags.Public))
            if (field.FieldType.IsGenericType && field.FieldType.GetGenericTypeDefinition() == typeof(DBCollection<>))
                field.SetValue(null, get.MakeGenericMethod(field.FieldType.GetGenericArguments()).Invoke(session, null));
        typeof(SEnvir).GetField("Session", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, session);
    }
    static void Load()
    {
        BindSession(new Session(SessionMode.Both, Path.Combine(root, "Database") + Path.DirectorySeparatorChar, Path.Combine(root, "Backup") + Path.DirectorySeparatorChar) { BackUp = true });
        SEnvir.Now = SEnvir.CharacterInfoList.Binding.Select(c => c.LastLogin).Append(DateTime.UtcNow).Max().AddSeconds(1); SEnvir.Random = new Random(13); Config.BotServiceId = "fixture"; Config.MaxLevel = 10;
        Config.AllowStartGame = true; Config.RelogDelay = TimeSpan.Zero;
        ConfigReader.ConfigObjects[typeof(EnglishMessages)] = new EnglishMessages();
        Config.MapPath = Path.Combine(root, "Map") + Path.DirectorySeparatorChar;
        SEnvir.Maps.Clear();
        foreach (var info in SEnvir.MapInfoList.Binding) { var map = new Map(info); map.Load(); SEnvir.Maps.Add(info, map); }
        foreach (var region in SEnvir.MapRegionList.Binding) region.CreatePoints(SEnvir.Maps[region.Map].Width);
        foreach (var safe in SEnvir.SafeZoneInfoList.Binding) safe.ValidBindPoints.Add(new Point(4, 4));
        SEnvir.Rankings = new System.Collections.Generic.LinkedList<CharacterInfo>(SEnvir.CharacterInfoList.Binding);
        SEnvir.TopRankings = new System.Collections.Generic.HashSet<CharacterInfo>();
        BotIdentity.ReconcileLoaded();
    }
    static void Setup()
    {
        InternalSessionTests.Initialize(root); Session.BackUp = true;
        var hp = SEnvir.ItemInfoList.CreateNewObject(); hp.ItemName = "FixtureHP"; hp.ItemType = ItemType.Consumable; hp.Shape = 0; hp.StackSize = 50; hp.CanAutoPot = true;
        var stat = Session.GetCollection<ItemInfoStat>().CreateNewObject(); stat.Item = hp; stat.Stat = Stat.Health; stat.Amount = 50; hp.StatsChanged();
        var mp = SEnvir.ItemInfoList.CreateNewObject(); mp.ItemName = "FixtureMP"; mp.ItemType = ItemType.Consumable; mp.Shape = 0; mp.StackSize = 50; mp.CanAutoPot = true;
        stat = Session.GetCollection<ItemInfoStat>().CreateNewObject(); stat.Item = mp; stat.Stat = Stat.Mana; stat.Amount = 30; mp.StatsChanged();
        var magic = SEnvir.MagicInfoList.CreateNewObject(); magic.Name = "FixtureSlaying"; magic.Class = MirClass.Warrior; magic.Magic = MagicType.Slaying; magic.NeedLevel1 = 1; magic.NeedLevel2 = 7; magic.NeedLevel3 = 9;
        hpId = hp.Index; mpId = mp.Index; magicId = magic.Index;
        var mapInfo = SEnvir.MapInfoList.Binding.First(); var bind = SEnvir.SafeZoneInfoList.Binding.First();
        config = new BotConfiguration { Version = "a2-v1", Profiles = new[] { new BotProfile { Key = "warrior", SeedRevision = "seed-1", Class = 0, Gender = 0,
            Level = 10, Gold = 250, MapId = mapInfo.Index, BindId = bind.Index, X = 8, Y = 10,
            Items = new[] { new ItemSeed { ItemId = hpId, Count = 5, Slot = 0 }, new ItemSeed { ItemId = mpId, Count = 5, Slot = 1 } },
            Magics = new[] { new MagicSeed { MagicId = magicId, Level = 0 } },
            Potions = new[] { new PotionSetting { Kind = "HP", Slot = 0, ItemId = hpId, Threshold = 800 }, new PotionSetting { Kind = "MP", Slot = 1, ItemId = mpId, Threshold = 70 } } } },
            Plans = new[] { new BotPlan { Key = "manual", Capabilities = new[] { "Inspect", "Spawn", "Despawn" } } },
            Instances = new[] { "alpha", "beta", "failed", "iofailed", "processbot", "crashbot" }.Select(k => new BotInstance { Key = k, Name = "Fixture" + k, ProfileKey = "warrior", PlanKey = "manual", ProvisioningRequestId = Id() }).ToArray() };
        policy = new BotProvisionPolicy { AllowCreation = true, ServiceId = "fixture", MaxBots = 8, MaxLevel = 10, MaxGold = 500, MaxSeedQuantity = 20,
            MaxPotionThreshold = 1000, ItemIds = new[] { hpId, mpId }, MagicIds = new[] { magicId }, MapIds = new[] { mapInfo.Index }, BindIds = new[] { bind.Index } };
        management = new BotManagement(policy, SEnvir.BotCheckpoint);
    }
    static void Rejected(Action<BotConfiguration> change, string description)
    { var candidate = Copy(); candidate.Version = "bad-" + checks; change(candidate); Assert(Manage("Preflight", candidate).Code == Codes.Invalid, description); }
    static void ValidationAndCreation()
    {
        int accounts = SEnvir.AccountInfoList.Count, characters = SEnvir.CharacterInfoList.Count;
        Rejected(c => c.Profiles[0].Gold = long.MaxValue, "local gold cap rejects remote inflation");
        Rejected(c => c.Profiles[0].Level = 11, "local/server level limit enforced");
        Rejected(c => c.Profiles[0].Items[0].Count = long.MaxValue, "oversized seed rejected without overflow");
        Rejected(c => c.Profiles[0].Items[0].Slot = Globals.EquipmentOffSet, "unimplemented direct equipment slots rejected");
        Rejected(c => c.Profiles[0].Items[1].Slot = 0, "duplicate item slots rejected structurally");
        Rejected(c => c.Profiles[0].Items[0].ItemId = 9999, "missing/unpermitted real item reference rejected");
        Rejected(c => c.Profiles[0].MapId = 9999, "missing map rejected");
        Rejected(c => c.Profiles[0].X = 1000000, "invalid terrain cell rejected");
        Rejected(c => c.Profiles[0].BindId = 9999, "missing bind reference rejected");
        Rejected(c => c.Profiles[0].Magics[0].MagicId = 9999, "missing magic rejected");
        Rejected(c => c.Profiles[0].Class = 1, "wrong class/missing base stats rejected");
        Rejected(c => { c.Profiles[0].Level = 1; c.Profiles[0].Magics[0].Level = 2; }, "magic required level is checked against real data");
    }
    static void FullAcceptance()
    {
        // Shared structural validation is executed by the standalone service as well as the server.
        Rejected(c => c.Plans[0].Capabilities = new[] { "Hunt" }, "unimplemented gameplay capability rejected");
        Rejected(c => c.Plans[0].RouteMapIds = new[] { 1 }, "route execution remains gated to B");
        Rejected(c => c.Plans[0].MaximumPrice = long.MaxValue, "market price config rejected before economic executor exists");
        Rejected(c => c.Plans[0].Quantity = -1, "invalid market quantity rejected");
        Rejected(c => c.Profiles[0].Potions[0].Threshold = 1001, "absolute potion threshold obeys local cap");
        Rejected(c => c.Profiles[0].Potions[1].Slot = 0, "duplicate potion slots rejected");
        Rejected(c => c.Profiles[0].Potions[0].ItemId = mpId, "HP link must refer to a real HP potion");
        Rejected(c => c.Instances[1].ProvisioningRequestId = c.Instances[0].ProvisioningRequestId, "stable provisioning IDs unique across instances");
        var digest = Activate(config);
        var saving = typeof(SEnvir).GetProperty("Saving"); int receiptCount = SEnvir.BotCharacterInfoList.Count;
        saving.SetValue(null, true);
        try
        {
            var pending = config.Instances.First();
            Assert(!SEnvir.BotCheckpoint() && Manage("Provision", instance: pending.Key, requestId: pending.ProvisioningRequestId, digest: digest).Code == Codes.Busy &&
                SEnvir.BotCharacterInfoList.Count == receiptCount, "occupied save worker rejects checkpoint/provision before reservation");
            Assert(Manage("ActivateConfiguration", config, digest: digest).Code == Codes.Busy, "configuration activation cannot overlap background commit");
        }
        finally { saving.SetValue(null, false); }
        var missing = SEnvir.CharacterInfoList.Binding.First(c => c.Account.ControlMode == AccountControlMode.SystemBot);
        var old = BotIdentity.Binding(missing.Index); old.Character = null;
        Assert(!new BotWorld().CanControl(missing.Index), "SystemBot without a binding cannot enter internal world"); old.Character = missing;
        Assert(!management.CanControl(missing.Index), "unlisted persistent SystemBot cannot be controlled");
        int accountCount = SEnvir.AccountInfoList.Count, itemCount = SEnvir.UserItemList.Count;
        var alpha = Provision("alpha", digest); var beta = Provision("beta", digest);
        var a = Character(alpha.CharacterId); var b = Character(beta.CharacterId);
        Assert(a.Account != b.Account && a.Items.All(x => x.Character == a) && !a.Items.Intersect(b.Items).Any(), "instances own independent ordinary accounts/items");
        Assert(a.Level == 10 && a.Account.Gold == 250 && a.Magics.Count == 1 && a.AutoPotionLinks.Count == 2, "finite seed includes level/gold/magic and separate HP/MP links");
        Assert(SEnvir.AccountInfoList.Count == accountCount + 2 && SEnvir.UserItemList.Count == itemCount + 4, "creation allocates only explicitly permitted assets");
        var stableRequest = config.Instances.Single(i => i.Key == "alpha").ProvisioningRequestId;
        Assert(Manage("Provision", instance: "alpha", requestId: stableRequest, digest: digest).Binding.CharacterId == a.Index && SEnvir.AccountInfoList.Count == accountCount + 2,
            "discarded create response plus same-ID retry returns receipt without another account");
        Assert(Manage("Provision", instance: "beta", requestId: stableRequest, digest: digest).Code == Codes.Conflict, "same provisioning ID cannot change instance payload");
        Assert(Manage("Provision", instance: "alpha", requestId: stableRequest, digest: "changed").Code == Codes.Conflict, "same provisioning ID cannot change accepted config digest");
        Assert(Manage("Provision", instance: "alpha", requestId: Id(), digest: digest).Code == Codes.Forbidden, "new request cannot repeat an accepted instance seed");
        var disabled = new BotProvisionPolicy { ServiceId = "fixture", MapIds = policy.MapIds, BindIds = policy.BindIds, ItemIds = policy.ItemIds, MagicIds = policy.MagicIds };
        var denied = new BotManagement(disabled, SEnvir.BotCheckpoint);
        var candidate = Copy(); var preflight = denied.Execute(new Request { Operation = "Preflight", Configuration = candidate }, true);
        Assert(preflight.Code == Codes.Ok, "creation-disabled local policy can still validate lifecycle configuration");
        denied.Execute(new Request { Operation = "ActivateConfiguration", Configuration = candidate, ConfigurationDigest = preflight.ConfigurationDigest }, true);
        var failed = config.Instances.Single(i => i.Key == "failed");
        Assert(denied.Execute(new Request { Operation = "Provision", InstanceKey = failed.Key, ProvisioningRequestId = failed.ProvisioningRequestId, ConfigurationDigest = digest }, true).Code == Codes.Forbidden,
            "local creation switch cannot be enabled remotely");
        var duplicate = SEnvir.BotCharacterInfoList.CreateNewObject(); duplicate.Character = a;
        Assert(!new BotWorld().CanControl(a.Index), "duplicate persistent binding blocks world admission"); duplicate.Delete();
        var binding = BotIdentity.Binding(a.Index); string service = binding.ServiceId; binding.ServiceId = "other";
        Assert(!new BotWorld().CanControl(a.Index), "service permission mismatch blocks admission"); binding.ServiceId = service;
        var extra = SEnvir.CharacterInfoList.CreateNewObject(); extra.Account = a.Account;
        Assert(!new BotWorld().CanControl(a.Index), "multiple characters on one system account are quarantined from admission"); extra.Delete();
        var world = new BotWorld(); Assert(world.Spawn(a.Index), "provisioned ordinary player spawns via A1 internal session");
        Assert(a.Player.AutoPotions.Count == 2 && a.Player.AutoPotions.Select(x => x.Slot).Distinct().Count() == 2, "potion links exist before PlayerObject construction");
        var hp = a.Items.Single(x => x.Info.Index == hpId); var mp = a.Items.Single(x => x.Info.Index == mpId);
        a.Player.CurrentHP = 700; a.Player.CurrentMP = 100; a.Player.ProcessAutoPotion();
        Assert(hp.Count == 4 && a.Player.CurrentHP > 700, "ordinary auto-potion consumes HP seed and heals");
        SEnvir.Now = SEnvir.Now.AddSeconds(3); a.Player.CurrentHP = 1000; a.Player.CurrentMP = 50; a.Player.ProcessAutoPotion();
        Assert(mp.Count == 4 && a.Player.CurrentMP > 50, "ordinary auto-potion consumes MP seed independently");
        world.Shutdown();
        int potion0 = a.AutoPotionLinks.Single(x => x.Slot == 0).Index; int potion1 = a.AutoPotionLinks.Single(x => x.Slot == 1).Index;
        Assert(world.Spawn(a.Index) && hp.Count == 4 && a.AutoPotionLinks.Count == 2 && a.Account.Gold == 250, "relogin does not issue assets or potion links again");
        a.Player.CurrentHP = 0; world.Shutdown();
        Assert(world.Spawn(a.Index) && a.Player.CurrentHP > 0 && a.Items.Count == 2 && a.Account.Gold == 250 && a.AutoPotionLinks.Count == 2,
            "ordinary town revival does not repeat provisioning"); world.Shutdown();
        var reloaded = Copy(); reloaded.Version = "a2-v2"; reloaded.Profiles[0].Potions[0].Threshold = 750;
        string originalDigest = digest; string originalReceipt = binding.ProvisionDigest;
        digest = Activate(reloaded);
        Assert(a.AutoPotionLinks.Single(x => x.Slot == 0).Index == potion0 && a.AutoPotionLinks.Single(x => x.Slot == 1).Index == potion1 && a.AutoPotionLinks[0].Health == 750,
            "config reload updates existing potion thresholds without duplicate records");
        Assert(hp.Count == 4 && mp.Count == 4 && a.Account.Gold == 250 && a.Magics.Count == 1, "config activation never replenishes consumed assets");
        var replayed = Manage("Provision", instance: "alpha", requestId: stableRequest, digest: digest);
        Assert(replayed.Code == Codes.Ok && replayed.Binding.CharacterId == a.Index && binding.ProvisionDigest == originalReceipt &&
            a.Items.Count == 2 && hp.Count == 4 && mp.Count == 4 && a.Account.Gold == 250 && a.Magics.Count == 1 && a.AutoPotionLinks.Count == 2,
            "current configuration reconciles the original receipt without changing it or issuing assets");
        Assert(Manage("Provision", instance: "alpha", requestId: stableRequest, digest: originalDigest).Code == Codes.Ok,
            "original creation payload remains replayable after configuration reload");
        Assert(Manage("Provision", instance: "beta", requestId: stableRequest, digest: digest).Code == Codes.Conflict &&
            Manage("Provision", instance: "alpha", requestId: stableRequest, digest: "unknown").Code == Codes.Conflict,
            "reloaded configuration does not authorize another instance or unknown digest");
        Rejected(x => x.Instances.Single(i => i.Key == "alpha").ProvisioningRequestId = Id(), "reload cannot replace the stable creation request");
        Rejected(x => x.Instances.Single(i => i.Key == "alpha").Name = "ChangedAlpha", "reload cannot replace the creation name");
        Rejected(x => x.Profiles[0].Gold = 251, "existing seed is immutable even within local caps");
        var conflicting = Copy(); conflicting.Profiles[0].Potions[0].Threshold = 740;
        Assert(Manage("Preflight", conflicting).Code == Codes.Invalid && management.CanControl(a.Index), "reused version with different digest rejected; old version stays active");
        var changedLinks = Copy(); changedLinks.Version = "a2-bad-links"; changedLinks.Profiles[0].Potions = new[] { changedLinks.Profiles[0].Potions[0] };
        var changedDigest = Manage("Preflight", changedLinks).ConfigurationDigest;
        Assert(Manage("ActivateConfiguration", changedLinks, digest: changedDigest).Code == Codes.Invalid && a.AutoPotionLinks.Count == 2 && management.CanControl(a.Index), "invalid potion layout rollback preserves accepted configuration");
        int saves = 0;
        var broken = new BotManagement(policy, () => { saves++; if (saves == 2) throw new IOException("injected final commit failure"); return SEnvir.BotCheckpoint(); });
        var activate = broken.Execute(new Request { Operation = "ActivateConfiguration", Configuration = config, ConfigurationDigest = digest }, true);
        Assert(activate.Code == Codes.Ok, "interruption fixture activates valid configuration"); saves = 0;
        var interrupted = broken.Execute(new Request { Operation = "Provision", InstanceKey = failed.Key, ProvisioningRequestId = failed.ProvisioningRequestId, ConfigurationDigest = digest }, true);
        Assert(interrupted.Code == Codes.NeedsObservation && interrupted.Binding.ProvisionState == "NeedsReview", "failed final checkpoint isolates seeded partial instance");
        int after = SEnvir.UserItemList.Count;
        interrupted = broken.Execute(new Request { Operation = "Provision", InstanceKey = failed.Key, ProvisioningRequestId = failed.ProvisioningRequestId, ConfigurationDigest = digest }, true);
        Assert(interrupted.Code == Codes.Ok && interrupted.Binding.ProvisionState == "NeedsReview" && SEnvir.UserItemList.Count == after && !new BotWorld().CanControl(interrupted.Binding.CharacterId), "NeedsReview retry never runs seed again or permits spawn");
        Assert(SEnvir.BotCheckpoint(), "normal checkpoint persists completed and quarantined records");
    }
    static void PersistenceRecovery()
    {
        // Fail inside the real commit, after Save(false) has captured every collection.
        string blocker = Path.Combine(root, "Database", "Users.db.TMP");
        var previous = Copy(); string previousDigest = BotCoordinator.Digest(previous);
        var candidate = Copy(); candidate.Version = "a2-io-rejected"; candidate.Profiles[0].Potions[0].Threshold = 740;
        var preflight = Manage("Preflight", candidate);
        Assert(preflight.Code == Codes.Ok, "I/O rollback candidate passes preflight");
        var human = SEnvir.CharacterInfoList.Binding.First(c => c.Account.ControlMode != AccountControlMode.SystemBot);
        int humanId = human.Index; long humanGold = human.Account.Gold;
        var deleted = SEnvir.UserItemList.CreateNewObject(); deleted.Character = human;
        deleted.Info = SEnvir.ItemInfoList.Binding.Single(i => i.Index == hpId); deleted.Slot = 11; deleted.Count = 1;
        int deletedId = deleted.Index;
        Response rejected;
        Directory.CreateDirectory(blocker);
        try { rejected = Manage("ActivateConfiguration", candidate, digest: preflight.ConfigurationDigest); }
        finally { Directory.Delete(blocker); }
        var alpha = SEnvir.BotCharacterInfoList.Binding.Single(b => b.InstanceKey == "alpha");
        Assert(rejected.Code == Codes.Invalid && !SEnvir.Saving && alpha.ConfigurationVersion == previous.Version &&
            alpha.Character.AutoPotionLinks.Single(l => l.Slot == 0).Health == 750 && management.CanControl(alpha.Character.Index),
            "real commit failure rolls back configuration and releases the save guard");
        // Consume and mutate ordinary player data after failure to detect stale whole-database snapshots.
        human.Account.Gold = humanGold + 7;
        var added = SEnvir.UserItemList.CreateNewObject(); added.Character = human;
        added.Info = SEnvir.ItemInfoList.Binding.Single(i => i.Index == hpId); added.Slot = 10; added.Count = 2;
        int addedId = added.Index;
        deleted.Delete();
        Assert(SEnvir.BotCheckpoint(), "checkpoint recovers after real commit failure");
        Load(); management = new BotManagement(policy, SEnvir.BotCheckpoint);
        alpha = SEnvir.BotCharacterInfoList.Binding.Single(b => b.InstanceKey == "alpha");
        Assert(alpha.ConfigurationVersion == previous.Version && alpha.ConfigurationDigest == previousDigest &&
            alpha.Character.AutoPotionLinks.Single(l => l.Slot == 0).Health == 750,
            "recovery reload retains accepted configuration instead of rejected snapshot");
        human = Character(humanId);
        Assert(human.Account.Gold == humanGold + 7 && human.Items.Any(i => i.Index == addedId && i.Count == 2) &&
            !SEnvir.UserItemList.Binding.Any(i => i.Index == deletedId), "recovery saves latest ordinary player values and collection membership");
        string digest = Activate(previous);
        // Fail after GetSaveData consumed the snapshots, while backing up the existing user file.
        using (var locked = new FileStream(Path.Combine(root, "Database", "Users.db"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var paused = management.Execute(new Request { Operation = "Pause", CharacterId = alpha.Character.Index }, true);
            Assert(paused.Code == Codes.Invalid && !alpha.Paused && !SEnvir.Saving, "backup I/O failure rolls back remote pause after snapshots were consumed");
        }
        Assert(SEnvir.BotCheckpoint(), "checkpoint recovers after partial commit and backup failure");
        Load(); management = new BotManagement(policy, SEnvir.BotCheckpoint);
        alpha = SEnvir.BotCharacterInfoList.Binding.Single(b => b.InstanceKey == "alpha");
        Assert(!alpha.Paused && alpha.ConfigurationVersion == previous.Version, "partial commit recovery preserves rolled-back pause after reload");
        // A failed final seed checkpoint must remain quarantined after a later save and restart.
        int saves = 0;
        management = new BotManagement(policy, () => { if (++saves == 2) Directory.CreateDirectory(blocker); return SEnvir.BotCheckpoint(); });
        digest = Activate(config); saves = 0;
        var instance = config.Instances.Single(i => i.Key == "iofailed");
        Response failed;
        try { failed = Manage("Provision", instance: instance.Key, requestId: instance.ProvisioningRequestId, digest: digest); }
        finally { if (Directory.Exists(blocker)) Directory.Delete(blocker); }
        Assert(failed.Code == Codes.NeedsObservation && failed.Binding.ProvisionState == "NeedsReview" && !SEnvir.Saving,
            "real final commit failure reports quarantined seed");
        int accounts = SEnvir.AccountInfoList.Count, items = SEnvir.UserItemList.Count;
        Assert(SEnvir.BotCheckpoint(), "recovery persists quarantine after failed final commit");
        Load(); management = new BotManagement(policy, SEnvir.BotCheckpoint);
        var binding = SEnvir.BotCharacterInfoList.Binding.Single(b => b.InstanceKey == instance.Key);
        Assert(binding.ProvisionState == BotProvisionState.NeedsReview && !BotIdentity.Controllable(binding.Character.Index, "fixture") &&
            !new BotWorld().Spawn(binding.Character.Index), "failed seed stays NeedsReview and cannot spawn after recovery reload");
        digest = Activate(config);
        var retried = Manage("Provision", instance: instance.Key, requestId: instance.ProvisioningRequestId, digest: digest);
        Assert(retried.Code == Codes.Ok && retried.Binding.ProvisionState == "NeedsReview" &&
            SEnvir.AccountInfoList.Count == accounts && SEnvir.UserItemList.Count == items, "quarantined I/O failure retry returns receipt without reseeding");
    }
    static Request Register() { return new Request { Operation = "Register", ServiceId = "fixture", ProcessInstanceId = Id(), RegistrationRequestId = Id() }; }
    static Request Owned(Request reg, Response active, string operation, long id = 0)
    { return new Request { Operation = operation, ServiceId = "fixture", ProcessInstanceId = reg.ProcessInstanceId, ServerRunId = active.ServerRunId, ServiceSessionId = active.ServiceSessionId, CharacterId = id }; }
    static Request Command(Request reg, Response active, LeaseView lease, string action)
    { var r = Owned(reg, active, "Command", lease.CharacterId); r.Generation = lease.Generation; r.FencingToken = lease.FencingToken; r.CommandSeq = 1; r.CommandId = Protocol.CommandId(lease.FencingToken, 1); r.Action = action; return r; }
    static void FencingAndRestart()
    {
        Load(); management = new BotManagement(policy, SEnvir.BotCheckpoint);
        var a = SEnvir.BotCharacterInfoList.Binding.Single(x => x.InstanceKey == "alpha").Character;
        Assert(a.Account.ControlMode == AccountControlMode.SystemBot && a.Account.Connection == null && a.Player == null && a.BotBindings.Count == 1, "MirDB reload restores binding associations without runtime session");
        Assert(a.Items.Single(x => x.Info.Index == hpId).Count == 4 && a.Account.Gold == 250 && a.AutoPotionLinks.Count == 2 && a.Magics.Count == 1, "reload restores consumed inventory/gold/magic/links without reseeding");
        Assert(!management.CanControl(a.Index), "restart requires accepted configuration and a new lease");
        string digest = Activate(config);
        var replayed = Manage("Provision", instance: "alpha", requestId: config.Instances.Single(i => i.Key == "alpha").ProvisioningRequestId, digest: digest);
        Assert(replayed.Code == Codes.Ok && replayed.Binding.CharacterId == a.Index && a.Items.Count == 2 && a.Account.Gold == 250,
            "configuration-based receipt reconciliation survives a real restart");
        long now = 0; var world = new BotWorld(); var coordinator = new BotCoordinator("fixture", () => now, world, new BotLimits(), management); coordinator.Ready();
        var reg = Register(); var active = coordinator.Execute(reg); var lease = coordinator.Execute(Owned(reg, active, "Acquire", a.Index)).Lease;
        Assert(lease != null, "reloaded identity acquires fresh lease: " + BotIdentity.Problem(BotIdentity.Binding(a.Index), "fixture"));
        var spawned = coordinator.Execute(Command(reg, active, lease, "Spawn"));
        Assert(spawned.Results[0].State == "Succeeded", "reloaded identity spawns: " + Protocol.Json().Serialize(spawned) + " logs=" + string.Join(";", SEnvir.DisplayLogs));
        a.Player.CombatTime = SEnvir.Now;
        var pause = coordinator.Execute(Owned(reg, active, "Pause", a.Index));
        Assert(pause.Code == Codes.Ok && pause.Binding.Paused && pause.Binding.WorldState == "Closing" && a.Player != null, "remote pause fences old control and honors combat cleanup");
        Assert(coordinator.Execute(Command(reg, active, lease, "Spawn")).Code == Codes.LeaseExpired, "paused controller cannot replay old command");
        var activateRequest = Owned(reg, active, "ActivateConfiguration"); activateRequest.Configuration = config; activateRequest.ConfigurationDigest = digest;
        Assert(coordinator.Execute(activateRequest).Code == Codes.Busy, "configuration switch waits for leases and real cleanup");
        Assert(coordinator.Execute(Owned(reg, active, "Resume", a.Index)).Code == Codes.Ok && a.Player != null, "resume changes management state without bypassing closing entity");
        Assert(coordinator.Execute(Owned(reg, active, "Acquire", a.Index)).Code != Codes.Ok, "no replacement controller while old entity is Closing");
        SEnvir.Now = SEnvir.Now.AddSeconds(11); coordinator.Tick();
        var fresh = coordinator.Execute(Owned(reg, active, "Acquire", a.Index)).Lease;
        Assert(a.Player == null && fresh != null && fresh.FencingToken != lease.FencingToken && fresh.Generation > lease.Generation, "safe cleanup permits fresh generation with no double control");
        Assert(coordinator.Execute(Command(reg, active, lease, "Spawn")).Code == Codes.LeaseExpired, "resume cannot revive stale fencing token");
        coordinator.BeginDrain(); world.Shutdown(); coordinator.Tick();
        var restarted = new BotCoordinator("fixture", () => now, new BotWorld(), new BotLimits(), management); restarted.Ready();
        Assert(restarted.ServerRunId != coordinator.ServerRunId && restarted.Execute(Command(reg, active, fresh, "Spawn")).Code == Codes.SessionExpired, "new server run rejects previous runtime session and commands"); restarted.Drain();
        Config.BotGatewayEnabled = true; Config.BotServiceId = "fixture"; Config.BotProvisionPolicyPath = Path.Combine(root, "policy.json");
        File.WriteAllText(Config.BotProvisionPolicyPath, Protocol.Json().Serialize(policy));
        Config.BotGatewayPrefix = Endpoint(); Config.BotTokenEnvironment = "ZIRCON_A2_FIXTURE_TOKEN"; Environment.SetEnvironmentVariable(Config.BotTokenEnvironment, new string('q', 40));
        BotHost.Start();
        var host = (BotCoordinator)typeof(BotHost).GetField("coordinator", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        reg = Register(); active = host.Execute(reg); activateRequest = Owned(reg, active, "ActivateConfiguration"); activateRequest.Configuration = config; activateRequest.ConfigurationDigest = digest;
        Assert(host.Execute(activateRequest).Code == Codes.Ok, "production BotHost accepts matching persistent configuration");
        fresh = host.Execute(Owned(reg, active, "Acquire", a.Index)).Lease; host.Execute(Command(reg, active, fresh, "Spawn"));
        Assert(BotHost.PostLocal("Revoke", a.Index, host.ServerRunId), "local UI publishes bounded request without touching world"); BotHost.Pump();
        Assert(!BotIdentity.Binding(a.Index).Enabled && host.Execute(Command(reg, active, fresh, "Spawn")).Code == Codes.LeaseExpired, "local revoke disables identity and fences remote commands");
        Assert(host.Execute(Owned(reg, active, "Resume", a.Index)).Code == Codes.Forbidden, "remote resume cannot undo local authorization revocation");
        Assert(BotHost.PostLocal("Enable", a.Index, "old-run"), "stale local request can be queued for game-thread validation"); BotHost.Pump();
        Assert(!BotIdentity.Binding(a.Index).Enabled, "stale local run cannot enable identity");
        BotHost.PostLocal("Enable", a.Index, host.ServerRunId); BotHost.PostLocal("Resume", a.Index, host.ServerRunId); BotHost.Pump();
        Assert(BotIdentity.Binding(a.Index).Enabled && !BotIdentity.Binding(a.Index).Paused && a.Player == null, "local enable/resume never automatically spawns entity");
        Assert(BotHost.SnapshotJson != null && !BotHost.SnapshotJson.Contains(new string('q', 40)), "UI snapshot contains operational state without credential");
        BotHost.BeginDrain();
        typeof(SEnvir).GetMethod("Save", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
        Until(() => { }, () => !SEnvir.Saving, "ordinary background MirDB commit finishes before final cleanup");
        BotHost.Stop(); Assert(SEnvir.BotCheckpoint(), "final cleanup is checkpointed after BotHost stops");
    }
    static string Endpoint()
    { var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); int port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return "http://127.0.0.1:" + port + "/bot/v1/"; }
    sealed class Service : IDisposable
    {
        internal readonly Process Process; readonly ConcurrentQueue<string> output = new ConcurrentQueue<string>();
        internal Service(string arguments = "", bool fixture = false)
        {
            Process = new Process { StartInfo = new ProcessStartInfo(fixture ? Assembly.GetExecutingAssembly().Location : executable, arguments) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true } };
            Process.OutputDataReceived += (s, e) => { if (e.Data != null) output.Enqueue(e.Data); }; Process.ErrorDataReceived += (s, e) => { if (e.Data != null) output.Enqueue(e.Data); };
            Process.Start(); Process.BeginOutputReadLine(); Process.BeginErrorReadLine();
        }
        internal bool Has(string text) { return output.Any(s => s.Contains(text)); }
        internal int Count(string text) { return output.Count(s => s.Contains(text)); }
        internal void Send(string text) { Process.StandardInput.WriteLine(text); Process.StandardInput.Flush(); }
        public void Dispose() { if (!Process.HasExited) { Process.Kill(); Process.WaitForExit(3000); } Process.Dispose(); }
        public override string ToString() { return string.Join(Environment.NewLine, output); }
    }
    static void Until(Action pump, Func<bool> done, string description, Service service = null)
    {
        var clock = Stopwatch.StartNew(); while (!done() && clock.ElapsedMilliseconds < 20000) { pump(); Thread.Sleep(10); }
        if (!done()) throw new Exception("Timeout: " + description + Environment.NewLine + service); Assert(true, description);
    }
    static void ProcessesAndCrash()
    {
        string endpoint = Endpoint(); string token = new string('q', 40);
        File.WriteAllText(executable + ".config", "<configuration><appSettings><add key=\"Endpoint\" value=\"" + endpoint + "\"/><add key=\"ServiceId\" value=\"fixture\"/><add key=\"TokenEnvironment\" value=\"ZIRCON_A2_FIXTURE_TOKEN\"/></appSettings></configuration>");
        string configPath = Path.Combine(root, "bots.json"); File.WriteAllText(configPath, Protocol.Json().Serialize(config));
        var clock = Stopwatch.StartNew(); var world = new BotWorld(); var manager = new BotManagement(policy, SEnvir.BotCheckpoint);
        var limits = new BotLimits(); var coordinator = new BotCoordinator("fixture", () => clock.ElapsedMilliseconds, world, limits, manager); coordinator.Ready();
        using (var service = new Service())
        {
            Until(() => { }, () => service.Has("NotConnected"), "standalone service can start before game gateway", service);
            using (var gateway = new BotGateway(endpoint, token, "fixture", coordinator, limits, clock))
            {
                gateway.Start(); Action pump = () => { SEnvir.Now = DateTime.UtcNow; gateway.Pump(); };
                Until(pump, () => service.Has("Registered:"), "service reconnects after gateway starts", service);
                service.Send("reload " + configPath);
                Until(pump, () => service.Has("Configuration active:"), "actual BotService preflight and activation commands complete", service);
                service.Send("provision processbot");
                Until(pump, () => SEnvir.BotCharacterInfoList.Binding.Any(x => x.InstanceKey == "processbot" && x.ProvisionState == BotProvisionState.Ready), "actual BotService provisions through HTTP on game thread", service);
                var b = SEnvir.BotCharacterInfoList.Binding.Single(x => x.InstanceKey == "processbot"); int count = SEnvir.AccountInfoList.Count;
                var next = Copy(); next.Version = "a2-http-reload"; next.Profiles[0].Potions[0].Threshold = 735;
                File.WriteAllText(configPath, Protocol.Json().Serialize(next)); service.Send("reload " + configPath);
                Until(pump, () => b.ConfigurationVersion == next.Version && service.Has("Configuration active: " + next.Version),
                    "actual BotService reloads thresholds after provisioning", service);
                config = next;
                int receipts = service.Count("Existing durable receipt; no assets issued.");
                service.Send("provision processbot");
                Until(pump, () => service.Count("Existing durable receipt; no assets issued.") > receipts,
                    "actual BotService reconciles original request using reloaded configuration", service);
                service.Send("acquire " + b.Character.Index); service.Send("spawn " + b.Character.Index);
                Until(pump, () => b.Character.Player != null, "actual BotService acquires and spawns created character", service);
                Assert(SEnvir.AccountInfoList.Count == count, "repeat console provisioning does not duplicate accounts");
                service.Send("pause " + b.Character.Index);
                Until(pump, () => b.Paused && b.Character.Player == null, "actual console pause fences and completes cleanup", service);
                service.Send("resume " + b.Character.Index);
                Until(pump, () => !b.Paused, "actual console resume leaves character offline", service);
                service.Send("quit"); Until(pump, () => service.Process.HasExited, "independent service gracefully unregisters", service);
                Assert(service.Process.ExitCode == 0 && coordinator.Status.ServiceState == "Expired" && b.Character.Player == null, "service stop leaves game host alive without owned player");
            }
        }
        coordinator.BeginDrain(); world.Shutdown(); coordinator.Tick(); SEnvir.BotCheckpoint();
        File.WriteAllText(Path.Combine(root, "policy.json"), Protocol.Json().Serialize(policy));
        int beforeAccounts = SEnvir.AccountInfoList.Count;
        using (var crash = new Service("\"" + root + "\" " + marker + " \"" + executable + "\" --crash", true))
        {
            Until(() => { }, () => crash.Process.HasExited, "crash worker terminates immediately after durable reservation", crash);
            Assert(crash.Process.ExitCode == 73, "crash fixture used abrupt process exit at committed Provisioning state: " + crash);
        }
        Load(); management = new BotManagement(policy, SEnvir.BotCheckpoint);
        var receipt = SEnvir.BotCharacterInfoList.Binding.Single(x => x.InstanceKey == "crashbot");
        Assert(receipt.ProvisionState == BotProvisionState.NeedsReview && receipt.Character == null && SEnvir.AccountInfoList.Count == beforeAccounts,
            "real process interruption reloads receipt as NeedsReview without allocating seed");
        int items = SEnvir.UserItemList.Count;
        var result = Manage("Provision", instance: "crashbot", requestId: receipt.ProvisioningRequestId, digest: BotCoordinator.Digest(config));
        Assert(result.Code == Codes.Ok && result.Binding.ProvisionState == "NeedsReview" && SEnvir.UserItemList.Count == items, "post-crash reconciliation reads durable receipt and never reissues assets");
        Assert(SEnvir.BotCheckpoint(), "quarantine state saved through ordinary MirDB checkpoint");
        Assert(Directory.EnumerateFiles(Path.Combine(root, "Backup"), "*.gz", SearchOption.AllDirectories).Any(), "checkpoint follows existing compressed user/system backup path");
        foreach (var entry in SEnvir.DisplayLogs.Where(s => s.Contains("Bot checkpoint:"))) Console.WriteLine("timing " + entry);
    }
    static void CorruptReload()
    {
        var alpha = SEnvir.BotCharacterInfoList.Binding.Single(b => b.InstanceKey == "alpha");
        var beta = SEnvir.BotCharacterInfoList.Binding.Single(b => b.InstanceKey == "beta");
        var process = SEnvir.BotCharacterInfoList.Binding.Single(b => b.InstanceKey == "processbot");
        var duplicate = SEnvir.BotCharacterInfoList.CreateNewObject(); duplicate.Character = alpha.Character; duplicate.ProvisionState = BotProvisionState.Ready;
        var dangling = SEnvir.BotCharacterInfoList.CreateNewObject(); dangling.ProvisionState = BotProvisionState.Ready;
        beta.ServiceId = "wrong-service";
        process.Character.AutoPotionLinks[0].LinkInfoIndex = int.MaxValue;
        int alphaId = alpha.Character.Index, betaId = beta.Character.Index, processId = process.Character.Index, danglingId = dangling.Index;
        Assert(SEnvir.BotCheckpoint(), "corrupted binding fixture saved through real MirDB"); Load();
        Assert(SEnvir.BotCharacterInfoList.Binding.Where(b => b.Character?.Index == alphaId).All(b => b.ProvisionState == BotProvisionState.NeedsReview), "duplicate bindings reload into quarantine");
        Assert(SEnvir.BotCharacterInfoList.Binding.Single(b => b.Index == danglingId).ProvisionState == BotProvisionState.NeedsReview, "dangling character reference reloads into quarantine");
        Assert(BotIdentity.Binding(betaId).ProvisionState == BotProvisionState.NeedsReview, "mismatched service authorization reloads into quarantine");
        Assert(BotIdentity.Binding(processId).ProvisionState == BotProvisionState.NeedsReview, "invalid persisted potion reference reloads into quarantine");
        var world = new BotWorld(); Assert(!world.Spawn(alphaId) && !world.Spawn(betaId) && !world.Spawn(processId), "quarantined identities never construct internal sessions");
    }
    static int CrashWorker()
    {
        Load(); config = Protocol.Json().Deserialize<BotConfiguration>(File.ReadAllText(Path.Combine(root, "bots.json")));
        policy = Protocol.Json().Deserialize<BotProvisionPolicy>(File.ReadAllText(Path.Combine(root, "policy.json")));
        bool crash = false;
        management = new BotManagement(policy, () => { bool saved = SEnvir.BotCheckpoint(); if (crash && saved) Environment.Exit(73); return saved; });
        string digest = Activate(config); crash = true;
        var instance = config.Instances.Single(x => x.Key == "crashbot");
        Manage("Provision", instance: instance.Key, requestId: instance.ProvisioningRequestId, digest: digest);
        return 74;
    }
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length < 3) throw new ArgumentException("Explicit fixture root, marker and service executable required.");
            root = Path.GetFullPath(args[0]); marker = args[1]; executable = args[2];
            if (!root.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root).StartsWith("ZirconBotProvisionTests-") ||
                File.ReadAllText(Path.Combine(root, ".fixture")) != marker) throw new ArgumentException("Refusing non-fixture data.");
            if (args.Length == 4 && args[3] == "--crash") return CrashWorker();
            Setup(); ValidationAndCreation(); FullAcceptance(); PersistenceRecovery(); FencingAndRestart(); ProcessesAndCrash(); CorruptReload();
            Console.WriteLine("PASS: " + checks + " A2 provisioning/persistence/management assertions; real isolated MirDB/world/HTTP/processes."); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); foreach (string entry in SEnvir.DisplayLogs) Console.Error.WriteLine(entry); return 1; }
    }
}
