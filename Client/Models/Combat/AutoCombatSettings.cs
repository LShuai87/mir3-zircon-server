using Library;

namespace Client.Models.Combat
{
    public sealed class AutoCombatSettings
    {
        public int SchemaVersion { get; set; } = 1;
        public MirClass Class { get; set; }
        public int Radius { get; set; } = 8;
        public int StopHealthPercent { get; set; } = 20;
        public bool SkipBosses { get; set; } = true;
        public bool AutoPickUp { get; set; } = true;
        public MagicType Primary { get; set; }
        public MagicType Backup { get; set; }
        public bool BladeStorm { get; set; }
        public bool FlamingSword { get; set; }
        public bool Might { get; set; }
        public bool MagicShield { get; set; }
        public bool Renounce { get; set; }
        public bool CelestialLight { get; set; }
        public bool FourFlowers { get; set; }
        public bool RagingWind { get; set; }
        public bool Evasion { get; set; }
        public AutoCombatSettings Snapshot() => (AutoCombatSettings)MemberwiseClone();
        public static AutoCombatSettings Defaults(MirClass type) => new AutoCombatSettings { Class = type,
            Primary = type == MirClass.Wizard ? MagicType.ThunderBolt : type == MirClass.Taoist ? MagicType.ImprovedExplosiveTalisman : MagicType.None,
            Backup = type == MirClass.Wizard ? MagicType.FireBall : type == MirClass.Taoist ? MagicType.ExplosiveTalisman : MagicType.None };
        public void Normalize(MirClass type)
        {
            Class = type; SchemaVersion = 1;
            Radius = System.Math.Max(3, System.Math.Min(12, Radius));
            StopHealthPercent = System.Math.Max(5, System.Math.Min(50, StopHealthPercent));
            if (!AutoCombatSkillPolicy.Allowed(type, Primary)) Primary = Defaults(type).Primary;
            if (!AutoCombatSkillPolicy.Allowed(type, Backup)) Backup = MagicType.None;
            if (Backup == Primary) Backup = MagicType.None;
        }
    }
}
