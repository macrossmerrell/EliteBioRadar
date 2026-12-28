using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace EliteBioRadar
{
    // The game censors the ship ID in LoadGame and Loadout ("S****B") but writes it as typed on the SetUserShipName line from when the ship was named.
    internal static class ShipIdentLookup
    {
        // The typed ID for this ship if a naming line matches the censored one, otherwise the censored one.
        public static string Uncensor(string journalDir, long? shipId, string ident)
        {
            if (shipId == null || !ident.Contains('*')) return ident;
            try
            {
                // Newest first: the naming can be any age, and the latest matching one wins.
                foreach (var file in Directory.GetFiles(journalDir, "Journal*.log").OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    string? found = null;
                    using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                    while (reader.ReadLine() is { } line)
                    {
                        if (!line.Contains("\"SetUserShipName\"")) continue;
                        try
                        {
                            var o = JObject.Parse(line);
                            if (o.Value<long?>("ShipID") == shipId && o.Value<string>("UserShipId") is { } typed && Matches(typed, ident)) found = typed;
                        }
                        catch (Newtonsoft.Json.JsonException) { }
                    }
                    if (found != null) return found;
                }
            }
            catch (Exception ex) { Log.Write($"Ship ID lookup skipped: {ex.Message}"); }
            return ident;
        }

        // Same length and the same character wherever the censored one has no asterisk, so an ID from before a rename is not used.
        private static bool Matches(string typed, string censored)
            => typed.Length == censored.Length && censored.Zip(typed).All(p => p.First == '*' || char.ToUpperInvariant(p.First) == char.ToUpperInvariant(p.Second));
    }
}
