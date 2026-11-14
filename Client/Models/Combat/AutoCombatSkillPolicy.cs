using System.Collections.Generic;
using Library;

namespace Client.Models.Combat
{
    public static class AutoCombatSkillPolicy
    {
        public static readonly MagicType[] WizardAttacks = { MagicType.FireBall, MagicType.IceBolt, MagicType.LightningBall,
            MagicType.GustBlast, MagicType.AdamantineFireBall, MagicType.ThunderBolt };
        public static readonly MagicType[] TaoistAttacks = { MagicType.ExplosiveTalisman, MagicType.ImprovedExplosiveTalisman };
        public static readonly MagicType[] Flowers = { MagicType.WhiteLotus, MagicType.RedLotus, MagicType.SweetBrier, MagicType.FullBloom };
        public static bool Ranged(MirClass type) => type == MirClass.Wizard || type == MirClass.Taoist;
        public static bool Allowed(MirClass type, MagicType magic) => magic == MagicType.None ||
            System.Array.IndexOf(type == MirClass.Wizard ? WizardAttacks : type == MirClass.Taoist ? TaoistAttacks : new MagicType[0], magic) >= 0;
        public static IEnumerable<MagicType> Attacks(AutoCombatSettings settings)
        { if (settings.Primary != MagicType.None) yield return settings.Primary; if (settings.Backup != MagicType.None && settings.Backup != settings.Primary) yield return settings.Backup; }
        public static MagicType NextFlower(MagicType magic)
        { int i = System.Array.IndexOf(Flowers, magic); return Flowers[(i + 1) % Flowers.Length]; }
    }
}
