using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BotContracts;
using Server.DBModels;
using Server.Envir;
using Server.Models;

namespace Server.Bots
{
    // Game-thread adapter. A persistent, authorized binding is mandatory for every role.
    internal sealed partial class BotWorld : IBotWorld, IBotGameplayWorld, IBotWorldStatus
    {
        sealed class Runtime
        {
            public CharacterInfo Character;
            public SConnection Connection;
            public PlayerObject Player;
            public bool Closing;
            public string LastError, Activity, ActivityReason;
            public uint TargetId;
        }
        readonly Dictionary<long, Runtime> roles = new Dictionary<long, Runtime>();
        readonly int owner = Thread.CurrentThread.ManagedThreadId;
        long revision;
        void Owner()
        { if (Thread.CurrentThread.ManagedThreadId != owner) throw new InvalidOperationException("Bot world accessed outside game thread."); }
        CharacterInfo Find(long id)
        { return SEnvir.CharacterInfoList.Binding.FirstOrDefault(c => c.Index == id); }
        public bool CanControl(long id)
        {
            Owner();
            var character = Find(id);
            if (character == null || !BotIdentity.Controllable(id, Config.BotServiceId)) return false;
            Runtime role;
            if (roles.TryGetValue(id, out role))
                return !role.Closing && role.Character == character && character.Player == role.Player && character.Account.Connection == role.Connection;
            return character.Player == null && character.Account.Connection == null;
        }
        public bool Spawn(long id)
        {
            Owner();
            if (!CanControl(id)) return false;
            if (roles.ContainsKey(id)) return true; // A second command cannot create a second entity.
            if (!Config.AllowStartGame) return false;
            var character = Find(id);
            if (SEnvir.Now - character.LastLogin < Config.RelogDelay) return false;
            var role = new Runtime { Character = character };
            roles.Add(id, role); // Retain ownership even if construction/OnSpawned throws.
            try
            {
                role.Connection = new SConnection(character.Account);
                role.Player = new PlayerObject(character, role.Connection);
                role.Connection.Player = role.Player;
                if (role.Player.StartGame() && role.Player.Node != null &&
                    character.Player == role.Player && role.Connection.Player == role.Player &&
                    role.Connection.Stage == GameStage.Game) return true;
            }
            catch (Exception ex) { LogError(role, ex); }
            // Spawn rollback has no combat grace period; no successful role was published.
            Close(role, true);
            if (IsClosed(role)) roles.Remove(id);
            return false;
        }
        public Observation Observe(long id) { return Observe(id,true); }
        public Observation Observe(long id,bool details)
        {
            Owner();
            Runtime role; roles.TryGetValue(id, out role);
            var player = role?.Player;
            return new Observation { CharacterId = id, Revision = ++revision,
                State = role == null ? "Offline" : role.Closing ? "Closing" : "Online",
                ObjectId = player?.ObjectID ?? 0, MapId = player?.CurrentMap?.Info.Index ?? 0,
                X = player?.CurrentLocation.X ?? 0, Y = player?.CurrentLocation.Y ?? 0,
                HP = player?.CurrentHP ?? 0, Dead = player?.Dead ?? false, Gameplay = !details || player == null || role.Closing ? null : Snapshot(player) };
        }
        static bool IsClosed(Runtime role)
        {
            return role.Connection == null || !role.Connection.Connected && role.Connection.Player == null &&
                (role.Player == null || role.Character.Player != role.Player) && role.Character.Account.Connection != role.Connection && role.Player?.Node == null && (role.Player == null ||
                    role.Player.CurrentMap == null && role.Player.CurrentCell == null &&
                    !SEnvir.Players.Contains(role.Player) && !SEnvir.ActiveObjects.Contains(role.Player) && !SEnvir.Objects.Contains(role.Player));
        }
        static void LogError(Runtime role, Exception ex)
        {
            string error = ex.GetType().Name + ": " + ex.Message;
            if (role.LastError == error) return;
            role.LastError = error;
            SEnvir.Log("Bot lifecycle " + role.Character.Index + ": " + error);
        }
        static void Close(Runtime role, bool immediate)
        {
            role.Closing = true; // A failed cancellation must still fence the role and publish Closing.
            try
            {
                role.Player?.StopInternalIntentions(); // Retry failed cancellation and clear newly received interactions.
                if (role.Connection == null) return;
                if (immediate) role.Connection.Disconnect();
                else role.Connection.TryDisconnect(); // Same combat grace / maximum wait as normal sessions.
            }
            catch (Exception ex) { LogError(role, ex); } // Keep role and fence until a real cleanup succeeds.
        }
        public bool Cleanup(long id)
        {
            Owner(); Runtime role;
            if (!roles.TryGetValue(id, out role)) return true;
            Close(role, false);
            if (!IsClosed(role)) return false;
            roles.Remove(id); scans.Remove(id); mailScans.Remove(id); rolePlans.Remove(id); return true;
        }
        internal void Shutdown()
        {
            Owner();
            foreach (var id in roles.Keys.ToArray())
            {
                Close(roles[id], true); // No game ticks remain; normal StopGame still performs all cleanup.
                if (IsClosed(roles[id])) roles.Remove(id);
            }
            if (roles.Count != 0) throw new InvalidOperationException("Bot cleanup incomplete before final save.");
        }
    }
}
