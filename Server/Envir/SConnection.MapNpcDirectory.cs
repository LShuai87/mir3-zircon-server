using System;
using System.Collections.Generic;
using Library;
using Library.Network;
using Server.Models;
using C = Library.Network.ClientPackets;
using S = Library.Network.ServerPackets;

namespace Server.Envir
{
    public sealed partial class SConnection
    {
        private DateTime nextMapNpcListTime;
        private const int MaximumMapNpcEntries = 4096;

        public void Process(C.MapNpcListRequest p)
        {
            var response = new S.MapNpcListResponse
            {
                RequestId = p.RequestId,
                MapIndex = p.MapIndex,
                Status = MapNpcListStatus.Unavailable,
                // A directory response belongs to its requester, never observers.
                ObserverPacket = false
            };

            if (SEnvir.Now < nextMapNpcListTime)
            {
                response.Status = MapNpcListStatus.RateLimited;
                Enqueue(response);
                return;
            }
            nextMapNpcListTime = SEnvir.Now.AddSeconds(1);

            Map map = Player?.CurrentMap;
            if (Stage != GameStage.Game || Player == null || Player.Dead ||
                map == null || map.Info == null || map.Info.Index != p.MapIndex)
            {
                Enqueue(response);
                return;
            }

            // Request IDs are opaque correlation tokens. A newly entered game
            // scene may restart at 1 on the same connection; stale responses are
            // rejected by the client's request ID + map epoch mapping.
            if (p.RequestId <= 0)
            {
                Enqueue(response);
                return;
            }
            var entries = new List<MapNpcEntry>();
            foreach (NPCObject npc in map.NPCs)
            {
                if (npc == null || !npc.Spawned || !npc.Visible || npc.Dead ||
                    npc.CurrentMap != map || npc.NPCInfo?.EntryPage == null) continue;

                // Never return a silently truncated "all NPCs" directory.
                if (entries.Count == MaximumMapNpcEntries)
                {
                    Enqueue(response);
                    return;
                }

                entries.Add(new MapNpcEntry
                {
                    ObjectId = npc.ObjectID,
                    NpcIndex = npc.NPCInfo.Index,
                    Name = npc.NPCInfo.NPCName ?? string.Empty,
                    Location = npc.CurrentLocation
                });
            }

            response.Status = MapNpcListStatus.Success;
            response.Entries = entries;
            Enqueue(response);
        }
    }
}