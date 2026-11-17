using System;
using System.IO;
using BotContracts;

namespace BotService.Configuration
{
    internal static class ConfigurationFile
    {
        internal static BotConfiguration Read(string path)
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 48000) throw new ArgumentException("Configuration file missing or exceeds 48000 bytes.");
            var config = Protocol.Json().Deserialize<BotConfiguration>(File.ReadAllText(file.FullName));
            if (config == null) throw new ArgumentException("Empty bot configuration.");
            config.Validate(); return config;
        }
    }
}
