using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace EliteBioRadar
{
    // Every scan value the journals on this PC record, for the Scan Log's Totals tab: system scans (one value per body, valued as the trip total values them)
    // and biology (one value per completed analysis, first footfall judged from that body's own Scan line). Estimates of what was scanned, not of what was sold.
    public sealed class TotalsHistory
    {
        public List<(DateTime At, double Value)> Bodies { get; } = new();
        public List<(DateTime At, long Value)> Species { get; } = new();

        public static TotalsHistory Read(string journalDir)
        {
            var result = new TotalsHistory();
            if (string.IsNullOrEmpty(journalDir) || !Directory.Exists(journalDir)) return result;

            var details = new Dictionary<string, BodyScanDetail>(StringComparer.OrdinalIgnoreCase);
            var scannedAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            var mapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unwalked = new HashSet<(long, int)>();

            foreach (var file in Directory.GetFiles(journalDir, "Journal.*.log").OrderByJournalDate())
            {
                try
                {
                    using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                    while (reader.ReadLine() is { } line)
                    {
                        bool isScan = line.Contains("\"event\":\"Scan\""), isMap = line.Contains("\"event\":\"SAAScanComplete\""), isBio = line.Contains("\"event\":\"ScanOrganic\"");
                        if (!isScan && !isMap && !isBio) continue;
                        JObject obj;
                        try { obj = JObject.Parse(line); } catch (Newtonsoft.Json.JsonException) { continue; }
                        var at = obj["timestamp"]?.Value<DateTime?>()?.ToUniversalTime() ?? DateTime.MinValue;

                        if (isBio)
                        {
                            if (obj.Value<string>("ScanType") != "Analyse") continue;
                            var name = obj.Value<string>("Species_Localised") ?? obj.Value<string>("Genus_Localised") ?? "";
                            bool first = unwalked.Contains((obj.Value<long?>("SystemAddress") ?? 0, obj.Value<int?>("Body") ?? -1));
                            result.Species.Add((at, PayoutData.GetValue(name, first)));
                            continue;
                        }

                        var body = obj.Value<string>("BodyName");
                        if (string.IsNullOrEmpty(body)) continue;
                        if (isMap) { mapped.Add(body); continue; }
                        if (obj.Value<bool?>("WasFootfalled") == false) unwalked.Add((obj.Value<long?>("SystemAddress") ?? 0, obj.Value<int?>("BodyID") ?? -1));
                        details[body] = EliteWatcherService.ParseBodyScanDetail(obj, body, obj["StarType"] != null);
                        if (!scannedAt.ContainsKey(body)) scannedAt[body] = at;
                    }
                }
                catch (Exception ex) { Log.Write($"TotalsHistory: skipped {Path.GetFileName(file)} - {ex.Message}"); }
            }

            foreach (var (name, detail) in details)
            {
                if (mapped.Contains(name)) detail.IsMapped = true;
                var (value, _) = ScanValueEstimator.Estimate(detail);
                if (value > 0) result.Bodies.Add((scannedAt[name], value));
            }
            return result;
        }
    }
}
