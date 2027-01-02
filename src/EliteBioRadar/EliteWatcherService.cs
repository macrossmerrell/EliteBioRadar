using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace EliteBioRadar
{
    public class StatusUpdatedEventArgs : EventArgs { public EliteStatus Status { get; set; } = new(); }
    public class OrganismScannedEventArgs : EventArgs { public ScannedOrganism Organism { get; set; } = new(); }
    public class BodyChangedEventArgs : EventArgs { public string BodyName { get; set; } = ""; public int BioCount { get; set; } public int GeoCount { get; set; } }

    public class EliteWatcherService : IDisposable
    {
        public event EventHandler<StatusUpdatedEventArgs>?   StatusUpdated;
        public event EventHandler<OrganismScannedEventArgs>? OrganismScanned;
        public event EventHandler<BodyChangedEventArgs>?     BodyChanged;

        // Info panel (STAR/PLANET/DESTINATION) — live-session-only state, not persisted to ScanCache
        // Ship/SRV/foot events (gear, lights, scoop, liftoff, boarding ...) for the Radar chip and any later animation screen.
        public ShipEventDetector ShipEvents { get; } = new();
        public event EventHandler? StarScanUpdated;
        // Raised once, live only, when the arrival star's automatic scan says nobody had discovered the system (system name, star type).
        public event Action<string, string>? SystemFirstDiscovered;
        // The commander's ship touched down on a planet (body name, "LABEL=value|..." stats) / docked (station name, stats). Live events only; see ProcessJournalLine.
        public event Action<string, string>? ShipLanded;
        public event Action<string, string>? ShipDocked;
        public event Action<string>? JumpChargeStarted;        // (next system, or "") a hyperspace charge began in space; live only
        public event Action? JumpChargeCancelled;              // that charge ended without the drive firing
        public event Action? HyperspaceJumpStarted;            // the journal's StartJump: the drive fired and the countdown begins
        private DateTime _jumpChargeBeganAt = DateTime.MinValue;
        public event Action<string, string>? FuelScoopStarted;   // (star name, "TYPE=..|~STAR=..") the scoop began working at a star; live only
        public event Action? FuelScoopEnded;
        private bool _wasScooping;
        public event Action<bool>? HudModeChanged;   // (analysis) the commander switched the HUD between Combat and Analysis mode; live only
        public event Action<bool>? GearChanged;   // (down) the landing gear went down or came up; live only
        public event Action<bool>? HardpointsChanged;   // (deployed) the hardpoints went out or came in; live only
        public event Action<bool>? CargoScoopChanged;   // (deployed) the cargo scoop went out or came in; live only
        public event Action<string>? HeadlightsChanged;   // ("OFF" / "ON" / "HIGH") the lights changed; live only
        private string? _wasLights;
        public event Action<bool>? NightVisionChanged;   // (on) night vision went on or off; live only
        public event Action<bool>? ShieldsChanged;   // (up) shields went up or down; live only
        public event Action<string>? FuelWarning;   // ("LOW" below 25%, "CRITICAL" below 10%) fuel dropped to a worse level; live only
        private int? _fuelLevel;
        public event Action<bool>? DriveAssistChanged;   // (on) SRV drive assist went on or off; live only
        public event Action<bool>? HandbrakeChanged;   // (on) SRV handbrake went on or off; live only
        private bool? _wasHandbrake;
        public event Action<bool>? TurretChanged;   // (deployed) SRV turret deployed or retracted; live only
        private bool? _wasTurretDeployed;
        private bool? _wasDriveAssist;
        public event Action<bool>? SilentRunningChanged;   // (on) silent running went on or off; live only
        private bool? _wasSilentRunning;
        public event Action? InterdictionStarted;   // an interdiction began; live only
        private bool? _wasInterdicted;
        private DateTime _lastInterdictionBanner = DateTime.MinValue;
        public event Action? OverheatStarted;   // heat went above 100%; live only
        public event Action<string, string>? DockingResponse;   // (station, "REQUESTED" / "GRANTED|pad" / "DENIED|reason" / "UNDOCKED") live only
        // The journal's DockingDenied reasons in words for the plate (an unknown one is split at its capitals).
        private static string DockingDeniedText(string reason) => reason switch
        {
            "NoSpace" => "NO SPACE",
            "TooLarge" => "TOO LARGE",
            "Hostile" => "HOSTILE",
            "Offences" => "OFFENCES",
            "Distance" => "TOO FAR",
            "ActiveFighter" => "FIGHTER DEPLOYED",
            "RestrictedAccess" => "RESTRICTED ACCESS",
            "" or "NoReason" => "NO REASON GIVEN",
            _ => System.Text.RegularExpressions.Regex.Replace(reason, "(?<=[a-z])(?=[A-Z])", " ").ToUpperInvariant()
        };
        public event Action<bool>? FsdCooldownChanged;  // (cooling) the FSD began cooling after a jump, or finished and is ready; live only
        private bool? _wasCooldown;
        public event Action<bool>? MassLockChanged;  // (locked) the FSD became mass locked or the lock cleared; live only
        private bool? _wasMassLocked;
        private DateTime _lastMassLockAnim = DateTime.MinValue;
        // Mass lock flips often near stations and other ships, so plays are at least 4 s apart.
        private DateTime _lastUndockedAt = DateTime.MinValue;   // the journal's Undocked; leaving a station always clears the mass lock, which the Undocked animation already covers
        private void RaiseMassLock(bool locked)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastMassLockAnim).TotalSeconds < 4) return;
            if (!locked && (now - _lastUndockedAt).TotalSeconds < 5) return;
            _lastMassLockAnim = now;
            MassLockChanged?.Invoke(locked);
        }
        public event Action<bool>? FighterLaunched;  // (player controlled) the journal's LaunchFighter; live only
        public event Action? FighterRecovered;        // the journal's DockFighter; live only
        public event Action<bool>? FighterLost;       // (true = rebuilt) the journal's FighterDestroyed / FighterRebuilt; live only
        public event Action<string, double>? VitalsLow;   // ("OXYGEN" or "HEALTH", level 0..1) the suit's oxygen or the commander's health fell low on foot; live only
        public event Action<bool, int, double>? ThermalWarning;   // (hot?, level 1 or 2, suit kelvin) the suit is too hot or too cold on foot; live only
        public event Action<bool, string, int, int>? ColonyRangeChanged;   // (entered?, organism, range metres, next sample number) the commander left / re-entered an unfinished sample's colony range on foot or in the SRV; live only
        private bool? _colonyInside; private ScannedOrganism? _colonyOrg; private string _colonyBody = ""; private int _colonyDotTotal = -1; private DateTime _colonyLastSample, _lastColonyBanner;
        private int? _heatTierPrev, _coldTierPrev; private int _heatTierFired, _coldTierFired; private DateTime _lastHeatBanner, _lastColdBanner;
        private bool? _wasLowO2, _wasLowHealth;
        private DateTime _lastLowO2, _lastLowHealth;
        private const double HullDamagedAt = 0.75, HullCriticalAt = 0.25;
        private double _hullHealth = 1;   // the ship's hull, 0..1, from Loadout and HullDamage
        public event Action<int, double, double>? HullThresholdCrossed;   // (1 damaged / 2 critical, hull before, hull after) the hull fell through a threshold; live only
        private readonly Dictionary<string, int> _liveSampleSeq = new(StringComparer.OrdinalIgnoreCase);   // genus -> samples taken so far this sequence, for the sample animation
        public event Action<int, string>? OrganismSampleTaken;  // (stage 1-3 sample taken, 4 = analysed / genus complete; species name) a live ScanOrganic
        public event Action<string, bool>? SrvChanged;   // (SRV name, true = deployed / false = recovered) the journal's LaunchSRV / DockSRV; live only
        public event Action<string, int>? FssCompleted;   // (system, body count) the journal's FSSAllBodiesFound; live only
        public event Action<string, string, string>? CodexEntryFound;   // (entry name, category, sub-category) the journal's CodexEntry with IsNewEntry; live only
        public event Action<int, long, long, long>? ExplorationSold;   // (systems sold, base value, bonus, total) the journal's SellExplorationData / MultiSellExplorationData; live only
        public event Action<string>? EngineerEvent;   // the detail for the engineer animation: a module engineered (EngineerCraft), an engineer unlocked or ranked up (EngineerProgress); live only
        public event Action<string>? CombatAlertEvent;   // the detail for the combat alert animation: ATTACK (UnderAttack), LOCK (ShipTargetted, first lock) or SCAN (Scanned); each limited so a fight is not a stream of animations; live only
        public event Action<string>? WingCrewEvent;   // the detail for the wing / crew animation: INVITE, ADD, JOIN, LEAVE (WingInvite / WingAdd / WingJoin / WingLeave) or CREW (CrewMemberJoins); live only
        public event Action<string>? OrganicSoldEvent;   // the detail for the exobiology sold animation (SellOrganicData): count|first species|base value|bonus; live only
        public event Action<string>? CargoSoldEvent;   // the detail for the trade profit animation (MarketSell): item|tonnes|average price paid|sold price per tonne; live only, skipped when no purchase price is known
        public event Action<string>? CrimeEvent;   // the detail for the crime animation: FINE / WANTED (CommitCrime, at most one every 6 s) or PAID (PayFines / PayBounties); live only
        private DateTime _lastCrimeAlert = DateTime.MinValue;
        public event Action<string>? DiscoveryScanEvent;   // the detail for the discovery scan animation (FSSDiscoveryScan, the honk): bodyCount|system; live only
        public event Action<string>? MiningEvent;   // the detail for the mining animation (ProspectedAsteroid / AsteroidCracked / MiningRefined): PROSPECT|grade|mat:pct;... / CRACKED| / REFINED|item|tonnes; live only
        public event Action? SelfDestructEvent;   // the commander started the self destruct (SelfDestruct, no fields); live only
        public event Action<string>? VoucherEvent;   // the detail for the vouchers redeemed animation (RedeemVoucher): type|amount|faction;faction; live only
        public event Action<string>? SearchRescueEvent;   // the detail for the search and rescue animation (SearchAndRescue): RESCUE|RECOVER|count|item|reward; live only
        public event Action<string>? ShipCallEvent;   // the detail for the ship dismissed / recalled animation (Liftoff / Touchdown with PlayerControlled false): DISMISS or RECALL; live only
        public event Action<string>? ShipLandedEvent;   // the unmanned ship has touched down after a recall (Touchdown with PlayerControlled false): ON or OFF = the ship's shields as last seen while flying it; live only
        private bool _shipShieldsUp = true;   // the ship's shields as last seen while the player was in it (Status.json describes the SRV or suit once away from the ship)
        public event Action<string>? NavBeaconEvent;   // the detail for the nav beacon animation (NavBeaconScan): bodyCount|system; live only
        public event Action<string>? SignalSourceEvent;   // the detail for the signal source animation (FSSSignalDiscovered batched, and USSDrop): KIND|NAME|DETAIL|MORE|THREAT; live only
        private readonly List<(string kind, string name, string detail, int threat)> _signalBatch = new();
        private readonly HashSet<string> _signalsAnnounced = new();
        private DateTime _lastProspectAlert = DateTime.MinValue, _lastRefine = DateTime.MinValue;
        private string _refineItem = "";
        private int _refineCount;
        public event Action<string>? BodySignalsEvent;   // the detail for the body signals animation (FSSBodySignals / SAASignalsFound): body|TYPE:count;...; live only, once per body and set of counts
        private readonly HashSet<string> _signalsShown = new();
        public event Action? CockpitBreachedEvent;   // the journal's CockpitBreached; live only
        private readonly List<string> _wingMembers = new();   // the pilots in your wing, kept so a leave can say who went
        private DateTime _lastAttackAlert = DateTime.MinValue, _lastLockAlert = DateTime.MinValue, _lastScanAlert = DateTime.MinValue;
        public event Action<string>? CarrierJumpEvent;   // the detail for the fleet carrier animation: SCHEDULED (CarrierJumpRequest), CANCELLED (CarrierJumpCancelled) or ARRIVED (CarrierJump); live only
        private string _carrierDestination = "";
        private DateTime _carrierDeparture = DateTime.MinValue;
        public event Action<string>? TechBrokerEvent;   // the detail for the tech broker animation ("HUMAN|GUARDIAN", materials spent, item names); the journal's TechnologyBroker; live only
        private readonly Dictionary<string, (string progress, int rank)> _engineerState = new();
        // The game's own name for the ship or suit a LoadGame names. Some builds leave Ship_Localised as an unresolved string key ($EXPLORATIONSUIT_CLASS1_NAME;): turn that into the suit's name.
        private static string ShipDisplayName(Newtonsoft.Json.Linq.JObject obj)
        {
            string loc = obj.Value<string>("Ship_Localised") ?? "", raw = obj.Value<string>("Ship") ?? "";
            if (loc.Length > 0 && !loc.StartsWith("$")) return loc;
            string key = (loc.Length > 0 ? loc : raw).Trim('$', ';').ToLowerInvariant();
            if (key.EndsWith("_name")) key = key[..^5];
            if (key.StartsWith("explorationsuit")) return "Artemis Suit";
            if (key.StartsWith("utilitysuit")) return "Maverick Suit";
            if (key.StartsWith("tacticalsuit")) return "Dominator Suit";
            if (key.StartsWith("flightsuit")) return "Flight Suit";
            return PrettyJournalName(raw.Length > 0 ? raw : key);
        }
        private static string PrettyJournalName(string s) =>
            System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace((s ?? "").Replace('_', ' '), "(?<=[a-z0-9])(?=[A-Z])", " "), "(?<=[A-Z])(?=[A-Z][a-z])", " ").Trim();
        public event Action<string>? ModuleEvent;   // the detail for the module animation (ModuleBuy / Sell / Store / Retrieve / MassModuleStore): KIND|item|line; live only
        private DateTime _lastModuleAlert = DateTime.MinValue;
        public event Action<string>? CatchUpEvent;   // the detail for the while-you-were-away log (see CatchUp.cs); live only, once per app start
        private System.Threading.Timer? _heartbeat;
        private string? _catchUpPending;   // built at start while the commander is not in the game: shown when they next load in
        public event Action<string>? StorageEvent;   // the detail for the storage board: SHIPS|station|system|here|elsewhere|value|more|rows or MODS|station|system|count|engineered|value|more|rows; live only, once per listing unless it changed
        private readonly Dictionary<string, (string Key, DateTime At)> _storageLast = new();
        private static string Cost(double v) => v.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        // The animation details are joined with | ; ~ , so a name carrying one of them would shift every later field: they become spaces.
        private static string Fd(string? s) => (s ?? "").Replace('|', ' ').Replace(';', ' ').Replace('~', ' ');
        private void RaiseStorage(string kind, string key, string detail)
        {
            // The game rewrites the listing every time the screen opens: play once, and again only when it changed or ten minutes have passed.
            lock (_storageLast)
            {
                if (_storageLast.TryGetValue(kind, out var last) && last.Key == key && (DateTime.UtcNow - last.At).TotalMinutes < 10) return;
                _storageLast[kind] = (key, DateTime.UtcNow);
            }
            StorageEvent?.Invoke(detail);
        }
        public event Action<string>? PlanetTargetEvent;   // the detail for the planet scan readout: name|class|gravity g|temperature K|pressure atm|atmosphere|mapped|bio|geo|landable|first discovery; a scanned planet held as the target for 1.5 s, once per body per 10 minutes; live only
        private string _planetTargetRaisedFor = "";
        private DateTime _planetTargetRaisedAt = DateTime.MinValue;
        private void SchedulePlanetTarget(string body, int bio, int geo)
        {
            System.Threading.Tasks.Task.Run(async () =>
            {
                await System.Threading.Tasks.Task.Delay(1500);
                try
                {
                    if (!string.Equals(TargetedBody, body, StringComparison.OrdinalIgnoreCase)) return;   // moved on to another target
                    if (_lastLoadGameAt != default && (DateTime.UtcNow - _lastLoadGameAt).TotalSeconds < 120) return;   // the game re-announcing the target after loading
                    if (string.Equals(CurrentBody, body, StringComparison.OrdinalIgnoreCase)) return;   // already there
                    var d = GetBodyDetail(body);
                    if (d == null || d.IsStar || d.IsBelt || string.IsNullOrEmpty(d.PlanetClass)) return;
                    bio = Math.Max(bio, d.BioSignalCount); geo = Math.Max(geo, d.GeoSignalCount);
                    bool first = d.WasDiscovered == false;
                    if (bio == 0 && geo == 0 && !d.Landable && !first) return;   // nothing worth a readout
                    if (string.Equals(_planetTargetRaisedFor, body, StringComparison.OrdinalIgnoreCase) && (DateTime.UtcNow - _planetTargetRaisedAt).TotalMinutes < 10) return;
                    _planetTargetRaisedFor = body; _planetTargetRaisedAt = DateTime.UtcNow;
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    string atmos = string.IsNullOrEmpty(d.AtmosphereType) || d.AtmosphereType == "None" ? "" : d.AtmosphereType;
                    PlanetTargetEvent?.Invoke(string.Join("|", Fd(d.BodyName), Fd(d.PlanetClass), (d.SurfaceGravity / 9.80665).ToString("0.00", inv), Math.Round(d.SurfaceTemperature).ToString("0", inv),
                        (d.SurfacePressure / 101325.0).ToString("0.000", inv), Fd(atmos), (d.IsMapped || d.WasMapped == true) ? "1" : "0", bio, geo, d.Landable ? "1" : "0", first ? "1" : "0"));
                }
                catch (Exception ex) { Log.Write($"PlanetTarget error: {ex.Message}"); }
            });
        }
        public event Action<string>? MarketBoughtEvent;   // the detail for the cargo purchase receipt: item|tonnes|price per tonne|total|galactic average per tonne or 0; purchases of one commodity within 1.5 s are one; live only
        private readonly object _buyGate = new();
        private string _buyName = "", _buyType = "";
        private long _buyCount, _buyCost, _buyMarket;
        private System.Threading.Timer? _buyTimer;
        private bool _disposed;
        // Takes the waiting purchase out of the batch (the caller holds _buyGate); null when nothing is waiting. It is sent after the lock is released (SendMarketBuy).
        private (string Name, string Type, long Count, long Cost, long Market)? TakeMarketBuyLocked()
        {
            if (_buyCount <= 0) return null;
            var taken = (_buyName, _buyType, _buyCount, _buyCost, _buyMarket);
            _buyCount = 0; _buyCost = 0;
            return taken;
        }
        // The galactic average comes from the Market.json the game keeps beside the journal, read here (not under the lock, so the journal thread never waits on the disk).
        private void SendMarketBuy((string Name, string Type, long Count, long Cost, long Market)? p)
        {
            if (p is not { } b || _disposed) return;
            long perTonne = (long)Math.Round((double)b.Cost / b.Count);
            long mean = MeanPrice(b.Type, b.Market);
            MarketBoughtEvent?.Invoke($"{Fd(b.Name)}|{b.Count}|{perTonne}|{b.Cost}|{mean}");
        }
        private long MeanPrice(string type, long marketId)
        {
            try
            {
                var path = Path.Combine(_journalDir, "Market.json");
                if (!File.Exists(path) || type.Length == 0) return 0;
                var market = JObject.Parse(SharedFile.ReadAllText(path));
                // The file is the last market the game wrote: it must be the market the purchase was made at.
                if (marketId > 0 && (market.Value<long?>("MarketID") ?? 0) != marketId) return 0;
                if (market["Items"] is not JArray items) return 0;
                foreach (var it in items)
                {
                    string n = (it.Value<string>("Name") ?? "").Trim('$', ';');
                    if (n.EndsWith("_name", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 5);
                    if (string.Equals(n, type, StringComparison.OrdinalIgnoreCase)) return it.Value<long?>("MeanPrice") ?? 0;
                }
            }
            catch (Exception ex) { Log.Write($"Market.json mean price unavailable: {ex.Message}"); }
            return 0;
        }
        public event Action<string>? BarycentreEvent;   // the detail for the binary pair animation: count|system|body id|eccentricity|semi-major axis m|period s|widest axis m|longest period s; charted together within 1.5 s are one; live only
        private readonly object _baryGate = new();
        private readonly HashSet<string> _baryShown = new();
        private readonly Queue<string> _baryOrder = new();   // oldest first, so the set forgets the oldest pair (not everything at once) when it is full
        private int _baryCount;
        private string _barySystem = "", _baryId = "";
        private double _baryEcc, _barySma, _baryPeriod, _baryMaxSma, _baryMaxPeriod;
        private System.Threading.Timer? _baryTimer;
        private void FlushBarycentre()
        {
            string detail;
            lock (_baryGate)
            {
                if (_baryCount == 0) return;
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                if (_disposed) { _baryCount = 0; return; }
                detail = $"{_baryCount}|{Fd(Clean(_barySystem))}|{_baryId}|{_baryEcc.ToString("0.####", inv)}|{_barySma.ToString("0", inv)}|{_baryPeriod.ToString("0", inv)}|{_baryMaxSma.ToString("0", inv)}|{_baryMaxPeriod.ToString("0", inv)}";
                _baryCount = 0; _baryMaxSma = 0; _baryMaxPeriod = 0;
            }
            BarycentreEvent?.Invoke(detail);
        }
        public event Action<string>? SuitLoadoutEvent;   // the detail for the suit loadout / consumable animation: KIND|name|second line|primary weapon|sidearm (KIND SW, NEW, DEL, CELL, KIT, USE); live only
        public event Action<string>? ScreenshotEvent;   // the detail for the screenshot animation: frame|body|second line|surface; live only
        private DateTime _lastScreenshotAlert = DateTime.MinValue;
        public event Action<string>? MaterialDiscoveredEvent;   // the detail for the first-find card: name|category|internal name|discovery number; live only
        private (string Key, int Number, DateTime At)? _pendingDiscovery;   // set by MaterialDiscovered, used by the MaterialCollected that follows it
        public event Action<string>? MilestoneEvent;   // the detail for the milestone plate: LIVE or RECAP|short~full~value~step;...; live only
        // Lifetime counters: the game writes Statistics at start-up (and when its Statistics screen is opened), so the app keeps a baseline from that line plus what it has seen since.
        private readonly Dictionary<string, long> _msAnnounced = new();
        private bool _msHaveBase;
        private double _msJumps, _msLy, _msSeconds, _msBounties;
        private DateTime _msBaseTime = DateTime.MinValue;
        private static readonly (string Short, string Full, double Step)[] MsDefs = new[] { ("JUMPS", "HYPERSPACE JUMPS", 1000.0), ("LIGHT-YEARS", "LIGHT-YEARS", 10000.0), ("HOURS", "HOURS PLAYED", 100.0), ("BOUNTIES", "BOUNTIES CLAIMED", 500.0), ("WEALTH", "BILLION CREDITS", 1.0) };
        // Returns the "short~full~value~step" item when the counter has passed a new round number since it was last looked at (and always records the level).
        private string? MsCheck(int def, double value)
        {
            var (sh, full, step) = MsDefs[def];
            long lvl = (long)Math.Floor(value / step);
            if (!_msAnnounced.TryGetValue(sh, out long old)) { _msAnnounced[sh] = lvl; return null; }
            if (lvl <= old) return null;
            _msAnnounced[sh] = lvl;
            return $"{sh}~{full}~{(lvl * step).ToString("0", System.Globalization.CultureInfo.InvariantCulture)}~{step.ToString("0", System.Globalization.CultureInfo.InvariantCulture)}";
        }
        private void MsLive(bool live, int def, double value)
        {
            var item = MsCheck(def, value);
            if (item != null && live) MilestoneEvent?.Invoke("LIVE|" + item);
        }
        public event Action<string>? LimpetEvent;   // the detail for the limpet animation: L or R|type|chip name|chip line|hull repaired; live only
        private string _lastLimpetType = ""; private DateTime _lastLimpetAt = DateTime.MinValue;
        public event Action<string>? AfmuEvent;   // the detail for the AFMU repair receipt: total|partly repaired|name~health percent;...; one run of repairs, batched; live only
        private readonly object _afmuGate = new();
        private readonly List<(string Name, int Health)> _afmuRows = new();
        private DateTime _afmuFirst = DateTime.MinValue;
        private System.Threading.Timer? _afmuTimer;
        private void FlushAfmu()
        {
            string detail;
            lock (_afmuGate)
            {
                if (_afmuRows.Count == 0) return;   // nothing waiting (a repair run already flushed)
                detail = $"{_afmuRows.Count}|{_afmuRows.Count(r => r.Health < 100)}|{string.Join(";", _afmuRows.Take(5).Select(r => $"{r.Name}~{r.Health}"))}";
                _afmuRows.Clear();
            }
            AfmuEvent?.Invoke(detail);
        }

        private void AddAfmuRepair(string name, double health)
        {
            lock (_afmuGate)
            {
                if (_afmuRows.Count == 0) _afmuFirst = DateTime.UtcNow;
                int i = _afmuRows.FindIndex(r => r.Name == name), hp = (int)Math.Round(Math.Clamp(health, 0, 1) * 100);
                if (i >= 0) _afmuRows[i] = (name, hp); else _afmuRows.Add((name, hp));
                // The AFMU works through the damaged modules one by one, seconds apart: wait for a quiet spell (or 90 s at most) and show the run as one receipt.
                double due = Math.Clamp(90000 - (DateTime.UtcNow - _afmuFirst).TotalMilliseconds, 500, 20000);
                // One timer, pushed back on each repair (a replaced timer could still fire its old callback and empty the list under the new one).
                if (_afmuTimer == null) _afmuTimer = new System.Threading.Timer(_ => FlushAfmu(), null, (int)due, System.Threading.Timeout.Infinite);
                else _afmuTimer.Change((int)due, System.Threading.Timeout.Infinite);
            }
        }
        public event Action<string>? TargetEvent;   // the detail for the target dossier animation: LEGAL|ship|pilot|rank|faction|shield|hull|bounty; live only, at scan stage 3
        private string _lastTargetKey = ""; private DateTime _lastTargetAt = DateTime.MinValue;
        public event Action<string>? DataLinkEvent;   // the detail for the data link animation: KIND|target|chip line|payout; live only
        private string _lastDataType = ""; private DateTime _lastDataAt = DateTime.MinValue;
        public event Action<string>? SessionEvent;   // the detail for the session licence animation: KIND|commander|chip line|mode|credits|combat|trade|explore|exobiologist|group; live only
        private readonly int[] _sessionRanks = { -1, -1, -1, -1 };   // combat, trade, explore, exobiologist, from the Rank line the game writes before LoadGame
        // The game writes the Rank line sometimes before LoadGame and sometimes just after it, so the start-up card waits for it when needed.
        private bool _ranksThisLoad;                                    // a Rank line has been read since the last Commander line
        private (string Head, string Group)? _startPending;             // the start-up card waiting for its ranks
        private DateTime _sessionStart = DateTime.MinValue;
        private int _sessionJumps;
        private string _sessionCmdr = "";
        // The flight log shown when the game closes: what this session did, counted from the journal (reset at every LoadGame; backfill counts too, so an app started mid-session still has it all).
        private double _sessionLy;
        private readonly HashSet<string> _sessionScanned = new(StringComparer.OrdinalIgnoreCase), _sessionFirstDisc = new(StringComparer.OrdinalIgnoreCase), _sessionMapped = new(StringComparer.OrdinalIgnoreCase), _sessionGeoSites = new(StringComparer.OrdinalIgnoreCase);
        private int _sessionSpecies, _sessionFootfalls;
        private long _sessionPayExplore, _sessionPayBio, _sessionPayBounty, _sessionPayTrade, _sessionPayMission;
        public event Action<string>? CarrierPanelEvent;   // the detail for the carrier management animation: ROW|carrier|chip title|chip line|prefix|number|suffix|bar from|bar to|switch; live only
        private string _myCarrier = "";   // the commander's own carrier (name and callsign), from CarrierStats / CarrierBuy
        public event Action<string>? ContactEvent;   // the detail for the friends / chat animation: KIND|commander|chip line|message; live only
        // Friends logging in together at game start, or a busy wing / squadron chat, would play one card per line and hold the animation window for minutes:
        // presence changes (ON / OFF) are limited to one per 4 s, wing and squadron chat to one per 8 s each. Requests, direct messages and the rest always play.
        private readonly Dictionary<string, DateTime> _contactLast = new();
        private bool ContactAllowed(string kind)
        {
            string group = kind is "ON" or "OFF" ? "PRESENCE" : kind is "WING" or "SQ" ? kind : "";
            if (group.Length == 0) return true;
            double gap = group == "PRESENCE" ? 4 : 8;
            var now = DateTime.UtcNow;
            lock (_contactLast)
            {
                if (_contactLast.TryGetValue(group, out var last) && (now - last).TotalSeconds < gap) return false;
                _contactLast[group] = now;
            }
            return true;
        }
        public event Action<string>? PowerplayEvent;   // the detail for the Powerplay animation: KIND|power|chip line|old rank|new rank|gain|total; live only
        private int _ppRank = -1;   // the last known Powerplay rank (from the start-up Powerplay line or a rank event), so a rank-up can say "from"
        public event Action<string>? SquadronEvent;   // the detail for the squadron animation: KIND|squadron|chip line|old rank|new rank; live only
        public event Action<string>? ServicesEvent;   // the detail for the station services animation (refuel / repair / restock): key|LABEL|amount|cost;...; live only
        // Servicing at a station writes several journal lines within a second or so; gather them and raise one animation after a short pause.
        private readonly object _svcGate = new();
        private readonly List<(char Key, string Label, string Amount, long Cost)> _svcRows = new();
        public event Action<string>? SynthesisEvent;       // the detail for the synthesis animation: RECIPE|grade|mat:count;...; live only
        public event Action<string>? CommunityGoalEvent;   // the detail for the community goal animation: JOIN|goal|system, TIER|goal|tier|contributors or REWARD|goal|credits; live only
        private readonly Dictionary<int, int> _goalTier = new();   // the tier reached per community goal, so only a rise is announced
        public event Action<string>? SettlementEvent;   // the detail for the approach settlement animation: NAME|faction|government|economy|body|services; live only
        private string _lastSettlement = ""; private DateTime _lastSettlementAt = DateTime.MinValue;
        public event Action<string>? TaxiEvent;   // the detail for the taxi / dropship animation: KIND|ticket destination|chip name|chip line|fare line|TAXI or DROPSHIP; live only
        private string _taxiTo = "", _taxiName = "", _taxiTag = "TAXI";   // the last booking, which a cancel does not repeat
        public event Action<string>? GearEvent;   // the detail for the on-foot gear animation: ACTION|ICON|name|chip line|grade before|grade after; live only
        // "explorationsuit_class5" and "$ExplorationSuit_Class1_Name;" both read as Artemis Suit; weapons use the game's own localised name.
        private static string GearName(string raw, string? localised)
        {
            if (!string.IsNullOrEmpty(localised) && !localised.StartsWith("$")) return localised;
            string n = System.Text.RegularExpressions.Regex.Replace((raw ?? "").Trim('$', ';').ToLowerInvariant().Replace("_name", ""), "_class\\d+$", "");
            return n switch
            {
                "explorationsuit" => "Artemis Suit", "utilitysuit" => "Maverick Suit", "tacticalsuit" => "Dominator Suit", "flightsuit" => "Flight Suit",
                _ => PrettyJournalName(n),
            };
        }
        private static string Credits(long v) => v.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " CR";
        private double _svcFuel;
        private int _svcRepairItems;
        private System.Threading.Timer? _svcTimer;
        private void AddService(char key, string label, string amount, long cost, double tonnes = 0)
        {
            lock (_svcGate)
            {
                int i = _svcRows.FindIndex(r => r.Key == key && r.Label == label);
                if (key == 'f') { _svcFuel += tonnes; amount = _svcFuel.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " T"; }
                if (key == 'r' && label == "REPAIRS") { _svcRepairItems++; if (_svcRepairItems > 1 && amount != "ALL") amount = _svcRepairItems + " ITEMS"; }
                if (i >= 0) _svcRows[i] = (key, label, amount, _svcRows[i].Cost + cost);
                else _svcRows.Add((key, label, amount, cost));
                _svcTimer?.Dispose();
                _svcTimer = new System.Threading.Timer(_ =>
                {
                    string detail;
                    lock (_svcGate)
                    {
                        detail = string.Join(";", _svcRows.Take(4).Select(r => $"{r.Key}|{r.Label}|{r.Amount}|{r.Cost}"));
                        _svcRows.Clear(); _svcFuel = 0; _svcRepairItems = 0;
                    }
                    if (detail.Length > 0) ServicesEvent?.Invoke(detail);
                }, null, 1500, System.Threading.Timeout.Infinite);
            }
        }
        // "Slot02_Size5" reads as SLOT 02 SIZE 5; the named slots (PowerPlant, FrameShiftDrive, MediumHardpoint1) are split into words.
        private static string ModuleSlot(string s)
        {
            var m = System.Text.RegularExpressions.Regex.Match(s ?? "", @"^Slot(\d+)_Size(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? $"SLOT {m.Groups[1].Value} SIZE {m.Groups[2].Value}" : Clean(PrettyJournalName(s ?? "")).ToUpperInvariant();
        }
        public event Action<string>? ShipyardEvent;   // the detail for the shipyard animation (ShipyardBuy / New / Swap / Transfer): BUY|ship|price, NEW|ship, SWAP|ship|old, XFER|ship|system|ly|price|seconds; live only
        private DateTime _lastShipBought = DateTime.MinValue;
        // The journal names ships by id (cobramkiii, type9, federation_dropship); the localised name is used when the event has it, and this table covers the ids whose plain spelling would read badly.
        private static readonly Dictionary<string, string> ShipNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["type6"] = "Type-6 Transporter", ["type7"] = "Type-7 Transporter", ["type9"] = "Type-9 Heavy", ["type9_military"] = "Type-10 Defender", ["typex"] = "Alliance Chieftain", ["typex_2"] = "Alliance Crusader", ["typex_3"] = "Alliance Challenger",
            ["krait_light"] = "Krait Phantom", ["krait_mkii"] = "Krait Mk II", ["diamondback"] = "Diamondback Scout", ["diamondbackxl"] = "Diamondback Explorer", ["empire_courier"] = "Imperial Courier", ["empire_eagle"] = "Imperial Eagle",
            ["empire_trader"] = "Imperial Clipper", ["cutter"] = "Imperial Cutter", ["federation_dropship"] = "Federal Dropship", ["federation_dropship_mkii"] = "Federal Assault Ship", ["federation_gunship"] = "Federal Gunship",
            ["federation_corvette"] = "Federal Corvette", ["independant_trader"] = "Keelback", ["asp_scout"] = "Asp Scout", ["belugaliner"] = "Beluga Liner", ["ferdelance"] = "Fer-de-Lance", ["python_nx"] = "Python Mk II",
            ["viper_mkiv"] = "Viper Mk IV", ["cobramkiii"] = "Cobra Mk III", ["cobramkiv"] = "Cobra Mk IV", ["cobramkv"] = "Cobra Mk V", ["mandalay"] = "Mandalay", ["corsair"] = "Corsair",
        };
        private static string ShipName(string s) => Clean(ShipNames.TryGetValue(s ?? "", out var n) ? n : PrettyJournalName(s ?? ""));
        private static string Clean(string s) => (s ?? "").Replace('|', '/').Replace(';', ' ').Replace(':', ' ');
        public event Action<string, string>? InterdictionEnded;   // ("EVADED", "SUBMITTED" or "PULLED", the interdictor's name or "") the journal's EscapeInterdiction / Interdicted; live only
        public event Action<string, int, string, string, long, string>? BountyPaid;   // ("BOUNTY" or "BOND", how many in the batch, first target / bond label, victim faction, total reward, awarding faction) the journal's Bounty / FactionKillBond; kills within 1.5 s of each other are one event; live only
        private readonly object _bountyLock = new(); private string _bountyKind = "", _bountyName = "", _bountyVictim = "", _bountyAwarder = ""; private int _bountyCount; private long _bountyReward; private System.Threading.Timer? _bountyTimer;
        public event Action<string, int, int>? PlanetMapped;   // (body short name, probes used, efficiency target) the journal's SAAScanComplete; live only
        public event Action<string, int>? RankedUp;   // (category, new rank number) the journal's Promotion; live only
        public event Action<string, int, string, string, long>? MissionsChanged;   // ("ACCEPTED", "COMPLETED", "FAILED", "ABANDONED" or "REDIRECTED", how many in the batch, first mission, its faction, total reward) missions accepted or completed within 1.2 s of each other are one event; live only
        private readonly object _missionLock = new(); private string _missionKind = "", _missionName = "", _missionFaction = ""; private int _missionCount; private long _missionReward; private System.Threading.Timer? _missionTimer;
        public event Action<string, string, string, int, int, int>? MaterialPicked;   // (name, category, internal name, count, stock or -1, cap or -1) a material pickup that starts a new animation (pickups of the same material within 2 s only update the one playing); live only
        public event Action<string, string, string>? ShipLostChanged;   // ("DESTROYED" or "RESTORED", ship name, killer / rebuy text) the journal's Died and Resurrect; live only
        private string _shipLabel = "";
        public event Action<string, double>? Supercharged;   // the journal's JetConeBoost: star type ("NEUTRON" / "WHITE DWARF") and the BoostValue; live only
        public event Action? SupercruiseExited;  // the journal's SupercruiseExit (dropped back to normal space); live only
        public event Action? SupercruiseEntered;  // the journal's SupercruiseEntry; live only
        public event Action<bool>? SupercruiseOverdriveChanged;   // (on) supercruise overcharge engaged or disengaged; live only
        private bool? _wasSco;
        public event Action<bool>? SupercruiseAssistChanged;   // (on) supercruise assist engaged or disengaged; live only
        private bool? _wasAssist;
        public event Action? SupercruiseChargeStarted;     // the FSD began charging for supercruise (not a hyperspace charge); live only
        public event Action? SupercruiseDriveFired;        // the journal's StartJump for supercruise: the spool-up is done and the countdown to the entry begins; live only
        public event Action? SupercruiseChargeCancelled;   // that charge ended without the drive engaging
        private bool _scCharging;
        private DateTime _scChargeEndedAt = DateTime.MinValue;
        private bool? _wasOverheating;
        private DateTime _lastOverheatBanner = DateTime.MinValue;
        private bool? _wasShields;
        private bool? _wasNightVision;
        public event Action<string>? PlayerEmbarked;   // (vehicle: "SHIP", "SRV", "NOMAD", "TAXI") the commander boarded a vehicle; live only
        public string NomadPlace { get; private set; } = "";   // "body|system|ground RRGGBB|planet type", set just before a Nomad boarding is announced
        public event Action<string>? PlayerDisembarked;   // (vehicle: "SHIP", "SRV", "NOMAD", "TAXI") the commander stepped out of a vehicle; live only
        public event Action<bool>? FlightAssistChanged;   // (assistOn) flight assist went on or off; live only
        private bool? _wasFlightAssistOff;
        private const double HudQuietSeconds = 2;
        private int? _statusContext;
        private DateTime _hudQuietUntil = DateTime.MinValue;
        private void StartHudQuiet(string why)
        {
            if (DateTime.UtcNow >= _hudQuietUntil) Log.Write($"HUD flag animations quiet for {HudQuietSeconds:0} s ({why})");
            _hudQuietUntil = DateTime.UtcNow.AddSeconds(HudQuietSeconds);
        }
        private bool? _wasAnalysis;
        private bool? _wasGear;
        private volatile bool _awayFromShip;   // the last status read had you in the SRV or on foot
        private DateTime _recallAnnouncedAt = DateTime.MinValue;   // when the recall animation last started, so the Touchdown that ends the flight does not play it a second time
        private bool? _wasHardpoints;
        private DateTime _lastHonk = DateTime.MinValue;   // when the last live discovery scan (FSSDiscoveryScan) arrived
        private bool? _wasCargoScoop;
        public event Action<string, string>? SystemArrived;   // (system name, star class) a completed hyperspace jump into a new system, live only
        public event Action<string, string>? FirstFootfall;   // (body name, scene tint) the commander's first step on a world nobody had walked on
        public event Action<string, string>? ShipLiftoff;   // (body name, stats) a commander-flown takeoff from a planet
        private string _landedRaisedFor = "", _dockedRaisedFor = "", _liftoffRaisedFor = "";
        private DateTime _landedRaisedAt = DateTime.MinValue, _dockedRaisedAt = DateTime.MinValue, _liftoffRaisedAt = DateTime.MinValue;
        private string _firstDiscoveryRaisedFor = "";
        public event EventHandler? PlanetTargetUpdated;
        public event EventHandler? DestinationUpdated;
        public BodyScanDetail?  CurrentStarDetail    { get; private set; }
        // Looked up from _bodyScanDetails by current TargetedBody, so a planet targeted
        // AFTER it was already scanned this session still shows its detail immediately.
        // Excludes stars: the primary star itself can also be the nav-panel target (e.g.
        // targeting it from the system map), and that should keep showing STAR mode/detail,
        // not be mistaken for a planet target.
        public BodyScanDetail?  TargetedPlanetDetail =>
            GetBodyDetail(TargetedBody) is { IsStar: false } d ? d : null;
        // Same lookup, but for the opposite case: the targeted body IS a star. In a multi-star
        // system this can be a secondary/tertiary star (CurrentStarDetail only ever tracks the
        // primary), so without this a targeted B/C star matched neither TargetedPlanetDetail
        // (excluded, it's a star) nor CurrentStarDetail (wrong body name) and fell through to
        // whatever destination happened to exist instead of showing STAR mode.
        public BodyScanDetail?  TargetedStarDetail =>
            GetBodyDetail(TargetedBody) is { IsStar: true } d ? d : null;
        // The body actually under the player's feet (Status.json BodyName) rather than whatever
        // is nav-panel targeted — while landed there's usually no in-system target at all, so
        // without this the PLANET tab had nothing to show for the one body most worth showing.
        public BodyScanDetail?  CurrentBodyDetail =>
            GetBodyDetail(CurrentBody) is { IsStar: false } cd ? cd : null;
        public DestinationInfo? CurrentDestination    { get; private set; }
        public DateTime         PlanetTargetedAt      { get; private set; }
        public DateTime         FsdTargetedAt         { get; private set; }
        // When the current game session finished loading (the journal's LoadGame event). Elite re-announces
        // the active route target (NavRoute + FSDTarget) about a minute after loading, which looks exactly like
        // the player just targeting a jump - see the FSDTarget handler for why that must not count.
        private DateTime _lastLoadGameAt;
        // Bumped on every real system change. A destination route that was only queued BEFORE
        // this arrival (the common auto-route case: the next hop's FSDTarget fires mid-flight,
        // before the FSDJump that confirms arrival) shouldn't keep forcing DESTINATION mode
        // once you've landed and are looking around the new system — that's what MainWindow.
        // ComputeMode uses this for. The route data itself (CurrentDestination) is untouched;
        // this only affects which mode auto-shows.
        public DateTime         SystemArrivedAt       { get; private set; }
        // True from the moment the FSD starts charging for an actual hyperspace jump (the
        // "StartJump" event) until arrival — forces DESTINATION mode outright, overriding
        // whatever in-system target happens to be more "recent" by timestamp. Supercruise
        // (boosted or not) never sets this.
        public bool             IsChargingJump        { get; private set; }
        // When the hyperspace jump itself fired (the journal's StartJump event, written as the charge ends) - live only, not replayed.
        public DateTime         HyperspaceJumpStartedAt { get; private set; }
        // Armed by the FSDJump handler, cleared once Status.json's charging flag has been seen
        // false (or after a few seconds) — see the ReadStatus comment where it's consumed.
        private volatile bool   _chargeFlagStaleSinceArrival;
        private DateTime        _chargeStaleSetAtUtc;
        private bool            _loggedStaleChargeSuppress;

        public EliteStatus CurrentStatus { get; private set; } = new();
        public string CurrentBody    { get; private set; } = "";

        // Ship Departure Range — remembered surface points for the ship and a parked SRV,
        // plus whether the player has strayed past the departure threshold this excursion.
        // See ScanCache.SaveShipAnchor/SaveSrvAnchor for persistence.
        public AnchorPoint? ShipAnchor              { get; private set; }
        public AnchorPoint? SrvAnchor               { get; private set; }
        public bool         ShipDepartureCrossed    { get; private set; }
        public bool         InNomad                 => _nomad.Aboard;   // in the Nomad now (reported as an SRV by Status.json); the departure ring stays off then
        public double       ShipDepartureThresholdMetres { get; set; } = 1975;
        public const double ShipDepartureRevealMarginMetres = 300;
        private EliteStatus? _prevStatus;
        // Body whose data is currently loaded into the in-memory display lists
        // (ScannedOrganisms, KnownGenera, CompletedGenera, KnownGeoSites, BiologyCount,
        // GeologyCount, WasFootfalled). Diverges from CurrentBody during a preview
        // (when the user clicks another planet in the sidebar). Live event handlers
        // gate their in-memory mutations on this so a scan on the actual current
        // body doesn't pollute the previewed planet's display.
        public string DisplayedBody  { get; private set; } = "";
        public event EventHandler? PlanetListChanged;
        public string StarSystem        { get; private set; } = "";
        // Current ship's numeric ShipID, from the most recent Loadout/LoadGame event — tracked
        // purely so it can be injected as EDSM's "_shipId" transient field on every outgoing
        // upload (see EdsmService). EDSM's own journal API falls back to server-side session
        // state to attribute a traffic-log entry's ship when a submission doesn't carry this,
        // and that fallback proved unreliable (confirmed via a real report: ship showed as the
        // default Sidewinder on EDSM despite Loadout/LoadGame both carrying the correct ship) —
        // matches EDMC's own approach of always sending this itself rather than relying on that.
        public long?  CurrentShipId     { get; private set; } = null;
        // Real per-system population from FSDJump/Location's own "Population" field — used by
        // the Earthlike renderer to gate city lights (only inhabited systems would show any),
        // not tracked anywhere else in the app before now.
        public long   SystemPopulation  { get; private set; } = 0;
        public string CachedBodyName    { get; private set; } = "";
        public bool   WasFootfalled     { get; private set; } = false;
        // Tracks bodies confirmed (via a Scan event) to have WasFootfalled=false and not yet
        // disembarked-on. Per-body so scanning one body (e.g. a moon on approach) can never
        // clobber the pending state of another body actually being visited.
        private readonly HashSet<string> _pendingFirstFootfallBodies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string _backfillSystem  = "";  // correct system derived during backfill
        private bool  _bodySetByStatus  = false;

        // Set to true when a new journal file is detected that contains no location
        // context (FSDJump / Location / Touchdown) — meaning the game just launched
        // into a fresh file before writing any position events.
        // While this flag is true, BackfillJournal will NOT fall back to the cached
        // body, because we have no way to verify the cached body is in the current
        // system. Cleared as soon as any real location event arrives.
        private bool _awaitingLocationFix = false;

        // Set to true while BackfillJournal is processing the newest (first) journal file.
        // Used by the cross-genus abandonment logic — only abandon within the newest file,
        // never let an older file's Log event remove dots placed by the newer file.
        private bool _backfillIsLatestFile = false;
        private string _backfillLastIncompleteGenus = "";
        // Per-genus position in the Log→Sample→Sample sequence as REPLAYED from the journal
        // (Log=1, first Sample=2, second Sample=3). Backfill used to infer a Sample's number
        // from how many dots were already in memory, so replaying the journal onto dots that
        // were already there (app kept running through a game crash, or a cache reload) turned
        // the real 2nd sample into a phantom 3rd.
        private readonly Dictionary<string, int> _backfillSampleSeq = new(StringComparer.OrdinalIgnoreCase);

        private readonly object _planetLock = new();

        // When the user previews another planet, we stash the current body's full
        // in-memory state (including incomplete scans that aren't in cache yet) so
        // we can restore it exactly when they click back to CurrentBody.
        private List<ScannedOrganism>? _stashedOrganisms  = null;
        private List<string>?          _stashedGenera      = null;
        private string                 _stashedForBody     = "";

        public static string GetShortBodyName(string fullBodyName, string starSystem)
        {
            if (string.IsNullOrEmpty(fullBodyName)) return fullBodyName;
            // Strip star system prefix (e.g. "Hypheerld AC-P c8-10 5 c" → "5 c")
            if (!string.IsNullOrEmpty(starSystem) &&
                fullBodyName.StartsWith(starSystem, StringComparison.OrdinalIgnoreCase))
            {
                var suffix = fullBodyName.Substring(starSystem.Length).Trim();
                return string.IsNullOrEmpty(suffix) ? fullBodyName : suffix;
            }
            return fullBodyName;
        }

        public void ClearCurrentBody()
        {
            CurrentBody               = "";
            _bodySetByStatus          = false;
            WasFootfalled             = false;
            _pendingFirstFootfallBodies.Clear();
            lock (ScannedOrganisms) ScannedOrganisms.Clear();
            lock (KnownGenera)      KnownGenera.Clear();
            lock (CompletedGenera)  CompletedGenera.Clear();
            lock (KnownGeoSites)    KnownGeoSites.Clear();
            BiologyCount = 0;
            GeologyCount = 0;
            ShipAnchor = null;
            SrvAnchor  = null;
            ShipDepartureCrossed = false;
            _stashedOrganisms = null;
            _stashedGenera    = null;
            _stashedForBody   = "";
            SetDisplayedBody("");
        }

        // Forces the watcher to treat the current journal as brand-new:
        // clears all in-memory state, resets the journal file pointer so
        // BackfillJournal re-runs on the next JournalLoop tick, and clears
        // system/planet lists so they are rebuilt from scratch.
        // Use this when the app has picked up incorrect data after a journal
        // file switch, instead of restarting the app entirely.
        public void ForceRefresh()
        {
            Log.Write("ForceRefresh: user-requested full state reset");

            // Clear all body-level state
            ClearCurrentBody();

            // Clear system-level state
            StarSystem      = "";
            _backfillSystem = "";
            lock (_planetLock)
            {
                SystemBioPlanets.Clear();
                SystemGeoPlanets.Clear();
                SystemMiningPlanets.Clear();
            }
            lock (_bodyBioSignals)
                _bodyBioSignals.Clear();

            // Reset journal tail so JournalLoop re-detects the current file and
            // runs BackfillJournal again — exactly as it does on first startup
            _currentJournalFile = "";
            _journalPosition    = 0;

            // Reset the statusReady signal so the journal loop waits for a
            // fresh position fix before proceeding, just like on first start
            _statusReady.Reset();

            // Mark that we have no location context — BackfillJournal will refuse
            // the cached-body fallback until a real location event arrives
            _awaitingLocationFix = true;

            Log.Write("ForceRefresh: reset complete — JournalLoop will re-backfill on next tick");

            // Fire events so the UI clears immediately without waiting for the next tick
            BodyChanged?.Invoke(this, new BodyChangedEventArgs { BodyName = "" });
            PlanetListChanged?.Invoke(this, EventArgs.Empty);
        }

        // Updates which body's data is sitting in the in-memory display lists.
        // Call this from every code path that does a wholesale clear or reload
        // of those lists, so live event handlers know whether to mutate them.
        private void SetDisplayedBody(string body)
        {
            body ??= "";
            if (!string.Equals(DisplayedBody, body, StringComparison.OrdinalIgnoreCase))
            {
                Log.Write($"DisplayedBody: '{DisplayedBody}' → '{body}'");
                DisplayedBody = body;
            }
        }
        public int    BiologyCount  { get; private set; }
        public int    GeologyCount  { get; private set; }
        public string TargetedBody  { get; private set; } = "";
        public int    TargetedBodyBioCount { get; private set; }
        // Non-empty while the nav-panel target is a surface signal (e.g. a Planetary Mining
        // Location Signal), not a real body — e.g. "Mining Location Signal (13)". See the
        // Destination-parsing block below for how this is resolved. Cleared once the target
        // goes back to a real body or is cleared entirely.
        public string TargetedSignalLabel { get; private set; } = "";

        // Nav-panel signal targets never carry a usable body NAME — Destination.Name is
        // something like "$SAA_Unknown_Signal:#type=$PlanetaryMiningLocation_Name;:#index=13;",
        // which matches no real body. Destination.Body is the numeric BodyID of the signal's
        // PARENT planet, which IS resolvable. Real report: selecting a mining signal made the
        // radar jump to the primary star, because the old code fed that raw signal string
        // through as if it were a body name and nothing matched it.
        private static readonly System.Text.RegularExpressions.Regex SignalDestinationRegex =
            new(@"\$SAA_Unknown_Signal:#type=\$(\w+)_Name;(?:#index=(\d+);)?", System.Text.RegularExpressions.RegexOptions.Compiled);

        // Known internal type names -> the label shown on the Planet tab. Anything not in this
        // list still gets a readable fallback (split on internal capitalization) rather than
        // showing the raw "$PlanetaryMiningLocation_Name;"-style string.
        private static readonly Dictionary<string, string> SignalTypeNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["PlanetaryMiningLocation"] = "Mining Location Signal",
        };
        private static string FormatSignalLabel(string internalType, string index)
        {
            if (!SignalTypeNames.TryGetValue(internalType, out var label))
                label = System.Text.RegularExpressions.Regex.Replace(internalType, "(?<!^)([A-Z])", " $1") + " Signal";
            return string.IsNullOrEmpty(index) ? label : $"{label} ({index})";
        }

        // Per-body biology signal counts for current system — populated from FSS/DSS scans
        // Key = short body name (e.g. "5 c"), Value = (BioCount, BodyName full)
        public class PlanetBioInfo
        {
            public string FullBodyName   { get; set; } = "";
            public string ShortName      { get; set; } = "";
            public int    BioCount       { get; set; }
            public int    CompletedCount { get; set; }
        }

        public class PlanetGeoInfo
        {
            public string FullBodyName   { get; set; } = "";
            public string ShortName      { get; set; } = "";
            public int    GeoCount       { get; set; }
            public int    DiscoveredCount { get; set; } // unique CodexEntry types found
        }

        // Same shape as PlanetGeoInfo, minus DiscoveredCount — there's no confirmed per-instance
        // discovery event for a mining location yet (nobody's actually visited one to capture
        // journal data from it), so unlike geo sites this list can never show "all found" greyed
        // out, only the raw orbital-scan count.
        public class PlanetMiningInfo
        {
            public string FullBodyName { get; set; } = "";
            public string ShortName    { get; set; } = "";
            public int    MiningCount  { get; set; }
        }

        public readonly List<PlanetBioInfo> SystemBioPlanets = new();
        // Biological signal count for a body of this system (0 when unknown), read under the same lock the writers use.
        public int KnownBioCount(string fullBodyName)
        {
            lock (_planetLock)
                return SystemBioPlanets.FirstOrDefault(p => string.Equals(p.FullBodyName, fullBodyName, StringComparison.OrdinalIgnoreCase))?.BioCount ?? 0;
        }
        // Species fully analysed (three samples) on a body of this system, and geo site types found there (System Map: "worth a visit" marks).
        public int CompletedBioCount(string fullBodyName)
        {
            lock (_planetLock)
                return SystemBioPlanets.FirstOrDefault(p => string.Equals(p.FullBodyName, fullBodyName, StringComparison.OrdinalIgnoreCase))?.CompletedCount ?? 0;
        }
        public int FoundGeoCount(string fullBodyName)
        {
            lock (_planetLock)
                return SystemGeoPlanets.FirstOrDefault(p => string.Equals(p.FullBodyName, fullBodyName, StringComparison.OrdinalIgnoreCase))?.DiscoveredCount ?? 0;
        }
        public readonly List<PlanetGeoInfo> SystemGeoPlanets = new();
        public readonly List<PlanetMiningInfo> SystemMiningPlanets = new();

        // Ring hotspot signals, keyed by the ring's own BodyName (e.g. "...2 A Ring") — a
        // distinct signal shape from Bio/Geo/Mining (Type is the raw material name itself, not
        // a localised signal-type key). Confirmed against real 2024 journal data, so this has
        // existed far longer than the new planetary mining signal; the app just hasn't parsed it
        // until now. Live-session-only, same as _bodyScanDetails.
        public readonly Dictionary<string, List<RingHotspotSignal>> RingHotspots =
            new Dictionary<string, List<RingHotspotSignal>>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, int> _bodyBioSignals =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        // Physical scan detail (star or planet) for every body scanned this session, keyed
        // by full body name — backs CurrentStarDetail/TargetedPlanetDetail. Live-session-only,
        // not persisted (see plan: this data is intentionally not written to ScanCache).
        private readonly Dictionary<string, BodyScanDetail> _bodyScanDetails =
            new Dictionary<string, BodyScanDetail>(StringComparer.OrdinalIgnoreCase);
        // FSS Scanner tab: total bodies in the current system (from FSSDiscoveryScan, the
        // "honk") and every body resolved so far, in resolution order. Both reset on a real
        // system change (FSDJump), same lifetime as _bodyScanDetails.
        public int SystemBodyCount { get; private set; }
        // True from the journal's Music "MainMenu" until the next LoadGame: the game is at its main menu (a failed hyperspace jump, or logging out) and Status.json is stale, so the
        // last in-flight state (supercruise near a planet, a launch animation) must not keep showing. Real: a hyperspace jump out of orbital cruise failed, the game went to the menu
        // and the app stayed on the launch animation.
        public bool InMainMenu { get; private set; }
        private string? _menuStatusJson;   // Status.json content when the menu was first seen: a different one later means the game is writing again
        private readonly List<string> _resolvedBodiesOrder = new();
        public IReadOnlyList<string> ResolvedBodiesOrder => _resolvedBodiesOrder;
        // Scan detail for every body (star OR planet) seen this session, keyed by full body
        // name — unlike _bodyScanDetails this is NEVER cleared on a system change. Frontier only
        // fires the automatic arrival "Scan" event (and re-fires per-planet Scan/FSS events) the
        // FIRST time a body is discovered; revisiting an already-discovered system produces none
        // of that, so without this fallback CurrentStarDetail/TargetedPlanetDetail (which key off
        // _bodyScanDetails, cleared on every FSDJump) would never get repopulated on a revisit —
        // the STAR tab would sit on "AWAITING STAR SCAN" and targeting a known planet would show
        // nothing and never switch to PLANET mode.
        private readonly Dictionary<string, BodyScanDetail> _sessionBodyDetails =
            new Dictionary<string, BodyScanDetail>(StringComparer.OrdinalIgnoreCase);

        // Looks up a body's scan detail, preferring the current system's live _bodyScanDetails
        // and falling back to the never-cleared _sessionBodyDetails for a revisited body that
        // didn't get a fresh Scan event this time.
        private BodyScanDetail? GetBodyDetail(string bodyName)
        {
            if (string.IsNullOrEmpty(bodyName)) return null;
            if (_bodyScanDetails.TryGetValue(bodyName, out var d)) return d;
            return _sessionBodyDetails.TryGetValue(bodyName, out var sd) ? sd : null;
        }
        // Public passthrough — the DEORBIT screen needs the gravity/atmosphere of whatever
        // body Status.json's BodyName names mid-glide (not necessarily CurrentBody, since
        // you haven't landed yet) or the FSS Scanner needs a specific resolved body's detail.
        public BodyScanDetail? GetKnownBodyDetail(string bodyName) => GetBodyDetail(bodyName);

        // The stats ("LABEL=value|...") and the hidden scene entries ("~KEY=value", not shown as stats) for a landing or a liftoff from this body. Read on the thread that
        // mutates the scan details and handed over as plain text. The hidden entries tint the scene: the lighting star's temperature and relative light, and the ground
        // colour the planet itself is drawn with (the same look as the radar's planet image, already lit by the star).
        // What the Nomad cockpit shows: where it is, and the planet under it (its own ground colour and its type) for the globe on the left console.
        private string BuildNomadPlace(string body, string system)
        {
            var ground = BuildSurfaceDetail(body).Split('|').FirstOrDefault(p => p.StartsWith("~GROUND="))?.Substring(8) ?? "";
            string cls = GetBodyDetail(body)?.PlanetClass ?? "";
            string type = cls switch { "Rocky body" => "ROCKY", "High metal content body" => "METAL", "Icy body" => "ICY", "Rocky ice body" => "ROCK ICE", "Metal rich body" => "METAL+", _ => "" };
            return $"{body}|{system}|{ground}|{type}";
        }

        private string BuildSurfaceDetail(string bodyName)
        {
            var parts = new List<string>();
            var d = GetBodyDetail(bodyName);
            if (d != null)
            {
                if (d.SurfaceGravity > 0) parts.Add($"GRAVITY={d.SurfaceGravity / 9.80665:F2} G");
                if (d.SurfaceTemperature > 0) parts.Add($"SURFACE={d.SurfaceTemperature:F0} K");
                // Only a body that was really scanned has an atmosphere to report; an empty record must not read as "None".
                if (d.SurfaceGravity > 0 || !string.IsNullOrEmpty(d.PlanetClass))
                    parts.Add($"ATMOSPHERE={MainWindow.FormatAtmosphere(d.AtmosphereType)}");
            }
            try
            {
                double starK = d != null ? ParentStarTemperature(d) : (CurrentStarDetail?.SurfaceTemperature ?? 0);
                if (starK > 0) parts.Add($"~STAR={starK:F0}");
                if (d != null)
                {
                    double flux = PrimaryStarFlux(d);
                    if (flux > 0) parts.Add($"~FLUX={flux.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)}");
                    string? icon = MainWindow.MapPlanetClassToIconCode(d.PlanetClass);
                    if (icon != null && PlanetRenderer.IsLandableWorld(d, icon))
                    {
                        var look = PlanetRenderer.GetLandableWorldLook(d, icon, starK, ParentStarDistanceM(d), flux);
                        var g = System.Windows.Media.Color.FromRgb(
                            (byte)((look.Dark.R + look.Light.R * 1.5) / 2.5), (byte)((look.Dark.G + look.Light.G * 1.5) / 2.5), (byte)((look.Dark.B + look.Light.B * 1.5) / 2.5));
                        parts.Add($"~GROUND={g.R:X2}{g.G:X2}{g.B:X2}");
                    }
                }
            }
            catch (Exception ex) { Log.Write($"Surface tint skipped: {ex.Message}"); }
            return string.Join("|", parts);
        }

        // For the System Scan window — every locally-known detail for the CURRENT system only
        // (_bodyScanDetails already clears on a real system change, so no name-prefix filtering
        // needed). A defensive copy: the window builds its own snapshot rather than holding a
        // live reference into state this service keeps mutating.
        public List<BodyScanDetail> GetCurrentSystemBodyDetails() => _bodyScanDetails.Values.ToList();

        // The star that lights a body: of every star scanned in the system, the one whose light is strongest at the body (luminosity from radius and
        // temperature, over distance squared). Usually the primary, but a body around a far companion is lit by that companion (real: Qiedea DL-N c7-0 C 3,
        // a planet of the L6 dwarf C, 155,000 ls from the M0 primary, is red-lit by C: the dwarf's light there is about 100 times the primary's), while a moon of a Y dwarf
        // 1,862 ls from an A7 primary is lit by the A7 (Qiedea MX-T d3-2 AB 2 d: 1,000 times brighter than the dwarf's). Distance is the body's orbit round the star it
        // orbits, or else the difference of the light-second distances from arrival. A star reports its own temperature and no distance.
        private (double tempK, double distM, double flux, double lum) LightingStar(BodyScanDetail d) =>
            LightingFor(d, GetCurrentSystemBodyDetails(), CurrentStarDetail);

        // The lighting maths on its own (no watcher state): the body, every scanned body of its system, and the arrival star. Static so the look
        // regression harness (tools/LookHarness) lights bodies exactly as the app does.
        internal static (double tempK, double distM, double flux, double lum) LightingFor(BodyScanDetail d, List<BodyScanDetail> all, BodyScanDetail? primary)
        {
            var r = LightingForCore(d, all, primary);
            // A T Tauri star lights its bodies pink-mauve in game (Eafots EM-D b26-1, 2051 K, ice a pale lilac-pink); the look code reads this flag.
            d.LitByTts = !d.IsStar && r.tempK > 0 && r.tempK < 3500 && all.Concat(primary != null ? new[] { primary } : Array.Empty<BodyScanDetail>()).Any(x => x.IsStar && string.Equals(x.StarType, "TTS", StringComparison.OrdinalIgnoreCase) && Math.Abs(x.SurfaceTemperature - r.tempK) < 0.5);
            // The journal's luminosity makes a T Tauri star hundreds of times brighter than the game draws it: its inner bodies are lit normally but the outer ones go dark
            // (Eafots EM-D b26-1, relative flux 264 / 45 / 17.6 for A 5 / A 7 / A 8, drawn at about 0.5 / 0.3 / 0.07 of the app's brightness), so its flux counts for a 500th.
            if (d.LitByTts && !(d.PlanetClass ?? "").Contains("gas giant", StringComparison.OrdinalIgnoreCase)) r = (r.tempK, r.distM, r.flux / TtsFluxDivisor, r.lum);
            return r;
        }

        private const double TtsFluxDivisor = 500.0;

        private static (double tempK, double distM, double flux, double lum) LightingForCore(BodyScanDetail d, List<BodyScanDetail> all, BodyScanDetail? primary)
        {
            if (d.IsStar) return (d.SurfaceTemperature, 0, 0, 0);
            try
            {
                var stars = all.Where(x => x.IsStar).ToList();
                if (primary != null && !stars.Any(x => x.BodyID == primary.BodyID)) stars.Add(primary);
                stars = stars.Where(x => x.SurfaceTemperature > 0 && (x.Radius > 0 || x.AbsoluteMagnitude != 0)).ToList();
                // T and Y dwarfs give little visible light in game: where a real star delivers a usable share of its own full light, that star lights the body, although the
                // dwarf's bolometric brightness up close would win on flux (Scheau Phoe AO-G b3-1 B 4 and B 5 orbit a T dwarf and were lit
                // by the M star 427 Ls away, which gives them 8 times its full light). Farther out the dwarf still does it (GP-E b4-1 B 1, M star at 0.002, mauve; Qiedea TA-G b17-2 B 3, at 0.0003, red).
                static bool IsDimDwarf(BodyScanDetail s) => s.StarType is "T" or "Y";
                bool realStarReaches = stars.Any(s =>
                {
                    if (IsDimDwarf(s) || s.StarType == "L" || s.AbsoluteMagnitude == 0) return false;
                    double au = Math.Abs(d.DistanceFromArrivalLS - s.DistanceFromArrivalLS) * 299792458.0 / 1.496e11, l = Math.Pow(10, (4.83 - s.AbsoluteMagnitude) / 2.5);
                    return au > 0 && l / (au * au) / (0.011 * Math.Pow(l / 0.48, 0.6)) >= 0.02;
                });
                // A T dwarf keeps the planets close to it (1000 times its full light or more): AO-G b3-1 B 1 to B 3 and OV-L b0 B 1 and B 2 were dim maroon from their own dwarf.
                bool Close(BodyScanDetail s)
                {
                    double au = Math.Abs(d.DistanceFromArrivalLS - s.DistanceFromArrivalLS) * 299792458.0 / 1.496e11, l = Math.Pow(10, (4.83 - s.AbsoluteMagnitude) / 2.5);
                    return s.AbsoluteMagnitude != 0 && au > 0 && l / (au * au) / (0.011 * Math.Pow(l / 0.48, 0.6)) >= 1000;
                }
                if (realStarReaches) stars.RemoveAll(s => IsDimDwarf(s) && !Close(s));
                if (stars.Count == 0) return (primary?.SurfaceTemperature ?? 0, 0, 0, 0);

                // The star this body really orbits, and its orbit round it (the planet's, for a moon).
                int ownStarId = -1; double ownDist = 0;
                var cur = d;
                for (int i = 0; i < 6 && cur != null; i++)
                {
                    int pid = cur.ParentBodyID;
                    if (pid < 0) break;
                    var parent = all.FirstOrDefault(x => x.BodyID == pid) ?? (primary?.BodyID == pid ? primary : null);
                    if (parent == null) break;
                    // A pair partner's SemiMajorAxis is its orbit round the shared barycentre, not round the star: left unknown (0) so the arrival distances are used. (Real: Qiedea BO-W
                    // a42-1 9 and 10, 1.2e9 and 1.7e9 m round their barycentre but 6.5 AU from the L dwarf, were dark mauve in game and drawn fully lit while that orbit passed for the distance.)
                    if (parent.IsStar) { ownStarId = parent.BodyID; ownDist = cur.PairBarycenterID >= 0 ? 0 : cur.SemiMajorAxis; break; }
                    cur = parent;
                }

                double LumOf(BodyScanDetail st) => st.AbsoluteMagnitude != 0 ? Math.Pow(10, (4.83 - st.AbsoluteMagnitude) / 2.5) : Math.Pow(st.Radius / 6.957e8, 2) * Math.Pow(st.SurfaceTemperature / 5772.0, 4);
                // A body inside the reach of the star it orbits is lit by that star whatever other stars add (real: the planets of the L3 dwarf B in Qiedea OD-Q c6-0, 0.2 to 1 AU out, all took
                // its pink-red light although the K7 primary 10 AU away gave them slightly more in plain flux). Reach: 1.5 AU round an ordinary star, 3 AU round an L dwarf (see below).
                var ownStar = ownStarId >= 0 ? stars.FirstOrDefault(x => x.BodyID == ownStarId) : null;
                if (ownStar != null && ownDist >= 5e8 && ownDist <= (ownStar.SurfaceTemperature < 2400 ? 4.5e11 : 2.2e11))
                {
                    double ol = LumOf(ownStar), oau = ownDist / 1.496e11, ownFlux = ol / (oau * oau);
                    // ...unless the own star is so faint that another star swamps it (real: the moons of the 332 K Y dwarf 3 in Qiedea YM-Q d6-22, 0.14 and 0.23 AU out, took the F primary's
                    // white light 7 AU away, which gives them 20 000 to 56 000 times more; every verdict body lit by its own star had another star at 3.4 times at most). Then the brightest star lights it.
                    bool swamped = stars.Any(o =>
                    {
                        if (o.BodyID == ownStar.BodyID) return false;
                        double od = Math.Abs(d.DistanceFromArrivalLS - o.DistanceFromArrivalLS) * 299792458.0 / 1.496e11;
                        return od > 0 && LumOf(o) / (od * od) >= 100 * ownFlux;
                    });
                    if (!swamped) return (ownStar.SurfaceTemperature, ownDist, ownFlux, ol);
                }
                double OtherRelFlux(BodyScanDetail o)
                {
                    double od = Math.Abs(d.DistanceFromArrivalLS - o.DistanceFromArrivalLS) * 299792458.0 / 1.496e11;
                    if (od <= 0) return 0;
                    double ol = LumOf(o);
                    return ol / (od * od) / (0.011 * Math.Pow(ol / 0.48, 0.6));
                }
                (double tempK, double distM, double flux, double lum) best = (0, 0, -1, 0);
                foreach (var s in stars)
                {
                    // An orbit under 5e8 m is the body's tiny orbit round a barycentre it shares with a partner (B 1 and B 2 of DL-N c7-0, 1.7e8 m), not its distance from the star.
                    double distM = s.BodyID == ownStarId && ownDist >= 5e8
                        ? ownDist
                        : Math.Abs(d.DistanceFromArrivalLS - s.DistanceFromArrivalLS) * 299792458.0;
                    if (distM < 1e8) continue;   // unknown (no arrival distance on either side)
                    // The journal's AbsoluteMagnitude is the star's luminosity (checked against radius and temperature for an M0, an L1, an L6 and an A9: the same
                    // to three digits); fall back to radius and temperature when it is missing.
                    double rSun = s.Radius / 6.957e8;
                    double lum = s.AbsoluteMagnitude != 0 ? Math.Pow(10, (4.83 - s.AbsoluteMagnitude) / 2.5) : rSun * rSun * Math.Pow(s.SurfaceTemperature / 5772.0, 4);
                    double au = distM / 1.496e11;
                    double flux = lum / (au * au);
                    // Far from its own dim star, a brighter star elsewhere takes over the lighting (user, Qiedea DL-N c7-0 B 6, 4 AU from the L1 dwarf B: lit by the M0 primary
                    // 325 AU away). Physically B is 130 times brighter there, so the game is not simply flux. Where it flips, from the user's sightings: round the K6 star B of MH-V d2-1,
                    // B 1 (0.8 AU) and B 2 (1.3 AU) are lit locally and B 3 (1.8 AU) by the A7 primary, so about 1.5 AU (2.2e11 m); round the L dwarfs of DL-N c7-0, C 3 (2.3 AU) is local
                    // and B 6 (4.0 AU) is primary-lit, so about 3 AU (4.5e11 m). Two fits to few points, not a law; the old guess was: (B 5 and C 4 at
                    // 2.9 to 3.0 AU were still red-lit by their own dwarf, C 5 at 3.9 AU and B 6 at 4.0 AU were not).
                    if (s.BodyID == ownStarId && distM > (s.SurfaceTemperature < 2400 ? 4.5e11 : 2.2e11) && stars.Any(o => o.BodyID != s.BodyID && LumOf(o) > lum && OtherRelFlux(o) >= 0.02)) flux *= 0.001;
                    // (the takeover needs the other star to deliver a real share of ITS full-brightness level at the body: QY-P c6-0 B 9, 4.9 AU from the M3 star B and 248 AU from the K5 primary, was
                    // lit bright by B, not dimmed to the primary's few millionths)
                    if (flux > best.flux) best = (s.SurfaceTemperature, distM, flux, lum);
                }
                if (best.flux >= 0) return best;
                return (primary?.SurfaceTemperature ?? 0, 0, 0, 0);
            }
            catch (Exception ex) { Log.Error("LightingFor " + d.BodyName, ex); return (primary?.SurfaceTemperature ?? 0, 0, 0, 0); }
        }

        // Starlight relative to the lighting star's full-brightness level (see PrimaryStarFlux), from a LightingFor result.
        internal static double RelativeFlux((double tempK, double distM, double flux, double lum) ls) =>
            ls.flux <= 0 || ls.lum <= 0 ? 0 : ls.flux / (0.011 * Math.Pow(ls.lum / 0.48, 0.6));

        public double ParentStarTemperature(BodyScanDetail d) => LightingStar(d).tempK;
        public double ParentStarDistanceM(BodyScanDetail d) => LightingStar(d).distM;
        // Starlight at the body relative to the "full brightness" level for its lighting star (1 = full, less = dimmer; may exceed 1). The game seems to adapt
        // its exposure to the star: bodies of the K0 star FW-L c8-0 were normal at 0.011 Earth-Sun units and dim below, but the bodies of the L6 dwarf in DL-N c7-0
        // were bright at 1.8e-4 and dark by 1.4e-5. The reference level follows luminosity: 0.011 * (L / 0.48)^0.6, which fits both. 0 when unknown.
        public double PrimaryStarFlux(BodyScanDetail d) => RelativeFlux(LightingStar(d));

        // For the System Scan body panel's details: the star that lights the body, its distance and the relative light (1 = the star's full-brightness level).
        public (string name, double tempK, double distAU, double relLight) LightingInfo(BodyScanDetail d)
        {
            var ls = LightingStar(d);
            string name = "";
            var stars = GetCurrentSystemBodyDetails().Where(x => x.IsStar).ToList();
            if (CurrentStarDetail != null && !stars.Any(x => x.BodyID == CurrentStarDetail.BodyID)) stars.Add(CurrentStarDetail);
            var s = stars.FirstOrDefault(x => Math.Abs(x.SurfaceTemperature - ls.tempK) < 0.5);
            if (s != null) name = s.BodyName;
            return (name, ls.tempK, ls.distM / 1.496e11, PrimaryStarFlux(d));
        }

        // A "Belt Cluster" body's own Scan event carries almost nothing (BodyName/BodyID/
        // Parents/SemiMajorAxis at most — no RingClass, no composition) — that real data lives
        // on the parent RING's own entry instead, inside whichever star/planet it orbits' own
        // Rings list, under the ring's real Name (e.g. "Sol A Belt"). A cluster's own name is
        // always "<that ring name> Cluster <N>", so stripping the " Cluster N" suffix recovers
        // the exact ring name to search for.
        private static readonly System.Text.RegularExpressions.Regex BeltClusterSuffix =
            new(@" Cluster \d+$", System.Text.RegularExpressions.RegexOptions.Compiled);

        public static string GetBeltRingName(string beltClusterBodyName) => BeltClusterSuffix.Replace(beltClusterBodyName, "");

        // Real ring class (Icy/Rocky/Metallic/MetalRich, exact in-game spelling) for a belt
        // cluster's parent ring, found by searching every known body's own Rings list for a
        // name match — checks the current system first, then the never-cleared session cache
        // so a revisited system's belts still resolve.
        public string? GetBeltRingClass(string beltClusterBodyName)
        {
            var ringName = GetBeltRingName(beltClusterBodyName);
            string? Search(Dictionary<string, BodyScanDetail> details) => details.Values
                .SelectMany(d => d.Rings)
                .FirstOrDefault(r => string.Equals(r.Name, ringName, StringComparison.OrdinalIgnoreCase))?.RingClass;
            return Search(_bodyScanDetails) ?? Search(_sessionBodyDetails);
        }

        // Real distance from the star (metres) for the RING a belt cluster belongs to — for the
        // System Scan window's ordering. A belt cluster's own SemiMajorAxis (from its own Scan
        // event) turned out NOT to be a reliable real distance-from-star for this purpose (a
        // real screenshot showed belts sorting to the very end despite genuinely being closest
        // to the star) — same root-cause pattern already documented elsewhere in this file for
        // co-orbital clusters: a cluster's own reported position is relative to its LOCAL
        // grouping, not the star. The parent ring's own InnerRad, from the star/planet's own
        // Rings list, is real orbital data actually measured from the star and doesn't have
        // that problem.
        public double? GetBeltRingInnerRadius(string beltClusterBodyName)
        {
            var ringName = GetBeltRingName(beltClusterBodyName);
            double? Search(Dictionary<string, BodyScanDetail> details) => details.Values
                .SelectMany(d => d.Rings)
                .FirstOrDefault(r => string.Equals(r.Name, ringName, StringComparison.OrdinalIgnoreCase))?.InnerRad;
            return Search(_bodyScanDetails) ?? Search(_sessionBodyDetails);
        }

        // Genus names known from detailed planet scan (SAASignalsFound Genuses array)
        public List<string>          KnownGenera     { get; } = new();
        public List<ScannedOrganism> ScannedOrganisms { get; } = new();
        // Genera fully logged (3rd scan complete) — kept for sidebar display until body changes
        public List<ScannedOrganism> CompletedGenera  { get; } = new();
        // Geological sites discovered via CodexEntry on current body
        public List<ScannedGeoSite>  KnownGeoSites    { get; } = new();

        private readonly string _journalDir;
        private readonly string _statusFile;
        private readonly string _navRouteFile;
        private string? _lastNavRouteJson;

        // Route animations (plotted / cancelled / complete). The route's final system identifies it; NavRoute.json shrinks every jump but the final system stays put.
        private bool _navRouteSeen;                      // the first route read after launch is remembered silently, not announced
        private long _routeAnnouncedDest;                // final system of the route last announced (0 = none)
        private int _routeAnnouncedJumps;
        private double _routeAnnouncedLy;
        private string _routeAnnouncedClasses = "";
        private bool _routeClearedSinceAnnounce;         // NavRouteClear seen since: the next route read counts as a new plot even to the same system
        private int _routeSeq;                           // bumped by every plot / clear, so a delayed "cancelled" can tell it was overtaken
        private DateTime _routeCompletedAt = DateTime.MinValue;
        private long _hyperspaceTargetAddr;               // SystemAddress of the hyperspace jump in flight (live): the game writes NavRouteClear during the last jump, ~10 s before the arrival that completes the route
        // stage = "PLOTTED" / "CANCELLED" / "COMPLETE", then the jump count, total light-years and eight star-class letters sampled along the route. Live only.
        public event Action<string, int, double, string>? RouteChanged;
        private bool _routeClearedLive;
        private string? _routeJsonAtClear;
        private string _currentJournalFile = "";
        private long   _journalPosition;
        private int _lastLoggedGuiFocus = 0;
        // Captured from each journal file's own "Fileheader" line (game version/build) — EDSM's
        // journal API rejects every submission with msgnum 207 ("Game/Build version not found")
        // without these attached, so they need to be known before the first live upload of the
        // session. Captured during backfill too (Fileheader appears once per file, replayed or
        // not) so they're already set by the time the first real live event fires.
        private string _gameVersion = "";
        private string _gameBuild   = "";
        private readonly CancellationTokenSource _cts = new();

        // The route's full history/total, persisted via RouteCache so it survives an app or
        // game restart mid-route — see EnsureRouteState. Loaded lazily on first use.
        private RouteCacheData? _routeCache;

        // Watches for new Journal.*.log files being created by the game.
        // When a new file appears, triggers ForceRefresh after a short delay
        // to give the game time to write the file header before we read it.
        private FileSystemWatcher? _journalWatcher;

        public EliteWatcherService(string journalDir)
        {
            _journalDir = journalDir;
            _statusFile = Path.Combine(journalDir, "Status.json");
            _navRouteFile = Path.Combine(journalDir, "NavRoute.json");
        }

        // ---------------------------------------------------------------
        private readonly ManualResetEventSlim _statusReady = new ManualResetEventSlim(false);

        public void Start()
        {
            Log.Write("EliteWatcherService.Start() called");

            // What happened while the app was closed: tallied from the journal since the last heartbeat, then shown (now if the commander is already playing, else when they load in).
            var catchSince = CatchUp.ReadLastRun();
            CatchUp.Touch();
            _heartbeat = new System.Threading.Timer(_ => CatchUp.Touch(), null, 10000, 10000);
            if (catchSince.HasValue)
                Task.Run(async () =>
                {
                    try
                    {
                        var r = CatchUp.Build(_journalDir, catchSince.Value);
                        if (r == null || _disposed) { Log.Write("CatchUp: nothing to show"); return; }
                        Log.Write($"CatchUp: {r.Events} events since {catchSince.Value:u}, playing={r.Playing}");
                        if (!r.Playing) { _catchUpPending = r.Detail; return; }
                        await Task.Delay(5000).ConfigureAwait(false);
                        if (!_disposed) CatchUpEvent?.Invoke(r.Detail);
                    }
                    catch (Exception ex) { Log.Write($"CatchUp failed: {ex.GetType().Name}: {ex.Message}"); }
                });

            // Immediately load the last active body from cache — works even if the game
            // isn't running yet. The ship hasn't moved since last session.
            var (cachedBody, cachedData) = ScanCache.LoadLastActiveBody();
            if (!string.IsNullOrEmpty(cachedBody))
            {
                CurrentBody    = cachedBody;
                CachedBodyName = cachedBody;

                // Only load COMPLETED organisms from cache — incomplete ones will be
                // rebuilt correctly from journal backfill to ensure correct colour/state
                var completedOnly = cachedData.Organisms.Where(o => o.IsComplete).ToList();
                lock (ScannedOrganisms)
                {
                    ScannedOrganisms.Clear();
                    // Unfinished sampling comes back too: the journal alone cannot rebuild it (ScanOrganic has no position).
                    ScannedOrganisms.AddRange(completedOnly);
                    ScannedOrganisms.AddRange(cachedData.Organisms.Where(o => !o.IsComplete));
                }
                // Populate CompletedGenera so sidebar Total Payout shows correctly after restart
                lock (CompletedGenera)
                {
                    CompletedGenera.Clear();
                    foreach (var o in completedOnly.GroupBy(o => o.Genus, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
                        CompletedGenera.Add(o);
                }
                BiologyCount  = cachedData.BiologyCount;
                GeologyCount  = cachedData.GeologyCount;
                WasFootfalled = cachedData.WasFootfalled;
                lock (KnownGenera)
                {
                    KnownGenera.Clear();
                    KnownGenera.AddRange(cachedData.KnownGenera);
                }
                lock (KnownGeoSites)
                {
                    KnownGeoSites.Clear();
                    KnownGeoSites.AddRange(cachedData.GeoSites);
                }
                lock (_bodyBioSignals)
                    if (cachedData.BiologyCount > 0)
                        _bodyBioSignals[cachedBody] = cachedData.BiologyCount;
                SetDisplayedBody(cachedBody);
                Log.Write($"Start: loaded {completedOnly.Count} completed organisms for '{cachedBody}' (incomplete will rebuild from journal)");
            }

            // Determine the current system from recent journals BEFORE JournalLoop starts.
            // This ensures BackfillJournal can correctly reject cached bodies from other systems.
            try
            {
                var recentJournals = Directory.GetFiles(_journalDir, "Journal.*.log")
                    .OrderByJournalDateDescending().Take(10).ToArray();
                foreach (var jf in recentJournals)
                {
                    var lines = SafeReadAllLines(jf);
                    for (int i = lines.Count - 1; i >= 0; i--)
                    {
                        var o = TryParse(lines[i]); if (o == null) continue;
                        var ev = o.Value<string>("event");
                        if (ev == "FSDJump" || ev == "CarrierJump" || ev == "Location")
                        {
                            var sys = o.Value<string>("StarSystem") ?? "";
                            if (!string.IsNullOrEmpty(sys))
                            {
                                StarSystem = sys;
                                Log.Write($"Start: current system from journals='{StarSystem}'");
                                break;
                            }
                        }
                    }
                    if (!string.IsNullOrEmpty(StarSystem)) break;
                }
            }
            catch (Exception ex) { Log.Write($"Start: failed to read current system from journals: {ex.Message}"); }

            Task.Run(() => StatusPollLoop(_cts.Token));
            Task.Run(() => JournalLoop(_cts.Token));

            // Watch for new journal files created by the game.
            // Elite Dangerous rolls to a new Journal.*.log on each game launch,
            // which can confuse the backfill logic. Detecting creation immediately
            // lets us trigger a clean ForceRefresh instead of relying on the
            // partial state-preservation path in the normal file-switch handler.
            try
            {
                if (Directory.Exists(_journalDir))
                {
                    _journalWatcher = new FileSystemWatcher(_journalDir, "Journal.*.log")
                    {
                        NotifyFilter           = NotifyFilters.FileName,
                        IncludeSubdirectories  = false,
                        EnableRaisingEvents    = true,
                    };
                    _journalWatcher.Created += OnNewJournalFileCreated;
                    Log.Write("JournalWatcher: watching for new Journal files");
                }
            }
            catch (Exception ex)
            {
                Log.Write($"JournalWatcher: failed to start — {ex.Message}");
            }

            Log.Write("EliteWatcherService.Start() returning");
        }

        // ---------------------------------------------------------------
        // Poll Status.json every 30ms — catches every game write immediately
        // Initial 500ms delay staggers us off the Stream Deck plugin's polling tick
        private void StatusPollLoop(CancellationToken ct)
        {
            Log.Write("StatusPollLoop started — waiting 500ms to stagger off Stream Deck tick");
            Thread.Sleep(500);
            Log.Write("StatusPollLoop: stagger delay done, starting poll");
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    // Always re-read Status.json rather than gating on a changed
                    // File.GetLastWriteTimeUtc — that static, path-based overload is a known
                    // .NET/Windows footgun: it can cache file-attribute data internally per
                    // process and keep returning the SAME stale timestamp for the rest of the
                    // process's life even while the file is actively being rewritten. That
                    // silently froze CurrentStatus at whatever it read on the very first poll —
                    // a real captured symptom: the app stayed stuck on the Deorbit screen
                    // indefinitely after the player left the body, because HasPosition never
                    // updated again for the rest of the session. The file is tiny and this
                    // parses in microseconds, so reading it unconditionally every 30ms tick
                    // costs nothing and removes the whole failure mode.
                    if (File.Exists(_statusFile))
                    {
                        ReadStatus();
                        // Signal journal loop that we have a valid status reading
                        if (CurrentStatus.HasPosition && !_statusReady.IsSet)
                        {
                            Log.Write("StatusPollLoop: position confirmed, signalling journal loop");
                            _statusReady.Set();
                        }
                    }
                    // Same footgun as Status.json above, same fix: the static path-based
                    // File.GetLastWriteTimeUtc overload this used to gate on can cache a file's
                    // attribute data internally per process and keep returning the SAME stale
                    // timestamp for the rest of the process's life even while NavRoute.json is
                    // actively being rewritten — which silently froze LoadNavRoute() from ever
                    // running again after its first read, leaving REMAINING DIST stuck at the
                    // route's original total forever. The file is tiny, so just re-read it
                    // unconditionally every tick.
                    if (File.Exists(_navRouteFile))
                        LoadNavRoute();
                }
                catch (IOException) { /* a file mid-write by the game: next tick */ }
                catch (Newtonsoft.Json.JsonException) { /* half-written file: next tick */ }
                catch (System.Text.Json.JsonException) { /* same */ }
                catch (Exception ex) { Log.Error("Status/NavRoute poll", ex); }
                Thread.Sleep(30);
            }
        }

        // ---------------------------------------------------------------
        // Derives ShipAnchor/SrvAnchor/ShipDepartureCrossed purely from Status.json flag
        // transitions — no journal parsing needed. Runs on every poll tick.
        private void UpdateShipDepartureTracking(EliteStatus status)
        {
            var prev = _prevStatus;
            var bodyForAnchor = !string.IsNullOrEmpty(status.BodyName) ? status.BodyName : CurrentBody;

            bool abroadGroundedShip = status.Landed && !status.InSRV && !status.OnFoot && !status.InFighter;
            bool wasAbroadGroundedShip = prev != null && prev.Landed && !prev.InSRV && !prev.OnFoot && !prev.InFighter;

            if (prev == null || abroadGroundedShip != wasAbroadGroundedShip)
                Log.Write($"ShipDeparture: abroadGroundedShip={abroadGroundedShip} Landed={status.Landed} InSRV={status.InSRV} OnFoot={status.OnFoot} InFighter={status.InFighter} HasPosition={status.HasPosition} body='{bodyForAnchor}' lat={status.Latitude} lon={status.Longitude}");

            if (abroadGroundedShip && status.HasPosition && !string.IsNullOrEmpty(bodyForAnchor))
            {
                // Continuously refresh while aboard the grounded ship — handles touchdown,
                // resuming mid-session, and re-boarding all for free. Freezes the instant
                // the player leaves (this branch stops running), holding the last position.
                if (ShipAnchor == null)
                    Log.Write($"ShipDeparture: ShipAnchor first set for '{bodyForAnchor}' at {status.Latitude},{status.Longitude}");
                ShipAnchor = new AnchorPoint { Latitude = status.Latitude, Longitude = status.Longitude };
                ScanCache.SaveShipAnchor(bodyForAnchor, status.Latitude, status.Longitude);
                ShipDepartureCrossed = false;
            }

            if (prev != null && !string.IsNullOrEmpty(bodyForAnchor))
            {
                if (prev.InSRV && status.OnFoot)
                {
                    // Just climbed out of the SRV — it's parked where we're standing.
                    Log.Write($"ShipDeparture: SrvAnchor set for '{bodyForAnchor}' at {status.Latitude},{status.Longitude}");
                    SrvAnchor = new AnchorPoint { Latitude = status.Latitude, Longitude = status.Longitude };
                    ScanCache.SaveSrvAnchor(bodyForAnchor, status.Latitude, status.Longitude);
                }
                else if (prev.InSRV && abroadGroundedShip)
                {
                    // The SRV was picked up by the ship (DockSRV): it is no longer parked on the surface, so its marker goes.
                    Log.Write($"ShipDeparture: SrvAnchor cleared for '{bodyForAnchor}' (SRV docked into the ship)");
                    SrvAnchor = null;
                    ScanCache.ClearSrvAnchor(bodyForAnchor);
                }
                else if (prev.OnFoot && status.InSRV)
                {
                    // Climbed back into the SRV we were tracking.
                    Log.Write($"ShipDeparture: SrvAnchor cleared for '{bodyForAnchor}' (re-embarked)");
                    SrvAnchor = null;
                    ScanCache.ClearSrvAnchor(bodyForAnchor);
                }
            }

            // Distance alone only counts on foot. In the SRV the ship has both stayed down well past the range (Qiedea YM-Q d6-27 ABC 2 c) and left (Soul Sector JM-W d1-18 5 a),
            // so there the radar shows the ring but keeps the SHIP dot until the game reports the departure (Liftoff PlayerControlled:false).
            if (!ShipDepartureCrossed && ShipAnchor != null && status.OnFoot && status.HasPosition)
            {
                double dist = DistanceMeters(status.Latitude, status.Longitude,
                    ShipAnchor.Latitude, ShipAnchor.Longitude, status.PlanetRadius);
                if (dist >= ShipDepartureThresholdMetres)
                    ShipDepartureCrossed = true;
            }

            _prevStatus = status;
        }

        // Diagnostic (only with BIORADAR_DIAG set): logs every Status.json flag bit that changes, with the name Frontier's docs give it, so timing questions about the
        // game's own sequences (the three stages of a hyperspace jump, for one) can be answered from the log instead of guessed.
        private static readonly string[] FlagNames =
        {
            "Docked", "Landed", "GearDown", "ShieldsUp", "Supercruise", "FlightAssistOff", "Hardpoints", "InWing", "Lights", "CargoScoop",
            "SilentRunning", "ScoopingFuel", "SrvHandbrake", "SrvTurretView", "SrvTurretRetracted", "SrvDriveAssist", "FsdMassLocked", "FsdCharging",
            "FsdCooldown", "LowFuel", "Overheating", "HasLatLong", "InDanger", "BeingInterdicted", "InMainShip", "InFighter", "InSRV", "HudAnalysis",
            "NightVision", "AltFromAvgRadius", "FsdJump", "SrvHighBeam",
        };
        // Diagnostics (flag changes here, animation frame rate in MainWindow) are written to the log only when the BIORADAR_DIAG environment variable
        // is set before starting the app; they answered timing questions and are otherwise just log noise.
        internal static readonly bool DiagLogging = Environment.GetEnvironmentVariable("BIORADAR_DIAG") != null;
        private uint _logPrevFlags, _logPrevFlags2;
        private bool _logHavePrevFlags;

        private void LogFlagChanges(EliteStatus s)
        {
            if (!DiagLogging) return;
            if (_logHavePrevFlags)
            {
                uint d1 = s.Flags ^ _logPrevFlags, d2 = s.Flags2 ^ _logPrevFlags2;
                if (d1 != 0 || d2 != 0)
                {
                    var parts = new List<string>();
                    for (int i = 0; i < 32; i++)
                        if ((d1 & (1u << i)) != 0) parts.Add(((s.Flags & (1u << i)) != 0 ? "+" : "-") + FlagNames[i]);
                    for (int i = 0; i < 32; i++)
                        if ((d2 & (1u << i)) != 0) parts.Add(((s.Flags2 & (1u << i)) != 0 ? "+" : "-") + "F2." + i);
                    Log.Write("StatusFlags: " + string.Join(" ", parts));
                }
            }
            _logPrevFlags = s.Flags; _logPrevFlags2 = s.Flags2; _logHavePrevFlags = true;
        }

        // Raises a flag's event when it changed since the last read (and may play), logging which way it went; the first read only sets the baseline.
        private bool _cooldownAtBody;   // the last supercruise exit was at a planet or moon: the FSD cooldown animations stay quiet until the next jump or supercruise
        private string _jumpStarSystem = "", _jumpStarClass = "";   // the destination's star class from the journal's StartJump: the FSDJump line itself carries no class
        private readonly DateTime _appStartedAt = DateTime.UtcNow;
        private bool _cooldownAfterJump;   // a hyperspace jump was started and no supercruise entry or exit since: the FSD "cooling" animation stays quiet (the "ready" one still plays)
        // Leaving the SRV, the game clears drive assist, the handbrake and the turret view in Status.json a moment BEFORE it writes the Disembark / DockSRV journal line that opens the quiet window,
        // so their "off" edge would play as the commander steps out. An off edge therefore waits 0.8 s; by then the journal line has arrived and the edge is swallowed.
        private readonly Dictionary<string, DateTime> _srvOffSince = new();
        private void SrvFlagEdge(string key, ref bool? was, bool now, bool mayPlay, string logOn, string logOff, Action<bool>? fire)
        {
            if (was != null && was != now && !now)
            {
                if (!_srvOffSince.TryGetValue(key, out var since)) { _srvOffSince[key] = DateTime.UtcNow; return; }
                if ((DateTime.UtcNow - since).TotalSeconds < 0.8) return;
            }
            _srvOffSince.Remove(key);
            FlagEdge(ref was, now, mayPlay, logOn, logOff, fire);
        }
        private static void FlagEdge(ref bool? was, bool now, bool mayPlay, string logOn, string logOff, Action<bool>? fire)
        {
            if (mayPlay && was != null && was != now) { Log.Write(now ? logOn : logOff); fire?.Invoke(now); }
            was = now;
        }

        // ---------------------------------------------------------------
        private void ReadStatus()
        {
            try
            {
                if (!File.Exists(_statusFile)) return;

                string json;
                using (var fs = new FileStream(_statusFile, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs))
                    json = sr.ReadToEnd();

                if (string.IsNullOrWhiteSpace(json)) return;

                // The main-menu state (journal Music "MainMenu") is only trusted while Status.json stays untouched: the game writes it continuously in play and not at the
                // menu, so any rewrite after the menu was seen means the player is back in the game (also guards against a "MainMenu" track that is not a real menu).
                if (InMainMenu)
                {
                    if (_menuStatusJson == null) _menuStatusJson = json;
                    else if (json != _menuStatusJson) { InMainMenu = false; _menuStatusJson = null; }
                }
                else _menuStatusJson = null;

                var obj = JObject.Parse(json);
                var flagsRaw  = obj.Value<long?>("Flags")  ?? 0;
                var flags2Raw = obj.Value<long?>("Flags2") ?? 0;

                var fuelObj = obj["Fuel"];
                var status = new EliteStatus
                {
                    Flags        = (uint)(flagsRaw  & 0xFFFFFFFF),
                    Flags2       = (uint)(flags2Raw & 0xFFFFFFFF),
                    Latitude     = obj.Value<double?>("Latitude")     ?? 0,
                    Longitude    = obj.Value<double?>("Longitude")    ?? 0,
                    Altitude     = obj.Value<double?>("Altitude")     ?? 0,
                    Heading      = obj.Value<double?>("Heading")      ?? 0,
                    BodyName     = obj.Value<string>("BodyName")      ?? "",
                    PlanetRadius = obj.Value<double?>("PlanetRadius") ?? 0,
                    FuelMain      = fuelObj?.Value<double?>("FuelMain")      ?? 0,
                    FuelReservoir = fuelObj?.Value<double?>("FuelReservoir") ?? 0,
                    Cargo         = obj.Value<double?>("Cargo") ?? 0,
                    SuitTemperatureK = obj.Value<double?>("Temperature") ?? 0,
                    Oxygen = obj.Value<double?>("Oxygen") ?? 0,
                    Health = obj.Value<double?>("Health") ?? 0,
                    GuiFocus      = (int)(obj.Value<long?>("GuiFocus") ?? -1),
                };
                NomadLive.Altitude = status.HasPosition ? status.Altitude : 0;

                // GuiFocus 9 is our best-effort read of "FSS scanner has focus" — not
                // independently confirmed against a real capture the way IsGliding was.
                // Log every distinct non-zero value so the first real FSS session can
                // confirm or correct it.
                if (status.GuiFocus != 0 && status.GuiFocus != _lastLoggedGuiFocus)
                {
                    Log.Write($"ReadStatus: GuiFocus={status.GuiFocus}");
                    _lastLoggedGuiFocus = status.GuiFocus;
                }
                else if (status.GuiFocus == 0)
                {
                    _lastLoggedGuiFocus = 0;
                }

                CurrentStatus = status;
                ShipEvents.ObserveStatus(status);
                LogFlagChanges(status);
                if (CurrentDestination != null)
                {
                    // Fuel and cargo are the ship's only while aboard it (in the SRV or on foot Status.json reports the SRV's / suit's own, or nothing); the last ship values are kept otherwise.
                    if (!status.InSRV && !status.OnFoot && !status.InFighter && status.Flags != 0)
                    {
                        CurrentDestination.FuelMain      = status.FuelMain;
                        CurrentDestination.FuelKnown     = true;
                        CurrentDestination.FuelReservoir = status.FuelReservoir;
                        CurrentDestination.CargoTons     = status.Cargo;
                        _lastShipFuel = (status.FuelMain, status.FuelReservoir);
                    }
                    else ApplyLastKnownFuel(CurrentDestination);
                    CurrentDestination.CurrentJumpRange = ComputeJumpRange(CurrentDestination, CurrentDestination.FuelMain);
                }

                // Changing vehicle or context (out of the ship, into the SRV, into supercruise, docking, a menu or loading screen with empty flags) makes the HUD flags rearrange
                // themselves. That isn't the commander's doing, so for a few seconds the flag animations below only track the new state and stay silent.
                int ctx = (status.InSRV ? 1 : 0) | (status.OnFoot ? 2 : 0) | (status.InFighter ? 4 : 0) | (status.Docked ? 8 : 0) | (status.Landed ? 16 : 0) | (status.Supercruise ? 32 : 0) | (status.Flags == 0 ? 64 : 0);
                if (_statusContext != null && _statusContext != ctx) StartHudQuiet("context change");
                _statusContext = ctx;
                bool quiet = DateTime.UtcNow < _hudQuietUntil;

                // HUD mode (Flags bit 27): the first read only sets the baseline, so nothing plays at start-up.
                if (!quiet && _wasAnalysis != null && _wasAnalysis != status.AnalysisMode) { Log.Write(status.AnalysisMode ? "HUD switched to Analysis mode" : "HUD switched to Combat mode"); HudModeChanged?.Invoke(status.AnalysisMode); }
                _wasAnalysis = status.AnalysisMode;

                // Landing gear (Flags bit 2): the first read only sets the baseline.
                // While you are in the SRV or on foot, a gear change is the ship's own: gear down is a recalled ship coming in (the start of its flight, about half a minute before its Touchdown event), and gear up is the dismissed
                // ship leaving (its Liftoff event announces that). Neither is you working the gear, so the gear animation stays silent and the recall animation plays now.
                _awayFromShip = status.InSRV || status.OnFoot;
                if (!quiet && _wasGear != null && _wasGear != status.LandingGearDown)
                {
                    Log.Write(status.LandingGearDown ? "Landing gear down" : "Landing gear up");
                    if (_awayFromShip)
                    {
                        if (status.LandingGearDown && (DateTime.UtcNow - _recallAnnouncedAt).TotalSeconds > 120) { _recallAnnouncedAt = DateTime.UtcNow; ShipCallEvent?.Invoke("RECALL"); }
                    }
                    else GearChanged?.Invoke(status.LandingGearDown);
                }
                _wasGear = status.LandingGearDown;

                // Hardpoints (Flags bit 6): the first read only sets the baseline.
                // The Discovery Scanner (the system honk) puts the hardpoints flag out too, and that isn't weapons. Weapons can't be deployed in supercruise (where most honks happen), so stay silent there;
                // and in normal space the honk's journal event (FSSDiscoveryScan) comes at the end of the hold, so the retract that follows it is silent as well.
                if (!quiet && _wasHardpoints != null && _wasHardpoints != status.HardpointsDeployed)
                {
                    bool deployed = status.HardpointsDeployed;
                    Log.Write(deployed ? "Hardpoints deployed" : "Hardpoints retracted");
                    if (status.Supercruise) Log.Write("Hardpoints animation skipped: in supercruise (the Discovery Scanner)");
                    else if (!deployed && (DateTime.UtcNow - _lastHonk).TotalSeconds < 20) Log.Write("Hardpoints animation skipped: right after a discovery scan");
                    else HardpointsChanged?.Invoke(deployed);
                }
                _wasHardpoints = status.HardpointsDeployed;

                // Cargo scoop (Flags bit 9): the first read only sets the baseline.
                if (!quiet && _wasCargoScoop != null && _wasCargoScoop != status.CargoScoopDeployed) { Log.Write(status.CargoScoopDeployed ? "Cargo scoop deployed" : "Cargo scoop retracted"); CargoScoopChanged?.Invoke(status.CargoScoopDeployed); }
                _wasCargoScoop = status.CargoScoopDeployed;

                // Headlights (Flags bit 8 lights on, bit 31 SRV high beam): the first read only sets the baseline.
                if (!quiet && _wasLights != null && _wasLights != status.HeadlightMode) { Log.Write($"Headlights {status.HeadlightMode.ToLowerInvariant()}"); HeadlightsChanged?.Invoke(status.HeadlightMode); }
                _wasLights = status.HeadlightMode;

                // Night vision (Flags bit 28): the first read only sets the baseline.
                if (!quiet && _wasNightVision != null && _wasNightVision != status.NightVisionOn) { Log.Write(status.NightVisionOn ? "Night vision on" : "Night vision off"); NightVisionChanged?.Invoke(status.NightVisionOn); }
                _wasNightVision = status.NightVisionOn;

                // Flag edges: the first read only sets the baseline, which follows the flag everywhere. The SRV flags only play while in the SRV.
                // Shields (bit 3), SRV drive assist (15), SRV handbrake (12), SRV turret (13, set = in the turret view), silent running (10).
                if (!status.InSRV && !status.OnFoot && !status.InFighter && status.Flags != 0) _shipShieldsUp = status.ShieldsUp;
                FlagEdge(ref _wasShields, status.ShieldsUp, !quiet, "Shields up", "Shields down", ShieldsChanged);
                SrvFlagEdge("assist", ref _wasDriveAssist, status.SrvDriveAssist, !quiet && status.InSRV, "Drive assist on", "Drive assist off", DriveAssistChanged);
                SrvFlagEdge("brake", ref _wasHandbrake, status.SrvHandbrake, !quiet && status.InSRV, "Handbrake on", "Handbrake off", HandbrakeChanged);
                SrvFlagEdge("turret", ref _wasTurretDeployed, status.SrvTurretView,!quiet && status.InSRV, "Turret deployed", "Turret retracted", TurretChanged);
                FlagEdge(ref _wasSilentRunning, status.SilentRunning, !quiet, "Silent running on", "Silent running off", SilentRunningChanged);
                FlagEdge(ref _wasSco, status.ScoActive, !quiet && status.Supercruise, "Supercruise overcharge engaged", "Supercruise overcharge disengaged", SupercruiseOverdriveChanged);
                // The cooldown starts the moment a jump ends, inside the quiet window that jump opens, so the start is not held back by it; only the "ready" end respects it.
                FlagEdge(ref _wasCooldown, status.FsdCooldown, !status.InSRV && !status.InFighter && !status.OnFoot && !_cooldownAtBody && !(status.FsdCooldown && _cooldownAfterJump) && (status.FsdCooldown || !quiet), "FSD cooling down", "FSD ready", FsdCooldownChanged);
                FlagEdge(ref _wasMassLocked,status.MassLocked, !quiet && !status.InSRV && !status.InFighter && !status.OnFoot && !status.Docked && !status.Landed, "Mass locked", "Mass lock cleared", RaiseMassLock);
                FlagEdge(ref _wasAssist,status.SupercruiseAssist, !quiet && status.Supercruise, "Supercruise assist engaged", "Supercruise assist disengaged", SupercruiseAssistChanged);

                // Being interdicted (Flags bit 23): plays when it comes on, not held back by the quiet window (the drop out of supercruise that follows would start one), at most once every 5 s.
                if (_wasInterdicted == false && status.BeingInterdicted && (DateTime.UtcNow - _lastInterdictionBanner).TotalSeconds >= 5) { Log.Write("Interdiction started"); _lastInterdictionBanner = DateTime.UtcNow; InterdictionStarted?.Invoke(); }
                _wasInterdicted = status.BeingInterdicted;

                // Overheating (Flags bit 20): plays when it comes on, at most once every 10 s since heat flickers around 100%. The first read only sets the baseline.
                if (!quiet && _wasOverheating == false && status.Overheating && (DateTime.UtcNow - _lastOverheatBanner).TotalSeconds >= 10) { Log.Write("Overheating"); _lastOverheatBanner = DateTime.UtcNow; OverheatStarted?.Invoke(); }
                _wasOverheating = status.Overheating;

                // Low fuel: below 25% of the main tank is LOW, below 10% CRITICAL. Each level plays once on the way down and re-arms only after fuel climbs 5 points back above it (scooping near the line stays quiet).
                // Ship only (Status.json has no ship fuel on foot or in the SRV); without a tank size the game's own low-fuel flag (bit 19) gives LOW only.
                if (!status.OnFoot && !status.InSRV && !status.InFighter && status.Flags != 0)
                {
                    double cap = CurrentDestination?.FuelCapacityMain ?? 0, frac = cap > 0 ? status.FuelMain / cap : -1;
                    int cur = _fuelLevel ?? 0, lvl = frac >= 0
                        ? (frac < 0.10 || (cur >= 2 && frac < 0.15) ? 2 : frac < 0.25 || (cur >= 1 && frac < 0.30) ? 1 : 0)
                        : ((status.Flags & (1u << 19)) != 0 ? 1 : 0);
                    if (!quiet && _fuelLevel != null && lvl > cur) { Log.Write($"Fuel {(lvl == 2 ? "critical" : "low")} ({(frac >= 0 ? frac.ToString("P0") : "flag")})"); FuelWarning?.Invoke(lvl == 2 ? "CRITICAL" : "LOW"); }
                    _fuelLevel = lvl;
                }

                // Flight assist (Flags bit 5 is set when it is OFF): the first read only sets the baseline.
                if (!quiet && _wasFlightAssistOff != null && _wasFlightAssistOff != status.FlightAssistOff) { Log.Write(status.FlightAssistOff ? "Flight assist off" : "Flight assist on"); FlightAssistChanged?.Invoke(!status.FlightAssistOff); }
                _wasFlightAssistOff = status.FlightAssistOff;

                // Low oxygen / low health on foot (Flags2 bits 6 and 7; Status.json also carries the levels, and a level under 25% counts too in case a bit is not what the docs say).
                // Plays when it comes on, at most once every 20 s per kind since the level can flicker around the line. The first read only sets the baseline.
                if (status.OnFoot)
                {
                    bool lowO2 = status.LowOxygen || (status.Oxygen > 0 && status.Oxygen < 0.25), lowHp = status.LowHealth || (status.Health > 0 && status.Health < 0.25);
                    if (!quiet && _wasLowO2 == false && lowO2 && (DateTime.UtcNow - _lastLowO2).TotalSeconds >= 20)
                    { _lastLowO2 = DateTime.UtcNow; Log.Write($"Low oxygen (flag {status.LowOxygen}, level {status.Oxygen:P0})"); VitalsLow?.Invoke("OXYGEN", status.Oxygen > 0 ? status.Oxygen : 0.2); }
                    if (!quiet && _wasLowHealth == false && lowHp && (DateTime.UtcNow - _lastLowHealth).TotalSeconds >= 20)
                    { _lastLowHealth = DateTime.UtcNow; Log.Write($"Low health (flag {status.LowHealth}, level {status.Health:P0})"); VitalsLow?.Invoke("HEALTH", status.Health > 0 ? status.Health : 0.2); }
                    _wasLowO2 = lowO2; _wasLowHealth = lowHp;

                    // Too hot / too cold (Flags2 bits 9 and 11 / 8 and 10): plays when the level rises (1 = hot / cold, 2 = very hot / very cold), at most once every 15 s unless it escalates.
                    // The first read on foot only sets the baseline.
                    int heat = status.HeatTier, cold = status.ColdTier;
                    // Stepping out of the ship into cold or heat that is already there is a rise from nothing (the baseline is 0); only an app started while already on foot takes the current level as its baseline.
                    bool liveStart = (DateTime.UtcNow - _appStartedAt).TotalSeconds > 15;
                    _heatTierPrev ??= liveStart ? 0 : heat; _coldTierPrev ??= liveStart ? 0 : cold;
                    if (!quiet && _heatTierPrev != null && heat > _heatTierPrev && ((DateTime.UtcNow - _lastHeatBanner).TotalSeconds >= 15 || heat > _heatTierFired))
                    { _lastHeatBanner = DateTime.UtcNow; _heatTierFired = heat; Log.Write($"Suit too hot: level {heat}, {status.SuitTemperatureK:0} K"); ThermalWarning?.Invoke(true, heat, status.SuitTemperatureK); }
                    if (!quiet && _coldTierPrev != null && cold > _coldTierPrev && ((DateTime.UtcNow - _lastColdBanner).TotalSeconds >= 15 || cold > _coldTierFired))
                    { _lastColdBanner = DateTime.UtcNow; _coldTierFired = cold; Log.Write($"Suit too cold: level {cold}, {status.SuitTemperatureK:0} K"); ThermalWarning?.Invoke(false, cold, status.SuitTemperatureK); }
                    if (heat == 0 && (DateTime.UtcNow - _lastHeatBanner).TotalSeconds >= 15) _heatTierFired = 0;
                    if (cold == 0 && (DateTime.UtcNow - _lastColdBanner).TotalSeconds >= 15) _coldTierFired = 0;
                    if (!quiet) { _heatTierPrev = heat; _coldTierPrev = cold; }   // held through the quiet window after disembarking, so a level already there plays when it ends
                }
                else { _wasLowO2 = null; _wasLowHealth = null; _heatTierPrev = null; _coldTierPrev = null; _heatTierFired = 0; _coldTierFired = 0; }

                // Colony range: the ring around every unfinished sample (the species' range, drawn on the radar). Walking out of all of them means the next sample can be taken ("cleared"); walking back
                // in means too close. Taking a sample puts the commander at the new dot's centre, which is not announced (the sample animation covers it): a new dot in the list, or a body change,
                // silences entering for 8 s. 3 m of hysteresis keeps GPS jitter at the edge from flickering. The first read only sets the baseline.
                if ((status.OnFoot || status.InSRV) && status.HasPosition && status.PlanetRadius > 0)
                {
                    ScannedOrganism[] open; int dots;
                    lock (ScannedOrganisms) { dots = ScannedOrganisms.Count; open = ScannedOrganisms.Where(o => !o.IsComplete && o.ScanCount < 3 && o.HasPosition).ToArray(); }
                    if (dots != _colonyDotTotal || !string.Equals(CurrentBody, _colonyBody, StringComparison.OrdinalIgnoreCase)) _colonyLastSample = DateTime.UtcNow;
                    if (!string.Equals(CurrentBody, _colonyBody, StringComparison.OrdinalIgnoreCase)) _colonyInside = null;
                    _colonyDotTotal = dots; _colonyBody = CurrentBody ?? "";

                    ScannedOrganism? hit = null; double hitGap = double.MaxValue;
                    foreach (var o in open)
                    {
                        double d = DistanceMeters(status.Latitude, status.Longitude, o.Latitude, o.Longitude, status.PlanetRadius), gap = d - o.ColonyRange;
                        if (gap < (_colonyInside == true ? 3 : -3) && gap < hitGap) { hit = o; hitGap = gap; }
                    }
                    bool nowInside = hit != null;
                    if (_colonyInside != null && _colonyInside != nowInside && !quiet && (DateTime.UtcNow - _lastColonyBanner).TotalSeconds >= 10)
                    {
                        if (nowInside && (DateTime.UtcNow - _colonyLastSample).TotalSeconds > 8)
                        { _lastColonyBanner = DateTime.UtcNow; Log.Write($"Entered colony range of {hit!.DisplayName} ({hit.ColonyRange} m)"); ColonyRangeChanged?.Invoke(true, hit.DisplayName, hit.ColonyRange, Math.Min(3, hit.ScanCount + 1)); }
                        else if (!nowInside && _colonyOrg != null)
                        { _lastColonyBanner = DateTime.UtcNow; Log.Write($"Left colony range of {_colonyOrg.DisplayName} ({_colonyOrg.ColonyRange} m)"); ColonyRangeChanged?.Invoke(false, _colonyOrg.DisplayName, _colonyOrg.ColonyRange, Math.Min(3, _colonyOrg.ScanCount + 1)); }
                    }
                    if (nowInside) _colonyOrg = hit;
                    _colonyInside = nowInside;
                }
                else { _colonyInside = null; _colonyOrg = null; }

                // Fuel scooping (Flags bit 11): the scoop screen runs while it works, and reads the tank level from FuelScoopState.
                FuelScoopState.Total = status.FuelMain;   // the main tank only: its size is the capacity shown, and the small reservoir (about 0.6 t) is a separate tank that pushed the readout past full (32.3 / 32.0)
                FuelScoopState.Capacity = CurrentDestination?.FuelCapacityMain ?? 0;
                if (status.ScoopingFuel && !_wasScooping)
                {
                    // The star being scooped is the body Status.json names (it sets BodyName inside a body's orbital-cruise zone), not the primary / last-selected star.
                    // If it names no known star, show no star type at all rather than a guess (a multi-star system scooped from the B star showed the A star's type).
                    var star = GetBodyDetail(status.BodyName ?? "") is { IsStar: true } scooped ? scooped : null;
                    Log.Write($"Fuel scoop star: Status BodyName='{status.BodyName}' -> {(star != null ? star.BodyName + " " + star.StarType : "unknown, no star type shown")}");
                    string cls = star?.StarType ?? "";
                    double k = star?.SurfaceTemperature > 0 ? star.SurfaceTemperature : SystemArrivalVisual.ClassKelvin(cls);
                    string type = SystemArrivalVisual.StarTypeLabel(cls);
                    string detail = (type.Length > 0 ? $"TYPE={type}" : "") + (k > 0 ? (type.Length > 0 ? "|" : "") + $"~STAR={k:F0}" : "");
                    Log.Write("Fuel scooping started");
                    FuelScoopStarted?.Invoke(star?.BodyName ?? StarSystem ?? "", detail);
                }
                else if (!status.ScoopingFuel && _wasScooping) { Log.Write("Fuel scooping ended"); FuelScoopEnded?.Invoke(); }
                _wasScooping = status.ScoopingFuel;

                // FSD hyperdrive charging read live from Status.json (Flags2 bit 19) rather than
                // relying solely on the journal's "StartJump" event — that journal write can lag
                // or occasionally not land promptly, while Status.json is polled every tick and
                // reflects the charge the moment it starts (and clears the moment it stops).
                // Real report: after a completed jump the panel often stayed on Destination
                // instead of switching to Star, and only a restart fixed it. Status.json is
                // polled independently of the journal, so right after the FSDJump line (which
                // sets IsChargingJump = false) a poll can still read the OLD charging flag for a
                // moment. That looked like a brand-new charge starting: it re-armed
                // IsChargingJump AND stamped FsdTargetedAt with "now" — a time later than the
                // arrival — so the "was the next hop targeted after arrival" check
                // (MainWindow.ComputeMode's hasDestTarget) stayed true even after the flag
                // dropped, pinning the panel on Destination. A restart rebuilds these from the
                // journal's own timestamps, which is why it always came back correct. After an
                // arrival, don't trust "charging" until the flag has been seen false once (or
                // enough time has passed that it can only be a genuine new charge).
                bool rawCharging = status.FsdHyperdriveCharging;
                if (_chargeFlagStaleSinceArrival)
                {
                    if (!rawCharging || (DateTime.UtcNow - _chargeStaleSetAtUtc).TotalSeconds > 6)
                        _chargeFlagStaleSinceArrival = false;
                    else
                    {
                        rawCharging = false;
                        if (!_loggedStaleChargeSuppress)
                        {
                            _loggedStaleChargeSuppress = true;
                            Log.Write("ReadStatus: ignoring lingering FsdHyperdriveCharging flag right after arrival (stale, not a new charge)");
                        }
                    }
                }
                bool wasChargingJump = IsChargingJump;
                IsChargingJump = rawCharging;
                if (IsChargingJump && !wasChargingJump)
                {
                    FsdTargetedAt = DateTime.UtcNow;
                    DestinationUpdated?.Invoke(this, EventArgs.Empty);
                    // The departure moment: a hyperspace charge made in space or supercruise (a charge at a planet has its own atmosphere screen).
                    if (!(status.HasPosition && !status.Supercruise))
                    {
                        _jumpChargeBeganAt = DateTime.UtcNow;
                        Log.Write("Hyperspace charge started");
                        JumpChargeStarted?.Invoke(CurrentDestination?.NextSystem ?? "");
                    }
                }
                else if (!IsChargingJump && wasChargingJump && _jumpChargeBeganAt > HyperspaceJumpStartedAt && _jumpChargeBeganAt != DateTime.MinValue)
                {
                    // The charge ended with no StartJump after it: the pilot cancelled it.
                    _jumpChargeBeganAt = DateTime.MinValue;
                    Log.Write("Hyperspace charge cancelled");
                    JumpChargeCancelled?.Invoke();
                }

                // A supercruise charge: the FSD charging flag (Flags bit 17) without the hyperdrive flag, from normal space. It follows the flag, not the journal: StartJump (Supercruise) only
                // comes at the end of the spool. It ends either in SupercruiseEntry (Supercruise flag set; the entry event carries the animation on) or, if the flag drops and stays
                // down for 3 s with no supercruise, by being cancelled.
                bool scCharge = status.FsdChargingAny && !status.FsdHyperdriveCharging && !status.Supercruise && !IsChargingJump && !status.InSRV && !status.OnFoot;
                if (status.Supercruise) { _scCharging = false; _scChargeEndedAt = DateTime.MinValue; }
                else if (scCharge)
                {
                    _scChargeEndedAt = DateTime.MinValue;
                    if (!_scCharging) { _scCharging = true; Log.Write("Supercruise charge started"); SupercruiseChargeStarted?.Invoke(); }
                }
                else if (_scCharging)
                {
                    if (_scChargeEndedAt == DateTime.MinValue) _scChargeEndedAt = DateTime.UtcNow;
                    else if ((DateTime.UtcNow - _scChargeEndedAt).TotalSeconds > 3)
                    {
                        _scCharging = false; _scChargeEndedAt = DateTime.MinValue;
                        Log.Write("Supercruise charge cancelled");
                        SupercruiseChargeCancelled?.Invoke();
                    }
                }

                UpdateShipDepartureTracking(status);

                // Track targeted/destination body for bio count display
                var dest = obj.Value<string>("BodyName") ?? "";
                // If we have a destination from the nav panel, use it
                var destObj = obj["Destination"];
                if (destObj != null)
                {
                    var destName = destObj.Value<string>("Name") ?? "";

                    // Resolve a signal target to its real parent body BEFORE anything below
                    // treats destName as a body name — see SignalDestinationRegex/
                    // TargetedSignalLabel. Only the surface-mining case gets its own dedicated
                    // image (MainWindow's RenderSignalTargetPanel); any other signal type still
                    // benefits from this fix (no more falling back to the star), just without
                    // the special illustration.
                    string newSignalLabel = "";
                    var sigMatch = SignalDestinationRegex.Match(destName);
                    // Points of interest on a planet's surface (real example, A 3 of Eafots JJ-B c13-2:
                    // Name "$POIScene_Wreckage_UA;", Name_Localised "Nonhuman Signature", Body = the parent planet's BodyID).
                    // Resolved to the parent planet exactly like the mining signals above.
                    bool poiMatch = !sigMatch.Success && destName.StartsWith("$POIScene_", StringComparison.OrdinalIgnoreCase);
                    if (sigMatch.Success || poiMatch)
                    {
                        var bodyId = destObj.Value<int?>("Body");
                        var parentBody = bodyId.HasValue
                            ? _bodyScanDetails.Values.FirstOrDefault(b => b.BodyID == bodyId.Value)
                            : null;
                        if (parentBody != null)
                        {
                            if (sigMatch.Success)
                                newSignalLabel = FormatSignalLabel(sigMatch.Groups[1].Value, sigMatch.Groups[2].Value);
                            else
                            {
                                newSignalLabel = destObj.Value<string>("Name_Localised") ?? "";
                                if (string.IsNullOrWhiteSpace(newSignalLabel))
                                    newSignalLabel = System.Text.RegularExpressions.Regex.Replace(
                                        destName.Replace("$POIScene_", "").TrimEnd(';').Replace('_', ' '), "(?<!^)([A-Z])", " $1");
                            }
                            destName = parentBody.BodyName;
                        }
                        else
                        {
                            // Parent not resolved yet (rare — usually already scanned by the time
                            // its signals are visible in the nav panel). Leave destName as-is;
                            // downstream lookups will simply find nothing, same as before this
                            // fix, rather than guessing.
                            Log.Write($"Destination: signal target's parent BodyID={bodyId} not yet known — can't resolve");
                        }
                    }
                    if (newSignalLabel != TargetedSignalLabel)
                    {
                        TargetedSignalLabel = newSignalLabel;
                        PlanetTargetUpdated?.Invoke(this, EventArgs.Empty);
                    }

                    if (!string.IsNullOrEmpty(destName))
                    {
                        bool nameChanged = destName != TargetedBody;
                        TargetedBody = destName;
                        if (nameChanged)
                        {
                            PlanetTargetedAt = DateTime.UtcNow;
                            PlanetTargetUpdated?.Invoke(this, EventArgs.Empty);
                        }

                        // Look up bio count — prefer SystemBioPlanets (backfilled) over _bodyBioSignals
                        int bioCount = 0;
                        lock (_planetLock)
                        {
                            var tp = SystemBioPlanets.FirstOrDefault(p =>
                                string.Equals(p.FullBodyName, destName, StringComparison.OrdinalIgnoreCase));
                            if (tp != null) bioCount = tp.BioCount;
                        }
                        if (bioCount == 0)
                            lock (_bodyBioSignals)
                                _bodyBioSignals.TryGetValue(destName, out bioCount);

                        // Look up geo count from SystemGeoPlanets
                        int geoCount = 0;
                        lock (_planetLock)
                        {
                            var gp = SystemGeoPlanets.FirstOrDefault(p =>
                                string.Equals(p.FullBodyName, destName, StringComparison.OrdinalIgnoreCase));
                            if (gp != null) geoCount = gp.GeoCount;
                        }

                        bool bioChanged = bioCount != TargetedBodyBioCount;
                        TargetedBodyBioCount = bioCount;
                        if (nameChanged) SchedulePlanetTarget(destName, bioCount, geoCount);

                        if (nameChanged ||(bioChanged && bioCount > 0) || (nameChanged && geoCount > 0))
                        {
                            Log.Write($"Targeting: {destName} bio={TargetedBodyBioCount} geo={geoCount}");
                            if (string.IsNullOrEmpty(CurrentBody) && (bioCount > 0 || geoCount > 0))
                            {
                                BiologyCount = bioCount;
                                GeologyCount = geoCount;

                                // Load cache data for this body so sidebar shows known genera + completed scans
                                var cached = ScanCache.LoadForBody(destName);
                                lock (KnownGenera)
                                {
                                    KnownGenera.Clear();
                                    foreach (var g in cached.KnownGenera)
                                        KnownGenera.Add(g);
                                }
                                lock (ScannedOrganisms)
                                {
                                    ScannedOrganisms.Clear();
                                    foreach (var o in cached.Organisms)
                                        ScannedOrganisms.Add(o);
                                }
                                // Populate CompletedGenera so sidebar Total Payout shows correctly
                                lock (CompletedGenera)
                                {
                                    CompletedGenera.Clear();
                                    foreach (var o in cached.Organisms.Where(o => o.IsComplete)
                                                         .GroupBy(o => o.Genus, StringComparer.OrdinalIgnoreCase)
                                                         .Select(g => g.First()))
                                        CompletedGenera.Add(o);
                                }
                                lock (KnownGeoSites)
                                {
                                    KnownGeoSites.Clear();
                                    foreach (var g in cached.GeoSites)
                                        KnownGeoSites.Add(g);
                                }
                                WasFootfalled = cached.WasFootfalled;
                                SetDisplayedBody(destName);

                                BodyChanged?.Invoke(this, new BodyChangedEventArgs
                                    { BodyName = destName, BioCount = bioCount });
                            }
                            else
                                StatusUpdated?.Invoke(this, new StatusUpdatedEventArgs { Status = status });
                        }
                    }
                    else if (!string.IsNullOrEmpty(TargetedBody))
                    {
                        // Destination block present but empty — target was cleared
                        TargetedBody = "";
                        TargetedBodyBioCount = 0;
                        TargetedSignalLabel = "";
                        PlanetTargetedAt = DateTime.UtcNow;
                        PlanetTargetUpdated?.Invoke(this, EventArgs.Empty);
                    }
                }
                else if (!string.IsNullOrEmpty(TargetedBody))
                {
                    // No Destination block at all — target was cleared
                    TargetedBody = "";
                    TargetedBodyBioCount = 0;
                    TargetedSignalLabel = "";
                    PlanetTargetedAt = DateTime.UtcNow;
                    PlanetTargetUpdated?.Invoke(this, EventArgs.Empty);
                }

                if (!string.IsNullOrEmpty(status.BodyName) && status.BodyName != CurrentBody)
                {
                    // Approaching or landed on a new body — load its cache
                    CurrentBody      = status.BodyName;
                    _bodySetByStatus = true;
                    // Full cache restore for the new body. List fields are cleared and
                    // reloaded UNCONDITIONALLY so stale entries from the previous body
                    // can't leak through. For Bio/Geo counts we prefer SystemBioPlanets /
                    // SystemGeoPlanets (populated from FSS/DSS) over the body's own cache,
                    // because the body may have known signal counts before it has any
                    // cached scans — and those lists are keyed by full body name, so
                    // there's no stale-carry-over risk.
                    var loaded = ScanCache.LoadForBody(CurrentBody);
                    lock (ScannedOrganisms) { ScannedOrganisms.Clear(); ScannedOrganisms.AddRange(loaded.Organisms); }
                    lock (KnownGenera)      { KnownGenera.Clear();      KnownGenera.AddRange(loaded.KnownGenera); }
                    lock (KnownGeoSites)    { KnownGeoSites.Clear();    KnownGeoSites.AddRange(loaded.GeoSites); }
                    ShipAnchor = loaded.ShipAnchor;
                    SrvAnchor  = loaded.SrvAnchor;
                    ShipDepartureCrossed = false;
                    // Populate CompletedGenera so sidebar Total Payout shows correctly
                    lock (CompletedGenera)
                    {
                        CompletedGenera.Clear();
                        foreach (var o in loaded.Organisms.Where(o => o.IsComplete)
                                             .GroupBy(o => o.Genus, StringComparer.OrdinalIgnoreCase)
                                             .Select(g => g.First()))
                            CompletedGenera.Add(o);
                    }
                    lock (_planetLock)
                    {
                        var bp = SystemBioPlanets.FirstOrDefault(p =>
                            string.Equals(p.FullBodyName, CurrentBody, StringComparison.OrdinalIgnoreCase));
                        BiologyCount = bp?.BioCount ?? loaded.BiologyCount;
                        var gp = SystemGeoPlanets.FirstOrDefault(p =>
                            string.Equals(p.FullBodyName, CurrentBody, StringComparison.OrdinalIgnoreCase));
                        GeologyCount = gp?.GeoCount ?? loaded.GeologyCount;
                    }
                    // Restore First Footfall from cache — game permanence, once true always true
                    WasFootfalled = loaded.WasFootfalled;
                    SetDisplayedBody(CurrentBody);
                    BodyChanged?.Invoke(this, new BodyChangedEventArgs
                        { BodyName = CurrentBody, BioCount = BiologyCount, GeoCount = GeologyCount });

                    ReconcileFirstFootfallAsync(CurrentBody, "StatusPoll");
                }
                else if (string.IsNullOrEmpty(status.BodyName) && !string.IsNullOrEmpty(CurrentBody))
                {
                    // Empty BodyName in status — either game not running, or genuinely in space.
                    // Only clear if we previously got CurrentBody FROM status (not from backfill/journal).
                    // If _bodySetByStatus is false, backfill set it — don't wipe it.
                    if (_bodySetByStatus)
                    {
                        CurrentBody = "";
                        _bodySetByStatus = false;
                        lock (ScannedOrganisms) ScannedOrganisms.Clear();
                        lock (KnownGenera)      KnownGenera.Clear();
                        lock (CompletedGenera)  CompletedGenera.Clear();
                        lock (KnownGeoSites)    KnownGeoSites.Clear();
                        BiologyCount              = 0;
                        GeologyCount              = 0;
                        WasFootfalled             = false;
                        SetDisplayedBody("");
                        BodyChanged?.Invoke(this, new BodyChangedEventArgs { BodyName = "" });
                    }
                }

                StatusUpdated?.Invoke(this, new StatusUpdatedEventArgs { Status = status });
            }
            catch (IOException) { /* Status.json mid-write by the game: read again next tick */ }
            catch (Newtonsoft.Json.JsonException) { /* half-written Status.json: same */ }
            catch (System.Text.Json.JsonException) { /* same */ }
            catch (Exception ex) { Log.Error("Status.json handling", ex); }
        }

        // The "event" name of a journal line, for error messages (no full parse).
        private static string JournalEventName(string line)
        {
            var m = System.Text.RegularExpressions.Regex.Match(line, "\"event\"\\s*:\\s*\"([^\"]+)\"");
            return m.Success ? m.Groups[1].Value : "?";
        }

        // ---------------------------------------------------------------
        // Reads NavRoute.json (the plotted jump route) — same file-read idiom as ReadStatus().
        // The journal's own "NavRoute" event carries no data; it's just a signal to re-read
        // this file, so this is also called directly from the new "FSDTarget" case below.
        private void LoadNavRoute()
        {
            try
            {
                if (!File.Exists(_navRouteFile)) { _navRouteSeen = true; return; }

                string json;
                using (var fs = new FileStream(_navRouteFile, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs))
                    json = sr.ReadToEnd();

                if (string.IsNullOrWhiteSpace(json)) return;

                // Re-read unconditionally every poll tick now (see the stale-mtime footgun
                // comment at the call site), but only actually do anything below when the raw
                // content has genuinely changed — DestinationUpdated firing 30ms/tick regardless
                // was resetting the Destination tab's manual mode override (see MainWindow's
                // DestinationUpdated handler) on every single tick, which made clicking any tab
                // (Radar/Star/Planet/Destination) instantly snap back to the auto-selected one.
                // _lastNavRouteJson is only committed once ALL of the processing below has
                // actually succeeded (see the end of the try block) — committing it here first
                // meant any exception partway through processing (EnsureRouteState, hop parsing,
                // etc.) left CurrentDestination stuck half-updated while this same unchanged
                // file content got silently skipped on every single tick afterward forever, with
                // no way to ever retry: a real captured symptom, the whole Destination tab
                // going permanently blank ("route is still set in game") after one bad tick.
                if (json == _lastNavRouteJson) return;
                if (_routeClearedLive && _routeJsonAtClear != null && json == _routeJsonAtClear) return;

                var obj = JObject.Parse(json);
                var route = obj["Route"];
                if (route == null) return;

                var hops = new List<RouteHop>();
                foreach (var r in route)
                {
                    var posArr = r["StarPos"];
                    var pos = new double[3];
                    if (posArr != null)
                        for (int i = 0; i < 3 && i < posArr.Count(); i++)
                            pos[i] = posArr[i]!.Value<double>();

                    hops.Add(new RouteHop
                    {
                        StarSystem    = r.Value<string>("StarSystem") ?? "",
                        SystemAddress = r.Value<long?>("SystemAddress") ?? 0,
                        StarPos       = pos,
                        StarClass     = r.Value<string>("StarClass") ?? "",
                    });
                }

                for (int i = 1; i < hops.Count; i++)
                    hops[i].DistanceFromPrevLy = Distance3D(hops[i - 1].StarPos, hops[i].StarPos);

                CurrentDestination ??= new DestinationInfo();
                CurrentDestination.Hops = hops;
                // RemainingDistanceLy is set inside EnsureRouteState instead, anchored off the
                // same "current position" logic as RemainingJumpsInRoute — see its comment.
                EnsureRouteState(CurrentDestination, hops);
                // After a live clear, a re-plotted route toward the same next system comes with no FSDTarget (the target did not change), so the Destination
                // tab never learned the target again. Take it from the route: the system after the current one (or the first, when the route starts elsewhere).
                if (_routeClearedLive && hops.Count > 0 && string.IsNullOrEmpty(CurrentDestination.NextSystem))
                {
                    int curIdx = hops.FindIndex(h => string.Equals(h.StarSystem, StarSystem, StringComparison.OrdinalIgnoreCase));
                    var nextHop = curIdx >= 0 ? (curIdx + 1 < hops.Count ? hops[curIdx + 1] : null) : hops[0];
                    if (nextHop != null)
                    {
                        CurrentDestination.NextSystem = nextHop.StarSystem;
                        CurrentDestination.StarClass  = nextHop.StarClass;
                        FsdTargetedAt = DateTime.UtcNow;
                        _routeClearedLive = false;
                        EnsureRouteState(CurrentDestination, hops);
                    }
                }
                _lastNavRouteJson = json;
                AnnounceRoute(hops);
                DestinationUpdated?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex) { Log.Write($"LoadNavRoute error: {ex.Message}"); }
        }

        // A route read from NavRoute.json: a different final system (or one read again after a clear) is a newly plotted route.
        private void AnnounceRoute(List<RouteHop> hops)
        {
            if (hops.Count == 0) return;
            bool first = !_navRouteSeen;
            _navRouteSeen = true;
            var dest = hops[^1];
            if (dest.SystemAddress == _routeAnnouncedDest && !_routeClearedSinceAnnounce) return;   // the same route, just further along

            // The file's first entry is normally the system you are in, which is not a jump.
            int jumps = hops.Count > 1 && string.Equals(hops[0].StarSystem, StarSystem, StringComparison.OrdinalIgnoreCase) ? hops.Count - 1 : hops.Count;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 8; i++)
            {
                string c = hops[(int)Math.Round(i * (hops.Count - 1) / 7.0)].StarClass;
                sb.Append(c.Length > 0 ? c[0] : '?');
            }
            _routeAnnouncedDest = dest.SystemAddress;
            _routeAnnouncedJumps = jumps;
            _routeAnnouncedLy = hops.Sum(h => h.DistanceFromPrevLy);
            _routeAnnouncedClasses = sb.ToString();
            _routeClearedSinceAnnounce = false;
            _routeSeq++;
            if (first || jumps < 1) return;   // the route that was already there when the app started, or a route that has nothing left to fly
            Log.Write($"Route plotted: {jumps} jumps, {_routeAnnouncedLy:0} ly to '{dest.StarSystem}'");
            RouteChanged?.Invoke("PLOTTED", jumps, Math.Round(_routeAnnouncedLy), _routeAnnouncedClasses);
        }

        // NavRouteClear (live). The game also writes it when a route ends or is replotted, so "cancelled" waits a moment to see whether a new route follows,
        // and never plays right after a completed route.
        private void OnRouteCleared()
        {
            if (_routeAnnouncedDest == 0 || _routeClearedSinceAnnounce) return;
            if (_hyperspaceTargetAddr != 0 && _hyperspaceTargetAddr == _routeAnnouncedDest) return;   // the final jump has started: this clear is the route ending, and the arrival will play COMPLETE
            _routeClearedSinceAnnounce = true;
            int seq = ++_routeSeq, jumps = _routeAnnouncedJumps;
            double ly = _routeAnnouncedLy;
            string classes = _routeAnnouncedClasses;
            Task.Run(async () =>
            {
                await Task.Delay(1500).ConfigureAwait(false);
                if (seq != _routeSeq || (DateTime.UtcNow - _routeCompletedAt).TotalSeconds < 10) return;
                Log.Write("Route cancelled");
                RouteChanged?.Invoke("CANCELLED", jumps, Math.Round(ly), classes);
            });
        }

        private static double Distance3D(double[] a, double[] b) =>
            Math.Sqrt(Math.Pow(a[0] - b[0], 2) + Math.Pow(a[1] - b[1], 2) + Math.Pow(a[2] - b[2], 2));

        // NavRoute.json only ever shows "current position onward" — it shrinks every jump and
        // never shows hops already passed. Its LAST entry (the final destination) is the one
        // thing that stays constant for a route's entire lifetime, so it's the only reliable
        // signal for "is this still the same route" across a jump, or across an app/game
        // restart. currentHops here is that remaining view; _routeCache is the persisted full
        // history, keyed by that final destination — reset the moment it changes (a new route
        // was plotted), otherwise reused as-is so TotalRouteJumps/TotalRouteLy and hop position
        // stay stable across restarts instead of re-anchoring to "hop 1" every launch.
        private void EnsureRouteState(DestinationInfo dest, List<RouteHop> currentHops)
        {
            if (currentHops.Count == 0) return;

            _routeCache ??= RouteCache.Load();

            var finalHop = currentHops[^1];
            bool sameDestination = _routeCache != null &&
                _routeCache.FinalDestinationAddress != 0 &&
                _routeCache.FinalDestinationAddress == finalHop.SystemAddress;

            // Same final destination alone isn't proof it's still the same PLOTTED PATH — a
            // mid-route re-plot to the same endpoint (a normal recalibration after a game
            // restart, a new FSD, or just re-optimizing) can produce a genuinely different
            // path, which the final-destination-only check above can't tell apart from "same
            // route, just further along" since it never inspects the hops in between. Verify
            // currentHops is an actual contiguous SUFFIX of the cached route (every system,
            // same order, from wherever it starts in the cache) before trusting it as-is.
            bool samePath = false;
            int startIdx = -1;
            if (sameDestination)
            {
                startIdx = _routeCache!.KnownHops.FindIndex(h => h.SystemAddress == currentHops[0].SystemAddress);
                samePath = startIdx >= 0 && _routeCache.KnownHops.Count - startIdx == currentHops.Count;
                for (int i = 0; samePath && i < currentHops.Count; i++)
                    if (_routeCache.KnownHops[startIdx + i].SystemAddress != currentHops[i].SystemAddress)
                        samePath = false;
            }

            // New route (or nothing cached yet), or the cache is somehow shorter than what's
            // currently visible (shouldn't normally happen — remaining only ever shrinks for
            // the same path — but if it does, this snapshot is the fullest picture we have).
            if (!samePath || currentHops.Count > _routeCache!.KnownHops.Count)
            {
                // Real report: without this, a mid-journey re-plot (13 real jumps already
                // flown, toward the SAME final destination) reset progress to "hop 1" (~1%)
                // instead of the correct ~15% (13 of ~85 jumps) — the old leg's own history
                // was simply discarded the moment the remaining path stopped matching
                // hop-for-hop. Hops/Ly already completed toward THIS SAME destination carry
                // forward into the new leg's own baseline; only an actual destination change
                // (sameDestination false) starts the count over, per direct feedback that an
                // automatic recalibration should never lose progress, only a real new trip
                // should reset it.
                int carriedHops = 0; double carriedLy = 0;
                if (sameDestination && startIdx >= 0)
                {
                    carriedHops = _routeCache!.HopsCompleted + startIdx;
                    carriedLy   = _routeCache.LyCompleted + _routeCache.KnownHops.Take(startIdx + 1).Sum(h => h.DistanceFromPrevLy);
                }
                else if (sameDestination)
                {
                    // Same destination but current position isn't found anywhere in the old
                    // cached path at all (e.g. a real detour) — can't say how much of THAT
                    // cache was completed, so just keep whatever was already known rather
                    // than guessing or discarding it.
                    carriedHops = _routeCache!.HopsCompleted;
                    carriedLy   = _routeCache.LyCompleted;
                }

                _routeCache = new RouteCacheData
                {
                    FinalDestinationAddress = finalHop.SystemAddress,
                    FinalDestinationName    = finalHop.StarSystem,
                    KnownHops               = currentHops.Select(CloneHop).ToList(),
                    TotalRouteLy            = currentHops.Sum(h => h.DistanceFromPrevLy),
                    HopsCompleted           = carriedHops,
                    LyCompleted             = carriedLy,
                };
                RouteCache.Save(_routeCache);
            }

            dest.FullRouteHops = _routeCache.KnownHops;
            dest.TotalRouteJumps = _routeCache.KnownHops.Count + _routeCache.HopsCompleted;
            dest.TotalRouteLy    = _routeCache.TotalRouteLy + _routeCache.LyCompleted;
            // Anchor off dest.NextSystem (set directly from the FSDTarget journal event, so it's
            // never stale) against the stable, never-shrinking FullRouteHops cache — this is the
            // exact same list the hop-list UI draws and highlights "next" from, so RemainingJumpsInRoute
            // (which drives both HOP x/y and the "already passed" dimming) stays in lockstep with it
            // by construction. Previously this matched StarSystem against currentHops (the raw
            // NavRoute.json "remaining" list) instead, which is NOT rewritten on every jump on a long
            // auto-plotted route — it can sit unchanged for several real jumps while StarSystem keeps
            // advancing — and falling back to the FSDTarget event's own RemainingJumpsInRoute field in
            // that case produced a counter one hop behind the list (e.g. "HOP 16/28" while the list
            // showed system 17 as current and 18 as next).
            int nextIdx = !string.IsNullOrEmpty(dest.NextSystem)
                ? dest.FullRouteHops.FindIndex(h => string.Equals(h.StarSystem, dest.NextSystem, StringComparison.OrdinalIgnoreCase))
                : -1;
            // RemainingDistanceLy used to just be the raw file's own hop list summed top to
            // bottom (in LoadNavRoute) — correct in theory ("current position onward") but that
            // premise is exactly what the comment above already found false for a long auto-
            // plotted route: the file can sit unchanged for several real jumps while StarSystem
            // keeps advancing, so that sum kept including hops already passed and read as stuck
            // at the full route's total. Anchoring off the same nextIdx used for
            // RemainingJumpsInRoute (dest.NextSystem against the stable FullRouteHops cache)
            // instead means it shrinks in lockstep with the hop counter and the hop-list UI.
            if (nextIdx > 0)
            {
                // Against FullRouteHops.Count (the CURRENT leg only), not dest.TotalRouteJumps
                // — that now also carries forward hops completed in EARLIER legs (see above),
                // which "remaining" must never count against, or it'd overshoot by however
                // many hops were carried in.
                dest.RemainingJumpsInRoute = dest.FullRouteHops.Count - nextIdx;
                dest.RemainingDistanceLy = dest.FullRouteHops.Skip(nextIdx).Sum(h => h.DistanceFromPrevLy);
            }
            else
            {
                int currentIdx = currentHops.FindIndex(h => string.Equals(h.StarSystem, StarSystem, StringComparison.OrdinalIgnoreCase));
                if (currentIdx >= 0)
                {
                    dest.RemainingJumpsInRoute = currentHops.Count - 1 - currentIdx;
                    dest.RemainingDistanceLy = currentHops.Skip(currentIdx + 1).Sum(h => h.DistanceFromPrevLy);
                }
            }
        }

        private static RouteHop CloneHop(RouteHop h) => new RouteHop
        {
            StarSystem = h.StarSystem, SystemAddress = h.SystemAddress,
            StarPos = h.StarPos, StarClass = h.StarClass, DistanceFromPrevLy = h.DistanceFromPrevLy,
        };

        // Stock (un-engineered) FSD stats by internal item name, sourced from EDCD/coriolis-data's
        // frame_shift_drive.json — covers both standard and SCO ("overcharge") drives, sizes 2-8,
        // ratings E-A. Used as the baseline for CurrentJumpRange; engineered ships override
        // FsdOptimalMass/FsdMaxFuelPerJump from the Loadout event's own Engineering.Modifiers,
        // since those are exact rather than looked up.
        private static readonly Dictionary<string, (double FuelMul, double FuelPower, double OptMass, double MaxFuel)> FsdStockStats =
            new(StringComparer.OrdinalIgnoreCase)
        {
            { "int_hyperdrive_size2_class1", (0.011, 2.00, 48,    0.6) },
            { "int_hyperdrive_size2_class2", (0.010, 2.00, 54,    0.6) },
            { "int_hyperdrive_size2_class3", (0.008, 2.00, 60,    0.6) },
            { "int_hyperdrive_size2_class4", (0.010, 2.00, 75,    0.8) },
            { "int_hyperdrive_size2_class5", (0.012, 2.00, 90,    0.9) },
            { "int_hyperdrive_size3_class1", (0.011, 2.15, 80,    1.2) },
            { "int_hyperdrive_size3_class2", (0.010, 2.15, 90,    1.2) },
            { "int_hyperdrive_size3_class3", (0.008, 2.15, 100,   1.2) },
            { "int_hyperdrive_size3_class4", (0.010, 2.15, 125,   1.5) },
            { "int_hyperdrive_size3_class5", (0.012, 2.15, 150,   1.8) },
            { "int_hyperdrive_size4_class1", (0.011, 2.30, 280,   2.0) },
            { "int_hyperdrive_size4_class2", (0.010, 2.30, 315,   2.0) },
            { "int_hyperdrive_size4_class3", (0.008, 2.30, 350,   2.0) },
            { "int_hyperdrive_size4_class4", (0.010, 2.30, 437.5, 2.5) },
            { "int_hyperdrive_size4_class5", (0.012, 2.30, 525,   3.0) },
            { "int_hyperdrive_size5_class1", (0.011, 2.45, 560,   3.3) },
            { "int_hyperdrive_size5_class2", (0.010, 2.45, 630,   3.3) },
            { "int_hyperdrive_size5_class3", (0.008, 2.45, 700,   3.3) },
            { "int_hyperdrive_size5_class4", (0.010, 2.45, 875,   4.1) },
            { "int_hyperdrive_size5_class5", (0.012, 2.45, 1050,  5.0) },
            { "int_hyperdrive_size6_class1", (0.011, 2.60, 960,   5.3) },
            { "int_hyperdrive_size6_class2", (0.010, 2.60, 1080,  5.3) },
            { "int_hyperdrive_size6_class3", (0.008, 2.60, 1200,  5.3) },
            { "int_hyperdrive_size6_class4", (0.010, 2.60, 1500,  6.6) },
            { "int_hyperdrive_size6_class5", (0.012, 2.60, 1800,  8.0) },
            { "int_hyperdrive_size7_class1", (0.011, 2.75, 1440,  8.5) },
            { "int_hyperdrive_size7_class2", (0.010, 2.75, 1620,  8.5) },
            { "int_hyperdrive_size7_class3", (0.008, 2.75, 1800,  8.5) },
            { "int_hyperdrive_size7_class4", (0.010, 2.75, 2250,  10.6) },
            { "int_hyperdrive_size7_class5", (0.012, 2.75, 2700,  12.8) },
            { "int_hyperdrive_overcharge_size2_class1", (0.008, 2.00, 60,   0.6) },
            { "int_hyperdrive_overcharge_size2_class2", (0.012, 2.00, 90,   0.9) },
            { "int_hyperdrive_overcharge_size2_class3", (0.012, 2.00, 90,   0.9) },
            { "int_hyperdrive_overcharge_size2_class4", (0.012, 2.00, 90,   0.9) },
            { "int_hyperdrive_overcharge_size2_class5", (0.013, 2.00, 100,  1.0) },
            { "int_hyperdrive_overcharge_size3_class1", (0.008, 2.15, 100,  1.2) },
            { "int_hyperdrive_overcharge_size3_class2", (0.012, 2.15, 150,  1.8) },
            { "int_hyperdrive_overcharge_size3_class3", (0.012, 2.15, 150,  1.8) },
            { "int_hyperdrive_overcharge_size3_class4", (0.012, 2.15, 150,  1.8) },
            { "int_hyperdrive_overcharge_size3_class5", (0.013, 2.15, 167,  1.9) },
            { "int_hyperdrive_overcharge_size4_class1", (0.008, 2.30, 350,  2.0) },
            { "int_hyperdrive_overcharge_size4_class2", (0.012, 2.30, 525,  3.0) },
            { "int_hyperdrive_overcharge_size4_class3", (0.012, 2.30, 525,  3.0) },
            { "int_hyperdrive_overcharge_size4_class4", (0.012, 2.30, 525,  3.0) },
            { "int_hyperdrive_overcharge_size4_class5", (0.013, 2.30, 585,  3.2) },
            { "int_hyperdrive_overcharge_size5_class1", (0.008, 2.45, 700,  3.3) },
            { "int_hyperdrive_overcharge_size5_class2", (0.012, 2.45, 1050, 5.0) },
            { "int_hyperdrive_overcharge_size5_class3", (0.012, 2.45, 1050, 5.0) },
            { "int_hyperdrive_overcharge_size5_class4", (0.012, 2.45, 1050, 5.0) },
            { "int_hyperdrive_overcharge_size5_class5", (0.013, 2.45, 1175, 5.2) },
            { "int_hyperdrive_overcharge_size6_class1", (0.008, 2.60, 1200, 5.3) },
            { "int_hyperdrive_overcharge_size6_class2", (0.012, 2.60, 1800, 8.0) },
            { "int_hyperdrive_overcharge_size6_class3", (0.012, 2.60, 1800, 8.0) },
            { "int_hyperdrive_overcharge_size6_class4", (0.012, 2.60, 1800, 8.0) },
            { "int_hyperdrive_overcharge_size6_class5", (0.013, 2.60, 2000, 8.3) },
            { "int_hyperdrive_overcharge_size7_class1", (0.008, 2.75, 1800, 8.5) },
            { "int_hyperdrive_overcharge_size7_class2", (0.012, 2.75, 2700, 12.8) },
            { "int_hyperdrive_overcharge_size7_class3", (0.012, 2.75, 2700, 12.8) },
            { "int_hyperdrive_overcharge_size7_class4", (0.012, 2.75, 2700, 12.8) },
            { "int_hyperdrive_overcharge_size7_class5", (0.013, 2.75, 3000, 13.1) },
            { "int_hyperdrive_overcharge_size8_class1", (0.008, 2.90, 2800, 13.6) },
            { "int_hyperdrive_overcharge_size8_class2", (0.012, 2.90, 4200, 20.4) },
            { "int_hyperdrive_overcharge_size8_class3", (0.012, 2.90, 4200, 20.4) },
            { "int_hyperdrive_overcharge_size8_class4", (0.012, 2.90, 4200, 20.4) },
            { "int_hyperdrive_overcharge_size8_class5", (0.013, 2.90, 4670, 20.7) },
        };

        // Guardian FSD Booster: flat ly bonus added on top of the calculated jump range, by size.
        private static readonly Dictionary<int, double> GuardianBoosterBonusBySize = new()
        {
            { 1, 4.0 }, { 2, 6.0 }, { 3, 7.75 }, { 4, 9.25 }, { 5, 10.5 },
        };

        // Reads the FrameShiftDrive module (and any Guardian FSD Booster) out of a Loadout
        // event's Modules array, so CurrentJumpRange can be recalculated from live fuel/mass
        // instead of relying on the stale MaxJumpRange snapshot from whenever Loadout last fired.
        private static void ParseFsdStats(JObject obj, DestinationInfo dest)
        {
            var modules = obj["Modules"];
            if (modules == null) return;

            foreach (var m in modules)
            {
                var slot = m.Value<string>("Slot") ?? "";
                var item = m.Value<string>("Item") ?? "";

                if (slot == "FrameShiftDrive")
                {
                    if (FsdStockStats.TryGetValue(item, out var stock))
                    {
                        dest.FsdFuelMul        = stock.FuelMul;
                        dest.FsdFuelPower      = stock.FuelPower;
                        dest.FsdOptimalMass    = stock.OptMass;
                        dest.FsdMaxFuelPerJump = stock.MaxFuel;
                    }

                    var modifiers = m["Engineering"]?["Modifiers"];
                    if (modifiers != null)
                    {
                        foreach (var mod in modifiers)
                        {
                            var label = mod.Value<string>("Label") ?? "";
                            var value = mod.Value<double?>("Value");
                            if (value == null) continue;
                            if (label == "FSDOptimalMass") dest.FsdOptimalMass = value.Value;
                            else if (label == "MaxFuelPerJump") dest.FsdMaxFuelPerJump = value.Value;
                        }
                    }
                }
                else if (item.StartsWith("int_guardianfsdbooster_size", StringComparison.OrdinalIgnoreCase))
                {
                    var sizeChar = item.Length > "int_guardianfsdbooster_size".Length
                        ? item["int_guardianfsdbooster_size".Length]
                        : '\0';
                    if (char.IsDigit(sizeChar) && GuardianBoosterBonusBySize.TryGetValue(sizeChar - '0', out var bonus))
                        dest.GuardianBoosterBonusLy = bonus;
                }
            }
        }

        // Current jump range: the Coriolis-verified FSD formula (optimal mass, fuel used this jump capped at the drive's per-jump max, current total mass) plus any
        // Guardian FSD Booster's flat bonus. Mass = UnladenMass + main tank + reserve tank + cargo, as the game counts it. (It used to leave out the cargo and the
        // reserve tank and ran high: a Mandalay with 28.5 t fuel, 0.5 t reserve and 2 limpets showed 75.8 ly against the game's 75.4. Checked: unladen + max fuel
        // per jump gives the Loadout's own MaxJumpRange, 80.78 ly, to two decimals.)
        // After a Loadout or the startup replay: take the ship's fuel and cargo from the last Status.json read (when it was read aboard the ship) and recompute.
        private void RefreshJumpRangeFromStatus()
        {
            var dest = CurrentDestination;
            if (dest == null) return;
            var s = CurrentStatus;
            if (s != null && !s.InSRV && !s.OnFoot && !s.InFighter && s.Flags != 0)
            {
                dest.FuelMain = s.FuelMain; dest.FuelReservoir = s.FuelReservoir; dest.CargoTons = s.Cargo; dest.FuelKnown = true;
            }
            else ApplyLastKnownFuel(dest);
            dest.CurrentJumpRange = ComputeJumpRange(dest, dest.FuelMain);
        }

        // The ship's tank as last seen, for when Status.json cannot say (game closed, on foot, in the SRV): seeded from the journal at startup, then kept by the live reads.
        private (double Main, double Reservoir)? _lastShipFuel;

        private void ApplyLastKnownFuel(DestinationInfo dest)
        {
            if (dest.FuelKnown || _lastShipFuel is not { } f) return;
            dest.FuelMain = f.Main; dest.FuelReservoir = f.Reservoir; dest.FuelKnown = true;
        }

        // Replays the tank readings in the last few journals: LoadGame, FSDJump, FuelScoop, ReservoirReplenished and the refuel events.
        // Changing ship drops the reading until the new ship gives one.
        private (double Main, double Reservoir)? ReadJournalFuel(double capacity)
        {
            double? main = null;
            double reservoir = 0;
            try
            {
                foreach (var file in Directory.GetFiles(_journalDir, "Journal.*.log").OrderByJournalDateDescending().Take(8).Reverse())
                {
                    using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                    string? line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (!line.Contains("Fuel") && !line.Contains("ReservoirReplenished") && !line.Contains("\"Shipyard")) continue;
                        JObject o;
                        try { o = JObject.Parse(line); } catch { continue; }
                        switch (o.Value<string>("event"))
                        {
                            case "LoadGame":   // in the SRV or on foot these are not the ship's tank
                                if ((o.Value<double?>("FuelCapacity") ?? 0) >= 2 && (o.Value<double?>("FuelLevel") ?? 0) > 0) main = o.Value<double>("FuelLevel");
                                break;
                            case "FSDJump": main = o.Value<double?>("FuelLevel") ?? main; break;
                            case "FuelScoop": main = o.Value<double?>("Total") ?? main; break;
                            case "ReservoirReplenished":
                                main = o.Value<double?>("FuelMain") ?? main;
                                reservoir = o.Value<double?>("FuelReservoir") ?? reservoir;
                                break;
                            case "RefuelAll": if (capacity > 0) main = capacity; break;
                            case "RefuelPartial":
                                if (main is { } m) main = capacity > 0 ? Math.Min(capacity, m + (o.Value<double?>("Amount") ?? 0)) : m + (o.Value<double?>("Amount") ?? 0);
                                break;
                            case "ShipyardSwap":
                            case "ShipyardNew": main = null; break;
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Write($"ReadJournalFuel error: {ex.Message}"); }
            return main is { } value ? (value, reservoir) : null;
        }

        private static double ComputeJumpRange(DestinationInfo dest, double currentFuelMain)
        {
            if (dest.FsdOptimalMass <= 0 || dest.FsdMaxFuelPerJump <= 0 || dest.FsdFuelMul <= 0) return 0;
            double totalMass = dest.UnladenMass + currentFuelMain + dest.FuelReservoir + dest.CargoTons;
            if (totalMass <= 0) return 0;
            double fuelUsed = Math.Min(currentFuelMain, dest.FsdMaxFuelPerJump);
            double range = dest.FsdOptimalMass * Math.Pow(fuelUsed / dest.FsdFuelMul, 1.0 / dest.FsdFuelPower) / totalMass;
            return range + dest.GuardianBoosterBonusLy;
        }

        // Shared star/planet field extraction for a "Scan" event — used both by the live
        // dispatcher (ProcessJournalLine) and by BackfillInfoPanelState's historical replay.
        private static DateTime ReadUtc(JObject obj)
        {
            var t = obj.Value<DateTime?>("timestamp");
            if (!t.HasValue) return DateTime.UtcNow;
            return t.Value.Kind == DateTimeKind.Local ? t.Value.ToUniversalTime() : DateTime.SpecifyKind(t.Value, DateTimeKind.Utc);
        }

        // ScanBaryCentre orbits (the shared centre of a binary pair, Null entries in Parents), per system then BodyID. Kept for the System Map
        // window, from the startup replay and live lines alike. Only the orbit fields of the BodyScanDetail are filled.
        private readonly Dictionary<string, Dictionary<int, BodyScanDetail>> _baryOrbits = new(StringComparer.OrdinalIgnoreCase);

        private void StoreBaryCentre(JObject obj)
        {
            string sys = obj.Value<string>("StarSystem") ?? "";
            int id = obj.Value<int?>("BodyID") ?? -1;
            if (sys.Length == 0 || id < 0) return;
            var b = new BodyScanDetail
            {
                BodyID = id,
                SemiMajorAxis      = obj.Value<double?>("SemiMajorAxis") ?? 0,
                Eccentricity       = obj.Value<double?>("Eccentricity") ?? 0,
                OrbitalInclination = obj.Value<double?>("OrbitalInclination") ?? 0,
                Periapsis          = obj.Value<double?>("Periapsis") ?? 0,
                AscendingNode      = obj.Value<double?>("AscendingNode") ?? 0,
                MeanAnomaly        = obj.Value<double?>("MeanAnomaly") ?? 0,
                OrbitalPeriod      = obj.Value<double?>("OrbitalPeriod") ?? 0,
                ScanTime           = ReadUtc(obj),
            };
            lock (_baryOrbits)
            {
                if (!_baryOrbits.TryGetValue(sys, out var d)) _baryOrbits[sys] = d = new Dictionary<int, BodyScanDetail>();
                d[id] = b;
            }
        }

        public Dictionary<int, BodyScanDetail> GetBaryCentreOrbits(string system)
        {
            lock (_baryOrbits)
                return _baryOrbits.TryGetValue(system ?? "", out var d) ? new Dictionary<int, BodyScanDetail>(d) : new Dictionary<int, BodyScanDetail>();
        }

        internal static BodyScanDetail ParseBodyScanDetail(JObject obj, string bodyName, bool isStar)
        {
            var detail = new BodyScanDetail
            {
                BodyName           = bodyName,
                IsStar             = isStar,
                IsBelt             = bodyName.Contains("Belt Cluster", StringComparison.OrdinalIgnoreCase),
                ScanType           = obj.Value<string>("ScanType") ?? "",
                SurfaceTemperature = obj.Value<double?>("SurfaceTemperature") ?? 0,
                SemiMajorAxis      = obj.Value<double?>("SemiMajorAxis") ?? 0,
                BodyID             = obj.Value<int?>("BodyID") ?? -1,
                WasDiscovered      = obj.Value<bool?>("WasDiscovered"),
                WasMapped          = obj.Value<bool?>("WasMapped"),
                WasFootfalled      = obj.Value<bool?>("WasFootfalled"),
                Eccentricity       = obj.Value<double?>("Eccentricity") ?? 0,
                OrbitalInclination = obj.Value<double?>("OrbitalInclination") ?? 0,
                Periapsis          = obj.Value<double?>("Periapsis") ?? 0,
                AscendingNode      = obj.Value<double?>("AscendingNode") ?? 0,
                MeanAnomaly        = obj.Value<double?>("MeanAnomaly") ?? 0,
                OrbitalPeriod      = obj.Value<double?>("OrbitalPeriod") ?? 0,
                ScanTime           = ReadUtc(obj),
            };
            if (obj["Parents"] is JArray chainArr)
                foreach (var p in chainArr)
                    if (p is JObject po && po.Properties().FirstOrDefault() is JProperty jp && jp.Value.Type == JTokenType.Integer)
                        detail.ParentChain.Add((jp.Name, (int)jp.Value));

            // Parents[0] is USUALLY the immediate parent — {"Star":N} for a planet orbiting the
            // star directly, {"Planet":N} for a moon orbiting another planet — but a co-orbital
            // moon cluster (siblings sharing a barycenter, e.g. real journal data for
            // "...1 f"/"...1 g") inserts a {"Null":N} placeholder entry ahead of it instead:
            // Parents:[{"Null":14},{"Planet":7},{"Star":0}]. Taking only Parents[0] then missed
            // the real Planet parent entirely, defaulted ParentBodyID/IsMoon to "not a moon", and
            // let that body's tiny distance-from-its-actual-parent SemiMajorAxis get compared
            // directly against real planets' distance-from-star (confirmed root cause of the FSS
            // Scanner manifest sorting bodies like "6 f"/"6 g" ahead of "1"/"2" — those tiny
            // values look like the closest thing to the star). Walk the array instead, skipping
            // any non-Planet/non-Star (e.g. Null/Ring) entries, and use the first real one found.
            var parentsArr = obj["Parents"];
            if (parentsArr != null)
            {
                bool sawRealParent = false;
                foreach (var p in parentsArr)
                {
                    if (p is not JObject po) continue;
                    // A Null seen before the real parent is the barycenter this body shares with
                    // its co-orbiting siblings (first one only — later Nulls are further up the tree).
                    var baryId = po.Value<int?>("Null");
                    if (baryId.HasValue && detail.BarycenterID < 0) detail.BarycenterID = baryId.Value;
                    if (baryId.HasValue) detail.OuterBarycenterID = baryId.Value;
                    if (baryId.HasValue && !sawRealParent && detail.PairBarycenterID < 0) detail.PairBarycenterID = baryId.Value;
                    if (po["Planet"] != null || po["Star"] != null) sawRealParent = true;
                    var planetParent = po.Value<int?>("Planet");
                    if (planetParent.HasValue)
                    {
                        detail.ParentBodyID = planetParent.Value;
                        detail.IsMoon = true;
                        break;
                    }
                    var starParent = po.Value<int?>("Star");
                    if (starParent.HasValue)
                    {
                        detail.ParentBodyID = starParent.Value;
                        break;
                    }
                    // Null/Ring/etc — not a real parent, keep scanning.
                }
            }

            detail.DistanceFromArrivalLS = obj.Value<double?>("DistanceFromArrivalLS") ?? 0;

            if (isStar)
            {
                detail.StarType          = obj.Value<string>("StarType") ?? "";
                detail.Subclass          = obj.Value<int?>("Subclass") ?? 0;
                detail.StellarMass       = obj.Value<double?>("StellarMass") ?? 0;
                detail.Radius            = obj.Value<double?>("Radius") ?? 0;
                detail.AbsoluteMagnitude = obj.Value<double?>("AbsoluteMagnitude") ?? 0;
                detail.AgeMY             = obj.Value<double?>("Age_MY") ?? 0;
                detail.Luminosity        = obj.Value<string>("Luminosity") ?? "";
                detail.RotationPeriod    = obj.Value<double?>("RotationPeriod") ?? 0;
                detail.AxialTilt         = obj.Value<double?>("AxialTilt") ?? 0;
            }
            else
            {
                detail.PlanetClass    = obj.Value<string>("PlanetClass") ?? "";
                detail.Radius         = obj.Value<double?>("Radius") ?? 0;
                detail.AtmosphereType = obj.Value<string>("AtmosphereType") ?? "None";
                detail.Volcanism      = obj.Value<string>("Volcanism") ?? "";
                detail.SurfaceGravity  = obj.Value<double?>("SurfaceGravity") ?? 0;
                detail.SurfacePressure = obj.Value<double?>("SurfacePressure") ?? 0;
                detail.TidalLock      = obj.Value<bool?>("TidalLock") ?? false;
                detail.TerraformState = obj.Value<string>("TerraformState") ?? "";
                detail.Landable       = obj.Value<bool?>("Landable") ?? false;
                detail.MassEM         = obj.Value<double?>("MassEM") ?? 0;
                var comp = obj["Composition"];
                if (comp != null)
                {
                    detail.IceComposition   = comp.Value<double?>("Ice")   ?? 0;
                    detail.RockComposition  = comp.Value<double?>("Rock")  ?? 0;
                    detail.MetalComposition = comp.Value<double?>("Metal") ?? 0;
                }

                // Gas giants have no discrete AtmosphereType at all (confirmed against real
                // scan data), only this list — without parsing it there was simply no real
                // atmosphere data available for them, and it silently showed "None" even on a
                // real, thick hydrogen/helium atmosphere.
                var atmoComp = obj["AtmosphereComposition"];
                if (atmoComp != null)
                    foreach (var g in atmoComp)
                    {
                        var name = g.Value<string>("Name") ?? "";
                        if (string.IsNullOrEmpty(name)) continue;
                        detail.AtmosphereComposition.Add((name, g.Value<double?>("Percent") ?? 0));
                    }

                // Only present when Landable — drives the terrain renderer's real surface tint.
                var materialsArr = obj["Materials"];
                if (materialsArr != null)
                    foreach (var m in materialsArr)
                    {
                        var name = m.Value<string>("Name") ?? "";
                        if (string.IsNullOrEmpty(name)) continue;
                        detail.Materials.Add((name, m.Value<double?>("Percent") ?? 0));
                    }
            }

            var ringsArr = obj["Rings"];
            if (ringsArr != null)
                foreach (var r in ringsArr)
                    detail.Rings.Add(new RingInfo
                    {
                        Name      = r.Value<string>("Name") ?? "",
                        RingClass = r.Value<string>("RingClass") ?? "",
                        InnerRad  = r.Value<double?>("InnerRad") ?? 0,
                        OuterRad  = r.Value<double?>("OuterRad") ?? 0,
                    });

            return detail;
        }

        // Historical catch-up for the info panel (STAR/PLANET/DESTINATION), mirroring
        // BackfillSystemPlanets' pattern: JournalLoop deliberately seeks past history in the
        // current file without replaying it live (see the "never replay historical lines as
        // live events" comment in JournalLoop), so this data needs its own dedicated replay
        // — the live "Scan"/"FSDTarget"/"Loadout" cases in ProcessJournalLine only fire for
        // NEW lines written after the app is already running.
        // Scoped to the latest journal file only (current session) — resets its accumulated
        // state on each FSDJump/CarrierJump within the file so a jump partway through a long
        // session correctly drops the previous system's star/planet/route data.
        private void BackfillInfoPanelState()
        {
            try
            {
                string trackSystem = "";
                BodyScanDetail? starDetail = null;
                var planetDetails = new Dictionary<string, BodyScanDetail>(StringComparer.OrdinalIgnoreCase);
                // Every Scan (star OR planet) seen anywhere in this replay window, keyed by body
                // name — unlike starDetail/planetDetails (reset on every FSDJump) this persists
                // across the whole replay, so a revisited body (no fresh Scan event fires for an
                // already-discovered one) can still restore its detail instead of leaving it null.
                // Merged into the live _sessionBodyDetails cache at the end so GetBodyDetail's
                // fallback works immediately at startup too, not just for bodies re-scanned live.
                var allBodyDetailsSeen = new Dictionary<string, BodyScanDetail>(StringComparer.OrdinalIgnoreCase);
                DestinationInfo? dest = null;
                DateTime fsdTargetedAt = default;
                DateTime systemArrivedAt = default;
                DateTime lastLoadGameAt = default;   // see _lastLoadGameAt: the post-load route re-announcement must not count as a new target
                bool charging = false;
                // Bio/geo signal counts, keyed per body — SystemBioPlanets/SystemGeoPlanets
                // aren't populated yet at this point (BackfillSystemPlanets runs afterwards),
                // so this replay tracks signal counts itself rather than depending on them.
                var bioSignals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var geoSignals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var miningSignals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var mappedBodies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // FSS Scanner manifest state — reset on each FSDJump alongside planetDetails, so
                // by the end of the replay these reflect only the current system, same as
                // everything else here. Without this, restarting the app mid-system left the
                // FSS Scanner showing "0 / ?" forever: Frontier doesn't re-fire FSSDiscoveryScan
                // or per-body Scan events for a system already fully honked/scanned earlier this
                // session, so nothing would ever populate these live post-restart.
                int lastBodyCount = 0;
                var resolvedOrder = new List<string>();

                // Scan the last several files in chronological order, not just latestFile —
                // if the game rotated to a fresh journal file (new session, same system), the
                // star/planet scans from earlier in this system live in the PREVIOUS file.
                // Replaying them as one continuous timeline (resetting on each FSDJump, same
                // as live play) means the final state correctly reflects the current system
                // even though the data that produced it came from an older file.
                var files = Directory.GetFiles(_journalDir, "Journal.*.log")
                    .OrderByJournalDateDescending()
                    .Take(20)
                    .OrderByJournalDate() // oldest to newest
                    .ToArray();

                foreach (var file in files)
                foreach (var line in SafeReadAllLines(file))
                {
                    var obj = TryParse(line); if (obj == null) continue;
                    var ev = obj.Value<string>("event");

                    // "Location" fires (instead of another FSDJump) whenever the game confirms
                    // current position without an actual jump having just happened — most
                    // notably right after a game crash/relaunch mid-flight. Missing it here (this
                    // loop used to only match FSDJump/CarrierJump, unlike the other backfill
                    // replays elsewhere in this file, which all already include it) left
                    // trackSystem stuck on the last real FSDJump seen, one or more systems behind
                    // the true current one — a real captured bug: after a crash, that stale
                    // trackSystem then failed the "is the restored route still relevant" check
                    // below (the truly-current system genuinely isn't near where that stale one
                    // was in the route), wrongly deleting a route cache for a route that was
                    // still very much active.
                    if (ev == "FSDJump" || ev == "CarrierJump" || ev == "Location")
                    {
                        charging = false;
                        var sys = obj.Value<string>("StarSystem") ?? "";
                        if (!string.IsNullOrEmpty(sys) && !string.Equals(sys, trackSystem, StringComparison.OrdinalIgnoreCase))
                        {
                            trackSystem = sys;
                            systemArrivedAt = obj.Value<DateTime?>("timestamp") ?? DateTime.UtcNow;
                            // Try to restore the arrival star's detail from anywhere earlier in
                            // this replay before falling back to null — see allBodyDetailsSeen.
                            var arrivalBody = obj.Value<string>("Body") ?? "";
                            starDetail = string.Equals(obj.Value<string>("BodyType") ?? "", "Star", StringComparison.OrdinalIgnoreCase) &&
                                !string.IsNullOrEmpty(arrivalBody) &&
                                allBodyDetailsSeen.TryGetValue(arrivalBody, out var cachedArrivalStar)
                                    ? cachedArrivalStar : null;
                            planetDetails.Clear();
                            // On an auto-plotted route the NEXT hop's FSDTarget can fire mid-
                            // flight, before this arrival event — if dest already points past
                            // the system we just reached, it's that next-hop target, not stale.
                            if (dest == null || string.IsNullOrEmpty(dest.NextSystem) ||
                                string.Equals(dest.NextSystem, sys, StringComparison.OrdinalIgnoreCase))
                            {
                                dest = null;
                            }
                            bioSignals.Clear();
                            geoSignals.Clear();
                            miningSignals.Clear();
                            lastBodyCount = 0;
                            resolvedOrder.Clear();
                        }
                        continue;
                    }

                    if (ev == "FSSDiscoveryScan")
                    {
                        lastBodyCount = obj.Value<int?>("BodyCount") ?? 0;
                        continue;
                    }

                    if (ev == "FSSBodySignals" || ev == "SAASignalsFound")
                    {
                        var sigBody = obj.Value<string>("BodyName") ?? "";
                        var signals = obj["Signals"];
                        if (!string.IsNullOrEmpty(sigBody) && signals != null)
                        {
                            // Ring hotspots — same reasoning as the live handler: written
                            // straight into RingHotspots rather than a local dict, since it
                            // isn't nested inside a per-body detail that needs retroactive
                            // patching. Restarting the app after a ring was already scanned
                            // earlier this session would otherwise lose that data entirely,
                            // same bug class as the Mining Sites sidebar fix.
                            if (sigBody.EndsWith(" Ring", StringComparison.OrdinalIgnoreCase))
                            {
                                var hotspots = new List<RingHotspotSignal>();
                                foreach (var sig in signals)
                                {
                                    var mat = sig.Value<string>("Type_Localised") ?? sig.Value<string>("Type") ?? "";
                                    var cnt = sig.Value<int>("Count");
                                    if (!string.IsNullOrEmpty(mat)) hotspots.Add(new RingHotspotSignal { Material = mat, Count = cnt });
                                }
                                lock (RingHotspots) RingHotspots[sigBody] = hotspots;
                                continue;
                            }
                            foreach (var sig in signals)
                            {
                                var t = sig.Value<string>("Type") ?? "";
                                var c = sig.Value<int>("Count");
                                if (t.Contains("Biological"))       bioSignals[sigBody] = c;
                                else if (t.Contains("Geological"))  geoSignals[sigBody] = c;
                                else if (t.Contains("Mining"))      miningSignals[sigBody] = c;
                            }
                            // Retroactively apply to a body already scanned earlier in this replay
                            if (planetDetails.TryGetValue(sigBody, out var already))
                            {
                                if (bioSignals.TryGetValue(sigBody, out var b)) already.BioSignalCount = b;
                                if (geoSignals.TryGetValue(sigBody, out var g)) already.GeoSignalCount = g;
                                if (miningSignals.TryGetValue(sigBody, out var m)) already.MiningSignalCount = m;
                            }
                        }
                        continue;
                    }

                    if (ev == "SAAScanComplete")
                    {
                        var mb = obj.Value<string>("BodyName") ?? "";
                        if (!string.IsNullOrEmpty(mb)) mappedBodies.Add(mb);
                        continue;
                    }

                    if (ev == "ScanBaryCentre") { StoreBaryCentre(obj); continue; }

                    if (ev == "Scan")
                    {
                        var bodyName = obj.Value<string>("BodyName") ?? "";
                        if (string.IsNullOrEmpty(bodyName)) continue;
                        bool isStar = obj["StarType"] != null;
                        var detail = ParseBodyScanDetail(obj, bodyName, isStar);
                        if (!isStar)
                        {
                            if (bioSignals.TryGetValue(bodyName, out var b)) detail.BioSignalCount = b;
                            if (geoSignals.TryGetValue(bodyName, out var g)) detail.GeoSignalCount = g;
                            if (miningSignals.TryGetValue(bodyName, out var m)) detail.MiningSignalCount = m;
                        }
                        planetDetails[bodyName] = detail;
                        allBodyDetailsSeen[bodyName] = detail;
                        if (!resolvedOrder.Contains(bodyName, StringComparer.OrdinalIgnoreCase))
                            resolvedOrder.Add(bodyName);

                        bool isPrimaryStar = isStar &&
                            (string.Equals(bodyName, trackSystem, StringComparison.OrdinalIgnoreCase) ||
                             (obj.Value<double?>("DistanceFromArrivalLS") ?? -1) == 0);
                        if (isPrimaryStar) starDetail = detail;
                        continue;
                    }

                    if (ev == "StartJump" && string.Equals(obj.Value<string>("JumpType") ?? "", "Hyperspace", StringComparison.OrdinalIgnoreCase))
                    {
                        charging = true;
                        fsdTargetedAt = obj.Value<DateTime?>("timestamp") ?? DateTime.UtcNow;
                        continue;
                    }

                    if (ev == "LoadGame")
                    {
                        lastLoadGameAt = obj.Value<DateTime?>("timestamp") ?? DateTime.UtcNow;
                        continue;
                    }

                    if (ev == "FSDTarget")
                    {
                        dest ??= new DestinationInfo();
                        dest.NextSystem            = obj.Value<string>("Name") ?? "";
                        dest.StarClass             = obj.Value<string>("StarClass") ?? "";
                        dest.RemainingJumpsInRoute = obj.Value<int?>("RemainingJumpsInRoute") ?? 0;
                        var replayTargetTs = obj.Value<DateTime?>("timestamp") ?? DateTime.UtcNow;
                        bool replayStartupAnnouncement = lastLoadGameAt != default &&
                            (replayTargetTs - lastLoadGameAt).TotalSeconds is >= 0 and < 120;
                        if (!replayStartupAnnouncement) fsdTargetedAt = replayTargetTs;
                        continue;
                    }

                    if (ev == "Loadout")
                    {
                        dest ??= new DestinationInfo();
                        dest.MaxJumpRange = obj.Value<double?>("MaxJumpRange") ?? 0;
                        dest.UnladenMass  = obj.Value<double?>("UnladenMass") ?? 0;
                        var fuelCap = obj["FuelCapacity"];
                        if (fuelCap != null) dest.FuelCapacityMain = fuelCap.Value<double?>("Main") ?? 0;
                        ParseFsdStats(obj, dest);
                        // Real report: EDSM kept not showing the right ship on a live jump.
                        // Root cause — this whole replay is THE startup backfill that picks up
                        // the session's Loadout/LoadGame (ProcessJournalLine's own backfill path
                        // only ever routes CodexEntry/ScanOrganic/FSSBodySignals/SAASignalsFound
                        // through itself, never Loadout/LoadGame), and this block was extracting
                        // FSD stats from Loadout without ever touching ShipID — so CurrentShipId
                        // stayed null for the entire session unless a NEW live Loadout happened
                        // to fire after the app was already running (ship swap, module change),
                        // which most sessions never do. Every live event's EDSM upload injects
                        // _shipId from CurrentShipId (see EdsmService/ProcessJournalLine), so a
                        // null CurrentShipId meant no ship attribution on any of them.
                        var loadoutShipId = obj.Value<long?>("ShipID");
                        if (loadoutShipId.HasValue) CurrentShipId = loadoutShipId;
                        continue;
                    }

                    // LoadGame carries ShipID too (fires once, at actual game launch) — captured
                    // here for the same reason as Loadout just above; wasn't handled by this
                    // replay loop in any form before.
                    if (ev == "LoadGame")
                    {
                        var loadGameShipId = obj.Value<long?>("ShipID");
                        if (loadGameShipId.HasValue) CurrentShipId = loadGameShipId;
                        continue;
                    }
                }

                if (starDetail != null) CurrentStarDetail = starDetail;
                foreach (var mb in mappedBodies)
                    if (planetDetails.TryGetValue(mb, out var mappedPlanet)) mappedPlanet.IsMapped = true;
                foreach (var kv in planetDetails) _bodyScanDetails[kv.Key] = kv.Value;
                // Seed the persistent session cache from everything scanned across the whole
                // replay window (not just the current system) so a revisited, not-freshly-scanned
                // body's detail is available via GetBodyDetail immediately at startup.
                foreach (var kv in allBodyDetailsSeen) _sessionBodyDetails[kv.Key] = kv.Value;
                // A system revisited earlier in the replay window (jumped away and back): its scans lie before the last arrival, which the
                // per-system reset above discarded, and the game does not repeat them. Restore them for the System Scan window.
                if (!string.IsNullOrEmpty(trackSystem))
                {
                    string trackPrefix = trackSystem + " ";
                    foreach (var kv in allBodyDetailsSeen)
                    {
                        if (!kv.Key.StartsWith(trackPrefix, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(kv.Key, trackSystem, StringComparison.OrdinalIgnoreCase)) continue;
                        if (_bodyScanDetails.ContainsKey(kv.Key)) continue;
                        if (mappedBodies.Contains(kv.Key)) kv.Value.IsMapped = true;
                        _bodyScanDetails[kv.Key] = kv.Value;
                    }
                    if (CurrentStarDetail == null && allBodyDetailsSeen.TryGetValue(trackSystem, out var revisitStar) && revisitStar.IsStar)
                        CurrentStarDetail = revisitStar;
                }
                // Restores the FSS Scanner manifest for the current system across a restart —
                // see lastBodyCount/resolvedOrder's declaration comment above.
                SystemBodyCount = lastBodyCount;
                _resolvedBodiesOrder.Clear();
                _resolvedBodiesOrder.AddRange(resolvedOrder);
                IsChargingJump = charging;
                SystemArrivedAt = systemArrivedAt;
                _lastShipFuel ??= ReadJournalFuel(dest?.FuelCapacityMain ?? 0);
                if (dest != null)
                {
                    CurrentDestination = dest;
                    FsdTargetedAt = fsdTargetedAt;
                    RefreshJumpRangeFromStatus();
                }
                // LoadNavRoute -> EnsureRouteState derives TotalRouteJumps/TotalRouteLy/
                // FullRouteHops from the persisted route cache, restoring true hop position
                // across the restart instead of re-anchoring to "hop 1". CurrentDestination was
                // just replaced with a fresh object above, which still needs that hydration even
                // when NavRoute.json's own content hasn't changed since the last time it was
                // read — LoadNavRoute's "skip unchanged content" short-circuit exists to avoid
                // redundant work/events on repeat polls of the SAME destination object, not to
                // skip hydrating a brand new one. Forcing it through here by clearing the cached
                // content is what that short-circuit needs to not silently no-op on this call.
                _lastNavRouteJson = null;
                LoadNavRoute();

                // Same staleness check as the live FSDJump handler (see its comment there): if
                // the current system isn't anywhere in the route we just restored, it's a leftover
                // from an earlier, unrelated journey (e.g. the GAME was restarted mid-route without
                // reopening the galaxy map, so NavRoute.json never refreshed to prove otherwise) —
                // don't keep showing it as if it were current.
                if (CurrentDestination != null && CurrentDestination.FullRouteHops.Count > 0 &&
                    !string.IsNullOrEmpty(trackSystem) &&
                    !CurrentDestination.FullRouteHops.Any(h => string.Equals(h.StarSystem, trackSystem, StringComparison.OrdinalIgnoreCase)))
                {
                    Log.Write($"BackfillInfoPanelState: current system '{trackSystem}' isn't in the restored route — clearing stale cache");
                    CurrentDestination = null;
                    _routeCache = null;
                    RouteCache.Delete();
                }

                Log.Write($"BackfillInfoPanelState: star={(starDetail != null ? starDetail.BodyName : "none")} " +
                          $"planets={planetDetails.Count} dest={(dest != null ? dest.NextSystem : "none")}");
            }
            catch (Exception ex) { Log.Write($"BackfillInfoPanelState error: {ex.Message}"); }
        }

        // Called when user clicks a planet in the Biological Sites / Geological Sites panel.
        // Loads that planet's cache data into display state.
        //
        // Clicking the CURRENT body is allowed and intentional: it re-loads the body's
        // cache, restoring any sites that were live-scanned while another planet was being
        // previewed. The cache (via SaveGeoSite / SaveBodyMeta) is the source of truth for
        // per-body scan data; this method makes the display catch up to it.
        public void PreviewPlanet(string fullBodyName)
        {
            if (string.IsNullOrEmpty(fullBodyName)) return;

            bool returningToCurrent = string.Equals(fullBodyName, CurrentBody, StringComparison.OrdinalIgnoreCase);

            // Stash current in-memory state (including incomplete scans) before
            // wiping ScannedOrganisms for the preview — but only if we haven't
            // already stashed (i.e. don't overwrite the stash with a different
            // planet's preview data).
            if (!string.IsNullOrEmpty(CurrentBody) &&
                !returningToCurrent &&
                string.IsNullOrEmpty(_stashedForBody))
            {
                lock (ScannedOrganisms)
                    _stashedOrganisms = ScannedOrganisms.ToList();
                lock (KnownGenera)
                    _stashedGenera = KnownGenera.ToList();
                _stashedForBody = CurrentBody;
                Log.Write($"PreviewPlanet: stashed {_stashedOrganisms.Count} organisms for '{CurrentBody}'");
            }

            // If returning to CurrentBody, restore the stash rather than loading from cache
            // so incomplete scans that haven't been cached yet are preserved.
            if (returningToCurrent && !string.IsNullOrEmpty(_stashedForBody))
            {
                lock (ScannedOrganisms) { ScannedOrganisms.Clear(); ScannedOrganisms.AddRange(_stashedOrganisms!); }
                lock (KnownGenera)      { KnownGenera.Clear();      KnownGenera.AddRange(_stashedGenera!); }
                // Rebuild CompletedGenera from restored organisms
                lock (CompletedGenera)
                {
                    CompletedGenera.Clear();
                    foreach (var o in _stashedOrganisms!.Where(o => o.IsComplete)
                                         .GroupBy(o => o.Genus, StringComparer.OrdinalIgnoreCase)
                                         .Select(g => g.First()))
                        CompletedGenera.Add(o);
                }
                // Reload geo sites from cache (geo is always cached immediately on discovery)
                var cachedCurrent = ScanCache.LoadForBody(CurrentBody);
                lock (KnownGeoSites) { KnownGeoSites.Clear(); KnownGeoSites.AddRange(cachedCurrent.GeoSites); }

                lock (_planetLock)
                {
                    var bp = SystemBioPlanets.FirstOrDefault(p =>
                        string.Equals(p.FullBodyName, CurrentBody, StringComparison.OrdinalIgnoreCase));
                    BiologyCount = bp?.BioCount ?? cachedCurrent.BiologyCount;
                    var gp = SystemGeoPlanets.FirstOrDefault(p =>
                        string.Equals(p.FullBodyName, CurrentBody, StringComparison.OrdinalIgnoreCase));
                    GeologyCount = gp?.GeoCount ?? cachedCurrent.GeologyCount;
                }
                WasFootfalled = cachedCurrent.WasFootfalled;

                // Clear stash — we're back on CurrentBody
                _stashedOrganisms = null;
                _stashedGenera    = null;
                _stashedForBody   = "";

                Log.Write($"PreviewPlanet: restored stash for '{CurrentBody}' organisms={ScannedOrganisms.Count}");
                SetDisplayedBody(CurrentBody);
                BodyChanged?.Invoke(this, new BodyChangedEventArgs
                    { BodyName = CurrentBody, BioCount = BiologyCount, GeoCount = GeologyCount });
                return;
            }

            // Normal preview of a different planet — load from cache
            var cached = ScanCache.LoadForBody(fullBodyName);
            lock (KnownGenera)      { KnownGenera.Clear();      foreach (var g in cached.KnownGenera)  KnownGenera.Add(g); }
            lock (ScannedOrganisms) { ScannedOrganisms.Clear(); foreach (var o in cached.Organisms)    ScannedOrganisms.Add(o); }
            lock (KnownGeoSites)    { KnownGeoSites.Clear();    foreach (var g in cached.GeoSites)     KnownGeoSites.Add(g); }
            lock (CompletedGenera)
            {
                CompletedGenera.Clear();
                foreach (var o in cached.Organisms.Where(o => o.IsComplete)
                                     .GroupBy(o => o.Genus, StringComparer.OrdinalIgnoreCase)
                                     .Select(g => g.First()))
                    CompletedGenera.Add(o);
            }

            var bioPlanet = SystemBioPlanets.FirstOrDefault(p =>
                string.Equals(p.FullBodyName, fullBodyName, StringComparison.OrdinalIgnoreCase));
            BiologyCount = bioPlanet?.BioCount ?? cached.BiologyCount;

            var geoPlanet = SystemGeoPlanets.FirstOrDefault(p =>
                string.Equals(p.FullBodyName, fullBodyName, StringComparison.OrdinalIgnoreCase));
            GeologyCount = geoPlanet?.GeoCount ?? cached.GeologyCount;

            WasFootfalled = cached.WasFootfalled;
            SetDisplayedBody(fullBodyName);

            Log.Write($"PreviewPlanet: '{fullBodyName}' genera={KnownGenera.Count} scans={ScannedOrganisms.Count} geo={KnownGeoSites.Count}");
            BodyChanged?.Invoke(this, new BodyChangedEventArgs
                { BodyName = fullBodyName, BioCount = BiologyCount, GeoCount = GeologyCount });
        }

        // ---------------------------------------------------------------
        // Fired by FileSystemWatcher when a new Journal.*.log is created.
        // Waits 1.5 seconds before triggering ForceRefresh so the game has
        // time to write at least the file header before we try to read it.
        private void OnNewJournalFileCreated(object sender, FileSystemEventArgs e)
        {
            if (_cts.IsCancellationRequested) return;
            Log.Write($"JournalWatcher: new file detected — {Path.GetFileName(e.FullPath)}, scheduling ForceRefresh in 1.5s");
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1500, _cts.Token);
                    Log.Write("JournalWatcher: delay elapsed, triggering ForceRefresh");
                    ForceRefresh();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Write($"JournalWatcher: ForceRefresh error — {ex.Message}"); }
            });
        }

        // ---------------------------------------------------------------
        private void JournalLoop(CancellationToken ct)
        {
            Log.Write("JournalLoop started — waiting for status position...");
            // Wait up to 10 seconds for Status.json to give us a valid position
            // before processing any journal events, so ScanOrganic has real coords
            _statusReady.Wait(TimeSpan.FromSeconds(10), ct);
            if (!_statusReady.IsSet)
                Log.Write("JournalLoop: status timeout — proceeding without confirmed position");
            else
                Log.Write("JournalLoop: status ready, starting journal processing");
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var latest = Directory.GetFiles(_journalDir, "Journal.*.log")
                        .OrderByJournalDateDescending()
                        .FirstOrDefault();

                    if (latest == null) { Thread.Sleep(2000); continue; }

                    if (latest != _currentJournalFile)
                    {
                        Log.Write($"JournalLoop: new file {Path.GetFileName(latest)}");
                        _currentJournalFile = latest;

                        // Real bug found via a live EDSM rejection log: BackfillJournal/
                        // BackfillInfoPanelState below use their own independent line-scanning
                        // loops, never ProcessJournalLine — so its "Fileheader" capture (for
                        // EDSM's required fromGameVersion/fromGameBuild) never actually ran for
                        // a file reached through this path, i.e. EVERY file, including a brand
                        // new one from a fresh game session, since position also jumps straight
                        // to EOF below without replaying anything through ProcessJournalLine
                        // either. Reading the file's own first few lines directly here is the
                        // one path guaranteed to run for every file this app ever sees.
                        CaptureFileheader(latest);

                        Log.Write("JournalLoop: starting backfill...");

                        // Remember the system we already know before backfill potentially
                        // corrupts _backfillSystem via the cached-body fallback path
                        string knownSystemBeforeBackfill = StarSystem;

                        BackfillJournal(latest);
                        Log.Write($"JournalLoop: backfill done, {ScannedOrganisms.Count} organisms loaded");
                        RestoreShipPosition(latest);
                        foreach (var past in SafeReadAllLines(latest))
                            if (TryParse(past) is { } o) NoteVisit(o.Value<string>("event") ?? "", o);

                        // Set the live-tail position to end-of-file HERE, right after
                        // BackfillJournal's own read of `latest` — not after the slower work
                        // below (BackfillSystemPlanets alone can scan hundreds of journal files
                        // and take several real seconds). Real report: a scan's final Analyse
                        // event, written by the still-running game in that multi-second gap
                        // (relaunching the app doesn't pause play), landed in the file AFTER
                        // BackfillJournal's own read but BEFORE this position capture used to
                        // run — so it was never in the backfill snapshot, and the live tail then
                        // started from an EOF position that was already PAST it, permanently
                        // skipping that one event (an orange 3rd-sample dot that could never
                        // grey out, though the Bio Survey panel still separately picks up its own
                        // completed-scan signal, appearing to disagree with the radar dot).
                        long tailStartPosition;
                        using (var fsTail = new FileStream(latest, FileMode.Open, FileAccess.Read,
                                   FileShare.ReadWrite | FileShare.Delete))
                            tailStartPosition = fsTail.Length;

                        // Prefer the system we knew before backfill if it gets corrupted
                        string systemForPlanets = _backfillSystem;
                        if (!string.IsNullOrEmpty(knownSystemBeforeBackfill) &&
                            !string.Equals(knownSystemBeforeBackfill, systemForPlanets, StringComparison.OrdinalIgnoreCase))
                        {
                            Log.Write($"JournalLoop: backfill set system to '{systemForPlanets}' but known system was '{knownSystemBeforeBackfill}' — keeping known system");
                            systemForPlanets = knownSystemBeforeBackfill;
                        }
                        if (string.IsNullOrEmpty(systemForPlanets))
                        {
                            foreach (var jf in Directory.GetFiles(_journalDir, "Journal.*.log")
                                .OrderByJournalDateDescending().Take(10))
                            {
                                foreach (var line in SafeReadAllLines(jf).AsEnumerable().Reverse())
                                {
                                    var o = TryParse(line); if (o == null) continue;
                                    var ev = o.Value<string>("event");
                                    if (ev == "FSDJump" || ev == "CarrierJump" || ev == "Location")
                                    {
                                        systemForPlanets = o.Value<string>("StarSystem") ?? "";
                                        if (!string.IsNullOrEmpty(systemForPlanets)) break;
                                    }
                                }
                                if (!string.IsNullOrEmpty(systemForPlanets)) break;
                            }
                        }

                        if (!string.IsNullOrEmpty(systemForPlanets))
                        {
                            StarSystem = systemForPlanets;
                            BackfillSystemPlanets(systemForPlanets);
                        }
                        else
                            Log.Write("JournalLoop: no system found in journals, skipping BackfillSystemPlanets");

                        // Position captured right after BackfillJournal's own read, above —
                        // never replay historical lines as live events, but don't let the slow
                        // work in between (BackfillSystemPlanets) push the position past events
                        // the game wrote during that gap.
                        _journalPosition = tailStartPosition;

                        Log.Write($"JournalLoop: journal position set to {_journalPosition} (end of file at backfill time)");
                    }

                    // Tail new lines
                    using (var fs = new FileStream(latest, FileMode.Open, FileAccess.Read,
                               FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (_journalPosition > fs.Length) _journalPosition = 0;
                        fs.Seek(_journalPosition, SeekOrigin.Begin);
                        using var sr = new StreamReader(fs);
                        string? line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            // One bad event must not stall the rest: before, an exception here skipped the position update, so the
                            // next tick re-read (and re-applied) every line before it, forever. Now it is logged with the event name and passed over.
                            try { ProcessJournalLine(line, backfill: false, lat: 0, lon: 0); }
                            catch (Exception lineEx) { Log.Error("Journal event " + JournalEventName(line), lineEx); }
                        }
                        _journalPosition = fs.Position;
                    }
                }
                catch (Exception ex) { Log.Error("Journal live read", ex); }

                Thread.Sleep(500);
            }
        }

        // The last planet or moon visited or mapped since arriving in this system ("" after a jump). The journal gives no position in space,
        // so the exploration route is planned from here.
        public string LastVisitedBody { get; private set; } = "";

        private void NoteVisit(string evt, JObject obj)
        {
            string body;
            bool planet = string.Equals(obj.Value<string>("BodyType"), "Planet", StringComparison.OrdinalIgnoreCase);
            switch (evt)
            {
                case "FSDJump": case "CarrierJump": LastVisitedBody = ""; return;
                case "Location": LastVisitedBody = planet ? obj.Value<string>("Body") ?? "" : ""; return;
                case "ApproachBody": case "Touchdown": body = obj.Value<string>("Body") ?? ""; break;
                case "SupercruiseExit": body = planet ? obj.Value<string>("Body") ?? "" : ""; break;
                case "SAAScanComplete": body = obj.Value<string>("BodyName") ?? ""; break;
                default: return;
            }
            if (body.Length > 0 && !body.EndsWith(" Ring", StringComparison.OrdinalIgnoreCase)) LastVisitedBody = body;
        }

        // The ship may have been recalled, moved or sent away while the app was closed: the journal's last word on this body
        // (a Touchdown, or an unmanned Liftoff) beats the position remembered in the cache.
        private void RestoreShipPosition(string journalFile)
        {
            if (string.IsNullOrEmpty(CurrentBody)) return;
            JObject? last = null;
            foreach (var line in SafeReadAllLines(journalFile))
            {
                var o = TryParse(line); if (o == null) continue;
                var ev = o.Value<string>("event");
                if ((ev == "Touchdown" || ev == "Liftoff") && o.Value<bool?>("Taxi") != true &&
                    string.Equals(o.Value<string>("Body"), CurrentBody, StringComparison.OrdinalIgnoreCase))
                    last = o;
            }
            if (last == null) return;

            if (last.Value<string>("event") == "Touchdown")
            {
                var lat = last.Value<double?>("Latitude");
                var lon = last.Value<double?>("Longitude");
                if (lat == null || lon == null) return;
                ShipAnchor = new AnchorPoint { Latitude = lat.Value, Longitude = lon.Value };
                ScanCache.SaveShipAnchor(CurrentBody, lat.Value, lon.Value);
                ShipDepartureCrossed = false;
                Log.Write($"RestoreShipPosition: ship on '{CurrentBody}' at {lat},{lon}");
            }
            else if (last.Value<bool?>("PlayerControlled") == false)
            {
                ShipDepartureCrossed = true;
                Log.Write($"RestoreShipPosition: ship has departed '{CurrentBody}'");
            }
        }

        // ---------------------------------------------------------------
        // Scans all journal files for FSSBodySignals/SAASignalsFound events
        // in the current star system and populates SystemBioPlanets.
        private void BackfillSystemPlanets(string knownSystem = "")
        {
            string system = knownSystem;

            // Only derive system if not already provided
            if (string.IsNullOrEmpty(system) && !string.IsNullOrEmpty(CurrentBody))
            {
                // Search journals for FSDJump/Location that preceded this body's scans
                foreach (var f in Directory.GetFiles(_journalDir, "Journal.*.log").OrderByJournalDateDescending().Take(30))
                {
                    string lastSys = "";
                    foreach (var line in SafeReadAllLines(f))
                    {
                        var obj = TryParse(line); if (obj == null) continue;
                        var ev = obj.Value<string>("event");
                        if (ev == "FSDJump" || ev == "Location" || ev == "CarrierJump")
                            lastSys = obj.Value<string>("StarSystem") ?? lastSys;
                        if ((ev == "FSSBodySignals" || ev == "SAASignalsFound" || ev == "ApproachBody") &&
                            string.Equals(obj.Value<string>("BodyName") ?? obj.Value<string>("Body") ?? "",
                                CurrentBody, StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrEmpty(lastSys))
                        {
                            system = lastSys;
                            break;
                        }
                    }
                    if (!string.IsNullOrEmpty(system)) break;
                }
            }

            // Final fallback to StarSystem property
            if (string.IsNullOrEmpty(system)) system = StarSystem;
            if (string.IsNullOrEmpty(system)) return;
            Log.Write($"BackfillSystemPlanets: using system '{system}'");
            try
            {
                // Clear stale planet data before rebuilding for the current system
                lock (_planetLock) { SystemBioPlanets.Clear(); SystemGeoPlanets.Clear(); SystemMiningPlanets.Clear(); }

                var files = Directory.GetFiles(_journalDir, "Journal.*.log")
                    .OrderByJournalDateDescending()
                    .ToArray();
                Log.Write($"BackfillSystemPlanets: scanning {files.Length} files for system '{system}'");

                // Build a map of body → completed genera from journal Analyse events
                // This works even when the cache has been deleted
                var journalCompleted = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                string trackSystem = "";
                string trackBody   = "";
                foreach (var file in files)
                {
                    foreach (var line in SafeReadAllLines(file))
                    {
                        var obj = TryParse(line); if (obj == null) continue;
                        var ev  = obj.Value<string>("event");
                        if (ev == "FSDJump" || ev == "Location" || ev == "CarrierJump")
                            trackSystem = obj.Value<string>("StarSystem") ?? trackSystem;
                        if (ev == "ApproachBody" || ev == "Touchdown")
                            trackBody = obj.Value<string>("Body") ?? obj.Value<string>("BodyName") ?? trackBody;
                        // Also track from Disembark and Location — covers sessions where player
                        // started landed (no Touchdown) or on foot (no ApproachBody/Touchdown).
                        // Without this, Analyse events for genera completed in those sessions
                        // would not be found in journalCompleted, causing CompletedCount to be wrong.
                        if (ev == "Disembark" || ev == "Location")
                        {
                            var locBody = obj.Value<string>("Body") ?? obj.Value<string>("BodyName") ?? "";
                            if (!string.IsNullOrEmpty(locBody)) trackBody = locBody;
                        }
                        if (ev == "ScanOrganic" && obj.Value<string>("ScanType") == "Analyse" &&
                            string.Equals(trackSystem, system, StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrEmpty(trackBody))
                        {
                            var genus = obj.Value<string>("Genus_Localised") ?? obj.Value<string>("Genus") ?? "";
                            if (!string.IsNullOrEmpty(genus))
                            {
                                if (!journalCompleted.ContainsKey(trackBody))
                                    journalCompleted[trackBody] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                journalCompleted[trackBody].Add(genus);
                            }
                        }
                    }
                }
                Log.Write($"BackfillSystemPlanets: found {journalCompleted.Count} bodies with completed scans in journals");

                bool pastCurrentSystem = false;

                foreach (var file in files)
                {
                    if (pastCurrentSystem) break;

                    var lines = SafeReadAllLines(file);
                    bool fileHadCurrentSystem = false;
                    bool fileHadOtherSystem   = false;

                    // Pass 1: does this file mention the current system?
                    foreach (var line in lines)
                    {
                        var obj = TryParse(line); if (obj == null) continue;
                        var evt = obj.Value<string>("event");
                        if (evt == "FSDJump" || evt == "CarrierJump" || evt == "Location")
                        {
                            var sys = obj.Value<string>("StarSystem") ?? "";
                            if (string.Equals(sys, system, StringComparison.OrdinalIgnoreCase))
                                fileHadCurrentSystem = true;
                            else if (!string.IsNullOrEmpty(sys))
                                fileHadOtherSystem = true;
                        }
                        // Body name prefix is a reliable fallback
                        if ((evt == "FSSBodySignals" || evt == "SAASignalsFound"))
                        {
                            var body = obj.Value<string>("BodyName") ?? "";
                            if (!string.IsNullOrEmpty(body) &&
                                body.StartsWith(system, StringComparison.OrdinalIgnoreCase))
                                fileHadCurrentSystem = true;
                        }
                    }

                    if (!fileHadCurrentSystem)
                    {
                        if (fileHadOtherSystem) pastCurrentSystem = true;
                        continue;
                    }

                    // Pass 2: collect bio planets, gated by active system context
                    string activeSystem = "";
                    foreach (var line in lines)
                    {
                        var obj = TryParse(line); if (obj == null) continue;
                        var evt = obj.Value<string>("event");

                        if (evt == "FSDJump" || evt == "CarrierJump" || evt == "Location")
                            activeSystem = obj.Value<string>("StarSystem") ?? activeSystem;

                        if (evt == "FSSBodySignals" || evt == "SAASignalsFound")
                        {
                            var body    = obj.Value<string>("BodyName") ?? "";
                            var signals = obj["Signals"];
                            if (string.IsNullOrEmpty(body) || signals == null) continue;

                            bool inSystem =
                                string.Equals(activeSystem, system, StringComparison.OrdinalIgnoreCase)
                                || body.StartsWith(system, StringComparison.OrdinalIgnoreCase);
                            if (!inSystem) continue;

                            int bio = 0, geo = 0, mining = 0;
                            foreach (var sig in signals)
                            {
                                var t = sig.Value<string>("Type") ?? "";
                                if (t.Contains("Biological"))  bio = sig.Value<int>("Count");
                                if (t.Contains("Geological"))  geo = sig.Value<int>("Count");
                                if (t.Contains("Mining"))      mining = sig.Value<int>("Count");
                            }

                            if (bio > 0)
                            {
                                var shortName = GetShortBodyName(body, system);
                                // If short name equals full body name, system was empty when
                                // GetShortBodyName was called — the entry would display the full
                                // system+body string in the sidebar. Skip it so a subsequent
                                // BackfillSystemPlanets call with a valid system can add it correctly.
                                if (string.Equals(shortName, body, StringComparison.OrdinalIgnoreCase))
                                {
                                    Log.Write($"BackfillSystemPlanets: skipping bio '{body}' — system name unknown, short name would be full body name");
                                }
                                else
                                {
                                    lock (_planetLock)
                                    {
                                        if (!SystemBioPlanets.Any(p =>
                                            string.Equals(p.FullBodyName, body, StringComparison.OrdinalIgnoreCase)))
                                        {
                                            var cached = ScanCache.LoadForBody(body);
                                            var completedGenera = cached.Organisms
                                                .Where(o => o.IsComplete)
                                                .Select(o => o.Genus)
                                                .ToHashSet(StringComparer.OrdinalIgnoreCase);
                                            if (journalCompleted.TryGetValue(body, out var journalGenera))
                                                foreach (var g in journalGenera) completedGenera.Add(g);
                                            SystemBioPlanets.Add(new PlanetBioInfo
                                            {
                                                FullBodyName   = body,
                                                ShortName      = shortName,
                                                BioCount       = bio,
                                                CompletedCount = completedGenera.Count,
                                            });
                                            Log.Write($"BackfillSystemPlanets: added bio '{shortName}' bio={bio}");
                                        }
                                    }
                                }
                            }

                            if (geo > 0)
                            {
                                var shortName = GetShortBodyName(body, system);
                                lock (_planetLock)
                                {
                                    if (!SystemGeoPlanets.Any(p =>
                                        string.Equals(p.FullBodyName, body, StringComparison.OrdinalIgnoreCase)))
                                    {
                                        var cached = ScanCache.LoadForBody(body);
                                        int discovered = cached.GeoSites
                                            .Select(g => g.EntryID).Distinct().Count();
                                        SystemGeoPlanets.Add(new PlanetGeoInfo
                                        {
                                            FullBodyName    = body,
                                            ShortName       = shortName,
                                            GeoCount        = geo,
                                            DiscoveredCount = discovered,
                                        });
                                        Log.Write($"BackfillSystemPlanets: added geo '{shortName}' geo={geo} discovered={discovered}");
                                    }
                                }
                            }

                            if (mining > 0)
                            {
                                var miningShortName = GetShortBodyName(body, system);
                                lock (_planetLock)
                                {
                                    if (!SystemMiningPlanets.Any(p =>
                                        string.Equals(p.FullBodyName, body, StringComparison.OrdinalIgnoreCase)))
                                    {
                                        SystemMiningPlanets.Add(new PlanetMiningInfo
                                        {
                                            FullBodyName = body,
                                            ShortName    = miningShortName,
                                            MiningCount  = mining,
                                        });
                                        Log.Write($"BackfillSystemPlanets: added mining '{miningShortName}' mining={mining}");
                                    }
                                }
                            }
                        }

                        // Also collect CodexEntry geo events for backfilling KnownGeoSites
                        if (evt == "CodexEntry")
                        {
                            var subCat = obj.Value<string>("SubCategory") ?? "";
                            if (!subCat.Contains("Geology_and_Anomalies")) continue;
                            var codexBody = obj.Value<string>("BodyName") ?? "";
                            if (string.IsNullOrEmpty(codexBody)) continue;
                            bool inSystem = codexBody.StartsWith(system, StringComparison.OrdinalIgnoreCase);
                            if (!inSystem) continue;

                            var nameLoc = obj.Value<string>("Name_Localised") ?? obj.Value<string>("Name") ?? "";
                            var entryID = obj.Value<int>("EntryID");
                            var payout  = obj.Value<long?>("VoucherAmount") ?? 0;

                            if (string.IsNullOrEmpty(nameLoc) || entryID == 0) continue;

                            // Update discovered count on geo planet
                            lock (_planetLock)
                            {
                                var gp = SystemGeoPlanets.FirstOrDefault(p =>
                                    string.Equals(p.FullBodyName, codexBody, StringComparison.OrdinalIgnoreCase));
                                if (gp != null)
                                {
                                    // Count unique entry IDs from cache
                                    var cached = ScanCache.LoadForBody(codexBody);
                                    gp.DiscoveredCount = cached.GeoSites
                                        .Select(g => g.EntryID).Distinct().Count();
                                }
                            }
                        }
                    }
                }  // end foreach (var file in files)

                Log.Write($"BackfillSystemPlanets: found {SystemBioPlanets.Count} bio planets, {SystemGeoPlanets.Count} geo planets");

                // Sync targeted body bio count so sidebar shows unknown slots
                // After building the planet list, refresh the sidebar if we're in space
                // targeting a planet with bio signals
                if (string.IsNullOrEmpty(CurrentBody))
                {
                    var target = !string.IsNullOrEmpty(TargetedBody) ? TargetedBody
                        : CurrentStatus?.BodyName ?? "";

                    if (!string.IsNullOrEmpty(target))
                    {
                        lock (_planetLock)
                        {
                            var tp = SystemBioPlanets.FirstOrDefault(p =>
                                string.Equals(p.FullBodyName, target, StringComparison.OrdinalIgnoreCase));
                            if (tp != null && tp.BioCount > 0)
                            {
                                TargetedBody         = target;
                                TargetedBodyBioCount = tp.BioCount;
                                BiologyCount         = tp.BioCount;
                                // A body with BOTH bio and geo signals used to lose its geo count here (only the geo-only branch
                                // below set it), so the Geo Survey showed just the scanned site and no "? Unknown" slots.
                                var tgp = SystemGeoPlanets.FirstOrDefault(p =>
                                    string.Equals(p.FullBodyName, target, StringComparison.OrdinalIgnoreCase));
                                if (tgp != null) GeologyCount = tgp.GeoCount;
                                Log.Write($"BackfillSystemPlanets: firing BodyChanged for '{target}' bio={tp.BioCount} geo={GeologyCount}");
                                BodyChanged?.Invoke(this, new BodyChangedEventArgs
                                    { BodyName = target, BioCount = tp.BioCount, GeoCount = GeologyCount });
                            }
                            else
                            {
                                // Check for geo-only planet
                                var gp2 = SystemGeoPlanets.FirstOrDefault(p =>
                                    string.Equals(p.FullBodyName, target, StringComparison.OrdinalIgnoreCase));
                                if (gp2 != null && gp2.GeoCount > 0)
                                {
                                    TargetedBody = target;
                                    GeologyCount = gp2.GeoCount;
                                    Log.Write($"BackfillSystemPlanets: firing BodyChanged for geo '{target}' geo={gp2.GeoCount}");
                                    BodyChanged?.Invoke(this, new BodyChangedEventArgs
                                        { BodyName = target, BioCount = 0, GeoCount = gp2.GeoCount });
                                }
                            }
                        }
                    }
                }

                PlanetListChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Log.Write($"BackfillSystemPlanets error: {ex.Message}");
            }
        }
        // ---------------------------------------------------------------
        // Searches every journal file (newest first) for the Scan event that recorded
        // this body's WasFootfalled flag. May be many sessions old — a body only needs
        // to be DSS-scanned once, so a body visited again later may have no fresh Scan
        // event this session at all. Returns null if no Scan record exists for the body.
        private bool? FindWasFootfalledInJournalHistory(string bodyName, out string foundInFile)
        {
            foundInFile = "";
            var allJournalFiles = Directory.GetFiles(_journalDir, "Journal.*.log")
                .OrderByJournalDateDescending()
                .ToArray();

            foreach (var file in allJournalFiles)
            {
                foreach (var line in SafeReadAllLines(file))
                {
                    var o = TryParse(line); if (o == null) continue;
                    if (o.Value<string>("event") != "Scan") continue;
                    var bn = o.Value<string>("BodyName") ?? "";
                    if (!string.Equals(bn, bodyName, StringComparison.OrdinalIgnoreCase)) continue;
                    foundInFile = System.IO.Path.GetFileName(file);
                    return o.Value<bool?>("WasFootfalled") ?? true;
                }
            }
            return null;
        }

        // Async reconciliation for bodies that reach CurrentBody via a live path other than
        // BackfillJournal (which already does this search synchronously). Covers a body that
        // was DSS-scanned in a past session — no live Scan event will fire this session, so
        // without this lookup the cache's default "not footfalled" never gets corrected.
        private void ReconcileFirstFootfallAsync(string bodyName, string source)
        {
            if (string.IsNullOrEmpty(bodyName) || WasFootfalled || _pendingFirstFootfallBodies.Contains(bodyName))
                return;

            Task.Run(() =>
            {
                try
                {
                    var histWf = FindWasFootfalledInJournalHistory(bodyName, out var histFile);
                    if (histWf.HasValue && histWf.Value == false)
                    {
                        _pendingFirstFootfallBodies.Add(bodyName);
                        Log.Write($"{source}: historical Scan found for '{bodyName}' in {histFile} WasFootfalled=False → pending FF");
                        if (string.Equals(bodyName, CurrentBody, StringComparison.OrdinalIgnoreCase))
                        {
                            // histWf==false means nobody (including us) has footfalled this body
                            // yet — it's PENDING, not achieved. This was previously (incorrectly)
                            // setting WasFootfalled=true here, which is exactly backwards: it
                            // credited First Footfall the moment a never-visited body was merely
                            // approached, before ever actually landing on it.
                            WasFootfalled = false;
                            BodyChanged?.Invoke(this, new BodyChangedEventArgs
                                { BodyName = bodyName, BioCount = BiologyCount, GeoCount = GeologyCount });
                        }
                    }
                }
                catch (Exception ex) { Log.Write($"{source} FF history lookup error: {ex.Message}"); }
            });
        }

        // ---------------------------------------------------------------
        // Backfill: reads last 5 journal files, filters ScanOrganic by current body,
        // uses the lat/lon EMBEDDED in the journal line (written by previous sessions via
        // CodexEntry which does include position), not current ship position.
        private void BackfillJournal(string latestFile)
        {
            _nomad.Prime(latestFile);
            BackfillInfoPanelState();

            try
            {
                var files = Directory.GetFiles(_journalDir, "Journal.*.log")
                    .OrderByJournalDateDescending()
                    .Take(20)  // search more files to catch multi-session planets
                    .ToArray();

                // Make sure CurrentBody is set — Status.json may already have it,
                // but fall back to scanning the latest journal file in reverse
                // so we get the MOST RECENT body, not the first one in the file
                bool latestEventWasFSDJump = false;
                if (string.IsNullOrEmpty(CurrentBody))
                {
                    var latestLines = SafeReadAllLines(latestFile);
                    for (int i = latestLines.Count - 1; i >= 0; i--)
                    {
                        var o = TryParse(latestLines[i]); if (o == null) continue;
                        var ev = o.Value<string>("event");
                        if (ev == "FSDJump" || ev == "CarrierJump")
                        {
                            var jumpSystem = o.Value<string>("StarSystem") ?? "";
                            if (!string.IsNullOrEmpty(jumpSystem))
                            {
                                StarSystem            = jumpSystem;
                                _backfillSystem       = jumpSystem;
                                latestEventWasFSDJump = true;
                            }
                            Log.Write($"Backfill: latest event was FSDJump to '{jumpSystem}', no current body");
                            break;
                        }
                        // Only Touchdown/Disembark guarantee a landable planet body
                        // Location/ApproachBody can match star names, not just landable bodies
                        if (ev == "Touchdown" || ev == "Disembark")
                        {
                            CurrentBody = o.Value<string>("Body") ?? o.Value<string>("BodyName") ?? "";
                            if (!string.IsNullOrEmpty(CurrentBody))
                            {
                                Log.Write($"Backfill: most recent body from journal='{CurrentBody}'");
                                break;
                            }
                        }
                    }
                }

                // If we scanned the new journal and found no location context at all
                // (no FSDJump, no Touchdown, no Disembark), raise the flag so the
                // cached-body fallback below is suppressed until live events arrive.
                if (string.IsNullOrEmpty(CurrentBody) && !latestEventWasFSDJump)
                {
                    bool newJournalHasLocationContext = false;
                    foreach (var line in SafeReadAllLines(latestFile))
                    {
                        var o = TryParse(line); if (o == null) continue;
                        var ev = o.Value<string>("event");
                        if (ev == "FSDJump" || ev == "CarrierJump" || ev == "Location" ||
                            ev == "Touchdown" || ev == "Disembark")
                        {
                            newJournalHasLocationContext = true;
                            break;
                        }
                    }
                    if (!newJournalHasLocationContext)
                    {
                        _awaitingLocationFix = true;
                        Log.Write("Backfill: new journal has no location events — setting _awaitingLocationFix, will wait for live position");
                    }
                }

                if (string.IsNullOrEmpty(CurrentBody))
                {
                    // If we are waiting for a location fix (new journal, no position events
                    // yet), do NOT fall back to cache — we cannot verify which system we are
                    // in, so any cached body could be from a previous session entirely.
                    // Live events (FSDJump / Location / Touchdown) will clear this flag and
                    // establish the correct body without needing the cached fallback.
                    if (_awaitingLocationFix)
                    {
                        Log.Write($"Backfill: new journal has no location context yet — refusing cached body fallback, waiting for live events");
                        return;
                    }

                    // Only fall back to the cached body if we're still in the same system.
                    // An empty StarSystem means we have no system information at all — treat
                    // that the same as a system mismatch (do not accept the cached body).
                    bool cachedBodyIsInCurrentSystem =
                        !string.IsNullOrEmpty(StarSystem) &&
                        !string.IsNullOrEmpty(CachedBodyName) &&
                        CachedBodyName.StartsWith(StarSystem, StringComparison.OrdinalIgnoreCase);

                    if (!string.IsNullOrEmpty(CachedBodyName) && cachedBodyIsInCurrentSystem)
                    {
                        CurrentBody = CachedBodyName;
                        Log.Write($"Backfill: no body in new journal, using cached body '{CurrentBody}'");
                    }
                    else if (!string.IsNullOrEmpty(CachedBodyName) && !cachedBodyIsInCurrentSystem)
                    {
                        Log.Write($"Backfill: cached body '{CachedBodyName}' is from a different system ('{StarSystem}') — skipping scan backfill");
                        return;
                    }
                    else
                    {
                        Log.Write("Backfill: no current body, skipping scan backfill");
                        return;
                    }
                }

                Log.Write($"Backfill: scanning {files.Length} files for '{CurrentBody}'");

                // Search ALL journal files for the Scan event for this body to get WasFootfalled.
                // It may be in a much older journal file from a previous session.
                var histWf = FindWasFootfalledInJournalHistory(CurrentBody, out var histFile);
                if (histWf.HasValue)
                {
                    WasFootfalled = !histWf.Value;
                    Log.Write($"Backfill: found Scan for '{CurrentBody}' in {histFile} WasFootfalled={histWf.Value} → FirstFootfall={WasFootfalled}");
                }

                _backfillLastIncompleteGenus = "";
                _backfillSampleSeq.Clear();
                bool _isFirstBackfillFile = true;
                foreach (var file in files)
                {
                    _backfillIsLatestFile = _isFirstBackfillFile;
                    _isFirstBackfillFile  = false;
                    string? activeBody = null;
                    double  activeLat  = 0, activeLon = 0;

                    foreach (var line in SafeReadAllLines(file))
                    {
                        var obj = TryParse(line); if (obj == null) continue;
                        var evt = obj.Value<string>("event"); if (string.IsNullOrEmpty(evt)) continue;

                        switch (evt)
                        {
                            case "ApproachBody":
                                activeBody = obj.Value<string>("Body") ?? obj.Value<string>("BodyName") ?? activeBody;
                                break;

                            case "Location":
                            {
                                activeBody = obj.Value<string>("Body") ?? obj.Value<string>("BodyName") ?? activeBody;
                                var locSys = obj.Value<string>("StarSystem") ?? "";
                                if (!string.IsNullOrEmpty(locSys)) StarSystem = locSys;
                                // Location events include Latitude/Longitude when the player starts
                                // landed or on foot — use them so subsequent ScanOrganic events
                                // in the same journal have a valid position (covers StartLanded sessions
                                // where there is no Touchdown event to set activeLat/activeLon).
                                if (obj["Latitude"]  != null) activeLat = obj.Value<double>("Latitude");
                                if (obj["Longitude"] != null) activeLon = obj.Value<double>("Longitude");
                                break;
                            }

                            case "Touchdown":
                            case "Disembark":
                            {
                                activeBody = obj.Value<string>("Body") ?? obj.Value<string>("BodyName") ?? activeBody;
                                if (obj["Latitude"]  != null) activeLat = obj.Value<double>("Latitude");
                                if (obj["Longitude"] != null) activeLon = obj.Value<double>("Longitude");

                                // Confirm first footfall if pending — covers the case where
                                // Disembark was replayed as backfill (e.g. app started after landing)
                                if (!string.IsNullOrEmpty(activeBody) &&
                                    string.Equals(activeBody, CurrentBody, StringComparison.OrdinalIgnoreCase) &&
                                    _pendingFirstFootfallBodies.Remove(activeBody))
                                {
                                    WasFootfalled = true;
                                    Log.Write($"Backfill Disembark: First Footfall confirmed for '{CurrentBody}'");
                                }
                                break;
                            }

                            case "LeaveBody":
                            case "SupercruiseEntry":
                                activeBody = null;
                                activeLat  = 0;
                                activeLon  = 0;
                                break;

                            case "FSDJump":
                            case "CarrierJump":
                            {
                                var fsdSys = obj.Value<string>("StarSystem") ?? "";
                                if (!string.IsNullOrEmpty(fsdSys)) StarSystem = fsdSys;
                                activeBody = null;
                                activeLat  = 0;
                                activeLon  = 0;
                                break;
                            }

                            // CodexEntry DOES include lat/lon — use it to track last known position
                            case "CodexEntry":
                            {
                                if (obj["Latitude"] != null)  activeLat = obj.Value<double>("Latitude");
                                if (obj["Longitude"] != null) activeLon = obj.Value<double>("Longitude");
                                // Process geo codex entries for current body
                                var subCat = obj.Value<string>("SubCategory") ?? "";
                                if (subCat.Contains("Geology_and_Anomalies"))
                                {
                                    var codexBody2 = obj.Value<string>("BodyName") ?? obj.Value<string>("Body") ?? activeBody ?? "";
                                    if (string.Equals(codexBody2, CurrentBody, StringComparison.OrdinalIgnoreCase))
                                        ProcessJournalLine(line, backfill: true, lat: activeLat, lon: activeLon);
                                }
                                break;
                            }

                            case "Liftoff":
                            {
                                if (obj["Latitude"]  != null) activeLat = obj.Value<double>("Latitude");
                                if (obj["Longitude"] != null) activeLon = obj.Value<double>("Longitude");
                                break;
                            }

                            case "ScanOrganic":
                            {
                                // Only process events for the current body
                                if (!string.Equals(activeBody, CurrentBody, StringComparison.OrdinalIgnoreCase))
                                    break;
                                // Use tracked position
                                ProcessJournalLine(line, backfill: true, lat: activeLat, lon: activeLon);
                                break;
                            }

                            case "FSSBodySignals":
                            case "SAASignalsFound":
                            {
                                var body = obj.Value<string>("BodyName") ?? "";
                                if (string.Equals(body, CurrentBody, StringComparison.OrdinalIgnoreCase))
                                    ProcessJournalLine(line, backfill: true, lat: 0, lon: 0);
                                break;
                            }
                        }
                    }
                }

                // Don't overwrite if we already set it from an FSDJump above
                _backfillSystem = latestEventWasFSDJump ? _backfillSystem : StarSystem;
                if (!string.IsNullOrEmpty(CurrentBody) && !latestEventWasFSDJump)
                {
                    // Derive system from the body's journal context
                    foreach (var jf in Directory.GetFiles(_journalDir, "Journal.*.log")
                        .OrderByJournalDateDescending().Take(30))
                    {
                        string lastSys2 = "";
                        bool found2 = false;
                        foreach (var line in SafeReadAllLines(jf))
                        {
                            var o2 = TryParse(line); if (o2 == null) continue;
                            var ev2 = o2.Value<string>("event");
                            if (ev2 == "FSDJump" || ev2 == "Location" || ev2 == "CarrierJump")
                                lastSys2 = o2.Value<string>("StarSystem") ?? lastSys2;
                            if ((ev2 == "ApproachBody" || ev2 == "Touchdown" || ev2 == "SAASignalsFound") &&
                                string.Equals(
                                    o2.Value<string>("Body") ?? o2.Value<string>("BodyName") ?? "",
                                    CurrentBody, StringComparison.OrdinalIgnoreCase) &&
                                !string.IsNullOrEmpty(lastSys2))
                            { _backfillSystem = lastSys2; found2 = true; break; }
                        }
                        if (found2) break;
                    }
                }
                Log.Write($"Backfill: system for BackfillSystemPlanets='{_backfillSystem}'");

                // End-of-backfill abandonment cleanup: if the newest journal had an
                // in-progress scan of a specific genus, remove all OTHER incomplete genera
                // from ScannedOrganisms. These represent abandoned scan attempts from older
                // sessions that were superseded by the current in-progress scan.
                if (!string.IsNullOrEmpty(_backfillLastIncompleteGenus))
                {
                    lock (ScannedOrganisms)
                    {
                        var abandoned = ScannedOrganisms
                            .Where(o => !o.IsComplete &&
                                   !string.Equals(o.Genus, _backfillLastIncompleteGenus,
                                       StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        if (abandoned.Count > 0)
                        {
                            foreach (var a in abandoned) ScannedOrganisms.Remove(a);
                            Log.Write($"Backfill: removed {abandoned.Count} abandoned incomplete dot(s) for genera other than '{_backfillLastIncompleteGenus}'");
                        }
                    }
                }

                // Check if the player has left the body since the last scan
                // by finding whether LeaveBody/FSDJump appears after the last ScanOrganic
                // in the most recent journal file
                try
                {
                    var recentLines = SafeReadAllLines(latestFile);
                    int lastScanIdx   = -1;
                    int lastLeaveIdx  = -1;
                    int lastMenuIdx = -1, lastLoadIdx = -1;
                    for (int i = 0; i < recentLines.Count; i++)
                    {
                        var o = TryParse(recentLines[i]); if (o == null) continue;
                        var ev = o.Value<string>("event");
                        if (ev == "ScanOrganic" || ev == "Touchdown" || ev == "Disembark")
                            lastScanIdx = i;
                        if (ev == "Music" && string.Equals(o.Value<string>("MusicTrack"), "MainMenu", StringComparison.OrdinalIgnoreCase)) lastMenuIdx = i;
                        if (ev == "LoadGame") lastLoadIdx = i;
                        if (ev == "LeaveBody" || ev == "FSDJump" || ev == "SupercruiseEntry")
                            lastLeaveIdx = i;
                    }
                    // The game sitting at its main menu when the app starts: Status.json is stale, do not show the last flight.
                    InMainMenu = lastMenuIdx >= 0 && lastMenuIdx > lastLoadIdx;
                    // The journal alone cannot tell "left and still away" from "left, then arrived at a body again": arriving by supercruise
                    // writes no Touchdown/Disembark, so a SupercruiseEntry earlier in the file looked like leaving. (Real case: Qiedea AH-T d4-6 A 3 -
                    // the app restarted while the player was flying low over A 3, cleared it as "left" and showed another planet instead.) The live
                    // Status.json is authoritative: if it has position data on the current body, the player is there.
                    bool liveOnCurrentBody = CurrentStatus.HasPosition && !string.IsNullOrEmpty(CurrentBody) &&
                        string.Equals(CurrentStatus.BodyName, CurrentBody, StringComparison.OrdinalIgnoreCase);
                    if (lastLeaveIdx > lastScanIdx && lastLeaveIdx >= 0 && !liveOnCurrentBody)
                    {
                        Log.Write($"Backfill: LeaveBody/FSDJump after last scan — clearing body");
                        lock (ScannedOrganisms) ScannedOrganisms.Clear();
                        lock (KnownGenera)      KnownGenera.Clear();
                        lock (CompletedGenera)  CompletedGenera.Clear();
                        lock (KnownGeoSites)    KnownGeoSites.Clear();
                        BiologyCount              = 0;
                        GeologyCount              = 0;
                        CurrentBody               = "";
                        WasFootfalled             = false;
                        SetDisplayedBody("");

                        // Check if there's a SAASignalsFound AFTER the LeaveBody
                        // (player scanned a new planet from orbit) — populate sidebar with its genera
                        string lastDssBody = "";
                        for (int i = lastLeaveIdx; i < recentLines.Count; i++)
                        {
                            var o = TryParse(recentLines[i]); if (o == null) continue;
                            var ev = o.Value<string>("event");
                            if (ev == "SAASignalsFound" || ev == "FSSBodySignals")
                            {
                                var body    = o.Value<string>("BodyName") ?? "";
                                var signals = o["Signals"];
                                if (!string.IsNullOrEmpty(body) && signals != null)
                                {
                                    int bio = 0;
                                    foreach (var sig in signals)
                                    {
                                        if ((sig.Value<string>("Type") ?? "").Contains("Biological"))
                                            bio = sig.Value<int>("Count");
                                    }
                                    if (bio > 0) lastDssBody = body;
                                }
                            }
                            if (ev == "SAASignalsFound" && !string.IsNullOrEmpty(lastDssBody))
                            {
                                // Full cache restore for the post-leave targeted body — same
                                // pattern as BackfillSystemPlanets so FF, scans, completed
                                // genera, and bio/geo counts all survive an app-running /
                                // game-restart scenario.
                                var postLeaveCached = ScanCache.LoadForBody(lastDssBody);

                                // Re-extract bio/geo from this SAA event's Signals array so the
                                // sidebar's headline counts reflect the post-leave targeted body.
                                int postLeaveBio = 0, postLeaveGeo = 0;
                                var postLeaveSignals = o["Signals"];
                                if (postLeaveSignals != null)
                                {
                                    foreach (var sig in postLeaveSignals)
                                    {
                                        var t = sig.Value<string>("Type") ?? "";
                                        var c = sig.Value<int>("Count");
                                        if (t.Contains("Biological"))  postLeaveBio = c;
                                        else if (t.Contains("Geological")) postLeaveGeo = c;
                                    }
                                }

                                // Seed KnownGenera from the journal event first (authoritative
                                // genus names), then fall back to cache if journal had none.
                                var journalGenera = new List<string>();
                                var genuses = o["Genuses"];
                                if (genuses != null)
                                {
                                    foreach (var g in genuses)
                                    {
                                        var gName = g.Value<string>("Genus_Localised") ?? g.Value<string>("Genus") ?? "";
                                        if (!string.IsNullOrEmpty(gName)) journalGenera.Add(gName);
                                    }
                                }
                                var generaToUse = journalGenera.Count > 0 ? journalGenera : postLeaveCached.KnownGenera;

                                lock (KnownGenera)      { KnownGenera.Clear();      KnownGenera.AddRange(generaToUse); }
                                lock (ScannedOrganisms) { ScannedOrganisms.Clear(); ScannedOrganisms.AddRange(postLeaveCached.Organisms); }
                                lock (KnownGeoSites)    { KnownGeoSites.Clear();    KnownGeoSites.AddRange(postLeaveCached.GeoSites); }
                                lock (CompletedGenera)
                                {
                                    CompletedGenera.Clear();
                                    foreach (var comp in postLeaveCached.Organisms
                                                 .Where(org => org.IsComplete)
                                                 .GroupBy(org => org.Genus, StringComparer.OrdinalIgnoreCase)
                                                 .Select(grp => grp.First()))
                                        CompletedGenera.Add(comp);
                                }
                                BiologyCount         = postLeaveBio;
                                GeologyCount         = postLeaveGeo;
                                WasFootfalled        = postLeaveCached.WasFootfalled;
                                TargetedBody         = lastDssBody;
                                TargetedBodyBioCount = postLeaveBio;
                                SetDisplayedBody(lastDssBody);
                                Log.Write($"Backfill: restored sidebar for post-leave body '{lastDssBody}' genera={generaToUse.Count} scans={postLeaveCached.Organisms.Count} bio={postLeaveBio} geo={postLeaveGeo} ff={WasFootfalled}");
                            }
                        }
                    }
                }
                catch (Exception ex) { Log.Write($"Backfill leave-check error: {ex.Message}"); }

                // After backfill, the in-memory display lists hold CurrentBody's data
                // (unless the leave-check branch ran a post-leave SAA restore, which set
                // DisplayedBody itself). Only sync DisplayedBody here if it wasn't already
                // set to something other than CurrentBody by that branch.
                if (!string.IsNullOrEmpty(CurrentBody) &&
                    (string.IsNullOrEmpty(DisplayedBody) ||
                     string.Equals(DisplayedBody, CurrentBody, StringComparison.OrdinalIgnoreCase)))
                {
                    SetDisplayedBody(CurrentBody);
                }

                // Fire BodyChanged so the UI refreshes with correct WasFootfalled state
                BodyChanged?.Invoke(this, new BodyChangedEventArgs
                    { BodyName = CurrentBody, BioCount = BiologyCount, GeoCount = GeologyCount });
            }
            catch (Exception ex)
            {
                Log.Write($"Backfill exception: {ex.Message}");
            }
        }

        // ---------------------------------------------------------------
        // ---------------------------------------------------------------
        // EDSM catch-up backfill — real trigger: a bug (fixed separately) meant the journal
        // API's fromGameVersion/fromGameBuild fields were missing, so EDSM silently rejected
        // every single live upload with msgnum 207 for as long as that bug stood, even though
        // this app's own local journal correctly recorded everything as normal. Rather than try
        // to reverse-engineer what's missing from EDSM's own state (querying its last-known
        // location and diffing), the local journal files already ARE the ground truth for
        // everything that happened — so this just re-walks them from a watermark forward and
        // re-submits, the same way the live hook would have if it had been working. EDSM's
        // journal endpoint is a descriptive log, not a ledger, so re-submitting something
        // already known is harmless (no double-counting risk) if the watermark and live upload
        // ever overlap.
        //
        // Runs both automatically (quietly, once per app start — see MainWindow's startup path)
        // and on demand from the Settings "Sync Journals to EDSM" button; both share this one
        // method; the button just wants progress/completion feedback the automatic run doesn't.
        public async Task<(int sent, int total)> BackfillEdsmAsync(IProgress<(int done, int total)>? progress, CancellationToken ct)
        {
            var settings = AppSettings.Load();
            if (!settings.EdsmEnabled ||
                string.IsNullOrWhiteSpace(settings.EdsmCommanderName) ||
                string.IsNullOrWhiteSpace(settings.EdsmApiKey))
                return (0, 0);

            // Never synced before: catch up a bounded recent window rather than a full lifetime
            // journal replay, which could be a large one-off burst against EDSM for a returning
            // player with years of journal history. A deliberate full resync is a future "pick a
            // date range" option, not this quiet/automatic path's default behavior. Trimmed from
            // an original 7 days down to 2: a real first run against 7 days of active exploring
            // took several minutes to work through at this pace (network latency + the throttle
            // below), which is a long time to wait just to confirm today's scans went up.
            DateTime sinceUtc = settings.LastEdsmSyncUtc ?? DateTime.UtcNow.AddDays(-2);

            var files = Directory.GetFiles(_journalDir, "Journal.*.log")
                .OrderByJournalDate() // oldest to newest — keeps Fileheader's version/build tracking chronologically correct
                // File mtime is a cheap pre-filter only; a whole extra day of slack covers a
                // file that started writing before the cutoff but still has later, relevant
                // lines near its end — the real per-line timestamp check below is authoritative.
                .Where(f => File.GetLastWriteTimeUtc(f) >= sinceUtc.AddDays(-1))
                .ToArray();

            var candidates = new List<(string evt, string line, string gameVersion, string gameBuild, long? shipId)>();
            string gv = "", gb = "";
            // Tracked chronologically alongside gv/gb (both walked oldest-to-newest) so each
            // candidate is tagged with whatever ship was actually current AT THAT POINT in the
            // journal history — not just this session's present-day ship — then injected as
            // EDSM's "_shipId" transient field on send, same as the live path.
            long? sid = null;
            foreach (var file in files)
            {
                foreach (var line in SafeReadAllLines(file))
                {
                    var obj = TryParse(line); if (obj == null) continue;
                    var evt = obj.Value<string>("event"); if (string.IsNullOrEmpty(evt)) continue;
                    if (evt == "Fileheader")
                    {
                        gv = obj.Value<string>("gameversion") ?? gv;
                        gb = obj.Value<string>("build") ?? gb;
                        continue;
                    }
                    if (evt == "Loadout" || evt == "LoadGame")
                    {
                        var s = obj.Value<long?>("ShipID");
                        if (s.HasValue) sid = s;
                    }
                    if (!EdsmService.IsUploadable(evt)) continue;
                    var ts = obj.Value<DateTime?>("timestamp") ?? DateTime.MinValue;
                    if (ts < sinceUtc) continue;
                    candidates.Add((evt, line, gv, gb, sid));
                }
            }

            // Files/lines above are walked oldest-to-newest on purpose (Fileheader's own
            // version/build only makes sense read forward), but sending in THAT order made the
            // most recent, most-likely-to-be-checked events (what you just did a minute ago)
            // the very last thing to sync after however long a real backlog took to drain —
            // exactly backwards from what "did my current session make it up?" wants. Reverse
            // just the send order so newest goes first.
            candidates.Reverse();

            int sent = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (ct.IsCancellationRequested) break;
                var c = candidates[i];
                bool ok = await EdsmService.SubmitJournalEventAsync(
                    settings.EdsmCommanderName, settings.EdsmApiKey, c.evt, c.line, c.gameVersion, c.gameBuild, c.shipId);
                if (ok) sent++;
                progress?.Report((i + 1, candidates.Count));
                // Visible progress without waiting for the whole backlog to finish, same reason
                // as reversing the order above — a real backlog can take a couple minutes.
                if ((i + 1) % 20 == 0 || i == candidates.Count - 1)
                    Log.Write($"EdsmService backfill progress: {i + 1}/{candidates.Count} ({sent} sent ok)");
                // Throttle — this can be a few hundred events after a bug-affected session or a
                // long time away; no reason to burst them all at EDSM at once.
                try { await Task.Delay(120, ct); } catch (TaskCanceledException) { break; }
            }

            if (!ct.IsCancellationRequested)
            {
                settings.LastEdsmSyncUtc = DateTime.UtcNow;
                AppSettings.Save(settings);
            }
            return (sent, candidates.Count);
        }

        // Reads just a file's first few lines looking for "Fileheader" (always line 1 in a real
        // journal file — a few lines of slack costs nothing and guards against any oddity). See
        // the call site in JournalLoop for why this needs to be its own direct read rather than
        // relying on ProcessJournalLine's own Fileheader handling.
        private void CaptureFileheader(string file)
        {
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);
                for (int i = 0; i < 5; i++)
                {
                    var line = sr.ReadLine();
                    if (line == null) break;
                    var obj = TryParse(line);
                    if (obj?.Value<string>("event") == "Fileheader")
                    {
                        _gameVersion = obj.Value<string>("gameversion") ?? _gameVersion;
                        _gameBuild   = obj.Value<string>("build") ?? _gameBuild;
                        break;
                    }
                }
            }
            catch (Exception ex) { Log.Write($"CaptureFileheader error: {ex.Message}"); }
        }

        private static List<string> SafeReadAllLines(string file)
        {
            var result = new List<string>();
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);
                string? line;
                while ((line = sr.ReadLine()) != null)
                    if (!string.IsNullOrWhiteSpace(line))
                        result.Add(line);
            }
            catch (Exception ex) { Log.Error("Journal read " + Path.GetFileName(file), ex); }
            return result;
        }

        private static JObject? TryParse(string line)
        {
            try { return JObject.Parse(line); } catch { return null; }
        }

        // ---------------------------------------------------------------
        // lat/lon params allow backfill to pass historical position instead of current ship pos
        private readonly NomadTracker _nomad = new();
        private void ProcessJournalLine(string line, bool backfill, double lat, double lon)
        {
            if (!line.Contains("\"event\"")) return;
            var obj = TryParse(line); if (obj == null) return;
            var evt = obj.Value<string>("event"); if (string.IsNullOrEmpty(evt)) return;
            _nomad.Observe(evt, obj);

            // First line of every journal file — captured on backfill too (not just live) so
            // the game version/build are already known by the time the first real live event
            // needs to upload; EDSM's journal API otherwise rejects everything with msgnum 207
            // ("Game/Build version not found").
            if (evt == "Fileheader")
            {
                _gameVersion = obj.Value<string>("gameversion") ?? _gameVersion;
                _gameBuild   = obj.Value<string>("build") ?? _gameBuild;
            }

            // Captured on backfill too (not just live), same reasoning as Fileheader above — so
            // CurrentShipId is already correct by the time the first live event needs to upload
            // after an app restart, instead of starting null until this session's own first
            // Loadout/LoadGame happens to reappear.
            if (evt == "Loadout" || evt == "LoadGame")
            {
                var sid = obj.Value<long?>("ShipID");
                if (sid.HasValue) CurrentShipId = sid;
                // The ship's name for the destroyed / restored plate: the game's own name for it (LoadGame), else the commander's name for it, else the internal id.
                string label = evt == "LoadGame" ? ShipDisplayName(obj)
                                                 : (obj.Value<string>("ShipName") is { Length: > 0 } custom ? custom : obj.Value<string>("Ship") ?? "");
                if (label.Length > 0) _shipLabel = label;
                if (evt == "Loadout" && obj.Value<int?>("CargoCapacity") is int capTons) _cargoCap = capTons;
            }
            // The hold's fill, kept from history too: the Cargo event gives the ship's total, each pickup / ejection moves it.
            if (evt == "Cargo" && (obj.Value<string>("Vessel") ?? "Ship") == "Ship" && obj.Value<int?>("Count") is int heldNow) _cargoUsed = heldNow;
            else if (evt == "CollectCargo" && _cargoUsed >= 0) _cargoUsed++;
            else if (evt == "EjectCargo" && _cargoUsed >= 0) _cargoUsed = Math.Max(0, _cargoUsed - Math.Max(1, obj.Value<int?>("Count") ?? 1));

            // Cargo picked up or thrown out: runs of the same commodity within 1.5 s are one animation. Live only.
            if (!backfill && evt is "CollectCargo" or "EjectCargo")
            {
                bool dump = evt == "EjectCargo";
                string cargoName = obj.Value<string>("Type_Localised") ?? System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase((obj.Value<string>("Type") ?? "").Replace('_', ' '));
                QueueCargo(dump ? "DUMP" : "COLLECT", cargoName, dump ? Math.Max(1, obj.Value<int?>("Count") ?? 1) : 1);
            }

            // The ship is destroyed (Died), then comes back (Resurrect). Live only.
            if (!backfill && evt == "Died")
            {
                string killer = obj.Value<string>("KillerName_Localised") ?? obj.Value<string>("KillerName") ?? obj["Killers"]?.First?.Value<string>("Name_Localised") ?? obj["Killers"]?.First?.Value<string>("Name") ?? "";
                if (killer.StartsWith("$")) killer = "";   // an unresolved internal name
                Log.Write($"Ship destroyed: '{_shipLabel}' killed by '{killer}'");
                ShipLostChanged?.Invoke("DESTROYED", _shipLabel, killer.Length > 0 ? "KILLED BY  " + killer : "");
            }
            if (!backfill && evt == "Resurrect")
            {
                string option = obj.Value<string>("Option") ?? "";
                long cost = obj.Value<long?>("Cost") ?? 0;
                bool bankrupt = obj.Value<bool?>("Bankrupt") ?? false;
                string info = bankrupt ? "BANKRUPT  -  REBUY WAIVED" : cost > 0 ? (option.Equals("rebuy", StringComparison.OrdinalIgnoreCase) ? "REBUY PAID  " : option.ToUpperInvariant() + "  ") + cost.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " CR" : option.Length > 0 ? option.ToUpperInvariant() : "";
                Log.Write($"Ship restored: '{_shipLabel}' option '{option}' cost {cost}");
                ShipLostChanged?.Invoke("RESTORED", _shipLabel, info);
            }

            // EDSM upload — live events only. Backfill/replay lines are excluded: EDSM already
            // has that same historical data from the first time it was played live, so
            // forwarding hundreds of replayed lines on every app restart would just hammer EDSM
            // for no benefit. No-ops entirely unless the user has opted in via Settings.
            if (!backfill) EdsmService.SubmitJournalEventFireAndForget(evt, line, _gameVersion, _gameBuild, CurrentShipId);

            // Raw-material stock for System Scan's "hide full materials" filter. Live only —
            // MaterialInventory.BuildAsync replays history at startup.
            if (!backfill) MaterialInventory.Apply(evt, obj);
            if (!backfill) ShipEvents.ObserveJournal(evt, obj);
            NoteVisit(evt, obj);

            // Moments that rearrange the HUD flags by themselves (see the context check in ReadStatus); the journal line can arrive before or after the Status.json change.
            if (!backfill && evt is "Disembark" or "Embark" or "LaunchSRV" or "DockSRV" or "LaunchFighter" or "DockFighter" or "VehicleSwitch" or "SupercruiseEntry" or "SupercruiseExit" or "FSDJump" or "StartJump" or "LoadGame" or "Resurrect")
                StartHudQuiet(evt);

            if (!backfill && evt == "SupercruiseEntry") { Log.Write("Supercruise entered"); SupercruiseEntered?.Invoke(); }
            if (!backfill && evt is "SupercruiseEntry" or "StartJump" or "FSDJump" or "LoadGame") _cooldownAtBody = false;
            if (!backfill && evt == "StartJump") _cooldownAfterJump = string.Equals(obj.Value<string>("JumpType"), "Hyperspace", StringComparison.OrdinalIgnoreCase);
            if (!backfill && evt == "StartJump" && string.Equals(obj.Value<string>("JumpType"), "Hyperspace", StringComparison.OrdinalIgnoreCase)) { _jumpStarSystem = obj.Value<string>("StarSystem") ?? ""; _jumpStarClass = obj.Value<string>("StarClass") ?? ""; }
            if (!backfill && evt is "SupercruiseEntry" or "SupercruiseExit" or "LoadGame") _cooldownAfterJump = false;
            // Dropping out of supercruise at a planet or moon: the FSD cooling down and ready again are not worth an animation there.
            if (!backfill && evt == "SupercruiseExit") _cooldownAtBody = string.Equals(obj.Value<string>("BodyType"), "Planet", StringComparison.OrdinalIgnoreCase);
            if (!backfill && evt == "SupercruiseExit") { Log.Write("Supercruise exited"); SupercruiseExited?.Invoke(); }
            if (!backfill && evt == "JetConeBoost")
            {
                double boost = obj.Value<double?>("BoostValue") ?? 0;
                if (boost > 1)
                {
                    Log.Write($"Supercharged x{boost:0.#}");
                    Supercharged?.Invoke(boost >= 2 ? "NEUTRON" : "WHITE DWARF", boost);   // neutron stars give x4, white dwarfs x1.5
                }
            }
            if (!backfill && evt == "LaunchFighter")
            {
                bool you = obj.Value<bool?>("PlayerControlled") ?? false;   // false = a crew member flies it
                Log.Write($"Fighter launched ({(you ? "player" : "crew")} controlled)");
                FighterLaunched?.Invoke(you);
            }
            if (!backfill && evt == "DockFighter") { Log.Write("Fighter recovered"); FighterRecovered?.Invoke(); }
            if (!backfill && evt is "FighterDestroyed" or "FighterRebuilt") { Log.Write(evt == "FighterRebuilt" ? "Fighter rebuilt" : "Fighter destroyed"); FighterLost?.Invoke(evt == "FighterRebuilt"); }

            // Docking requests: the station's answer (the journal's DockingRequested / DockingGranted / DockingDenied) as (station, "REQUESTED" / "GRANTED|pad" / "DENIED|reason").
            // The full system scan is done: the journal's FSSAllBodiesFound (system name and body count). Live only.
            if (!backfill && evt == "FSSAllBodiesFound")
            {
                string fssSystem = obj.Value<string>("SystemName") ?? StarSystem ?? "";
                int fssCount = obj.Value<int?>("Count") ?? 0;
                Log.Write($"FSS complete: {fssCount} bodies in {fssSystem}");
                FssCompleted?.Invoke(fssSystem, fssCount);
            }
            // A first-ever codex discovery: the journal's CodexEntry with IsNewEntry (an entry already in the codex is logged too, without the flag). Live only.
            if (!backfill && evt == "CodexEntry" && (obj.Value<bool?>("IsNewEntry") ?? false))
            {
                string codexName = obj.Value<string>("Name_Localised") ?? obj.Value<string>("Name") ?? "";
                string codexCat = obj.Value<string>("Category_Localised") ?? "", codexSub = obj.Value<string>("SubCategory_Localised") ?? "";
                Log.Write($"New codex entry: '{codexName}' ({codexCat} / {codexSub})");
                CodexEntryFound?.Invoke(codexName, codexCat, codexSub);
            }
            // Missions accepted or completed (a mission board can add five at once): folded into one animation when they arrive within 1.2 s of each other. Live only.
            // Failed and abandoned missions carry the fine instead of a reward; a redirected one names where to go next (carried in the faction slot).
            if (!backfill && evt is "MissionAccepted" or "MissionCompleted" or "MissionFailed" or "MissionAbandoned" or "MissionRedirected")
            {
                string missionName = obj.Value<string>("LocalisedName") ?? obj.Value<string>("Name") ?? "";
                string missionKind = evt switch { "MissionCompleted" => "COMPLETED", "MissionFailed" => "FAILED", "MissionAbandoned" => "ABANDONED", "MissionRedirected" => "REDIRECTED", _ => "ACCEPTED" };
                if (evt == "MissionRedirected")
                {
                    string newStation = obj.Value<string>("NewDestinationStation") ?? "", newSystem = obj.Value<string>("NewDestinationSystem") ?? "";
                    QueueMission(missionKind, missionName, newStation + (newStation.Length > 0 && newSystem.Length > 0 ? "  (" + newSystem + ")" : newSystem), 0);
                }
                else if (evt is "MissionFailed" or "MissionAbandoned")
                    QueueMission(missionKind, missionName, "", obj.Value<long?>("Fine") ?? 0);
                else
                    QueueMission(missionKind, missionName, obj.Value<string>("Faction") ?? "", obj.Value<long?>("Reward") ?? 0);
            }

            // A planet's detailed surface scan finished: the journal's SAAScanComplete with the probes used and the efficiency target. Live only.
            if (!backfill && evt == "SAAScanComplete")
            {
                string mappedBody = obj.Value<string>("BodyName") ?? "";
                string mappedShort = GetShortBodyName(mappedBody, StarSystem ?? "");
                int probesUsed = obj.Value<int?>("ProbesUsed") ?? 0, effTarget = obj.Value<int?>("EfficiencyTarget") ?? 0;
                Log.Write($"Planet mapped: '{mappedShort}' ({probesUsed} probes, target {effTarget})");
                PlanetMapped?.Invoke(mappedShort.Length > 0 ? mappedShort : mappedBody, probesUsed, effTarget);
            }

            // Engineers. EngineerProgress at start-up lists every engineer (remembered, so later events can tell an unlock or a rank-up from a repeat); afterwards it names one engineer.
            // EngineerCraft: a blueprint applied, with the module's changed stats in Modifiers (value against the original). Animated live only.
            if (evt == "EngineerProgress")
            {
                if (obj["Engineers"] is Newtonsoft.Json.Linq.JArray engineers)
                {
                    foreach (var e in engineers)
                        if (e.Value<string>("Engineer") is { Length: > 0 } en) _engineerState[en] = (e.Value<string>("Progress") ?? "", e.Value<int?>("Rank") ?? 0);
                }
                else if (obj.Value<string>("Engineer") is { Length: > 0 } eng)
                {
                    string prog = obj.Value<string>("Progress") ?? "";
                    int rank = obj.Value<int?>("Rank") ?? 0, pct = obj.Value<int?>("RankProgress") ?? 0;
                    _engineerState.TryGetValue(eng, out var prev);
                    _engineerState[eng] = (prog, rank);
                    if (!backfill && prog == "Unlocked")
                    {
                        bool first = prev.progress != "Unlocked";
                        if (first || rank > prev.rank) EngineerEvent?.Invoke($"{(first ? "UNLOCK" : "RANKUP")}|{Clean(eng)}|{rank}|{pct}");
                    }
                }
            }
            if (!backfill && evt == "EngineerCraft")
            {
                var rows = new List<(double pct, string text)>();
                if (obj["Modifiers"] is Newtonsoft.Json.Linq.JArray mods)
                    foreach (var m in mods)
                    {
                        double? now = m.Value<double?>("Value"), was = m.Value<double?>("OriginalValue");
                        if (now == null || was == null || was == 0 || now == was) continue;
                        double change = (now.Value - was.Value) / Math.Abs(was.Value) * 100;
                        rows.Add((Math.Abs(change), $"{Clean(PrettyJournalName(m.Value<string>("Label") ?? ""))}:{(change > 0 ? "+" : "")}{change.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}:{Math.Min(1, Math.Abs(change) / 50).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}"));
                    }
                rows.Sort((x, y) => y.pct.CompareTo(x.pct));
                string effect = obj.Value<string>("ExperimentalEffect_Localised") ?? "";
                EngineerEvent?.Invoke($"CRAFT|{Clean(PrettyJournalName(obj.Value<string>("BlueprintName") ?? ""))}|{Clean(obj.Value<string>("Engineer") ?? "")}|{obj.Value<int?>("Level") ?? 0}|{Clean(effect)}|{string.Join(";", rows.Take(3).Select(r => r.text))}");
            }

            // The wing and the crew. The member list is kept from every event (backfill too) so a leave can name who was in the wing; the animation is live only.
            if (evt == "WingJoin")
            {
                _wingMembers.Clear();
                if (obj["Others"] is Newtonsoft.Json.Linq.JArray others) foreach (var o in others) { var n = Clean(o.ToString()); if (n.Length > 0) _wingMembers.Add(n); }
                if (!backfill) WingCrewEvent?.Invoke($"JOIN||{string.Join(";", _wingMembers)}");
            }
            else if (evt == "WingAdd")
            {
                string n = Clean(obj.Value<string>("Name") ?? "");
                var before = string.Join(";", _wingMembers);
                if (n.Length > 0 && !_wingMembers.Contains(n)) _wingMembers.Add(n);
                if (!backfill) WingCrewEvent?.Invoke($"ADD|{n}|{before}");
            }
            else if (evt == "WingLeave")
            {
                var left = string.Join(";", _wingMembers);
                _wingMembers.Clear();
                if (!backfill) WingCrewEvent?.Invoke($"LEAVE||{left}");
            }
            else if (!backfill && evt == "WingInvite") WingCrewEvent?.Invoke($"INVITE|{Clean(obj.Value<string>("Name") ?? "")}");
            else if (!backfill && evt == "CrewMemberJoins") WingCrewEvent?.Invoke($"CREW|{Clean(obj.Value<string>("Crew") ?? "")}");

            if (!backfill && evt == "SellOrganicData" && obj["BioData"] is Newtonsoft.Json.Linq.JArray soldBio && soldBio.Count > 0)
            {
                long bv = 0, bb = 0;
                foreach (var e in soldBio) { bv += e.Value<long?>("Value") ?? 0; bb += e.Value<long?>("Bonus") ?? 0; }
                var first = soldBio[0];
                OrganicSoldEvent?.Invoke($"{soldBio.Count}|{Clean(first.Value<string>("Species_Localised") ?? first.Value<string>("Genus_Localised") ?? "")}|{bv}|{bb}");
            }
            if (!backfill && evt == "StoredShips")
            {
                string stStation = Fd(Clean(obj.Value<string>("StationName") ?? "")), stSystem = Fd(Clean(obj.Value<string>("StarSystem") ?? ""));
                var here = (obj["ShipsHere"] as JArray)?.ToList() ?? new List<JToken>();
                var remote = (obj["ShipsRemote"] as JArray)?.OrderBy(s => s.Value<double?>("TransferPrice") ?? 0).ToList() ?? new List<JToken>();
                double fleet = here.Concat(remote).Sum(s => s.Value<double?>("Value") ?? 0);
                string ShipLabel(JToken s) => Fd(Clean(s.Value<string>("ShipType_Localised") ?? PrettyJournalName(s.Value<string>("ShipType") ?? "")));
                var rows = new List<string>();
                foreach (var s in here.Take(7)) rows.Add($"{ShipLabel(s)}~HERE~0~1~0");
                foreach (var s in remote) { if (rows.Count >= 7) break; rows.Add($"{ShipLabel(s)}~{Fd(Clean(s.Value<string>("StarSystem") ?? ""))}~{Cost(s.Value<double?>("TransferPrice") ?? 0)}~0~0"); }
                int more = Math.Max(0, here.Count + remote.Count - rows.Count);
                if (here.Count + remote.Count > 0)
                    RaiseStorage("SHIPS",$"{stStation}|{here.Count}|{remote.Count}|{Cost(fleet)}",
                        $"SHIPS|{stStation}|{stSystem}|{here.Count}|{remote.Count}|{Cost(fleet)}|{more}|{string.Join(";", rows)}");
            }
            if (!backfill && evt == "StoredModules")
            {
                string mdStation = Fd(Clean(obj.Value<string>("StationName") ?? "")), mdSystem = Fd(Clean(obj.Value<string>("StarSystem") ?? ""));
                var items = (obj["Items"] as JArray)?.ToList() ?? new List<JToken>();
                int engineered = items.Count(i => i["EngineerModifications"] != null);
                double worth = items.Sum(i => i.Value<double?>("BuyPrice") ?? 0);
                // Engineered modules first, then the dearest.
                var shown = items.OrderByDescending(i => i["EngineerModifications"] != null).ThenByDescending(i => i.Value<double?>("BuyPrice") ?? 0).Take(7).ToList();
                var rows = shown.Select(i => $"{Fd(Clean(i.Value<string>("Name_Localised") ?? PrettyJournalName((i.Value<string>("Name") ?? "").Trim('$', ';').Replace("_name", ""))))}~{Fd(Clean(i.Value<string>("StarSystem") ?? ""))}~{Cost(i.Value<double?>("TransferCost") ?? 0)}~0~{(i["EngineerModifications"] != null ? 1 : 0)}");
                if (items.Count > 0)
                    RaiseStorage("MODS",$"{mdStation}|{items.Count}|{engineered}|{Cost(worth)}",
                        $"MODS|{mdStation}|{mdSystem}|{items.Count}|{engineered}|{Cost(worth)}|{Math.Max(0, items.Count - shown.Count)}|{string.Join(";", rows)}");
            }
            if (!backfill && evt == "MarketBuy")
            {
                string buyType = (obj.Value<string>("Type") ?? "").Trim('$', ';');
                string buyName = Clean(obj.Value<string>("Type_Localised") ?? PrettyJournalName(buyType));
                long buyCount = obj.Value<long?>("Count") ?? 0, buyCost = obj.Value<long?>("TotalCost") ?? 0;
                if (buyCount > 0 && buyName.Length > 0)
                {
                    (string Name, string Type, long Count, long Cost, long Market)? waiting = null;
                    lock (_buyGate)
                    {
                        // Several purchases of the same commodity in a row (the slider, or buying in steps) are one receipt; a different commodity sends the waiting one first.
                        if (_buyCount > 0 && _buyName != buyName) waiting = TakeMarketBuyLocked();
                        if (_buyCount == 0) { _buyName = buyName; _buyType = buyType; _buyMarket = obj.Value<long?>("MarketID") ?? 0; }
                        _buyCount += buyCount; _buyCost += buyCost;
                        if (_buyTimer == null) _buyTimer = new System.Threading.Timer(_ => { (string Name, string Type, long Count, long Cost, long Market)? due; lock (_buyGate) due = TakeMarketBuyLocked(); SendMarketBuy(due); }, null, 1500, System.Threading.Timeout.Infinite);
                        else _buyTimer.Change(1500, System.Threading.Timeout.Infinite);
                    }
                    SendMarketBuy(waiting);
                }
            }
            if (!backfill && evt == "MarketSell" && (obj.Value<long?>("AvgPricePaid") ?? 0) > 0 && (obj.Value<long?>("Count") ?? 0) > 0)
            {
                string item = obj.Value<string>("Type_Localised") ?? PrettyJournalName(obj.Value<string>("Type") ?? "");
                CargoSoldEvent?.Invoke($"{Clean(item)}|{obj.Value<long?>("Count")}|{obj.Value<long?>("AvgPricePaid")}|{obj.Value<long?>("SellPrice") ?? 0}");
            }
            if (!backfill && evt == "CommitCrime" && (DateTime.UtcNow - _lastCrimeAlert).TotalSeconds >= 6)
            {
                long bounty = obj.Value<long?>("Bounty") ?? 0, fine = obj.Value<long?>("Fine") ?? 0;
                if (bounty > 0 || fine > 0)
                {
                    _lastCrimeAlert = DateTime.UtcNow;
                    CrimeEvent?.Invoke($"{(bounty > 0 ? "WANTED" : "FINE")}|{Clean(PrettyJournalName(obj.Value<string>("CrimeType") ?? ""))}|{Clean(obj.Value<string>("Faction") ?? "")}|{(bounty > 0 ? bounty : fine)}");
                }
            }
            if (!backfill && (evt == "PayFines" || evt == "PayBounties") && (obj.Value<long?>("Amount") ?? 0) > 0)
                CrimeEvent?.Invoke($"PAID|{(evt == "PayFines" ? "FINES CLEARED" : "BOUNTIES CLEARED")}|{Clean(obj.Value<string>("Faction") ?? "")}|{obj.Value<long?>("Amount")}|{(evt == "PayFines" ? "FINES PAID" : "BOUNTIES PAID")}");
            // From the SRV or on foot the Detailed Surface Scanner can't be used: a SAASignalsFound then is the game re-sending a body's signals as the ship is recalled, not a new find.
            if (!backfill && !(evt == "SAASignalsFound" && _awayFromShip) && (evt == "FSSBodySignals" || evt == "SAASignalsFound") && obj["Signals"] is Newtonsoft.Json.Linq.JArray sigArr && sigArr.Count > 0)
            {
                var parts = new List<string>();
                foreach (var s in sigArr)
                {
                    int cnt = s.Value<int?>("Count") ?? 0;
                    string type = Clean(s.Value<string>("Type_Localised") ?? PrettyJournalName((s.Value<string>("Type") ?? "").Trim('$', ';')));
                    if (cnt > 0 && type.Length > 0) parts.Add($"{type}:{cnt}");
                }
                string sigBody = obj.Value<string>("BodyName") ?? "";
                string sigShort = GetShortBodyName(sigBody, StarSystem ?? "");
                string sigKey = $"{StarSystem}|{sigBody}|{string.Join(";", parts)}";
                if (parts.Count > 0 && _signalsShown.Add(sigKey))
                {
                    if (_signalsShown.Count > 300) { _signalsShown.Clear(); _signalsShown.Add(sigKey); }
                    BodySignalsEvent?.Invoke($"{Clean(sigShort.Length > 0 ? sigShort : sigBody)}|{string.Join(";", parts)}");
                }
            }
            if (!backfill && evt == "FSSDiscoveryScan") _lastHonk = DateTime.UtcNow;
            if (!backfill && evt == "FSSDiscoveryScan" && (obj.Value<int?>("BodyCount") ?? 0) > 0)
                DiscoveryScanEvent?.Invoke($"{obj.Value<int?>("BodyCount")}|{Clean(obj.Value<string>("SystemName") ?? StarSystem ?? "")}");
            if (!backfill && evt == "ProspectedAsteroid" && (DateTime.UtcNow - _lastProspectAlert).TotalSeconds >= 4 && obj["Materials"] is Newtonsoft.Json.Linq.JArray prospMats)
            {
                _lastProspectAlert = DateTime.UtcNow;
                string content = obj.Value<string>("Content_Localised") ?? obj.Value<string>("Content") ?? "";
                string grade = content.Contains("High", StringComparison.OrdinalIgnoreCase) ? "HIGH" : content.Contains("Medium", StringComparison.OrdinalIgnoreCase) ? "MEDIUM" : content.Contains("Low", StringComparison.OrdinalIgnoreCase) ? "LOW" : "";
                var mats = new List<string>();
                foreach (var m in prospMats)
                {
                    double pct = m.Value<double?>("Proportion") ?? 0;
                    string mn = Clean(m.Value<string>("Name_Localised") ?? PrettyJournalName((m.Value<string>("Name") ?? "").Trim('$', ';')));
                    if (pct > 0 && mn.Length > 0) mats.Add($"{mn}:{pct.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}");
                }
                MiningEvent?.Invoke($"PROSPECT|{grade}|{string.Join(";", mats)}");
            }
            // The ship dismissed from, or recalled to, an SRV: the journal reuses Liftoff / Touchdown with PlayerControlled false (not a taxi, not a crew member flying).
            if (evt == "ShieldState" && obj["ShieldsUp"] != null) _shipShieldsUp = obj.Value<bool>("ShieldsUp");
            if (!backfill && (evt == "Liftoff" || evt == "Touchdown") && obj.Value<bool?>("PlayerControlled") == false && obj.Value<bool?>("Taxi") != true && obj.Value<bool?>("Multicrew") != true)
            {
                // The recall normally announced itself when the gear went down; the Touchdown only plays it if that was missed.
                if (evt == "Touchdown") { if ((DateTime.UtcNow - _recallAnnouncedAt).TotalSeconds > 120) { _recallAnnouncedAt = DateTime.UtcNow; ShipCallEvent?.Invoke("RECALL"); } }
                if (evt == "Touchdown") ShipLandedEvent?.Invoke(_shipShieldsUp ? "ON" : "OFF");
                else ShipCallEvent?.Invoke("DISMISS");
            }
            if (!backfill && evt == "SearchAndRescue" && (obj.Value<int?>("Count") ?? 0) > 0)
            {
                // Occupied escape pods are the rescue; black boxes, wreckage, personal effects and empty pods are recovered goods.
                string sarName = obj.Value<string>("Name") ?? "";
                string sarItem = Clean(obj.Value<string>("Name_Localised") ?? PrettyJournalName(sarName.Trim('$', ';')));
                bool sarPod = sarName.Contains("occupied", StringComparison.OrdinalIgnoreCase) || sarItem.Contains("Occupied", StringComparison.OrdinalIgnoreCase);
                SearchRescueEvent?.Invoke($"{(sarPod ? "RESCUE" : "RECOVER")}|{obj.Value<int?>("Count")}|{sarItem}|{obj.Value<long?>("Reward") ?? 0}");
            }
            if (!backfill && evt == "RedeemVoucher" && (obj.Value<long?>("Amount") ?? 0) > 0)
            {
                var vFactions = new List<string>();
                if (obj["Factions"] is Newtonsoft.Json.Linq.JArray vArr)
                    foreach (var vf in vArr) { string vn = Clean(vf.Value<string>("Faction") ?? ""); if (vn.Length > 0 && !vFactions.Contains(vn)) vFactions.Add(vn); }
                VoucherEvent?.Invoke($"{obj.Value<string>("Type") ?? ""}|{obj.Value<long?>("Amount")}|{string.Join(";", vFactions)}");
            }
            if (!backfill && evt == "NavBeaconScan" && (obj.Value<int?>("NumBodies") ?? 0) > 0)
                NavBeaconEvent?.Invoke($"{obj.Value<int?>("NumBodies")}|{Clean(StarSystem ?? "")}");
            if (!backfill && evt == "USSDrop")
            {
                int th = obj.Value<int?>("USSThreat") ?? 0;
                SignalSourceEvent?.Invoke($"USS|{Clean(obj.Value<string>("USSType_Localised") ?? "Signal source")}|{(th > 0 ? "THREAT LEVEL " + th : "")}|0|{th}");
            }
            if (!backfill && evt == "FSSSignalDiscovered")
            {
                // A honk or an FSS sweep reports every signal in the system at once, stations and fleet carriers included: keep the interesting kinds, gather them for a couple of seconds, announce the best one.
                string sType = obj.Value<string>("SignalType") ?? "";
                string sName = Clean(obj.Value<string>("SignalName_Localised") ?? obj.Value<string>("USSType_Localised") ?? "");
                string kind = sType switch { "USS" => "USS", "ResourceExtraction" => "RES", "Combat" => "CZ", "NavBeacon" => "NAV", "Generic" => sName.Contains("Pirate", StringComparison.OrdinalIgnoreCase) ? "PIRATE" : "OTHER", _ => "" };
                string sKey = $"{obj.Value<long?>("SystemAddress")}|{obj.Value<string>("SignalName")}|{obj.Value<string>("USSType")}|{obj.Value<string>("SpawningFaction")}|{obj.Value<int?>("ThreatLevel")}";
                if (kind.Length > 0 && sName.Length > 0 && _signalsAnnounced.Add(sKey))
                {
                    if (_signalsAnnounced.Count > 500) { _signalsAnnounced.Clear(); _signalsAnnounced.Add(sKey); }
                    string detailText = "";
                    int br = sName.IndexOf('[');
                    if (br > 0 && sName.EndsWith(']')) { detailText = sName[(br + 1)..^1]; sName = sName[..br].Trim(); }
                    else if (kind == "USS") { detailText = Clean(obj.Value<string>("USSType_Localised") ?? ""); sName = "Unidentified signal source"; }
                    int th2 = obj.Value<int?>("ThreatLevel") ?? 0;
                    bool first;
                    lock (_signalBatch) { first = _signalBatch.Count == 0; _signalBatch.Add((kind, sName, detailText, th2)); }
                    if (first)
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(2500);
                            (string kind, string name, string detail, int threat)[] got;
                            lock (_signalBatch) { got = _signalBatch.ToArray(); _signalBatch.Clear(); }
                            string[] order = { "USS", "RES", "PIRATE", "CZ", "NAV", "OTHER" };
                            var best = got.OrderBy(g => Array.IndexOf(order, g.kind)).First();
                            SignalSourceEvent?.Invoke($"{best.kind}|{best.name}|{best.detail}|{got.Length - 1}|{best.threat}");
                        });
                }
            }
            if (!backfill && evt == "AsteroidCracked") MiningEvent?.Invoke("CRACKED|");
            if (!backfill && evt == "MiningRefined")
            {
                string refined = Clean(obj.Value<string>("Type_Localised") ?? PrettyJournalName((obj.Value<string>("Type") ?? "").Trim('$', ';')));
                var nowR = DateTime.UtcNow;
                // One tonne per event: count a run of the same mineral (a pause of a minute starts a new run) so the plate says how many came in.
                _refineCount = (refined == _refineItem && (nowR - _lastRefine).TotalSeconds < 60) ? _refineCount + 1 : 1;
                _refineItem = refined; _lastRefine = nowR;
                if (refined.Length > 0) MiningEvent?.Invoke($"REFINED|{refined}|{_refineCount}");
            }
            if (!backfill && (evt == "ModuleBuy" || evt == "ModuleSell" || evt == "ModuleSellRemote" || evt == "ModuleStore" || evt == "ModuleRetrieve" || evt == "MassModuleStore")
                && (DateTime.UtcNow - _lastModuleAlert).TotalSeconds >= 2.5)
            {
                // One tile per module, at most one every couple of seconds so a run of outfitting changes does not queue a dozen of them.
                string ModItem(string localised, string raw) => Clean(!string.IsNullOrEmpty(obj.Value<string>(localised)) ? obj.Value<string>(localised)! : PrettyJournalName((obj.Value<string>(raw) ?? "").Trim('$', ';').Replace("_name", "")));
                string slot = ModuleSlot(obj.Value<string>("Slot") ?? "");
                string engineered = !string.IsNullOrEmpty(obj.Value<string>("EngineerModifications")) ? $"ENGINEERED{(obj.Value<int?>("Level") is int lv and > 0 ? " - GRADE " + lv : "")}" : "";
                string modDetail = "";
                switch (evt)
                {
                    case "ModuleBuy":
                        long price = obj.Value<long?>("BuyPrice") ?? 0;
                        modDetail = $"BUY|{ModItem("BuyItem_Localised", "BuyItem")}|{slot}{(price > 0 ? " - -" + price.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " CR" : "")}";
                        break;
                    case "ModuleSell": case "ModuleSellRemote":
                        long sold = obj.Value<long?>("SellPrice") ?? 0;
                        modDetail = $"SELL|{ModItem("SellItem_Localised", "SellItem")}|{(sold > 0 ? "+" + sold.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " CR" : slot)}";
                        break;
                    case "ModuleStore": modDetail = $"STORE|{ModItem("StoredItem_Localised", "StoredItem")}|{(engineered.Length > 0 ? engineered : slot)}"; break;
                    case "ModuleRetrieve": modDetail = $"GET|{ModItem("RetrievedItem_Localised", "RetrievedItem")}|{(engineered.Length > 0 ? engineered : slot)}"; break;
                    default:
                        int n = obj["Items"] is Newtonsoft.Json.Linq.JArray mItems ? mItems.Count : 0;
                        if (n > 0) modDetail = $"MASS|{n} modules|{Clean(obj.Value<string>("Ship") is string ms ? PrettyJournalName(ms) : "")}";
                        break;
                }
                if (modDetail.Length > 0) { _lastModuleAlert = DateTime.UtcNow; ModuleEvent?.Invoke(modDetail); }
            }
            if (!backfill && (evt == "RefuelAll" || evt == "RefuelPartial" || evt == "RepairAll" || evt == "Repair" || evt == "BuyAmmo" || evt == "RestockVehicle" || evt == "BuyDrones"))
            {
                long svcCost = obj.Value<long?>("Cost") ?? obj.Value<long?>("TotalCost") ?? 0;
                switch (evt)
                {
                    case "RefuelAll": case "RefuelPartial":
                        AddService('f', "REFUEL", "", svcCost, obj.Value<double?>("Amount") ?? 0);
                        break;
                    case "RepairAll": AddService('r', "REPAIRS", "ALL", svcCost); break;
                    case "Repair":
                        string repItem = Clean(PrettyJournalName((obj.Value<string>("Item") ?? "").Trim('$', ';').Replace("_name", "")));
                        AddService('r', "REPAIRS", repItem.Length > 0 ? repItem : "ITEM", svcCost);
                        break;
                    case "BuyAmmo": AddService('a', "REARM", "AMMO", svcCost); break;
                    case "BuyDrones": AddService('a', "DRONES", "x" + (obj.Value<int?>("Count") ?? 0), svcCost); break;
                    default:
                        string veh = (obj.Value<string>("Type") ?? "").Trim();
                        veh = string.Equals(veh, "testbuggy", StringComparison.OrdinalIgnoreCase) ? "SCARAB" : Clean(PrettyJournalName(veh));
                        AddService('a', "RESTOCK", veh.Length > 0 ? veh : "VEHICLE", svcCost);
                        break;
                }
            }
            if (!backfill && evt == "Synthesis")
            {
                string recipe = Clean(obj.Value<string>("Name") ?? "");
                if (recipe.Length > 0)
                {
                    int synthGrade = recipe.EndsWith("Premium", StringComparison.OrdinalIgnoreCase) ? 3 : recipe.EndsWith("Standard", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                    var synthMats = obj["Materials"] is Newtonsoft.Json.Linq.JArray sm
                        ? string.Join(";", sm.Select(m => $"{Clean(PrettyJournalName(m.Value<string>("Name") ?? ""))}:{m.Value<int?>("Count") ?? 1}").Where(s => !s.StartsWith(":")))
                        : "";
                    SynthesisEvent?.Invoke($"{recipe}|{synthGrade}|{synthMats}");
                }
            }
            if (evt == "CommunityGoal" && obj["CurrentGoals"] is Newtonsoft.Json.Linq.JArray goals)
            {
                foreach (var cg in goals)
                {
                    int cgid = cg.Value<int?>("CGID") ?? 0;
                    string tierText = cg.Value<string>("TierReached") ?? "";
                    int tierNow = int.TryParse(new string(tierText.Where(char.IsDigit).ToArray()), out int tn) ? tn : 0;
                    bool known = _goalTier.TryGetValue(cgid, out int tierBefore);
                    _goalTier[cgid] = Math.Max(tierNow, known ? tierBefore : 0);
                    if (!backfill && known && tierNow > tierBefore && tierNow <= 5)
                        CommunityGoalEvent?.Invoke($"TIER|{Clean(cg.Value<string>("Title") ?? "")}|{tierNow}|{cg.Value<long?>("NumContributors") ?? 0}");
                }
            }
            if (!backfill && evt == "ApproachSettlement" && obj["MarketID"] != null)
            {
                // Only places with a market (the signal sites that fire this too have their own animation); the same place is not announced again within two minutes.
                string settleName = Clean(obj.Value<string>("Name") ?? "");
                if (settleName.Length > 0 && !(settleName == _lastSettlement && (DateTime.UtcNow - _lastSettlementAt).TotalSeconds < 120))
                {
                    _lastSettlement = settleName; _lastSettlementAt = DateTime.UtcNow;
                    var have = new HashSet<string>((obj["StationServices"] as Newtonsoft.Json.Linq.JArray)?.Select(s => (string?)s ?? "") ?? Enumerable.Empty<string>());
                    var letters = new System.Text.StringBuilder();
                    foreach (var (svcName, letter) in new[] { ("commodities", 'M'), ("outfitting", 'O'), ("shipyard", 'Y'), ("engineer", 'E'), ("refuel", 'F'), ("repair", 'R'), ("rearm", 'A'), ("missions", 'P'), ("searchrescue", 'S') })
                        if (have.Contains(svcName) && letters.Length < 6) letters.Append(letter);
                    SettlementEvent?.Invoke($"{settleName}|{Clean(obj["StationFaction"]?.Value<string>("Name") ?? "")}|{Clean(obj.Value<string>("StationGovernment_Localised") ?? "")}|{Clean(obj.Value<string>("StationEconomy_Localised") ?? "")}|{Clean(obj.Value<string>("BodyName") ?? "")}|{letters}");
                }
            }
            if (!backfill && evt == "Friends")
            {
                string fWho = Clean(obj.Value<string>("Name") ?? ""), fStatus = obj.Value<string>("Status") ?? "";
                string fKind = fStatus switch { "Online" => "ON", "Offline" => "OFF", "Requested" => "REQ", "Added" => "ADD", "Lost" => "LOST", "Declined" => "DECL", _ => "" };
                if (fKind.Length > 0 && fWho.Length > 0 && ContactAllowed(fKind)) ContactEvent?.Invoke($"{fKind}|CMDR {fWho}|{(fKind == "REQ" ? "AWAITING YOUR ANSWER" : "")}|");
            }
            if (!backfill && evt == "ReceiveText")
            {
                string chan = obj.Value<string>("Channel") ?? "";
                string from = Clean(obj.Value<string>("From_Localised") ?? obj.Value<string>("From") ?? "");
                string msg = Clean(obj.Value<string>("Message_Localised") ?? obj.Value<string>("Message") ?? "").Replace('|', '/');
                string mKind = chan switch { "player" or "friend" => "DM", "wing" => "WING", "squadron" => "SQ", _ => "" };
                if (mKind.Length > 0 && from.Length > 0 && msg.Length > 0 && ContactAllowed(mKind))
                    ContactEvent?.Invoke($"{mKind}|{(from.StartsWith("CMDR ", StringComparison.OrdinalIgnoreCase) ? from : "CMDR " + from)}|{(mKind == "DM" ? "DIRECT" : mKind == "WING" ? "WING" : "SQUADRON")}|{msg}");
            }
            // A ship scan builds up in stages (1 pilot, 2 health, 3 legal status and faction): play once, when it is complete, and not again for the same target within 20 seconds.
            if (!backfill && evt == "ShipTargeted" && obj.Value<bool?>("TargetLocked") == true && obj.Value<int?>("ScanStage") == 3)
            {
                string tShip = Clean(ShipDisplayName(obj)).ToUpperInvariant();
                string tPilot = Clean(obj.Value<string>("PilotName_Localised") ?? "").Trim();
                if (tPilot.StartsWith("unmanned CMDR ", StringComparison.OrdinalIgnoreCase)) tPilot = "CMDR " + tPilot.Substring("unmanned CMDR ".Length);
                tPilot = tPilot.ToUpperInvariant();
                string tKey = tShip + "|" + tPilot;
                if (tShip.Length > 0 && !(tKey == _lastTargetKey && (DateTime.UtcNow - _lastTargetAt).TotalSeconds < 20))
                {
                    _lastTargetKey = tKey; _lastTargetAt = DateTime.UtcNow;
                    var inv = System.Globalization.CultureInfo.InvariantCulture;
                    TargetEvent?.Invoke($"{(obj.Value<string>("LegalStatus") ?? "").ToUpperInvariant()}|{tShip}|{(tPilot.Length > 0 ? tPilot : "UNKNOWN PILOT")}|{Clean(obj.Value<string>("PilotRank") ?? "")}|{Clean(obj.Value<string>("Faction") ?? "")}|{(obj.Value<double?>("ShieldHealth") ?? 100).ToString("0", inv)}|{(obj.Value<double?>("HullHealth") ?? 100).ToString("0", inv)}|{obj.Value<long?>("Bounty") ?? 0}");
                }
            }
            if (evt == "ScanBaryCentre") StoreBaryCentre(obj);   // backfill too, so the star panel has the current system's shared orbits after a restart
            if (!backfill && evt == "ScanBaryCentre")
            {
                string bSys = obj.Value<string>("StarSystem") ?? "";
                string bId = (obj.Value<int?>("BodyID") ?? -1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                double bSma = obj.Value<double?>("SemiMajorAxis") ?? 0, bPer = Math.Abs(obj.Value<double?>("OrbitalPeriod") ?? 0), bEcc = obj.Value<double?>("Eccentricity") ?? 0;
                lock (_baryGate)
                {
                    // The same pair scanned again (the game repeats the line when a system is re-scanned) is not a new find.
                    string baryKey = bSys + "|" + bId;
                    if (bSys.Length > 0 && _baryShown.Add(baryKey))
                    {
                        _baryOrder.Enqueue(baryKey);
                        if (_baryOrder.Count > 500) _baryShown.Remove(_baryOrder.Dequeue());
                        if (_baryCount == 0 || bSma > _baryMaxSma) _baryMaxSma = bSma;
                        if (_baryCount == 0 || bPer > _baryMaxPeriod) _baryMaxPeriod = bPer;
                        if (_baryCount == 0) { _barySystem = bSys; _baryId = bId; _baryEcc = bEcc; _barySma = bSma; _baryPeriod = bPer; }
                        _baryCount++;
                        // Wait for the rest of a run (several pairs are written one after another), then play once.
                        if (_baryTimer == null) _baryTimer = new System.Threading.Timer(_ => FlushBarycentre(), null, 1500, System.Threading.Timeout.Infinite);
                        else _baryTimer.Change(1500, System.Threading.Timeout.Infinite);
                    }
                }
            }
            if (!backfill && evt == "MaterialDiscovered")
                _pendingDiscovery = (obj.Value<string>("Name") ?? "", obj.Value<int?>("DiscoveryNumber") ?? 0, DateTime.UtcNow);
            if (!backfill && (evt == "SwitchSuitLoadout" || evt == "CreateSuitLoadout" || evt == "DeleteSuitLoadout"))
            {
                string loName = Clean(obj.Value<string>("LoadoutName") ?? "");
                string suitName = Clean(GearName(obj.Value<string>("SuitName") ?? "", obj.Value<string>("SuitName_Localised"))).ToUpperInvariant();
                string w1 = "", w2 = "";
                if (obj["Modules"] is JArray mods)
                    foreach (var m in mods)
                    {
                        var slot = m.Value<string>("SlotName") ?? "";
                        if (!slot.Contains("Weapon")) continue;
                        var wn = Clean(m.Value<string>("ModuleName_Localised") ?? PrettyJournalName(m.Value<string>("ModuleName") ?? ""));
                        if (w1.Length == 0) w1 = wn; else if (w2.Length == 0) w2 = wn;
                    }
                int modCount = (obj["SuitMods"] as JArray)?.Count ?? 0;
                string loSub = evt == "DeleteSuitLoadout" ? suitName
                    : evt == "CreateSuitLoadout" ? suitName + (modCount > 0 ? $"  {modCount} MOD{(modCount == 1 ? "" : "S")}" : "")
                    : (w1.Length > 0 && w2.Length > 0 ? $"{w1} + {w2}".ToUpperInvariant() : suitName);
                string loKind = evt == "DeleteSuitLoadout" ? "DEL" : evt == "CreateSuitLoadout" ? "NEW" : "SW";
                SuitLoadoutEvent?.Invoke($"{loKind}|{(loName.Length > 0 ? loName : suitName)}|{loSub}|{(loKind == "DEL" ? "" : w1)}|{(loKind == "DEL" ? "" : w2)}");
            }
            if (!backfill && evt == "UseConsumable")
            {
                string cKey = (obj.Value<string>("Name") ?? "").ToLowerInvariant();
                string cKind = cKey == "energycell" ? "CELL" : cKey == "healthpack" ? "KIT" : "USE";
                SuitLoadoutEvent?.Invoke($"{cKind}|{Clean(obj.Value<string>("Name_Localised") ?? PrettyJournalName(cKey))}|CONSUMABLE||");
            }
            if (!backfill && evt == "LaunchDrone")
            {
                string lt = (obj.Value<string>("Type") ?? "").Trim();
                string ltName = (lt.ToLowerInvariant() switch { "hatchbreaker" => "Hatch Breaker", "fueltransfer" => "Fuel Transfer", "" => "", _ => PrettyJournalName(lt) }).ToUpperInvariant();
                // Several launched in a quick run (mining) are one moment: the same type again within 3 seconds is ignored.
                if (ltName.Length > 0 && !(ltName == _lastLimpetType && (DateTime.UtcNow - _lastLimpetAt).TotalSeconds < 3))
                {
                    _lastLimpetType = ltName; _lastLimpetAt = DateTime.UtcNow;
                    string ltSub = ltName switch { "REPAIR" => "HULL REPAIR UNDER WAY", "COLLECTION" => "COLLECTING CARGO", "PROSPECTOR" => "SCANNING THE ROCK", "HATCH BREAKER" => "CARGO HATCH TARGETED", "FUEL TRANSFER" => "TRANSFERRING FUEL", "DECONTAMINATION" => "CLEANING THE HULL", "RESEARCH" => "GATHERING DATA", "RECON" => "SCOUTING AHEAD", _ => "" };
                    LimpetEvent?.Invoke($"L|{Clean(ltName)}|{Clean(ltName)} LIMPET|{ltSub}|0");
                }
            }
            if (!backfill && evt == "RepairDrone")
            {
                double hullFixed = obj.Value<double?>("HullRepaired") ?? 0, cockpitFixed = obj.Value<double?>("CockpitRepaired") ?? 0;
                var lic = System.Globalization.CultureInfo.InvariantCulture;
                string rSub = hullFixed > 0 ? $"HULL +{hullFixed.ToString("0", lic)}" + (cockpitFixed > 0 ? $"  COCKPIT +{cockpitFixed.ToString("0.0", lic)}" : "") : (cockpitFixed > 0 ? $"COCKPIT +{cockpitFixed.ToString("0.0", lic)}" : "");
                LimpetEvent?.Invoke($"R|REPAIR|REPAIR LIMPET|{rSub}|{hullFixed.ToString("0.###", lic)}");
            }
            if (!backfill && evt == "AfmuRepairs")
            {
                string afName = Clean(obj.Value<string>("Module_Localised") ?? PrettyJournalName((obj.Value<string>("Module") ?? "").Trim('$', ';'))).ToUpperInvariant();
                if (afName.Length > 0) AddAfmuRepair(afName, obj.Value<double?>("Health") ?? 1.0);
            }
            if (!backfill && evt == "DataScanned")
            {
                string dType = obj.Value<string>("Type") ?? "", dName = Clean(obj.Value<string>("Type_Localised") ?? PrettyJournalName(dType.Trim('$', ';').Replace("Datascan_", "")));
                // The same target scanned again straight away is the same moment.
                if (dName.Length > 0 && !(dName == _lastDataType && (DateTime.UtcNow - _lastDataAt).TotalSeconds < 3))
                {
                    _lastDataType = dName; _lastDataAt = DateTime.UtcNow;
                    string dKind = dType.Contains("DataPoint", StringComparison.OrdinalIgnoreCase) ? "POINT" : dType.Contains("Wreck", StringComparison.OrdinalIgnoreCase) ? "WRECK" : dType.Contains("Uplink", StringComparison.OrdinalIgnoreCase) ? "UPLINK" : "LOG";
                    string dSub = dKind switch { "POINT" => "TELEMETRY LINK ESTABLISHED", "WRECK" => "DATA RECOVERED", "UPLINK" => "UPLINK ACCESSED", _ => "DOWNLOAD COMPLETE" };
                    DataLinkEvent?.Invoke($"{dKind}|{dName}|{dSub}|");
                }
            }
            if (!backfill && evt == "DatalinkVoucher")
            {
                long reward = obj.Value<long?>("Reward") ?? 0;
                string victim = Clean(obj.Value<string>("VictimFaction") ?? ""), payee = Clean(obj.Value<string>("PayeeFaction") ?? "");
                string pair = victim.Length > 0 && payee.Length > 0 ? $"{victim} TO {payee}" : (payee.Length > 0 ? payee : "INTEL PACKAGE");
                DataLinkEvent?.Invoke($"INTEL|{pair}|{(reward > 0 ? "+" + Credits(reward) + " VOUCHER" : "VOUCHER EARNED")}|{reward}");
            }
            // Milestones: the Statistics line is the baseline (anything passed since the last one is a recap); FSDJump, Bounty and the clock move the counters between those.
            if (evt == "Statistics" && obj["Exploration"] != null)
            {
                var exp = obj["Exploration"]!; var combat = obj["Combat"]; var bank = obj["Bank_Account"];
                _msJumps = exp.Value<double?>("Total_Hyperspace_Jumps") ?? 0; _msLy = exp.Value<double?>("Total_Hyperspace_Distance") ?? 0; _msSeconds = exp.Value<double?>("Time_Played") ?? 0;
                _msBounties = combat?.Value<double?>("Bounties_Claimed") ?? 0;
                _msBaseTime = obj.Value<DateTime?>("timestamp")?.ToUniversalTime() ?? DateTime.UtcNow; _msHaveBase = true;
                var recap = new List<string>();
                foreach (var item in new[] { MsCheck(0, _msJumps), MsCheck(1, _msLy), MsCheck(2, _msSeconds / 3600.0), MsCheck(3, _msBounties), MsCheck(4, (bank?.Value<double?>("Current_Wealth") ?? 0) / 1e9) })
                    if (item != null) recap.Add(item);
                if (!backfill && recap.Count > 0) MilestoneEvent?.Invoke("RECAP|" + string.Join(";", recap.Take(3)));
            }
            else if (_msHaveBase)
            {
                if (evt == "FSDJump") { _msJumps++; _msLy += obj.Value<double?>("JumpDist") ?? 0; MsLive(!backfill, 0, _msJumps); MsLive(!backfill, 1, _msLy); }
                else if (evt == "Bounty") { _msBounties++; MsLive(!backfill, 3, _msBounties); }
                // The hours counter only needs a look now and then (a hundred-hour step): on the quieter moments, not on every journal line.
                if ((evt == "FSDJump" || evt == "Docked" || evt == "Undocked" || evt == "Touchdown" || evt == "Liftoff") && obj.Value<DateTime?>("timestamp") is DateTime tsEvt)
                    MsLive(!backfill, 2, (_msSeconds + Math.Max(0, (tsEvt.ToUniversalTime() - _msBaseTime).TotalSeconds)) / 3600.0);
            }
            if (evt == "Commander") _ranksThisLoad = false;
            if (evt == "Rank" && obj["Combat"] != null)
            {
                _sessionRanks[0] = obj.Value<int?>("Combat") ?? -1; _sessionRanks[1] = obj.Value<int?>("Trade") ?? -1;
                _sessionRanks[2] = obj.Value<int?>("Explore") ?? -1; _sessionRanks[3] = obj.Value<int?>("Exobiologist") ?? -1;
                _ranksThisLoad = true;
            }
            // Location is always written after the Rank line, so a waiting card is never held for good.
            if (!backfill && _startPending is { } start && (_ranksThisLoad || evt == "Location"))
            {
                _startPending = null;
                SessionEvent?.Invoke($"{start.Head}|{_sessionRanks[0]}|{_sessionRanks[1]}|{_sessionRanks[2]}|{_sessionRanks[3]}|{start.Group}");
            }
            if (evt == "FSDJump") { _sessionJumps++; _sessionLy += obj.Value<double?>("JumpDist") ?? 0; }
            // Flight-log tallies: each body counted once however often the game repeats its Scan.
            else if (evt == "Scan" && obj.Value<string>("BodyName") is { Length: > 0 } scBody && obj.Value<string>("ScanType") != "NavBeaconDetail" && !scBody.Contains("Belt Cluster", StringComparison.OrdinalIgnoreCase))
            {
                _sessionScanned.Add(scBody);
                if (obj.Value<bool?>("WasDiscovered") == false) _sessionFirstDisc.Add(scBody);
            }
            else if (evt == "SAAScanComplete" && obj.Value<string>("BodyName") is { Length: > 0 } mapBody) _sessionMapped.Add(mapBody);
            else if (evt == "SAASignalsFound" && obj["Signals"] is JArray geoSigs && obj.Value<string>("BodyName") is { Length: > 0 } geoBody
                     && geoSigs.Any(s => (s.Value<string>("Type") ?? "").Contains("Geological", StringComparison.OrdinalIgnoreCase))) _sessionGeoSites.Add(geoBody);
            else if (evt == "ScanOrganic" && obj.Value<string>("ScanType") == "Analyse") _sessionSpecies++;
            else if (evt == "SellOrganicData" && obj["BioData"] is JArray paidBio) { foreach (var e in paidBio) _sessionPayBio += (e.Value<long?>("Value") ?? 0) + (e.Value<long?>("Bonus") ?? 0); }
            else if (evt is "SellExplorationData" or "MultiSellExplorationData") _sessionPayExplore += obj.Value<long?>("TotalEarnings") ?? (obj.Value<long?>("BaseValue") ?? 0) + (obj.Value<long?>("Bonus") ?? 0);
            else if (evt == "Bounty") _sessionPayBounty += obj.Value<long?>("TotalReward") ?? obj.Value<long?>("Reward") ?? 0;
            else if (evt == "FactionKillBond") _sessionPayBounty += obj.Value<long?>("Reward") ?? 0;
            else if (evt == "MissionCompleted") _sessionPayMission += obj.Value<long?>("Reward") ?? 0;
            else if (evt == "MarketSell" && (obj.Value<long?>("AvgPricePaid") ?? 0) > 0) _sessionPayTrade += Math.Max(0, ((obj.Value<long?>("SellPrice") ?? 0) - (obj.Value<long?>("AvgPricePaid") ?? 0)) * (obj.Value<long?>("Count") ?? 0));
            if (evt == "LoadGame")
            {
                _sessionStart = obj.Value<DateTime?>("timestamp")?.ToUniversalTime() ?? DateTime.UtcNow;
                _sessionJumps = 0; _sessionLy = 0; _sessionSpecies = 0; _sessionFootfalls = 0;
                _sessionScanned.Clear(); _sessionFirstDisc.Clear(); _sessionMapped.Clear(); _sessionGeoSites.Clear();
                _sessionPayExplore = _sessionPayBio = _sessionPayBounty = _sessionPayTrade = _sessionPayMission = 0;
                _sessionCmdr = obj.Value<string>("Commander") ?? _sessionCmdr;
                if (!backfill)
                {
                    if (_catchUpPending is { } pend) { _catchUpPending = null; CatchUpEvent?.Invoke(pend); }
                    string sMode = (obj.Value<string>("GameMode") ?? "").ToUpperInvariant(), sGroup = Clean(obj.Value<string>("Group") ?? "").ToUpperInvariant();
                    string sShip = Clean(ShipDisplayName(obj)).ToUpperInvariant(), sIdent = Clean(ShipIdentLookup.Uncensor(_journalDir, CurrentShipId, obj.Value<string>("ShipIdent") ?? "")).ToUpperInvariant();
                    string sCmdr = Clean(obj.Value<string>("Commander") ?? "");
                    if (sCmdr.Length > 0)
                    {
                        string head = $"START|CMDR {sCmdr}|{(sShip + " " + sIdent).Trim()}{(sMode == "GROUP" && sGroup.Length > 0 ? "  " + sGroup : "")}|{sMode}|{obj.Value<long?>("Credits") ?? 0}";
                        if (_ranksThisLoad) SessionEvent?.Invoke($"{head}|{_sessionRanks[0]}|{_sessionRanks[1]}|{_sessionRanks[2]}|{_sessionRanks[3]}|{sGroup}");
                        else _startPending = (head, sGroup);
                    }
                }
            }
            if (!backfill && evt == "Shutdown" && _sessionStart > DateTime.MinValue)
            {
                var span = DateTime.UtcNow - _sessionStart;
                string dur = span.TotalHours >= 1 ? $"{(int)span.TotalHours}H {span.Minutes}M" : $"{Math.Max(1, span.Minutes)}M";
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                // After the group slot (9): jumps, light years, bodies scanned, first discoveries, planets mapped, species analysed, geo sites, first footfalls, then payouts (explore, bio, bounty, trade, missions).
                SessionEvent?.Invoke($"END|CMDR {Clean(_sessionCmdr)}|SESSION {dur}||0|{_sessionRanks[0]}|{_sessionRanks[1]}|{_sessionRanks[2]}|{_sessionRanks[3]}||{_sessionJumps}|{_sessionLy.ToString("0.#", inv)}|{_sessionScanned.Count}|{_sessionFirstDisc.Count}|{_sessionMapped.Count}|{_sessionSpecies}|{_sessionGeoSites.Count}|{_sessionFootfalls}|{_sessionPayExplore}|{_sessionPayBio}|{_sessionPayBounty}|{_sessionPayTrade}|{_sessionPayMission}");
                _sessionStart = DateTime.MinValue;
            }
            if (evt == "Powerplay" && obj["Rank"] != null) _ppRank = obj.Value<int?>("Rank") ?? _ppRank;
            if (evt == "PowerplayJoin" || evt == "PowerplayLeave") _ppRank = -1;
            if (!backfill && (evt == "PowerplayJoin" || evt == "PowerplayLeave" || evt == "PowerplayDefect" || evt == "PowerplayRank" || evt == "PowerplayMerits" || evt == "PowerplaySalary"))
            {
                string ppPower = Clean(obj.Value<string>("Power") ?? obj.Value<string>("ToPower") ?? ""), ppKind, ppChip = "", ppGain = "", ppTotal = "";
                int ppOld = _ppRank, ppNew = _ppRank;
                string Num(long n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
                switch (evt)
                {
                    case "PowerplayJoin": ppKind = "JOIN"; ppChip = "ALLEGIANCE SWORN"; break;
                    case "PowerplayLeave": ppKind = "LEAVE"; break;
                    case "PowerplayDefect":
                        ppKind = "DEFECT";
                        ppPower = $"{Clean(obj.Value<string>("FromPower") ?? "")} TO {Clean(obj.Value<string>("ToPower") ?? "")}".Trim();
                        break;
                    case "PowerplayRank":
                        ppKind = "RANK"; ppNew = obj.Value<int?>("Rank") ?? -1; _ppRank = ppNew;
                        ppChip = ppOld >= 0 && ppNew >= 0 ? $"RANK {ppOld} TO {ppNew}" : (ppNew >= 0 ? $"RANK {ppNew}" : "");
                        break;
                    case "PowerplayMerits":
                        ppKind = "MERIT";
                        long gained = obj.Value<long?>("MeritsGained") ?? 0, total = obj.Value<long?>("TotalMerits") ?? 0;
                        ppGain = Num(gained); ppTotal = Num(total);
                        ppChip = total > 0 ? $"+{ppGain} MERITS  TOTAL {ppTotal}" : $"+{ppGain} MERITS";
                        break;
                    default:
                        ppKind = "PAY";
                        ppGain = Num(obj.Value<long?>("Amount") ?? 0);
                        ppChip = $"+{ppGain} CR WEEKLY PAY";
                        break;
                }
                if (ppPower.Length > 0 || ppKind == "LEAVE") PowerplayEvent?.Invoke($"{ppKind}|{ppPower}|{ppChip}|{ppOld}|{ppNew}|{ppGain}|{ppTotal}");
            }
            if (!backfill && (evt == "InvitedToSquadron" || evt == "AppliedToSquadron" || evt == "JoinedSquadron" || evt == "SquadronCreated" || evt == "SquadronPromotion" || evt == "SquadronDemotion" || evt == "LeftSquadron" || evt == "KickedFromSquadron" || evt == "DisbandedSquadron" || evt == "WonATrophyForSquadron"))
            {
                string squad = Clean(obj.Value<string>("SquadronName") ?? ""), sqKind, sqChip = "";
                int oldRank = obj.Value<int?>("OldRank") ?? 0, newRank = obj.Value<int?>("NewRank") ?? 0;
                switch (evt)
                {
                    case "InvitedToSquadron": sqKind = "INVITE"; sqChip = "AWAITING YOUR ANSWER"; break;
                    case "AppliedToSquadron": sqKind = "APPLY"; sqChip = "AWAITING REPLY"; break;
                    case "SquadronCreated": sqKind = "CREATE"; break;
                    case "SquadronPromotion": sqKind = "PROMOTE"; sqChip = $"RANK {oldRank} TO {newRank}"; break;
                    case "SquadronDemotion": sqKind = "DEMOTE"; sqChip = $"RANK {oldRank} TO {newRank}"; break;
                    case "LeftSquadron": sqKind = "LEAVE"; break;
                    case "KickedFromSquadron": sqKind = "KICK"; break;
                    case "DisbandedSquadron": sqKind = "DISBAND"; break;
                    case "WonATrophyForSquadron": sqKind = "TROPHY"; sqChip = Clean(obj.Value<string>("Name_Localised") ?? obj.Value<string>("Name") ?? ""); break;
                    default: sqKind = "JOIN"; break;
                }
                if (squad.Length > 0) SquadronEvent?.Invoke($"{sqKind}|{squad}|{sqChip}|{oldRank}|{newRank}");
            }
            if (!backfill && (evt == "BookTaxi" || evt == "BookDropship"))
            {
                string bookSystem = Clean(obj.Value<string>("DestinationSystem") ?? ""), bookPlace = Clean(obj.Value<string>("DestinationLocation") ?? "");
                _taxiTo = bookSystem.Length > 0 ? bookSystem : bookPlace;
                _taxiName = bookPlace.Length > 0 && bookSystem.Length > 0 ? $"{bookPlace}, {bookSystem}" : _taxiTo;
                _taxiTag = evt == "BookTaxi" ? "TAXI" : "DROPSHIP";
                string fare = (obj.Value<long?>("Cost") ?? 0) > 0 ? "-" + obj.Value<long>("Cost").ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " CR" : "";
                TaxiEvent?.Invoke($"{(evt == "BookTaxi" ? "TAXI" : "DROP")}|{_taxiTo}|{_taxiName}|{fare}|{fare}|{_taxiTag}");
            }
            if (!backfill && (evt == "CancelTaxi" || evt == "CancelDropship"))
            {
                string refund = (obj.Value<long?>("Refund") ?? 0) > 0 ? "REFUND +" + obj.Value<long>("Refund").ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " CR" : "";
                string tag = evt == "CancelTaxi" ? "TAXI" : "DROPSHIP";
                TaxiEvent?.Invoke($"CANCEL|{(_taxiTag == tag ? _taxiTo : "")}|{(_taxiTag == tag ? _taxiName : "")}|{refund}|{refund}|{tag}");
            }
            if (!backfill && evt == "DropshipDeploy")
            {
                string depSystem = Clean(obj.Value<string>("StarSystem") ?? ""), depBody = Clean(obj.Value<string>("Body") ?? "");
                string where = obj.Value<bool?>("OnPlanet") == true ? "ON PLANET" : obj.Value<bool?>("OnStation") == true ? "ON STATION" : "";
                TaxiEvent?.Invoke($"DEPLOY|{depSystem}|{(depBody.Length > 0 ? depBody : depSystem)}|{where}|FARE PAID|DROPSHIP");
            }
            if (!backfill && (evt == "BuySuit" || evt == "SellSuit" || evt == "UpgradeSuit" || evt == "BuyWeapon" || evt == "SellWeapon" || evt == "UpgradeWeapon"))
            {
                bool isSuit = evt.EndsWith("Suit");
                string gearName = Clean(GearName(obj.Value<string>("Name") ?? "", obj.Value<string>("Name_Localised")));
                long gearPrice = obj.Value<long?>("Price") ?? obj.Value<long?>("Cost") ?? 0;
                if (evt.StartsWith("Upgrade"))
                {
                    int cls = obj.Value<int?>("Class") ?? 0;
                    GearEvent?.Invoke($"UP|{(isSuit ? "suit" : "gun")}|{gearName}|{(cls > 0 ? $"GRADE {cls - 1} TO {cls}" : (gearPrice > 0 ? "-" + Credits(gearPrice) : ""))}|{Math.Max(0, cls - 1)}|{cls}");
                }
                else
                {
                    bool bought = evt.StartsWith("Buy");
                    GearEvent?.Invoke($"{(bought ? "BUY" : "SELL")}|{(isSuit ? "suit" : "gun")}|{gearName}|{(gearPrice > 0 ? (bought ? "-" : "+") + Credits(gearPrice) : "")}||");
                }
            }
            if (!backfill && (evt == "SellMicroResources" || evt == "BuyMicroResources"))
            {
                bool bought = evt == "BuyMicroResources";
                int items = obj.Value<int?>("TotalCount") ?? obj.Value<int?>("Count") ?? (obj["MicroResources"] is Newtonsoft.Json.Linq.JArray mr ? mr.Sum(m => m.Value<int?>("Count") ?? 1) : 0);
                long mrPrice = obj.Value<long?>("Price") ?? 0;
                string mrName = items > 0 ? $"{items} ITEM{(items == 1 ? "" : "S")}" : Clean(obj.Value<string>("Name_Localised") ?? "ITEMS");
                GearEvent?.Invoke($"{(bought ? "BUY" : "SELL")}|box|{mrName}|{(mrPrice > 0 ? (bought ? "-" : "+") + Credits(mrPrice) : "")}||");
            }
            if (!backfill && evt == "TradeMicroResources")
            {
                int offeredCount = obj.Value<int?>("TotalCount") ?? (obj["Offered"] is Newtonsoft.Json.Linq.JArray off ? off.Sum(m => m.Value<int?>("Count") ?? 1) : 0);
                string offeredCat = obj["Offered"] is Newtonsoft.Json.Linq.JArray off2 && off2.Count > 0 ? Clean(off2[0].Value<string>("Category") ?? "") : "";
                int gotCount = obj.Value<int?>("Count") ?? 0;
                string gotCat = Clean(obj.Value<string>("Category") ?? "");
                GearEvent?.Invoke($"TRADE|box|{offeredCount} ITEM{(offeredCount == 1 ? "" : "S")} FOR {gotCount} ITEM{(gotCount == 1 ? "" : "S")}|{(offeredCat.Length > 0 && gotCat.Length > 0 ? offeredCat + " TO " + gotCat : "")}||");
            }
            if (!backfill && evt == "CommunityGoalJoin")
                CommunityGoalEvent?.Invoke($"JOIN|{Clean(obj.Value<string>("Name") ?? "")}|{Clean(obj.Value<string>("System") ?? "")}");
            if (!backfill && evt == "CommunityGoalReward")
                CommunityGoalEvent?.Invoke($"REWARD|{Clean(obj.Value<string>("Name") ?? "")}|{obj.Value<long?>("Reward") ?? 0}");
            if (!backfill && (evt == "ShipyardBuy" || evt == "ShipyardNew" || evt == "ShipyardSwap" || evt == "ShipyardTransfer"))
            {
                string yardShip = ShipName(obj.Value<string>("ShipType_Localised") ?? obj.Value<string>("ShipType") ?? "");
                if (yardShip.Length > 0)
                {
                    if (evt == "ShipyardBuy") { _lastShipBought = DateTime.UtcNow; ShipyardEvent?.Invoke($"BUY|{yardShip}|{obj.Value<long?>("ShipPrice") ?? 0}"); }
                    // ShipyardNew follows the purchase straight away: only a delivery with no purchase just before it (a redeemed or rebuilt ship) gets its own animation.
                    else if (evt == "ShipyardNew") { if ((DateTime.UtcNow - _lastShipBought).TotalSeconds > 120) ShipyardEvent?.Invoke($"NEW|{yardShip}"); }
                    else if (evt == "ShipyardSwap") ShipyardEvent?.Invoke($"SWAP|{yardShip}|{ShipName(obj.Value<string>("StoreOldShip") ?? "")}");
                    else ShipyardEvent?.Invoke($"XFER|{yardShip}|{Clean(obj.Value<string>("System") ?? "")}|{(obj.Value<double?>("Distance") ?? 0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}|{obj.Value<long?>("TransferPrice") ?? 0}|{obj.Value<int?>("TransferTime") ?? 0}");
                }
            }
            if (!backfill && evt == "SelfDestruct") SelfDestructEvent?.Invoke();
            if (!backfill && evt == "CockpitBreached") CockpitBreachedEvent?.Invoke();

            // Combat alerts. UnderAttack is written for every volley, so it plays at most once in 25 s; ShipTargetted plays on a fresh lock (scan stage 0); Scanned when another ship scans you. Live only.
            if (!backfill && evt == "UnderAttack" && (DateTime.UtcNow - _lastAttackAlert).TotalSeconds >= 25)
            {
                _lastAttackAlert = DateTime.UtcNow;
                CombatAlertEvent?.Invoke($"ATTACK|{Clean(obj.Value<string>("Target") ?? "You")}");
            }
            if (!backfill && evt == "ShipTargetted" && (obj.Value<bool?>("TargetLocked") ?? false) && (obj.Value<int?>("ScanStage") ?? 0) == 0 && (DateTime.UtcNow - _lastLockAlert).TotalSeconds >= 4)
            {
                _lastLockAlert = DateTime.UtcNow;
                string ship = obj.Value<string>("Ship_Localised") ?? System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase((obj.Value<string>("Ship") ?? "").Replace('_', ' '));
                string pilot = obj.Value<string>("PilotName_Localised") ?? "";
                string Pct(string key) => obj.Value<double?>(key) is double d ? Math.Round(d).ToString("0", System.Globalization.CultureInfo.InvariantCulture) : "";
                CombatAlertEvent?.Invoke($"LOCK|{Clean(ship)}|{Clean(pilot)}|{Clean(obj.Value<string>("PilotRank") ?? "")}|{Clean(obj.Value<string>("Faction") ?? "")}|{Clean(obj.Value<string>("LegalStatus") ?? "")}|{Pct("ShieldHealth")}|{Pct("HullHealth")}");
            }
            if (!backfill && evt == "Scanned" && (DateTime.UtcNow - _lastScanAlert).TotalSeconds >= 4)
            {
                _lastScanAlert = DateTime.UtcNow;
                CombatAlertEvent?.Invoke($"SCAN|{Clean(obj.Value<string>("ScanType") ?? "")}");
            }

            // A fleet carrier's jump: CarrierJumpRequest (destination, body and the departure time), CarrierJumpCancelled (remembering what was left on the clock) and CarrierJump (arrived). Live only.
            if (!backfill && evt == "CarrierJumpRequest")
            {
                _carrierDestination = obj.Value<string>("SystemName") ?? "";
                var dep = obj.Value<DateTime?>("DepartureTime");
                _carrierDeparture = dep?.ToUniversalTime() ?? DateTime.MinValue;
                CarrierJumpEvent?.Invoke($"SCHEDULED|{Clean(_carrierDestination)}|{Clean(obj.Value<string>("Body") ?? "")}|{(dep != null ? _carrierDeparture.ToString("o", System.Globalization.CultureInfo.InvariantCulture) : "")}");
            }
            if (!backfill && evt == "CarrierJumpCancelled")
            {
                double left = _carrierDeparture > DateTime.UtcNow ? (_carrierDeparture - DateTime.UtcNow).TotalSeconds : 898;
                CarrierJumpEvent?.Invoke($"CANCELLED|{Clean(_carrierDestination)}||{left.ToString("0", System.Globalization.CultureInfo.InvariantCulture)}");
                _carrierDeparture = DateTime.MinValue;
            }
            if (!backfill && evt == "CarrierJump")
            {
                CarrierJumpEvent?.Invoke($"ARRIVED|{Clean(obj.Value<string>("StarSystem") ?? _carrierDestination)}");
                _carrierDestination = ""; _carrierDeparture = DateTime.MinValue;
            }

            // The commander's own carrier: remember its name for the management animation (also kept during backfill).
            if ((evt == "CarrierStats" || evt == "CarrierBuy") && (obj["Name"] != null || obj["Callsign"] != null))
            {
                string cn = Clean(obj.Value<string>("Name") ?? ""), cs = Clean(obj.Value<string>("Callsign") ?? "");
                if (cn.Length > 0 || cs.Length > 0) _myCarrier = (cn + " " + cs).Trim();
            }
            if (!backfill && (evt == "CarrierDepositFuel" || evt == "CarrierCrewServices" || evt == "CarrierBankTransfer" || evt == "CarrierTradeOrder" || evt == "CarrierDockingPermission" || evt == "CarrierDecommission" || evt == "CarrierCancelDecommission"))
            {
                string cName = _myCarrier.Length > 0 ? _myCarrier : "FLEET CARRIER";
                string Num(long n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
                string inv(double d) => d.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                switch (evt)
                {
                    case "CarrierDepositFuel":
                    {
                        long amt = obj.Value<long?>("Amount") ?? 0, total = obj.Value<long?>("Total") ?? 0;
                        double barTo = Math.Min(1.0, total / 1000.0), barFrom = Math.Max(0.0, (total - amt) / 1000.0);
                        CarrierPanelEvent?.Invoke($"FUEL|{cName}|CARRIER REFUELLED|+{Num(amt)} T TRITIUM  TOTAL {Num(total)} T|+|{amt}|T|{inv(barFrom)}|{inv(barTo)}|");
                        break;
                    }
                    case "CarrierCrewServices":
                    {
                        string op = obj.Value<string>("Operation") ?? "", role = Clean(PrettyJournalName(obj.Value<string>("CrewRole") ?? "")).ToUpperInvariant();
                        bool on = op == "Activate" || op == "Resume" || op == "Replace";
                        string title = op switch { "Activate" => "CARRIER SERVICE ON", "Deactivate" => "CARRIER SERVICE OFF", "Pause" => "CARRIER SERVICE PAUSED", "Resume" => "CARRIER SERVICE RESUMED", "Replace" => "CARRIER CREW REPLACED", _ => "CARRIER SERVICE" };
                        string crew = Clean(obj.Value<string>("CrewName") ?? "");
                        CarrierPanelEvent?.Invoke($"SVC|{cName}|{title}|{role}{(op == "Replace" && crew.Length > 0 ? " - " + crew.ToUpperInvariant() : "")}||||||{(on ? "1" : "0")}");
                        break;
                    }
                    case "CarrierBankTransfer":
                    {
                        long dep = obj.Value<long?>("Deposit") ?? 0, wd = obj.Value<long?>("Withdraw") ?? 0, bal = obj.Value<long?>("CarrierBalance") ?? 0;
                        bool deposit = dep > 0; long amt = deposit ? dep : wd;
                        CarrierPanelEvent?.Invoke($"BANK|{cName}|CARRIER BANK|{(deposit ? "DEPOSIT" : "WITHDRAWAL")} {Num(amt)} CR{(bal > 0 ? "  BALANCE " + Num(bal) : "")}|{(deposit ? "+" : "-")}|{amt}| CR||||");
                        break;
                    }
                    case "CarrierTradeOrder":
                    {
                        string com = Clean(obj.Value<string>("Commodity_Localised") ?? PrettyJournalName(obj.Value<string>("Commodity") ?? "")).ToUpperInvariant();
                        long buy = obj.Value<long?>("PurchaseOrder") ?? 0, sell = obj.Value<long?>("SaleOrder") ?? 0;
                        bool cancel = obj.Value<bool?>("CancelTrade") == true;
                        string verb = cancel ? "CANCELLED" : buy > 0 ? "BUYING" : sell > 0 ? "SELLING" : "ORDER";
                        long qty = buy > 0 ? buy : sell;
                        CarrierPanelEvent?.Invoke($"TRADE|{cName}|CARRIER TRADE ORDER|{verb} {com}{(qty > 0 && !cancel ? " " + Num(qty) + " T" : "")}|{verb} {com} |{(qty > 0 && !cancel ? qty.ToString() : "")}| T|||");
                        break;
                    }
                    case "CarrierDockingPermission":
                    {
                        string who = (obj.Value<string>("DockingAccess") ?? "").ToLowerInvariant() switch { "all" => "EVERYONE", "none" => "NO ONE", "friends" => "FRIENDS", "squadron" => "SQUADRON", "squadronfriends" => "FRIENDS + SQUADRON", _ => "" };
                        if (who.Length > 0) CarrierPanelEvent?.Invoke($"DOCK|{cName}|DOCKING ACCESS|{who}{(obj.Value<bool?>("AllowNotorious") == true ? "  NOTORIOUS OK" : "")}|{who}||||||");
                        break;
                    }
                    case "CarrierDecommission":
                    {
                        long scrap = obj.Value<long?>("ScrapTime") ?? 0;
                        string left = "SCRAP SCHEDULED";
                        if (scrap > 0)
                        {
                            double days = (DateTimeOffset.FromUnixTimeSeconds(scrap) - DateTimeOffset.UtcNow).TotalDays;
                            if (days > 0) left = days >= 1 ? $"SCRAP IN {Math.Ceiling(days):0} DAYS" : "SCRAP IN UNDER A DAY";
                        }
                        CarrierPanelEvent?.Invoke($"DECOM|{cName}|CARRIER DECOMMISSION|{left}|{left}||||||");
                        break;
                    }
                    default:
                        CarrierPanelEvent?.Invoke($"CANCEL|{cName}|DECOMMISSION CANCELLED|CARRIER KEPT||||||||");
                        break;
                }
            }

            // A technology broker unlocked modules: ItemsUnlocked names them, Materials / Commodities are what was paid. Live only.
            if (!backfill && evt == "TechnologyBroker")
            {
                var names = new List<string>();
                if (obj["ItemsUnlocked"] is Newtonsoft.Json.Linq.JArray unlocked)
                    foreach (var it in unlocked)
                    {
                        string nm = Clean(it.Value<string>("Name_Localised") ?? PrettyJournalName(it.Value<string>("Name") ?? ""));
                        if (nm.Length > 0) names.Add(nm);
                    }
                int spent = 0;
                foreach (var key in new[] { "Materials", "Commodities" })
                    if (obj[key] is Newtonsoft.Json.Linq.JArray paid) foreach (var m in paid) spent += m.Value<int?>("Count") ?? 0;
                if (names.Count > 0)
                    TechBrokerEvent?.Invoke($"{((obj.Value<string>("BrokerType") ?? "").StartsWith("G", StringComparison.OrdinalIgnoreCase) ? "GUARDIAN" : "HUMAN")}|{spent}|{string.Join(";", names)}");
            }

            // An interdiction ended: EscapeInterdiction (the player got away) or Interdicted (Submitted says whether the player gave in or was pulled out). Live only.
            if (!backfill && evt is "EscapeInterdiction" or "Interdicted")
            {
                string who = obj.Value<string>("Interdictor_Localised") ?? obj.Value<string>("Interdictor") ?? "";
                if (who.StartsWith("$")) who = "";
                string kind = evt == "EscapeInterdiction" ? "EVADED" : obj.Value<bool?>("Submitted") == true ? "SUBMITTED" : "PULLED";
                InterdictionEnded?.Invoke(kind, who);
            }

            // A bounty or combat bond paid: Bounty carries the target ship, its faction and the reward (TotalReward, or Reward in older journals); FactionKillBond the victim and awarding factions. Live only.
            if (!backfill && evt is "Bounty" or "FactionKillBond")
            {
                bool isBond = evt == "FactionKillBond";
                long payout = isBond ? obj.Value<long?>("Reward") ?? 0 : obj.Value<long?>("TotalReward") ?? obj.Value<long?>("Reward") ?? 0;
                string victimFaction = obj.Value<string>("VictimFaction_Localised") ?? obj.Value<string>("VictimFaction") ?? "";
                string target = isBond ? "" : obj.Value<string>("Target_Localised") ?? System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase((obj.Value<string>("Target") ?? "").Replace('_', ' '));
                if (payout > 0) QueueBounty(isBond ? "BOND" : "BOUNTY", target, victimFaction, obj.Value<string>("AwardingFaction") ?? "", payout);
            }

            // Exploration data cashed in: SellExplorationData lists the systems sold, MultiSellExplorationData the discovered ones with their body counts. Live only.
            if (!backfill && evt is "SellExplorationData" or "MultiSellExplorationData")
            {
                int sold = (obj["Systems"] as Newtonsoft.Json.Linq.JArray)?.Count ?? (obj["Discovered"] as Newtonsoft.Json.Linq.JArray)?.Count ?? 0;
                long baseValue = obj.Value<long?>("BaseValue") ?? 0, bonus = obj.Value<long?>("Bonus") ?? 0, earned = obj.Value<long?>("TotalEarnings") ?? baseValue + bonus;
                if (earned > 0)
                {
                    Log.Write($"Exploration data sold: {sold} systems, base {baseValue}, bonus {bonus}, total {earned}");
                    ExplorationSold?.Invoke(Math.Max(1, sold), baseValue, bonus, earned);
                }
            }

            // A promotion: the journal's Promotion carries the category that went up with its new rank number (the ranks listed at start-up come as Rank, never as Promotion). Live only.
            if (!backfill && evt == "Promotion")
            {
                foreach (var cat in new[] { "Combat", "Trade", "Explore", "Soldier", "Exobiologist", "CQC", "Federation", "Empire" })
                    if (obj.Value<int?>(cat) is int rankNo)
                    {
                        Log.Write($"Promotion: {cat} rank {rankNo}");
                        RankedUp?.Invoke(cat, rankNo);
                    }
            }
            // A material picked up (MaterialCollected: surface deposits and canisters). The stock already includes it (MaterialInventory.Apply ran above). Pickups of the same material
            // within 2 s only count up the animation already playing. Live only.
            if (!backfill && evt == "MaterialCollected")
            {
                string matCat = obj.Value<string>("Category") ?? "", matKey = obj.Value<string>("Name") ?? "", matLoc = obj.Value<string>("Name_Localised") ?? "";
                int matCount = Math.Max(1, obj.Value<int?>("Count") ?? 1);
                string matName = matLoc.Length > 0 ? matLoc : System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(matKey.Replace('_', ' '));
                bool raw = matCat.Equals("Raw", StringComparison.OrdinalIgnoreCase);
                int stock = raw ? (MaterialInventory.Count(matKey) ?? -1) : -1, cap = raw ? (MaterialInventory.Cap(matKey) ?? -1) : -1;
                if (!MaterialPickupState.Add(matKey, matCount, stock, cap))
                {
                    Log.Write($"Material collected: {matName} x{matCount} ({matCat}, stock {stock}/{cap})");
                    // A first-ever find (MaterialDiscovered, written just before this line) plays the discovery card in place of the pickup tile.
                    if (_pendingDiscovery is { } disc && string.Equals(disc.Key, matKey, StringComparison.OrdinalIgnoreCase) && (DateTime.UtcNow - disc.At).TotalSeconds < 10)
                    {
                        _pendingDiscovery = null;
                        MaterialDiscoveredEvent?.Invoke($"{Clean(matName)}|{matCat}|{matKey}|{disc.Number}");
                    }
                    else MaterialPicked?.Invoke(matName, matCat, matKey, matCount, stock, cap);
                }
            }
            // The ship deploys or recovers its SRV (LaunchSRV / DockSRV), with the SRV's name.
            if (!backfill && evt is "LaunchSRV" or "DockSRV")
            {
                bool launched = evt == "LaunchSRV";
                string srvName = obj.Value<string>("SRVType_Localised") ?? "SRV";
                Log.Write(launched ? $"SRV deployed: {srvName}" : $"SRV recovered: {srvName}");
                SrvChanged?.Invoke(srvName, launched);
            }
            if (!backfill && evt == "Undocked") _lastUndockedAt = DateTime.UtcNow;
            if (!backfill && evt is "DockingRequested" or "DockingGranted" or "DockingDenied" or "Undocked")
            {
                string station = obj.Value<string>("StationName_Localised") ?? obj.Value<string>("StationName") ?? "";
                string stage = evt switch
                {
                    "DockingGranted" => "GRANTED|" + (obj.Value<int?>("LandingPad")?.ToString() ?? "?"),
                    "DockingDenied"  => "DENIED|" + DockingDeniedText(obj.Value<string>("Reason") ?? ""),
                    "Undocked"       => "UNDOCKED",
                    _                => "REQUESTED"
                };
                Log.Write($"Docking: {stage} at {station}");
                DockingResponse?.Invoke(station, stage);
            }

            // The Embark animation, with the vehicle boarded (the full event is logged once so the Nomad's wording can be checked).
            if (!backfill && evt == "Embark")
            {
                string boarded = obj.Value<bool?>("Nomad") == true ? "NOMAD" : obj.Value<bool?>("SRV") == true ? "SRV" : obj.Value<bool?>("Taxi") == true ? "TAXI" : "SHIP";
                Log.Write($"Embark to {boarded}: {obj.ToString(Newtonsoft.Json.Formatting.None)}");
                if (boarded == "NOMAD") NomadPlace = BuildNomadPlace(obj.Value<string>("Body") ?? CurrentBody, obj.Value<string>("StarSystem") ?? StarSystem);
                PlayerEmbarked?.Invoke(boarded);
            }
            // The Nomad dropping out of the ship (the journal's LaunchVessel); live only.
            if (!backfill && evt == "LaunchVessel" && NomadTracker.IsNomadType(obj.Value<string>("VesselType")) && obj.Value<bool?>("PlayerControlled") != false)
            {
                NomadPlace = BuildNomadPlace(CurrentBody, StarSystem);
                Log.Write($"Nomad launched: {obj.ToString(Newtonsoft.Json.Formatting.None)}");
                PlayerEmbarked?.Invoke("NOMADLAUNCH");
            }

            switch (evt)
            {
                // The initial "honk" — hands us the total body count for the FSS Scanner's
                // manifest before any individual body is resolved. Doesn't reset on its own;
                // the FSDJump handler clears SystemBodyCount/_resolvedBodiesOrder on a real
                // system change, same as the rest of the per-system state.
                case "FSSDiscoveryScan":
                {
                    SystemBodyCount = obj.Value<int?>("BodyCount") ?? 0;
                    break;
                }

                // Live only — backfill would otherwise try to convert (and delete) every
                // screenshot from journal history on every app restart, not just new ones.
                case "Screenshot":
                {
                    if (!backfill) ScreenshotConverterService.OnScreenshotEventFireAndForget(obj);
                    if (!backfill && (DateTime.UtcNow - _lastScreenshotAlert).TotalSeconds > 3)
                    {
                        _lastScreenshotAlert = DateTime.UtcNow;
                        var file = System.IO.Path.GetFileNameWithoutExtension((obj.Value<string>("Filename") ?? "").Replace('\\', '/'));
                        var frame = file.Contains('_') ? file.Substring(file.LastIndexOf('_') + 1) : file;
                        var shotBody = obj.Value<string>("Body");
                        if (string.IsNullOrWhiteSpace(shotBody)) shotBody = obj.Value<string>("System") ?? "";
                        bool onSurface = obj["Latitude"] != null && obj["Longitude"] != null;
                        string second = onSurface
                            ? $"LAT {obj.Value<double>("Latitude"):0.00}  LON {obj.Value<double>("Longitude"):0.00}" + (obj["Heading"] != null ? $"  HDG {obj.Value<double>("Heading"):0}" : "")
                            : $"{obj.Value<int>("Width")} X {obj.Value<int>("Height")}  SCREENSHOT {frame}";
                        ScreenshotEvent?.Invoke($"{Clean(frame)}|{Clean(shotBody)}|{Clean(second)}|{(onSurface ? 1 : 0)}");
                    }
                    break;
                }

                case "Scan":
                {
                    var bodyName      = obj.Value<string>("BodyName") ?? "";
                    var wasFootfalled = obj.Value<bool?>("WasFootfalled") ?? true;
                    // Match against current body, targeted body, OR any body name
                    // (WasFootfalled applies to ALL landable planets, not just bio ones)
                    if (!string.IsNullOrEmpty(bodyName) &&
                        (string.IsNullOrEmpty(CurrentBody) || // in space — accept any body scan
                         string.Equals(bodyName, CurrentBody, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(bodyName, TargetedBody, StringComparison.OrdinalIgnoreCase)))
                    {
                        bool pendingFF = !wasFootfalled;
                        if (pendingFF) _pendingFirstFootfallBodies.Add(bodyName);
                        else           _pendingFirstFootfallBodies.Remove(bodyName);
                        if (backfill && pendingFF)
                            WasFootfalled = true;
                        Log.Write($"Scan: {bodyName} WasFootfalled={wasFootfalled} → PendingFF={pendingFF}");
                    }

                    // Info panel (STAR/PLANET) physical detail — populated on backfill too, so a
                    // body scanned before the app was launched already has its detail available
                    // (only the live-update event is suppressed during backfill, further below).
                    // Keyed per body so a planet targeted AFTER being scanned still shows correctly.
                    if (!string.IsNullOrEmpty(bodyName))
                    {
                        bool isStar = obj["StarType"] != null;
                        var detail = ParseBodyScanDetail(obj, bodyName, isStar);
                        // Mapping re-fires an identical Scan event for the body (confirmed against
                        // real journal data) — carry IsMapped forward so it isn't lost.
                        if (_bodyScanDetails.TryGetValue(bodyName, out var priorDetail) && priorDetail.IsMapped)
                            detail.IsMapped = true;

                        if (!isStar)
                        {
                            // Bio/geo counts — reuse the same SystemBioPlanets/SystemGeoPlanets
                            // lookup pattern already used above for TargetedBody in ReadStatus().
                            lock (_planetLock)
                            {
                                var bp = SystemBioPlanets.FirstOrDefault(p =>
                                    string.Equals(p.FullBodyName, bodyName, StringComparison.OrdinalIgnoreCase));
                                if (bp != null) detail.BioSignalCount = bp.BioCount;
                                var gp = SystemGeoPlanets.FirstOrDefault(p =>
                                    string.Equals(p.FullBodyName, bodyName, StringComparison.OrdinalIgnoreCase));
                                if (gp != null) detail.GeoSignalCount = gp.GeoCount;
                                var mp = SystemMiningPlanets.FirstOrDefault(p =>
                                    string.Equals(p.FullBodyName, bodyName, StringComparison.OrdinalIgnoreCase));
                                if (mp != null) detail.MiningSignalCount = mp.MiningCount;
                            }
                        }

                        // WasDiscovered == false on YOUR scan means nobody had discovered it yet —
                        // you're the discoverer. Recorded here so a later revisit (which reports
                        // WasDiscovered == true, same as for another commander's find) can still
                        // tell your own discovery apart — see DiscoveryIndex.
                        if (detail.WasDiscovered == false) DiscoveryIndex.MarkDiscoveredByMe(bodyName);
                        // Footfall bookkeeping - only the FIRST scan of a body is kept (see DiscoveryIndex).
                        DiscoveryIndex.NoteScanFootfall(bodyName, detail.WasFootfalled);
                        _bodyScanDetails[bodyName] = detail;
                        _sessionBodyDetails[bodyName] = detail;
                        // Trip total — live scans only (matches the EDSM upload hook's own
                        // backfill exclusion just above): a fresh app restart replaying old
                        // journal history shouldn't silently inflate an in-progress trip's total.
                        // Estimate() itself already returns 0 for stars/belts, so this is a
                        // harmless no-op call for those rather than needing its own isStar check.
                        if (!backfill)
                        {
                            var (estValue, _) = ScanValueEstimator.Estimate(detail);
                            TripTracker.RecordScanValue(bodyName, estValue);
                        }
                        // FSS Scanner manifest — every body resolved this system, in the order
                        // it was resolved. Deduped against the mapping re-fire noted above.
                        if (!_resolvedBodiesOrder.Contains(bodyName, StringComparer.OrdinalIgnoreCase))
                            _resolvedBodiesOrder.Add(bodyName);

                        // Primary star of the system: named the same as the system, or at
                        // zero distance from arrival. Avoids a secondary star in a binary/
                        // trinary system overwriting the primary's detail.
                        bool isPrimaryStar = isStar &&
                            (string.Equals(bodyName, StarSystem, StringComparison.OrdinalIgnoreCase) ||
                             (obj.Value<double?>("DistanceFromArrivalLS") ?? -1) == 0);

                        if (isPrimaryStar)
                        {
                            CurrentStarDetail = detail;
                            if (!backfill) StarScanUpdated?.Invoke(this, EventArgs.Empty);
                            // First Discovery: the arrival star's automatic scan, seconds after the jump, reports that nobody had found the system.
                            // A later detailed scan or a relog into the same system must not replay it.
                            if (!backfill && detail.WasDiscovered == false &&
                                string.Equals(obj.Value<string>("ScanType"), "AutoScan", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(_firstDiscoveryRaisedFor, StarSystem, StringComparison.OrdinalIgnoreCase) &&
                                (obj.Value<DateTime?>("timestamp") ?? DateTime.UtcNow) - SystemArrivedAt < TimeSpan.FromSeconds(90))
                            {
                                _firstDiscoveryRaisedFor = StarSystem;
                                Log.Write($"First discovery: '{StarSystem}' ({obj.Value<string>("StarType")})");
                                SystemFirstDiscovered?.Invoke(StarSystem, obj.Value<string>("StarType") ?? "");
                            }
                        }
                        else if (!isStar && !backfill && string.Equals(bodyName, TargetedBody, StringComparison.OrdinalIgnoreCase))
                        {
                            PlanetTargetUpdated?.Invoke(this, EventArgs.Empty);
                        }
                    }
                    break;
                }

                // DSS mapping complete — a later, distinct milestone than a Detailed scan (see
                // MainWindow's SCAN: tag). Carries no new physical data itself (confirmed against
                // real journal data: the Scan event re-fired right after is byte-for-byte
                // identical to the pre-mapping one) — it just flips this body's status.
                case "SAAScanComplete":
                {
                    var mappedBody = obj.Value<string>("BodyName") ?? "";
                    // You just DSS-mapped it — see DiscoveryIndex for why "mapped by you" has to
                    // be tracked separately from a later Scan's WasMapped flag.
                    DiscoveryIndex.MarkMappedByMe(mappedBody);
                    if (!string.IsNullOrEmpty(mappedBody) &&
                        _bodyScanDetails.TryGetValue(mappedBody, out var mappedDetail) && !mappedDetail.IsMapped)
                    {
                        // Replace with a clone (not a mutate-in-place) — the UI debounces
                        // re-renders by reference equality against the last-rendered detail.
                        var updated = mappedDetail.Clone();
                        updated.IsMapped = true;
                        _bodyScanDetails[mappedBody] = updated;
                        // Re-estimate with IsMapped now true — RecordScanValue replaces rather
                        // than adds, so this corrects the trip total up to the mapped-bonus
                        // value instead of double-counting the unmapped estimate plus this one.
                        if (!backfill)
                        {
                            var (estValue, _) = ScanValueEstimator.Estimate(updated);
                            TripTracker.RecordScanValue(mappedBody, estValue);
                        }
                        if (!backfill && string.Equals(mappedBody, TargetedBody, StringComparison.OrdinalIgnoreCase))
                            PlanetTargetUpdated?.Invoke(this, EventArgs.Empty);
                    }
                    break;
                }

                case "Disembark":
                {
                    if (!backfill)
                    {
                        // The Disembark animation, with the vehicle left (the full event is logged once so the Nomad's wording can be checked).
                        string leftVehicle = obj.Value<bool?>("Nomad") == true ? "NOMAD" : obj.Value<bool?>("SRV") == true ? "SRV" : obj.Value<bool?>("Taxi") == true ? "TAXI" : "SHIP";
                        Log.Write($"Disembark from {leftVehicle}: {obj.ToString(Newtonsoft.Json.Formatting.None)}");
                        PlayerDisembarked?.Invoke(leftVehicle);

                        var disembarkBody = obj.Value<string>("Body") ?? obj.Value<string>("BodyName") ?? CurrentBody;
                        if (obj.Value<bool?>("Taxi") == false && obj.Value<bool?>("OnPlanet") == true)
                            DiscoveryIndex.MarkWalkedByMe(disembarkBody);

                        // If we were waiting for a location fix, Disembark gives us the body —
                        // clear the flag and trigger a targeted backfill to recover any
                        // incomplete scan dots from the previous journal session.
                        // This covers: launched while in ship on surface, or launched while in SRV.
                        if (_awaitingLocationFix && !string.IsNullOrEmpty(disembarkBody))
                        {
                            _awaitingLocationFix = false;
                            CurrentBody = disembarkBody;
                            Log.Write($"Disembark: location fix received for '{disembarkBody}' — clearing _awaitingLocationFix, triggering backfill");
                            var disKnownSystem = StarSystem;
                            Task.Run(() =>
                            {
                                try
                                {
                                    BackfillJournal(_currentJournalFile);
                                    if (!string.IsNullOrEmpty(disKnownSystem) &&
                                        !string.Equals(disKnownSystem, StarSystem, StringComparison.OrdinalIgnoreCase))
                                    {
                                        Log.Write($"Disembark backfill: restoring StarSystem to '{disKnownSystem}' (was corrupted to '{StarSystem}' by older journal events)");
                                        StarSystem = disKnownSystem;
                                    }
                                }
                                catch (Exception ex) { Log.Write($"Disembark backfill error: {ex.Message}"); }
                            });
                        }

                        // Player stepped off ship — if pending FF for this specific body, confirm it
                        if (!string.IsNullOrEmpty(disembarkBody) && _pendingFirstFootfallBodies.Remove(disembarkBody))
                        {
                            WasFootfalled             = true;
                            Log.Write($"Disembark: First Footfall confirmed for '{disembarkBody}'");
                            BodyChanged?.Invoke(this, new BodyChangedEventArgs
                                { BodyName = disembarkBody, BioCount = BiologyCount, GeoCount = GeologyCount });
                            // The First Footfall moment: the commander's own first step (out of the ship or the Nomad, not the SRV), live only.
                            if ((obj.Value<bool?>("SRV") != true || obj.Value<bool?>("Nomad") == true) && obj.Value<bool?>("Taxi") != true && obj.Value<bool?>("OnPlanet") != false)
                            {
                                Log.Write($"First Footfall: '{disembarkBody}'");
                                _sessionFootfalls++;
                                FirstFootfall?.Invoke(disembarkBody, BuildSurfaceDetail(disembarkBody));
                            }
                        }
                    }
                    break;
                }

                case "FSSBodySignals":
                case "SAASignalsFound":
                {
                    var body    = obj.Value<string>("BodyName") ?? "";
                    var signals = obj["Signals"];
                    if (string.IsNullOrEmpty(body) || signals == null) break;

                    // A ring's own signals look nothing like a planet's — Type is the raw
                    // material name directly ("Alexandrite"), not a "$SAA_SignalType_*;" key —
                    // so ring bodies are parsed as hotspots entirely separately from Bio/Geo/
                    // Mining below.
                    if (body.EndsWith(" Ring", StringComparison.OrdinalIgnoreCase))
                    {
                        var hotspots = new List<RingHotspotSignal>();
                        foreach (var sig in signals)
                        {
                            var mat = sig.Value<string>("Type_Localised") ?? sig.Value<string>("Type") ?? "";
                            var cnt = sig.Value<int>("Count");
                            if (!string.IsNullOrEmpty(mat)) hotspots.Add(new RingHotspotSignal { Material = mat, Count = cnt });
                        }
                        lock (RingHotspots) RingHotspots[body] = hotspots;
                        // Ring hotspots often resolve well after the planet's own Scan event
                        // already rendered the Planet tab — nothing else would ever prompt a
                        // redraw otherwise, since this mutates data behind an object reference
                        // that hasn't itself changed. Piggyback on PlanetTargetUpdated (the
                        // planet-tab-refresh signal) whenever the ring belongs to whichever body
                        // is currently shown.
                        if (!backfill &&
                            ((!string.IsNullOrEmpty(TargetedBody) && body.StartsWith(TargetedBody, StringComparison.OrdinalIgnoreCase)) ||
                             (!string.IsNullOrEmpty(CurrentBody) && body.StartsWith(CurrentBody, StringComparison.OrdinalIgnoreCase))))
                            PlanetTargetUpdated?.Invoke(this, EventArgs.Empty);
                        break;
                    }

                    int bio = 0, geo = 0, mining = 0;
                    foreach (var sig in signals)
                    {
                        var t = sig.Value<string>("Type") ?? "";
                        var c = sig.Value<int>("Count");
                        if (t.Contains("Biological"))       bio = c;
                        else if (t.Contains("Geological"))  geo = c;
                        else if (t.Contains("Mining"))       mining = c;
                    }

                    // Store per-body so we can show counts when targeting any planet
                    lock (_bodyBioSignals) _bodyBioSignals[body] = bio;

                    // Update planet bio list for current system.
                    // Skip during backfill — BackfillSystemPlanets builds the list correctly
                    // after backfill completes with a valid StarSystem. Updating it mid-backfill
                    // risks adding wrong short names when StarSystem is empty (e.g. post-ForceRefresh).
                    if (bio > 0 && !backfill)
                    {
                        // Derive system name reliably from CurrentBody or existing planet entries
                        // rather than StarSystem which may reflect a different current location
                        string systemForShortName = StarSystem;
                        if (!string.IsNullOrEmpty(CurrentBody))
                        {
                            // Find system from known planets that share this body's prefix
                            lock (_planetLock)
                            {
                                var match = SystemBioPlanets.FirstOrDefault(p =>
                                    body.StartsWith(p.FullBodyName.Contains(" ")
                                        ? string.Join(" ", p.FullBodyName.Split(' ').Take(p.FullBodyName.Split(' ').Length - 2))
                                        : p.FullBodyName, StringComparison.OrdinalIgnoreCase));
                                if (match != null && !string.IsNullOrEmpty(match.ShortName))
                                {
                                    // Derive system from the existing entry's verified FullBodyName/ShortName
                                    // so we're never relying on StarSystem which may be stale from backfill
                                    var suffix = " " + match.ShortName;
                                    if (match.FullBodyName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                                        systemForShortName = match.FullBodyName.Substring(0, match.FullBodyName.Length - suffix.Length);
                                }
                                else if (match == null)
                                {
                                    // Prefer StarSystem directly when it's a valid prefix of body —
                                    // StarSystem is now reliably maintained (see Location/Disembark
                                    // backfill restoration fixes). Only fall back to the token-strip
                                    // loop if StarSystem is empty or doesn't match, since that loop
                                    // can over-match when CurrentBody equals body itself (the planet
                                    // you're currently standing on), incorrectly consuming part of the
                                    // body's own designation (e.g. orbit number) into the "system" name.
                                    if (!string.IsNullOrEmpty(StarSystem) &&
                                        body.StartsWith(StarSystem, StringComparison.OrdinalIgnoreCase))
                                    {
                                        systemForShortName = StarSystem;
                                    }
                                    else
                                    {
                                        var parts = CurrentBody.Split(' ');
                                        for (int i = parts.Length - 1; i >= 2; i--)
                                        {
                                            var candidate = string.Join(" ", parts.Take(i));
                                            if (body.StartsWith(candidate, StringComparison.OrdinalIgnoreCase))
                                            { systemForShortName = candidate; break; }
                                        }
                                    }
                                }
                            }
                        }
                        var shortName = GetShortBodyName(body, systemForShortName);
                        lock (_planetLock)
                        {
                            var existing = SystemBioPlanets.FirstOrDefault(p =>
                                string.Equals(p.FullBodyName, body, StringComparison.OrdinalIgnoreCase));
                            if (existing == null)
                                SystemBioPlanets.Add(new PlanetBioInfo
                                    { FullBodyName = body, ShortName = shortName, BioCount = bio });
                            else
                            {
                                existing.BioCount  = bio;
                                existing.ShortName = shortName;
                            }
                        }
                        PlanetListChanged?.Invoke(this, EventArgs.Empty);
                    }

                    // Update SystemGeoPlanets live for geo-only or mixed planets.
                    // Skip during backfill for same reason as bio planets above.
                    if (geo > 0 && !backfill)
                    {
                        string systemForGeo = StarSystem;
                        // Only fall back to the token-strip loop if StarSystem isn't already a
                        // valid prefix of body. The loop can over-match when CurrentBody equals
                        // body itself (standing on the planet being scanned), incorrectly consuming
                        // part of the body's own designation (e.g. orbit number) into "system",
                        // which produces a too-short short name (e.g. "A" instead of "1 A").
                        if (!(!string.IsNullOrEmpty(StarSystem) &&
                              body.StartsWith(StarSystem, StringComparison.OrdinalIgnoreCase))
                            && !string.IsNullOrEmpty(CurrentBody))
                        {
                            var parts = CurrentBody.Split(' ');
                            for (int i = parts.Length - 1; i >= 2; i--)
                            {
                                var candidate = string.Join(" ", parts.Take(i));
                                if (body.StartsWith(candidate, StringComparison.OrdinalIgnoreCase))
                                { systemForGeo = candidate; break; }
                            }
                        }
                        var geoShortName = GetShortBodyName(body, systemForGeo);
                        lock (_planetLock)
                        {
                            var existing = SystemGeoPlanets.FirstOrDefault(p =>
                                string.Equals(p.FullBodyName, body, StringComparison.OrdinalIgnoreCase));
                            if (existing == null)
                                SystemGeoPlanets.Add(new PlanetGeoInfo
                                    { FullBodyName = body, ShortName = geoShortName, GeoCount = geo });
                            else
                            {
                                existing.GeoCount  = geo;
                                existing.ShortName = geoShortName;
                            }
                        }
                        PlanetListChanged?.Invoke(this, EventArgs.Empty);
                    }

                    // Update SystemMiningPlanets live, same pattern as geo just above — skipped
                    // during backfill for the same reason. Unlike bio/geo there's no deep
                    // BackfillSystemPlanets equivalent for mining yet, so this list only reflects
                    // what's resolved live in the current session, not the system's full journal
                    // history — acceptable for now since there's no per-instance discovery data
                    // to backfill toward anyway (see PlanetMiningInfo).
                    if (mining > 0 && !backfill)
                    {
                        string systemForMining = StarSystem;
                        if (!(!string.IsNullOrEmpty(StarSystem) &&
                              body.StartsWith(StarSystem, StringComparison.OrdinalIgnoreCase))
                            && !string.IsNullOrEmpty(CurrentBody))
                        {
                            var parts = CurrentBody.Split(' ');
                            for (int i = parts.Length - 1; i >= 2; i--)
                            {
                                var candidate = string.Join(" ", parts.Take(i));
                                if (body.StartsWith(candidate, StringComparison.OrdinalIgnoreCase))
                                { systemForMining = candidate; break; }
                            }
                        }
                        var miningShortName = GetShortBodyName(body, systemForMining);
                        lock (_planetLock)
                        {
                            var existing = SystemMiningPlanets.FirstOrDefault(p =>
                                string.Equals(p.FullBodyName, body, StringComparison.OrdinalIgnoreCase));
                            if (existing == null)
                                SystemMiningPlanets.Add(new PlanetMiningInfo
                                    { FullBodyName = body, ShortName = miningShortName, MiningCount = mining });
                            else
                            {
                                existing.MiningCount = mining;
                                existing.ShortName   = miningShortName;
                            }
                        }
                        PlanetListChanged?.Invoke(this, EventArgs.Empty);
                    }

                    if (string.Equals(body, CurrentBody, StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrEmpty(CurrentBody))
                    {
                        BiologyCount = bio;
                        GeologyCount = geo;
                    }
                    if (string.Equals(body, TargetedBody, StringComparison.OrdinalIgnoreCase))
                        TargetedBodyBioCount = bio;

                    // Retroactively apply to a body already scanned this session (mirrors the
                    // Bio/Geo lookup in the "Scan" case below, but that one only fires when a NEW
                    // Scan event arrives — this covers the FSSBodySignals/SAASignalsFound arriving
                    // after the Scan already happened, which is the common order in practice).
                    // Real bug found via the System Scan window showing zero bio/geo badges
                    // anywhere: only MiningSignalCount was ever patched back here — Bio/Geo counts
                    // were silently stuck at whatever they were (usually 0) at Scan time whenever
                    // this event arrived after it, which BackfillSystemPlanets's own population
                    // timing makes the common case, not the rare one.
                    if (_bodyScanDetails.TryGetValue(body, out var signalDetail))
                    {
                        if (bio > 0)    signalDetail.BioSignalCount    = bio;
                        if (geo > 0)    signalDetail.GeoSignalCount    = geo;
                        if (mining > 0) signalDetail.MiningSignalCount = mining;
                    }

                    // SAASignalsFound (detailed surface scan) includes a Genuses array.
                    // Build the event's genera into a local list FIRST so we can save it to the
                    // correct body's cache regardless of whether it matches CurrentBody. The global
                    // KnownGenera (display state) is only updated if this event is for the body
                    // we're tracking (or we're in orbit/space with no current body).
                    var eventGenera = new List<string>();
                    if (evt == "SAASignalsFound")
                    {
                        var genuses = obj["Genuses"];
                        if (genuses != null)
                        {
                            foreach (var g in genuses)
                            {
                                var genusLoc = g.Value<string>("Genus_Localised")
                                            ?? g.Value<string>("Genus") ?? "";
                                if (!string.IsNullOrEmpty(genusLoc))
                                {
                                    var cleaned = CleanInternalName(genusLoc);
                                    if (!eventGenera.Contains(cleaned))
                                        eventGenera.Add(cleaned);
                                }
                            }

                            // Only mutate the global display state if this event is for the body
                            // we're on (or we're in orbit/space, in which case it becomes the
                            // targeted body for sidebar display).
                            bool eventMatchesCurrentBody =
                                string.Equals(body, CurrentBody, StringComparison.OrdinalIgnoreCase)
                                || string.IsNullOrEmpty(CurrentBody);
                            if (eventMatchesCurrentBody && eventGenera.Count > 0)
                            {
                                lock (KnownGenera)
                                {
                                    KnownGenera.Clear();
                                    KnownGenera.AddRange(eventGenera);
                                }
                                Log.Write($"SAASignalsFound: {eventGenera.Count} genera for '{body}': {string.Join(", ", eventGenera)}");

                                // If in space (no current body), set TargetedBody so sidebar shows genera
                                if (string.IsNullOrEmpty(CurrentBody) && !string.IsNullOrEmpty(body))
                                {
                                    TargetedBody         = body;
                                    TargetedBodyBioCount = bio;
                                }
                            }
                            else if (eventGenera.Count > 0)
                            {
                                Log.Write($"SAASignalsFound: {eventGenera.Count} genera for '{body}' (not current body '{CurrentBody}', display unchanged)");
                            }
                        }
                    }

                    if (!backfill)
                    {
                        // Persist to cache for the body in the EVENT (not necessarily CurrentBody).
                        //  - Genera: pass eventGenera for SAASignalsFound, null for FSSBodySignals
                        //    (FSSBodySignals has no Genuses array; SaveBodyMeta will preserve cached genera).
                        //  - WasFootfalled: only meaningful for the body we're on. Pass null otherwise
                        //    so SaveBodyMeta preserves the cached FF value (game permanence).
                        List<string>? generaToSave = (evt == "SAASignalsFound") ? eventGenera : null;
                        bool? ffToSave = string.Equals(body, CurrentBody, StringComparison.OrdinalIgnoreCase)
                            ? (bool?)WasFootfalled
                            : null;
                        ScanCache.SaveBodyMeta(body, bio, generaToSave, ffToSave);

                        BodyChanged?.Invoke(this, new BodyChangedEventArgs
                            { BodyName = body, BioCount = bio, GeoCount = geo });
                    }
                    break;
                }

                case "CodexEntry":
                {
                    var subCat = obj.Value<string>("SubCategory") ?? "";
                    if (!subCat.Contains("Geology_and_Anomalies")) break;

                    var codexBody = obj.Value<string>("BodyName") ?? obj.Value<string>("Body") ?? CurrentBody;
                    if (string.IsNullOrEmpty(codexBody)) break;

                    var nameLoc = obj.Value<string>("Name_Localised") ?? obj.Value<string>("Name") ?? "";
                    var entryID = obj.Value<int>("EntryID");
                    var payout  = obj.Value<long?>("VoucherAmount") ?? 0;
                    var geoLat  = obj.Value<double?>("Latitude")  ?? lat;
                    var geoLon  = obj.Value<double?>("Longitude") ?? lon;

                    if (string.IsNullOrEmpty(nameLoc) || entryID == 0) break;

                    var site = new ScannedGeoSite
                    {
                        Latitude  = geoLat,
                        Longitude = geoLon,
                        Name      = nameLoc,
                        EntryID   = entryID,
                        Payout    = payout,
                        LastSeen  = DateTime.UtcNow,
                    };

                    bool isCurrentBody   = string.Equals(codexBody, CurrentBody, StringComparison.OrdinalIgnoreCase);
                    bool isDisplayedBody = string.Equals(codexBody, DisplayedBody, StringComparison.OrdinalIgnoreCase);
                    // During backfill, DisplayedBody is only synced to CurrentBody at the very end
                    // of BackfillJournal — so while the file loop is still running, DisplayedBody
                    // can be empty even though we ARE backfilling CurrentBody (not previewing
                    // something else). Treat that case as displayed too, so geo sites discovered
                    // on the body actually being loaded aren't silently dropped.
                    bool isLoadingCurrentBody = backfill && isCurrentBody && string.IsNullOrEmpty(DisplayedBody);

                    // Update in-memory KnownGeoSites if we're displaying this body, OR if we're
                    // mid-backfill for this exact body and DisplayedBody just hasn't synced yet.
                    // Otherwise the user is previewing a different planet and adding this site to
                    // in-memory would pollute the previewed display.
                    if (isDisplayedBody || isLoadingCurrentBody)
                    {
                        lock (KnownGeoSites)
                        {
                            if (!KnownGeoSites.Any(g => g.EntryID == entryID))
                            {
                                KnownGeoSites.Add(site);
                                Log.Write($"CodexEntry geo: '{nameLoc}' on '{codexBody}' payout={payout}");
                            }
                        }
                    }
                    else if (isCurrentBody)
                    {
                        Log.Write($"CodexEntry geo: '{nameLoc}' on '{codexBody}' payout={payout} (previewing '{DisplayedBody}', in-memory not updated)");
                    }

                    if (!backfill)
                    {
                        // For the cache save's geoCount metadata, use codexBody's actual
                        // GeoCount from SystemGeoPlanets — not the in-memory GeologyCount,
                        // which reflects the displayed (possibly previewed) body.
                        int actualGeoCount;
                        lock (_planetLock)
                        {
                            var gpForSave = SystemGeoPlanets.FirstOrDefault(p =>
                                string.Equals(p.FullBodyName, codexBody, StringComparison.OrdinalIgnoreCase));
                            actualGeoCount = gpForSave?.GeoCount ?? (isDisplayedBody ? GeologyCount : 0);
                        }
                        ScanCache.SaveGeoSite(codexBody, site, actualGeoCount);
                        if (payout > 0) EarningsTracker.AddEarning(payout);

                        // Update DiscoveredCount from the cache (now including the just-saved
                        // site) rather than from in-memory KnownGeoSites, so the sidebar's
                        // greying logic stays correct even when a different planet is being
                        // previewed.
                        lock (_planetLock)
                        {
                            var gp = SystemGeoPlanets.FirstOrDefault(p =>
                                string.Equals(p.FullBodyName, codexBody, StringComparison.OrdinalIgnoreCase));
                            if (gp != null)
                            {
                                var freshCache = ScanCache.LoadForBody(codexBody);
                                gp.DiscoveredCount = freshCache.GeoSites
                                    .Select(g => g.EntryID).Distinct().Count();
                            }
                        }

                        if (isDisplayedBody)
                        {
                            // Normal case: refresh the planet panel/sidebar for the displayed body.
                            BodyChanged?.Invoke(this, new BodyChangedEventArgs
                                { BodyName = DisplayedBody, BioCount = BiologyCount, GeoCount = GeologyCount });
                        }
                        else if (isCurrentBody)
                        {
                            // A real scan on the body the player is standing on while the display shows another planet (typically the
                            // targeted one - e.g. the nav target is on a different planet): the scan is already saved to the cache above, so
                            // bring the display back to the current body, where it now shows. Without this the Geo Survey never showed the
                            // scan and the player thought it had not registered.
                            Log.Write($"CodexEntry geo on the current body while displaying '{DisplayedBody}': switching the display back to '{CurrentBody}'");
                            PreviewPlanet(CurrentBody);
                        }
                    }
                    break;
                }

                case "ScanOrganic":
                {
                    var genusRaw    = obj.Value<string>("Genus")             ?? "";
                    var speciesRaw  = obj.Value<string>("Species")           ?? "";
                    var genusLoc    = obj.Value<string>("Genus_Localised")   ?? "";
                    var speciesLoc  = obj.Value<string>("Species_Localised") ?? "";
                    var scanTypeStr = obj.Value<string>("ScanType")          ?? "";

                    var genus   = !string.IsNullOrEmpty(genusLoc)   ? genusLoc   : CleanInternalName(genusRaw);
                    // Species_Localised often contains the full name e.g. "Bacterium Cerbrus"
                    // Strip the genus prefix if present to avoid "Bacterium Bacterium Cerbrus"
                    var speciesFull = !string.IsNullOrEmpty(speciesLoc) ? speciesLoc : CleanInternalName(speciesRaw);
                    var species = string.Equals(speciesFull, genus, StringComparison.OrdinalIgnoreCase)
                        ? ""   // single-species genus (e.g. "Bark Mounds" / "Bark Mounds"): nothing to add after the genus
                        : speciesFull.StartsWith(genus + " ", StringComparison.OrdinalIgnoreCase)
                            ? speciesFull.Substring(genus.Length + 1).Trim()
                            : speciesFull;

                    // Scan sequence: Log=1st, Sample=2nd OR 3rd, Analyse=completion (no new dot)
                    // existingCount = non-complete dots only (completed ones don't count toward sequence)
                    int existingCount;
                    lock (ScannedOrganisms)
                        existingCount = ScannedOrganisms.Count(o =>
                            string.Equals(o.Genus, genus, StringComparison.OrdinalIgnoreCase)
                            && !o.IsComplete);

                    // During backfill, skip genera that are already fully complete.
                    // Check BOTH CompletedGenera and ScannedOrganisms:
                    // - CompletedGenera is populated by Analyse events (even when dots had
                    //   no position and were skipped), so it's the authoritative completion flag.
                    // - ScannedOrganisms check covers the case where dots exist and are greyed.
                    // This prevents older journal scans from re-adding dots for genera that
                    // were completed in a newer journal (e.g. after a game restart mid-scan).
                    if (backfill)
                    {
                        bool alreadyComplete;
                        lock (CompletedGenera)
                            alreadyComplete = CompletedGenera.Any(o =>
                                string.Equals(o.Genus, genus, StringComparison.OrdinalIgnoreCase));
                        if (!alreadyComplete)
                        {
                            // Require ScanCount==3 to distinguish genuine completions from corrupt
                            // cache entries written by the old "grey on switch" code (which set
                            // IsComplete=true with ScanCount=1 when the player switched genera).
                            lock (ScannedOrganisms)
                                alreadyComplete = ScannedOrganisms.Any(o =>
                                    string.Equals(o.Genus, genus, StringComparison.OrdinalIgnoreCase)
                                    && o.IsComplete && o.ScanCount == 3)
                                    && !ScannedOrganisms.Any(o =>
                                    string.Equals(o.Genus, genus, StringComparison.OrdinalIgnoreCase)
                                    && !o.IsComplete);
                        }
                        if (alreadyComplete)
                        {
                            Log.Write($"Backfill: skipping {genus} — already complete");
                            break;
                        }
                    }

                    int scanNum = scanTypeStr switch
                    {
                        "Log"     => 1,
                        "Sample"  => existingCount >= 2 ? 3 : 2,
                        "Analyse" => 4,
                        _         => 1
                    };

                    // Backfill: number Samples by their order in the journal, not by whatever
                    // dots happen to be in memory (see _backfillSampleSeq). If no Log was seen
                    // for this genus in this pass (sequence started in another file), fall
                    // back to the dot-count inference above.
                    if (backfill)
                    {
                        if (scanTypeStr == "Log") _backfillSampleSeq[genus] = 1;
                        else if (scanTypeStr == "Sample" && _backfillSampleSeq.TryGetValue(genus, out var seq))
                        {
                            _backfillSampleSeq[genus] = ++seq;
                            scanNum = seq >= 3 ? 3 : 2;
                        }
                    }

                    // Position priority: embedded in line > caller-supplied (backfill) > current
                    // status — but CurrentStatus is THIS INSTANT's real ship position, so it's
                    // only ever a legitimate source for a LIVE scan happening right now. Real
                    // report: a bio scan made right as the app closed, replayed via backfill
                    // after the game relaunched, showed up at the ship's (new, post-relaunch)
                    // location — this fallback used to apply unconditionally, ignoring the
                    // backfill flag entirely, exactly contradicting the guard a few lines below
                    // ("during backfill lat/lon must come from caller... never fall back to
                    // current ship position for historical events") which the code never
                    // actually enforced. ScanOrganic itself never embeds a real position (only
                    // CodexEntry does, and only for a genus/species's first-ever discovery), so
                    // a live scan of an already-known species has nothing embedded and must rely
                    // on this exact fallback — which is why it can't be removed outright, only
                    // restricted to when it's actually live.
                    double useLat = obj["Latitude"]  != null ? obj.Value<double>("Latitude")  :
                                    lat != 0                 ? lat                             :
                                    !backfill                ? CurrentStatus.Latitude : 0;
                    double useLon = obj["Longitude"] != null ? obj.Value<double>("Longitude") :
                                    lon != 0                 ? lon                             :
                                    !backfill                ? CurrentStatus.Longitude : 0;

                    // Reject if no real position — during backfill lat/lon must come from caller (CodexEntry),
                    // never fall back to current ship position for historical events.
                    // Exception: Analyse events don't add dots — they only mark a genus complete
                    // in CompletedGenera. Always allow them through regardless of position so that
                    // a genus completed in a newer journal (with no position context) is correctly
                    // recognised as done when older journals are processed for dot reconstruction.
                    if (useLat == 0 && useLon == 0 && scanNum != 4)
                    {
                        // A replay has no spot for a scan the app did not see live (ScanOrganic carries none): it still counts toward the genus, as a record with no position and no radar dot.
                        if (!backfill || string.IsNullOrEmpty(CurrentBody))
                        {
                            Log.Write($"ScanOrganic: no position for {genus}, skipping");
                            break;
                        }
                        Log.Write($"ScanOrganic: no position for {genus} scan={scanNum}: counted without a dot");
                    }

                    // For live scans, also require the status flag confirms we have lat/long
                    if (!backfill && !CurrentStatus.HasPosition)
                    {
                        Log.Write($"ScanOrganic: status has no position yet for {genus}, skipping");
                        break;
                    }

                    // Live only, and only for scans the app records: the sample animation. The stage counts this genus's Log and Sample events as they arrive (not the dots, which a
                    // dropped scan would leave short); 1 = Log, 2 and 3 = the Samples, 4 = Analyse, the genus complete payoff a few seconds after the third. With no Log seen
                    // (the sequence began before the app ran) the dot-based number above is the fallback.
                    if (!backfill)
                    {
                        int stage;
                        lock (_liveSampleSeq)
                        {
                            stage = scanTypeStr switch
                            {
                                "Log"     => 1,
                                "Sample"  => Math.Min(3, (_liveSampleSeq.TryGetValue(genus, out var seen) ? seen : scanNum - 1) + 1),
                                "Analyse" => 4,
                                _         => 1
                            };
                            if (stage == 4) _liveSampleSeq.Remove(genus); else _liveSampleSeq[genus] = stage;
                        }
                        OrganismSampleTaken?.Invoke(stage, speciesFull);
                    }

                    double radius = CurrentStatus.PlanetRadius > 0 ? CurrentStatus.PlanetRadius : 6_371_000;

                    lock (ScannedOrganisms)
                    {
                        // When a Log scan fires for a new genus, any other genus that has
                        // incomplete dots (no Analyse yet) is considered abandoned — remove those
                        // dots entirely so the Bio Survey shows 0 pips for that genus.
                        // During backfill: only abandon within the newest journal file. Older files
                        // are processed after the newest, so a Log from an old session must NOT
                        // remove dots correctly placed by the newer session.
                        if (scanNum == 1 && (!backfill || _backfillIsLatestFile))
                        {
                            var abandonedGenera = ScannedOrganisms
                                .Where(o => !string.Equals(o.Genus, genus, StringComparison.OrdinalIgnoreCase)
                                         && !o.IsComplete)
                                .Select(o => o.Genus)
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .ToList();

                            foreach (var oldGenus in abandonedGenera)
                            {
                                var toRemove = ScannedOrganisms
                                    .Where(o => string.Equals(o.Genus, oldGenus, StringComparison.OrdinalIgnoreCase)
                                             && !o.IsComplete)
                                    .ToList();
                                foreach (var o in toRemove) ScannedOrganisms.Remove(o);
                                Log.Write($"ScanOrganic: removed abandoned dots for '{oldGenus}' — switched to '{genus}'");
                            }
                            if (!backfill)
                                ScanCache.SaveForBody(CurrentBody, ScannedOrganisms, BiologyCount, KnownGenera, WasFootfalled);
                        }

                        // Get highest scan number already recorded for this genus genus
                        int highestSeen = ScannedOrganisms
                            .Where(o => string.Equals(o.Genus, genus, StringComparison.OrdinalIgnoreCase))
                            .Select(o => o.ScanCount)
                            .DefaultIfEmpty(0)
                            .Max();

                        // Analyse (scanNum=4) = completion only — grey out all dots, no new dot
                        if (scanNum == 4)
                        {
                            var genusOrgs = ScannedOrganisms
                                .Where(o => string.Equals(o.Genus, genus, StringComparison.OrdinalIgnoreCase))
                                .ToList();
                            foreach (var o in genusOrgs) o.IsComplete = true;

                            // If no dots exist for this genus (Log/Sample were all skipped due to
                            // missing or positionless journal data), add a synthetic completion record
                            // so the Bio Survey correctly shows the genus as complete. Latitude=0/Longitude=0
                            // means HasPosition=false, so the radar renderer skips it entirely — no
                            // spurious dot appears on screen.
                            if (!genusOrgs.Any())
                            {
                                ScannedOrganisms.Add(new ScannedOrganism
                                {
                                    Genus      = genus,
                                    Species    = species,
                                    ScanCount  = 3,
                                    IsComplete = true,
                                    Latitude   = 0.0,
                                    Longitude  = 0.0,
                                });
                                Log.Write($"Analyse: no dots for {genus} — added synthetic completion record (position unavailable)");
                            }

                            // Track the last incomplete genus started in the newest file,
                            // so the end-of-backfill cleanup can remove other abandoned genera.
                            if (backfill && _backfillIsLatestFile && scanNum != 4)
                                _backfillLastIncompleteGenus = genus;

                            // Add to CompletedGenera for sidebar
                            lock (CompletedGenera)
                            {
                                if (!CompletedGenera.Any(o =>
                                    string.Equals(o.Genus, genus, StringComparison.OrdinalIgnoreCase)))
                                {
                                    CompletedGenera.Add(new ScannedOrganism
                                    {
                                        Genus      = genus,
                                        Species    = species,
                                        ScanCount  = 3,
                                        IsComplete = true,
                                    });
                                }
                            }

                            ScanCache.SaveForBody(CurrentBody, ScannedOrganisms, BiologyCount, KnownGenera, WasFootfalled);
                            Log.Write($"Analyse complete for {genus} — all dots greyed");

                            // Record payout — only for live scans, not backfill
                            // Backfill earnings are handled by the journal scan feature
                            if (!backfill)
                            {
                                var speciesName = !string.IsNullOrEmpty(species)
                                    ? $"{genus} {species}".Trim()
                                    : genus;
                                var payout = PayoutData.GetValue(speciesName, WasFootfalled);
                                if (payout > 0)
                                {
                                    EarningsTracker.AddEarning(payout);
                                    Log.Write($"Payout: {PayoutData.FormatCredits(payout)} for {speciesName} (firstFootfall={WasFootfalled})");
                                }
                            }

                            // Update planet completion count
                            lock (_planetLock)
                            {
                                var planet = SystemBioPlanets.FirstOrDefault(p =>
                                    string.Equals(p.FullBodyName, CurrentBody, StringComparison.OrdinalIgnoreCase));
                                if (planet != null) planet.CompletedCount++;
                            }

                            if (!backfill)
                                OrganismScanned?.Invoke(this, new OrganismScannedEventArgs
                                    { Organism = new ScannedOrganism { Genus = genus, Species = species, ScanCount = 3, IsComplete = true } });                            break;
                        }

                        // Skip if we already have this scan number or higher (duplicate prevention)
                        if (scanNum <= highestSeen && scanNum < 3)
                        {
                            Log.Write($"ScanOrganic: skipping scan={scanNum} for {genus}, already have scan={highestSeen}");
                            break;
                        }

                        if (scanNum == 3 && backfill && highestSeen >= 3)
                        {
                            Log.Write($"ScanOrganic: skipping replayed scan=3 for {genus}, already have it");
                            break;
                        }

                        if (scanNum == 3)
                        {
                            // Third sample location — add orange dot immediately
                            // Analyse event (fired seconds later) will grey everything out
                            if (useLat != 0 || useLon != 0 || backfill)   // a replay with no spot still counts the scan (no dot is drawn for it)
                            {
                                var org = new ScannedOrganism
                                {
                                    Latitude   = useLat,
                                    Longitude  = useLon,
                                    Genus      = genus,
                                    Species    = species,
                                    ScanCount  = 3,
                                    IsComplete = false,  // orange until Analyse fires
                                };
                                ScannedOrganisms.Add(org);
                                Log.Write($"Added 3rd dot (orange): {genus} at {useLat:F4},{useLon:F4}");

                                if (!backfill)
                                {
                                    ScanCache.SaveForBody(CurrentBody, ScannedOrganisms, BiologyCount, KnownGenera, WasFootfalled);
                                    OrganismScanned?.Invoke(this, new OrganismScannedEventArgs { Organism = org });
                                }
                            }
                        }
                        else
                        {
                            // Scan 1 (Log) or 2 (Sample) — add a new dot at this location

                            // If this is a fresh Log (scan 1), clear any previous dots for this
                            // genus — including corrupt IsComplete=true/ScanCount<3 entries written
                            // by the old "grey on switch" code. A genuine completion always has
                            // ScanCount==3, so anything with ScanCount<3 and IsComplete=true is
                            // safe to remove when starting a new scan sequence for the same genus.
                            if (scanNum == 1)
                            {
                                var toRemove = ScannedOrganisms
                                    .Where(o => string.Equals(o.Genus, genus, StringComparison.OrdinalIgnoreCase)
                                             && (!o.IsComplete || o.ScanCount < 3))
                                    .ToList();
                                if (toRemove.Count > 0)
                                {
                                    foreach (var r in toRemove) ScannedOrganisms.Remove(r);
                                    Log.Write($"Cleared {toRemove.Count} stale/corrupt dots for '{genus}' — starting fresh scan");
                                }
                            }

                            // ScanOrganic carries no position, so a replay (the app restarted mid-colony) can only guess: the last Touchdown / Disembark spot, which for a scan made
                            // from the SRV is the ship, hundreds of metres from where the scan really was (real: Fonticulua Campestris scan 1 replayed at the ship, so its colony
                            // ring and the 500 m rule were drawn in the wrong place). The cache holds the position recorded live at the time: keep that one.
                            if (backfill && !string.IsNullOrEmpty(CurrentBody))
                            {
                                var keep = ScanCache.LoadForBody(CurrentBody).Organisms.FirstOrDefault(o =>
                                    !o.IsComplete && o.ScanCount == scanNum && string.Equals(o.Genus, genus, StringComparison.OrdinalIgnoreCase)
                                    && string.Equals(o.Species, species, StringComparison.OrdinalIgnoreCase) && (o.Latitude != 0 || o.Longitude != 0));
                                if (keep != null) { useLat = keep.Latitude; useLon = keep.Longitude; Log.Write($"Backfill: kept the live position of {genus} {species} scan={scanNum} from the cache"); }
                            }

                            var org = new ScannedOrganism
                            {
                                Latitude  = useLat,
                                Longitude = useLon,
                                Genus     = genus,
                                Species   = species,
                                ScanCount = scanNum,
                            };
                            ScannedOrganisms.Add(org);
                            Log.Write($"Added dot: {genus} {species} scan={scanNum} at {useLat:F4},{useLon:F4}  total dots for genus={ScannedOrganisms.Count(o => string.Equals(o.Genus, genus, StringComparison.OrdinalIgnoreCase))}");

                            if (!backfill)
                            {
                                ScanCache.SaveForBody(CurrentBody, ScannedOrganisms, BiologyCount, KnownGenera, WasFootfalled);
                                OrganismScanned?.Invoke(this, new OrganismScannedEventArgs { Organism = org });
                            }
                        }
                    }
                    break;
                }

                // The SRV docked into the ship: drop its parked-SRV marker whatever the status flags did (they can skip straight from SRV to ship).
                case "DockSRV":
                    if (!backfill && SrvAnchor != null && !string.IsNullOrEmpty(CurrentBody))
                    {
                        Log.Write($"DockSRV: SrvAnchor cleared for '{CurrentBody}'");
                        SrvAnchor = null;
                        ScanCache.ClearSrvAnchor(CurrentBody);
                    }
                    break;

                // Docked at a station, outpost, settlement or carrier (landing at a surface port also logs this, not a Touchdown): the Docked moment.
                case "Docked":
                    if (!backfill)
                    {
                        string station = obj.Value<string>("StationName_Localised") ?? obj.Value<string>("StationName") ?? "";
                        if (!string.IsNullOrEmpty(station) &&
                            !(string.Equals(station, _dockedRaisedFor, StringComparison.OrdinalIgnoreCase) && (DateTime.UtcNow - _dockedRaisedAt).TotalSeconds < 60))
                        {
                            _dockedRaisedFor = station; _dockedRaisedAt = DateTime.UtcNow;
                            var stats = new List<string>();
                            string stype = obj.Value<string>("StationType") ?? "";
                            if (stype.Length > 0) stats.Add("TYPE=" + System.Text.RegularExpressions.Regex.Replace(stype, "(?<=[a-z])(?=[A-Z])", " "));
                            string econ = obj.Value<string>("StationEconomy_Localised") ?? "";
                            if (econ.Length > 0) stats.Add("ECONOMY=" + econ);
                            double? dist = obj.Value<double?>("DistFromStarLS");
                            if (dist.HasValue && dist.Value > 0) stats.Add($"DISTANCE={dist.Value:N0} ls");
                            Log.Write($"Docked: '{station}' ({stype})");
                            ShipDocked?.Invoke(station, string.Join("|", stats));
                        }
                    }
                    break;

                // The ship taking off on its own for orbit (the player left its vicinity on foot or in the SRV): the game's own word that it has departed, so the departure flag
                // no longer has to wait for the distance guess.
                case "Liftoff":
                    if (!backfill && obj.Value<bool?>("PlayerControlled") == false)
                    {
                        ShipDepartureCrossed = true;
                        Log.Write("Liftoff: the ship departed on its own (PlayerControlled:false), ShipDepartureCrossed set");
                    }
                    // The Liftoff moment: a takeoff the commander flew (not an unmanned departure or a taxi), live, once per body in 20 seconds.
                    else if (!backfill && obj.Value<bool?>("Taxi") != true && !string.IsNullOrEmpty(CurrentBody) &&
                             !(string.Equals(CurrentBody, _liftoffRaisedFor, StringComparison.OrdinalIgnoreCase) && (DateTime.UtcNow - _liftoffRaisedAt).TotalSeconds < 20))
                    {
                        _liftoffRaisedFor = CurrentBody; _liftoffRaisedAt = DateTime.UtcNow;
                        Log.Write($"Liftoff: '{CurrentBody}'");
                        ShipLiftoff?.Invoke(CurrentBody, BuildSurfaceDetail(CurrentBody) + (InNomad ? "|~NOMAD=1" : ""));
                    }
                    break;

                case "ApproachBody":
                case "Touchdown":
                {
                    var body = obj.Value<string>("Body") ?? obj.Value<string>("BodyName") ?? "";

                    // The Landed moment: only a touchdown the commander flew (not a recall or a taxi), live, and not a bounce on the same body a minute ago.
                    if (evt == "Touchdown" && !backfill && obj.Value<bool?>("PlayerControlled") != false && obj.Value<bool?>("Taxi") != true)
                    {
                        string landedBody = !string.IsNullOrEmpty(body) ? body : CurrentBody;
                        if (!string.IsNullOrEmpty(landedBody) &&
                            !(string.Equals(landedBody, _landedRaisedFor, StringComparison.OrdinalIgnoreCase) && (DateTime.UtcNow - _landedRaisedAt).TotalSeconds < 60))
                        {
                            _landedRaisedFor = landedBody; _landedRaisedAt = DateTime.UtcNow;
                            Log.Write($"Landed: '{landedBody}'");
                            string landedDetailText = BuildSurfaceDetail(landedBody);
                            ShipLanded?.Invoke(landedBody, landedDetailText);
                        }
                    }

                    // A real Touchdown always tells us exactly where the ship now sits — whether
                    // the player flew it down (PlayerControlled:true) or it auto-flew to a recall
                    // (PlayerControlled:false). Update the anchor unconditionally, independent of
                    // the CurrentBody-change gate below, since a recall while already OnFoot/InSRV
                    // on the same body never trips that gate but does move the ship.
                    if (evt == "Touchdown")
                    {
                        var tdLat = obj.Value<double?>("Latitude");
                        var tdLon = obj.Value<double?>("Longitude");
                        var anchorBody = !string.IsNullOrEmpty(body) ? body : CurrentBody;
                        if (tdLat.HasValue && tdLon.HasValue && !string.IsNullOrEmpty(anchorBody))
                        {
                            Log.Write($"Touchdown: ShipAnchor updated for '{anchorBody}' at {tdLat},{tdLon} (backfill={backfill})");
                            ShipAnchor = new AnchorPoint { Latitude = tdLat.Value, Longitude = tdLon.Value };
                            ScanCache.SaveShipAnchor(anchorBody, tdLat.Value, tdLon.Value);
                            ShipDepartureCrossed = false;
                        }
                    }

                    if (!string.IsNullOrEmpty(body) && body != CurrentBody && !backfill)
                    {
                        // A real Touchdown/ApproachBody tells us exactly where we are —
                        // clear the location-fix flag so future backfills can trust the cache
                        if (_awaitingLocationFix)
                        {
                            _awaitingLocationFix = false;
                            Log.Write($"Touchdown/ApproachBody: location fix received for '{body}' — clearing _awaitingLocationFix");
                        }
                        CurrentBody = body;
                        var loaded = ScanCache.LoadForBody(CurrentBody);

                        // Returning to the exact body we last left — restore the stashed
                        // in-memory state (which still has any incomplete scan progress)
                        // instead of the cache, which never carries incomplete scans.
                        bool restoredFromStash = string.Equals(body, _stashedForBody, StringComparison.OrdinalIgnoreCase);
                        List<ScannedOrganism> organismsForDisplay;
                        if (restoredFromStash)
                        {
                            organismsForDisplay = _stashedOrganisms!;
                            lock (ScannedOrganisms) { ScannedOrganisms.Clear(); ScannedOrganisms.AddRange(organismsForDisplay); }
                            lock (KnownGenera)      { KnownGenera.Clear();      KnownGenera.AddRange(_stashedGenera!); }
                            Log.Write($"Touchdown/ApproachBody: restored {organismsForDisplay.Count} stashed organisms for '{body}'");
                            _stashedOrganisms = null;
                            _stashedGenera    = null;
                            _stashedForBody   = "";
                        }
                        else
                        {
                            organismsForDisplay = loaded.Organisms;
                            lock (ScannedOrganisms) { ScannedOrganisms.Clear(); ScannedOrganisms.AddRange(organismsForDisplay); }
                            lock (KnownGenera)      { KnownGenera.Clear();      KnownGenera.AddRange(loaded.KnownGenera); }
                        }
                        ShipAnchor = loaded.ShipAnchor;
                        SrvAnchor  = loaded.SrvAnchor;
                        ShipDepartureCrossed = false;
                        // Rebuild CompletedGenera from completed organisms so sidebar Total Payout
                        // shows correctly after returning to a body with previous completed scans
                        lock (CompletedGenera)
                        {
                            CompletedGenera.Clear();
                            foreach (var o in organismsForDisplay.Where(o => o.IsComplete)
                                                 .GroupBy(o => o.Genus, StringComparer.OrdinalIgnoreCase)
                                                 .Select(g => g.First()))
                                CompletedGenera.Add(o);
                        }
                        lock (KnownGeoSites)    { KnownGeoSites.Clear();    KnownGeoSites.AddRange(loaded.GeoSites); }
                        // Prefer SystemBioPlanets / SystemGeoPlanets (FSS/DSS authoritative)
                        // over the body's own cache for counts — a body may have known
                        // signal counts before it has any cached scans. Lookup is keyed
                        // by full body name, so no stale-carry-over risk.
                        lock (_planetLock)
                        {
                            var bp = SystemBioPlanets.FirstOrDefault(p =>
                                string.Equals(p.FullBodyName, CurrentBody, StringComparison.OrdinalIgnoreCase));
                            BiologyCount = bp?.BioCount ?? loaded.BiologyCount;
                            var gp = SystemGeoPlanets.FirstOrDefault(p =>
                                string.Equals(p.FullBodyName, CurrentBody, StringComparison.OrdinalIgnoreCase));
                            GeologyCount = gp?.GeoCount ?? loaded.GeologyCount;
                        }
                        // Restore First Footfall from cache — game permanence, once true always true.
                        // Use direct assignment (not one-way OR) so we don't carry stale true
                        // from a previous body. SaveBodyMeta enforces sticky-true at the cache layer.
                        WasFootfalled = loaded.WasFootfalled;
                        SetDisplayedBody(CurrentBody);
                        BodyChanged?.Invoke(this, new BodyChangedEventArgs { BodyName = body, BioCount = BiologyCount, GeoCount = GeologyCount });

                        ReconcileFirstFootfallAsync(CurrentBody, "Touchdown/ApproachBody");
                    }
                    break;
                }

                case "Location":
                case "CarrierJump":
                {
                    var sys = obj.Value<string>("StarSystem") ?? "";
                    if (!string.IsNullOrEmpty(sys))
                    {
                        StarSystem = sys;
                        SystemPopulation = obj.Value<long?>("Population") ?? 0;
                        // Location/CarrierJump confirms system — clear the location-fix flag.
                        // Also extract the body name (present when OnFoot=true or landed) and
                        // trigger a targeted backfill to recover any incomplete scan dots from
                        // the previous journal. This covers: launched while on foot on a planet.
                        if (!backfill && _awaitingLocationFix)
                        {
                            _awaitingLocationFix = false;
                            var locBody = obj.Value<string>("Body") ?? "";
                            var bodyType = obj.Value<string>("BodyType") ?? "";
                            var locOnFoot = obj.Value<bool?>("OnFoot") ?? false;
                            var locHasLatLon = obj["Latitude"] != null && obj["Longitude"] != null;
                            // BodyType=="Planet" alone is NOT proof of being ON the planet — Location
                            // events report the nearest body even while in supercruise just passing by
                            // (no OnFoot, no Latitude/Longitude, often followed by StartJump/SupercruiseEntry).
                            // Require OnFoot=true OR Latitude/Longitude present to confirm the player is
                            // actually on the surface before treating this as the current body and
                            // triggering a backfill (which can otherwise pull stale scan data and
                            // incorrectly activate First Footfall for a planet never actually visited
                            // this session).
                            if (!string.IsNullOrEmpty(locBody) && bodyType == "Planet" && (locOnFoot || locHasLatLon))
                            {
                                CurrentBody = locBody;
                                Log.Write($"Location/CarrierJump: location fix received — on planet '{locBody}' in '{sys}', triggering backfill");
                                var locKnownSystem = sys;
                                Task.Run(() =>
                                {
                                    try
                                    {
                                        BackfillJournal(_currentJournalFile);
                                        // BackfillJournal may update StarSystem from older journal events
                                        // (e.g. FSDJumps to previous systems). Restore the confirmed system
                                        // from the Location event that triggered this backfill.
                                        if (!string.IsNullOrEmpty(locKnownSystem) &&
                                            !string.Equals(locKnownSystem, StarSystem, StringComparison.OrdinalIgnoreCase))
                                        {
                                            Log.Write($"Location backfill: restoring StarSystem to '{locKnownSystem}' (was corrupted to '{StarSystem}' by older journal events)");
                                            StarSystem = locKnownSystem;
                                        }
                                    }
                                    catch (Exception ex) { Log.Write($"Location backfill error: {ex.Message}"); }
                                });
                            }
                            else
                            {
                                Log.Write($"Location/CarrierJump: location fix received for system '{sys}' — clearing _awaitingLocationFix");
                            }
                        }
                    }
                    break;
                }
                case "LeaveBody":
                {
                    if (!backfill)
                    {
                        // Left the planet — clear display but keep cache in case we return.
                        // ScanCache never persists incomplete (not-yet-Analysed) organism scans,
                        // so stash the live in-memory state first (same pattern as PreviewPlanet's
                        // stash/restore) — otherwise an in-progress scan on the genus being worked
                        // when the player launched is silently lost the moment they touch back down
                        // on the same body, since the cache-only reload below has no record of it.
                        Log.Write($"LeaveBody: clearing display for '{CurrentBody}', cache preserved, stashing in-progress scans");
                        if (!string.IsNullOrEmpty(CurrentBody))
                        {
                            lock (ScannedOrganisms) _stashedOrganisms = ScannedOrganisms.ToList();
                            lock (KnownGenera)      _stashedGenera    = KnownGenera.ToList();
                            _stashedForBody = CurrentBody;
                        }
                        lock (ScannedOrganisms) ScannedOrganisms.Clear();
                        lock (KnownGenera)      KnownGenera.Clear();
                        lock (CompletedGenera)  CompletedGenera.Clear();
                        lock (KnownGeoSites)    KnownGeoSites.Clear();
                        BiologyCount          = 0;
                        GeologyCount          = 0;
                        CurrentBody           = "";
                        WasFootfalled         = false;
                        SetDisplayedBody("");
                        BodyChanged?.Invoke(this, new BodyChangedEventArgs { BodyName = "" });
                    }
                    break;
                }

                case "FSDJump":
                {
                    if (!backfill)
                    {
                        IsChargingJump = false;
                        _hyperspaceTargetAddr = 0;
                        // Arriving in the last system of the plotted route completes it.
                        if (_routeAnnouncedDest != 0 && (obj.Value<long?>("SystemAddress") ?? 0) == _routeAnnouncedDest)
                        {
                            _routeCompletedAt = DateTime.UtcNow;
                            _routeAnnouncedDest = 0;
                            _routeSeq++;
                            Log.Write("Route complete");
                            RouteChanged?.Invoke("COMPLETE", _routeAnnouncedJumps, Math.Round(_routeAnnouncedLy), _routeAnnouncedClasses);
                        }
                        _chargeStaleSetAtUtc = DateTime.UtcNow;
                        _loggedStaleChargeSuppress = false;
                        _chargeFlagStaleSinceArrival = true;
                        // FSDJump confirms the current system — clear the location-fix flag
                        if (_awaitingLocationFix)
                        {
                            _awaitingLocationFix = false;
                            Log.Write("FSDJump: location fix received — clearing _awaitingLocationFix");
                        }
                        var newSystem = obj.Value<string>("StarSystem") ?? "";
                        if (!string.Equals(newSystem, StarSystem, StringComparison.OrdinalIgnoreCase))
                        {
                            StarSystem = newSystem;
                            SystemPopulation = obj.Value<long?>("Population") ?? 0;
                            SystemArrivedAt = obj.Value<DateTime?>("timestamp") ?? DateTime.UtcNow;
                            Log.Write($"FSDJump arrival: '{newSystem}' arrivedAt={SystemArrivedAt:O} fsdTargetedAt={FsdTargetedAt:O} nextSystem='{CurrentDestination?.NextSystem}'");
                            // The Arrival moment (system name, star class). Raised before the arrival star's scan, so a First Discovery screen queues behind it.
                            string arrivalClass = obj.Value<string>("StarClass") ?? "";
                            if (arrivalClass.Length == 0 && string.Equals(_jumpStarSystem, newSystem, StringComparison.OrdinalIgnoreCase)) arrivalClass = _jumpStarClass;
                            SystemArrived?.Invoke(newSystem, arrivalClass);
                            // SystemMiningPlanets was missing from this clear — Bio/Geo sidebar
                            // sections correctly emptied on a jump, but Mining Sites kept
                            // showing the previous system's list until BackfillSystemPlanets
                            // happened to repopulate it (or never, if the new system had none).
                            lock (_planetLock) { SystemBioPlanets.Clear(); SystemGeoPlanets.Clear(); SystemMiningPlanets.Clear(); }
                            PlanetListChanged?.Invoke(this, EventArgs.Empty);

                            // New system — clear the previous system's star/planet info-panel
                            // state so it never bleeds into the new one.
                            CurrentStarDetail  = null;
                            _bodyScanDetails.Clear();
                            SystemBodyCount = 0;
                            _resolvedBodiesOrder.Clear();
                            // FSDJump itself names the arrival star ("Body"/"BodyType":"Star") —
                            // if we've already scanned it earlier this session (e.g. revisiting a
                            // system), Frontier won't re-fire the automatic arrival Scan event, so
                            // this is the only way CurrentStarDetail gets repopulated at all.
                            var arrivalBody = obj.Value<string>("Body") ?? "";
                            if (string.Equals(obj.Value<string>("BodyType") ?? "", "Star", StringComparison.OrdinalIgnoreCase) &&
                                !string.IsNullOrEmpty(arrivalBody) &&
                                _sessionBodyDetails.TryGetValue(arrivalBody, out var cachedStarDetail))
                            {
                                CurrentStarDetail = cachedStarDetail;
                                Log.Write($"FSDJump: restored cached star detail for revisited '{arrivalBody}'");
                            }
                            // Same reason for the rest of the system: the game does not re-send Scan events for bodies already scanned, so the System
                            // Scan window stayed empty on a revisit. Bring back every body of this system seen earlier this session.
                            string sysPrefix = newSystem + " ";
                            int restored = 0;
                            foreach (var kv in _sessionBodyDetails)
                            {
                                if (!kv.Key.StartsWith(sysPrefix, StringComparison.OrdinalIgnoreCase) &&
                                    !string.Equals(kv.Key, newSystem, StringComparison.OrdinalIgnoreCase)) continue;
                                _bodyScanDetails[kv.Key] = kv.Value;
                                restored++;
                            }
                            if (restored > 0) Log.Write($"FSDJump: restored {restored} known bodies for revisited '{newSystem}'");
                            // Targeting an already-known planet in a revisited system also needs
                            // its detail immediately (TargetedPlanetDetail/TargetedStarDetail now
                            // fall back to _sessionBodyDetails via GetBodyDetail — see field doc).
                            // The destination route is a different story: on an auto-plotted
                            // multi-jump route, the game can (and often does) fire the NEXT
                            // hop's FSDTarget mid-flight, BEFORE this FSDJump confirms arrival
                            // at the system it was already charging for. If CurrentDestination
                            // already points somewhere other than the system we just arrived
                            // in, it's that next-hop target — keep it. Only clear it when it's
                            // actually stale (pointing at the system we just reached, or empty).
                            if (CurrentDestination == null ||
                                string.IsNullOrEmpty(CurrentDestination.NextSystem) ||
                                string.Equals(CurrentDestination.NextSystem, newSystem, StringComparison.OrdinalIgnoreCase))
                            {
                                CurrentDestination = null;
                            }
                            // Sanity check for the "kept it, next-hop target raced ahead" branch
                            // above: if the system we just actually arrived in isn't ANYWHERE in
                            // that kept route's hop list, it isn't racing ahead of this arrival at
                            // all — it's a stale, unrelated route. This happens after restarting the
                            // game mid-route without reopening the galaxy map: NavRoute.json isn't
                            // rewritten until the map is opened, so LoadNavRoute (which normally
                            // detects "a different route is now plotted" by comparing the final
                            // destination) never gets a fresh signal, and the last-cached route
                            // (possibly from an earlier, already-finished journey) just keeps
                            // showing forever. FSDTarget/FSDJump still fire correctly without the
                            // map though, so this check is always available regardless. Wipes the
                            // on-disk cache too so it doesn't resurrect on the next app restart.
                            else if (CurrentDestination.FullRouteHops.Count > 0 &&
                                !CurrentDestination.FullRouteHops.Any(h => string.Equals(h.StarSystem, newSystem, StringComparison.OrdinalIgnoreCase)))
                            {
                                Log.Write($"FSDJump: arrived in '{newSystem}', which isn't in the cached route (stale — likely NavRoute.json hasn't refreshed since a game restart) — clearing");
                                CurrentDestination = null;
                                _routeCache = null;
                                RouteCache.Delete();
                            }
                            StarScanUpdated?.Invoke(this, EventArgs.Empty);
                            PlanetTargetUpdated?.Invoke(this, EventArgs.Empty);
                            DestinationUpdated?.Invoke(this, EventArgs.Empty);
                        }
                        // Clear old body cache on jump
                        if (!string.IsNullOrEmpty(CurrentBody))
                        {
                            Log.Write($"FSDJump: clearing cache for '{CurrentBody}'");
                            ScanCache.ClearBody(CurrentBody);
                        }
                        lock (ScannedOrganisms) ScannedOrganisms.Clear();
                        lock (KnownGenera)      KnownGenera.Clear();
                        lock (CompletedGenera)  CompletedGenera.Clear();
                        lock (KnownGeoSites)    KnownGeoSites.Clear();
                        BiologyCount          = 0;
                        GeologyCount          = 0;
                        CurrentBody           = "";
                        WasFootfalled         = false;
                        _pendingFirstFootfallBodies.Clear();
                        _stashedOrganisms     = null;
                        _stashedGenera        = null;
                        _stashedForBody       = "";
                        SetDisplayedBody("");
                        BodyChanged?.Invoke(this, new BodyChangedEventArgs { BodyName = "" });
                    }
                    break;
                }

                case "Music":
                    if (string.Equals(obj.Value<string>("MusicTrack"), "MainMenu", StringComparison.OrdinalIgnoreCase)) InMainMenu = true;
                    break;

                // Session (re)load - see _lastLoadGameAt for why the post-load route re-announcement must not count as a new target.
                case "LoadGame":
                    InMainMenu = false;
                    _lastLoadGameAt = obj.Value<DateTime?>("timestamp") ?? DateTime.UtcNow;
                    break;

                // Fires the moment a jump point is targeted in the system/galaxy map —
                // this is the DESTINATION-mode trigger, distinct from TargetedBody (which
                // is the in-system nav-panel planet target, read from Status.json above).
                // FSD spooling up for an actual hyperspace jump is a strong signal the player's
                // attention is moving to the next system, even if the in-system nav target
                // (e.g. the primary star) was touched more recently — bump FsdTargetedAt so the
                // STAR-vs-DESTINATION recency check in MainWindow.ComputeMode favors DESTINATION.
                // JumpType is "Supercruise" for a plain (or SCO-overcharged) supercruise entry —
                // that should NOT switch the panel, so only "Hyperspace" counts here.
                case "StartJump":
                {
                    var jumpType = obj.Value<string>("JumpType") ?? "";
                    if (string.Equals(jumpType, "Hyperspace", StringComparison.OrdinalIgnoreCase))
                    {
                        IsChargingJump = true;
                        if (!backfill) _hyperspaceTargetAddr = obj.Value<long?>("SystemAddress") ?? 0;
                        if (!backfill) { HyperspaceJumpStartedAt = DateTime.UtcNow; HyperspaceJumpStarted?.Invoke(); }
                        FsdTargetedAt = obj.Value<DateTime?>("timestamp") ?? DateTime.UtcNow;
                        if (!backfill) DestinationUpdated?.Invoke(this, EventArgs.Empty);
                    }
                    else if (!backfill && string.Equals(jumpType, "Supercruise", StringComparison.OrdinalIgnoreCase))
                        SupercruiseDriveFired?.Invoke();
                    break;
                }

                // The player cleared the plotted route / un-selected the next system: forget the destination so the
                // panel can fall back (e.g. to the radar while on a planet). A later NavRoute/FSDTarget rebuilds it.
                case "NavRouteClear":
                {
                    if (!backfill) OnRouteCleared();
                    _routeJsonAtClear = _lastNavRouteJson;   // the file may still hold the cleared route for a moment: ignored until it changes
                    CurrentDestination = null;
                    _lastNavRouteJson = null;
                    if (!backfill)
                    {
                        // A live clear is the player resetting the route: the next plotted route is a new trip (progress restarts), and if it goes
                        // to the same next system the game will NOT announce that target again (no FSDTarget), so the route itself has to supply it.
                        _routeClearedLive = true;
                        _routeCache = new RouteCacheData();
                    }
                    // The saved route cache is left alone: the game also writes NavRouteClear when a route simply ends or is replotted, and a new
                    // NavRoute/FSDTarget replaces the cache anyway.
                    if (!backfill) DestinationUpdated?.Invoke(this, EventArgs.Empty);
                    break;
                }

                case "FSDTarget":
                {
                    // Populated on backfill too (so a target set before app launch already
                    // shows), using the journal line's own timestamp rather than "now" so
                    // the PLANET-vs-DESTINATION "most recently targeted" comparison in
                    // MainWindow.ComputeMode reflects true in-game chronology, not replay time.
                    string prevTarget = CurrentDestination?.NextSystem ?? "";
                    CurrentDestination ??= new DestinationInfo();
                    CurrentDestination.NextSystem            = obj.Value<string>("Name") ?? "";
                    CurrentDestination.StarClass             = obj.Value<string>("StarClass") ?? "";
                    // Provisional only — Frontier's own RemainingJumpsInRoute field here has
                    // been observed to drift on a long auto-plotted route (confirmed against a
                    // real screenshot: it read 3 hops ahead of where NextSystem actually sits in
                    // the hop list, dimming three unvisited rows as if already passed). The
                    // EnsureRouteState call below is what's actually supposed to correct this
                    // via real index-matching — but LoadNavRoute only reaches it when
                    // NavRoute.json's own content has changed, which on a long route can sit
                    // unchanged across many real jumps (see its own comment), leaving this raw
                    // value uncorrected for a while. Calling EnsureRouteState directly here too,
                    // against whatever Hops are already cached, means the correction runs on
                    // every single FSDTarget — i.e. every real hop — not just when the file
                    // happens to change.
                    CurrentDestination.RemainingJumpsInRoute = obj.Value<int?>("RemainingJumpsInRoute") ?? 0;
                    // The game re-announces the active route target a short while after loading a session;
                    // that is not the player targeting a jump, so it must not bump FsdTargetedAt (which
                    // is what flips the app onto the Destination tab). The route data above still updates.
                    var fsdTargetTs = obj.Value<DateTime?>("timestamp") ?? DateTime.UtcNow;
                    bool startupAnnouncement = _lastLoadGameAt != default &&
                        (fsdTargetTs - _lastLoadGameAt).TotalSeconds is >= 0 and < 120;
                    // The game also repeats the same FSDTarget line on its own while descending or gliding to a planet. A repeat of the
                    // target we already have, with no panel open (GuiFocus 0) and the ship at a planet (latitude/longitude present), is not
                    // the player picking it, so it must not flip the app to the Destination tab once they have landed. In open space the
                    // same repeat IS how choosing the next system from the cockpit panel arrives (the route had already targeted it), so
                    // it still counts there.
                    bool sameTargetRepeat = prevTarget.Length > 0 &&
                        string.Equals(prevTarget, CurrentDestination.NextSystem, StringComparison.OrdinalIgnoreCase) &&
                        !backfill && CurrentStatus.GuiFocus == 0 && CurrentStatus.HasPosition;
                    // Recalling the ship from the surface makes the game announce the same FSD target again (real: 16:05:28 the route's next system re-sent, the ship landed 49 s later);
                    // with the ship away and the player on foot or in the SRV that is "Ship on Approach", not the player choosing a jump, so it must not flip the app to Destination.
                    bool shipRecall = ShipDepartureCrossed && !backfill && prevTarget.Length > 0 &&
                        string.Equals(prevTarget, CurrentDestination.NextSystem, StringComparison.OrdinalIgnoreCase) &&
                        CurrentStatus.HasPosition && (CurrentStatus.OnFoot || CurrentStatus.InSRV);
                    if (shipRecall) { ShipEvents.RaiseShipOnApproach(); sameTargetRepeat = true; }
                    if (!startupAnnouncement && !sameTargetRepeat) FsdTargetedAt = fsdTargetTs;
                    // TotalRouteJumps/TotalRouteLy are (re)derived from the persisted route
                    // cache inside LoadNavRoute -> EnsureRouteState, not tracked here.
                    LoadNavRoute();
                    if (CurrentDestination.Hops.Count > 0)
                        EnsureRouteState(CurrentDestination, CurrentDestination.Hops);
                    if (!backfill) DestinationUpdated?.Invoke(this, EventArgs.Empty);
                    break;
                }

                case "Loadout":
                {
                    // Populated on backfill too — the ship's jump range/fuel capacity from
                    // before app launch should already be available, not just after a fresh
                    // Loadout event (which only re-fires on ship/module changes).
                    CurrentDestination ??= new DestinationInfo();
                    CurrentDestination.MaxJumpRange = obj.Value<double?>("MaxJumpRange") ?? 0;
                    CurrentDestination.UnladenMass  = obj.Value<double?>("UnladenMass") ?? 0;
                    var fuelCap = obj["FuelCapacity"];
                    if (fuelCap != null)
                        CurrentDestination.FuelCapacityMain = fuelCap.Value<double?>("Main") ?? 0;
                    ParseFsdStats(obj, CurrentDestination);
                    RefreshJumpRangeFromStatus();
                    _hullHealth = obj.Value<double?>("HullHealth") ?? _hullHealth;   // the ship's hull at the moment, so the first hit is measured from the real level
                    if (!backfill) DestinationUpdated?.Invoke(this, EventArgs.Empty);
                    break;
                }

                // Hull health (0..1) tracked from the journal (Status.json has none). HullDamage fires on every hit; the animation plays once as the hull falls through
                // HullDamagedAt and again through HullCriticalAt (a single big hit past both plays only the critical one). Repairs and a new ship put it back to full.
                case "HullDamage":
                {
                    if (obj.Value<bool?>("Fighter") == true || obj.Value<bool?>("PlayerPilot") == false) break;
                    if (!backfill && CurrentStatus.InSRV) break;   // the SRV has its own hull, not the ship's
                    double now = obj.Value<double?>("Health") ?? -1;
                    if (now < 0) break;
                    double was = _hullHealth;
                    _hullHealth = now;
                    int level = now <= HullCriticalAt && was > HullCriticalAt ? 2 : now <= HullDamagedAt && was > HullDamagedAt ? 1 : 0;
                    if (level > 0 && !backfill)
                    {
                        Log.Write($"Hull {(level == 2 ? "critical" : "damaged")}: {was:P0} -> {now:P0}");
                        HullThresholdCrossed?.Invoke(level, was, now);
                    }
                    break;
                }

                case "RepairAll":
                case "Resurrect":
                    _hullHealth = 1;
                    break;

                case "Repair":
                {
                    var item = obj.Value<string>("Item") ?? "";
                    if (item.Equals("All", StringComparison.OrdinalIgnoreCase) || item.Equals("Hull", StringComparison.OrdinalIgnoreCase)) _hullHealth = 1;
                    break;
                }
            }
        }

        private int _cargoUsed = -1, _cargoCap = -1;
        private readonly object _cargoLock = new(); private string _cargoKind = "", _cargoName = ""; private int _cargoTonnes; private System.Threading.Timer? _cargoTimer;
        public event Action<string, string, int, int, int>? CargoMoved;   // ("COLLECT" or "DUMP", commodity, tonnes, hold used or -1, hold capacity or -1) the journal's CollectCargo / EjectCargo; a run of one commodity within 1.5 s is one event; live only

        private void QueueCargo(string kind, string name, int tonnes)
        {
            (string kind, string name, int tonnes)? flushNow = null;
            lock (_cargoLock)
            {
                if (_cargoTonnes > 0 && (kind != _cargoKind || name != _cargoName)) flushNow = (_cargoKind, _cargoName, _cargoTonnes);
                if (_cargoTonnes == 0 || flushNow != null) { _cargoKind = kind; _cargoName = name; _cargoTonnes = 0; }
                _cargoTonnes += tonnes;
                _cargoTimer?.Dispose();
                _cargoTimer = new System.Threading.Timer(_ => FlushCargo(), null, 1500, System.Threading.Timeout.Infinite);
            }
            // A different commodity arrived: the earlier run is sent now (the hold figure then already includes the new one, which is close enough for a one-line plate).
            if (flushNow is { } f) { Log.Write($"Cargo {f.kind.ToLowerInvariant()}: {f.tonnes} t {f.name}"); CargoMoved?.Invoke(f.kind, f.name, f.tonnes, _cargoUsed, _cargoCap); }
        }

        private void FlushCargo()
        {
            string kind, name; int tonnes;
            lock (_cargoLock)
            {
                if (_cargoTonnes == 0) return;
                kind = _cargoKind; name = _cargoName; tonnes = _cargoTonnes; _cargoTonnes = 0;
            }
            Log.Write($"Cargo {kind.ToLowerInvariant()}: {tonnes} t {name} (hold {_cargoUsed}/{_cargoCap})");
            CargoMoved?.Invoke(kind, name, tonnes, _cargoUsed, _cargoCap);
        }

        private void QueueBounty(string kind, string name, string victim, string awarder, long reward)
        {
            lock (_bountyLock)
            {
                if (_bountyCount == 0) { _bountyKind = kind; _bountyName = name; _bountyVictim = victim; _bountyAwarder = awarder; _bountyReward = 0; }
                _bountyCount++; _bountyReward += reward;
                _bountyTimer?.Dispose();
                _bountyTimer = new System.Threading.Timer(_ => FlushBounties(), null, 1500, System.Threading.Timeout.Infinite);
            }
        }

        private void FlushBounties()
        {
            string kind, name, victim, awarder; int count; long reward;
            lock (_bountyLock)
            {
                if (_bountyCount == 0) return;
                kind = _bountyKind; count = _bountyCount; name = _bountyName; victim = _bountyVictim; awarder = _bountyAwarder; reward = _bountyReward;
                _bountyCount = 0; _bountyReward = 0;
            }
            Log.Write($"{kind.ToLowerInvariant()} paid: {count} ('{name}', {victim}, reward {reward})");
            BountyPaid?.Invoke(kind, count, name, victim, reward, awarder);
        }

        private void QueueMission(string kind, string name, string faction, long reward)
        {
            (string kind, int count, string name, string faction, long reward)? flushNow = null;
            lock (_missionLock)
            {
                if (_missionCount > 0 && kind != _missionKind) flushNow = (_missionKind, _missionCount, _missionName, _missionFaction, _missionReward);
                if (_missionCount == 0 || flushNow != null) { _missionKind = kind; _missionName = name; _missionFaction = faction; _missionCount = 0; _missionReward = 0; }
                _missionCount++; _missionReward += reward;
                _missionTimer?.Dispose();
                _missionTimer = new System.Threading.Timer(_ => FlushMissions(), null, 1200, System.Threading.Timeout.Infinite);
            }
            if (flushNow is { } f) { Log.Write($"Missions {f.kind.ToLowerInvariant()}: {f.count} ('{f.name}', reward {f.reward})"); MissionsChanged?.Invoke(f.kind, f.count, f.name, f.faction, f.reward); }
        }

        private void FlushMissions()
        {
            string kind, name, faction; int count; long reward;
            lock (_missionLock)
            {
                if (_missionCount == 0) return;
                kind = _missionKind; count = _missionCount; name = _missionName; faction = _missionFaction; reward = _missionReward;
                _missionCount = 0; _missionReward = 0;
            }
            Log.Write($"Missions {kind.ToLowerInvariant()}: {count} ('{name}', reward {reward})");
            MissionsChanged?.Invoke(kind, count, name, faction, reward);
        }

        private static string CleanInternalName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return raw;
            raw = raw.TrimStart('$').TrimEnd(';');
            foreach (var prefix in new[] { "Codex_Ent_", "Codex_" })
                if (raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    raw = raw.Substring(prefix.Length);
            if (raw.EndsWith("_Name", StringComparison.OrdinalIgnoreCase))
                raw = raw.Substring(0, raw.Length - 5);
            return raw.Replace("_", " ").Trim();
        }

        // ---------------------------------------------------------------
        public static double DistanceMeters(double lat1, double lon1,
                                            double lat2, double lon2,
                                            double planetRadius)
        {
            if (planetRadius <= 0) planetRadius = 6_371_000;
            const double D2R = Math.PI / 180.0;
            double dLat = (lat2 - lat1) * D2R;
            double dLon = (lon2 - lon1) * D2R;
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                     + Math.Cos(lat1 * D2R) * Math.Cos(lat2 * D2R)
                     * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            return planetRadius * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        }

        public static double BearingDeg(double lat1, double lon1, double lat2, double lon2)
        {
            const double D2R = Math.PI / 180.0;
            double dLon = (lon2 - lon1) * D2R;
            double y    = Math.Sin(dLon) * Math.Cos(lat2 * D2R);
            double x    = Math.Cos(lat1 * D2R) * Math.Sin(lat2 * D2R)
                        - Math.Sin(lat1 * D2R) * Math.Cos(lat2 * D2R) * Math.Cos(dLon);
            return (Math.Atan2(y, x) * 180.0 / Math.PI + 360) % 360;
        }

        // ---------------------------------------------------------------
        public static string GetJournalDirectory()
        {
            IntPtr path = IntPtr.Zero;
            try
            {
                var guid = new Guid("4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4");
                SHGetKnownFolderPath(guid, 0, IntPtr.Zero, out path);
                var savedGames = Marshal.PtrToStringUni(path)!;
                var dir = Path.Combine(savedGames, "Frontier Developments", "Elite Dangerous");
                if (Directory.Exists(dir)) return dir;
            }
            catch (Exception ex) { Log.Error("Saved Games folder lookup", ex); }
            finally { if (path != IntPtr.Zero) Marshal.FreeCoTaskMem(path); }

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Saved Games", "Frontier Developments", "Elite Dangerous");
        }

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath(
            [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
            uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

        public void Dispose()
        {
            _disposed = true;
            // A pending batch timer would otherwise fire into a service that is gone.
            _buyTimer?.Dispose(); _baryTimer?.Dispose(); _afmuTimer?.Dispose();
            _heartbeat?.Dispose(); CatchUp.Touch();
            _cts.Cancel();
            _journalWatcher?.Dispose();
            _statusReady.Dispose();
        }
    }
}
