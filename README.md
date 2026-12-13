# Elite Bio Radar

A standalone portable Windows companion app for Elite Dangerous Odyssey.

Think of it as a cross between SRV Survey and EDDiscovery, but built to live on a second screen or monitor as a set of in-ship instruments and monitoring screens, instead of a separate tool or overlay.

The app is designed to run on a second monitor or touchscreen alongside the game.

**VR ready** — can be pinned in Meta Quest, Virtual Desktop, or any VR environment that supports pinning Windows applications into your playspace.

Latest Release can be found here: https://github.com/macrossmerrell/EliteBioRadar/releases

---

## Application Overview

![The radar as the third Bark Mounds sample completes](screenshots/live/radar-bio-third-sample.gif)

### New in 5.0

- **[Route fuel check](#star--planet--destination--deorbit--fss-scanner-info-panel)** on the Destination tab: what each jump burns, and the last fuel star you can reach
- **[Colour themes](#colour-themes)** for every window and animation
- **[System Scan](#system-scan-window)** side panels for stars as well as planets
- **[System Map](#system-map)** spread control, "worth a visit" marks and distance from you
- **Ship departure range** drawn in the SRV as well as on foot, and the ship's position restored after a restart

There are multiple windows you can use: the **main window**, which follows whatever you're doing (flying, landing, sitting in a system, mid-jump), and pop-out windows you open on demand from the top bar:

- **[System Scan](#system-scan-window)** — a dashboard of everything you've found in the current system
- **[System Map](#system-map)** — a live, rotatable orrery of the current system, with every scanned body where the game has it right now
- **[Scan Log](#scan-log--galactic-survey)** — a lifetime survey of everything you've ever found, anywhere
- **[Star Finder](#star-finder)** — a lookup tool for the nearest star of a chosen type (neutron star, black hole, white dwarf, and more)
- **[System Notifications](#animations)** — a second screen for the app's ~100 animations, so they can play beside the game instead of over the main window

Also built in: opt-in [EDSM upload](#edsm-integration), opt-in [screenshot conversion](#screenshot-conversion) from `.bmp` to `.png`, lifetime [earnings](#earnings-tracking) and per-trip [value tracking](#trip-value-tracking), and [session persistence](#session-persistence) so scan locations, First Footfall status, route progress and window positions survive a restart.

### Main window — six modes, one tab bar

The tab bar switches automatically between six modes based on what you're actually doing. Click a tab to override it manually — it stays put until something real changes (a new target, a jump, landing).

A left-side **Biological & Geological Sites** panel and a right-side **Bio Survey** sidebar sit alongside, with per-organism payout figures, wiki links, and a First Footfall indicator.

#### 🛰️ RADAR

Your boots-on-the-ground and low-altitude instrument.

- **Organisms** — colony-exclusion range rings, with scan dots that change colour through Log → Sample → Sample → Analyse
- **Geology** — markers for geological sites
- **Your ship** — a dashed departure range ring, on foot and in the SRV, so you know how far you can wander before it leaves
- **Ship events** — a chip at the top centre announces what you just did: gear, lights, cargo scoop, hardpoints, night vision, SRV drive assist and brake, boarding, liftoff and more
- **Hazards** — on foot, a chip shows overheating, freezing, low oxygen or low health, with the live reading until the danger passes

![Radar with three colony rings](screenshots/live/radar-bio-three-sites.png)

#### ☀️ STAR

A live, shader-drawn star, with dedicated looks for white dwarfs, neutron stars and black holes.

- Class, solar mass, age, temperature, radius, rings and habitable zone
- A "fuel scooping" title while you're scooping

| Star tab | While scooping |
|---|---|
| ![Star tab](screenshots/main-star.png) | ![Star tab while scooping](screenshots/live/fuel-scooping-star-tab.png) |

#### 🪐 PLANET

A live, GPU-rendered planet instead of a flat icon.

- **Rendering** — gas giants, thick-atmosphere, landable and airless worlds (including rocky ice) and rings are drawn by pixel shaders, with craters and rays, frost, atmosphere glow scaled to surface pressure, and colour that follows the light of hot blue-white stars. See [Planet rendering](#planet-rendering)
- **Details** — class, gravity, atmosphere, bio / geo / mining signal counts, scan-state tag, and DSS composition once mapped
- **"D" and "M" badges** — someone else discovered or mapped the body first. Both are checked against your own journal history, so your own work is never credited to another commander
- **Gravity Warning** — optional caution colour once a landable body's gravity reaches the threshold you set

On software-only rendering it falls back to the older CPU render.

![Planet tab](screenshots/main-planet.png)

#### ⛛ DEORBIT / ⤒ LAUNCH

Takes over while you're descending or launching.

- A glide-path scene using the same rendered planet as the Planet tab
- The ship follows your telemetry-derived altitude and vertical speed, not a fixed-length animation
- Holds on a neutral state until it knows which direction you're going
- A **hyperspace jump from a planet** plays here too: target alignment and lock, charge ring, 3-2-1-0 countdown, then the flash and tunnel until you arrive

![Deorbit scene](screenshots/live/deorbit.png)

#### 📡 FSS SCANNER

Takes over while the FSS scanner is open.

- An orbital overview: star at the centre, every resolved planet on a distance-ranked ring
- Zooms into a planet's moons once you resolve one
- A manifest sorted by real designation (stars first, then planets by star letter and number)

![FSS scanner tab](screenshots/live/fss-scanner.png)

#### 🧭 DESTINATION

Your plotted route. It appears when you choose the next system from a planet or the cockpit panel; clearing the route sends a planet back to the radar.

- Live jump range from your ship's actual stats and current fuel
- The full route, with a hop counter and progress bar that survive a restart
- A fuel check for every jump ahead

![Destination tab](screenshots/main-destination.png)

---

## Application Features

### Radar
- **North-up display** — ship always centred, North always at the top
- **Heading arrow** — shows your current facing direction
- **Colony range rings** — solid border with diagonal-hatched fill per organism showing the species exclusion zone (minimum distance between scans of the same genus), colour-matched to the scan dot
- **Scan animation** — optional expanding pulse effect that sweeps outward from the centre, lighting up each range ring as it passes
- **Mouse-wheel zoom** — 100m to 10km range
- **Auto-scale mode** — automatically zooms to keep all active scan sites in view (ignores completed grey dots)
- **Scan dot colours:**
  - 🔵 Blue — first scan (Log)
  - 🟢 Green — second scan (Sample)
  - 🟠 Orange — third scan (Sample) — turns grey when Analyse completes
  - ⚫ Grey — fully logged, shown as a faint reference marker
- **Off-screen indicators** — dots outside the current zoom range are clamped to the radar edge
- **Geological scan markers** — discovered geological sites are shown on the radar as distinct markers separate from biological scan dots
- **Ship event chip** — a small chip at the top centre of the radar announces ship, SRV and suit events as they happen (landing gear, headlights, cargo scoop, hardpoints, flight assist, silent running, shields, night vision, SRV drive assist / brake / high beam, boarding and leaving the ship or SRV, liftoff and touchdown, low fuel, overheating, being interdicted). Events queue so none is lost, with a tone for each (on, off, movement, caution, danger).
- **On-foot hazard chip** — while on foot, an overheating, freezing, low-oxygen or low-health condition stays on screen with its live reading (temperature in K, oxygen and health as a percentage) until it clears, with cold shown in blues and heat in ambers and reds that deepen with severity; an **Injury Detected** event fires when your health drops.
- Automatically takes over the info panel the instant Latitude/Longitude becomes available (on foot, ship on the surface, SRV, etc.)
- **Ship and SRV markers** — where you left them, with the ship departure range ring shown as you near it, on foot or in the SRV. A recall or departure that happened while the app was closed is picked up from the journal at startup

| On approach | Landed | Departure range |
|---|---|---|
| ![Radar on approach](screenshots/live/radar-approach.png) | ![Radar after landing](screenshots/live/radar-landed.png) | ![Ship departure range ring](screenshots/live/radar-departure-ring.png) |

### Star / Planet / Destination / Deorbit / FSS Scanner Info Panel
The RADAR tab only means something while you have Lat/Long. The rest of the time — supercruise, sitting in a system, cruising between jumps, descending or launching, or scanning with the FSS — five other modes fill the same space instead of leaving it blank.

- **Full-width tab bar** — RADAR / STAR / PLANET / DESTINATION, spanning the entire app width. The RADAR and STAR tabs relabel themselves to DEORBIT/LAUNCH and FSS SCANNER while those modes are active, and clicking them always takes you back to whichever of the pair is actually current.
- **Automatic switching**, based on live game state:
  - **DEORBIT/LAUNCH** wins while you're descending toward or launching from a body but don't yet have (or have just lost) a real ground position
  - **RADAR** wins the instant Lat/Long is available (landing always takes priority)
  - **FSS SCANNER** wins while the FSS scanner is open
  - **DESTINATION** wins the instant the FSD starts charging for a real hyperspace jump from open space — read directly from `Status.json`, so it's immediate, and never triggers for a plain or SCO-boosted supercruise charge. A hyperspace charge that begins on or just above a planet gets the jump scene on the DEORBIT / LAUNCH tab instead (see below)
  - **STAR** or **PLANET** shows whichever body is currently targeted (including a secondary/tertiary star, or a nav-panel signal resolved to its real parent body)
  - Falls back to **STAR** (the primary star) when nothing else applies
  - **Click any tab manually** to override the automatic choice — it stays there until a genuine new event clears the override, so you can check something on another tab and it won't snap back on its own
- **STAR tab** — class (with common name, e.g. "M (Red Dwarf)"), solar mass, age, surface temperature, radius, rings (correctly excludes asteroid belts, which report as a "ring" on the star's own scan but aren't one), and habitable zone. A dim star (a brown dwarf) that genuinely carries a real ring gets it rendered the same way a ringed gas giant does, not just named in the text
- **PLANET tab** — a rendered scene for gas giants and every terrain-family class (High Metal Content, Icy, Rocky, Rocky Ice, Water World, Metal Rich, Earthlike, Ammonia World): procedural craters and fissures, material-tinted surface, real ring geometry when present, and an atmosphere glow scaled to actual surface pressure. Also planet class (short-form for gas giants, e.g. "Water Giant"), gravity, atmosphere, surface temperature, bio/geo/mining signal counts, landable flag, and a scan-state tag (`AUTOSCAN` / `DETAILED` / `MAPPED`)
  - **Gravity Warning** — optional, off by default: set a G threshold in Settings and a landable body's gravity value turns a caution colour with a "HIGH GRAVITY" chip once it's met or exceeded
  - **Composition callout** — once DSS-mapped, a line above the planet reveals Ice/Rock/Metal percentages
  - **Discovery/mapped indicators** — shows whether the body was discovered or DSS-mapped by another commander before you
  - Shows whichever body is targeted, or the one you're standing on if nothing is targeted
  - **Asteroid belt clusters** get one of five pieces of dedicated belt artwork, randomly assigned per belt and kept stable
  - **Nav-panel signals** (e.g. a Planetary Mining Location Signal) resolve to their real parent body instead of jumping to the primary star
- **DEORBIT / LAUNCH tab** — a glide-path scene using the same rendered planet as the Planet tab, fixed gates the ship flies through, and a ship position driven by telemetry-derived altitude and vertical speed rather than a fixed timer. Holds on a neutral "resolving" state until it knows the direction and the body's scan detail has resolved, so it doesn't flash the wrong scene
- **FSS SCANNER tab** — an orbital overview: star at centre, every resolved planet on a distance-ranked ring (more rings as the system has more planets to spread across), with a manifest list of every body and its signal counts. Resolving a moon zooms into that planet's own local moon view
- **DESTINATION tab**:
  - **Jump range** calculated live from your FSD's actual stats, current fuel, and ship mass — not the stale figure from the last Loadout event
  - Fuel level, next-jump distance, remaining/total route distance, a jump counter (e.g. `HOP 6 / 33`), progress bar
  - **Full route history** — the entire route, not just what's left, already-passed hops dimmed; columns for jump, system, fuel star (a drop, struck through where you can't scoop), distance and **fuel need**
  - **Fuel check** — a fuel line under the route progress shows what the next jump burns and what's left after it, using the game's FSD formula. When the tank can't cover the route, the last scoopable star you can reach is marked and a **LAST FUEL STAR** warning shows as you head to it (**NO FUEL STAR IN RANGE** if there is none)
  - The Bio Sites panel closes on this tab to give the route the width
  - Auto-scrolls to your current position, scroll up freely to review earlier systems
  - **Persists across restarts** — cached to disk (`EliteBioRadar.route.json`) and matched by final destination

### System Scan window
A dashboard for the current system, opened from the top bar, with a card for every scanned body.

![System Scan window](screenshots/system-scan.png)

- **Planet side panel** — click a card for the body's physical figures, composition, value, surface signals and biology progress, and materials
- **Star side panel** — click a star's header line or card for its class, temperature, mass, radius, luminosity, age, habitable zone, frost line, any shared orbit and everything orbiting it
- **Look feedback (development tool)** — the planet panel's **render looks right** / **needs work** / **looks wrong** buttons are used for tuning the planet renders during development. Marks are saved to log files on your PC and are not sent anywhere

| Planet panel | Star panel |
|---|---|
| ![System Scan planet panel](screenshots/system-scan-planet.png) | ![System Scan star panel](screenshots/system-scan-star.png) |

- **Real render per card** — planets, moons and stars drawn with the same shaders as the Planet tab (rings and all); each star card also shows its distance from the primary star
- **Class, habitable-zone and "high value" chips** on every card
- **Mapped marker** — a body you've DSS-mapped gets a small tilted orbit ring around its thumbnail
- **All-scanned badge** — the leaf badge turns gold with a green check once every biological signal on a body is fully sampled
- **Revisited systems** — jumping back to a system you've already scanned restores its bodies (the game doesn't re-send scans for bodies you already have)
- **Colored outlines** for terraformable, water world, earthlike, and ammonia-world bodies, plus habitable-zone placement
- **Bio/geo/mining signal badges** with hover tooltips
- **Material chips** — hover for a full surface-material breakdown; your raw-material stock is read from the journal, so materials you're already capped on can be hidden ("Hide Full Mats")
- **Mining signal targeting** — selecting a Planetary Mining Location Signal in the nav panel resolves to its real parent planet and shows a dedicated illustration
- **Current value updates live** as bodies get scanned and mapped
- **Discovery and mapping notifications** — "D" and "M" badges for bodies already discovered or mapped by another commander
- **Binary/trinary grouping** — genuinely co-orbiting bodies bracketed together with a labeled connector line, including the stars themselves; an orbiting star with no bodies of its own is folded into its parent's section as a compact card instead of getting a whole separate one
- **Barycenter Orbit / Parent Not Yet Scanned** sections for bodies with no clean single scanned parent
- **Ring class chips** — "rocky rings" / "icy rings" / "metallic rings" / "metal rich rings" on any card that actually carries them
- **Gravity Warning chip** — same threshold as the Planet tab, on any landable body that meets or exceeds it
- **FSD injection material notification** — a color-coded chip (orange/blue/green for Basic/Standard/Premium) showing whether the system carries every material for that synthesis recipe; shows only the best one you qualify for
- **Trip value tracking** — a running credit total since the last reset, with **Import Trip Data** to backfill it from journal history without double-counting
- **EDSM status chip** — click to jump straight to EDSM settings on the main window
- Toggle between "Notable Only" and every scanned body, hide/show asteroid belts

### System Map
A live orrery of the current system, opened from the orbit icon in the top bar.

![System Map](screenshots/system-map.png)

- **Spread** — steps the distance scale from full log compression towards true spacing
- **Worth a visit** — bodies with species or geological sites left, First Footfall or a valuable first map get a halo, listed on their card, along with the straight-line distance from you

- **Real orbits** — each body is placed from its own `Scan` orbit (size, eccentricity, tilt, orientation, period and where it was on the orbit when scanned), carried forward to the present, so the map matches the game. Binary and co-orbiting pairs circle their shared barycentre, using the game's `ScanBaryCentre` data; where that hasn't been recorded the centre is estimated and its orbit drawn dashed
- **Compressed distances** — distances use a log scale, with a separate smaller scale for moons, so a moon a few thousand km out and a companion star thousands of light-seconds away fit on one screen; orbit shapes, tilts and positions stay true. Distance rings mark 10, 100, 1k and 10k Ls
- **Levelled view** — the game measures orbital tilt against its own fixed frame, so whole systems often come out near 90°; the map lays the system's average orbital plane flat so it opens face-on
- **Controls** — drag to rotate, mouse wheel to zoom toward the cursor, right-drag to pan, click a body to select it, double-click a body to fly to it and follow it (zooming in on its moons), double-click empty space to reset; **Fit** shows the whole system again
- **Time controls** — **Live** (real time), then 10 min, 30 min, 1 h, 4 h, 8 h, 1 day and 10 days per second; **Now** returns to live positions
- **Labels** — body name, moon count (`+3`), biological signal count (`◆4`) and **FF** where First Footfall is still open; your current body gets a pulsing **YOU** ring
- **Info card** — class, gravity, temperature, atmosphere, distance from arrival, orbit size, eccentricity, inclination, period, bio/geo signals and moons of the selected body
- Updates as you scan more bodies and follows you to the next system. Only scanned bodies appear — honk and FSS-scan to fill it in
- Window position and size are remembered

### Animations
Short full-panel animations that mark game events, routed to one or both of two surfaces: the main window and the **System Notifications** window (a resizable window of its own, for a second monitor or a spot beside the game).

- **Driven by your game** — animations are triggered and filled in from the files Elite Dangerous writes as you play (the journal, `Status.json`, `NavRoute.json` and `Market.json`), so the names, figures and what happens on screen reflect your ship, system and actions
- **Per-animation routing** — **Notification Settings** (from the Settings panel) lists every animation with a tick box for each window: both, either, or neither (off). Changes apply straight away, and **Play** previews any animation with sample data

![Notification Settings window](screenshots/notification-settings.png)

- **Queued, not lost** — animations queue behind each other; the hyperspace jump and arrival play at once over anything else, and ambient ones such as fuel scooping play underneath the queue for as long as they last
- **Live atmosphere scenes** — descent, climb-out and hyperspace jump from an atmosphere follow the ship's state for as long as the phase lasts
- **Coverage**, by group:
  - **Jump** — hyperspace departure and arrival, supercruise entry/exit, overcharge, supercruise assist, neutron/white-dwarf supercharge, fuel scooping, route plotted/cancelled/complete, fleet carrier jumps and management
  - **Discovery and exploration** — first discovery of a system, discovery scan (honk), FSS complete, signals found, planet mapped, binary pair charted, planet held as nav target, codex entries, materials, data links, nav beacons, signal sources, synthesis, exploration and exobiology data sold, screenshots
  - **Surface** — landed, lift-off, first footfall, ship touched down / dismissed / recalled, SRV deployed and recovered, boarding and disembarking, settlements, suit loadouts
  - **Biology** — organism samples 1/2/3 and genus complete, colony range left and entered
  - **HUD** — landing gear, hardpoints, cargo scoop, headlights, night vision, shields, flight assist, silent running, combat and analysis mode, SRV drive assist, handbrake and turret, low fuel, overheating, extreme heat or cold, low oxygen or health, hull damage, mass lock, FSD cooldown, interdiction, fighters, wings and crew, rank up, engineering and tech broker unlocks, ship destroyed
  - **Docking and stations** — docking requests, docked, station services, modules, ships, suits and weapons, storage, taxis
  - **Missions, cargo and combat** — missions, community goals, cargo, trade, mining, limpets, search and rescue, vouchers, bounties and bonds, crimes, target scans, cockpit breach, self destruct, AFMU repairs
  - **Commander** — game start and exit, friends and messages, squadron, Powerplay, lifetime milestones, a flight log of the session when you exit, and a **While you were away** summary of what the journal recorded while the app was closed

#### Live scenes

Recorded in game.

| | |
|---|---|
| ![Deorbit scene](screenshots/live/deorbit.gif)<br>Descent to a planet | ![Fuel scooping](screenshots/live/fuel-scooping.gif)<br>Fuel scooping |

The rest are previews from Notification Settings, with sample names.

#### Firsts

| | |
|---|---|
| ![First discovery](screenshots/animations/01-firsts/first-discovery.gif)<br>First discovery | ![First footfall](screenshots/animations/01-firsts/first-footfall.gif)<br>First footfall |

#### Travel

| | |
|---|---|
| ![Hyperspace jump](screenshots/animations/02-travel/hyperspace-jump.gif)<br>Hyperspace jump | ![Arrival in a system](screenshots/animations/02-travel/arrival.gif)<br>Arrival in a system |
| ![Route plotted](screenshots/animations/02-travel/route.gif)<br>Route plotted | ![FSD supercharge](screenshots/animations/02-travel/supercharge.gif)<br>FSD supercharge |

#### Surface and vehicles

| | |
|---|---|
| ![Landed](screenshots/animations/03-surface-and-vehicles/landed.gif)<br>Landed | ![Lift-off](screenshots/animations/03-surface-and-vehicles/liftoff.gif)<br>Lift-off |
| ![Disembark](screenshots/animations/03-surface-and-vehicles/disembark.png)<br>Disembark | ![SRV recovered](screenshots/animations/03-surface-and-vehicles/srv.png)<br>SRV recovered |

#### Exploration

| | |
|---|---|
| ![Discovery scan](screenshots/animations/04-exploration/discovery-scan.gif)<br>Discovery scan | ![Planet mapped](screenshots/animations/04-exploration/planet-mapped.gif)<br>Planet mapped |
| ![Signals found](screenshots/animations/04-exploration/body-signals.png)<br>Signals found | ![New codex entry](screenshots/animations/04-exploration/codex-entry.png)<br>New codex entry |

#### Biology

| | |
|---|---|
| ![Organism sample](screenshots/animations/05-biology/organism-scan.gif)<br>Organism sample | ![Exobiology data sold](screenshots/animations/05-biology/exobiology-sold.gif)<br>Exobiology data sold |
| ![Colony range cleared](screenshots/animations/05-biology/colony-range.png)<br>Colony range cleared |  |

#### Combat

| | |
|---|---|
| ![Interdiction](screenshots/animations/06-combat/interdiction.gif)<br>Interdiction | ![Under attack](screenshots/animations/06-combat/combat-alert.png)<br>Under attack |
| ![Bounty claimed](screenshots/animations/06-combat/bounty.png)<br>Bounty claimed |  |

#### Ship controls

| | |
|---|---|
| ![Landing gear](screenshots/animations/07-ship-controls/landing-gear.gif)<br>Landing gear | ![Hardpoints](screenshots/animations/07-ship-controls/hardpoints.png)<br>Hardpoints |
| ![Night vision](screenshots/animations/07-ship-controls/night-vision.png)<br>Night vision |  |

#### Ship alerts

| | |
|---|---|
| ![Low fuel](screenshots/animations/08-ship-alerts/low-fuel.png)<br>Low fuel | ![Overheating](screenshots/animations/08-ship-alerts/overheat.png)<br>Overheating |
| ![Shields up](screenshots/animations/08-ship-alerts/shields.png)<br>Shields up |  |

#### Cargo and trade

| | |
|---|---|
| ![Mining](screenshots/animations/09-cargo-and-trade/mining.png)<br>Mining | ![Cargo sold](screenshots/animations/09-cargo-and-trade/trade-profit.png)<br>Cargo sold |

#### Missions

| | |
|---|---|
| ![Mission accepted](screenshots/animations/10-missions/mission.png)<br>Mission accepted | ![Community goal](screenshots/animations/10-missions/community-goal.png)<br>Community goal |

#### Stations

| | |
|---|---|
| ![Docked](screenshots/animations/11-stations/docked.gif)<br>Docked | ![Docking requested](screenshots/animations/11-stations/docking-request.png)<br>Docking requested |

#### Commander

| | |
|---|---|
| ![Rank up](screenshots/animations/12-commander/rank-up.gif)<br>Rank up | ![Engineer unlocked](screenshots/animations/12-commander/engineer.png)<br>Engineer unlocked |

### Biological & Geological Sites Panel (left toggle — "Bio Sites Sidebar")
- Lists every planet in the current system with biological signals
- Populated from FSS and DSS scans, backfilled from journal history — including planets scanned in previous sessions
- Shows short body name and bio signal count — e.g. `▶ A 4 (3)`
- Current body highlighted with a `▶` indicator
- Planet names go grey once all biology on that body is fully logged
- **Click any planet** to preview its bio data in the Bio Survey sidebar
- **Geological sites section** — when **Show Geological Sites Info** is enabled, a second list appears showing short body name, geo signal count, and sites already discovered — e.g. `A 4 a (3) — 1 found`
- **Mining sites section** — a third list for bodies with mining signals
- All three lists sort by real planet/moon designation order (including secondary-star-prefixed bodies like "B 6"), not alphabetically
- Toggle via **Show Bio Sites Sidebar** in settings — stays mounted across the modes, except on the DESTINATION tab

### Bio Survey Sidebar (right)
- Lists all biology types on the current planet
- Populated from DSS (`SAASignalsFound`) with genus names
- Shows while orbiting a targeted planet (before landing) — unknowns shown if genus names not yet available
- Unknown slots shown as `? Unknown` until DSS is completed
- Each entry shows:
  - **Genus name (underlined and clickable)** — opens a browser to the Elite Dangerous Wiki page for that organism
  - Species name once identified
  - `Payout:` or `FF Payout:` with the expected credit value
  - Pip indicators showing scan progress (blue → green → orange)
- Completed organisms remain listed with all pips filled
- **First Footfall indicator** at the top — `✓ First Footfall` (gold) or `○ First Footfall` (dim)
- **Total Payout** shown at the bottom — only appears once all organisms on the planet are fully scanned
- **GEO SURVEY section** — when **Show Geological Sites Info** is enabled, lists each known geological site with a clickable wiki link
- Scrollable with a slim 6px scrollbar

### Top Bar
- Current system name
- Current body name (or targeted body when in orbit)
- BIO counter — completed/total (e.g. `2/3`)
- Current zoom scale with scroll hint
- **POTENTIAL:** — total possible payout for the current planet
- **System Scan icon** — opens the [System Scan window](#system-scan-window)
- **System Map icon** — opens the [System Map](#system-map)
- **System Notifications icon** — opens the second animation window (see [Animations](#animations))
- **Scan Log icon** — opens the [Scan Log — Galactic Survey](#scan-log--galactic-survey) window
- **Star Finder icon** — opens the [Star Finder](#star-finder) window
- **⚙ Settings** — see [Settings](#settings--gear-icon)

### Bottom Bar
- Live latitude, longitude, heading, and altitude
- Nearest tracked organism name and distance
- Scan progress pips for the active genus
- **EARNED:** — cumulative total earnings

### Earnings Tracking
- Records credit value of every completed bio scan
- Accounts for **First Footfall** (5× payout multiplier) — confirmed at the moment you Disembark
- Persists across sessions in `EliteBioRadar.earnings.json`
- Settings panel options:
  - **Scan All Journals** — replaces the current total with a full recalculation from all journal history
  - **Scan Date Range** — same as above but limited to journals between two dates
  - **Clear Earnings** — reset to zero (can be restored by scanning journals again)

> **Important:** Each journal scan **replaces** the stored total — it does not add to it. Running the same scan twice will not double the amount. If you want to add a new date range on top of an existing total, use Clear first, then scan the combined range.

### Trip Value Tracking
A separate, resettable "how much has this exploration trip earned so far" total, shown on the System Scan window's Trip Scans bar — independent of the lifetime Earnings total above (which tracks bio-organism sales specifically).

- Updates live as you scan and map bodies, using the same value estimate the System Scan cards show
- **Start New Trip** resets it to zero without touching lifetime Earnings
- **Import Trip Data** rebuilds/backfills it from journal history — all journals, or a chosen date range — merging in by body so nothing already counted gets doubled
- Elapsed time since the trip started is shown in months/days/hours/minutes, whichever two units apply
- Persists across restarts in its own file, unaffected by Earnings' Scan All / Clear actions

### Scan Log — Galactic Survey
A separate browsable window (opened from the **Scan Log icon** in the top bar) covering everything you've ever scanned — not just the current body — organized by real in-game galactic region using an offline boundary map, so results are complete even for systems where nothing happened to get logged as a personal first discovery.

![Scan Log window](screenshots/scan-log.png)

- **Six tabs**: Biology, Geology, Stellar, Worlds, Phenomena, and Journals
- **Group By toggle** on every tab — flip between grouping by Region or by the tab's own type (Genus, Site Type, Star Class, Planet Type, Category)
- **Biology tab** — lifetime organism counts by genus and species, with each species' last scanned location
- **Geology tab** — every geological site ever found, grouped by feature type, showing the first-discovery credit bonus earned for each site
- **Stellar tab** — every star you've scanned, grouped by class, split into First Discovery and Already Catalogued; neutron stars and black holes get a ✦ marker
- **Worlds tab** — every planet you've scanned, grouped by class, with Earthlikes shown in bold; Terraformable-only and Footfalled-only filters, plus a First Footfall breakdown
- **Phenomena tab** — Notable Stellar Phenomena finds (Anomalies, Mineral Formations, Molluscs, Plants, Seed Pods), matching the game's own Codex breakdown
- **Lifetime / Date Range / Since-date filter** — a persistent range picker above every tab
- **Journals tab** — **Scan All** rebuilds the entire library from your full journal history in well under a minute; **Clear** wipes it for a fresh rebuild. Neither touches your actual Elite Dangerous journal files
- Opens as a separate window without disturbing the live radar/info panel underneath

### EDSM Integration
Opt-in, off by default — no data leaves your PC until you enable it in Settings.

- **Live upload** — journal events are submitted to EDSM as you play, with your current ship correctly attributed
- **Background sync** — runs quietly on every app start, catching up roughly the last 2 days of journal history
- **Sync Journals to EDSM button** — runs the same sync on demand
- **Commander Name / API Key** fields — found at edsm.net → Commander Settings → API
- Reachable directly from the System Scan window's own EDSM status chip

### Screenshot Conversion
Opt-in, off by default — needs a real screenshots folder configured (the journal's own screenshot event only ever reports a relative in-game path, never where the game actually saves them on disk).

- **Live conversion** — watches for a new screenshot as you play, waits for the game to finish writing it, converts `.bmp` to `.png`, then deletes the original once the `.png` is confirmed saved
- **Toast notification** — a brief "Screenshot converted" popup on the main window when one finishes
- **Source / destination folders** — pick where Elite saves screenshots and (optionally) a separate folder for the converted PNGs; leave the destination blank to convert in place
- **Convert Existing Screenshots button** — sweeps the source folder for any leftover `.bmp` files right now, not just new ones

### Star Finder
A pop-out window (opened from its own top-bar icon) for finding the nearest star of a chosen type relative to your current system.

| Results | Star types |
|---|---|
| ![Star Finder results](screenshots/star-finder.png) | ![Star Finder type list](screenshots/star-finder-types.png) |

- **Star type dropdown** — curated from the canonical Elite Dangerous journal star-type list: Neutron Star, Black Hole, Supermassive Black Hole, White Dwarf, Wolf-Rayet, Herbig Ae/Be, T Tauri, Carbon, Brown Dwarf, every main-sequence class (O through M), and each class's supergiant/giant variant as its own separate entry
- **Closest count** — how many results to return (up to 50)
- Resolves your current system's galactic coordinates via EDSM (works even for a procedurally-named system nobody has visited yet), then queries [Spansh](https://spansh.co.uk)'s galaxy database, sorted by distance
- Each result shows system name, distance, and region, with a **Copy** button per row and a **Copy All** for the whole list
- Copy the system name and paste it into the in-game galaxy map's search box to plot your own route — the app has no way to plot or push a route into Elite Dangerous directly, so this is a lookup-and-copy tool, not automation
- Read-only and user-triggered only — no background network activity, and not tied to the EDSM Integration opt-in above (this is a one-off coordinate lookup, not exploration-data upload/download)

### Colour Themes
Pick one under **Colour Theme** in Settings: Teal, Arctic, Black (OLED), Copper, Deep ocean, Elite orange, Emerald, Gold, Graphite, High contrast, Ice blue, Indigo, Magenta, Navy, Night vision, Purple or Red night. It repaints the windows and animations straight away. Bio, geo, footfall and warning colours, planet and star renders and the scenic animations keep their own colours. The screenshots here use Deep ocean.

### Settings (⚙ gear icon)

| Top of the panel | Further down |
|---|---|
| ![Settings, upper half](screenshots/main-settings.png) | ![Settings, lower half](screenshots/main-settings-lower.png) |

- Show Bio Survey Sidebar (right)
- Show Bio Sites Sidebar (left)
- Radar scan animation (expanding pulse effect)
- Show Geological Sites Info (adds the geological section to both sidebars)
- Auto Scale
- Default Scale (200m – 10km)
- Gravity Warning (enable toggle, threshold in G)
- Screenshot Conversion (enable toggle, source/destination folders, convert-existing button)
- Notification Settings (which window each animation plays on, with a Play preview)
- Earnings section with journal scan and clear options
- EDSM Integration (enable toggle, commander name, API key, manual sync)
- Colour Theme
- Diagnostics — **Refresh App State** forces a full journal re-read and state rebuild without restarting, after saving a [log snapshot](#log-snapshots)
- About (version, credits, links)

![About window](screenshots/about.png)

### Session Persistence
- Completed scan locations saved to `EliteBioRadar.cache.json`
- Incomplete scans always rebuilt from journal on startup — never stale
- Bio signal counts and genus names cached per body
- First Footfall status cached per body
- Biological Sites panel backfills from journal history across all sessions
- Planet bio and geo lists cleared and rebuilt cleanly on FSD jump to new system
- Returning to a previously scanned planet reloads completed scan history
- Window position and size restored on launch, with off-screen safety fallback
- All writes are atomic (written to a temp file, then swapped in), so a hard kill of the app or the game mid-write can't corrupt a data file

---

## Usage

1. Launch **EliteBioRadar.exe** — works before or after launching Elite Dangerous
2. Fly to a planet with biology signals
3. Point the **FSS scanner** at the planet to register signal counts
4. Perform a **Detailed Surface Scan (DSS)** to populate genus names in the sidebar
5. Land and begin scanning — dots appear on the radar as you scan each organism
6. The radar shows your position relative to all scan sites, with colony range rings to help plan your route between them
7. After the third scan, wait for the **Analyse** prompt — all dots go grey and the organism is logged

Along the way, open **System Scan** from the top bar for a dashboard of the whole system, **System Map** to see where everything is, or **Scan Log** for your lifetime survey.

### VR Usage
EliteBioRadar is a standard Windows application and works in any VR environment that supports pinning Windows apps into the playspace, including:
- **Meta Quest** (via Air Link, Virtual Desktop, or Meta PC app)
- **SteamVR** with desktop overlay tools
- Any headset using Windows Mixed Reality

Launch the app before entering VR, then pin or overlay it in your preferred position. The app's dark theme and high-contrast colour scheme are optimised for readability at typical VR overlay distances.

---

## Scan Sequence

The game writes four journal events per organism:

| ScanType | Dot Colour | Description |
|---|---|---|
| `Log` | 🔵 Blue | First interaction — fires on first-ever encounter of a species |
| `Sample` | 🟢 Green | Second location |
| `Sample` | 🟠 Orange | Third location |
| `Analyse` | ⚫ All grey | Completion — genetic sampler resets for next organism |

> **Note:** On planets where you've previously encountered a species, the `Log` event is skipped and the sequence starts at `Sample`.

If you abandon a scan mid-sequence and switch to a different organism, the incomplete dots turn grey as reference markers. When you return to scan that genus again, the grey dots clear and the sequence restarts from the beginning.

---

## Building from Source

Requires **.NET 10.0 SDK** (Windows only). See [BUILDING.md](BUILDING.md) for full instructions.

The source lives in `src\EliteBioRadar\`:

```
cd src\EliteBioRadar
dotnet restore
dotnet publish -c Release
```

Output: `src\EliteBioRadar\bin\Release\net10.0-windows\BioRadar-App\`

---

## How It Works

### Status.json polling
Elite Dangerous writes `Status.json` every ~250ms. The app polls every 300ms with a 500ms startup offset to avoid conflicts with other tools (e.g. Stream Deck plugins). Provides live lat/lon, heading, altitude, body name, fuel level, and the FSD's `Flags`/`Flags2` bits.

FSD hyperdrive charging (which drives the automatic switch to the DESTINATION tab) is read directly from `Flags2` bit 19 (`FsdHyperdriveCharging`) rather than the journal's `StartJump` event — that journal write can lag or occasionally not land promptly, while `Status.json` reflects the charge the instant it starts and clears the instant it stops. `Flags` bit 17 (`FsdCharging`) is set for both a real hyperspace charge and a plain supercruise charge and so isn't specific enough on its own; `Flags2` bit 19 only fires for an actual jump.

The same file also feeds the ship event chip and the on-foot hazard chip: `Flags` bits for gear, lights, cargo scoop, hardpoints, flight assist, silent running, shields, scooping, SRV drive assist / handbrake / high beam, night vision and low fuel; `Flags2` for on-foot state, cold / hot / very cold / very hot, low oxygen and low health; and, on foot, the suit's `Temperature`, `Oxygen` and `Health`. Every flag change is edge-triggered, so starting the app or switching between ship, SRV and on foot never announces the current state of the switches.

### NavRoute.json / route persistence
`NavRoute.json` only ever shows the route from your current position onward — it shrinks every jump and never lists hops already passed. Its **last** entry (the final destination) is the one thing that stays constant for a route's entire lifetime, so it's used as the identity key for the persisted route cache (`EliteBioRadar.route.json`): as long as the final destination still matches, the cached full route/hop position/total distance are reused; the moment it changes, that's treated as a new route and the cache resets.

### Nav-panel signal resolution
A signal picked in the nav panel (e.g. a Planetary Mining Location Signal) reports a `Destination.Name` like `$SAA_Unknown_Signal:#type=$PlanetaryMiningLocation_Name;:#index=13;` — not a real body name. The app matches this pattern, reads `Destination.Body` (the signal's real parent planet's BodyID), and resolves it against known scanned bodies so the Planet tab shows the correct target instead of falling back to the primary star.

### Deorbit/Launch telemetry
Altitude and vertical speed are derived from `Status.json` updates that only actually change a few times a second, dead-reckoned forward between updates using the last known sink rate, bounded so one noisy reading can't fling the estimate off course. Progress along the glide arc is monotonic — it can only move forward, never backward, however the underlying estimate jitters. Direction (ascending vs descending) requires a sustained reading before committing to either the launch or descent scene, and the animation state is fully reset on every entry to and exit from the mode, so a stale leftover from a previous glide can't bleed into the next one.

### Hyperspace jump scene
The jump screen only plays for a hyperspace charge that begins at a planet (latitude/longitude present, not in supercruise); a charge begun in space or supercruise never arms it. It follows the game's own sequence: while `Flags2` bit 19 reports the charge, it shows target alignment and lock and a filling charge ring; once the journal logs `StartJump` (Hyperspace) the ring holds full for about 5 seconds with a 3-2-1-0 countdown, then the flash and the hyperspace tunnel play until the `FSDJump` arrival. The countdown length is measured from real jumps, not read from the game, which doesn't report it. The arming survives a momentary dip of the charge flag and lapses a few seconds after the charge state ends.

### Planet rendering
Planets are drawn live by compiled pixel shaders (`Shaders\*.fx`, compiled to `.ps` with `fxc` and checked in, so a normal build needs no Windows SDK; `Shaders\compile.ps1` rebuilds them after an edit). One shared scene builder feeds the Planet tab, the System Scan thumbnails and the landing scene: gas giants, thick-atmosphere worlds, and a landable-world shader that also draws airless and Metal-rich worlds, rocky ice and icy moons, with a separate ring shader. On software-only rendering, or if a shader fails to set up, the older CPU renderer is used instead.

- **Looks are per body, not computed from conditions.** The game gives bodies with identical class, composition, temperature and star very different surfaces, and no journal field has been found that predicts it (BodyID, SystemAddress, temperature, gravity, materials and star type were all tested), so the look is chosen from a curated set by a stable hash of the body name, with the set itself built from real in-game screenshots.
- **Rules that held up against real bodies:** a thin atmosphere on a landable body shifts it toward a dark blue-grey look with a blue rim; nitrogen atmospheres draw ochre-gold; hot bodies (about 1130 K and up) draw near-black with glowing lava patches, and very hot thick-atmosphere bodies (about 2500 K and up, including silicate vapour) draw a pale marbled cloud layer; frost is limited to small polar patches on cold airless bodies.
- **Starlight tint.** A surface looks like its albedo times the star's light: the same Metal-rich class is brick red under an M0 star and blue-grey under a B7 star. For hot stars (A, B and O) the landable looks and the rings are tinted by the star's light colour, and Metal-rich bodies start from a neutral grey. Cooler stars are not tinted, because the existing looks were tuned from bodies of those stars.
- **Latitude/longitude mapping** pinches at the poles, so the shader fades its fine detail out toward them, and the landing scene turns the planet a quarter turn so the visible ground sits on the equator.

### System Map orbits
Each `Scan` gives a body's orbital elements and its mean anomaly at the moment of the scan. The map advances the mean anomaly by the time elapsed over the orbital period, solves Kepler's equation for the position on the ellipse, and rotates it by the argument of periapsis, inclination and ascending node. Positions are chained up the `Parents` list (moon → planet → barycentre → star → system centre), so a moon of a planet in a binary pair around a secondary star still lands in the right place. The displayed distance is compressed per level, but the direction from the parent is the true one, so the arrangement you see is the game's.

### Journal events used

| Event | Purpose |
|---|---|
| `ScanOrganic` | Each scan interaction — drives dot placement and colour |
| `SAASignalsFound` | DSS completion — provides genus names, bio count, and geological signal counts |
| `SAAScanComplete` | DSS mapping complete — flips a body's scan-state tag to `MAPPED` |
| `FSSBodySignals` | FSS scan — registers biology and geology signal counts per body |
| `Scan` | Star/planet/asteroid-belt scan — provides `WasFootfalled`/`WasDiscovered`/`WasMapped` for payout and discovery-credit calculation, the physical detail shown on the STAR/PLANET/System Scan views, and the orbit (`SemiMajorAxis`, `Eccentricity`, `OrbitalInclination`, `Periapsis`, `AscendingNode`, `MeanAnomaly`, `OrbitalPeriod`, `Parents`) that places the body on the System Map |
| `ScanBaryCentre` | The orbit of a binary pair's shared centre — places barycentres on the System Map, and plays the "binary pair charted" animation |
| `FSDTarget` | Nav-panel/galaxy-map target set — drives the DESTINATION tab's next-system info |
| `Loadout` / `LoadGame` | Ship jump range/fuel capacity, FSD module stats, and current ship type/ID — used for live jump range and EDSM attribution |
| `StartJump` | Backup signal for FSD charging (see Status.json polling above), and the moment a hyperspace jump begins - starts the jump scene's countdown |
| `Disembark` | Confirms First Footfall when player steps off ship on an unvisited planet |
| `Liftoff` / `Touchdown` / `LaunchSRV` / `DockSRV` / `Embark` | Ship event chip on the Radar tab (live lines only, never replayed at startup) |
| `NavRouteClear` | Route cleared or next system un-selected - forgets the destination so a planet goes back to the radar |
| `CodexEntry` | A geological site scan on the current body, so Geo Survey registers it (a live scan switches the display to its body if another planet was being previewed) |
| `Touchdown` | Body detection — loads cached scan history, and records where the ship now sits (also read at startup, with `Liftoff`) |
| `LeaveBody` | Clears radar display, preserves cache |
| `FSDJump` / `CarrierJump` | Clears display, wipes cache for old body, clears and rebuilds planet lists for new system |
| `Materials` / `MaterialCollected` / `MaterialDiscarded` / `MaterialTrade` / `EngineerCraft` / `Synthesis` / `TechnologyBroker` | Keeps a live tally of your raw-material stock for System Scan's "Hide Full Mats" filter |

### Journal backfill
On startup, the app scans up to 60 recent journal files (in batches, starting at 20) to rebuild state for the current body — scan dot positions, genus names, bio counts, first footfall status. The Biological Sites and Geological Sites panels scan all journal files to find every relevant planet in the current system. The STAR/PLANET/DESTINATION info panel state (current star, targeted body, route) is rebuilt the same way from the last 20 journal files. This works whether or not the game is running.

The app also reads recent journals during startup to establish the current system before backfill begins, so cached data from a previous system is never shown by mistake.

A live scan's actual ship position is only used for a scan happening live, in the moment — never as a substitute during backfill for a historical scan whose position can't otherwise be determined. That way a relaunch after a hard close can't misplace a dot at wherever the ship happens to be sitting right now.

Journal files are sorted by their real embedded date, not by filename text — Elite Dangerous changed its journal filename format in 2022, and a plain text sort silently misorders files for anyone whose journal history spans that change, which could make the app treat a stale file as the current one.

### First Footfall detection
The `Scan` event (fired during DSS from orbit) carries a `WasFootfalled` flag. If false, the app sets a pending first footfall state. This is confirmed — and the `✓ First Footfall` indicator activated — only when a `Disembark` event fires, meaning you physically stepped off your ship on the planet surface.

### Discovery / mapped-by-other detection
A `Scan`'s `WasDiscovered`/`WasMapped` flags only mean "someone had already done this before this particular scan" — and that someone can be you, revisiting a body from an earlier trip. To tell your own history apart from another commander's, the app separately tracks every body you've personally discovered (a `Scan` you made with `WasDiscovered:false`) or mapped (a `SAAScanComplete` you made) across your full journal history. The "D"/"M" badges only fire when the flag says someone got there first AND your own history confirms it wasn't you.

### Colony ranges
Each genus has a community-documented minimum distance between scan sites. Active scan rings use a solid border with a colour-matched diagonal hatch fill. Completed rings use a faint dashed border only. Examples: Bacterium = 500m, Osseus = 800m, Tubus = 800m, Aleoida = 150m.

### No interference design
Uses polling instead of `FileSystemWatcher` for `Status.json` to avoid conflicts with Stream Deck plugins or other tools. All file reads use `FileShare.ReadWrite | FileShare.Delete`.

A `FileSystemWatcher` is used exclusively to detect when Elite Dangerous creates a new `Journal.*.log` file. When a new journal is detected, the app waits 1.5 seconds for the game to finish writing the file header, then automatically triggers a full state refresh — the same operation as clicking **Refresh App State** manually.

### Log Snapshots
Each time **Refresh App State** is clicked, the app saves a timestamped copy of the current diagnostic log to the app folder before wiping and rebuilding state. The snapshot filename follows the format `EliteBioRadar_YYYY-MM-DD_HH-MM-SS.log`. Snapshots accumulate in the app folder and can be safely deleted at any time.

### Single instance
A named system mutex prevents more than one instance of the app from running simultaneously, protecting the cache file from concurrent write conflicts.

---

## Runtime Files

These files are created next to the exe and are excluded from the repository:

| File | Purpose |
|---|---|
| `EliteBioRadar.cache.json` | Scan location and body metadata cache |
| `EliteBioRadar.settings.json` | Saved app settings, including window position and size |
| `EliteBioRadar.earnings.json` | Persistent lifetime earnings history |
| `EliteBioRadar.trip.json` | Persistent trip-value total (System Scan's Trip Scans bar), independent of lifetime Earnings |
| `EliteBioRadar.regions.json` | System-to-galactic-region lookup cache, used by the Scan Log's Region grouping |
| `EliteBioRadar.route.json` | Persisted full plotted route (DESTINATION tab), so hop count/progress survive an app or game restart mid-route |
| `EliteBioRadar.log` | Diagnostic log (overwritten each launch). Set the `BIORADAR_DIAG` environment variable to add flag-change and frame-rate lines for troubleshooting |
| `EliteBioRadar_YYYY-MM-DD_HH-MM-SS.log` | Timestamped log snapshot — created automatically each time **Refresh App State** is clicked |
| `Errors.log` | Errors and crashes only, kept across restarts (rolls to `Errors.old.log` at 1 MB) |
| `LookVerdicts.log` / `LookNotes.log` / `LookVerdicts-summary.txt` | Planet look feedback from System Scan (development tool; stays on your PC) |

---

## Credits
Radar icon by [Good Ware](https://www.flaticon.com/free-icons/radar) via Flaticon

## License
MIT — see [LICENSE](LICENSE)
