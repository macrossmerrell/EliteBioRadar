using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace EliteBioRadar
{
    public class CachedOrganism
    {
        public double   Latitude   { get; set; }
        public double   Longitude  { get; set; }
        public string   Genus      { get; set; } = "";
        public string   Species    { get; set; } = "";
        public int      ScanCount  { get; set; }
        public bool     IsComplete { get; set; }
        public DateTime LastSeen   { get; set; }
    }

    public class CachedGeoSite
    {
        public double   Latitude  { get; set; }
        public double   Longitude { get; set; }
        public string   Name      { get; set; } = "";
        public int      EntryID   { get; set; }
        public long     Payout    { get; set; }
        public DateTime LastSeen  { get; set; }
    }

    // A Notable Stellar Phenomena find (Anomaly / Mineral Formation / Mollusc / Plant /
    // Seed Pod) — same dedup-by-EntryID shape as CachedGeoSite.
    public class CachedPhenomenon
    {
        public string   Name     { get; set; } = "";
        public string   Category { get; set; } = "";
        public int      EntryID  { get; set; }
        public DateTime LastSeen { get; set; }
    }

    public class CachedBodyData
    {
        public int                     BiologyCount  { get; set; }
        public int                     GeologyCount  { get; set; }
        public bool                    WasFootfalled { get; set; }
        public List<string>            KnownGenera   { get; set; } = new();
        public List<CachedOrganism>    Scans         { get; set; } = new();

        // Sampling that has started but not finished (a Log or Sample with no Analyse yet). A journal replay cannot rebuild these: ScanOrganic carries no position,
        // so a restart used to lose them and the next Sample then showed as the first dot.
        public List<CachedOrganism>    InProgress    { get; set; } = new();
        public List<CachedGeoSite>     GeoSites      { get; set; } = new();
        public List<CachedPhenomenon>  Phenomena     { get; set; } = new();
        public AnchorPoint?            ShipAnchor    { get; set; }
        public AnchorPoint?            SrvAnchor     { get; set; }

        // Star system this body belongs to. Defaults to "" for cache files written
        // before this field existed — safe, since Newtonsoft.Json just leaves it
        // at the default when deserializing older data. Populated by
        // JournalHistoryScanner; live gameplay tracking does not set this yet.
        public string                  System        { get; set; } = "";

        // A body is either a star or a planet, never both — plain scalars here,
        // unlike Scans/GeoSites which need lists because a body can hold many.
        // All from the Scan journal event via JournalHistoryScanner.
        public string?                 StarType      { get; set; }
        public int?                    StarSubclass  { get; set; }
        public string?                 PlanetClass   { get; set; }
        public string                  TerraformState{ get; set; } = "";
        public bool                    Landable      { get; set; }
        public bool?                   WasDiscovered { get; set; }

        // When the Scan event that produced the star/planet fields above actually
        // happened in-game — unlike Scans/GeoSites/Phenomena, which each already
        // carry their own LastSeen, this scalar data had no timestamp until the
        // lifetime/trip range filter needed one to filter by.
        public DateTime?               ScannedAt     { get; set; }

        // When this body was FIRST reported as footfalled — deliberately separate
        // from ScannedAt. A world is usually footfalled once and never rescanned
        // again, while ScannedAt keeps advancing on totally unrelated later scans
        // of the same body from other sessions. Filtering "Footfalled only" by
        // ScannedAt was excluding worlds the player had genuinely walked on, just
        // because their last classification scan happened to predate the range.
        public DateTime?               FootfallAt    { get; set; }
    }

    public class LoadedBodyData
    {
        public int                     BiologyCount  { get; set; }
        public int                     GeologyCount  { get; set; }
        public bool                    WasFootfalled { get; set; }
        public List<string>            KnownGenera   { get; set; } = new();
        public List<ScannedOrganism>   Organisms     { get; set; } = new();
        public List<ScannedGeoSite>    GeoSites      { get; set; } = new();
        public List<CachedPhenomenon>  Phenomena     { get; set; } = new();
        public AnchorPoint?            ShipAnchor    { get; set; }
        public AnchorPoint?            SrvAnchor     { get; set; }
        public string                  System        { get; set; } = "";

        public string?                 StarType      { get; set; }
        public int?                    StarSubclass  { get; set; }
        public string?                 PlanetClass   { get; set; }
        public string                  TerraformState{ get; set; } = "";
        public bool                    Landable      { get; set; }
        public bool?                   WasDiscovered { get; set; }
        public DateTime?               ScannedAt     { get; set; }
        public DateTime?               FootfallAt    { get; set; }
    }

    public static class ScanCache
    {
        private static readonly string _path = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "EliteBioRadar.cache.json");

        private static readonly object _lock = new();

        // Bumped when a save changes how many genera on a body are fully sampled, so a window showing scan progress (System Scan's "all biologicals scanned" badge) can tell the
        // saved data changed and refresh.
        public static int Version { get; private set; }

        // ---------------------------------------------------------------
        public static (string BodyName, LoadedBodyData Data) LoadLastActiveBody()
        {
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    if (all.Count == 0) return ("", new LoadedBodyData());

                    var best = all
                        .Where(kvp => kvp.Value.Scans.Count > 0 || kvp.Value.InProgress.Count > 0)
                        .OrderByDescending(kvp => kvp.Value.Scans.Concat(kvp.Value.InProgress).Max(o => o.LastSeen))
                        .FirstOrDefault();

                    if (best.Key == null) return ("", new LoadedBodyData());

                    Log.Write($"ScanCache.LoadLastActiveBody: '{best.Key}' bio={best.Value.BiologyCount} scans={best.Value.Scans.Count}");
                    return (best.Key, ToLoaded(best.Value));
                }
            }
            catch (Exception ex)
            {
                Log.Write($"ScanCache.LoadLastActiveBody error: {ex.Message}");
                return ("", new LoadedBodyData());
            }
        }

        // ---------------------------------------------------------------
        public static LoadedBodyData LoadForBody(string bodyName)
        {
            if (string.IsNullOrEmpty(bodyName)) return new LoadedBodyData();
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    if (!all.TryGetValue(bodyName, out var cached)) return new LoadedBodyData();
                    Log.Write($"ScanCache: loaded '{bodyName}' bio={cached.BiologyCount} genera={cached.KnownGenera.Count} scans={cached.Scans.Count}");
                    return ToLoaded(cached);
                }
            }
            catch (Exception ex)
            {
                Log.Write($"ScanCache.LoadForBody error: {ex.Message}");
                return new LoadedBodyData();
            }
        }

        // ---------------------------------------------------------------
        // Every cached body, keyed by body name — used by the Scan Log to
        // aggregate the whole lifetime library rather than a single body.
        public static Dictionary<string, LoadedBodyData> LoadAll()
        {
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    return all.ToDictionary(kvp => kvp.Key, kvp => ToLoaded(kvp.Value),
                        StringComparer.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex)
            {
                Log.Write($"ScanCache.LoadAll error: {ex.Message}");
                return new Dictionary<string, LoadedBodyData>(StringComparer.OrdinalIgnoreCase);
            }
        }

        // ---------------------------------------------------------------
        public static void ClearAll()
        {
            try
            {
                lock (_lock)
                {
                    WriteAll(new Dictionary<string, CachedBodyData>(StringComparer.OrdinalIgnoreCase));
                    Log.Write("ScanCache: cleared entire cache");
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.ClearAll error: {ex.Message}"); }
        }

        // ---------------------------------------------------------------
        public static void SaveForBody(string bodyName, IEnumerable<ScannedOrganism> organisms,
                                       int biologyCount = 0, IEnumerable<string>? knownGenera = null,
                                       bool wasFootfalled = false, string? system = null)
        {
            if (string.IsNullOrEmpty(bodyName)) return;
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();

                    // Preserve existing bio count, genera and footfall if not provided
                    all.TryGetValue(bodyName, out var existing);
                    int bioCount    = biologyCount > 0 ? biologyCount : existing?.BiologyCount ?? 0;
                    var genera      = knownGenera?.ToList() ?? existing?.KnownGenera ?? new List<string>();
                    bool footfalled = wasFootfalled || existing?.WasFootfalled == true;
                    var systemName  = !string.IsNullOrEmpty(system) ? system : existing?.System ?? "";

                    var toSave = organisms
                        .Where(o => o.IsComplete)  // never cache incomplete scans
                        .GroupBy(o => $"{o.Genus}|{o.Latitude:F4}|{o.Longitude:F4}|{o.ScanCount}")
                        .Select(g => g.OrderByDescending(o => o.LastSeen).First())
                        .Select(o => new CachedOrganism
                        {
                            Latitude   = o.Latitude,
                            Longitude  = o.Longitude,
                            Genus      = o.Genus,
                            Species    = o.Species,
                            ScanCount  = o.ScanCount,
                            IsComplete = true,
                            LastSeen   = o.LastSeen,
                        }).ToList();

                    // Unfinished sampling is kept apart from the completed scans, so nothing that reads Scans mistakes it for a finished genus.
                    var inProgress = organisms
                        .Where(o => !o.IsComplete)
                        .Select(o => new CachedOrganism
                        {
                            Latitude = o.Latitude, Longitude = o.Longitude, Genus = o.Genus, Species = o.Species,
                            ScanCount = o.ScanCount, IsComplete = false, LastSeen = o.LastSeen,
                        }).ToList();

                    if (toSave.Count == 0 && inProgress.Count == 0 && bioCount == 0 && genera.Count == 0 && existing?.ShipAnchor == null && existing?.SrvAnchor == null)
                        all.Remove(bodyName);
                    else
                    {
                        var data = new CachedBodyData
                        {
                            BiologyCount  = bioCount,
                            WasFootfalled = footfalled,
                            KnownGenera   = genera,
                            Scans         = toSave,
                            InProgress    = inProgress,
                            System        = systemName,
                        };
                        // Everything this save doesn't set is kept: it used to build the record afresh and so dropped the ship and SRV positions (real: Qiedea YM-Q d6-27
                        // ABC 2 c, the SHIP dot vanished after a scan), the phenomena and the star/planet details.
                        CopyUntouched(existing, data);
                        all[bodyName] = data;
                    }

                    WriteAll(all);
                    int doneBefore = existing?.Scans.Where(o => o.IsComplete).Select(o => o.Genus).Distinct(StringComparer.OrdinalIgnoreCase).Count() ?? 0;
                    int doneAfter  = toSave.Select(o => o.Genus).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                    if (doneAfter != doneBefore) Version++;   // only a change in fully-sampled genera matters to the windows that watch this
                    Log.Write($"ScanCache: saved '{bodyName}' bio={bioCount} genera={genera.Count} scans={toSave.Count}");
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.SaveForBody error: {ex.Message}"); }
        }

        // ---------------------------------------------------------------
        // Both knownGenera and wasFootfalled are nullable:
        //   - Pass knownGenera = null to preserve whatever the cache already has
        //     (use this when saving from FSSBodySignals where no Genuses array exists,
        //      or when the event body isn't the body we're currently tracking).
        //   - Pass wasFootfalled = null to preserve cached FF.
        //     When a value IS passed, FF is sticky-true: once true in cache it stays true,
        //     since First Footfall is a game permanence that can never be undone.
        public static void SaveBodyMeta(string bodyName, int biologyCount,
                                        IEnumerable<string>? knownGenera = null,
                                        bool? wasFootfalled = null)
        {
            if (string.IsNullOrEmpty(bodyName)) return;
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    all.TryGetValue(bodyName, out var existing);

                    // FF: sticky-true. Never demote true→false from any source.
                    bool finalFF = wasFootfalled.HasValue
                        ? ((existing?.WasFootfalled == true) || wasFootfalled.Value)
                        : (existing?.WasFootfalled ?? false);

                    // KnownGenera: preserve existing if caller passes null
                    var finalGenera = knownGenera?.ToList()
                                      ?? existing?.KnownGenera
                                      ?? new List<string>();

                    var data = new CachedBodyData
                    {
                        BiologyCount  = biologyCount > 0 ? biologyCount : existing?.BiologyCount ?? 0,
                        WasFootfalled = finalFF,
                        KnownGenera   = finalGenera,
                        Scans         = existing?.Scans ?? new List<CachedOrganism>(),
                        InProgress    = existing?.InProgress ?? new List<CachedOrganism>(),
                        System        = existing?.System ?? "",
                    };
                    CopyUntouched(existing, data);   // keep the anchors, phenomena and star/planet details (see SaveForBody)
                    all[bodyName] = data;
                    WriteAll(all);
                    Log.Write($"ScanCache: saved meta '{bodyName}' bio={biologyCount} ff={finalFF} (FFarg={(wasFootfalled.HasValue ? wasFootfalled.Value.ToString() : "null")})");
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.SaveBodyMeta error: {ex.Message}"); }
        }

        // The fields the organism / meta saves don't own, carried from the old record into the rebuilt one.
        private static void CopyUntouched(CachedBodyData? from, CachedBodyData to)
        {
            if (from == null) return;
            to.GeologyCount   = from.GeologyCount;
            to.GeoSites       = from.GeoSites ?? new List<CachedGeoSite>();
            to.Phenomena      = from.Phenomena ?? new List<CachedPhenomenon>();
            to.ShipAnchor     = from.ShipAnchor;
            to.SrvAnchor      = from.SrvAnchor;
            to.StarType       = from.StarType;
            to.StarSubclass   = from.StarSubclass;
            to.PlanetClass    = from.PlanetClass;
            to.TerraformState = from.TerraformState;
            to.Landable       = from.Landable;
            to.WasDiscovered  = from.WasDiscovered;
            to.ScannedAt      = from.ScannedAt;
            to.FootfallAt     = from.FootfallAt;
        }

        // ---------------------------------------------------------------
        public static void ClearGenus(string bodyName, string genus)
        {
            if (string.IsNullOrEmpty(bodyName)) return;
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    if (!all.TryGetValue(bodyName, out var cached)) return;
                    cached.Scans.RemoveAll(c => string.Equals(c.Genus, genus, StringComparison.OrdinalIgnoreCase));
                    cached.InProgress?.RemoveAll(c => string.Equals(c.Genus, genus, StringComparison.OrdinalIgnoreCase));
                    all[bodyName] = cached;
                    WriteAll(all);
                    Log.Write($"ScanCache: cleared genus {genus} from '{bodyName}'");
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.ClearGenus error: {ex.Message}"); }
        }

        // ---------------------------------------------------------------
        public static void SaveGeoSite(string bodyName, ScannedGeoSite site, int geoCount, string? system = null)
        {
            if (string.IsNullOrEmpty(bodyName)) return;
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    all.TryGetValue(bodyName, out var existing);
                    var data = existing ?? new CachedBodyData();

                    // Deduplicate by EntryID
                    data.GeoSites ??= new List<CachedGeoSite>();
                    if (!data.GeoSites.Any(g => g.EntryID == site.EntryID))
                    {
                        data.GeoSites.Add(new CachedGeoSite
                        {
                            Latitude  = site.Latitude,
                            Longitude = site.Longitude,
                            Name      = site.Name,
                            EntryID   = site.EntryID,
                            Payout    = site.Payout,
                            LastSeen  = site.LastSeen,
                        });
                    }
                    if (geoCount > 0) data.GeologyCount = geoCount;
                    if (!string.IsNullOrEmpty(system)) data.System = system;
                    all[bodyName] = data;
                    WriteAll(all);
                    Log.Write($"ScanCache: saved geo site '{site.Name}' on '{bodyName}'");
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.SaveGeoSite error: {ex.Message}"); }
        }

        // ---------------------------------------------------------------
        //  Notable Stellar Phenomena finds — same dedup-by-EntryID shape as geo sites.
        public static void SavePhenomenon(string bodyName, CachedPhenomenon phenomenon, string? system = null)
        {
            if (string.IsNullOrEmpty(bodyName)) return;
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    all.TryGetValue(bodyName, out var existing);
                    var data = existing ?? new CachedBodyData();

                    data.Phenomena ??= new List<CachedPhenomenon>();
                    if (!data.Phenomena.Any(p => p.EntryID == phenomenon.EntryID))
                        data.Phenomena.Add(phenomenon);

                    if (!string.IsNullOrEmpty(system)) data.System = system;
                    all[bodyName] = data;
                    WriteAll(all);
                    Log.Write($"ScanCache: saved phenomenon '{phenomenon.Name}' on '{bodyName}'");
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.SavePhenomenon error: {ex.Message}"); }
        }

        // ---------------------------------------------------------------
        //  Single read-modify-write for an entire batch of bodies — used by
        //  JournalHistoryScanner, which otherwise would call the per-body Save*
        //  methods above tens of thousands of times (once per journal line),
        //  each doing its own full-file read+write. That doesn't scale: with a
        //  cache of thousands of bodies, per-line writes turn a "Scan All" into
        //  a many-minute operation. This does exactly one read and one write for
        //  the whole import, no matter how much journal history it covers.
        //
        //  `pending` values only need to carry what was learned THIS pass — this
        //  merges them onto whatever already exists per body, using the same
        //  dedupe/preserve-if-empty rules as the individual Save* methods above.
        public static void SaveBulk(Dictionary<string, CachedBodyData> pending)
        {
            if (pending.Count == 0) return;
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    foreach (var kvp in pending)
                    {
                        all.TryGetValue(kvp.Key, out var existing);
                        var merged = existing ?? new CachedBodyData();
                        var incoming = kvp.Value;

                        if (incoming.Scans.Count > 0)
                        {
                            foreach (var org in incoming.Scans)
                            {
                                if (!merged.Scans.Any(o =>
                                        string.Equals(o.Genus, org.Genus, StringComparison.OrdinalIgnoreCase) &&
                                        string.Equals(o.Species, org.Species, StringComparison.OrdinalIgnoreCase)))
                                    merged.Scans.Add(org);
                            }
                        }
                        if (incoming.KnownGenera.Count > 0)
                            merged.KnownGenera = merged.KnownGenera
                                .Union(incoming.KnownGenera, StringComparer.OrdinalIgnoreCase).ToList();

                        foreach (var site in incoming.GeoSites)
                            if (!merged.GeoSites.Any(g => g.EntryID == site.EntryID))
                                merged.GeoSites.Add(site);

                        foreach (var p in incoming.Phenomena)
                            if (!merged.Phenomena.Any(x => x.EntryID == p.EntryID))
                                merged.Phenomena.Add(p);

                        if (!string.IsNullOrEmpty(incoming.StarType))       merged.StarType       = incoming.StarType;
                        if (incoming.StarSubclass.HasValue)                 merged.StarSubclass   = incoming.StarSubclass;
                        if (!string.IsNullOrEmpty(incoming.PlanetClass))   merged.PlanetClass    = incoming.PlanetClass;
                        if (!string.IsNullOrEmpty(incoming.TerraformState)) merged.TerraformState = incoming.TerraformState;
                        if (incoming.Landable)                              merged.Landable       = true;
                        if (incoming.WasDiscovered.HasValue)                merged.WasDiscovered  = incoming.WasDiscovered;
                        if (incoming.ScannedAt.HasValue)                    merged.ScannedAt      = incoming.ScannedAt;
                        // Earliest-wins, unlike ScannedAt — we want the first time this
                        // body was footfalled, not whatever the most recent import saw.
                        if (incoming.FootfallAt.HasValue &&
                            (!merged.FootfallAt.HasValue || incoming.FootfallAt.Value < merged.FootfallAt.Value))
                            merged.FootfallAt = incoming.FootfallAt;
                        merged.WasFootfalled = merged.WasFootfalled || incoming.WasFootfalled;
                        if (!string.IsNullOrEmpty(incoming.System))         merged.System         = incoming.System;

                        all[kvp.Key] = merged;
                    }
                    WriteAll(all);
                    Log.Write($"ScanCache.SaveBulk: merged {pending.Count} bodies in one write");
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.SaveBulk error: {ex.Message}"); }
        }

        // ---------------------------------------------------------------
        public static void SaveGeoCount(string bodyName, int geoCount)
        {
            if (string.IsNullOrEmpty(bodyName) || geoCount <= 0) return;
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    all.TryGetValue(bodyName, out var existing);
                    var data = existing ?? new CachedBodyData();
                    data.GeologyCount = geoCount;
                    data.GeoSites   ??= new List<CachedGeoSite>();
                    all[bodyName] = data;
                    WriteAll(all);
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.SaveGeoCount error: {ex.Message}"); }
        }

        // ---------------------------------------------------------------
        public static void SaveShipAnchor(string bodyName, double lat, double lon)
        {
            if (string.IsNullOrEmpty(bodyName)) return;
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    all.TryGetValue(bodyName, out var existing);
                    var data = existing ?? new CachedBodyData();
                    data.ShipAnchor = new AnchorPoint { Latitude = lat, Longitude = lon };
                    all[bodyName] = data;
                    WriteAll(all);
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.SaveShipAnchor error: {ex.Message}"); }
        }

        public static void ClearShipAnchor(string bodyName)
        {
            if (string.IsNullOrEmpty(bodyName)) return;
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    if (!all.TryGetValue(bodyName, out var existing) || existing.ShipAnchor == null) return;
                    existing.ShipAnchor = null;
                    all[bodyName] = existing;
                    WriteAll(all);
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.ClearShipAnchor error: {ex.Message}"); }
        }

        // ---------------------------------------------------------------
        public static void SaveSrvAnchor(string bodyName, double lat, double lon)
        {
            if (string.IsNullOrEmpty(bodyName)) return;
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    all.TryGetValue(bodyName, out var existing);
                    var data = existing ?? new CachedBodyData();
                    data.SrvAnchor = new AnchorPoint { Latitude = lat, Longitude = lon };
                    all[bodyName] = data;
                    WriteAll(all);
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.SaveSrvAnchor error: {ex.Message}"); }
        }

        public static void ClearSrvAnchor(string bodyName)
        {
            if (string.IsNullOrEmpty(bodyName)) return;
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    if (!all.TryGetValue(bodyName, out var existing) || existing.SrvAnchor == null) return;
                    existing.SrvAnchor = null;
                    all[bodyName] = existing;
                    WriteAll(all);
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.ClearSrvAnchor error: {ex.Message}"); }
        }

        // ---------------------------------------------------------------
        public static void ClearBody(string bodyName)
        {
            if (string.IsNullOrEmpty(bodyName)) return;
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    if (all.Remove(bodyName))
                    {
                        WriteAll(all);
                        Log.Write($"ScanCache: cleared body '{bodyName}'");
                    }
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.ClearBody error: {ex.Message}"); }
        }

        // ---------------------------------------------------------------
        public static void RemoveOrganism(string bodyName, ScannedOrganism org)
        {
            if (string.IsNullOrEmpty(bodyName)) return;
            try
            {
                lock (_lock)
                {
                    var all = ReadAll();
                    if (!all.TryGetValue(bodyName, out var cached)) return;
                    cached.Scans.RemoveAll(c =>
                        string.Equals(c.Genus, org.Genus, StringComparison.OrdinalIgnoreCase) &&
                        Math.Abs(c.Latitude  - org.Latitude)  < 0.0001 &&
                        Math.Abs(c.Longitude - org.Longitude) < 0.0001);
                    all[bodyName] = cached;
                    WriteAll(all);
                }
            }
            catch (Exception ex) { Log.Write($"ScanCache.RemoveOrganism error: {ex.Message}"); }
        }

        // ---------------------------------------------------------------
        private static LoadedBodyData ToLoaded(CachedBodyData cached)
        {
            return new LoadedBodyData
            {
                BiologyCount  = cached.BiologyCount,
                GeologyCount  = cached.GeologyCount,
                WasFootfalled = cached.WasFootfalled,
                KnownGenera   = cached.KnownGenera.ToList(),
                Organisms     = cached.Scans.Select(c => new ScannedOrganism
                {
                    Latitude   = c.Latitude,
                    Longitude  = c.Longitude,
                    Genus      = c.Genus,
                    Species    = c.Species,
                    ScanCount  = c.ScanCount,
                    IsComplete = c.IsComplete || c.ScanCount >= 3,
                    LastSeen   = c.LastSeen,
                })
                // Sampling in progress when the app last ran: only recent, and only for a genus with no finished record (a finished one supersedes it).
                .Concat((cached.InProgress ?? new List<CachedOrganism>())
                    .Where(c => (DateTime.UtcNow - c.LastSeen).TotalHours < 12 &&
                                !cached.Scans.Any(s => s.IsComplete && string.Equals(s.Genus, c.Genus, StringComparison.OrdinalIgnoreCase)))
                    .Select(c => new ScannedOrganism
                    {
                        Latitude = c.Latitude, Longitude = c.Longitude, Genus = c.Genus, Species = c.Species,
                        ScanCount = c.ScanCount, IsComplete = false, LastSeen = c.LastSeen,
                    })).ToList(),
                GeoSites = (cached.GeoSites ?? new List<CachedGeoSite>()).Select(g => new ScannedGeoSite
                {
                    Latitude  = g.Latitude,
                    Longitude = g.Longitude,
                    Name      = g.Name,
                    EntryID   = g.EntryID,
                    Payout    = g.Payout,
                    LastSeen  = g.LastSeen,
                }).ToList(),
                Phenomena = (cached.Phenomena ?? new List<CachedPhenomenon>()).ToList(),
                ShipAnchor = cached.ShipAnchor,
                SrvAnchor  = cached.SrvAnchor,
                System     = cached.System,
                StarType       = cached.StarType,
                StarSubclass   = cached.StarSubclass,
                PlanetClass    = cached.PlanetClass,
                TerraformState = cached.TerraformState,
                Landable       = cached.Landable,
                WasDiscovered  = cached.WasDiscovered,
                ScannedAt      = cached.ScannedAt,
                FootfallAt     = cached.FootfallAt,
            };
        }

        // ---------------------------------------------------------------
        // The cache lives in memory: reading it used to parse the whole file and every save used to rewrite it, all on whichever thread asked - and the journal thread asks while it holds the organism
        // list's lock, which the radar's refresh tick also needs, so each scan stalled the UI (and the animations) for the length of a disk round trip. Now the file is only read once, and written
        // from a timer shortly after the last change (and when the app closes). Everything here still runs under _lock.
        private static Dictionary<string, CachedBodyData>? _mem;
        private static bool _savePending;
        private static System.Threading.Timer? _saveTimer;
        private static readonly object _fileLock = new();

        static ScanCache() { AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush(); }

        private static Dictionary<string, CachedBodyData> ReadAll()
        {
            _mem ??= ReadFromDisk();
            // A copy of the table, so a caller that changes it and then fails never leaves half an edit behind; the bodies in it are shared, as every caller writes the table back after changing one.
            return new Dictionary<string, CachedBodyData>(_mem, StringComparer.OrdinalIgnoreCase);
        }

        // Writes the file now if a change is waiting for the timer (app exit, window close).
        public static void Flush()
        {
            string? json = null;
            lock (_lock)
            {
                if (!_savePending || _mem == null) return;
                _savePending = false;
                json = JsonConvert.SerializeObject(_mem, Formatting.Indented);
            }
            lock (_fileLock)
            {
                try { AtomicFile.WriteAllText(_path, json); return; }
                catch (Exception ex) { Log.Write($"ScanCache.Flush error: {ex.Message}"); }
            }
            lock (_lock) { _savePending = true; _saveTimer?.Change(5000, System.Threading.Timeout.Infinite); }   // still unsaved: try again shortly
        }

        private static Dictionary<string, CachedBodyData> ReadFromDisk()
        {
            if (!File.Exists(_path))
                return new Dictionary<string, CachedBodyData>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var json = File.ReadAllText(_path);
                // Try new format first
                var result = JsonConvert.DeserializeObject<Dictionary<string, CachedBodyData>>(json);
                if (result != null) return result;
            }
            catch (Exception newFormatEx)
            {
                // Old format was List<CachedOrganism> per body — migrate it
                try
                {
                    var json = File.ReadAllText(_path);
                    var old = JsonConvert.DeserializeObject<Dictionary<string, List<CachedOrganism>>>(json);
                    if (old != null)
                    {
                        var migrated = old.ToDictionary(
                            kvp => kvp.Key,
                            kvp => new CachedBodyData { Scans = kvp.Value },
                            StringComparer.OrdinalIgnoreCase);
                        WriteAll(migrated);
                        Log.Write("ScanCache: migrated old cache format");
                        return migrated;
                    }
                }
                catch (Exception oldFormatEx)
                {
                    // Real bug this fixed: both parse attempts failing used to fall straight
                    // through to an empty dictionary with NO log entry at all — a corrupted
                    // file (e.g. from a kill mid-write, now prevented by AtomicFile, but this
                    // still matters for any other corruption source) silently read as "no
                    // history", and the next save then overwrote the file with just whatever
                    // accumulated afterward, permanently losing everything that was there
                    // with zero trace. Loud on purpose — this should never happen quietly.
                    Log.Write($"ScanCache.ReadAll: FAILED TO PARSE {_path} in either format — " +
                        $"treating as empty (real data may be lost if this file had content). " +
                        $"New-format error: {newFormatEx.Message} | Old-format error: {oldFormatEx.Message}");
                }
            }
            return new Dictionary<string, CachedBodyData>(StringComparer.OrdinalIgnoreCase);
        }

        private static void WriteAll(Dictionary<string, CachedBodyData> data)
        {
            _mem = data;
            if (_savePending) return;   // the timer already armed will write this change too
            _savePending = true;
            _saveTimer ??= new System.Threading.Timer(_ => Flush(), null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
            _saveTimer.Change(500, System.Threading.Timeout.Infinite);
        }
    }
}
