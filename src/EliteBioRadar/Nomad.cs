using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace EliteBioRadar
{
    // The Nomad (vessel type "lander01") is reported by the game as an SRV: Embark and Disembark carry "SRV": true. Only its vehicle ID gives it away, learnt
    // from the lines that name its type (LaunchVessel, RestockVehicle, SetUserShipName). Embark / Disembark lines for that ID are tagged "Nomad": true.
    internal sealed class NomadTracker
    {
        private readonly HashSet<long> _ids = new();

        // Whether the commander is in the Nomad, going by the lines seen so far.
        public bool Aboard { get; private set; }

        public static bool IsNomadType(string? type) => string.Equals(type, "lander01", StringComparison.OrdinalIgnoreCase);

        // The startup replay only feeds some lines through the watcher, so read the naming lines from the recent journals directly (oldest first).
        public void Prime(string latestFile)
        {
            try
            {
                var dir = Path.GetDirectoryName(latestFile);
                if (string.IsNullOrEmpty(dir)) return;
                foreach (var file in Directory.GetFiles(dir, "Journal*.log").OrderByDescending(File.GetLastWriteTimeUtc).Take(20).Reverse())
                {
                    using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                    while (reader.ReadLine() is { } line)
                    {
                        if (!line.Contains("lander0") && !line.Contains("\"LaunchSRV\"") && !line.Contains("\"DockSRV\"") && !line.Contains("\"Embark\"") && !line.Contains("\"Disembark\"")) continue;
                        try { var o = JObject.Parse(line); Observe(o.Value<string>("event") ?? "", o); } catch (Newtonsoft.Json.JsonException) { }
                    }
                }
            }
            catch (Exception ex) { Log.Write($"Nomad lookup skipped: {ex.Message}"); }
        }

        public void Observe(string evt, JObject obj)
        {
            long? id = obj.Value<long?>("ID") ?? obj.Value<long?>("ShipID");
            if (id != null)
                lock (_ids)
                {
                    if (IsNomadType(obj.Value<string>("VesselType") ?? obj.Value<string>("Type") ?? obj.Value<string>("Ship"))) _ids.Add(id.Value);
                    else if (evt == "LaunchSRV") _ids.Remove(id.Value);   // an SRV has taken that number
                    else if (evt is "Embark" or "Disembark" && obj.Value<bool?>("SRV") == true && _ids.Contains(id.Value)) obj["Nomad"] = true;
                }

            if (evt == "Embark") Aboard = obj.Value<bool?>("Nomad") == true;
            else if (evt is "Disembark" or "LaunchSRV" or "DockSRV") Aboard = false;
            else if (evt == "LaunchVessel" && IsNomadType(obj.Value<string>("VesselType")) && obj.Value<bool?>("PlayerControlled") != false) Aboard = true;
        }
    }
}
