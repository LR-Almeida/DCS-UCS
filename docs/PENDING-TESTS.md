# Pending tests

Items that can only be validated with a real release or in DCS. Check them off (and note the
result) when tested.

## In-app updater (validated 0.1.1 -> 0.1.8, 2026-11-16/17)

Old downloaded installers are deleted on the next download (0.1.8: only the new one left).


The updater needs a newer release to update **to**, so the first real test happens when the release
*after* the one that introduced it is published (e.g. installed 0.1.1-alpha → update to 0.1.2-alpha).

- [x] Automatic check at startup finds the new version and shows the pop-up (0.1.1 -> 0.1.2, 2026-11-16)
- [x] **Update now** (DCS closed): download, SHA-256 OK, UAC prompt, silent install, client reopens (not elevated)
- [x] **Close DCS and update** (0.1.2 -> 0.1.3, 2026-11-16): DCS comes to the front showing its exit confirmation; after confirming,
      DCS closes normally (never killed) and the update installs
- [ ] **Close DCS and update**, exit NOT confirmed within 2 minutes: switches to "update when DCS closes"
- [ ] Same in the main menu and inside a mission (confirmation box may differ)
- [x] **Update when DCS closes** (0.1.3 -> 0.1.4, 2026-11-16): waits while DCS runs, installs right after DCS exits
- [x] **Cancel scheduled update** stops the wait (0.1.6, 2026-11-17: DCS closed afterwards, nothing installed)
- [x] **Skip this version** (0.1.6, 2026-11-17): no pop-up on the next start; *Check now* still shows it (to confirm)
- [x] **Remind me later** (0.1.6, 2026-11-17): pop-up returned at the next start of the client
- [x] UAC denied (0.1.5 -> 0.1.6, 2026-11-17): FAILED - the client closed and nothing was installed (Inno asks
      for elevation after it starts). Fixed for the next release: the client waits for Setup's log before
      closing; denial -> "Update cancelled", client keeps running (tested with fake installers)
- [x] UAC denied (0.1.7 -> 0.1.8, 2026-11-17): "Update cancelled", client kept running; then updated normally
- [x] Silent update keeps previous installer choices (DCS scripts re-copied to Saved Games, server hook,
      firewall rule not duplicated) and `Export.lua` still has exactly one UCS line
- [ ] After updating with DCS open: client warns that DCS runs older scripts until restarted
- [x] `SHA256SUMS.txt` present in every release and verified by the updater ("SHA-256 OK"); tampered file rejection not tested in the field
- [x] UCS-Server prints the "new version available" notice (0.1.7 server, also in UCS-Server.log)
- [x] Silent update to 0.1.3 writes install-options.ini with the new network options on (defaults)

## Backward compatibility (new client ↔ older server)

- [ ] Client 0.1.1+ with UCS-Server 0.1.0-alpha: sync works; log lists the disabled features
- [ ] Client 0.1.0-alpha with UCS-Server 0.1.1+: sync works (old client treated as args format 1)
- [ ] Crew members on different UCS versions: note in the log, sync still works

## Flight controls (0.1.2-alpha, in DCS)

Turn on **Diagnostic recording** on both PCs, fly a few minutes, then collect
the whole `Saved Games\DCS\Logs\UCS` folder (diagnostic CSVs + `UCS-Client.log`) from both seats into `test-logs\`.

Automated single-player run on 2026-11-15 (DCS driven through the Roll for Ejection studio hook, a fake crew
member on the UCS server; logs in `test-logs\2026-11-15-oh6a-sp-automatizado`):

- [x] UCS 0.1.2 hooks load; Export activates on the OH-6A; profile generated (61 controls, 7 flight animations)
- [x] Diagnostic CSV written to `Logs\UCS` (~45 fps); no flickering args in single player (one source only)
- [x] Injection moves the OH-6A cockpit stick, pedals and collective exactly to the received positions
- [x] Auto calibration: pitch 2001 inverted, roll 2002, rudder 2003, collective 2004 inverted (2087 ignored by the mod)
- [x] In the seat WITH the controls the injected input flies the aircraft (lifted off in single player) -> seat 1 lock
- [x] Remote switch command applied (intercom switch); repeated command does not invert it (toggle guard)
- [x] Local switch click reaches the crew; late joiner receives the full cockpit state (61 args)
- [x] Nothing injected after the stream stops

Automated private multiplayer run on 2026-11-15 (DCS as host of a password-protected, non-public server; fake
copilot on the UCS server through the LAN address; logs in `test-logs\2026-11-15-oh6a-mp-privado-automatizado`):

- [x] Pairing by DCS server / group / unit (no manual room); late joiner receives the full state (61 args)
- [x] Export not restricted on the host: `LoGetSelfData`, `get_argument_value`, `LoSetCommand` all work
- [x] Switch from the crew applied in the host cockpit; host stick input reaches the crew (`flight` messages)
- [x] Seat 1 lock: crew stick positions are NOT injected in the first seat
- [x] Leaving the slot: Standby, crew list cleared
- [x] DCS lists the second seat as slot `<unit>_2` (role "Instructor"); it cannot be taken without a pilot in seat 1
- Seen: on activation the client logs "Profile loaded" twice and sends STANDBY + profile again (harmless flap)

First two-player test, 2026-11-16 (OH-6A, DCS server on the internet, UCS-Server through the router;
logs in `test-logs\2026-11-16-Quik`):

- [x] UCS-Server reachable from the internet (UDP 5055 forwarded); remote client connected
- [x] `master` flag follows the C-key handover on both PCs; the mirror switches on/off by itself
- [x] Hook reports the seat ("Multicrew seat: 2" / "1")
- [x] Native flicker measured without UCS injecting: OH-6A cyclic args 214/215 bounce in seat 2
- [ ] FAILED: the crew member in seat 2 was never paired (no "Joined the cockpit", switches not synced).
      Cause: DCS.getPlayerUnit() returns "<unit>_2" in seat 2, the unit name lookup failed and the session
      key was empty. Fixed in 0.1.4 (strip suffix + unit id fallback) -> repeat the whole two-player list.

Second two-player test, 2026-11-17 (0.1.4, logs in `test-logs6-11-17-Quik`):

- [x] Crew member in seat 2 paired ("Joined the cockpit"), handovers with C both ways, axes mirrored
      (pitch within 0.017, one frame behind)
- [x] Flicker in the copilot seat only while UCS had no value / was paused (1 vs up to 9 flips per 1000
      frames) -> 0.1.5: full state every 0.4 s, no pause while DCS reports the controls
- [x] Calibration failed on roll/yaw with the pilot moving the stick -> 0.1.5: robust calibration
- [x] Collective after handover = the new pilot's physical collective (expected, accepted by the user)
- [x] Trim not shared (lives in the mod's FM) -> 0.1.5: trim hand-over; reset/release/set verified in single
      player on the OH-6A (trim captured exactly at the mirrored position, pedals included)
- [ ] 0.1.5 in two-player flight: trim hand-over feels seamless both ways; no flicker in the copilot seat;
      UH-60L trim hand-over (trimSet semantics unverified); arg 53 (ARC-54 tuning knob) flicker seen on the
      copilot PC

Third two-player test, 2026-11-17 (0.1.5 with Pedro, OH-6A / UH-60L / AH-6J / MH-6J, logs in
`test-logs6-11-17-Pedro`):

- [x] Trim hand-over in real handovers (OH-6A, AH-6J, MH-6J, both seats): trim captured at the pilot's position
- [x] Profiles regenerated with trim commands; MH-6J profile generated on first entry (same mod as AH-6J)
- [ ] FIXED in 0.1.6: spurious trim hand-over when entering another aircraft while not having the controls
- [ ] FIXED in 0.1.6: calibration and diagnostic columns carried from the OH-6A into the UH-60L (UH-60 mirror wrong)
- [ ] FIXED in 0.1.6: ~1.5 s roll/yaw wobble after the hand-over (the mod fades the new trim in)
- [ ] FIXED in 0.1.6: hand-over skipped when an axis near centre was not calibrated yet
- [ ] FIXED in 0.1.6: throttle not mirrored (OH-6A Keys.throttleAxis verified in game: moves args 4 and 211)
- [ ] 0.1.6 in flight: UH-60L calibration from scratch (collective 2087 from the mod bindings) and its
      trim set/reset hand-over; AH-6J arg 111 (Argus ENR button) flicker - button pressed or echo?

External states, automated in game 2026-11-17 (OH-6A single player + fake crew member on a test UCS-Server,
logs in `test-logs6-11-17-estado-externo-automatizado`):

- [x] Crew opens/closes the door -> this OH-6A follows (Keys.ToggleDoors, args 38/35) in < 7 s
- [x] Crew turns the landing light on -> follows (Keys.LandingLight, arg 115), first try
- [x] No cockpit switch moved (first version pressed acol_light_on, a switch shortcut -> now excluded and
      any switch moved by a try is restored)
- [x] A change made in this seat is sent to the crew and not undone by the crew's older state
- [ ] Two players: doors / landing light / searchlight both ways; late joiner gets the external states;
      UH-60L (cargo doors 401/402 from 0.1.7) and AH-6J/MH-6J
- [ ] Sling load / cargo hook in multicrew (excluded from UCS on purpose): does DCS show the same hooked cargo
      to both seats, and who can hook / release?

Still needs two players:

- [ ] Profile regenerated automatically ("N flight-control animations" in the log; OH-6A 7, UH-60L 4)
- [ ] Baseline (mirror OFF): what the other seat's stick does natively (frozen / own joystick / flicker)
- [ ] Log tab lists the flickering args reported by the diagnostic (UH-60L doors, cyclic)
- [ ] UH-60L doors stop flickering once both seats run UCS (doors are clickable and synced)
- [ ] Mirror ON in the seat NOT flying: stick / pedals / collective follow the pilot, no flicker
- [ ] Mirror in seat 2 without the controls does NOT fly the aircraft (critical)
- [x] OH-6A as multiplayer host, seat 1 (2026-11-16): `LoGetHelicopterFMData().master` and `LoGetFMData().master`
      = true, `LoGetPlayerSeat()` = 0, ownship export allowed; client logs "You have the controls", mirror inactive
- [ ] `master` flag works for the mod: log "A crew member has the controls" in seat 2 and "You have the
      controls" in seat 1 (otherwise "DCS does not report who has the controls")
- [ ] Control handover with C: mirror stops on the seat that takes the controls, starts on the other one,
      both ways; the aircraft does not jump when the controls change hands
- [ ] Hook reports seat 2 for the copilot ("Multicrew seat: 2" in the log)
- [ ] Moving the local stick with the mirror ON pauses that axis ("paused 3 s" in the log)
- [ ] UH-60L calibration (which commands its EFM reads; log lines "uses command ...")
- [ ] Latency over the internet acceptable (CSV: remote vs local columns)
- [ ] Server 0.1.1 + client 0.1.2: log says flight controls disabled, switches still sync

## In DCS (alpha test campaign)

- [ ] OH-6A, single player: profile generated automatically, `Active: OH-6A`, "sent" counter increases
- [ ] OH-6A, multiplayer, same unit (pilot + instructor seats): automatic pairing
- [ ] OH-6A baseline without UCS: which switches DCS native multicrew already syncs
- [ ] OH-6A with UCS: toggles, buttons, multi-position selectors, knobs (note failures)
- [ ] Player name detected from DCS in multiplayer
- [ ] Auto-Connect via UCS-ServerHook.lua (and whether the chat line is hidden)
- [ ] Installer on a PC with an existing `Export.lua` (SRS, Tacview...): other tools still work

## Crews of 3 or more (later)

The design has no crew-size limit (server relays to every compatible crew member; only the seat with the
controls sends flight input, all others mirror). Not tested yet.

- [ ] Simulation: test server + real client/DCS + 2 fake crew members in the same unit: switches, external
      states and flight positions reach both; only the seat with the controls sends
- [ ] Real mod with 3+ seats (when one is found): pairing, late join, control hand-over between any two seats
- [ ] Mod that does not report `master`: confirm the "seat 0 flies" fallback does not block a seat that can fly

## Pairing when a crew member hosts the DCS server (fix after 0.1.8, 2026-11-19)

0.1.8 failed: the DCS host sent `MP:<host name>/<mission>` and its client `187.x.x.x:10308`, so the UCS
server never paired them (same unit, same profile). The hook now sends `MP:<player 1 name>/<mission>` everywhere.

- [ ] DCS host + client in the same OH-6A: UCS-Server log shows both under the same session key, sync works
- [ ] Two clients on a third-party DCS server (joined by different addresses if possible): still pair
- [ ] Dedicated server (no player hosting): key uses the server name, clients pair

## Flight mirror calibration (fix in 0.1.10, 2026-11-20)

0.1.9 field test: the OH-6A collective was mirrored upside down. When the mirror started both collectives
were already down, so calibration accepted the first candidate (2004 not inverted) before the injection had
moved anything. Now a candidate must be injected for 1.2 s before it is judged, and a calibrated axis that
stays > 0.5 away from the crew member's for 2 s is calibrated again (max 3 times). Verified offline with the
real calibrate/injectFlight code against a simulated OH-6A collective.

- [ ] OH-6A, seat swap with both collectives down: log shows "collective uses command 2004 (inverted)"
- [ ] Copilot collective follows the pilot's in the right direction after several seat swaps
- [ ] No "calibrating again" loop while the pilot moves the collective normally

## Third-party server + trim hand-over with stick input (field test 2026-12-03, 0.1.10 with Pedro)

Logs in `test-logs\2026-12-03-Pedro` (Chimera server, UH-60L / MH-6J / OH-6A).

- [x] Two clients on a third-party DCS server pair under `MP:<player 1 name>/<mission>` (UH-60L, MH-6J, OH-6A)
- [x] UH-60L calibration: collective 2087 inverted, roll 2002, yaw 2003, pitch 2001; trim hand-over (pitch, roll)
- [x] MH-6J: 11 control hand-overs, trim handed over each time
- [ ] FAILED, fixed after 0.1.10: stick moved right after taking the controls (before the trim was captured,
      ~0.2 s) -> that hand position became the trim (CSV 21:15:56 and 21:17:20). Now the hand-over is
      cancelled (trim at centre, moved axis is the pilot's, other axes back to centre in 1 s); a move after
      the trim was captured only stops the compensation of that axis. Verified offline. To test in game:
      take the controls while moving the stick -> "Trim hand-over cancelled"; take them with hands off ->
      "Trim handed over" as before
- [ ] FAILED, fixed after 0.1.10: UH-60L central console radios (turned off in one seat, stayed on in the
      other). ARC-164 mode, ARC-201 FM1/FM2 PWR/FUNCTION/MODE/PRESET and ASN-128B selectors move 0.01 per
      position, exactly the change threshold (`> 0.01` in Export, `<= 0.01` in the client): changes were lost.
      Threshold now 0.004. To test: every position of those selectors, both seats, both ways
- [ ] FAILED, fixed after 0.1.10: UH-60L cargo doors always flickering in the copilot seat, sync late or
      never. DCS draws the pilot's aircraft state while the copilot's mod script writes its own: the value
      never settled, so UCS never pressed. Now a flicker (3 jumps > 0.3 in 2 s) counts as a difference: crew
      state arrived around the flicker -> press here; no new crew state for 3.5 s -> the change was made in
      this seat, send it to the crew. Verified offline (simulated copilot seat). To test: doors opened and
      closed from each seat; flicker stops within ~2 s; "flickers ... sent this seat's state" when the
      copilot opens one
- [ ] MH-6J door gunners: ROE (key M) was not synced (weapons excluded) and the copilot's gunners stayed
      stowed (each PC runs its own gunner simulation). Now the ROE toggle alone is an external state (arg 610,
      all four gunners). To test: profile shows the ROE group; M in one seat -> "arg 610 synced" in the other
      and its gunners deploy; **check the shots are not doubled** (ammo count, hits) with ROE FIRE in both seats
- [ ] UH-60L doors: a key press is no longer "undone" when the nose wheel (arg 2, same script) moved during
      the 2.5 s check
- [ ] Standalone server: `DCS-UCS-Server-*-win-x64.zip` runs from any folder; `*-linux-x64.tar.gz` runs on a
      Linux VPS (CI smoke test only) and clients over the internet connect to it

## Second field test (2026-12-04, 0.1.11 with Pedro)

Logs in `test-logs\2026-12-04-Pedro` (Chimera server, UH-60L / MH-6J).

- [x] UH-60L radios and transponder: synced (threshold 0.004)
- [ ] FAILED, reworked after 0.1.11: UH-60L doors from the copilot seat. User report: when the copilot opens a
      door it opens late for the pilot and flickers for the copilot meanwhile; the copilot cannot close it;
      it never flickers for the pilot. Causes found (`Misc/device/misc.lua`):
      - copilot door (arg 400, `toggleCopilotDoor`) and gunner windows (`toggle*GunnerDoor`) were dropped by the
        command filter (`pilot`, `gun`); only `toggleDoors` (canopy) was left as candidate -> never synced.
        Now each door has its own key, and a key that moves several args is not kept next to a specific one.
      - the pilot's confirmation of a door the copilot had opened counted as a new pilot change, so the
        copilot's next close was undone. Now a crew state equal to what this seat sent (within 6 s) is an echo.
      - the copilot waited 3.5 s to decide the change was its own. Now the seat that owns the aircraft
        (seat 0, never flickers) announces a door as soon as it starts moving (and when it reverses), and the
        copilot decides after 1 s of flicker; a press of ours is told from a player's change by direction.
      - a disagreement that stays 4 s with nothing going on: the copilot follows the pilot (always converges).
      - doors read every frame (lowest/highest per 0.1 s), so a regular alternation cannot hide the flicker.
      Verified offline: two seats running the real Export (pilot draws its own state, copilot alternates
      between its own and the pilot's): 11 scenarios x 30 random + 8 periodic alternation patterns, all OK
      (0.1.11 fails them). Diagnostic CSV now has `x<arg>_read` / `x<arg>_crew` columns for these states.
      To test: each door (copilot, both cargo, both gunner windows) opened and closed from each seat; the
      copilot's door should flicker ~2 s at most; send both diag CSVs
- [ ] FAILED, fixed after 0.1.11: **changes made before the crew member joins are reset when they join.**
      The joining seat's Export is active ~30 s before DCS has loaded the aircraft (Pedro 04:43:05 active,
      04:43:34 aircraft): the snapshot arrived then, could not be applied but was recorded as seen, and the
      defaults that appeared next were taken as changes of this seat and sent to the pilot. Now the crew's
      values are queued until the cockpit runs (model time advancing) + 3 s of warm-up, during which local
      values are only a baseline (nothing sent, external states not scanned). Verified offline (luae, the old
      script reproduces the reset). To test: pilot changes radios/doors/switches, copilot joins -> pilot keeps
      them and the copilot gets them ~3 s after the aircraft appears
- [ ] FAILED, fixed after 0.1.11: MH-6J ROE still not synced. The profile was not regenerated by 0.1.11
      (schema stayed 7, so the generator from 0.1.10 kept the old profile without the ROE group). Schema 8
      now. To test: client log shows the profile regenerated; M in one seat -> "arg 610 synced" in the other;
      shots not doubled

## Third field test (2026-12-04, 0.1.12) and fixes after it

Client log / diag CSVs in `G:\Jogos\DCS\Logs\UCS` (03:16 and 03:27 sessions, Chimera SY).

- [x] MH-6J ROE synced in both seats ("arg 610 synced with key command 10141")
- [ ] FAILED, fixed after 0.1.12: UH-60L trim not handed over. 4 of 7 hand-overs failed: 2 cancelled with
      "you moved the stick (roll)" although the CSV shows roll 0.87 -> 0.00 within 20 ms of taking the controls
      (DCS snapping the axis to the receiver's physical stick, not a hand); 1 skipped (pitch not calibrated).
      Now the crew member's input is put back every frame until the trim is set (trim set 0.1 s after the
      change, never on a snapped frame); only 6 frames off the goal count as a hand. Verified offline (sim.lua:
      single / double snap -> trim 0.87 handed over; continuous hand -> cancelled at 0.16 s)
- [ ] ROE / doors from the copilot seat ~3 s late: copilot decides after 0.5 s of flicker (was 1.0), owner seat
      presses 0.1 s after the crew state (was 0.3). Offline: door starts on the pilot side ~1.5 s after the key
- [ ] FAILED, fixed after 0.1.12: UH-60L HSI heading / course knobs (both HSIs) not in sync between seats. They
      are relative knobs (each click = +-1 deg on a script variable); the switch channel replayed the knob
      animation, i.e. +1 deg per update whatever the turn. Now (schema 9) relative knobs are found by the profile
      generator (clickabledata relative = true + "var = f(var + sign(value))" + "param:set(var)") and synced by
      value: the cockpit parameter (PILOT_HSI_HDGBUG / CRSBUG, COPILOT_...) is sent as "k<arg>" with the external
      states, the other seat clicks the shortest way until it matches; both turning the same knob at once -> the
      pilot's value wins. Profile hash unchanged. Verified offline (knobs.lua: 4 scenarios OK, 0.1.12 fails all).
      To test: each HSI HDG and CRS knob from each seat, both directions, across 360/0
- [ ] NEW: "Mod hook" option (Client, on by default; user decision 2026-12-04). UCS-Client appends one line
      ("-- UCS hook") to the cockpit scripts of mods with a profile that call set_aircraft_draw_argument_value
      (not in comments); the line loads Saved Games\DCS\Scripts\UCS\UCS-ModHook.lua (embedded in the Client).
      In a seat with crew index ~= 0, an arg seen written by someone else (the network) between two writes of
      the script is left to the network; the script reads its own value back and it is published as the
      cockpit param UCS_W<arg>, which the Export uses as this seat's state (and announces at once, like the
      owner). Re-checked at every Client start and after a profile is generated (mod updates / new mods);
      option off or uninstall (--remove-mod-hooks) removes the line byte for byte; originals in
      %APPDATA%\DCS-UCS\mod-hook-backup. Offline: door sim with hook 11/11, 0 visible jumps in the copilot seat
      (1843 without), pilot door starts ~0.6 s after the copilot's key (~1.7 s without); hook file tested in a
      fake cockpit env (Lua 5.1 pitfall found: no parameter named "arg" in a vararg function); add / update /
      remove tested on a fake mod folder. To test in game: Log shows "Mod hook: added to N mod script(s)";
      UH-60L doors and MH-6J gunners / ROE from the copilot seat, no flicker; dcs.log free of errors from
      those scripts; turning the option off restores the files. Possible issue: servers with file integrity
      checks for mods

## Fourth field test (2026-12-05, 0.1.13 with Pedro) and fixes after it

Logs in `test-logs/2026-12-05-Pedro` (both Client logs and dcs.logs), diag CSVs in `G:\Jogos\DCS\Logs\UCS`
(01:44 UH-60L, 01:51 MH-6J, 01:59 UH-60L DAP, 02:12 MH-6J).

- [x] Mod hook: no more flicker of doors / gunners in the copilot seat (user, both aircraft)
- [x] MH-6J ROE synced
- [ ] FAILED, fixed after 0.1.13: MH-6J gunner burst length not synced. It is no draw argument: the gunner
      script flips a variable SHORT <-> LONG on Keys.toggle_burst_length and publishes it as the text
      parameter BURST_TEXT. Now (schema 10) such "text toggles" are found by the profile generator
      (command == Keys.X then if v == 'A' then v = 'B' else v = 'A' end + param:set(v)) and synced like the
      knobs (KNOBDEF 7th field = words; fake arg 90001+; one key press every 0.4 s until the words match;
      "-" = no gunners loaded, ignored). Found in MH-6J and OH-6A (command 10142 / 10052). Offline (burst.lua,
      words with and without quotes in list_cockpit_params): OK in both directions, 3 quick presses, both at
      once; a seat without gunners cannot follow (the mod ignores the key there) and catches up within 5 s
- [ ] FAILED, fixed after 0.1.13: controls "locked for a few moments" when taking them (worse than the old trim
      bug). The CSV (01:47:03, UH-60L) shows pitch held at the crew member's -0.139 for 5.3 s: the trim never
      showed in the stick, so the compensation kept injecting the input until its 5 s limit and overwrote the
      pilot's stick every frame (a held deflection is not resent by DCS). Now: only the first 0.25 s after the
      change put a jump back (DCS snap); after that a stick 0.08 off the goal (or a "trim" outside centre..goal)
      is the pilot's hand and the axis is released at once; a trim not seen in the stick 0.4 s after it is set
      -> input ramped out in 0.3 s (DIAG "the trim did not show in the stick"); compensation never longer than
      2 s; an axis back at centre is never written again. Also fixed: the compensation slowed down to 10 % per
      frame when it reached 0 exactly (0.7 s instead of 1 frame)
- [ ] FAILED, fixed after 0.1.13: UH-60L trim not handed over. Its binding sends trimRelease (4025) when the
      button is pressed and trimSet (4026) when it is let go; UCS sent only trimSet. Now release, then set
      0.15 s later. "Cyclic Trim Type" None (CYCLIC_TRIM_TYPE 0) = no hand-over. The user's option is "Central
      Position Mode" (3): offline model (trim held, input ignored until centred) ends with the right trim via
      the "trim not seen" ramp. sim2.lua: fade / instant / central / none, hands at 0.4-0.6 s, snaps: all OK.
      To test: take the controls in the UH-60L with each Cyclic Trim Type (Instant, Fade, Central); the
      aircraft should keep the attitude the crew member was flying with, and the stick must never feel held
- [ ] FAILED, fixed after 0.1.13: mod hook values left over from the previous flight. Cockpit parameters outlive
      the aircraft: in the next flight (01:59 DAP, 02:12 MH-6J, owner seat) the Export read the old UCS_W<arg>
      as this seat's state. Now the hook also writes a counter UCS_WT<arg> and the Export takes a value only
      while that counter moves, and never in the seat that owns the aircraft. doors2.lua with STALE=1: 11/11
      (0.1.13: 6 checks FAIL)

## Fifth field test (2026-12-05, 0.1.14 with Pedro) and fixes after it

Logs: test-logs/2026-12-05-Pedro2 (MH-6J, then UH-60L; user's PC owner seat, Pedro seat 2).
- [x] MH-6J gunner burst length synced (both seats)
- [x] Doors / gunners no longer flicker (mod hook), external states synced in both aircraft
- [ ] FAILED, reverted in 0.1.15: trim hand-over. The user prefers the 0.1.10 behaviour ("the initial bug was
      simpler to deal with than the ones the new fixes bring"); fade cannot be turned off in the Little Birds.
      In 0.1.14 the MH-6J hand-over was cancelled 4 times out of 4 ("you moved the stick", trim left at
      centre). 0.1.15 runs the 0.1.10 algorithm again (no cancel, no snap re-injection, no hand detection,
      5 s limit) and keeps only: UH-60L release + set, no writes to an axis already at centre, quick release
      (0.3 s ramp) when the trim does not show in the stick 0.4 s after it was set (UH-60L Central: logged
      "the trim did not show in the stick (pitch)" in all 3 UH-60L hand-overs). sim2.lua: no hold > 1.2 s.
      Known again: a stick moved before the trim is captured (~0.15 s) becomes part of the trim
- [ ] FAILED, fixed after 0.1.14: UH-60L AI gunner ROE not synced. It lives in the EFM, not in a draw arg: shown
      by the indicator parameter GUNNER_ROE (0 HOLD / 1 FIRE) and set by EFM command 3057 with the value itself
      (bindings "AI Gunner ROE - FIRE" value 1 / "- HOLD" value 0). New ProfileGen scan (KnobParser.ParseSetters,
      schema 11): a command bound with value 1 and with value 0 (no "up") whose name has the same words as an
      indicator parameter -> knob with Set = true (KNOBDEF 7th field "=", fake arg 91001+); the other seat sends
      LoSetCommand(cmd, value) every 0.4 s until the parameter matches (5 s limit). Found only in the UH-60L.
      roe.lua offline: both directions, quick toggles, both at once OK. To test: toggle the ROE (key or "ROE -
      FIRE/HOLD") from each seat; the AI GUNNER ROE window shows the same word in both seats. Unknown: whether
      the EFM of the seat that does not own the aircraft publishes GUNNER_ROE and takes the command

## After 0.1.15: MH-6J "Deploy Gunner" (0.1.16)

- [ ] MH-6J troops / door gunners dropped from either seat leave the aircraft in both seats. The mod's
      Systems/Weapons.lua handles Keys.drop_gunner (MH-6J only) with emergency_jettison of stations 9-12 and sets
      draw arg 605 from what is still on board (0 = aboard, 1 = gone). Each PC runs its own copy, so before 0.1.16
      the key pressed in one seat did nothing in the other. New ProfileGen scan (KnobParser.ParseDeploys, schema 12):
      a key named drop/deploy/dismount... + gunner/troop/pax... whose block calls emergency_jettison, and a single
      "if <...board...> then set_aircraft_draw_argument_value(N, a) else (N, b) end" in the same script -> knob with
      Param "@N" and OneWayTo = b (KNOBDEF 7th field ">b", fake arg 92001+). Export reads arg N (mod hook value
      UCS_W<N> in the non-owner seat) and, when the crew member's value is b and this seat's is not, presses the
      key every 1 s (5 s limit); never the other way. Found in MH-6J/AH-6J (command 10241, arg 605); AH-6J has no
      gunner stations, so arg 605 stays 1 there. deploy.lua offline (two seats, real Export): both directions,
      rearm, both already dropped, one-way OK.
      To test: MH-6J with the door gunners loaded, press "Deploy Gunner" in the copilot seat, then (after rearming)
      in the pilot seat; the gunners must leave in both seats, log "One-way action: key command 10241 pressed".
      Unknown: whether a jettison in the seat that does not own the aircraft is seen by the owner's DCS at all
      (if the copilot's own press does not change arg 605 there, nothing is sent: then only the pilot can drop)

## Sixth field test (2026-12-11, 0.1.16 with Pedro) and fixes after it

Logs: test-logs/2026-12-11-Pedro (MH-6J; user's PC owner seat, Pedro seat 2). Pedro's clock is ~3 h ahead.
- [ ] FAILED, fixed after 0.1.16: MH-6J radio 2 (AN/ARC-182) not synced when the copilot joined with the radio
      already on (pilot on 251.000). The manual digits and the preset live only in Radios/ANARC182/anarc_182.lua,
      moved by spring-loaded switches (args 622-625, two commands each; the profile replayed only "down") and an
      endless preset knob (631): no switch position holds them. New ProfileGen scan (RadioParser, schema 13): the
      display params <X>_MHZ/_100KHZ/_10KHZ, the manual formula (base + digit * weight), each digit's up/down key
      and wrap, the preset key and count, the frequency mode selector arg (628, step 0.2; manual 1, preset 3).
      Those switch args are removed from the profile (117 -> 112). Export sends k93001 = mode * 1e6 + displayed
      kHz; the other seat, once in the same mode, presses the digit keys (manual) or the next-preset key until
      its display matches (8 s / 4 tries). A mode change applied from the crew is not announced (no preset fight).
      Also: knob targets received while loading no longer time out before the warm-up ends.
      radio.lua offline (two seats, real Export, fake ARC-182): late joiner on preset 251.000, mode changes,
      manual digits both ways, preset from the copilot OK; deploy.lua still OK.
      To test: pilot on a preset and on a manual frequency, copilot joins -> same frequency on the display; change
      digits / preset from each seat.
- [ ] Same fix for MH-6J radio 3 (AN/ARC-210, Radios/ANARC210/anarc_210.lua): one endless knob (keys 10096/10097)
      turns the digit under a cursor (ARC210_C, moved by Keys.arc210_channel_push 10098 with value 0, 1..4) or the
      preset in preset mode. RadioParser now also reads one display param per digit (ANARC210_FREQ_0..5 from
      "local mhz_100, ... = get_display_numbers_from_freq(frequency)"), a mode selector written as
      math.floor(value * 6) (arg 654, step 1/6; manual 4, preset 3) and the cursor. The push button (arg 1000) is
      removed from the switch sync. RADIODEF params are now "<param>*<kHz>"; the Export moves the cursor to the
      first digit that differs, then turns the knob (0.3 s per step). radio2.lua offline (both radios): late
      joiner, in-flight digits both ways, ARC-210 preset OK; radio.lua and deploy.lua still OK.
      To test: as for the ARC-182, on radio 3. Watch for: LoSetCommand(10098, 0) really moving the cursor in DCS.
      ARC-210 AM/FM (from 255 MHz, manual only): modulation_switch, shown in ANARC210_TC_1, flipped by
      Keys.arc210_button2 (10104, value 0) when the line cursor ARC210_LC (moved by Keys.arc210_button1 10103,
      value 0, 0..4) is on 1. Sent as +1e8 on the radio value. Buttons 655/656 removed from the switch sync (a
      replay would flip it twice); the other cosmetic "triangle" choices on that page are no longer mirrored.
      radio3.lua offline: AM/FM both ways and late joiner on 300.000 AM OK.
      To test: radio 3 on 300.000, pick AM in one seat -> the other shows AM.
      Not covered: the UH-60L AN/ARC-201 keypad frequencies (would need LOAD mode and typing in the other seat).
- [ ] T-45 COMM 1 / COMM 2 manual frequency (Systems/COMM1Controls.lua, COMM2Controls.lua): spring switches
      (args 250-253 / 274-277) send +1 / -1 to device_commands.COMMxfreq* that add a step with limit(); display
      COMMx_FREQUENCY (kHz) in mode 0 (FreqSelType arg 248 / 272, math.ceil(value/0.22)). RadioParser.FromAdditive
      (digits with Device + Clamp); those 8 args leave the switch sync (144 -> 136). The Export steps them with
      GetDevice(dev):SetCommand(cmd, +1/-1); modes other than manual/preset (guard, channel) are left to switches.
      t45.lua offline: late joiner, changes both ways, preset and back OK.
      To test: one seat on a manual frequency, the other joins -> same; change digits from each seat. Watch for:
      GetDevice(3):SetCommand from the Export really reaching the COMM1 script in DCS.
- [ ] UH-60L / DAP AN/ARC-201 FM1 / FM2 MAN frequency (Comms/ARC201/device/ARC201_FM1.lua, _FM2.lua): typed on
      the keypad (keypadInput "0".."9"/"FREQ"/"CLR"/"ENT"), stored in presets[presetMode] by loadSC, tuned via
      setFrequency -> ARC201FMxparam (Hz). RadioParser.FromKeypad (signatures above; manual = the presetMode in
      the FREQ -> "loadSC" branch, 0; preset selector arg 600 / 700, round(value*100)). Only MAN: with function
      SQ ON / OFF typing needs no knob. Export: radio value = preset * 1e6 + kHz (0 Hz = radio off, not sent);
      the differing seat waits 1.5 s (the crew's key presses are replayed by the switch sync), then presses
      FREQ, CLR, the 5 digits, ENT on the device (GetDevice(2 / 9):SetCommand(cmd, 1)), 2 s between tries.
      Other presets are left alone (mission values). arc201.lua offline runs the REAL mod script in both seats:
      late joiner, live typing with replayed keys, a lost key press, preset 3 untouched, radio off OK.
      To test: pilot types a MAN frequency before the copilot joins -> copilot's display shows it; type live
      from each seat. Not covered: presets 1-6 / CUE edited in LD, FH, offsets, scan.
