> ⚠️ **Alpha release — for testing only.** Not yet validated in DCS on real multicrew flights. Expect bugs; please report them (see CONTRIBUTING.md for what to include).

[Code signing policy](https://github.com/LR-Almeida/DCS-UCS#code-signing-policy) ·
[Privacy policy](https://github.com/LR-Almeida/DCS-UCS/blob/main/PRIVACY.md)

## Downloads

| File | What it is |
|---|---|
| `DCS-UCS-Setup-*.exe` | Installer (client, server, profile generator, DCS scripts) |
| `DCS-UCS-portable-*.zip` | Same files without installer (manual setup) |
| `DCS-UCS-Server-*-win-x64.zip` | Standalone UCS server for Windows (server + DCS server hook files, no installer) |
| `DCS-UCS-Server-*-linux-x64.tar.gz` | Standalone UCS server for Linux x64 (VPS / home server; see `SERVER-README.txt`) |
| `UCS-Client.exe` / `UCS-Server.exe` / `UCS-ProfileGen.exe` | Standalone executables |
| `SHA256SUMS.txt` | SHA-256 checksums (used by the in-app updater) |

Windows 10/11 x64. No .NET install needed (self-contained). The executables are not code-signed yet, so
Windows SmartScreen may warn on first run.

## What's new in 0.1.17-alpha

- **Fix: MH-6J radio 2 (AN/ARC-182) frequency not synced.** Its manual frequency and preset channel are kept only
  by the mod's radio script (the frequency switches spring back to centre and the preset knob turns endlessly),
  so a crew member joining with the radio already set stayed on the mod's default, and some changes in flight
  did not reach the other seat. The radio is now synced by the frequency on its display: the other seat steps
  the same digits / presets until it shows the same. Profiles are regenerated once (schema 13).
- **MH-6J radio 3 (AN/ARC-210) synced the same way.** Same issue: its digits and preset are turned with one
  knob and a cursor that picks the digit, all kept only by the script. The other seat moves its cursor to each
  digit that differs and turns the knob until its display matches. Its AM/FM choice (used from 255 MHz up) is
  synced too: the other seat puts its line cursor on AM/FM and flips it.
- **T-45: COMM 1 and COMM 2 manual frequencies synced the same way.** Their digit switches spring back and only
  add or subtract, so the frequency was kept only by the script (a crew member joining saw the mod's default).
  Channel, guard and AM/FM were already synced by their switches. The AH-6J uses the same radios as the MH-6J
  and gets the same fixes; the OH-6A radios were already synced.
- **UH-60L (and DAP): the AN/ARC-201 FM1 / FM2 "MAN" frequency is synced.** It is typed on the radio's keypad
  and kept only by the script; now the seat that differs types it itself (FREQ, CLR, digits, ENT), also fixing
  a key press lost while the crew types. Not covered: presets 1-6 / CUE edited in LD (they come from the mission
  and are the same in both seats unless edited), frequency hopping, offsets and scan.
- **Everyone in the crew should update to 0.1.17.** Restart DCS after updating.

## What's new in 0.1.16-alpha

- **MH-6J: "Deploy Gunner" (dropping the troops / gunners on the benches) is synced.** Each PC runs its own copy
  of the mod's weapon script, so the key pressed in one seat left the troops on board in the other one (and
  its gunners kept shooting there). Now when the troops leave the aircraft in one seat, the other seat presses
  the same key once. It only goes that way: loading troops again is never "synced" by a key press. The profile
  generator finds the key and the "on board" animation in the mod; profiles are regenerated once (schema 12).
- **Everyone in the crew should update to 0.1.16.** Restart DCS after updating.

## What's new in 0.1.15-alpha

- **Trim hand-over back to how it worked in 0.1.10.** The changes made since then (cancel the hand-over when the
  stick moves, put back DCS snaps, release the axis on any move) caused more trouble in flight than the original
  issue. Kept from later versions: the UH-60L trim release + set, an axis already back at centre is no longer
  held, and when the trim does not show in the stick (UH-60L "Cyclic Trim Type: Central") the input is released
  in 0.3 s instead of being held for 5 s. Known again: moving the stick in the first ~0.15 s after taking the
  controls adds that movement to the trim.
- **Fix: UH-60L AI gunner ROE not synced.** The ROE is kept by the mod's flight model, not by an animation: the
  profile generator now finds it (the "AI GUNNER ROE" indicator and the "ROE - FIRE / HOLD" commands) and the
  other seat follows its value. Profiles are regenerated once (schema 11).
- **Everyone in the crew should update to 0.1.15.** Restart DCS after updating.

## What's new in 0.1.14-alpha

- **Fix: controls felt locked for a few moments after taking them.** During the trim hand-over UCS kept
  injecting the crew member's stick position until it saw the trim in the stick; when the trim never showed
  (UH-60L) it held the stick for 5 s. Now any move of your stick after the first 0.25 s gives you that axis at
  once, a trim that does not show within 0.4 s releases the input in 0.3 s, and the input is never held for
  more than 2 s.
- **Fix: UH-60L trim not handed over.** The mod's trim button sends "release" when pressed and "set" when let
  go; UCS sent only "set". Both are sent now. With the UH-60L option "Cyclic Trim Type: None" there is no
  hand-over.
- **Fix: MH-6J / OH-6A door gunner burst length not synced.** It is a text the gunner script keeps (SHORT /
  LONG), not an animation: such toggles are now found by the profile generator and synced. Profiles are
  regenerated once (schema 10).
- **Fix: mod hook values from the previous flight reused** (doors / gunners / ROE in the next aircraft, seat
  that owns the aircraft). Only values the hook is still writing are used, and never in the owner seat.
- **Everyone in the crew should update to 0.1.14.** Restart DCS after updating.

## What's new in 0.1.13-alpha

- **New: mod hook (on by default) - no more flickering doors / door gunners in the copilot seat.** In multicrew,
  the seat that does not own the aircraft draws the owner's doors and gunners received over the network while
  its own copy of the mod script draws them too. UCS-Client now appends one line, marked `-- UCS hook`, to the
  cockpit scripts that animate the external model, for the mods you have a UCS profile for (only in
  `Saved Games\DCS\Mods`). In that seat the line leaves those animations to the network and hands the mod's own
  value to UCS, which sends it to the crew: no flicker, and a door opened by the copilot starts moving for the
  pilot in ~0.6 s (was ~1.7 s). The seat that owns the aircraft is not affected.
  - Checked at every start and after a profile is generated, so a mod update or a new mod gets it again.
  - Turning the option off ("Mod hook" in the Flight controls box) or uninstalling UCS removes the line and
    gives the files back exactly as they were (a copy is kept in `%APPDATA%\DCS-UCS\mod-hook-backup`).
  - Takes effect the next time the aircraft is loaded. Servers that check mod files for integrity may object.
- **Fix: UH-60L HSI heading and course knobs not in sync between the crew** (both HSIs). They are relative
  knobs (each click adds a degree), so syncing their animation replayed one click per change, always the same
  way. The heading / course value itself is now synced; the other seat turns the knob the shortest way until it
  matches. Each HSI stays independent of the other one, as in the mod and the real aircraft (the CRS HDG
  PLT/CPLT switch picks which one the flight director uses). Profiles are regenerated once (schema 9).
- **Fix: UH-60L trim not handed over** when taking the controls: DCS snaps the axis to your physical stick for
  one frame, which was taken for your hand and cancelled the hand-over. Only a sustained move cancels it now.
- **Faster ROE / doors from the copilot seat** (decision after 0.5 s, the pilot's seat presses 0.1 s after
  the crew's state; was 1.0 s / 0.3 s).
- **Everyone in the crew should update to 0.1.13.** Restart DCS after updating.

## What's new in 0.1.12-alpha

- **Fix: cockpit settings reset when a crew member joins.** The joining seat's UCS was active ~30 s before DCS
  had loaded its aircraft: the crew's cockpit state arrived then and was lost, and the default positions that
  appeared next were sent to the crew as changes (radios, switches reset in the pilot's seat). The crew's state
  is now kept until the cockpit runs and applied after a 3 s warm-up, during which nothing is sent.
- **Fix: UH-60L doors from the copilot seat** (late for the pilot, flickering for the copilot, copilot could not
  close them):
  - the copilot door and the gunner windows had no key of their own in the profile (filtered out with
    autopilot / weapon commands); each door now uses its own key;
  - the pilot's confirmation of a door the copilot had opened no longer counts as a new change by the pilot
    (it made the copilot's next close undo itself);
  - the seat that owns the aircraft announces a door as soon as it starts moving, and the copilot decides
    within ~1 s whose change it was (was 3.5 s); if both seats still disagree after 4 s, the copilot follows
    the pilot, so they always end up the same.
- **Fix: MH-6J / AH-6J gunner ROE still not synced in 0.1.11**: the profiles were not regenerated, so the ROE
  added in 0.1.11 never reached them. Profiles are now regenerated once (schema 8).
- Diagnostic CSV: external states (doors, gunner ROE) are recorded (`x<arg>_read`, `x<arg>_crew`).
- **Everyone in the crew should update to 0.1.12.** Restart DCS after updating.

## What's new in 0.1.11-alpha

- **Fix: UH-60L central console radios not synced.** The ARC-164 (UHF) and ARC-201 (FM1/FM2) mode, power,
  function and preset selectors and the ASN-128B selectors move 0.01 per position, exactly the old change
  threshold, so turning a radio off in one seat often left it on in the other. The threshold is now 0.004.
- **Fix: UH-60L doors flickering in the copilot seat** and synced late or never. DCS shows the pilot's door
  state while the copilot's mod script writes its own, so the value never settled and UCS never acted. A
  flickering door now counts as a difference: UCS presses the door key in the seat that is behind, or sends
  this seat's door to the crew when the change was made here.
- **Fix: wrong trim after taking the controls while moving the stick.** If the stick moves before the trim is
  set (~0.2 s), the trim hand-over is now cancelled (trim at centre, the stick is yours) instead of trimming
  where your hand was. Hands off the stick for a moment when taking the controls keeps the seamless hand-over.
- **MH-6J / AH-6J door gunners: ROE (key M) is synced**, so the gunners deploy in both seats. Each PC still
  runs its own gunner simulation (aim and shots); please report if shots look doubled.
- **Standalone server downloads:** `DCS-UCS-Server-*-win-x64.zip` and `DCS-UCS-Server-*-linux-x64.tar.gz`
  (VPS / home server, systemd example in `SERVER-README.txt`).
- **Everyone in the crew should update to 0.1.11** (the fixes act on both the sending and the receiving seat).
  Restart DCS after updating. (Note: profiles were in fact not regenerated by 0.1.11; fixed in 0.1.12.)

## What's new in 0.1.10-alpha

- **Fix: flight mirror could move a control in the opposite direction** (seen on the OH-6A collective: the
  copilot's went fully up while the pilot's was down). When the mirror started with both controls already in
  the same place, the direction test passed before the injected input had moved anything. A direction is now
  only judged after it has been applied for 1.2 s, and a mirrored control that stays far from the crew
  member's for 2 s is calibrated again automatically.
- Client log: a game pause now shows "DCS paused (or not sending data). Standby until it resumes." instead of
  "UCS-Export.lua not responding" (DCS stops running export scripts while paused; sync resumes on its own).
- Crew members on 0.1.9 and 0.1.10 pair and sync together (the fix is local to each seat; update the seat
  that receives the mirror).

## What's new in 0.1.9-alpha

- **Fix: crews that include the player hosting the DCS server now pair.** The host's UCS identified the DCS
  server differently from the players who joined it (`MP:<name>/<mission>` vs `ip:port`), so they were never
  put in the same cockpit. Every player now uses the DCS server name + mission name, which also pairs players
  who joined the same server through different addresses (public IP, LAN, Radmin/Tailscale).
- **⚠️ Everyone in the crew must update to 0.1.9:** a 0.1.8 player does not pair with a 0.1.9 one in multiplayer.
  Until then, the same word in *Manual room override* on every client works on any version.
- **Favorites tab** in the client: save UCS servers and connect with one click (add current, add, edit, remove).
- New icons for UCS-Server (network badge) and UCS-ProfileGen (profile sheet badge).

## What's new in 0.1.8-alpha

- **Application icon** for UCS-Client, UCS-Server, UCS-ProfileGen and the installer (sync arrows around a rotor).
- **General tab:** group boxes use the whole width (same margin on both sides); rows wrap only when they do not
  fit; the pilot name field shrinks so "Detect from DCS" stays beside it.
- No functional change to the sync: crew members on 0.1.7 and 0.1.8 work together.

## What's new in 0.1.7-alpha

- **UH-60L cargo doors** are now synced as external states (they were excluded together with sling-load
  commands). Sling load / cargo hook stays excluded on purpose.
- **Updater:** refusing the Windows permission prompt no longer closes the client without updating: it now
  says "Update cancelled" and keeps running. Old downloaded installers are deleted.
- **General tab:** no horizontal scroll bar; texts, check boxes and fields wrap / shrink to the window width.
- Log lines for "Remind me later" and for a cancelled scheduled update.

**Restart DCS after updating.** Profiles are regenerated once.

## What's new in 0.1.6-alpha

- **External states:** doors, landing light, searchlight and other things a mod changes only from the
  keyboard follow the crew member who changed them (found automatically in each mod's scripts).
- **Throttle mirrored**; every axis uses the input commands the mod itself binds.
- **Smooth trim hand-over**; per-aircraft state reset (no spurious hand-over, no calibration reused in
  another aircraft).
- UCS-Server writes `UCS-Server.log`.

### Since 0.1.4
- Trim goes with the controls; no stick flicker in the copilot seat; robust calibration (0.1.5).

## Quick test

1. Install, start **UCS Server** and **UCS Client** (`127.0.0.1`, manual room `test`).
2. Fly a mod aircraft in single player: the client should show `Active: <aircraft>`.
3. Repeat on a second PC with the same room and the server's address to test real sync.
