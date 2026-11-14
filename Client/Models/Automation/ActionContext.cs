using System;
using System.Drawing;
using Library;

namespace Client.Models.Automation
{
    public enum ActionOrigin { Manual, Navigation, Combat, Auxiliary }
    public enum ActionSubmission { Rejected, Busy, PreparedLocal, Queued, Sent }
    public enum AutomaticActionKind { Move, Attack, Cast, Preparation }
    public enum ActionFeedbackKind { Confirmed, Rejected, Mismatch, Timeout }

    public sealed class ActionContext
    {
        public ActionOrigin Origin { get; }
        public long Session { get; }
        public long MapEpoch { get; }
        public uint TargetId { get; }
        public MagicType Magic { get; }
        public bool Automatic => Origin != ActionOrigin.Manual;
        public ActionContext(ActionOrigin origin, long session, long mapEpoch, uint targetId = 0, MagicType magic = MagicType.None)
        { Origin = origin; Session = session; MapEpoch = mapEpoch; TargetId = targetId; Magic = magic; }
    }

    public sealed class AutomaticActionFeedback
    {
        public ActionContext Context { get; internal set; }
        public AutomaticActionKind Kind { get; internal set; }
        public ActionFeedbackKind Result { get; internal set; }
        public bool Current { get; internal set; }
    }
}
