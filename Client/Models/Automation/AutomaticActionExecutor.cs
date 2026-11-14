using System;
using System.Drawing;
using Client.Navigation;
using Library;

namespace Client.Models.Automation
{
    /// <summary>One shared movement ledger and one action receipt, including retired sessions.</summary>
    public sealed class AutomaticActionExecutor
    {
        public AutomaticActionCoordinator Coordinator { get; } = new AutomaticActionCoordinator();
        public NavigationMoveGate Moves { get; } = new NavigationMoveGate();
        private ActionContext moveContext, actionContext;
        private AutomaticActionKind kind;
        private Point location;
        private int direction;
        private DateTime sentAt;
        private readonly System.Collections.Generic.Queue<Action> feedbackQueue = new System.Collections.Generic.Queue<Action>();
        public bool Pending => Moves.Pending || actionContext != null;
        public event Action<AutomaticActionFeedback> Feedback;
        public event Action MapInvalidated;
        public bool CanSubmit(ActionContext context) => !Pending && Coordinator.IsCurrent(context);

        public void MoveSent(ActionContext context)
        { moveContext = context; }
        public void MoveCompleted(ActionFeedbackKind result)
        {
            var context = moveContext;
            moveContext = null;
            if (context != null) Emit(context, AutomaticActionKind.Move, result);
        }
        public bool ActionSent(ActionContext context, AutomaticActionKind action, Point start, int facing, DateTime now)
        {
            if (actionContext != null) return false;
            actionContext = context; kind = action; location = start; direction = facing; sentAt = now;
            return true;
        }
        public void Confirm(AutomaticActionKind action, MagicType magic, Point start, int facing, System.Collections.Generic.IEnumerable<uint> targets = null)
        {
            if (actionContext == null || kind != action) return;
            var context = actionContext;
            bool match = context.Magic == magic && (action == AutomaticActionKind.Preparation ||
                (location == start && direction == facing)) && (targets == null || context.TargetId == 0 ||
                System.Linq.Enumerable.Contains(targets, context.TargetId));
            actionContext = null;
            Emit(context, action, match ? ActionFeedbackKind.Confirmed : ActionFeedbackKind.Mismatch);
        }
        public void Preparation(MagicType magic, bool accepted)
        {
            if (actionContext == null || kind != AutomaticActionKind.Preparation || actionContext.Magic != magic) return;
            if (accepted) Confirm(AutomaticActionKind.Preparation, magic, Point.Empty, 0);
            else Reject();
        }
        public void Reject()
        {
            if (actionContext == null) return;
            var context = actionContext; actionContext = null;
            Emit(context, kind, ActionFeedbackKind.Rejected);
        }
        public void Tick(DateTime now)
        {
            ProcessFeedback();
            if (actionContext == null || now - sentAt < TimeSpan.FromSeconds(5)) return;
            var context = actionContext; actionContext = null;
            Emit(context, kind, ActionFeedbackKind.Timeout);
            ProcessFeedback();
        }
        public void MapChanged()
        {
            MapInvalidated?.Invoke();
            Coordinator.ChangeMap(); Moves.Reset(); moveContext = actionContext = null; feedbackQueue.Clear();
        }
        public void Defer(Action feedback)
        { if (feedback != null) feedbackQueue.Enqueue(feedback); }
        public void ProcessFeedback()
        {
            // Drain only the events present at the scene boundary; callbacks cannot recursively add work to this frame.
            int count = feedbackQueue.Count;
            while (count-- > 0 && feedbackQueue.Count > 0) feedbackQueue.Dequeue()();
        }
        private void Emit(ActionContext context, AutomaticActionKind action, ActionFeedbackKind result)
        { Defer(() => Feedback?.Invoke(new AutomaticActionFeedback { Context = context, Kind = action, Result = result, Current = Coordinator.IsCurrent(context) })); }
    }
}
