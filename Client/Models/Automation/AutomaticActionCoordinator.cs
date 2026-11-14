using System;

namespace Client.Models.Automation
{
    /// <summary>Single scene owner. Cancellation invalidates intents, never transport receipts.</summary>
    public sealed class AutomaticActionCoordinator
    {
        public ActionOrigin Owner { get; private set; } = ActionOrigin.Manual;
        public long Session { get; private set; }
        public long MapEpoch { get; private set; }
        public event Action<ActionOrigin, string> Interrupted;

        public ActionContext Claim(ActionOrigin origin)
        {
            ManualIntent("自动控制者已切换");
            Owner = origin;
            return new ActionContext(origin, ++Session, MapEpoch);
        }
        public ActionContext Context(uint target = 0, Library.MagicType magic = Library.MagicType.None)
            => new ActionContext(Owner, Session, MapEpoch, target, magic);
        public bool IsCurrent(ActionContext context) => context != null && context.MapEpoch == MapEpoch &&
            (!context.Automatic || (context.Origin == Owner && context.Session == Session));
        public void Release(ActionOrigin origin)
        { if (Owner == origin) { Owner = ActionOrigin.Manual; Session++; } }
        public void ManualIntent(string reason = "手动操作，自动控制已停止")
        {
            var previous = Owner;
            Owner = ActionOrigin.Manual;
            Session++;
            if (previous != ActionOrigin.Manual) Interrupted?.Invoke(previous, reason);
        }
        public void ChangeMap()
        { ManualIntent("地图变化，自动控制已停止"); MapEpoch++; }
    }
}
