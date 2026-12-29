using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace OgConect
{
    internal static class ProfileStore
    {
        private const int MaxSize = 2 * 1024 * 1024;
        private const string KeyPath = @"Software\OGSConnect";
        private static readonly byte[] Context = Encoding.UTF8.GetBytes("UnlimitedDevConnect profiles v1");
        private static readonly byte[] RoutingContext = Encoding.UTF8.GetBytes("UD connect routing v1");

        internal static Routing LoadRouting()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(KeyPath))
            {
                object value = key == null ? null : key.GetValue("Routing");
                if (value == null) return new Routing();
                var data = value as byte[];
                if (data == null || data.Length > MaxSize) throw new InvalidDataException();
                byte[] clear = ProtectedData.Unprotect(data, RoutingContext, DataProtectionScope.CurrentUser);
                var settings = new JavaScriptSerializer().Deserialize<Routing>(Encoding.UTF8.GetString(clear));
                settings.Configuration();
                return settings;
            }
        }

        internal static void SaveRouting(Routing settings)
        {
            byte[] clear = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(settings));
            byte[] data = ProtectedData.Protect(clear, RoutingContext, DataProtectionScope.CurrentUser);
            using (var key = Registry.CurrentUser.CreateSubKey(KeyPath))
                key.SetValue("Routing", data, RegistryValueKind.Binary);
        }

        internal static string LoadMinimumVersion()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(KeyPath))
                return key == null ? null : key.GetValue("MinimumVersion", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }

        internal static void SaveMinimumVersion(string version)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(KeyPath))
                key.SetValue("MinimumVersion", version, RegistryValueKind.String);
        }

        internal static bool LoadAutoClock()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(KeyPath))
                return key != null && object.Equals(key.GetValue("AutoClock"), 1);
        }

        internal static void SaveAutoClock(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(KeyPath))
                key.SetValue("AutoClock", enabled ? 1 : 0, RegistryValueKind.DWord);
        }

        internal static Dictionary<string, List<Profile>> Load()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(KeyPath))
            {
                object value = key == null ? null : key.GetValue("Profiles");
                if (value == null) return new Dictionary<string, List<Profile>>(StringComparer.Ordinal);
                byte[] stored = value as byte[];
                if (stored == null) throw new InvalidDataException();
                if (stored.Length > MaxSize) throw new IOException();
                byte[] clear = ProtectedData.Unprotect(stored, Context, DataProtectionScope.CurrentUser);
                return Decode(Encoding.UTF8.GetString(clear));
            }
        }

        internal static Dictionary<string, List<Profile>> Decode(string content)
        {
            var groups = new Dictionary<string, List<Profile>>(StringComparer.Ordinal);
            var parser = new JavaScriptSerializer { MaxJsonLength = MaxSize, RecursionLimit = 6 };
            var saved = parser.Deserialize<Dictionary<string, string[]>>(content);
            foreach (var group in saved)
            {
                if (group.Key.Length != 0 && !ProfileImporter.IsSubscriptionUrl(group.Key))
                    throw new InvalidDataException();
                var profiles = new List<Profile>();
                for (int index = 0; index < group.Value.Length; index += 1000)
                {
                    ImportResult batch = ProfileImporter.Parse(string.Join("\n", group.Value.Skip(index).Take(1000)));
                    if (batch.Rejected != 0) throw new InvalidDataException();
                    profiles.AddRange(batch.Profiles);
                }
                groups[group.Key] = profiles;
            }
            return groups;
        }

        internal static void Save(Dictionary<string, List<Profile>> groups)
        {
            var parser = new JavaScriptSerializer { MaxJsonLength = MaxSize, RecursionLimit = 6 };
            var links = groups.ToDictionary(group => group.Key, group => group.Value.Select(p => p.SourceLink).ToArray());
            byte[] clear = Encoding.UTF8.GetBytes(parser.Serialize(links));
            byte[] encoded = ProtectedData.Protect(clear, Context, DataProtectionScope.CurrentUser);
            if (encoded.Length > MaxSize) throw new IOException();
            using (var key = Registry.CurrentUser.CreateSubKey(KeyPath))
                key.SetValue("Profiles", encoded, RegistryValueKind.Binary);
        }
    }
}
