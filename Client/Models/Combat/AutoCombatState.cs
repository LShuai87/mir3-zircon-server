namespace Client.Models.Combat
{
    public enum AutoCombatState { Stopped, Searching, Approaching, Fighting, Returning, Waiting, Paused, ResourceWait, Looting }
    public enum AutoCombatStopReason { None, Manual, InvalidEnvironment, LowHealth, Dead, SafeZone, MapChanged, Disconnected, Mounted, AttackMode, Displaced, ActionTimeout, ReturnBlocked, Resources }
    public enum TargetSearchResult { TargetFound, NoEligibleKnownTarget, Searching, TemporarilyUnreachable, BudgetDeferred }
    public enum CombatRejection { None, Busy, Cooldown, Controlled, Mana, Material, NoSkill, OutOfRange, InvalidTarget, InvalidState, InvalidContext }
    public static class AutoCombatTiming
    {
        public const int DecisionMs = 100, IdleScanMs = 300, EmptyConfirmMs = 1000,
            UnreachableMs = 5000, BudgetBackoffMs = 1000, ResourceWaitMs = 10000, ResponseTimeoutMs = 5000, BlockWaitMs = 300, NoProgressMs = 3000, MaxReplans = 2, PickUpResponseMs = 750, PickUpRetryMs = 10000, MaxPickUpAttempts = 2;
    }
}
