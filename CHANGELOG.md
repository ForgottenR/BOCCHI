# 4.5.0.0

### Fixed
- Compare actual direct and camp return route costs before using Occult Return
- Recover native combat activity when the session activity is lost
- Select CE enemies from the current event and arena instead of the EventHandler entry ID
- Retain native targeting diagnostics for future troubleshooting
- Allow return route planning during ordinary casts such as mounting; actual Return still waits for the cast to finish
- Log skipped return comparisons explicitly instead of displaying infinity

### Changed
- Replaced MappingTheRealm activity navigation with ZoneGraph, vnavmesh and explicit Lifestream hops using validated aethernet interaction positions
### Fixed
- The generic self-defence state now respects Fight enemies you cannot outrun when disabled, without disabling defence at FATE, CE and pot waiting points

### Changed
- Removed the random wait before returning to an activity
- Added native BMR AI modes for Wrath Combo and Rotation Solver Reborn, with optional pack-centre targeting
- Added a configurable Critical Encounter departure lead time, defaulting to 90 seconds; travel to a FATE can be redirected at the same threshold

### Fixed
- Pot treasure no longer walks to another player's chest and waits there

### Languages
- BOCCHI now follows Dalamud's language by default. To keep English, pick it under UI → Language.
- Chat messages, a few menus and the message of the day are now translated too.

# 4.4.1.3

### Fixed
- Compare actual direct and camp return route costs before using Occult Return
- Recover native combat activity when the session activity is lost
- Select CE enemies from the current event and arena instead of the EventHandler entry ID
- Retain native targeting diagnostics for future troubleshooting

# 4.4.1.2

### Fixed
- The generic self-defence state now respects Fight enemies you cannot outrun when disabled, without disabling defence at FATE, CE and pot waiting points
- Pot treasure no longer walks to another player's chest and waits there

# 4.4.1.1

### Changed
- Removed the random wait before returning to an activity
- Added native BMR AI modes for Wrath Combo and Rotation Solver Reborn, with optional pack-centre targeting
- Added a configurable Critical Encounter departure lead time, defaulting to 90 seconds; travel to a FATE can be redirected at the same threshold
- Treasure Hunt uses Return for long trips when that is quicker, like Carrot Hunt
- Carrot Hunt waits a few seconds after opening a chest, in case a second carrot appears on the same spot

### Fixed
- Illegal Mode's treasure hunt tries to outrun attackers first again, even without Treasure Sight
- Pot treasure walks right up to each spot again, so it no longer gives up next to the chest and starts over
- BOCCHI no longer uses Return when riding there is quicker

# 4.4.1.0

### New
- New look for BOCCHI's windows. Config has a side menu, clearer sections and a (?) next to settings with an explanation
- The main window shows what BOCCHI is doing on every tab, with a Stop button
- The main window can be minimized to just the status
