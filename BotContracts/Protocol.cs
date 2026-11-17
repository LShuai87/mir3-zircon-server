using System;
using System.Web.Script.Serialization;

namespace BotContracts
{
    public static class Protocol
    {
        public const int Version = 1;
        public const int MaxBatch = 32;
        // Binding ID to lease fence + sequence prevents reusing an evicted ID with a new sequence.
        public static string CommandId(string fence, long sequence) { return fence + ":" + sequence.ToString(System.Globalization.CultureInfo.InvariantCulture); }
        public static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = 65536, RecursionLimit = 16 }; }
    }
    public static class Codes
    {
        public const string Ok = "Ok", NotReady = "NotReady", Draining = "Draining", Busy = "Busy",
            Invalid = "Invalid", Unauthorized = "Unauthorized", Forbidden = "Forbidden", VersionMismatch = "VersionMismatch",
            ServiceOccupied = "ServiceOccupied", RegistrationUnknown = "RegistrationUnknown", Conflict = "Conflict",
            SessionExpired = "SessionExpired", LeaseExpired = "LeaseExpired", RoleNotReady = "RoleNotReady",
            Unknown = "Unknown", Unsupported = "Unsupported", ItemChanged = "ItemChanged", NeedsObservation = "NeedsObservation";
    }
    // Requests use a single bounded envelope. Names are case sensitive. Credentials stay in HTTP headers.
    public sealed class Request
    {
        public int Version { get; set; } = Protocol.Version;
        public string Operation { get; set; }
        public string ServiceId { get; set; }
        public string ProcessInstanceId { get; set; }
        public string RegistrationRequestId { get; set; }
        public bool RegistrationRetry { get; set; }
        public string ServerRunId { get; set; }
        public string ServiceSessionId { get; set; }
        public long CharacterId { get; set; }
        public string FencingToken { get; set; }
        public long Generation { get; set; }
        public string CommandId { get; set; }
        public long CommandSeq { get; set; }
        public string Action { get; set; }
        public string Payload { get; set; }
        public ItemRef Item { get; set; }
        public string QuoteDigest { get; set; }
        public long[] CharacterIds { get; set; }
        public string[] CommandIds { get; set; }
        public long AfterCursor { get; set; }
        public BotConfiguration Configuration { get; set; }
        public string ConfigurationDigest { get; set; }
        public string InstanceKey { get; set; }
        public string ProvisioningRequestId { get; set; }
    }
    // Instance identity is not an authorization token. The future executor must revalidate all fields
    // on the game thread immediately before ordinary inventory/quote execution; never substitute a slot.
    public sealed class ItemRef
    {
        public string InstanceId { get; set; }
        public string Container { get; set; }
        public int Slot { get; set; }
        public int ExpectedAvailableQuantity { get; set; }
        public int OperationQuantity { get; set; }
        public string AttributeRevision { get; set; }
    }
    public sealed class LeaseView
    {
        public long CharacterId { get; set; }
        public long Generation { get; set; }
        public string FencingToken { get; set; }
        public long DeadlineMs { get; set; }
        public string State { get; set; }
    }
    public sealed class Observation
    {
        public long CharacterId { get; set; }
        public string State { get; set; }
        public long Revision { get; set; }
        public uint ObjectId { get; set; }
        public int MapId { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int HP { get; set; }
        public bool Dead { get; set; }
        public GameplaySnapshot Gameplay { get; set; }
    }
    public sealed class CommandResult
    {
        public string CommandId { get; set; }
        public long CommandSeq { get; set; }
        public long Cursor { get; set; }
        public string Digest { get; set; }
        // Queued (HTTP admission), Accepted, Running and terminal states are distinct.
        // A0 Inspect completes in one game-thread turn; gameplay execution is reserved for A1/B.
        public string State { get; set; }
        public string Code { get; set; }
        public Observation Observation { get; set; }
    }
    public sealed class PopulationView
    {
        public int HumanPlayers { get; set; }
        public int BotPlayers { get; set; }
        public int Observers { get; set; }
    }
    public sealed class Response
    {
        public int Version { get; set; } = Protocol.Version;
        public string Code { get; set; }
        public string Message { get; set; }
        public string GatewayState { get; set; }
        public string ServerRunId { get; set; }
        public long ServerTimeMs { get; set; }
        public string ServiceSessionId { get; set; }
        public long ServiceDeadlineMs { get; set; }
        public string ServiceState { get; set; }
        public string[] Capabilities { get; set; }
        public LeaseView Lease { get; set; }
        public Observation[] Observations { get; set; }
        public CommandResult[] Results { get; set; }
        public long Cursor { get; set; }
        public bool HistoryTruncated { get; set; }
        public string ConfigurationVersion { get; set; }
        public string ConfigurationDigest { get; set; }
        public BotBindingView[] Bindings { get; set; }
        public BotBindingView Binding { get; set; }
        public PopulationView Population { get; set; }
    }
}
