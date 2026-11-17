using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using BotContracts;
using Library;
using Library.SystemModels;
using Server.DBModels;
using Server.Envir;
using Server.Models;

namespace Server.Bots
{
    internal static class BotIdentity
    {
        internal static string Problem(BotCharacterInfo b, string service)
        {
            if (b == null || b.Character == null || b.Character.Deleted || b.Character.Account == null ||
                b.Character.Account.ControlMode != AccountControlMode.SystemBot) return "Missing SystemBot character/account.";
            if (b.ServiceId != service || !BotConfiguration.Key(b.InstanceKey) || !BotConfiguration.Key(b.ProfileKey) || !BotConfiguration.Key(b.PlanKey) ||
                !BotConfiguration.Key(b.SeedRevision)) return "Invalid authorization/identity.";
            var c = b.Character;
            if (c.Account.Admin || c.Account.TempAdmin || c.Account.Characters.Count != 1 || !c.Account.Characters.Contains(c) ||
                SEnvir.BotCharacterInfoList.Binding.Count(x => x.Character == c || x.Character != null && x.Character.Account == c.Account) != 1 ||
                SEnvir.BotCharacterInfoList.Binding.Count(x => x.InstanceKey == b.InstanceKey && x.ServiceId == b.ServiceId) != 1 ||
                SEnvir.BotCharacterInfoList.Binding.Count(x => x.ProvisioningRequestId == b.ProvisioningRequestId) != 1) return "Duplicate or privileged identity.";
            Guid request;
            var caps = (b.Capabilities ?? "").Split(',');
            if (!Guid.TryParseExact(b.ProvisioningRequestId, "N", out request) || caps.Length == 0 ||
                caps.Any(x => !BotActions.All.Contains(x)) || caps.Distinct().Count() != caps.Length) return "Invalid receipt/capabilities.";
            if (!Enum.IsDefined(typeof(BotProvisionState), b.ProvisionState) || !Enum.IsDefined(typeof(MirClass), c.Class) || !Enum.IsDefined(typeof(MirGender), c.Gender) ||
                c.Level < 1 || c.Items.Any(i => i.Info == null || i.Count < 1) ||
                c.Magics.Any(m => m.Info == null || m.Level < 0 || m.Level > 3) ||
                c.Magics.Select(m => m.Info.Magic).Distinct().Count() != c.Magics.Count ||
                c.AutoPotionLinks.Count > 2 || c.AutoPotionLinks.Select(p => p.Slot).Distinct().Count() != c.AutoPotionLinks.Count)
                return "Invalid character/assets/links.";
            foreach (var link in c.AutoPotionLinks)
            {
                var item = SEnvir.ItemInfoList.Binding.SingleOrDefault(i => i.Index == link.LinkInfoIndex);
                if (link.Slot < 0 || link.Slot > 7 || link.Health < 0 || link.Mana < 0 || (link.Health > 0) == (link.Mana > 0) ||
                    item == null || !item.CanAutoPot || item.ItemType != ItemType.Consumable || item.Shape != 0 ||
                    item.Stats[link.Health > 0 ? Stat.Health : Stat.Mana] <= 0) return "Invalid persistent potion reference.";
            }
            return null;
        }
        internal static BotCharacterInfo Binding(long id)
        {
            var matches = SEnvir.BotCharacterInfoList?.Binding.Where(x => x.Character?.Index == id).ToArray();
            return matches != null && matches.Length == 1 ? matches[0] : null;
        }
        internal static bool Controllable(long id, string service)
        {
            var b = Binding(id);
            return b != null && b.Enabled && !b.Paused && b.ProvisionState == BotProvisionState.Ready && Problem(b, service) == null;
        }
        internal static void ReconcileLoaded()
        {
            foreach (var b in SEnvir.BotCharacterInfoList.Binding)
            {
                string issue = b.ProvisionState == BotProvisionState.Provisioning ? "Interrupted provisioning; seed will not be repeated." : Problem(b, Config.BotServiceId);
                if (issue == null) continue;
                b.ProvisionState = BotProvisionState.NeedsReview; b.Issue = issue;
            }
        }
    }
    // Loaded exclusively from a local operator-owned file. Defaults grant no creation rights.
    internal sealed class BotProvisionPolicy
    {
        public bool AllowCreation { get; set; }
        public bool AllowGameplay { get; set; }
        public int[] NpcIds { get; set; } = new int[0];
        public int[] NpcPageIds { get; set; } = new int[0];
        public int[] SaleItemIds { get; set; } = new int[0];
        public long MaxMarketPrice { get; set; } = 1000000;
        public int MaxMapBots { get; set; } = 16;
        public string ServiceId { get; set; }
        public int MaxBots { get; set; } = 16;
        public int MaxLevel { get; set; } = 10;
        public long MaxGold { get; set; } = 10000;
        public long MaxSeedQuantity { get; set; } = 200;
        public int MaxPotionThreshold { get; set; } = 10000;
        public int[] ItemIds { get; set; } = new int[0];
        public int[] MagicIds { get; set; } = new int[0];
        public int[] MapIds { get; set; } = new int[0];
        public int[] BindIds { get; set; } = new int[0];
        internal void Validate()
        {
            if (ServiceId != Config.BotServiceId || MaxBots < 1 || MaxBots > 64 || MaxLevel < 1 || MaxLevel > Config.MaxLevel ||
                MaxGold < 0 || MaxSeedQuantity < 0 || MaxSeedQuantity > 100000 || MaxPotionThreshold < 1 ||
                NpcIds == null || NpcPageIds == null || SaleItemIds == null || NpcIds.Length > 128 || NpcPageIds.Length > 256 || SaleItemIds.Length > 256 || MaxMarketPrice < 1 || MaxMarketPrice > 1000000000 || MaxMapBots < 1 || MaxMapBots > 64 ||
                ItemIds == null || MagicIds == null || MapIds == null || BindIds == null ||
                ItemIds.Length > 256 || MagicIds.Length > 128 || MapIds.Length > 128 || BindIds.Length > 128)
                throw new ArgumentException("Invalid local bot provisioning policy.");
        }
        internal static BotProvisionPolicy Load()
        {
            if (!File.Exists(Config.BotProvisionPolicyPath)) return new BotProvisionPolicy { ServiceId = Config.BotServiceId };
            var file = new FileInfo(Config.BotProvisionPolicyPath);
            if (file.Length > 65536) throw new ArgumentException("Local policy exceeds limit.");
            var p = Protocol.Json().Deserialize<BotProvisionPolicy>(File.ReadAllText(file.FullName));
            if (p == null) throw new ArgumentException("Missing local policy.");
            p.Validate(); return p;
        }
    }
    internal sealed partial class BotManagement : IBotManagement, IBotGameplayManagement
    {
        readonly int owner = Thread.CurrentThread.ManagedThreadId;
        readonly BotProvisionPolicy policy;
        readonly Func<bool> checkpoint;
        BotConfiguration accepted;
        string digest;
        readonly Dictionary<string, string> versions = new Dictionary<string, string>();
        internal BotManagement(BotProvisionPolicy localPolicy, Func<bool> save)
        { policy = localPolicy; policy.Validate(); checkpoint = save; }
        void Owner() { if (owner != Thread.CurrentThread.ManagedThreadId) throw new InvalidOperationException("Bot management requires game thread."); }
        public bool CanControl(long id)
        {
            Owner();
            var b = BotIdentity.Binding(id);
            return accepted != null && BotIdentity.Controllable(id, policy.ServiceId) &&
                accepted.Instances.Any(i => i.Key == b.InstanceKey && i.ProfileKey == b.ProfileKey && i.PlanKey == b.PlanKey && i.ProvisioningRequestId == b.ProvisioningRequestId) &&
                b.ConfigurationDigest == digest;
        }
        public bool Allows(long id, string action)
        { var b = BotIdentity.Binding(id); return CanControl(id) && b.Capabilities.Split(',').Contains(action); }
        static Response Error(string code, string message) { return new Response { Code = code, Message = message }; }
        internal static string SeedDigest(BotProfile p)
        { return BotCoordinator.Digest(new { p.SeedRevision, p.Class, p.Gender, p.Level, p.Gold, p.MapId, p.BindId, p.X, p.Y, p.Items, p.Magics }); }
        void Validate(BotConfiguration config)
        {
            config.Validate();
            if (config.Instances.Length > policy.MaxBots) throw new ArgumentException("Local instance limit exceeded.");
            foreach (var p in config.Profiles)
            {
                if (p.Level > policy.MaxLevel || p.Level > Config.MaxLevel || p.Gold > policy.MaxGold || !policy.MapIds.Contains(p.MapId) || !policy.BindIds.Contains(p.BindId))
                    throw new ArgumentException("Profile exceeds local level/gold/map permission: " + p.Key);
                var mapInfo = SEnvir.MapInfoList.Binding.SingleOrDefault(x => x.Index == p.MapId);
                Map map;
                var bind = SEnvir.SafeZoneInfoList.Binding.SingleOrDefault(x => x.Index == p.BindId);
                if (mapInfo == null || !SEnvir.Maps.TryGetValue(mapInfo, out map) || map.GetCell(p.X, p.Y) == null ||
                    bind?.BindRegion?.Map == null || !policy.MapIds.Contains(bind.BindRegion.Map.Index) || bind.ValidBindPoints.Count == 0 ||
                    !SEnvir.Maps.ContainsKey(bind.BindRegion.Map) || !bind.ValidBindPoints.Any(pt => SEnvir.Maps[bind.BindRegion.Map].GetCell(pt) != null))
                    throw new ArgumentException("Invalid loaded map/cell/bind point.");
                var stats = SEnvir.BaseStatList.Binding.Where(x => (int)x.Class == p.Class && x.Level <= p.Level).OrderByDescending(x => x.Level).FirstOrDefault();
                if (stats == null || stats.Health < 1 || stats.Mana < 0) throw new ArgumentException("Missing valid base stats.");
                long quantity = 0;
                foreach (var seed in p.Items)
                {
                    var info = SEnvir.ItemInfoList.Binding.SingleOrDefault(x => x.Index == seed.ItemId);
                    if (!policy.ItemIds.Contains(seed.ItemId) || info == null || seed.Slot >= Globals.InventorySize || seed.Count > info.StackSize ||
                        info.Effect == ItemEffect.Gold || info.Effect == ItemEffect.Experience ||
                        (info.RequiredClass & (RequiredClass)(1 << p.Class)) == 0 || (info.RequiredGender & (RequiredGender)(1 << p.Gender)) == 0 ||
                        info.RequiredType != RequiredType.Level && info.RequiredType != RequiredType.MaxLevel ||
                        info.RequiredType == RequiredType.Level && info.RequiredAmount > p.Level || info.RequiredType == RequiredType.MaxLevel && info.RequiredAmount < p.Level)
                        throw new ArgumentException("Unpermitted item, stack, requirement or equipment slot.");
                    quantity = checked(quantity + seed.Count);
                }
                if (quantity > policy.MaxSeedQuantity) throw new ArgumentException("Seed quantity exceeds local limit.");
                var magicTypes = new HashSet<MagicType>();
                foreach (var seed in p.Magics)
                {
                    var info = SEnvir.MagicInfoList.Binding.SingleOrDefault(x => x.Index == seed.MagicId);
                    int required = info == null ? int.MaxValue : seed.Level <= 1 ? info.NeedLevel1 : seed.Level == 2 ? info.NeedLevel2 : info.NeedLevel3;
                    if (!policy.MagicIds.Contains(seed.MagicId) || info == null || (int)info.Class != p.Class || required > p.Level || !magicTypes.Add(info.Magic))
                        throw new ArgumentException("Unpermitted magic or required level/class.");
                }
                foreach (var pot in p.Potions)
                {
                    var info = SEnvir.ItemInfoList.Binding.SingleOrDefault(x => x.Index == pot.ItemId);
                    if (!policy.ItemIds.Contains(pot.ItemId) || info == null || !info.CanAutoPot || info.ItemType != ItemType.Consumable || info.Shape != 0 ||
                        info.Stats[pot.Kind == "HP" ? Stat.Health : Stat.Mana] <= 0 || pot.Threshold > policy.MaxPotionThreshold ||
                        (info.RequiredClass & (RequiredClass)(1 << p.Class)) == 0 || (info.RequiredGender & (RequiredGender)(1 << p.Gender)) == 0 ||
                        info.RequiredType != RequiredType.Level || info.RequiredAmount > p.Level)
                        throw new ArgumentException("Invalid potion reference/absolute threshold.");
                }
            }
            foreach (var plan in config.Plans) if (plan.Gameplay != null) ValidateGameplay(plan.Gameplay);
            if (versions.Count >= 128 && !versions.ContainsKey(config.Version)) throw new ArgumentException("Configuration version history full for this server run.");
            string proposed = BotCoordinator.Digest(config);
            string old;
            if (versions.TryGetValue(config.Version, out old) && old != proposed ||
                SEnvir.BotCharacterInfoList.Binding.Any(b => b.ConfigurationVersion == config.Version && b.ConfigurationDigest != proposed))
                throw new ArgumentException("Configuration version already has a different digest.");
            foreach (var i in config.Instances)
            {
                var matches = SEnvir.BotCharacterInfoList.Binding.Where(x => x.ServiceId == policy.ServiceId && x.InstanceKey == i.Key).ToArray();
                if (matches.Length > 1) throw new ArgumentException("Duplicate persistent instance.");
                var b = matches.SingleOrDefault();
                if (b != null && (b.ProvisioningRequestId != i.ProvisioningRequestId || b.ProfileKey != i.ProfileKey ||
                    b.Character != null && !string.Equals(b.Character.CharacterName, i.Name, StringComparison.Ordinal) ||
                    b.SeedDigest != SeedDigest(config.Profiles.Single(p => p.Key == i.ProfileKey))))
                    throw new ArgumentException("Existing instance seed/identity is immutable; reload cannot re-seed.");
            }
        }
        public Response Execute(Request r, bool idle)
        {
            Owner();
            try
            {
                switch (r.Operation)
                {
                    case "Preflight":
                    case "ActivateConfiguration":
                        if (r.Configuration == null) return Error(Codes.Invalid, "Configuration required.");
                        var candidate = Protocol.Json().Deserialize<BotConfiguration>(Protocol.Json().Serialize(r.Configuration));
                        Validate(candidate);
                        var candidateDigest = BotCoordinator.Digest(candidate);
                        if (r.Operation == "Preflight") return new Response { Code = Codes.Ok, ConfigurationVersion = candidate.Version, ConfigurationDigest = candidateDigest };
                        if (r.ConfigurationDigest != candidateDigest) return Error(Codes.Conflict, "Preflight digest mismatch.");
                        if (!idle || SEnvir.Players.Any(p => p.Character?.Account?.ControlMode == AccountControlMode.SystemBot) || SEnvir.Saving)
                            return Error(Codes.Busy, "Release leases and wait for all bots/saves before activating configuration.");
                        // Keep old runtime configuration if validation or the persistence checkpoint fails.
                        var undo = new List<Action>();
                        try
                        {
                            foreach (var i in candidate.Instances)
                            {
                                var b = SEnvir.BotCharacterInfoList.Binding.SingleOrDefault(x => x.InstanceKey == i.Key && x.ServiceId == policy.ServiceId);
                                if (b == null || b.ProvisionState != BotProvisionState.Ready || BotIdentity.Problem(b, policy.ServiceId) != null) continue;
                                var oldVersion = b.ConfigurationVersion; var oldDigest = b.ConfigurationDigest; var oldPlan = b.PlanKey; var oldCaps = b.Capabilities;
                                undo.Add(() => { b.ConfigurationVersion = oldVersion; b.ConfigurationDigest = oldDigest; b.PlanKey = oldPlan; b.Capabilities = oldCaps; });
                                b.ConfigurationVersion = candidate.Version; b.ConfigurationDigest = candidateDigest; b.PlanKey = i.PlanKey;
                                b.Capabilities = string.Join(",", candidate.Plans.Single(p => p.Key == i.PlanKey).Capabilities);
                                UpdatePotions(b.Character, candidate.Profiles.Single(p => p.Key == i.ProfileKey).Potions, undo);
                            }
                            if (undo.Count > 0 && !checkpoint()) throw new InvalidOperationException("Persistence checkpoint busy.");
                        }
                        catch { for (int n = undo.Count - 1; n >= 0; n--) undo[n](); throw; }
                        accepted = candidate; digest = candidateDigest;
                        versions[candidate.Version] = digest;
                        return new Response { Code = Codes.Ok, ConfigurationVersion = accepted.Version, ConfigurationDigest = digest };
                    case "List":
                        if (r.AfterCursor < 0) return Error(Codes.Invalid, "Invalid list cursor.");
                        var all = SEnvir.BotCharacterInfoList.Binding.Where(b => b.ServiceId == policy.ServiceId && b.Index > r.AfterCursor).OrderBy(b => b.Index).Take(Protocol.MaxBatch + 1).ToArray();
                        return new Response { Code = Codes.Ok, Bindings = all.Take(Protocol.MaxBatch).Select(View).ToArray(),
                            Cursor = all.Take(Protocol.MaxBatch).Select(b => (long)b.Index).DefaultIfEmpty(r.AfterCursor).Max(), HistoryTruncated = all.Length > Protocol.MaxBatch,
                            ConfigurationVersion = accepted?.Version, ConfigurationDigest = digest };
                    case "Provision": return Provision(r);
                    case "Pause":
                    case "Resume":
                        var binding = BotIdentity.Binding(r.CharacterId);
                        if (binding == null || binding.ServiceId != policy.ServiceId || binding.ProvisionState != BotProvisionState.Ready ||
                            BotIdentity.Problem(binding, policy.ServiceId) != null || !binding.Enabled) return Error(Codes.Forbidden, "Binding unavailable or locally revoked.");
                        bool wasPaused = binding.Paused; binding.Paused = r.Operation == "Pause";
                        try { if (!checkpoint()) { binding.Paused = wasPaused; return Error(Codes.Busy, "Save in progress."); } }
                        catch { binding.Paused = wasPaused; throw; }
                        return new Response { Code = Codes.Ok, Binding = View(binding) };
                    default: return Error(Codes.Unsupported, "Unknown management operation.");
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is OverflowException || ex is IOException || ex is UnauthorizedAccessException)
            { return Error(Codes.Invalid, ex.Message); }
        }
        static void UpdatePotions(CharacterInfo c, PotionSetting[] settings, List<Action> undo = null)
        {
            // A2 reload changes thresholds only, preserving record identity, link target and unique slot.
            if (undo != null && (c.AutoPotionLinks.Count != settings.Length || settings.Any(s => c.AutoPotionLinks.Count(l => l.Slot == s.Slot && l.LinkInfoIndex == s.ItemId &&
                (s.Kind == "HP" ? l.Health > 0 && l.Mana == 0 : l.Mana > 0 && l.Health == 0)) != 1)))
                throw new ArgumentException("Reload may change potion thresholds only.");
            foreach (var s in settings)
            {
                var link = c.AutoPotionLinks.SingleOrDefault(l => l.Slot == s.Slot);
                if (link == null) { link = SEnvir.AutoPotionLinkList.CreateNewObject(); link.Character = c; link.Slot = s.Slot; link.LinkInfoIndex = s.ItemId; }
                int hp = link.Health, mp = link.Mana; bool enabled = link.Enabled; var current = link;
                undo?.Add(() => { current.Health = hp; current.Mana = mp; current.Enabled = enabled; });
                link.Health = s.Kind == "HP" ? s.Threshold : 0; link.Mana = s.Kind == "MP" ? s.Threshold : 0; link.Enabled = true;
            }
        }
        bool MatchesAcceptedCreation(BotCharacterInfo receipt, Request r)
        {
            if (accepted == null || r.ConfigurationDigest != digest) return false;
            var instance = accepted.Instances.SingleOrDefault(i => i.Key == r.InstanceKey && i.ProvisioningRequestId == r.ProvisioningRequestId);
            if (instance == null || receipt.InstanceKey != instance.Key || receipt.ProfileKey != instance.ProfileKey ||
                receipt.Character != null && !string.Equals(receipt.Character.CharacterName, instance.Name, StringComparison.Ordinal)) return false;
            return receipt.SeedDigest == SeedDigest(accepted.Profiles.Single(p => p.Key == instance.ProfileKey));
        }
        Response Provision(Request r)
        {
            Guid id;
            if (!Guid.TryParseExact(r.ProvisioningRequestId, "N", out id) || !BotConfiguration.Key(r.InstanceKey)) return Error(Codes.Invalid, "Stable request and instance required.");
            string requestDigest = BotCoordinator.Digest(new { r.InstanceKey, r.ConfigurationDigest });
            var receipts = SEnvir.BotCharacterInfoList.Binding.Where(b => b.ProvisioningRequestId == r.ProvisioningRequestId).ToArray();
            if (receipts.Length > 0)
            {
                // Preserve exact retries of the original payload, including before configuration activation.
                // A newer accepted configuration may query the same immutable creation identity/seed.
                if (receipts.Length != 1 || receipts[0].ServiceId != policy.ServiceId ||
                    receipts[0].ProvisionDigest != requestDigest && !MatchesAcceptedCreation(receipts[0], r))
                    return Error(Codes.Conflict, "Provisioning request already has a different payload.");
                return new Response { Code = Codes.Ok, Binding = View(receipts[0]), Message = "Existing durable receipt; no assets issued." };
            }
            if (accepted == null || r.ConfigurationDigest != digest) return Error(Codes.Conflict, "Activate the preflighted configuration first.");
            if (!policy.AllowCreation) return Error(Codes.Forbidden, "Creation disabled by local policy.");
            var instance = accepted.Instances.SingleOrDefault(i => i.Key == r.InstanceKey && i.ProvisioningRequestId == r.ProvisioningRequestId);
            if (instance == null) return Error(Codes.Forbidden, "Instance/request not permitted by accepted configuration.");
            if (SEnvir.Saving) return Error(Codes.Busy, "Ordinary save in progress; no reservation created.");
            Validate(accepted); // Actual references may have changed since preflight.
            if (SEnvir.BotCharacterInfoList.Binding.Count >= policy.MaxBots || SEnvir.AccountInfoList.Binding.Count(a => a.ControlMode == AccountControlMode.SystemBot) >= policy.MaxBots)
                return Error(Codes.Forbidden, "Local persistent bot limit reached (including quarantined accounts).");
            if (SEnvir.BotCharacterInfoList.Binding.Any(b => b.ServiceId == policy.ServiceId && b.InstanceKey == instance.Key) ||
                SEnvir.CharacterInfoList.Binding.Any(c => string.Equals(c.CharacterName, instance.Name, StringComparison.OrdinalIgnoreCase)))
                return Error(Codes.Conflict, "Persistent instance or character name already exists.");
            var p = accepted.Profiles.Single(x => x.Key == instance.ProfileKey);
            var bnew = SEnvir.BotCharacterInfoList.CreateNewObject();
            bnew.ServiceId = policy.ServiceId; bnew.InstanceKey = instance.Key; bnew.ProfileKey = instance.ProfileKey; bnew.PlanKey = instance.PlanKey;
            bnew.Capabilities = string.Join(",", accepted.Plans.Single(x => x.Key == instance.PlanKey).Capabilities);
            bnew.ProvisioningRequestId = r.ProvisioningRequestId; bnew.ProvisionDigest = requestDigest; bnew.CreatedAt = SEnvir.Now;
            bnew.SeedRevision = p.SeedRevision; bnew.SeedDigest = SeedDigest(p); bnew.ConfigurationVersion = accepted.Version; bnew.ConfigurationDigest = digest;
            bnew.ProvisionState = BotProvisionState.Provisioning; bnew.Enabled = true;
            try
            {
                // Commit the receipt BEFORE any account/item/magic/gold is allocated. Never retry this seed after interruption.
                if (!checkpoint()) throw new InvalidOperationException("Reservation checkpoint unavailable.");
                var account = SEnvir.AccountInfoList.CreateNewObject(); account.ControlMode = AccountControlMode.SystemBot;
                account.EMailAddress = "bot-" + r.ProvisioningRequestId + "@internal.invalid"; account.Activated = true;
                account.Password = new byte[64]; account.CreationDate = SEnvir.Now;
                var character = SEnvir.CharacterInfoList.CreateNewObject(); bnew.Character = character; character.Account = account;
                character.CharacterName = instance.Name; character.Class = (MirClass)p.Class; character.Gender = (MirGender)p.Gender;
                character.Level = p.Level; character.CreationDate = SEnvir.Now; character.CreationIP = "internal-bot";
                character.CurrentMap = SEnvir.MapInfoList.Binding.Single(x => x.Index == p.MapId); character.CurrentLocation = new Point(p.X, p.Y);
                character.BindPoint = SEnvir.SafeZoneInfoList.Binding.Single(x => x.Index == p.BindId);
                var stats = SEnvir.BaseStatList.Binding.Where(x => x.Class == character.Class && x.Level <= p.Level).OrderByDescending(x => x.Level).First();
                character.CurrentHP = stats.Health; character.CurrentMP = stats.Mana;
                foreach (var seed in p.Items)
                {
                    var item = SEnvir.CreateFreshItem(SEnvir.ItemInfoList.Binding.Single(x => x.Index == seed.ItemId));
                    item.Character = character; item.Slot = seed.Slot; item.Count = seed.Count;
                }
                foreach (var seed in p.Magics)
                {
                    var magic = SEnvir.UserMagicList.CreateNewObject(); magic.Character = character;
                    magic.Info = SEnvir.MagicInfoList.Binding.Single(x => x.Index == seed.MagicId); magic.Level = seed.Level;
                }
                account.Gold = p.Gold; UpdatePotions(character, p.Potions);
                character.RankingNode = SEnvir.Rankings.AddLast(character);
                bnew.ProvisionState = BotProvisionState.Ready;
                if (!checkpoint()) throw new InvalidOperationException("Final seed checkpoint unavailable.");
                return new Response { Code = Codes.Ok, Binding = View(bnew), Message = "Provisioning completed and checkpoint committed." };
            }
            catch (Exception ex)
            {
                bnew.ProvisionState = BotProvisionState.NeedsReview; bnew.Issue = "Provisioning interrupted: " + ex.GetType().Name;
                SEnvir.Log("Bot provisioning " + bnew.ProvisioningRequestId + ": " + ex.Message);
                // Do not replay or compensate assets. Ordinary saving will persist this quarantine when available.
                return new Response { Code = Codes.NeedsObservation, Binding = View(bnew), Message = "NeedsReview; seed must not be repeated." };
            }
        }
        internal BotBindingView View(BotCharacterInfo b)
        {
            return new BotBindingView { BindingId = b.Index, CharacterId = b.Character?.Index ?? 0, Name = b.Character?.CharacterName,
                InstanceKey = b.InstanceKey, ServiceId = b.ServiceId, ProfileKey = b.ProfileKey, PlanKey = b.PlanKey,
                ProvisioningRequestId = b.ProvisioningRequestId, ProvisionState = b.ProvisionState.ToString(), SeedRevision = b.SeedRevision,
                ConfigurationVersion = b.ConfigurationVersion, ConfigurationDigest = b.ConfigurationDigest, Enabled = b.Enabled, Paused = b.Paused,
                WorldState = b.Character?.Player == null ? "Offline" : "Online", Issue = Brief(b.Issue ?? BotIdentity.Problem(b, policy.ServiceId)) };
        }
        static string Brief(string value) { return value != null && value.Length > 256 ? value.Substring(0, 256) : value; }
        internal Response Local(string action, long id)
        {
            Owner(); var b = BotIdentity.Binding(id);
            if (b == null) return Error(Codes.Invalid, "Binding not found.");
            if (action == "Pause") b.Paused = true;
            else if (action == "Resume") b.Paused = false;
            else if (action == "Revoke" || action == "Emergency") { b.Enabled = false; b.Paused = true; }
            else if (action == "Enable") b.Enabled = true;
            else return Error(Codes.Unsupported, "Unknown local action.");
            // Immediate runtime fencing happens in BotHost before the next command; durable on the normal save schedule.
            return new Response { Code = Codes.Ok, Binding = View(b), Message = "Local state applied; cleanup may still be Closing. Normal save persists this change." };
        }
    }
}
