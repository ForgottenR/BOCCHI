# 5.0.0.0

# 4.4.1.3

### Fixed
- Compare actual direct and camp return route costs before using Occult Return
- Recover native combat activity when the session activity is lost
- Select CE enemies from the current event and arena instead of the EventHandler entry ID
- Retain native targeting diagnostics for future troubleshooting
- Allow return route planning during ordinary casts such as mounting; actual Return still waits for the cast to finish
- Log skipped return comparisons explicitly instead of displaying infinity

### Changed
- Replaced MappingTheRealm activity navigation with ZoneGraph, vnavmesh and explicit Lifestream hops using validated aethernet interaction positions

# 4.4.1.2

### Fixed
- The generic self-defence state now respects Fight enemies you cannot outrun when disabled, without disabling defence at FATE, CE and pot waiting points

# 4.4.1.1

### Changed
- Removed the random wait before returning to an activity
- Added native BMR AI modes for Wrath Combo and Rotation Solver Reborn, with optional pack-centre targeting
- Added a configurable Critical Encounter departure lead time, defaulting to 90 seconds; travel to a FATE can be redirected at the same threshold

# 4.4.1.0

### New main window
- Everything is on one screen instead of tabs: what is running, the pot timer, and a card for each mode
- Start and stop every mode from its card; click a card to see its details and quick settings below
- FATEs and Critical Encounters are always on the same screen, and you can fold them away

### New look for the settings
- BOCCHI is now pink on navy instead of gold, matching its logo
- The settings window matches the new main window: switches, and number fields with - and + (drag to change, or Ctrl+click to type)
- Quick settings on the main window use the same controls
- New setting "Use Dalamud theme" on the UI page: BOCCHI's windows use your own Dalamud colours

### Fixed
- Auto shopping no longer keeps teleporting you back to camp when there is nothing left to buy
- Ninja Hide no longer takes you off your mount while enemies are chasing you
