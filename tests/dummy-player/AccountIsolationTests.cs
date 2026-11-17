using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Linq;
using Library.MirDB;
using Library;
using Library.Network;
using Library.SystemModels;
using MirDB;
using Server.DBModels;
using Server.Envir;
using C = Library.Network.ClientPackets;
using S = Library.Network.ServerPackets;

internal static class AccountIsolationTests
{
    static int checks;
    static void Assert(bool condition, string text) { if (!condition) throw new Exception("FAIL: " + text); checks++; }
    static SConnection Connection()
    {
        // No socket: exercise actual public login dispatch with an isolated outbound packet queue.
        var connection = (SConnection)FormatterServices.GetUninitializedObject(typeof(SConnection));
        connection.Connected = true; connection.SendList = new ConcurrentQueue<Packet>(); connection.Observers = new List<SConnection>();
        return connection;
    }
    static S.Login Login(AccountInfo account, string password, string login)
    {
        var connection = Connection(); SEnvir.Login(new C.Login { EMailAddress = login, Password = password, CheckSum = "fixture" }, connection);
        Packet packet; Assert(connection.SendList.TryDequeue(out packet) && packet is S.Login, "login returns protocol result");
        return (S.Login)packet;
    }
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length != 2) throw new ArgumentException("Explicit isolated root and marker required.");
            string root = Path.GetFullPath(args[0]);
            string temp = Path.GetFullPath(Path.GetTempPath());
            if (!root.StartsWith(temp, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root).StartsWith("ZirconBotAccountTests-", StringComparison.Ordinal) ||
                !File.Exists(Path.Combine(root, ".fixture")) || File.ReadAllText(Path.Combine(root, ".fixture")) != args[1])
                throw new ArgumentException("Refusing a non-fixture data root.");
            string data = Path.Combine(root, "Database") + Path.DirectorySeparatorChar;
            var session = new Session(SessionMode.Both, data, Path.Combine(root, "Backup") + Path.DirectorySeparatorChar) { BackUp = false };
            SEnvir.AccountInfoList = session.GetCollection<AccountInfo>(); SEnvir.CharacterInfoList = session.GetCollection<CharacterInfo>();
            SEnvir.BuffInfoList = session.GetCollection<BuffInfo>(); SEnvir.Random = new Random(1); SEnvir.Now = DateTime.UtcNow;
            Config.AllowLogin = true; Config.MasterPassword = "fixture-master";
            var map = session.GetCollection<MapInfo>().CreateNewObject(); map.FileName = "fixture-not-loadable"; map.Description = "A0 fixture map (no terrain)";
            var npc = session.GetCollection<NPCInfo>().CreateNewObject(); npc.NPCName = "A0FixtureNPC";
            var item = session.GetCollection<ItemInfo>().CreateNewObject(); item.ItemName = "A0FixtureItem";
            var account = SEnvir.AccountInfoList.CreateNewObject(); account.EMailAddress = "fixture@example.com"; account.Activated = true;
            var hash = typeof(SEnvir).GetMethod("CreateHash", BindingFlags.Static | BindingFlags.NonPublic);
            account.Password = (byte[])hash.Invoke(null, new object[] { "Password123" });
            var character = SEnvir.CharacterInfoList.CreateNewObject(); character.CharacterName = "FixtureWarrior"; character.Class = MirClass.Warrior; character.Account = account; character.CurrentMap = map;
            Assert(account.ControlMode == AccountControlMode.Human, "new/default account remains human");
            Assert(Login(account, "Password123", account.EMailAddress).Result == LoginResult.Success, "human password login success"); account.Connection = null;
            Assert(Login(account, Config.MasterPassword, character.CharacterName).Result == LoginResult.Success && account.TempAdmin, "human master-password behavior retained"); account.Connection = null;
            account.Admin = true; account.ControlMode = AccountControlMode.SystemBot;
            Assert(!account.Admin && !account.TempAdmin, "system identity removes persistent and temporary admin"); account.Admin = true; account.TempAdmin = true;
            Assert(!account.Admin && !account.TempAdmin, "system identity refuses admin grants");
            account.WrongPasswordCount = 4; var previous = Connection(); account.Connection = previous;
            Assert(Login(account, "Password123", account.EMailAddress).Result == LoginResult.AccountNotExists, "online unbound system account rejects normal login");
            Assert(Login(account, Config.MasterPassword, character.CharacterName).Result == LoginResult.AccountNotExists, "online system account rejects master password");
            Assert(account.Connection == previous && !previous.Disconnecting && account.WrongPasswordCount == 4 && !account.TempAdmin, "denial occurs before kick/reset/bind/admin side effects");
            account.Connection = null;
            Assert(Login(account, "Password123", account.EMailAddress).Result == LoginResult.AccountNotExists, "offline system account rejects normal login");
            Assert(Login(account, Config.MasterPassword, character.CharacterName).Result == LoginResult.AccountNotExists, "offline system account rejects master password");
            var oldPassword = account.Password; var reset = Connection(); account.ResetKey = "fixture-reset"; account.ResetTime = SEnvir.Now;
            Config.AllowManualResetPassword = true; SEnvir.ResetPassword(new C.ResetPassword { ResetKey = account.ResetKey, NewPassword = "Changed123" }, reset);
            Assert(ReferenceEquals(oldPassword, account.Password) && account.ResetKey == "fixture-reset", "system account reset refuses mutations");
            session.Save(true); Assert(File.Exists(data + "Users.db") && File.Exists(data + "System.db"), "fixture persists only under explicit temporary root");
            var loaded = new Session(SessionMode.Both, data, Path.Combine(root, "Backup") + Path.DirectorySeparatorChar) { BackUp = false };
            var restored = loaded.GetCollection<AccountInfo>()[0];
            Assert(restored.ControlMode == AccountControlMode.SystemBot && !restored.Admin && !restored.TempAdmin, "MirDB system identity survives save/reload");
            Assert(loaded.GetCollection<CharacterInfo>()[0].Account == restored && loaded.GetCollection<CharacterInfo>()[0].Class == MirClass.Warrior, "single warrior association survives reload");
            Assert(loaded.GetCollection<MapInfo>().Count == 1 && loaded.GetCollection<NPCInfo>().Count == 1 && loaded.GetCollection<ItemInfo>().Count == 1, "minimal map/NPC/item model inventory");
            // Produce the pre-ControlMode AccountInfo mapping with the production MirDB serializer.
            // Reflection is confined to this fixture; production persistence is unchanged.
            string legacyRoot = Path.Combine(root, "LegacyDatabase") + Path.DirectorySeparatorChar;
            var legacy = new Session(SessionMode.Both, legacyRoot, Path.Combine(root, "LegacyBackup") + Path.DirectorySeparatorChar) { BackUp = false };
            SEnvir.BuffInfoList = legacy.GetCollection<BuffInfo>();
            var legacyAccount = legacy.GetCollection<AccountInfo>().CreateNewObject(); legacyAccount.EMailAddress = "legacy@example.com"; legacyAccount.Password = (byte[])hash.Invoke(null, new object[] { "Password123" });
            var mappingProperty = typeof(ADBCollection).GetProperty("Mapping", BindingFlags.NonPublic | BindingFlags.Instance);
            var accountMapping = (DBMapping)mappingProperty.GetValue(legacy.GetCollection<AccountInfo>());
            Assert(accountMapping.Properties.RemoveAll(value => value.Property.Name == "ControlMode") == 1, "legacy schema omits new control field");
            var collections = (Dictionary<Type, ADBCollection>)typeof(Session).GetField("Collections", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(legacy);
            var userMappings = collections.Where(pair => Attribute.IsDefined(pair.Key, typeof(UserObject))).Select(pair => (DBMapping)mappingProperty.GetValue(pair.Value)).ToArray();
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer))
            {
                writer.Write(userMappings.Length); foreach (var mapping in userMappings) mapping.Save(writer);
                typeof(Session).GetField("UsersHeader", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(legacy, buffer.ToArray());
            }
            legacy.Save(true);
            var upgraded = new Session(SessionMode.Both, legacyRoot, Path.Combine(root, "LegacyBackup") + Path.DirectorySeparatorChar);
            Assert(upgraded.GetCollection<AccountInfo>()[0].ControlMode == AccountControlMode.Human, "legacy users with missing control field load as Human");
            Console.WriteLine("PASS: " + checks + " account/persistence assertions; no game port, terrain load or live data access."); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
