using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using Library;
using Library.Network;
using Server.Envir;
using Server.Models;
using C = Library.Network.ClientPackets;
using S = Library.Network.ServerPackets;
using G = Library.Network.GeneralPackets;

internal static class NpcDirectoryProtocolTests
{
    private static int assertions;

    private static void Require(bool condition, string message)
    {
        assertions++;
        if (!condition) throw new Exception(message);
    }

    private static T RoundTrip<T>(T value) where T : Packet
    {
        byte[] extra;
        T result = Packet.ReceivePacket(value.GetPacketBytes(), out extra) as T;
        Require(result != null && extra.Length == 0, "Packet type/frame round trip");
        return result;
    }

    private static void Serialization()
    {
        C.MapNpcListRequest request = RoundTrip(new C.MapNpcListRequest { RequestId = 135, MapIndex = 71 });
        Require(request.RequestId == 135 && request.MapIndex == 71, "Request identity preserved");
        var response = new S.MapNpcListResponse
        {
            RequestId = 135, MapIndex = 71, Status = MapNpcListStatus.Success,
            Entries = new List<MapNpcEntry>
            {
                new MapNpcEntry { ObjectId = uint.MaxValue, NpcIndex = 44, Name = "铁匠-测试", Location = new Point(317, 42) },
                new MapNpcEntry { ObjectId = 99, NpcIndex = 44, Name = "同配置另一实例", Location = new Point(50, 80) }
            }
        };
        S.MapNpcListResponse result = RoundTrip(response);
        Require(result.RequestId == 135 && result.MapIndex == 71 && result.Status == MapNpcListStatus.Success, "Response identity/status preserved");
        Require(result.Entries.Count == 2 && result.Entries[0].ObjectId == uint.MaxValue &&
            result.Entries[0].NpcIndex == 44 && result.Entries[0].Name == "铁匠-测试" &&
            result.Entries[0].Location == new Point(317, 42) && result.Entries[1].ObjectId == 99,
            "DTO Unicode, unsigned identity, actual coordinates and duplicate config instances preserved");
        foreach (MapNpcListStatus status in Enum.GetValues(typeof(MapNpcListStatus)))
        {
            result = RoundTrip(new S.MapNpcListResponse { Status = status });
            Require(result.Status == status && result.Entries.Count == 0, "Empty status response round trip");
        }
        var frames = response.GetPacketBytes().Concat(request.GetPacketBytes()).ToArray();
        byte[] remainder;
        Packet.ReceivePacket(frames, out remainder);
        Require(remainder.SequenceEqual(request.GetPacketBytes()), "Multiple frames preserve remainder");
    }

    private static void Compatibility()
    {
        byte[] md5 = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        byte[] version = ProtocolCompatibility.CreateVersionHash(md5);
        Require(version.Length == 48, "Version envelope uses existing byte[] layout");
        Require(ProtocolCompatibility.IsCompatible(version, md5, true), "Matching protocol and executable accepted");
        Require(ProtocolCompatibility.IsCompatible(version, null, false), "Executable checking may be disabled");
        Require(!ProtocolCompatibility.IsCompatible(md5, md5, false), "Legacy client rejected even with CheckVersion=false");
        Require(!ProtocolCompatibility.IsCompatible(null, md5, false), "Missing version rejected");
        Require(!ProtocolCompatibility.IsCompatible(new byte[0], md5, false), "Empty version rejected");
        byte[] mismatch = (byte[])version.Clone(); mismatch[47] ^= 1;
        Require(!ProtocolCompatibility.IsCompatible(mismatch, md5, false), "Different protocol rejected");
        mismatch = (byte[])version.Clone(); mismatch[0] ^= 1;
        Require(!ProtocolCompatibility.IsCompatible(mismatch, md5, true), "Wrong executable rejected when configured");
        Require(ProtocolCompatibility.IsCompatible(mismatch, md5, false), "Exe mismatch allowed only when configured");
        Require(!ProtocolCompatibility.IsCompatible(version, new byte[15], true), "Missing or malformed configured executable rejected");
        Require(!ProtocolCompatibility.IsCompatible(version.Concat(new byte[1]).ToArray(), md5, false), "Envelope suffix rejected");
        Require(RoundTrip(new G.Version { ClientHash = version }).ClientHash.SequenceEqual(version), "Version envelope serializes normally");
        bool threw = false;
        try { ProtocolCompatibility.CreateVersionHash(new byte[15]); } catch (ArgumentException) { threw = true; }
        Require(threw, "Malformed executable hash rejected at sender");

        // General packet IDs must remain compatible long enough to reject an old
        // peer before shifted gameplay packet IDs are allowed onto the connection.
        RoundTrip(new G.CheckVersion());
        var packets = (List<Type>)typeof(Packet).GetField("Packets", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var general = packets.Where(t => t.Namespace == "Library.Network.GeneralPackets").ToList();
        for (int i = 0; i < general.Count; i++)
            Require(packets.IndexOf(general[i]) == i, "General packets stay at front of reflected table");
        string[] legacyGeneral = { "CheckVersion", "Connected", "Disconnect", "GoodVersion", "Ping", "PingResponse", "Version" };
        Require(general.Select(t => t.Name).SequenceEqual(legacyGeneral), "Unchanged legacy General handshake IDs/layout");
        Require(typeof(G.Version).GetProperties().Length == 1 && typeof(G.Version).GetProperty("ClientHash").PropertyType == typeof(byte[]), "Legacy Version property layout unchanged");
    }

    private static void Handshake()
    {
        byte[] md5 = new byte[16];
        Config.ClientHash = md5;
        Config.CheckVersion = false;
        var connection = new SConnection();
        connection.Process(new G.Connected());
        Require(connection.Stage == GameStage.None && connection.LastPacket is G.CheckVersion, "Handshake mandatory with executable checking disabled");
        connection.Process(new G.Version { ClientHash = md5 });
        Require(connection.LastDisconnect?.Reason == DisconnectReason.WrongVersion && connection.Stage == GameStage.None, "Actual server handshake rejects legacy client");
        connection = new SConnection();
        connection.Process(new G.Version { ClientHash = ProtocolCompatibility.CreateVersionHash(md5) });
        Require(connection.Stage == GameStage.Login && connection.LastPacket is G.GoodVersion, "Actual server handshake accepts current protocol");
        connection = new SConnection { Stage = GameStage.Game };
        connection.Process(new G.Connected());
        Require(connection.LastPacket == null && connection.Stage == GameStage.Game, "Connected packet cannot reset logged-in stage");
        connection.Process(new G.Version { ClientHash = md5 });
        Require(connection.LastDisconnect == null && connection.Stage == GameStage.Game, "Version packet ignored outside handshake stage");
        Config.CheckVersion = true;
        byte[] otherHash = new byte[16]; otherHash[0] = 1;
        connection = new SConnection();
        connection.Process(new G.Version { ClientHash = ProtocolCompatibility.CreateVersionHash(otherHash) });
        Require(connection.LastDisconnect?.Reason == DisconnectReason.WrongVersion, "Actual server handshake enforces optional executable hash");
        connection = new SConnection();
        connection.Process(new G.Version { ClientHash = ProtocolCompatibility.CreateVersionHash(md5) });
        Require(connection.Stage == GameStage.Login, "Matching executable and protocol accepted by server");
    }
    private static void ClientHandshake()
    {
        Client.Envir.CEnvir.WrongVersion = false;
        var scene = new Client.Scenes.LoginScene();
        Client.Controls.DXControl.ActiveScene = scene;
        var client = new Client.Envir.CConnection();
        client.Process(new G.Connected());
        client.Process(new G.GoodVersion());
        Require(Client.Envir.CEnvir.WrongVersion && client.Disconnecting &&
            client.LastDisconnect?.Reason == DisconnectReason.WrongVersion, "New client rejects unchallenged GoodVersion from legacy server");
        Require(scene.ShowLoginCount == 0 && !client.Sent.Any(p => p is C.SelectLanguage), "Rejected legacy server receives no shifted gameplay packet");
        client.Process(new G.GoodVersion());
        Require(scene.ShowLoginCount == 0 && !client.Sent.Any(p => p is C.SelectLanguage), "Disconnecting client cannot later accept GoodVersion");
        Client.Envir.CEnvir.WrongVersion = false;
        client = new Client.Envir.CConnection();
        client.Process(new G.Connected());
        client.Process(new G.CheckVersion());
        G.Version answer = client.Sent.OfType<G.Version>().Single();
        Require(ProtocolCompatibility.IsCompatible(answer.ClientHash, null, false), "Actual client CheckVersion answers with current protocol marker");
        client.Process(new G.GoodVersion());
        Require(scene.ShowLoginCount == 1 && client.Sent.OfType<C.SelectLanguage>().Count() == 1 &&
            !Client.Envir.CEnvir.WrongVersion, "Challenged client may show login and send gameplay packets");
        client = new Client.Envir.CConnection();
        client.Process(new G.CheckVersion());
        client.Process(new G.Connected());
        client.Process(new G.GoodVersion());
        Require(client.LastDisconnect?.Reason == DisconnectReason.WrongVersion, "New Connected event resets previous challenge state");
        byte[] first = ProtocolCompatibility.CreateVersionHash(new byte[16]);
        byte[] next = ProtocolCompatibilityRevisionProbe.CreateVersionHash(new byte[16]);
        Require(!first.SequenceEqual(next), "Bumping only Revision actually changes the wire signature");
        Require(!ProtocolCompatibility.IsCompatible(next, null, false) &&
            !ProtocolCompatibilityRevisionProbe.IsCompatible(first, null, false), "Different compiled revisions reject each other's envelope");
    }
    private static Map CreateMap(int index = 71)
    {
        return new Map { Info = new TestMapInfo { Index = index } };
    }

    private static NPCObject Npc(Map map, uint objectId = 7)
    {
        return new NPCObject
        {
            ObjectID = objectId, Spawned = true, Visible = true,
            CurrentMap = map, CurrentLocation = new Point(317, 42),
            NPCInfo = new TestNpcInfo { Index = 44, NPCName = "铁匠", EntryPage = new object() }
        };
    }

    private static SConnection Connection(Map map)
    {
        return new SConnection { Stage = GameStage.Game, Player = new PlayerObject { CurrentMap = map } };
    }

    private static S.MapNpcListResponse Query(SConnection connection, int id = 1, int map = 71)
    {
        connection.Process(new C.MapNpcListRequest { RequestId = id, MapIndex = map });
        return connection.Last;
    }

    private static void Directory()
    {
        SEnvir.Now = new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);
        Map map = CreateMap();
        NPCObject visible = Npc(map); map.NPCs.Add(visible);
        map.NPCs.Add(Npc(map, 8)); // Same NPCInfo index is still a separate instance.
        map.NPCs.Add(null);
        NPCObject dead = Npc(map); dead.Dead = true; map.NPCs.Add(dead);
        NPCObject hidden = Npc(map); hidden.Visible = false; map.NPCs.Add(hidden);
        NPCObject absent = Npc(map); absent.Spawned = false; map.NPCs.Add(absent);
        NPCObject decoration = Npc(map); decoration.NPCInfo.EntryPage = null; map.NPCs.Add(decoration);
        NPCObject noInfo = Npc(map); noInfo.NPCInfo = null; map.NPCs.Add(noInfo);
        map.NPCs.Add(Npc(CreateMap())); // Same map index, different live map object.
        var connection = Connection(map);
        S.MapNpcListResponse result = Query(connection);
        Require(result.Status == MapNpcListStatus.Success && result.Entries.Count == 2, "Only spawned visible alive interactive current-map NPC instances listed");
        Require(result.RequestId == 1 && result.MapIndex == 71 && !result.ObserverPacket, "Request echoed without broadcasting directory to observers");
        Require(result.Entries[0].Location == visible.CurrentLocation && result.Entries[0].ObjectId == 7 && result.Entries[0].NpcIndex == 44, "Actual instance identity/location used");
        visible.CurrentLocation = new Point(1, 2);
        Require(result.Entries[0].Location == new Point(317, 42), "Snapshot independent of later NPC movement");
        result = Query(connection, 2);
        Require(result.Status == MapNpcListStatus.RateLimited && result.Entries.Count == 0 && result.RequestId == 2, "Rapid repeat rate-limited with empty echoed result");
        SEnvir.Now = SEnvir.Now.AddMilliseconds(999);
        Require(Query(connection, 2).Status == MapNpcListStatus.RateLimited, "One second minimum enforced");
        SEnvir.Now = SEnvir.Now.AddMilliseconds(1);
        Require(Query(connection, 2).Status == MapNpcListStatus.Success, "Retry of throttled request accepted at one-second boundary");
        SEnvir.Now = SEnvir.Now.AddSeconds(1);
        Require(Query(connection, 2).Status == MapNpcListStatus.Success, "Repeated positive request ID echoed after rate-limit interval");
        SEnvir.Now = SEnvir.Now.AddSeconds(1);
        Require(Query(connection, 1).Status == MapNpcListStatus.Success, "Request IDs are correlation tokens, not server replay state");
        SEnvir.Now = SEnvir.Now.AddSeconds(1);
        Require(Query(connection, 3, 99).Status == MapNpcListStatus.Unavailable, "Other map cannot be queried");
        SEnvir.Now = SEnvir.Now.AddSeconds(1);
        Require(Query(connection, 4).Status == MapNpcListStatus.Success, "Valid next request recovers");
        connection.Stage = GameStage.Select;
        connection.Player = null;
        SEnvir.Now = SEnvir.Now.AddSeconds(1);
        Require(Query(connection, 1).Status == MapNpcListStatus.Unavailable, "Logged-out connection cannot query directory");
        connection.Stage = GameStage.Game;
        connection.Player = new PlayerObject { CurrentMap = map };
        Require(Query(connection, 1).Status == MapNpcListStatus.RateLimited, "Per-connection throttle survives character reentry");
        SEnvir.Now = SEnvir.Now.AddSeconds(1);
        result = Query(connection, 1);
        Require(result.Status == MapNpcListStatus.Success && result.RequestId == 1, "Same connection can reenter a character with request ID restarted at 1");
        Require(Query(Connection(CreateMap())).Status == MapNpcListStatus.Success, "Empty current map succeeds");
        foreach (GameStage stage in Enum.GetValues(typeof(GameStage)))
        {
            if (stage == GameStage.Game) continue;
            var other = Connection(map); other.Stage = stage;
            Require(Query(other).Status == MapNpcListStatus.Unavailable, "Non-game/observer stage rejected: " + stage);
        }
        var invalid = Connection(map); invalid.Player.Dead = true;
        Require(Query(invalid).Status == MapNpcListStatus.Unavailable, "Dead player rejected");
        invalid = Connection(map); invalid.Player = null;
        Require(Query(invalid).Status == MapNpcListStatus.Unavailable, "No player rejected");
        Require(Query(Connection(null)).Status == MapNpcListStatus.Unavailable, "No current map rejected");
        Require(Query(Connection(new Map())).Status == MapNpcListStatus.Unavailable, "No map definition rejected");
        Require(Query(Connection(map), 0).Status == MapNpcListStatus.Unavailable, "Nonpositive request rejected");
        Require(Query(Connection(map), -1).Status == MapNpcListStatus.Unavailable, "Negative request rejected");
        var capacity = CreateMap();
        for (uint i = 0; i < 4096; i++) capacity.NPCs.Add(Npc(capacity, i + 1));
        result = Query(Connection(capacity));
        Require(result.Status == MapNpcListStatus.Success && result.Entries.Count == 4096, "Maximum sensible complete directory accepted");
        capacity.NPCs.Add(Npc(capacity, 4097));
        result = Query(Connection(capacity));
        Require(result.Status == MapNpcListStatus.Unavailable && result.Entries.Count == 0, "Oversized directory rejected without misleading truncation");
    }

    private static int Main()
    {
        try
        {
            Serialization(); Compatibility(); Handshake(); ClientHandshake(); Directory();
            Console.WriteLine("PASS: NPC directory protocol/server checks (" + assertions + " assertions).");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}

// Deliberately minimal state fixtures. The production directory handler is compiled
// verbatim into this harness. No dialogue/CheckPage/action API exists on these NPCs,
// ensuring directory generation cannot execute NPC scripts.
namespace Server.Models
{
    public sealed class TestMapInfo { public int Index; }
    public sealed class TestNpcInfo { public int Index; public string NPCName; public object EntryPage; }
    public sealed class Map { public TestMapInfo Info; public readonly List<NPCObject> NPCs = new List<NPCObject>(); }
    public sealed class PlayerObject { public Map CurrentMap; public bool Dead; }
    public sealed class NPCObject
    {
        public uint ObjectID; public bool Spawned, Visible, Dead;
        public Map CurrentMap; public Point CurrentLocation; public TestNpcInfo NPCInfo;
    }
}
namespace Server.Envir
{
    public static class SEnvir { public static DateTime Now; }
    public static class Config { public static bool CheckVersion; public static byte[] ClientHash; }
    public sealed partial class SConnection
    {
        public GameStage Stage; public PlayerObject Player; public S.MapNpcListResponse Last;
        public Packet LastPacket; public G.Disconnect LastDisconnect;
        public void Enqueue(Packet packet) { LastPacket = packet; Last = packet as S.MapNpcListResponse; }
        public void SendDisconnect(G.Disconnect packet) { LastDisconnect = packet; }
    }
}
namespace Client.Controls
{
    public static class DXControl { public static object ActiveScene; }
}
namespace Client.Scenes
{
    public sealed class LoginScene { public int ShowLoginCount; public void ShowLogin() { ShowLoginCount++; } }
}
namespace Client.Envir
{
    public static class Config { public static string Language = "CHINESE"; }
    public static class CEnvir { public static bool WrongVersion; }
}