using System;
using System.Collections.Generic;
using System.Linq;

namespace EliteBioRadar
{
    // ---------------------------------------------------------------
    //  Colony range lookup table  (from BioCSV.csv)
    // ---------------------------------------------------------------
    public static class ColonyRanges
    {
        private static readonly Dictionary<string, int> _ranges =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "Bacterium Aurasus",      500 }, { "Bacterium Cerbrus",     500 },
            { "Bacterium Alcyoneum",    500 }, { "Bacterium Bullaris",    500 },
            { "Bacterium Tela",         500 }, { "Bacterium Vesicula",    500 },
            { "Bacterium Informem",     500 }, { "Bacterium Verrata",     500 },
            { "Bacterium Acies",        500 }, { "Bacterium Scopulum",    500 },
            { "Bacterium Omentum",      500 },
            { "Frutexa Acus",           150 }, { "Frutexa Sponsae",       150 },
            { "Frutexa Metallicum",     150 },
            { "Tussock Ignis",          200 }, { "Tussock Ventusa",       200 },
            { "Tussock Virgam",         200 }, { "Tussock Caputus",       200 },
            { "Tussock Cultro",         200 }, { "Tussock Capillum",      200 },
            { "Tussock Pennata",        200 }, { "Tussock Serrati",       200 },
            { "Tussock Albata",         200 }, { "Tussock Triticum",      200 },
            { "Tubus Compagibus",       800 }, { "Tubus Sororibus",       800 },
            { "Stratum Excutitus",      500 }, { "Stratum Paleas",        500 },
            { "Stratum Tectonicas",     500 },
            { "Concha Labiata",         150 }, { "Concha Renibus",        150 },
            { "Cactoida Vermis",        300 }, { "Cactoida Cortexum",     300 },
            { "Clypeus Lacrimam",       150 }, { "Clypeus Margaritus",    150 },
            { "Osseus Discus",          800 }, { "Osseus Fractus",        800 },
            { "Osseus Pumice",          800 }, { "Osseus Pellebantus",    800 },
            { "Fungoida Stabitis",      300 }, { "Fungoida Setisis",      300 },
            { "Recepta Conditivus",     150 }, { "Recepta Deltahedronix", 150 },
            { "Recepta Umbrux",         150 },
            { "Aleoida Laminiae",       150 }, { "Aleoida Coronamus",     150 },
            { "Aleoida Arcus",          150 }, { "Aleoida Gravis",        150 },
            { "Fonticulua Digitos",     500 }, { "Fonticulua Campestris", 500 },
            { "Fonticulua Lapida",      500 },
        };

        private static readonly Dictionary<string, int> _genusFallback =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "Bacterium",  500 }, { "Frutexa",   150 }, { "Tussock",    200 },
            { "Tubus",      800 }, { "Stratum",   500 }, { "Concha",     150 },
            { "Cactoida",   300 }, { "Clypeus",   150 }, { "Osseus",     800 },
            { "Fungoida",   300 }, { "Recepta",   150 }, { "Aleoida",    150 },
            { "Fonticulua", 500 },
            // Genera that were missing (they fell through to the 150 m default, so e.g. an Electricae ring
            // looked 7x too small): Electricae need a full 1 km between samples, the small plants 100 m.
            { "Electricae", 1000 },
            { "Amphora Plant", 100 }, { "Anemone", 100 }, { "Bioluminescent Anemone", 100 }, { "Bark Mounds", 100 }, { "Brain Tree", 100 },
            { "Crystalline Shards", 100 }, { "Fumerola", 100 }, { "Sinuous Tubers", 100 },
        };

        public static int GetRange(string genus, string species)
        {
            var key = $"{genus} {species}";
            if (_ranges.TryGetValue(key, out var r)) return r;
            if (!string.IsNullOrEmpty(genus) && _genusFallback.TryGetValue(genus, out var gr)) return gr;
            return 150;
        }
    }

    // ---------------------------------------------------------------
    //  A scanned organism location
    // ---------------------------------------------------------------
    public class ScannedOrganism
    {
        public double Latitude   { get; set; }
        public double Longitude  { get; set; }
        public string Genus      { get; set; } = "";
        public string Species    { get; set; } = "";
        public int    ScanCount  { get; set; } = 1;
        public bool   IsComplete { get; set; } = false;  // true = journal confirmed, grey on radar
        public DateTime LastSeen { get; set; } = DateTime.UtcNow;

        public string DisplayName =>
            string.IsNullOrEmpty(Species) || string.Equals(Species, Genus, StringComparison.OrdinalIgnoreCase) ? Genus : $"{Genus} {Species}";

        public int ColonyRange => ColonyRanges.GetRange(Genus, Species);

        // False when this is a synthetic completion record — Analyse fired but all
        // Log/Sample scans were skipped due to no position data (e.g. missing journal).
        // Used to suppress radar rendering while still allowing the Bio Survey to show
        // the genus as complete. Computed from lat/lon so no cache format changes needed.
        public bool HasPosition => Latitude != 0.0 || Longitude != 0.0;
    }

    // ---------------------------------------------------------------
    //  A discovered geological site (from CodexEntry)
    // ---------------------------------------------------------------
    public class ScannedGeoSite
    {
        public double   Latitude    { get; set; }
        public double   Longitude   { get; set; }
        public string   Name        { get; set; } = "";  // localised name e.g. "Water Ice Geyser"
        public int      EntryID     { get; set; }        // deduplicate by EntryID per body
        public long     Payout      { get; set; }        // VoucherAmount from CodexEntry
        public DateTime LastSeen    { get; set; } = DateTime.UtcNow;

        // Wiki URL lookup
        private static readonly Dictionary<string, string> _wikiSlugs =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Fumarole",          "Fumarole" },
            { "Ice Fumarole",      "Ice_Fumarole" },
            { "Gas Vent",          "Gas_Vent" },
            { "Geyser",            "Geyser" },
            { "Ice Geyser",        "Ice_Geyser" },
            { "Water Geyser",      "Geyser" },
            { "Water Ice Geyser",  "Ice_Geyser" },
            { "Lava Spout",        "Lava_Spout" },
        };

        public string WikiUrl
        {
            get
            {
                // Try exact match first, then partial
                foreach (var kvp in _wikiSlugs)
                    if (Name.IndexOf(kvp.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                        return $"https://elite-dangerous.fandom.com/wiki/{kvp.Value}";
                return $"https://elite-dangerous.fandom.com/wiki/{Uri.EscapeDataString(Name.Replace(" ", "_"))}";
            }
        }
    }


    // ---------------------------------------------------------------
    //  A remembered surface point — ship touchdown or a parked SRV
    // ---------------------------------------------------------------
    public class AnchorPoint
    {
        public double Latitude  { get; set; }
        public double Longitude { get; set; }
    }

    public class EliteStatus
    {
        public uint   Flags        { get; set; }
        public uint   Flags2       { get; set; }
        public double Latitude     { get; set; }
        public double Longitude    { get; set; }
        public double Altitude     { get; set; }
        public double Heading      { get; set; }
        public string BodyName     { get; set; } = "";
        public double PlanetRadius { get; set; }
        public double FuelMain      { get; set; }
        public double FuelReservoir { get; set; }
        public double Cargo         { get; set; }   // tonnes aboard the vehicle the commander is in (the ship's hold only while in the ship)
        // On-foot readings from Status.json (zero while in a ship): suit temperature in kelvin, oxygen and health as 0..1.
        public double SuitTemperatureK { get; set; }
        public double Oxygen { get; set; }
        public double Health { get; set; }
        // Numeric enum of which full-screen game panel has focus (galaxy map, system map,
        // FSS, etc.) — Frontier doesn't publish an authoritative list, so this is our best
        // read of it; verify/correct against Log.Write's GuiFocus line the first time the
        // FSS scanner is actually opened with this build running (see ReadStatus).
        public int    GuiFocus      { get; set; }

        // Elite Dangerous Status.json Flags bitmasks
        public bool Docked      => (Flags & (1u << 0))  != 0;
        public bool ScoopingFuel => (Flags & (1u << 11)) != 0;
        public bool Landed      => (Flags & (1u << 1))  != 0;
        public bool Supercruise => (Flags & (1u << 4))  != 0;
        public bool FsdCooldown => (Flags & (1u << 18)) != 0;   // the FSD is cooling down after a jump (cannot charge yet)
        public bool MassLocked  => (Flags & (1u << 16)) != 0;   // the FSD is mass locked (a station, a large ship or a planet is too near)
        public bool AnalysisMode => (Flags & (1u << 27)) != 0;   // the HUD is in Analysis mode (clear: Combat mode)
        public bool LandingGearDown => (Flags & (1u << 2)) != 0;   // the landing gear is down (clear: retracted)
        public bool HardpointsDeployed => (Flags & (1u << 6)) != 0;   // the hardpoints are out (clear: retracted)
        public bool CargoScoopDeployed => (Flags & (1u << 9)) != 0;   // the cargo scoop is out (clear: retracted)
        public bool LightsOn => (Flags & (1u << 8)) != 0;   // the ship's or SRV's lights are on
        public bool SrvHighBeam => (Flags & (1u << 31)) != 0;   // the SRV's lights are on high beam
        public bool FlightAssistOff => (Flags & (1u << 5)) != 0;   // flight assist is off (clear: on)
        public bool NightVisionOn => (Flags & (1u << 28)) != 0;   // night vision is on
        public bool ShieldsUp => (Flags & (1u << 3)) != 0;   // shields are up
        public bool SrvDriveAssist => (Flags & (1u << 15)) != 0;   // SRV drive assist is on
        public bool SrvHandbrake => (Flags & (1u << 12)) != 0;   // SRV handbrake is on
        public bool SrvTurretRetracted => (Flags & (1u << 14)) != 0;   // SRV turret is retracted because the SRV is close to the ship (not the player's own toggle)
        public bool SrvTurretView => (Flags & (1u << 13)) != 0;   // the player is in the SRV's turret view (the turret is deployed)
        public bool SilentRunning => (Flags & (1u << 10)) != 0;   // silent running is on
        public bool Overheating => (Flags & (1u << 20)) != 0;   // heat above 100%
        public bool BeingInterdicted => (Flags & (1u << 23)) != 0;   // an interdiction is under way
        public string HeadlightMode => !LightsOn ? "OFF" : SrvHighBeam ? "HIGH" : "ON";
        public bool InSRV       => (Flags & (1u << 26)) != 0;
        public bool InFighter   => (Flags & (1u << 25)) != 0;
        // Bit 21 per the Status.json docs (bit 19 is Low Fuel); confirmed on a live landed ship.
        public bool HasLatLong  => (Flags & (1u << 21)) != 0;
        public bool OnFoot      => (Flags2 & (1u << 0)) != 0;
        public bool LowOxygen   => (Flags2 & (1u << 6)) != 0;   // Flags2 bit 6 per the Status.json docs (not yet confirmed in play)
        public bool LowHealth   => (Flags2 & (1u << 7)) != 0;   // Flags2 bit 7 per the Status.json docs (not yet confirmed in play)
        public int  HeatTier    => (Flags2 & (1u << 11)) != 0 ? 2 : (Flags2 & (1u << 9)) != 0 ? 1 : 0;    // Flags2 bits 9 hot, 11 very hot per the Status.json docs (not yet confirmed in play)
        public int  ColdTier    => (Flags2 & (1u << 10)) != 0 ? 2 : (Flags2 & (1u << 8)) != 0 ? 1 : 0;    // Flags2 bits 8 cold, 10 very cold
        // Set specifically for an actual hyperspace charge-up — distinct from Flags bit17
        // "FsdCharging", which is ambiguous (also set for a plain supercruise charge).
        public bool FsdHyperdriveCharging => (Flags2 & (1u << 19)) != 0;
        public bool ScoActive => (Flags2 & (1u << 20)) != 0;   // supercruise overcharge (SCO) is engaged (Flags2 bit 20, 0x00100000, per the community journal docs; bit 21 is Supercruise Assist)
        public bool SupercruiseAssist => (Flags2 & (1u << 21)) != 0;   // supercruise assist is engaged (Flags2 bit 21, per the community journal docs; not yet confirmed in play)
        // The ambiguous one — true while charging for EITHER a hyperspace jump or a plain
        // supercruise entry. Combined with !FsdHyperdriveCharging elsewhere to isolate "just
        // charging to leave a body via supercruise" (e.g. ascending back out through an
        // atmosphere) from "charging an actual hyperspace jump while sitting on the surface"
        // (Odyssey allows both from a landed position, and only this combination tells them
        // apart).
        public bool FsdChargingAny => (Flags & (1u << 17)) != 0;
        // Confirmed against a real captured glide (2026-08-29): Flags2 gains this bit the
        // instant Supercruise drops on final approach, and loses it again the instant normal
        // powered flight resumes — a real, always-available start/end signal, no altitude
        // fallback needed despite Frontier not documenting a dedicated journal event for it.
        public bool IsGliding    => (Flags2 & (1u << 12)) != 0;

        // True when we have any positional data (flag OR non-zero coords)
        public bool HasPosition => HasLatLong || Latitude != 0 || Longitude != 0;
    }

    // ---------------------------------------------------------------
    //  Info panel: STAR / PLANET / DESTINATION / RADAR mode
    // ---------------------------------------------------------------
    public enum InfoPanelMode { Radar, Star, Planet, Destination, Deorbit, FssScanner }

    // A ring, from a Scan event's Rings[] array (present on both stars and planets)
    public class RingInfo
    {
        public string Name      { get; set; } = "";
        public string RingClass { get; set; } = ""; // eRingClass_Icy/MetalRich/Metalic/Rocky (exact in-game spelling)
        // Real inner/outer radius in metres, straight off the Scan event — drives the actual
        // ring geometry (scaled against the body's own Radius) instead of an arbitrary band.
        public double InnerRad { get; set; }
        public double OuterRad { get; set; }
    }

    // One material's hotspot count within a ring — from a SAASignalsFound event whose BodyName
    // is the ring itself (e.g. "...2 A Ring"), confirmed against real 2024 journal data. Distinct
    // signal shape from the planet-surface Bio/Geo/Mining signals: here Type IS the raw material
    // name directly ("Alexandrite", "LowTemperatureDiamond"), not a localised "$SAA_SignalType_*;"
    // key, so it's parsed and stored separately (EliteWatcherService.RingHotspots) rather than
    // folding into BodyScanDetail's signal counts.
    public class RingHotspotSignal
    {
        public string Material { get; set; } = "";
        public int    Count    { get; set; }
    }

    // Physical detail from a star or planet Scan event. One class covers both —
    // IsStar discriminates which half of the fields is populated.
    public class BodyScanDetail
    {
        public string BodyName { get; set; } = "";
        public bool   IsStar   { get; set; }
        public bool   LitByTts { get; set; }   // set by LightingFor: the star that lights this body is a T Tauri star (they tint pink-mauve in game)
        public bool   IsBelt   { get; set; } // asteroid belt cluster (BodyName contains "Belt Cluster") — no StarType/PlanetClass
        // From the Scan event's own BodyID/Parents[0] — real parent-child hierarchy straight
        // from the game, no guessing. ParentBodyID is -1 when there's no immediate parent
        // (Parents missing/empty) or it couldn't be parsed. IsMoon is true specifically when
        // the immediate parent is another planet rather than the star — used by the FSS
        // Scanner to auto-zoom to a moon's parent planet.
        public int  BodyID       { get; set; } = -1;
        public int  ParentBodyID { get; set; } = -1;
        public bool IsMoon       { get; set; }
        // BodyID of the {"Null":N} barycenter entry that sits ahead of the real Planet/Star parent
        // in Parents. Bodies sharing one (and having a real parent) orbit each other — binary,
        // trinary, ... -1 when the body orbits its parent directly.
        public int  BarycenterID { get; set; } = -1;
        // The LAST {"Null":N} in Parents: the outermost barycenter, e.g. the whole system's own centre for a star that itself orbits a smaller barycenter
        // (real: Qiedea MX-T d3-2 AB 3, Parents [{"Null":21},{"Null":0}], pairs with AB 4 around 21, and 21 orbits 0 with the other stars). -1 when none.
        public int  OuterBarycenterID { get; set; } = -1;
        // A {"Null":N} listed BEFORE the real Planet/Star parent: the body shares that barycentre with a partner (Parents [{"Null":1},{"Star":0}]). Unlike BarycenterID this is -1 for a body whose Null comes after its star (a planet of a star that itself orbits a barycentre). Used to give pair partners one look family.
        public int  PairBarycenterID  { get; set; } = -1;
        public string ScanType { get; set; } = ""; // informational tag only ("AutoScan"/"Detailed"), not a completeness signal
        public bool   IsMapped { get; set; } // DSS-mapped this session (SAAScanComplete) — a later, distinct milestone than a Detailed scan

        // Star fields
        public string StarType          { get; set; } = "";
        public int    Subclass          { get; set; }
        public double StellarMass       { get; set; }
        public double Radius            { get; set; }
        public double AbsoluteMagnitude { get; set; }
        public double AgeMY             { get; set; }
        public string Luminosity        { get; set; } = ""; // short string enum e.g. "Va"
        public double RotationPeriod    { get; set; }
        public double AxialTilt         { get; set; }   // radians, as the journal gives it (stars only for now)
        public double DistanceFromArrivalLS { get; set; } // from the Scan event: light-seconds from the arrival (primary) star

        // Planet fields
        public string PlanetClass      { get; set; } = "";
        public string AtmosphereType   { get; set; } = ""; // short enum ("None" when absent) — drives the atmosphere halo
        // Gas giants never get a discrete AtmosphereType at all (confirmed against real scan
        // data — the field is simply absent), only this composition list — so anything reading
        // AtmosphereType alone for a gas giant always saw "None", even on a real, thick
        // hydrogen/helium atmosphere. Ordered as the game reports it (roughly descending %).
        public List<(string Name, double Percent)> AtmosphereComposition { get; set; } = new();
        public string Volcanism        { get; set; } = "";
        public double SurfaceGravity   { get; set; }
        public double SurfacePressure  { get; set; }
        public bool   TidalLock        { get; set; }
        public string TerraformState   { get; set; } = ""; // "Terraformable" or ""
        public bool   Landable         { get; set; }
        public double IceComposition   { get; set; }
        public double RockComposition  { get; set; }
        public double MetalComposition { get; set; }
        // Planet mass in Earth masses, from the Scan event's own "MassEM" — feeds the System
        // Scan window's exploration value estimate (the standard k + 3*k*mass^0.2/5.3 formula
        // needs it; nothing else in the app used mass before this, so it was never parsed).
        public double MassEM { get; set; }
        // From the Scan event's own "WasDiscovered"/"WasMapped" booleans — whether anyone
        // (any commander, not just you) had already found/mapped this body before your scan.
        // Null when the Scan event predates this field or wasn't a real body scan; false is a
        // real, meaningful "nobody had" rather than "unknown".
        public bool? WasDiscovered { get; set; }
        public bool? WasMapped     { get; set; }
        // From the Scan event's own "WasFootfalled" - whether anyone had already walked on this
        // body before the scan (planets only; null when the event lacks the field). Like the two
        // above, "anyone" includes you - see DiscoveryIndex.IsFootfalledByOther for telling them apart.
        public bool? WasFootfalled { get; set; }
        // Real per-body surface materials (only present when Landable), ordered as the game
        // reports them (descending %) — drives the terrain renderer's surface tint (e.g. High
        // Metal Content's rust/ochre comes from its own real iron/nickel/sulphur mix, not a
        // fixed palette).
        public List<(string Name, double Percent)> Materials { get; set; } = new();

        // Shared
        public double SurfaceTemperature { get; set; }
        // Real orbital distance from the Scan event, in metres — drives the FSS Scanner's ring
        // placement (bucketed into distance bands, see RingForDistance in MainWindow.xaml.cs)
        // instead of the arbitrary scan-order slot it used before.
        public double SemiMajorAxis { get; set; }
        // The rest of the Scan event's orbit (System Map window): degrees for the angles, seconds for the period. MeanAnomaly is the body's place on
        // its orbit at ScanTime (the event's timestamp), so the map can place it where it is now. OrbitalPeriod 0 = no orbit given (the arrival star).
        public double Eccentricity       { get; set; }
        public double OrbitalInclination { get; set; }
        public double Periapsis          { get; set; }
        public double AscendingNode      { get; set; }
        public double MeanAnomaly        { get; set; }
        public double OrbitalPeriod      { get; set; }
        public DateTime ScanTime         { get; set; }
        // Parents exactly as the game lists them, nearest first: ("Null"|"Planet"|"Star"|"Ring", BodyID). Empty for the system's root body.
        public List<(string Kind, int Id)> ParentChain { get; set; } = new();
        public List<RingInfo> Rings      { get; set; } = new();
        public int BioSignalCount { get; set; }
        public int GeoSignalCount { get; set; }
        // From the "$PlanetaryMiningLocation_Name;" signal type (FSSBodySignals/SAASignalsFound)
        // — a new-update surface signal, same shape as Bio/Geo. Only a count from orbit; there's
        // no per-instance discovery event confirmed yet (nobody's actually visited one to capture
        // it), so there's no lat/lon-level data behind this the way KnownGeoSites has for geo.
        public int MiningSignalCount { get; set; }

        // Shallow copy — used when a field (e.g. IsMapped) needs to change on an already-stored
        // detail without mutating the same object in place, since the UI debounces re-renders
        // by reference equality against the last-rendered detail.
        public BodyScanDetail Clone() => (BodyScanDetail)MemberwiseClone();
    }

    // One hop in the plotted route (from NavRoute.json), with computed distance
    public class RouteHop
    {
        public string   StarSystem         { get; set; } = "";
        public long     SystemAddress      { get; set; }
        public double[] StarPos            { get; set; } = new double[3];
        public string   StarClass          { get; set; } = "";
        public double   DistanceFromPrevLy { get; set; } // computed, not present in the file
    }

    // DESTINATION-mode snapshot: FSDTarget + Loadout (jump range/fuel capacity) + live Status.json fuel + NavRoute
    public class DestinationInfo
    {
        public string NextSystem            { get; set; } = "";
        public string StarClass             { get; set; } = "";
        public int    RemainingJumpsInRoute { get; set; }
        public double MaxJumpRange          { get; set; } // as reported by the last Loadout event — goes stale between Loadouts
        public double CurrentJumpRange      { get; set; } // recalculated from current fuel/mass each Status.json tick
        public double FuelMain              { get; set; }
        public double FuelReservoir         { get; set; }
        public bool   FuelKnown             { get; set; }   // false until the tank has been read aboard the ship (app started on foot, in the SRV or with the game closed)
        public double CargoTons             { get; set; }   // the ship's hold, from Status.json's Cargo while aboard
        public double FuelCapacityMain      { get; set; }
        public double RemainingDistanceLy   { get; set; } // sum of hop distances
        public int    TotalRouteJumps       { get; set; } // total systems in the plotted route, incl. origin
        public double TotalRouteLy          { get; set; } // total route distance, fixed at first sighting
        public List<RouteHop> Hops          { get; set; } = new(); // remaining hops only (from NavRoute.json, current position onward)
        public List<RouteHop> FullRouteHops { get; set; } = new(); // entire route incl. already-passed hops — from RouteCache, for display

        // FSD stats used to recalculate CurrentJumpRange; parsed from Loadout's Modules array
        // (engineered "FSDOptimalMass"/"MaxFuelPerJump" modifiers override the stock table values).
        public double UnladenMass           { get; set; }
        public double FsdOptimalMass        { get; set; }
        public double FsdFuelMul            { get; set; }
        public double FsdFuelPower          { get; set; }
        public double FsdMaxFuelPerJump     { get; set; }
        public double GuardianBoosterBonusLy { get; set; }
    }

    // ---------------------------------------------------------------
    //  ScanOrganic journal event
    // ---------------------------------------------------------------
    public class JournalOrganic
    {
        public string Event               { get; set; } = "";
        public string Genus               { get; set; } = "";
        public string Species             { get; set; } = "";
        public string Genus_Localised     { get; set; } = "";
        public string Species_Localised   { get; set; } = "";
        public string ScanType            { get; set; } = "";  // "Log", "Sample", "Analyse"
        public double Latitude            { get; set; }
        public double Longitude           { get; set; }
        public string SystemBody          { get; set; } = "";
    }
}
