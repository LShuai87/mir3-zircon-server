using System;
using System.Linq;
using System.Collections.Generic;

namespace BotContracts
{
    public sealed class BotConfiguration
    {
        public string Version { get; set; }
        public BotProfile[] Profiles { get; set; }
        public BotPlan[] Plans { get; set; }
        public BotInstance[] Instances { get; set; }
        public void Validate()
        {
            if (!Key(Version) || Profiles == null || Plans == null || Instances == null ||
                Profiles.Length < 1 || Profiles.Length > 32 || Plans.Length < 1 || Plans.Length > 32 || Instances.Length > 64)
                throw new ArgumentException("Invalid configuration version or collection sizes.");
            Unique(Profiles.Select(x => x?.Key)); Unique(Plans.Select(x => x?.Key)); Unique(Instances.Select(x => x?.Key));
            var requests = new HashSet<string>(); var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Profiles)
            {
                if (!Key(p.SeedRevision) || p.Class < 0 || p.Class > 3 || p.Gender < 0 || p.Gender > 1 || p.Level < 1 || p.Level > 255 || p.Gold < 0 ||
                    p.MapId <= 0 || p.BindId <= 0 || p.X < 0 || p.Y < 0 || p.Items == null || p.Items.Length > 64 || p.Magics == null || p.Magics.Length > 32 ||
                    p.Potions == null || p.Potions.Length > 8) throw new ArgumentException("Invalid profile: " + p.Key);
                var slots = new HashSet<int>();
                foreach (var i in p.Items)
                    if (i == null || i.ItemId <= 0 || i.Count < 1 || i.Slot < 0 || !slots.Add(i.Slot)) throw new ArgumentException("Invalid item/slot.");
                var magics = new HashSet<int>();
                foreach (var m in p.Magics)
                    if (m == null || m.MagicId <= 0 || m.Level < 0 || m.Level > 3 || !magics.Add(m.MagicId)) throw new ArgumentException("Invalid magic.");
                slots.Clear(); var kinds = new HashSet<string>();
                foreach (var pot in p.Potions)
                    if (pot == null || pot.ItemId <= 0 || pot.Slot < 0 || pot.Slot > 7 || pot.Threshold <= 0 ||
                        (pot.Kind != "HP" && pot.Kind != "MP") || !slots.Add(pot.Slot) || !kinds.Add(pot.Kind)) throw new ArgumentException("Invalid potion link.");
            }
            foreach (var plan in Plans)
                if (plan.Capabilities == null || plan.Capabilities.Length < 1 || plan.Capabilities.Length > BotActions.All.Length ||
                    plan.Capabilities.Any(x => !BotActions.All.Contains(x)) || plan.Capabilities.Distinct().Count() != plan.Capabilities.Length ||
                    plan.RouteMapIds != null && plan.RouteMapIds.Length != 0 || plan.MinimumPrice != 0 || plan.MaximumPrice != 0 || plan.Quantity != 0)
                    throw new ArgumentException("Unsupported capabilities or legacy unbounded economy fields.");
            foreach (var plan in Plans)
            {
                plan.Gameplay?.Validate();
                if (plan.Gameplay == null && plan.Capabilities.Any(c => c != "Inspect" && c != "Spawn" && c != "Despawn")) throw new ArgumentException("Gameplay requires an explicit bounded plan.");
                if (plan.Gameplay != null && Instances.Any(i => i.PlanKey == plan.Key && Profiles.Any(p => p.Key == i.ProfileKey && p.Class != 0))) throw new ArgumentException("B currently supports warriors only.");
            }
            foreach (var i in Instances)
            {
                Guid request;
                if (!Key(i.ProfileKey) || !Key(i.PlanKey) || !Profiles.Any(p => p.Key == i.ProfileKey) || !Plans.Any(p => p.Key == i.PlanKey) ||
                    !Guid.TryParseExact(i.ProvisioningRequestId, "N", out request) || !requests.Add(i.ProvisioningRequestId) ||
                    string.IsNullOrWhiteSpace(i.Name) || i.Name.Length < 3 || i.Name.Length > 20 || i.Name.Any(c => !char.IsLetterOrDigit(c)) || !names.Add(i.Name))
                    throw new ArgumentException("Invalid instance, name or stable provisioningRequestId.");
            }
        }
        public static bool Key(string s) { return !string.IsNullOrWhiteSpace(s) && s.Length <= 64 && s.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.'); }
        static void Unique(IEnumerable<string> keys)
        { var seen = new HashSet<string>(); foreach (var key in keys) if (!Key(key) || !seen.Add(key)) throw new ArgumentException("Duplicate or invalid key."); }
    }
    public sealed class BotProfile
    {
        public string Key { get; set; }
        public string SeedRevision { get; set; }
        public int Class { get; set; }
        public int Gender { get; set; }
        public int Level { get; set; }
        public long Gold { get; set; }
        public int MapId { get; set; }
        public int BindId { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public ItemSeed[] Items { get; set; }
        public MagicSeed[] Magics { get; set; }
        public PotionSetting[] Potions { get; set; }
    }
    public sealed class BotPlan
    {
        public GameplayPlan Gameplay { get; set; }
        public string Key { get; set; }
        public string[] Capabilities { get; set; }
        public int[] RouteMapIds { get; set; }
        public long MinimumPrice { get; set; }
        public long MaximumPrice { get; set; }
        public long Quantity { get; set; }
    }
    public sealed class BotInstance
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public string ProfileKey { get; set; }
        public string PlanKey { get; set; }
        public string ProvisioningRequestId { get; set; }
    }
    public sealed class ItemSeed { public int ItemId { get; set; } public long Count { get; set; } public int Slot { get; set; } }
    public sealed class MagicSeed { public int MagicId { get; set; } public int Level { get; set; } }
    public sealed class PotionSetting { public string Kind { get; set; } public int Slot { get; set; } public int ItemId { get; set; } public int Threshold { get; set; } }
    public sealed class BotBindingView
    {
        public int BindingId { get; set; }
        public long CharacterId { get; set; }
        public string InstanceKey { get; set; }
        public string Name { get; set; }
        public string ServiceId { get; set; }
        public string ProfileKey { get; set; }
        public string PlanKey { get; set; }
        public string ProvisioningRequestId { get; set; }
        public string ProvisionState { get; set; }
        public string SeedRevision { get; set; }
        public string ConfigurationVersion { get; set; }
        public string ConfigurationDigest { get; set; }
        public bool Enabled { get; set; }
        public bool Paused { get; set; }
        public string WorldState { get; set; }
        public int MapId { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int HP { get; set; }
        public long Gold { get; set; }
        public int FreeSlots { get; set; }
        public int Listings { get; set; }
        public uint TargetId { get; set; }
        public string Activity { get; set; }
        public string Reason { get; set; }
        public string Issue { get; set; }
    }
}
