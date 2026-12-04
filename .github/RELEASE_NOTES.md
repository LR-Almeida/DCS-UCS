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
  Profiles are regenerated once. Restart DCS after updating.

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
