using System.Collections.Generic;
using System.Drawing;

namespace Library.Network
{
    public enum MapNpcListStatus
    {
        Success,
        Unavailable,
        RateLimited
    }

    public sealed class MapNpcEntry
    {
        public uint ObjectId { get; set; }
        public int NpcIndex { get; set; }
        public string Name { get; set; }
        public Point Location { get; set; }
    }
}

namespace Library.Network.ClientPackets
{
    public sealed class MapNpcListRequest : Packet
    {
        public int RequestId { get; set; }
        public int MapIndex { get; set; }
    }
}

namespace Library.Network.ServerPackets
{
    public sealed class MapNpcListResponse : Packet
    {
        public int RequestId { get; set; }
        public int MapIndex { get; set; }
        public MapNpcListStatus Status { get; set; }
        public List<MapNpcEntry> Entries { get; set; } = new List<MapNpcEntry>();
    }
}