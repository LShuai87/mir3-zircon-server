using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Client.Models.Combat;
using Library;

namespace Client.Envir
{
    public static class AutoCombatSettingsStore
    {
        public static string ProfileKey(string endpoint, int character)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(endpoint.Trim().ToLowerInvariant() + ":" + character)))
                    .Replace("-", "").ToLowerInvariant();
        }
        public static string FileName(string endpoint, int character) => Path.Combine("Data", "AutoCombat", "v1", ProfileKey(endpoint, character) + ".json");
        public static AutoCombatSettings Load(string endpoint, int character, MirClass type)
        {
            try
            {
                var file = FileName(endpoint, character);
                if (!File.Exists(file) || new FileInfo(file).Length > 32768) return AutoCombatSettings.Defaults(type);
                var settings = new JavaScriptSerializer().Deserialize<AutoCombatSettings>(File.ReadAllText(file, Encoding.UTF8));
                if (settings == null || settings.SchemaVersion != 1 || settings.Class != type) return AutoCombatSettings.Defaults(type);
                settings.Normalize(type); return settings;
            }
            catch (IOException) { return AutoCombatSettings.Defaults(type); }
            catch (UnauthorizedAccessException) { return AutoCombatSettings.Defaults(type); }
            catch (ArgumentException) { return AutoCombatSettings.Defaults(type); }
            catch (InvalidOperationException) { return AutoCombatSettings.Defaults(type); }
        }
        public static bool Save(string endpoint, int character, AutoCombatSettings settings)
        {
            string file = FileName(endpoint, character), temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(settings), new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(temporary, file, null);
                else File.Move(temporary, file);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
