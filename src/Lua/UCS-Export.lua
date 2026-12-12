-- =============================================================================
--  DCS-UCS (Universal Control Sync) - Cockpit Export
--  Install: Saved Games\DCS\Scripts\UCS\UCS-Export.lua
--  Loaded from Saved Games\DCS\Scripts\Export.lua with:
--    pcall(function() local ucsLfs=require('lfs'); dofile(ucsLfs.writedir()..[[Scripts\UCS\UCS-Export.lua]]); end) -- DCS-UCS
--
--  Chains LuaExportStart / LuaExportAfterNextFrame / LuaExportStop so other
--  mods (SRS, Tacview, DCS-BIOS, ...) keep working.
--
--  Local UDP protocol (plain text, one message per datagram):
--    Export -> Client (127.0.0.1:5051)
--      HELLO|<version>
--      SELF|<aircraft name>|<active 0/1>
--      ARG|<arg>=<val>;<arg>=<val>;...    (local changes, broadcast to the crew)
--      SNAP|<arg>=<val>;...               (full state answer to SNAPSHOT)
--      BYE
--    Client -> Export (listen 127.0.0.1:5052)
--      PROFILE_BEGIN|<aircraft>|<parts>
--      PROFILE_PART|<aircraft>|<index>|<arg>:<dev>:<cmd>;<arg>:<dev>:<cmd>;...
--      PROFILE_END|<aircraft>
--      STANDBY
--      SET|<arg>=<val>;<arg>=<val>;...
--      SNAPSHOT            (asks Export to resend every watched argument)
--
--  Flight controls (0.1.2+). Stick / pedals / collective are not clickable: the mod
--  animates them from its own flight model, so they use a separate channel.
--    Client -> Export
--      FLIGHT|<arg>:<axis>:<min>:<max>;...       flight-control animation args
--      FMODE|<send>|<inject 0/1/2>|<diag>|<axis>=<cmd>:<sign>,...;...|<hook seat>
--            inject 1 = automatic: only while this seat does NOT have the controls
--            inject 2 = forced (tests only, also with the controls)
--      FSET|<arg>=<val>;...                      flight args of whoever is flying
--      TRIM|<release>|<releaseEnd>|<set>|<reset> the mod's trim commands (hand-over)
--      EXTDEF|<args>:<cmds>:<arg>><cmd>,<cmd>/<arg>><cmd>|...   external states per mod script
--            (args it animates, safe key commands it listens to, commands known to change each arg)
--      EXTSET|<arg>=<val>;...                    external state of the crew
--    Export -> Client
--      FLT|<arg>=<val>;...                       local flight args (~30 Hz, on change)
--      DIAG|<text>                               diagnostic messages for the client log
--      CTRL|<master 1/0/?>|<seat 0-based/?>|<mirroring 0/1>   who has the controls (on change + every 2 s)
--      EXT|<arg>=<val>;...                       settled change of an external state (broadcast)
--      EXTFULL|<arg>=<val>;...                   all settled external states every 5 s (late joiners)
--
--  "inject" (experimental) feeds the received stick position into this seat as joystick input
--  (LoSetCommand) so the mod animates the stick like the pilot's. Automatic: it runs only while
--  DCS says this seat is NOT in control of the flight model (LoGetFMData().master == false in
--  multicrew); when that flag is unavailable, only in a seat other than the first one.
--  "diag" writes Saved Games\DCS\Logs\UCS\UCS-diag-<time>.csv (every frame) and reports
--  flickering cockpit arguments (two sources fighting over the same animation).
-- =============================================================================

local UCS = {
    version       = "0.1.17-alpha",
    host          = "127.0.0.1",
    sendPort      = 5051,
    listenPort    = 5052,
    pollInterval  = 0.05,   -- 20 Hz argument scan
    selfInterval  = 1.0,    -- aircraft name report
    threshold     = 0.004,  -- minimum change to be sent (UH-60L radio selectors step 0.01: half a step)
    lockTime      = 0.3,    -- loop-prevention lock after a remote command
    maxPayload    = 3500,   -- bytes per datagram (LuaSocket caps receives at 8 KB)
}

UCS.socket       = nil
UCS.udp          = nil
UCS.active       = false
UCS.selfName     = ""
UCS.profile      = nil       -- { aircraft = "...", args = { [arg] = {dev=, cmd=} } }
UCS.pending      = nil       -- profile being received
UCS.lastValues   = {}
UCS.ignoreUntil  = {}
UCS.nextPoll     = 0
UCS.nextSelf     = 0
UCS.forceAll     = false
UCS.readyAt      = nil       -- wall time the cockpit was first seen running (nil = loading)
UCS.readyMT      = nil       -- model time when the cockpit was first seen
UCS.warmup       = 3.0       -- s after the cockpit appears: baseline only, nothing sent, crew state queued
UCS.warm         = false     -- warm-up finished
UCS.pendingSet   = {}        -- arg -> value received from the crew before this cockpit was ready
UCS.snapAt       = nil       -- send a fresh snapshot to the client at this wall time

-- Flight-control channel
UCS.flight       = {}        -- list of { arg=, axis=, min=, max= }
UCS.fsend        = false
UCS.finject      = false     -- mirror enabled by the client (automatic)
UCS.fforce       = false     -- tests only: inject even with the controls
UCS.hookSeat     = nil       -- seat reported by the GameGUI hook (1-based), fallback
UCS.master       = nil       -- true/false: this seat controls the flight model (nil = unknown)
UCS.seat         = nil       -- LoGetPlayerSeat() (0-based, nil = unknown)
UCS.mirroring    = false
UCS.trim         = nil       -- { release=, releaseEnd=, set=, reset= } (command ids) or nil
UCS.handoff      = nil       -- trim hand-over in progress { stage=, due= }
UCS.ext          = { groups = {}, byArg = {}, text = "" }   -- external states (see extFrame)
UCS.nextCtrlSend = 0
UCS.fdiag        = false
UCS.fcmds        = {}        -- axis -> { cmd=, sign= }
UCS.fremote      = {}        -- arg -> latest received value
UCS.fremoteAt    = 0
UCS.fsent        = {}        -- arg -> last value sent
UCS.nextFlt      = 0
UCS.fltInterval  = 1 / 30
UCS.axisPause    = {}        -- axis -> paused until (local input detected)
UCS.axisPauses   = {}        -- axis -> pauses in a row without ever following the input
UCS.axisOff      = {}        -- axis -> true when disabled (does not follow the injected input)
UCS.injectOff    = {}        -- axis -> time the local input started to disagree
UCS.injected     = {}        -- axis -> last injected -1..1 value
UCS.cal          = {}        -- axis -> { idx = candidate in use, ok = calibrated, since = }
UCS.fcmdsText    = ""
UCS.diag         = nil
UCS.hookW        = {}        -- mod hook: this seat's own value of args the network draws (UCS_W<arg>)
UCS.hookSeen     = {}        -- mod hook write counters { n =, at = } (UCS_WT<arg>): live values only
UCS.knobs        = {}        -- relative knobs synced by value { arg=, dev=, cmd=, param=, step=, wrap= }
UCS.knobByArg    = {}
UCS.knobText     = nil
UCS.radios       = {}        -- radios synced by their display (MH-6J ARC-182, ARC-210)
UCS.radioByArg   = {}
UCS.radioText    = nil

local dcsLog = log -- DCS global logging module (may be nil in old versions)
local function log(msg)
    if dcsLog and dcsLog.write then
        pcall(dcsLog.write, "UCS", dcsLog.INFO, tostring(msg))
    end
end

local function split(str, sep)
    local out = {}
    if str == nil or str == "" then return out end
    local pos = 1
    while true do
        local s, e = string.find(str, sep, pos, true)
        if not s then
            table.insert(out, string.sub(str, pos))
            break
        end
        table.insert(out, string.sub(str, pos, s - 1))
        pos = e + 1
    end
    return out
end

local function send(msg)
    if UCS.udp then
        pcall(function() UCS.udp:sendto(msg, UCS.host, UCS.sendPort) end)
    end
end

-- Sends "PREFIX|a;b;c" splitting the entries over several datagrams if needed.
local function sendChunked(prefix, entries)
    local buf = {}
    local size = 0
    for i = 1, #entries do
        local e = entries[i]
        if size + #e + 1 > UCS.maxPayload and #buf > 0 then
            send(prefix .. table.concat(buf, ";"))
            buf = {}
            size = 0
        end
        table.insert(buf, e)
        size = size + #e + 1
    end
    if #buf > 0 then
        send(prefix .. table.concat(buf, ";"))
    end
end

local function now()
    return os.clock()
end

-- Wall clock (os.clock is process CPU time). LuaSocket is loaded in LuaExportStart.
local function wall()
    if UCS.socket and UCS.socket.gettime then return UCS.socket.gettime() end
    return os.clock()
end

local function getSelfName()
    local ok, data = pcall(LoGetSelfData)
    if ok and type(data) == "table" and data.Name then
        return tostring(data.Name)
    end
    return ""
end

-- Forget everything learnt about the current aircraft's flight controls. Called when leaving an
-- aircraft (standby) and when a different flight-control list arrives, so that nothing (calibration,
-- mirror state, a pending trim hand-over) leaks from one aircraft or seat to the next.
local function resetFlightState()
    UCS.fremote = {}
    UCS.fremoteAt = 0
    UCS.fsent = {}
    UCS.injected = {}
    UCS.injectOff = {}
    UCS.cal = {}
    UCS.axisPause, UCS.axisPauses, UCS.axisOff = {}, {}, {}
    UCS.mirroring = false          -- set silently: no trim reset / hand-over for a change of aircraft
    UCS.handoff = nil
    UCS.master, UCS.seat = nil, nil
    if UCS.extReset then UCS.extReset() end
end

local function goStandby(reason)
    if UCS.active then
        log("Standby: " .. tostring(reason))
    end
    UCS.active = false
    UCS.lastValues = {}
    UCS.ignoreUntil = {}
    UCS.readyAt, UCS.readyMT, UCS.warm, UCS.pendingSet, UCS.snapAt = nil, nil, false, {}, nil
    for _, k in ipairs(UCS.knobs or {}) do k.sent, k.target, k.fullText = nil, nil, nil end
    for _, r in ipairs(UCS.radios or {}) do r.sent, r.target, r.fullText, r.next = nil, nil, nil, nil end
    UCS.hookW, UCS.hookSeen, UCS.nextHookRead = {}, {}, nil
    resetFlightState()
end

local function activateIfPossible()
    local p = UCS.profile
    if not p then
        goStandby("no profile")
        return
    end
    -- If LoGetSelfData is blocked by the server (export restrictions) the name
    -- is empty: trust the Client, which also knows the type from the GameGUI hook.
    if UCS.selfName == "" or string.lower(UCS.selfName) == string.lower(p.aircraft) then
        if not UCS.active then
            log("Active: " .. p.aircraft .. " (" .. tostring(p.count) .. " args)")
            UCS.readyAt, UCS.readyMT, UCS.warm, UCS.pendingSet, UCS.snapAt = nil, nil, false, {}, nil
        end
        UCS.active = true
        UCS.lastValues = {}
        UCS.forceAll = false
    else
        goStandby("aircraft mismatch " .. UCS.selfName .. " vs " .. p.aircraft)
    end
end

local function reportSelf()
    send("SELF|" .. UCS.selfName .. "|" .. (UCS.active and "1" or "0"))
end

-- -----------------------------------------------------------------------------
-- Incoming commands
-- -----------------------------------------------------------------------------
-- The cockpit exists and the simulation runs. While a crew member joins, UCS is active ~30 s before
-- DCS has loaded the aircraft (field test 2026-12-04): the crew's state arriving then cannot be applied
-- and the defaults that appear afterwards must not be taken for changes made in this seat.
local function cockpitReady(cockpit)
    if UCS.readyAt then return true end
    if not cockpit then return false end
    local ok, mt = pcall(LoGetModelTime)
    mt = ok and tonumber(mt) or nil
    if UCS.readyMT == nil then UCS.readyMT = mt or -1; return false end
    if mt and mt <= UCS.readyMT then return false end   -- not running yet (loading / paused)
    UCS.readyAt = wall()
    log("Cockpit ready")
    return true
end

local function inWarmup()
    return not UCS.readyAt or wall() - UCS.readyAt < UCS.warmup
end

local function applyRemote(payload)
    if not UCS.active or not UCS.profile then return end
    local cockpit = GetDevice(0)
    local t = now()
    local entries = split(payload, ";")
    if not UCS.warm then
        -- not ready: keep the crew's values, applied when the warm-up ends
        for i = 1, #entries do
            local kv = split(entries[i], "=")
            local arg, val = tonumber(kv[1]), tonumber(kv[2])
            if arg and val and UCS.profile.args[arg] then UCS.pendingSet[arg] = val end
        end
        return
    end
    for i = 1, #entries do
        local kv = split(entries[i], "=")
        local arg = tonumber(kv[1])
        local val = tonumber(kv[2])
        if arg and val then
            local def = not UCS.knobByArg[arg] and UCS.profile.args[arg]   -- knobs: synced by value
            -- Already in the requested position: do nothing. Some mods implement switches
            -- as toggles (each click flips the state, ignoring the value), so "clicking"
            -- a switch that already matches would invert it (e.g. UH-60L doors).
            local same = false
            if def and cockpit then
                local okc, cur = pcall(cockpit.get_argument_value, cockpit, arg)
                same = okc and type(cur) == "number" and math.abs(cur - val) < UCS.threshold
            end
            if def and same then
                UCS.lastValues[arg] = val
            elseif def then
                -- Loop prevention: lock this argument and remember the value
                UCS.ignoreUntil[arg] = t + UCS.lockTime
                UCS.lastValues[arg] = val
                local ok, err = pcall(function()
                    local dev = GetDevice(def.dev)
                    if dev then
                        dev:performClickableAction(def.cmd, val)
                    end
                end)
                if not ok then
                    log("performClickableAction failed arg " .. arg .. ": " .. tostring(err))
                    -- Fallback: at least move the animation so both cockpits match visually
                    if cockpit then pcall(function() cockpit:set_argument_value(arg, val) end) end
                end
            end
        end
    end
end

local diagOpen, diagClose -- defined in the Diagnostics section

local function handleMessage(msg)
    local parts = split(msg, "|")
    local kind = parts[1]
    if kind == "PROFILE_BEGIN" then
        UCS.pending = { aircraft = parts[2] or "", parts = tonumber(parts[3]) or 0, received = {}, args = {}, count = 0 }
    elseif kind == "PROFILE_PART" then
        local p = UCS.pending
        if p and parts[2] == p.aircraft then
            local idx = tonumber(parts[3]) or 0
            if not p.received[idx] then
                p.received[idx] = true
                local entries = split(parts[4] or "", ";")
                for i = 1, #entries do
                    local f = split(entries[i], ":")
                    local arg, dev, cmd = tonumber(f[1]), tonumber(f[2]), tonumber(f[3])
                    if arg and dev and cmd then
                        if not p.args[arg] then p.count = p.count + 1 end
                        p.args[arg] = { dev = dev, cmd = cmd }
                    end
                end
            end
        end
    elseif kind == "PROFILE_END" then
        local p = UCS.pending
        if p and parts[2] == p.aircraft then
            local got = 0
            for _ in pairs(p.received) do got = got + 1 end
            if got >= p.parts then
                UCS.profile = { aircraft = p.aircraft, args = p.args, count = p.count }
                UCS.pending = nil
                activateIfPossible()
            else
                log("Incomplete profile (" .. got .. "/" .. p.parts .. "), waiting for resend")
                UCS.pending = nil
                UCS.profile = nil
                goStandby("incomplete profile")
            end
            reportSelf()
        end
    elseif kind == "STANDBY" then
        UCS.profile = nil
        goStandby("requested by client")
        reportSelf()
    elseif kind == "SET" then
        applyRemote(parts[2] or "")
    elseif kind == "SNAPSHOT" then
        UCS.forceAll = true
    elseif kind == "FLIGHT" then
        local list = {}
        local entries = split(parts[2] or "", ";")
        for i = 1, #entries do
            local f = split(entries[i], ":")
            local arg, mn, mx = tonumber(f[1]), tonumber(f[3]), tonumber(f[4])
            if arg and f[2] and mn and mx and mn ~= mx then
                table.insert(list, { arg = arg, axis = f[2], min = mn, max = mx })
            end
        end
        local text = parts[2] or ""
        if text ~= UCS.flightText then
            UCS.flightText = text
            resetFlightState()
            -- new columns for the new aircraft
            if UCS.diag then diagClose(); UCS.flight = list; diagOpen() end
        end
        UCS.flight = list
        UCS.fsent = {}
        log("Flight-control args: " .. #list)
    elseif kind == "FMODE" then
        UCS.fsend = parts[2] == "1"
        local inject = parts[3] == "1" or parts[3] == "2"
        UCS.fforce = parts[3] == "2"
        UCS.hookSeat = tonumber(parts[6] or "")
        local diag = parts[4] == "1"
        -- axis=cmd:sign,cmd:sign;...  (candidates in order, see calibrate())
        local cmds = {}
        local entries = split(parts[5] or "", ";")
        for i = 1, #entries do
            local kv = split(entries[i], "=")
            local list = {}
            local cands = split(kv[2] or "", ",")
            for j = 1, #cands do
                local cs = split(cands[j], ":")
                local cmd, sign = tonumber(cs[1]), tonumber(cs[2]) or 1
                if cmd then table.insert(list, { cmd = cmd, sign = (sign < 0) and -1 or 1 }) end
            end
            if kv[1] and #list > 0 then cmds[kv[1]] = list end
        end
        local changed = table.concat(entries, ";") ~= UCS.fcmdsText
        UCS.fcmdsText = table.concat(entries, ";")
        UCS.fcmds = cmds
        if changed then UCS.cal = {} end
        if inject ~= UCS.finject then
            log("Flight input mirror (experimental): " .. (inject and "ON" or "OFF"))
            UCS.injected = {}
            UCS.injectOff = {}
            UCS.axisPause, UCS.axisPauses, UCS.axisOff = {}, {}, {}
            UCS.cal = {}
        end
        UCS.finject = inject
        if diag and not UCS.diag then diagOpen() elseif not diag and UCS.diag then diagClose() end
        UCS.fdiag = diag
    elseif kind == "TRIM" then
        local r, re, st, rs = tonumber(parts[2] or ""), tonumber(parts[3] or ""), tonumber(parts[4] or ""), tonumber(parts[5] or "")
        if rs and ((r and re) or st) then
            UCS.trim = { release = r, releaseEnd = re, set = st, reset = rs }
        else
            UCS.trim = nil
        end
    elseif kind == "EXTDEF" then
        local text = table.concat(parts, "|", 2)
        if text ~= UCS.ext.text then
            local groups, byArg = {}, {}
            for i = 2, #parts do
                local ac = split(parts[i], ":")
                local g = { args = {}, cmds = {}, prefer = {}, hasPrefer = false }
                for _, a in ipairs(split(ac[1] or "", ",")) do local n = tonumber(a); if n then table.insert(g.args, n) end end
                for _, c in ipairs(split(ac[2] or "", ",")) do local n = tonumber(c); if n then table.insert(g.cmds, n) end end
                for _, pr in ipairs(split(ac[3] or "", "/")) do
                    local kv = split(pr, ">")
                    local a = tonumber(kv[1])
                    if a then
                        g.prefer[a] = {}
                        for _, c in ipairs(split(kv[2] or "", ",")) do local n = tonumber(c); if n then table.insert(g.prefer[a], n) end end
                        g.hasPrefer = true
                    end
                end
                if #g.args > 0 and #g.cmds > 0 then
                    table.insert(groups, g)
                    for _, a in ipairs(g.args) do byArg[a] = byArg[a] or g end
                end
            end
            UCS.ext.groups, UCS.ext.byArg, UCS.ext.text = groups, byArg, text
            if UCS.extReset then UCS.extReset() end
            log("External states: " .. #groups .. " group(s)")
            if UCS.diag then diagClose(); diagOpen() end   -- columns for the new external states
        end
    elseif kind == "KNOBDEF" then
        local text = parts[2] or ""
        if text ~= UCS.knobText then
            UCS.knobText = text
            UCS.knobs, UCS.knobByArg = {}, {}
            for _, entry in ipairs(split(text, ";")) do
                local f = split(entry, ":")
                local k = { arg = tonumber(f[1]), dev = tonumber(f[2]), cmd = tonumber(f[3]), param = f[4],
                            step = tonumber(f[5]) or 1, wrap = tonumber(f[6]) or 0 }
                local drawArg = string.match(k.param or "", "^@(%d+)$")
                if drawArg then k.drawArg = tonumber(drawArg) end
                if f[7] == "=" then
                    -- state set by value (UH-60L AI gunner ROE): the command is sent with the value itself
                    k.set = true
                elseif f[7] and string.sub(f[7], 1, 1) == ">" then
                    -- one-way action (MH-6J deploy gunners): the key only brings the draw argument to this
                    -- value, it cannot be undone
                    k.oneWay = tonumber(string.sub(f[7], 2))
                    if not k.oneWay or not k.drawArg then k.param = nil end
                elseif f[7] and f[7] ~= "" then
                    -- text toggle: the parameter holds one of these words, one key press = next word
                    k.values = split(f[7], "/")
                    k.wrap, k.step = #k.values, 1
                end
                if k.arg and k.dev and k.cmd and k.param and k.param ~= "" and k.step > 0 then
                    table.insert(UCS.knobs, k)
                    UCS.knobByArg[k.arg] = k
                end
            end
            log("Relative knobs: " .. #UCS.knobs)
        end
    elseif kind == "RADIODEF" then
        local text = parts[2] or ""
        if text ~= UCS.radioText then
            UCS.radioText = text
            UCS.radios, UCS.radioByArg = {}, {}
            for _, entry in ipairs(split(text, ";")) do
                local f = split(entry, ":")
                local r = { arg = tonumber(f[1]), modeArg = tonumber(f[2]), modeStep = tonumber(f[3]),
                            manual = tonumber(f[4]) or -1, preset = tonumber(f[5]) or -1,
                            params = {}, weights = {}, base = tonumber(f[7]) or 0, digits = {} }
                for _, p in ipairs(split(f[6] or "", ",")) do
                    local name, w = string.match(p, "^([%w_]+)%*(%-?[%d%.]+)$")
                    if name and tonumber(w) then table.insert(r.params, name); table.insert(r.weights, tonumber(w)) end
                end
                for _, d in ipairs(split(f[8] or "", ",")) do
                    local x = split(d, "/")
                    local dg = { khz = tonumber(x[1]), count = tonumber(x[2]), up = tonumber(x[3]), down = tonumber(x[4]),
                                 cursor = tonumber(x[5]) or 0, dev = tonumber(x[6]) or 0, clamp = x[7] == "1" }
                    if dg.khz and dg.khz > 0 and dg.count and dg.up and dg.down then table.insert(r.digits, dg) end
                end
                table.sort(r.digits, function(a, b) return a.khz > b.khz end)   -- largest first
                local p = split(f[9] or "", "/")
                r.presetUp, r.presetCount = tonumber(p[1]) or 0, tonumber(p[2]) or 0
                -- one knob for every digit, and a cursor that picks the digit (ARC-210)
                local c = split(f[10] or "", "/")
                if c[1] and c[1] ~= "" and tonumber(c[2]) and tonumber(c[5]) then
                    r.cursorParam, r.cursorKey, r.cursorValue = c[1], tonumber(c[2]), tonumber(c[3]) or 1
                    r.cursorFirst, r.cursorCount = tonumber(c[4]) or 1, tonumber(c[5])
                end
                -- a two-way choice from a manual frequency up, flipped under a line cursor (ARC-210 AM/FM)
                local g = split(f[11] or "", "/")
                if g[1] and g[1] ~= "" and tonumber(g[2]) and tonumber(g[3]) and g[5] and g[5] ~= "" and tonumber(g[6]) and tonumber(g[10]) then
                    r.toggle = { param = g[1], minKhz = tonumber(g[2]), key = tonumber(g[3]), keyValue = tonumber(g[4]) or 1,
                                 lineParam = g[5], lineKey = tonumber(g[6]), lineValue = tonumber(g[7]) or 1,
                                 linePos = tonumber(g[8]) or 0, lineFirst = tonumber(g[9]) or 0, lineCount = tonumber(g[10]) }
                end
                -- a manual frequency typed on a keypad (UH-60L ARC-201)
                local kp = split(f[12] or "", "/")
                local kd = split(kp[2] or "", ",")
                if tonumber(kp[1]) and #kd == 10 and tonumber(kp[3]) and tonumber(kp[4]) and tonumber(kp[5]) and tonumber(kp[6]) then
                    r.keypad = { dev = tonumber(kp[1]), digits = {}, freq = tonumber(kp[3]), clr = tonumber(kp[4]),
                                 ent = tonumber(kp[5]), len = tonumber(kp[6]) }
                    for i = 1, 10 do r.keypad.digits[i] = tonumber(kd[i]) end
                end
                r.maxTries = r.cursorParam and (2 * #r.digits + 2) or 3
                if r.toggle then r.maxTries = r.maxTries + 2 end
                if r.arg and r.modeArg and r.modeStep and r.modeStep > 0 and #r.params > 0 then
                    table.insert(UCS.radios, r)
                    UCS.radioByArg[r.arg] = r
                end
            end
            log("Radios synced by display: " .. #UCS.radios)
        end
    elseif kind == "EXTSET" then
        local t = wall()
        for _, e in ipairs(split(parts[2] or "", ";")) do
            local kv = split(e, "=")
            local knob = string.match(kv[1] or "", "^k(%d+)$")
            local k = knob and UCS.knobByArg[tonumber(knob)]
            local kval = tonumber(kv[2])
            -- the time limit starts when this seat can act on it (a crew state received while the aircraft
            -- loads would otherwise be given up before the warm-up ends)
            if k and kval then k.target, k.targetAt = kval, UCS.warm and t or nil end
            local r = knob and UCS.radioByArg[tonumber(knob)]
            if r and kval then r.target, r.targetAt, r.tries, r.presses, r.moves = kval, UCS.warm and t or nil, 0, 0, 0 end
            local arg, val = tonumber(kv[1]), tonumber(kv[2])
            if arg and val and UCS.ext.byArg[arg] then
                -- the crew confirming a state this seat sent is not a change of theirs (field test
                -- 2026-12-04: the confirmation of an opened door made the copilot's next close undo itself)
                local mine = UCS.ext.announced[arg]   -- { v =, at = } of the last state this seat sent
                local echo = mine and t - mine.at < 6 and math.abs(mine.v - val) <= 0.05
                if echo then UCS.ext.announced[arg] = nil end
                if not echo and (UCS.ext.remote[arg] == nil or math.abs(UCS.ext.remote[arg] - val) > 0.02) then
                    UCS.ext.remoteAt[arg] = t
                end
                UCS.ext.remote[arg] = val
                UCS.ext.tries[arg] = 0       -- a new state from the crew: allow new tries
            end
        end
    elseif kind == "FSET" then
        local entries = split(parts[2] or "", ";")
        for i = 1, #entries do
            local kv = split(entries[i], "=")
            local arg, val = tonumber(kv[1]), tonumber(kv[2])
            if arg and val then UCS.fremote[arg] = val end
        end
        UCS.fremoteAt = wall()
    end
end

local function receiveAll()
    if not UCS.udp then return end
    for _ = 1, 64 do
        local data = UCS.udp:receive()
        if not data then break end
        local ok, err = pcall(handleMessage, data)
        if not ok then log("message error: " .. tostring(err)) end
    end
end

-- -----------------------------------------------------------------------------
-- Argument scanning
-- -----------------------------------------------------------------------------
local function scanArguments()
    if not UCS.active or not UCS.profile then return end
    local cockpit = GetDevice(0)
    if not cockpitReady(cockpit) then return end
    local t = now()
    local warming = inWarmup()
    if not warming and not UCS.warm then
        -- warm-up over: apply what the crew sent meanwhile, then refresh the client's copy
        UCS.warm = true
        local queued, n = {}, 0
        for arg, val in pairs(UCS.pendingSet) do
            table.insert(queued, arg .. "=" .. string.format("%.3f", val))
            n = n + 1
        end
        UCS.pendingSet = {}
        log("Warm-up done, applying " .. n .. " crew value(s) received while loading")
        if n > 0 then applyRemote(table.concat(queued, ";")) end
        UCS.snapAt = wall() + UCS.lockTime + 0.5
    end
    if UCS.snapAt and wall() >= UCS.snapAt then
        UCS.snapAt = nil
        UCS.forceAll = true
    end
    local changes = {}
    local snapshot = {}
    local force = UCS.forceAll
    UCS.forceAll = false
    for arg, _ in pairs(UCS.profile.args) do
        local ok, val = pcall(cockpit.get_argument_value, cockpit, arg)
        if UCS.knobByArg[arg] then ok = false end   -- relative knob: its animation is not its value
        if ok and type(val) == "number" then
            local entry = arg .. "=" .. string.format("%.3f", val)
            if force then
                -- Full state for the Client (stored locally, not broadcast)
                table.insert(snapshot, entry)
            end
            local locked = UCS.ignoreUntil[arg] and t < UCS.ignoreUntil[arg]
            if warming then
                -- defaults still being set by the mod: baseline only, nothing is sent
                UCS.lastValues[arg] = val
            elseif locked then
                -- Track silently while a remote command is settling
                UCS.lastValues[arg] = val
            else
                UCS.ignoreUntil[arg] = nil
                local last = UCS.lastValues[arg]
                if last == nil then
                    UCS.lastValues[arg] = val
                elseif math.abs(val - last) > UCS.threshold then
                    UCS.lastValues[arg] = val
                    table.insert(changes, entry)
                end
            end
        end
    end
    if #snapshot > 0 then
        sendChunked("SNAP|", snapshot)
    end
    if #changes > 0 then
        sendChunked("ARG|", changes)
    end
end


-- -----------------------------------------------------------------------------
-- Flight controls
-- -----------------------------------------------------------------------------
local function readArg(cockpit, arg)
    local ok, val = pcall(cockpit.get_argument_value, cockpit, arg)
    if ok and type(val) == "number" then return val end
    return nil
end

-- Argument value (gauge output range) -> -1..1 joystick axis
local function toAxis(f, v)
    local n = 2 * (v - f.min) / (f.max - f.min) - 1
    if n > 1 then n = 1 elseif n < -1 then n = -1 end
    return n
end

-- -----------------------------------------------------------------------------
-- Who has the controls
-- -----------------------------------------------------------------------------
local function readControl()
    local master, seat = nil, nil
    for _, fn in ipairs({ "LoGetHelicopterFMData", "LoGetFMData" }) do
        local f = _G[fn]
        if master == nil and type(f) == "function" then
            local ok, fm = pcall(f)
            if ok and type(fm) == "table" and type(fm.master) == "boolean" then master = fm.master end
        end
    end
    if type(LoGetPlayerSeat) == "function" then
        local ok, n = pcall(LoGetPlayerSeat)
        if ok and type(n) == "number" then seat = n end
    end
    return master, seat
end

-- Value of a cockpit parameter (nil when the mod does not have it)
local function cockpitParam(name)
    if type(list_cockpit_params) ~= "function" then return nil end
    local ok, list = pcall(list_cockpit_params)
    if not ok or type(list) ~= "string" then return nil end
    return tonumber(string.match(list, "%f[%w_]" .. name .. ":%s*(%-?[%d%.]+)"))
end

-- -----------------------------------------------------------------------------
-- Trim hand-over (verified on the OH-6A, 2026-11-17)
--   losing the controls : trim reset   -> the mirrored stick shows exactly the pilot's
--   taking the controls : trim release (+ release end, or trim set) while the input still holds the
--                         pilot's stick, then input back to centre -> this seat's trim is the position
--                         the aircraft was being flown with, so a spring joystick at centre continues
--                         seamlessly. Skipped for force-feedback / springless sticks (TRIMMING_METHOD 1).
-- -----------------------------------------------------------------------------
local function trimSupported()
    if not UCS.trim then return false end
    local method = cockpitParam("TRIMMING_METHOD")
    if method ~= nil and method ~= 0 then return false end
    -- UH-60L option "Cyclic Trim Type": 0 = None (no trim to hand over)
    return cockpitParam("CYCLIC_TRIM_TYPE") ~= 0
end

-- Axes the trim holds (yaw only when the mod's pedal trim is on)
local function trimAxes()
    local axes = { "pitch", "roll" }
    if cockpitParam("PEDAL_TRIM") == 1 then table.insert(axes, "yaw") end
    return axes
end

local function startHandoff(t)
    if not trimSupported() then return end
    -- every trimmed axis must be calibrated, or so close to centre that its direction does not matter
    local h = { stage = 1, due = t, axes = {} }
    for _, axis in ipairs(trimAxes()) do
        local cal, cands, inj = UCS.cal[axis], UCS.fcmds[axis], UCS.injected[axis]
        local c = cands and cal and cands[cal.idx]
        if cal and cal.ok and c and inj then
            h.axes[axis] = { cmd = c.cmd, sign = c.sign, value = inj * c.sign }   -- injected, in axis units
        elseif c and inj and math.abs(inj) <= 0.15 then
            -- not calibrated but close to centre: no known direction, so just ramp its input to 0 in 1 s
            h.axes[axis] = { cmd = c.cmd, sign = c.sign, value = inj * c.sign, ramp = inj * c.sign }
        elseif inj and math.abs(inj) > 0.15 then
            send("DIAG|Trim hand-over skipped: the " .. axis .. " mirror was not calibrated yet")
            return
        end
    end
    -- goal = where the stick is NOW (the crew member's position), read before the trim starts to change
    local cockpit = GetDevice(0)
    for i = 1, #UCS.flight do
        local f = UCS.flight[i]
        local a = h.axes[f.axis]
        if a and not a.f then
            local v = cockpit and readArg(cockpit, f.arg)
            a.f, a.goal = f, v and toAxis(f, v) or a.value
        end
    end
    UCS.handoff = h
end

-- 0.1.15: back to the 0.1.10 hand-over (field test 2026-12-05: cancelling it when the stick moved, and
-- re-injecting DCS snaps, felt worse than the original issue). Kept from later versions: the UH-60L
-- release + set, no writes to an axis already back at centre, and a quick release when the trim never
-- shows in the stick (UH-60L "Central Position Mode"), instead of holding the input for 5 s.
local HANDOFF_MAX = 5.0       -- s, longest the input is held after the trim is set

-- End of a trim release the way the mod's own binding ends it (MH-6J: release end; UH-60L: the button
-- sends "release" when pressed and "set" when let go)
local function trimReleaseEnd(tr)
    if tr.releaseEnd then pcall(LoSetCommand, tr.releaseEnd, 1)
    elseif tr.set then pcall(LoSetCommand, tr.set, 1) end
end

local function runHandoff(t)
    local h = UCS.handoff
    if not h or t < h.due then return end
    local tr = UCS.trim
    if h.stage == 1 then
        if tr.release then pcall(LoSetCommand, tr.release, 1) else pcall(LoSetCommand, tr.set, 1) end
        h.stage, h.due = 2, t + 0.15
    elseif h.stage == 2 then
        if tr.release then trimReleaseEnd(tr) end
        -- compensation starts on this very frame: the mod begins fading the trim in right away
        h.stage, h.due, h.started = 4, t, t
    else
        -- the mod fades the new trim in: lower the input by exactly what the trim already holds, so
        -- input + trim stays on the goal; done when the input is back to centre
        local cockpit = GetDevice(0)
        local done = true
        local since = t - h.started
        for axis, a in pairs(h.axes) do
            if a.fin then
                -- input back at centre: never write to it again (an axis done early must not hold the
                -- stick while the others finish)
            elseif a.ramp then
                local want = a.ramp * math.max(0, 1 - (t - (a.rampAt or h.started)) / (a.rampTime or 1.0))
                if math.abs(want) < 0.01 then want = 0 end
                a.value = want
                pcall(LoSetCommand, a.cmd, want * a.sign)
                if want ~= 0 then done = false else a.fin = true end
            elseif a.f and cockpit then
                local v = readArg(cockpit, a.f.arg)
                if v then
                    local trimNow = toAxis(a.f, v) - a.value
                    if math.abs(trimNow) >= 0.25 * math.abs(a.goal) then a.seen = true end
                    if not a.seen and since > 0.4 and math.abs(a.goal) > 0.02 then
                        -- no trim in the stick (UH-60L "Central Position Mode", AFCS trim off...):
                        -- give the axis back quickly instead of holding it
                        a.ramp, a.rampAt, a.rampTime = a.value, t, 0.3
                        h.unseen = h.unseen or {}
                        table.insert(h.unseen, axis)
                        done = false
                    else
                        local want = a.goal - trimNow
                        if want > 1 then want = 1 elseif want < -1 then want = -1 end
                        -- never move away from centre: the input only goes down towards 0 (past it = 0)
                        if want ~= 0 and (want > 0) ~= (a.value > 0) then want = 0
                        elseif math.abs(want) > math.abs(a.value) then want = a.value * 0.9 end
                        if math.abs(want) < 0.01 or since > HANDOFF_MAX then want = 0 end
                        a.value = want
                        pcall(LoSetCommand, a.cmd, want * a.sign)
                        if want ~= 0 then done = false else a.fin = true end
                    end
                end
            end
        end
        if done then
            local names = {}
            for axis, _ in pairs(h.axes) do table.insert(names, axis) end
            table.sort(names)
            UCS.handoff = nil
            if h.unseen then
                table.sort(h.unseen)
                send("DIAG|Trim hand-over: the trim did not show in the stick (" .. table.concat(h.unseen, ", ") ..
                    "), input released - check the mod's trim option (UH-60L: Cyclic Trim Type) and the AFCS TRIM switch")
            end
            log("Trim handed over (" .. table.concat(names, ", ") .. ")")
            send("DIAG|Trim handed over: your trim now holds the stick position the crew member was flying with (" ..
                table.concat(names, ", ") .. string.format(", %.1f s)", t - h.started))
        else
            h.due = t   -- every frame
        end
    end
end

-- The mirror runs only in a seat that does not fly the aircraft.
local function mirrorAllowed()
    if not UCS.finject then return false end
    if UCS.fforce then return true end
    if UCS.master ~= nil then return not UCS.master end
    if UCS.seat ~= nil then return UCS.seat > 0 end
    if UCS.hookSeat ~= nil then return UCS.hookSeat > 1 end
    return false
end

local function updateControl(t)
    runHandoff(t)
    -- every frame: the mirror must stop on the very frame this seat takes the controls
    local master, seat = readControl()
    local changed = master ~= UCS.master or seat ~= UCS.seat
    UCS.master, UCS.seat = master, seat
    local mirroring = mirrorAllowed()
    if mirroring ~= UCS.mirroring then
        changed = true
        -- trim hand-over, only on a real change of controls reported by DCS
        if UCS.master ~= nil and UCS.finject then
            if mirroring and UCS.trim and trimSupported() then
                pcall(LoSetCommand, UCS.trim.reset, 1)
                UCS.handoff = nil
                send("DIAG|Trim reset: you do not have the controls, your stick shows the crew member's")
            elseif not mirroring and UCS.master == true then
                startHandoff(t)          -- copies UCS.injected before it is cleared below
            end
        end
        UCS.mirroring = mirroring
        -- start each mirror period clean (pauses, calibration of axes that never followed)
        UCS.injected, UCS.injectOff = {}, {}
        UCS.axisPause, UCS.axisPauses = {}, {}
        log("Flight input mirror " .. (mirroring and "ACTIVE (this seat does not have the controls)" or "inactive"))
    end
    if changed or t >= UCS.nextCtrlSend then
        UCS.nextCtrlSend = t + 2
        send("CTRL|" .. (master == nil and "?" or (master and "1" or "0")) .. "|" ..
            (seat == nil and "?" or tostring(seat)) .. "|" .. (mirroring and "1" or "0"))
    end
end

local function sendFlight(cockpit, t)
    if not UCS.fsend or UCS.mirroring or #UCS.flight == 0 or t < UCS.nextFlt then return end
    UCS.nextFlt = t + UCS.fltInterval
    -- Changes at 30 Hz, plus the full state every 0.4 s: a crew member who joins or loses the
    -- controls gets every axis at once instead of waiting for the pilot to move it (field test
    -- 2026-11-17: axes without a value flickered in the copilot seat).
    local full = t >= (UCS.nextFullFlt or 0)
    if full then UCS.nextFullFlt = t + 0.4 end
    local out = {}
    for i = 1, #UCS.flight do
        local f = UCS.flight[i]
        local v = readArg(cockpit, f.arg)
        if v then
            local last = UCS.fsent[f.arg]
            if full or last == nil or math.abs(v - last) > 0.002 then
                UCS.fsent[f.arg] = v
                table.insert(out, f.arg .. "=" .. string.format("%.4f", v))
            end
        end
    end
    if #out > 0 then send("FLT|" .. table.concat(out, ";")) end
end

-- Feeds the remote stick position into this seat as joystick input.
--
-- Each axis has a list of candidate commands (FMODE "pitch=2001:1,2001:-1"): mods differ in the input
-- they read and in its direction (OH-6A: pitch inverted, collective on the thrust axis 2004 inverted).
-- Calibration (robust to a moving stick): inject with a candidate and wait until the received
-- position has been steady (+-0.05) and clearly deflected (>0.15) for 0.5 s, then compare:
--   animation = received        -> candidate kept
--   animation = -received       -> jump to the same command with the opposite sign
--   anything else               -> next candidate
-- When no candidate works, start over 10 s later (never disabled for good: the pilot may simply
-- have been moving the stick, field test 2026-11-17).
local function calibrate(f, axis, cands, cal, la, target, t)
    if cal.retryAt then
        if t < cal.retryAt then return end
        cal.retryAt, cal.idx, cal.since, cal.candIdx = nil, 1, nil, nil
    end
    if math.abs(target) < 0.15 then cal.since = nil; return end
    if not cal.since or math.abs(target - (cal.ref or target)) > 0.05 then
        cal.since, cal.ref = t, target
        return
    end
    if t - cal.since < 0.5 then return end
    -- The candidate must have been injected long enough to move the control (OH-6A collective takes
    -- ~0.85 s): otherwise a control that already sat where the crew member's is (both collectives
    -- down when the mirror starts) "matches" before the injection did anything, and the wrong
    -- direction is kept (field test 2026-11-20: collective calibrated non-inverted, mirrored upside down).
    if not cal.candAt or t - cal.candAt < 1.2 then return end
    local c = cands[cal.idx]
    -- levers are not always linear (OH-6A throttle idles at 0.09): a bit more tolerance there
    local tol = (axis == "throttle" or axis == "collective") and 0.2 or 0.12
    if math.abs(la - target) < tol then
        cal.ok = true
        log("Flight input mirror: " .. axis .. " calibrated, command " .. c.cmd .. (c.sign < 0 and " inverted" or ""))
        send("DIAG|Flight input mirror: " .. axis .. " uses command " .. c.cmd .. (c.sign < 0 and " (inverted)" or "") ..
            " (arg " .. f.arg .. ")")
        return
    end
    cal.since = nil
    if math.abs(la + target) < tol then
        for j = 1, #cands do
            if cands[j].cmd == c.cmd and cands[j].sign == -c.sign then cal.idx = j; return end
        end
    end
    cal.idx = cal.idx + 1
    if cal.idx > #cands then
        cal.retryAt = t + 10
        send("DIAG|Flight input mirror: " .. axis .. " - no candidate command moves arg " .. f.arg ..
            string.format(" yet (local %.2f vs received %.2f); retrying in 10 s.", la, target))
    end
end

local function injectFlight(cockpit, t)
    if not UCS.mirroring or #UCS.flight == 0 then return end
    if t - UCS.fremoteAt > 1.5 then return end          -- stream stopped (full state every 0.4 s): leave inputs alone
    for i = 1, #UCS.flight do
        local f = UCS.flight[i]
        local axis = f.axis
        local cands = UCS.fcmds[axis]
        local rv = UCS.fremote[f.arg]
        if cands and #cands > 0 and rv and not UCS.axisOff[axis] and t >= (UCS.axisPause[axis] or 0) then
            local target = toAxis(f, rv)
            local cal = UCS.cal[axis]
            if not cal then cal = { idx = 1 }; UCS.cal[axis] = cal end
            local lv = readArg(cockpit, f.arg)
            local la = lv and toAxis(f, lv)
            local paused = false
            if la and UCS.injected[axis] then
                if not cal.ok then
                    calibrate(f, axis, cands, cal, la, target, t)
                elseif UCS.master == nil and math.abs(la - target) > 0.25 then
                    -- Fallback mode only (DCS does not report who has the controls): the local
                    -- control disagrees for more than 1 s -> pause that axis for 3 s.
                    UCS.injectOff[axis] = UCS.injectOff[axis] or t
                    if t - UCS.injectOff[axis] > 1.0 then
                        paused = true
                        UCS.axisPause[axis] = t + 3
                        UCS.injectOff[axis] = nil
                        UCS.injected[axis] = nil
                        UCS.axisPauses[axis] = (UCS.axisPauses[axis] or 0) + 1
                        log("Flight input mirror: " .. axis .. " paused, local input detected")
                        send("DIAG|Flight input mirror: " .. axis .. " paused 3 s, the local control disagrees (arg " .. f.arg ..
                            string.format(", local %.2f vs received %.2f)", la, target))
                        if UCS.axisPauses[axis] >= 3 then
                            UCS.axisOff[axis] = true
                            send("DIAG|Flight input mirror: " .. axis .. " DISABLED after 3 pauses (the local control keeps moving)")
                        end
                    end
                elseif UCS.master ~= nil and math.abs(la - target) > 0.5 then
                    -- Calibrated, DCS says who flies, yet the control stays far from the crew member's:
                    -- the calibration was wrong (direction or command). Calibrate again (max 3 times).
                    cal.badSince = cal.badSince or t
                    if t - cal.badSince > 2.0 then
                        cal.badSince, cal.ok, cal.since = nil, nil, nil
                        cal.recal = (cal.recal or 0) + 1
                        if cal.recal > 3 then
                            UCS.axisOff[axis] = true
                            send("DIAG|Flight input mirror: " .. axis .. " DISABLED, it keeps going elsewhere after 3 calibrations")
                        else
                            log("Flight input mirror: " .. axis .. " off target after calibration, calibrating again")
                            send("DIAG|Flight input mirror: " .. axis .. string.format(
                                " calibrating again (local %.2f vs received %.2f)", la, target))
                        end
                    end
                else
                    cal.badSince = nil
                    UCS.injectOff[axis] = nil
                    UCS.axisPauses[axis] = 0
                end
            end
            local c = cands[cal.idx]
            if c and cal.candIdx ~= cal.idx then cal.candIdx, cal.candAt = cal.idx, t end
            if c and not paused and not UCS.axisOff[axis] then   -- no candidate while waiting to retry
                local cmdValue = target * c.sign
                pcall(LoSetCommand, c.cmd, cmdValue)
                UCS.injected[axis] = cmdValue
            end
        end
    end
end



-- -----------------------------------------------------------------------------
-- External states (0.1.6): doors, landing light... that the mod changes only from the keyboard.
-- The profile lists, per mod script, the external draw args it animates and the key commands it
-- listens to (EXTDEF). A settled local change is sent (EXT); a crew member whose settled value
-- differs presses the mod's own command, learning which one fixes that argument. Guards: only
-- settled, non-negative values; a try that changes something else is undone; max tries per arg.
-- -----------------------------------------------------------------------------
local function extReset()
    UCS.ext.loc, UCS.ext.sent, UCS.ext.remote, UCS.ext.remoteAt = {}, {}, {}, {}
    UCS.ext.learned, UCS.ext.bad, UCS.ext.tries, UCS.ext.blocked = {}, {}, {}, {}
    UCS.ext.pending, UCS.ext.primed = nil, false
    UCS.ext.ownAt, UCS.ext.appliedAt, UCS.ext.appliedTo, UCS.ext.flick = {}, {}, {}, {}
    UCS.ext.announced, UCS.ext.base, UCS.ext.early, UCS.ext.dv, UCS.ext.prev = {}, {}, {}, {}, {}
    UCS.ext.lastJump, UCS.ext.win = {}, {}
    UCS.ext.nextScan, UCS.ext.nextApply, UCS.ext.nextFull = 0, 0, 0
    UCS.ext.startAt = nil
end

-- Mod hook (UCS-ModHook.lua, 0.1.13): in the seat that does not own the aircraft, the mod's writes to an
-- argument the network drives are left out (no flicker) and its own value is published as the cockpit
-- parameter UCS_W<arg>: that is this seat's state, the drawn one is the owner's.
local function hookFrame(t)
    if t < (UCS.nextHookRead or 0) then return end
    UCS.nextHookRead = t + 0.05
    local w = {}
    -- the seat that owns the aircraft draws its own state: never take a hook value there
    local owner
    if UCS.seat ~= nil then owner = UCS.seat == 0 else owner = UCS.hookSeat == nil or UCS.hookSeat <= 1 end
    if not owner and type(list_cockpit_params) == "function" then
        local ok, list = pcall(list_cockpit_params)
        if ok and type(list) == "string" then
            -- cockpit parameters outlive the aircraft (field test 2026-12-05: the values of the previous
            -- flight came back in the next one, in the owner seat): a value counts only while the hook
            -- keeps writing it, seen by its write counter UCS_WT<arg> moving
            local seen = UCS.hookSeen
            for a, n in string.gmatch(list, "%f[%w_]UCS_WT(%d+):%s*([%-%d%.eE]+)") do
                local arg, cnt = tonumber(a), tonumber(n)
                if arg and cnt then
                    local s = seen[arg]
                    if not s then
                        seen[arg] = { n = cnt, at = nil }      -- first look: may be left over, not live yet
                    elseif s.n ~= cnt then
                        s.n, s.at = cnt, t
                    end
                end
            end
            for a, v in string.gmatch(list, "%f[%w_]UCS_W(%d+):%s*([%-%d%.eE]+)") do
                local arg, val = tonumber(a), tonumber(v)
                local s = arg and seen[arg]
                if val and s and s.at and t - s.at < 1 then w[arg] = val end
            end
        end
    end
    for arg, _ in pairs(w) do
        if UCS.hookW[arg] == nil and UCS.ext.byArg[arg] then
            send("DIAG|Mod hook: arg " .. arg .. " is drawn from the crew's aircraft, this seat's own value is kept by the hook")
        end
    end
    UCS.hookW = w
end

local function extRead(arg)
    local hv = UCS.hookW[arg]
    if hv ~= nil then return hv end
    local ok, v = pcall(LoGetAircraftDrawArgumentValue, arg)
    if ok and type(v) == "number" then return v end
    return nil
end

local function extSettled(e, arg, t, secs)
    local l = e.loc[arg]
    return l and t - l.since >= secs
end

-- Two writers on one argument (field test 2026-12-03, UH-60L doors in the copilot seat): DCS draws the
-- crew member's aircraft state received over the network while this PC's mod script writes its own state
-- every frame, so the door flickers between both values and never "settles". A door takes ~1 s end to
-- end: jumps > 0.3 between two scans 0.1 s apart are the two writers, 3 of them within 2 s = flickering.
local function extFlickering(e, arg, t)
    local f = e.flick[arg]
    return f ~= nil and f.since ~= nil
end

-- This PC's own value of a flickering argument: of the two values seen at the last jump, the one away
-- from the crew member's (the other one is the crew member's aircraft drawn by DCS)
local function extFlickerLocal(f, r)
    if not r or not f.a or not f.b then return nil end
    local far = math.abs(f.a - r) > math.abs(f.b - r) and f.a or f.b
    if math.abs(far - r) > 0.3 and far >= -0.05 and r >= -0.05 then return far end
    return nil
end

-- This seat owns the aircraft in multicrew: DCS shows its state to the other seats (which flicker), it
-- never flickers itself. LoGetPlayerSeat is 0-based; the hook's seat (fallback) is 1-based.
local function extOwner()
    if UCS.seat ~= nil then return UCS.seat == 0 end
    return UCS.hookSeat == nil or UCS.hookSeat <= 1
end

-- The other end of an on/off state (doors: 0 <-> 1); nil when the state is not at one end
local function extTarget(base)
    if not base then return nil end
    if math.abs(base) < 0.05 then return 1 end
    if math.abs(base - 1) < 0.05 then return 0 end
    return nil
end

-- Only commands known to change this argument: the ones the script itself ties to it, or the single
-- command of a script. Ambiguous cases are left alone (never guess in a crewed aircraft).
local function extCands(e, arg)
    local g = e.byArg[arg]
    if not g then return nil end
    local cands = g.prefer[arg]
    if not cands and not g.hasPrefer and #g.cmds == 1 then cands = g.cmds end
    return cands
end

-- Press the mod's command that should bring this argument to the crew member's value
local function extApply(e, arg, t)
    local g = e.byArg[arg]
    local cands = extCands(e, arg)
    if not cands then e.blocked[arg] = true; return end
    local cmd = e.learned[arg]
    if not cmd then
        for _, c in ipairs(cands) do
            if not (e.bad[arg] and e.bad[arg][c]) then cmd = c; break end
        end
    end
    e.tries[arg] = (e.tries[arg] or 0) + 1
    if not cmd or e.tries[arg] > 8 then
        e.blocked[arg] = true
        send("DIAG|External state: arg " .. arg .. " could not be synced (no key command of the mod changes it)")
        return
    end
    local before = {}
    for _, a in ipairs(g.args) do if e.loc[a] then before[a] = e.loc[a].v end end
    local switches = {}
    local cockpit = GetDevice(0)
    if cockpit and UCS.profile then
        for a, _ in pairs(UCS.profile.args) do switches[a] = readArg(cockpit, a) end
    end
    pcall(LoSetCommand, cmd, 1)
    for _, a in ipairs(g.args) do e.appliedAt[a], e.appliedTo[a] = t, nil end
    e.appliedTo[arg] = e.remote[arg]
    e.pending = { arg = arg, cmd = cmd, at = t, before = before, switches = switches }
end

-- A change seen here was made by the player in this seat (not by one of our presses): anything older
-- than 3 s after a press, or a change of the pressed argument away from the value we pressed for
-- (field test 2026-12-04: a door closed by the pilot right after UCS had opened it was undone).
local function extIsOwn(e, arg, t, target)
    if t - (e.appliedAt[arg] or -100) > 3 then return true end
    local to = e.appliedTo[arg]
    return to ~= nil and target ~= nil and math.abs(target - to) > 0.3
end

local function extFrame(t)
    local e = UCS.ext
    if #e.groups == 0 or type(LoGetAircraftDrawArgumentValue) ~= "function" then return end
    if not UCS.warm then return end   -- aircraft still loading: its defaults are not changes of this seat
    -- every frame: lowest and highest value of each argument since the last scan. Two writers that
    -- disagree show up as a spread even when the 0.1 s scan would always land on the same one of them
    for arg, _ in pairs(e.byArg) do
        local v = extRead(arg)
        if v then
            local w = e.win[arg]
            if not w then e.win[arg] = { lo = v, hi = v }
            else
                if v < w.lo then w.lo = v end
                if v > w.hi then w.hi = v end
            end
        end
    end
    if t < e.nextScan then return end
    e.nextScan = t + 0.1
    e.startAt = e.startAt or t
    local win = e.win
    e.win = {}

    -- 1) local values and how long each has been steady
    for arg, _ in pairs(e.byArg) do
        local v = extRead(arg)
        if v then
            local l = e.loc[arg]
            e.dv[arg] = v - (e.prev[arg] or v)   -- motion since the last scan (0.1 s)
            e.prev[arg] = v
            if not l then e.loc[arg] = { v = v, since = t }
            else
                local f = e.flick[arg]
                local w = win[arg]
                local spread = w and w.hi - w.lo > 0.3
                if spread or math.abs(v - l.v) > 0.3 then
                    if not f then f = { jumps = {} }; e.flick[arg] = f end
                    table.insert(f.jumps, t)
                    e.lastJump[arg] = t
                    if spread then f.a, f.b = w.lo, w.hi else f.a, f.b = l.v, v end
                end
                if f then
                    while #f.jumps > 0 and t - f.jumps[1] > 1 do table.remove(f.jumps, 1) end
                    if #f.jumps >= 2 and not f.since then
                        f.since = f.jumps[1]
                    elseif #f.jumps == 0 then
                        e.flick[arg] = nil   -- both writers agree again: this episode is over
                    end
                end
                if math.abs(v - l.v) > 0.02 then l.v, l.since = v, t end
            end
        end
    end

    -- 2) send settled changes; the first values after entering the aircraft are only primed (the crew
    --    member already there wins: newcomers get its state through the snapshot)
    local out, full = {}, {}
    local owner = extOwner()
    for arg, l in pairs(e.loc) do
        local flickering = extFlickering(e, arg, t)
        -- not settled while it jumped recently: the reads may have shown only the crew member's value for a while
        if t - l.since >= 0.5 and not flickering and t - (e.lastJump[arg] or -100) > 2.5 then
            table.insert(full, arg .. "=" .. string.format("%.3f", l.v))
            e.base[arg], e.early[arg] = l.v, nil
            if t - (e.appliedAt[arg] or -100) > 3 then e.appliedTo[arg] = nil end   -- that press is over
            local s = e.sent[arg]
            if s == nil then
                e.sent[arg] = l.v
            elseif math.abs(l.v - s) > 0.05 then
                e.sent[arg] = l.v
                if e.primed then
                    table.insert(out, arg .. "=" .. string.format("%.3f", l.v))
                    e.announced[arg] = { v = l.v, at = t }
                end
                -- a change made in this seat (not by one of our presses): an older crew state must not undo it
                if extIsOwn(e, arg, t, l.v) then e.ownAt[arg] = t end
            end
        elseif (owner or UCS.hookW[arg] ~= nil) and e.primed and not flickering and extCands(e, arg)
            and (e.early[arg] or extTarget(e.base[arg])) then
            -- the seat that owns the aircraft (its state is what the others see) announces an on/off
            -- state as soon as it starts moving, and again if it reverses, so the other seats know at
            -- once who changed it and where it is going. So does a seat whose own value the mod hook
            -- keeps apart (no flicker mixes it with the owner's).
            local dv = e.dv[arg] or 0
            local target = math.abs(dv) > 0.015 and (dv > 0 and 1 or 0) or nil
            if target and target ~= e.early[arg] and math.abs(l.v - (e.base[arg] or l.v)) > 0.05 then
                e.early[arg] = target
                e.sent[arg], e.announced[arg] = target, { v = target, at = t }
                table.insert(out, arg .. "=" .. string.format("%.3f", target))
                if extIsOwn(e, arg, t, target) then e.ownAt[arg] = t end
            end
        end
    end
    if not e.primed and t - e.startAt > 3 then e.primed = true end
    if #out > 0 then send("EXT|" .. table.concat(out, ";")) end
    if t >= e.nextFull and #full > 0 then
        e.nextFull = t + 5
        send("EXTFULL|" .. table.concat(full, ";"))   -- kept by the client for late joiners, not broadcast
    end

    -- 3) a try in progress: did it fix the argument?
    local p = e.pending
    if p then
        if t - p.at < 2.5 then return end
        -- the door still moving towards the crew member's value flickers until it gets there
        if extFlickering(e, p.arg, t) and t - p.at < 6 then return end
        local l, r = e.loc[p.arg], e.remote[p.arg]
        if (e.remoteAt[p.arg] or -100) > p.at or (e.ownAt[p.arg] or -100) > p.at then
            -- the crew member (or the player here) changed it again meanwhile: says nothing about the key
            e.pending = nil
            e.nextApply = t + 0.5
            return
        end
        if l and r and not extFlickering(e, p.arg, t) and math.abs(l.v - r) <= 0.15 then
            e.learned[p.arg] = p.cmd
            send("DIAG|External state: arg " .. p.arg .. " synced with key command " .. p.cmd)
        else
            e.bad[p.arg] = e.bad[p.arg] or {}
            e.bad[p.arg][p.cmd] = true
            -- side effect on a cockpit switch: put it back with the switch's own clickable command
            local cockpit = GetDevice(0)
            if cockpit and UCS.profile and p.switches then
                for a, old in pairs(p.switches) do
                    local now = readArg(cockpit, a)
                    local def = UCS.profile.args[a]
                    if def and old and now and math.abs(now - old) > 0.01 then
                        pcall(function() GetDevice(def.dev):performClickableAction(def.cmd, old) end)
                        send("DIAG|External state: key command " .. p.cmd .. " moved cockpit switch " .. a .. " - restored")
                    end
                end
            end
            -- side effect on another argument of the same script: press again to undo (toggle). A change
            -- that brought the argument to the crew member's value is not a side effect (one key moving
            -- several args of the same state, e.g. the four MH-6J gunners), and neither is an argument the
            -- crew member's aircraft has the same way (UH-60L nose wheel, arg 2, in the doors script).
            for arg, before in pairs(p.before) do
                local now = e.loc[arg]
                local rv = e.remote[arg]
                local towardCrew = rv and now and math.abs(now.v - rv) < math.abs(before - rv)
                if arg ~= p.arg and now and math.abs(now.v - before) > 0.3 and not towardCrew then
                    pcall(LoSetCommand, p.cmd, 1)
                    send("DIAG|External state: key command " .. p.cmd .. " changed arg " .. arg .. " instead of " .. p.arg .. " - undone")
                    break
                end
            end
        end
        e.pending = nil
        e.nextApply = t + 1.0
        return
    end

    -- 4) apply one difference at a time (settled on both sides, plain on/off-like values)
    if t < e.nextApply or not e.primed then return end

    -- 4a) flickering: this PC's script and the crew member's aircraft disagree
    for arg, f in pairs(e.flick) do
        if f.since and not e.blocked[arg] and extCands(e, arg) then
            local r, base = e.remote[arg], e.base[arg]
            local rAt = e.remoteAt[arg] or -100
            -- the crew member changed it: a new state of theirs (the owner seat announces it as soon as
            -- the door starts moving) arrived around when the flicker started, away from the value we had
            local crew = r and rAt >= f.since - 2 and rAt > (e.ownAt[arg] or -1)
                and (base == nil or math.abs(r - base) > 0.3)
            local mine
            if crew then
                if t - rAt >= 0.3 then
                    e.base[arg] = r          -- the state both seats should now have
                    extApply(e, arg, t)
                    return
                end
            elseif t - f.since > 0.5 and not f.announced then
                -- no new state from the crew member: the change was made in this seat, send it to them
                mine = extTarget(base) or extFlickerLocal(f, r)
                if mine and r and math.abs(mine - r) < 0.3 then mine = nil end   -- nothing to tell them
                local to = e.appliedTo[arg]
                if mine and r and to and math.abs(mine - to) < 0.3 then
                    -- this seat's value is where our own press put it (the crew member changed it again
                    -- meanwhile): not a change made here, follow them
                    e.base[arg] = r
                    extApply(e, arg, t)
                    return
                end
                if not mine then f.announced, f.announcedAt = -1, t end          -- decided: wait
            elseif r and t - f.since > 4 and extFlickerLocal(f, r)
                and t - math.max(rAt, e.ownAt[arg] or -100, f.announcedAt or -100, e.appliedAt[arg] or -100) > 4 then
                -- still disagreeing with nothing going on (both changed it at once, or this seat changed
                -- it again before the crew member's door had moved): the owner seat's state wins, so
                -- both always end up the same
                e.base[arg] = r
                send("DIAG|External state: arg " .. arg .. " still differs from the crew (" ..
                    string.format("%.2f", r) .. ") - following them")
                extApply(e, arg, t)
                return
            end
            if mine then
                f.announced, f.announcedAt = mine, t
                e.base[arg] = mine
                e.sent[arg], e.ownAt[arg], e.announced[arg] = mine, t, { v = mine, at = t }
                send("EXT|" .. arg .. "=" .. string.format("%.3f", mine))
                send("DIAG|External state: arg " .. arg .. " changed in this seat (" .. string.format("%.2f", mine) ..
                    ", crew " .. (r and string.format("%.2f", r) or "?") .. ") - sent to the crew")
            end
        end
    end

    -- 4b) settled differences
    for arg, r in pairs(e.remote) do
        local l = e.loc[arg]
        if l and not e.blocked[arg] and not extFlickering(e, arg, t) and t - (e.remoteAt[arg] or t) >= 0.1
            and t - (e.lastJump[arg] or -100) > 2.5
            and extSettled(e, arg, t, 1.0)
            and l.v >= -0.05 and r >= -0.05 and math.abs(l.v - r) > 0.3
            and (e.remoteAt[arg] or 0) > (e.ownAt[arg] or -1) then
            extApply(e, arg, t)
            return
        end
    end
end
UCS.extReset = extReset

-- -----------------------------------------------------------------------------
-- Relative knobs (0.1.13): each click adds a step to a value the mod keeps (UH-60L HSI heading and
-- course). The value is read from the cockpit parameter the mod writes it to and sent as "k<arg>"
-- with the external states; the other seat clicks the knob until it has the same value.
-- -----------------------------------------------------------------------------
local function knobDiff(k, from, to)
    local d = to - from
    if k.wrap and k.wrap > 0 then
        d = math.fmod(d, k.wrap)
        if d > k.wrap / 2 then d = d - k.wrap elseif d < -k.wrap / 2 then d = d + k.wrap end
    end
    return d
end

-- Value of a knob, or index (0...) of a text toggle's word; nil when the parameter is missing or holds
-- another word (MH-6J burst "-": no gunners loaded, nothing to sync)
local function knobRead(k, list)
    if k.drawArg then
        -- this seat's own value (mod hook), else the drawn one; an on/off state
        local v = extRead(k.drawArg)
        if not v then return nil end
        return v >= 0.5 and 1 or 0
    end
    if not list then return nil end
    if k.values then
        local word = string.match(list, "%f[%w_]" .. k.param .. ':%s*"?([%w_%-%.]*)')
        if not word then return nil end
        for i, w in ipairs(k.values) do
            if w == word then return i - 1 end
        end
        return nil
    end
    return tonumber(string.match(list, "%f[%w_]" .. k.param .. ":%s*(%-?[%d%.]+)"))
end

local function knobFrame(t)
    if #UCS.knobs == 0 or not UCS.warm or t < (UCS.nextKnob or 0) then return end
    UCS.nextKnob = t + 0.1
    local list
    if type(list_cockpit_params) == "function" then
        local ok, l = pcall(list_cockpit_params)
        if ok and type(l) == "string" then list = l end
    end
    local out = {}
    local full = t >= (UCS.nextKnobFull or 0)
    if full then UCS.nextKnobFull = t + 5 end
    for _, k in ipairs(UCS.knobs) do
        local v = knobRead(k, list)
        if k.target and not k.targetAt then k.targetAt = t end
        if v then
            if k.target and extOwner() and t - (k.ownAt or -100) < 1.5 then
                -- both seats turned it at once: the seat that owns the aircraft keeps its value
                k.target = nil
                k.sent, k.ownAt = v, t
                table.insert(out, "k" .. k.arg .. "=" .. string.format("%.3f", v))
            end
            if k.target and k.oneWay then
                -- one-way action: press the key only while the crew member did it and this seat has not.
                -- The other way (gunners loaded again) is never pressed: the key cannot undo it.
                if v == k.oneWay or k.target ~= k.oneWay or t - (k.targetAt or t) > 5 then
                    k.target, k.sent, k.told = nil, v, nil
                elseif t >= (k.nextPress or 0) then
                    k.nextPress = t + 1.0
                    pcall(LoSetCommand, k.cmd, 1)
                    if not k.told then
                        k.told = true
                        send("DIAG|One-way action: key command " .. k.cmd .. " pressed (arg " .. k.drawArg .. " changed by the crew)")
                    end
                end
            elseif k.target then
                local n = knobDiff(k, v, k.target) / k.step
                n = n >= 0 and math.floor(n + 0.5) or -math.floor(-n + 0.5)
                if k.values then n = (k.target - v) % k.wrap end   -- a toggle only goes forward
                if n == 0 or t - (k.targetAt or t) > 5 then
                    k.target, k.sent = nil, v        -- reached (or given up): not a change of this seat
                elseif k.set then
                    -- the state itself, then wait for the mod to publish it
                    if t >= (k.nextPress or 0) then
                        k.nextPress = t + 0.4
                        pcall(LoSetCommand, k.cmd, k.target)
                    end
                elseif k.values then
                    -- one press, then wait for the mod script to publish the new word
                    if t >= (k.nextPress or 0) then
                        k.nextPress = t + 0.4
                        pcall(LoSetCommand, k.cmd, 1)
                    end
                else
                    local dev = GetDevice(k.dev)
                    local s = n > 0 and 1 or -1
                    for _ = 1, math.min(math.abs(n), 20) do
                        if dev then pcall(dev.performClickableAction, dev, k.cmd, s * 0.1) end
                    end
                end
            elseif k.sent == nil then
                k.sent = v                           -- first value: primed, the crew member's state wins
            elseif math.abs(knobDiff(k, k.sent, v)) >= k.step * 0.5 then
                k.sent, k.ownAt = v, t
                table.insert(out, "k" .. k.arg .. "=" .. string.format("%.3f", v))
            end
            if full and not k.target then
                k.fullText = "k" .. k.arg .. "=" .. string.format("%.3f", v)
            end
        end
    end
    if #out > 0 then send("EXT|" .. table.concat(out, ";")) end
    if full then
        local all = {}
        for _, k in ipairs(UCS.knobs) do if k.fullText then table.insert(all, k.fullText) end end
        if #all > 0 then send("EXTFULL|" .. table.concat(all, ";")) end   -- kept by the client for late joiners
    end
end

-- -----------------------------------------------------------------------------
-- Radios synced by their display (0.1.17, MH-6J ARC-182 and ARC-210): the manual digits and the preset live only in the
-- mod script, set by spring-loaded switches and an endless knob (field test 2026-12-11: the copilot joined on
-- another frequency). The value sent is toggle * 1e8 + mode * 1e6 + displayed kHz (toggle: ARC-210 AM/FM,
-- only from its manual frequency up, else 0); the other seat, once in the same
-- mode (the mode selector is a plain switch, synced as such), presses the mod's own up/down keys until its
-- display shows the same frequency.
-- -----------------------------------------------------------------------------
local function radioParam(list, name)
    return tonumber(string.match(list, "%f[%w_]" .. name .. ":%s*(%-?[%d%.]+)"))
end

local function radioRead(r, list, cockpit)
    local m = readArg(cockpit, r.modeArg)
    if not m then return nil end
    local khz = 0
    for i, name in ipairs(r.params) do
        local p = radioParam(list, name)
        if not p then return nil end
        khz = khz + p * r.weights[i]
    end
    local mode = math.floor(m / r.modeStep + 0.1)
    khz = math.floor(khz + 0.5)
    if r.keypad and khz <= 0 then return nil end   -- radio off (ARC-201 tunes 0): nothing to send or reach
    local tg = 0
    if r.toggle and mode == r.manual and khz >= r.toggle.minKhz then
        local p = radioParam(list, r.toggle.param)
        if not p then return nil end
        if p > 0.5 then tg = 1 end
    end
    return tg * 100000000 + mode * 1000000 + khz
end

local function radioMode(v) return math.floor(v / 1000000) % 100 end

-- steps a digit from index have to want: by its keys, or (T-45) its cockpit command with +1 / -1
local function radioStep(d, have, want)
    local n, up = (want - have) % d.count, true
    if d.clamp then n, up = math.abs(want - have), want > have
    elseif n > d.count / 2 then n, up = d.count - n, false end
    if n == 0 then return end
    local dev = d.dev > 0 and GetDevice(d.dev)
    for _ = 1, n do
        if dev then pcall(dev.SetCommand, dev, up and d.up or d.down, up and 1 or -1)
        else pcall(LoSetCommand, up and d.up or d.down, 1) end
    end
end

-- manual frequency (kHz) -> index of each digit, largest first
local function radioDigits(r, khz)
    local rem, idx = khz - r.base, {}
    if rem < 0 then return nil end
    for i, d in ipairs(r.digits) do
        local n = math.floor(rem / d.khz)
        if n >= d.count then return nil end
        idx[i] = n
        rem = rem - n * d.khz
    end
    if rem ~= 0 then return nil end
    return idx
end

local function radioFrame(t)
    if #UCS.radios == 0 or not UCS.warm or t < (UCS.nextRadio or 0) then return end
    UCS.nextRadio = t + 0.1
    if type(list_cockpit_params) ~= "function" then return end
    local ok, list = pcall(list_cockpit_params)
    local cockpit = GetDevice(0)
    if not ok or type(list) ~= "string" or not cockpit then return end
    local out = {}
    local full = t >= (UCS.nextRadioFull or 0)
    if full then UCS.nextRadioFull = t + 5 end
    for _, r in ipairs(UCS.radios) do
        local v = radioRead(r, list, cockpit)
        if r.target and not r.targetAt then r.targetAt = t end
        if v then
            local mode, tmode = radioMode(v), r.target and radioMode(r.target)
            if r.target and (v == r.target or t - r.targetAt > (r.keypad and 12 or 8) or (r.tries or 0) > r.maxTries) then
                if v ~= r.target then
                    send("DIAG|Radio " .. r.params[1] .. ": could not reach the crew's frequency (" ..
                        string.format("%.3f", (r.target % 1000000) / 1000) .. ", here " .. string.format("%.3f", (v % 1000000) / 1000) .. ")")
                end
                r.target, r.sent = nil, v              -- reached (or given up): not a change of this seat
            elseif r.target then
                -- wait for this seat's mode selector to follow the crew's, then for the last presses to show
                if mode == tmode and mode ~= r.manual and mode ~= r.preset then
                    r.target, r.sent = nil, v          -- a mode this sync does not set (guard, T-45 channel): switches' job
                elseif mode == tmode and t >= (r.next or 0) then
                    if mode == r.manual and r.keypad then
                        -- type it: FREQ, CLR (the whole entry), the digits, ENT. Not before 1.5 s: the crew's own
                        -- key presses are replayed here too (switch sync) and must not be mixed with these
                        local kp = r.keypad
                        local s = string.format("%0" .. kp.len .. "d", r.target % 1000000)
                        local dev = GetDevice(kp.dev)
                        if t - r.targetAt < 1.5 then
                            -- wait
                        elseif #s ~= kp.len or not dev then
                            r.tries = 99
                        else
                            local function press(c) pcall(dev.SetCommand, dev, c, 1) end
                            press(kp.freq); press(kp.clr)
                            for i = 1, #s do press(kp.digits[tonumber(string.sub(s, i, i)) + 1]) end
                            press(kp.ent)
                            r.tries = (r.tries or 0) + 1
                            r.next = t + 2
                        end
                    elseif mode == r.manual and r.toggle and r.target % 1000000 == v % 1000000 then
                        -- same frequency, other choice: line cursor to its line, then flip it
                        local tg = r.toggle
                        local cur = radioParam(list, tg.lineParam)
                        if cur and math.floor(cur + 0.5) == tg.linePos then
                            pcall(LoSetCommand, tg.key, tg.keyValue)
                            r.tries = (r.tries or 0) + 1
                        else
                            local n = 1
                            if cur then n = (tg.linePos - math.floor(cur + 0.5)) % tg.lineCount end
                            if n < 1 then n = 1 end
                            for _ = 1, n do pcall(LoSetCommand, tg.lineKey, tg.lineValue) end
                            r.moves = (r.moves or 0) + 1
                            if r.moves > 3 * #r.digits + 3 then r.tries = 99 end
                        end
                        r.next = t + 0.3
                    elseif mode == r.manual then
                        local want, have = radioDigits(r, r.target % 1000000), radioDigits(r, v % 1000000)
                        if want and have and r.cursorParam then
                            -- one digit at a time: move the cursor to it, then turn the knob
                            for i, d in ipairs(r.digits) do
                                if want[i] ~= have[i] then
                                    local cur = radioParam(list, r.cursorParam)
                                    if cur and math.floor(cur + 0.5) == d.cursor then
                                        radioStep(d, have[i], want[i])
                                        r.tries = (r.tries or 0) + 1
                                    else
                                        local n = 1
                                        if cur then n = (d.cursor - math.floor(cur + 0.5)) % r.cursorCount end
                                        if n < 1 then n = 1 end
                                        for _ = 1, n do pcall(LoSetCommand, r.cursorKey, r.cursorValue) end
                                        r.moves = (r.moves or 0) + 1
                                        if r.moves > 3 * #r.digits then r.tries = 99 end
                                    end
                                    break
                                end
                            end
                            r.next = t + 0.3
                        else
                            if want and have then
                                for i, d in ipairs(r.digits) do
                                    radioStep(d, have[i], want[i])
                                end
                            end
                            r.tries = (r.tries or 0) + 1
                            r.next = t + 0.5
                        end
                    elseif mode == r.preset and r.presetUp > 0 then
                        -- the presets are only known by their frequency: next one until it matches
                        r.presses = (r.presses or 0) + 1
                        if r.presses > r.presetCount + 1 then r.tries = 99
                        else pcall(LoSetCommand, r.presetUp, 1) end
                        r.next = t + 0.2
                    end
                end
            elseif r.sent == nil then
                r.sent = v                             -- first value: primed, the crew member's state wins
            elseif v ~= r.sent then
                -- a new mode that came from the crew (their selector, applied here): the frequency it shows
                -- is theirs to send, announcing this seat's would fight over it (preset vs preset)
                local lock = UCS.ignoreUntil[r.modeArg]
                local crewMode = radioMode(r.sent) ~= mode and lock and now() < lock + 2
                r.sent = v
                if not crewMode then table.insert(out, "k" .. r.arg .. "=" .. v) end
            end
            if full and not r.target then r.fullText = "k" .. r.arg .. "=" .. v end
        end
    end
    if #out > 0 then send("EXT|" .. table.concat(out, ";")) end
    if full then
        local all = {}
        for _, r in ipairs(UCS.radios) do if r.fullText then table.insert(all, r.fullText) end end
        if #all > 0 then send("EXTFULL|" .. table.concat(all, ";")) end
    end
end
extReset()

-- -----------------------------------------------------------------------------
-- Diagnostics
-- -----------------------------------------------------------------------------
diagOpen = function()
    local ok, err = pcall(function()
        local lfs = require("lfs")
        local dir = lfs.writedir() .. [[Logs\UCS]]
        pcall(lfs.mkdir, dir) -- keeps UCS files together (no error if it already exists)
        local name = dir .. [[\UCS-diag-]] .. os.date("%Y%m%d-%H%M%S") .. ".csv"
        local file = io.open(name, "w")
        if not file then error("cannot create " .. name) end
        local cols = { "wall", "model_time", "frame_ms", "mirroring", "paused", "master", "seat" }
        for i = 1, #UCS.flight do
            local f = UCS.flight[i]
            table.insert(cols, "a" .. f.arg .. "_" .. f.axis .. "_local")
            table.insert(cols, "a" .. f.arg .. "_" .. f.axis .. "_remote")
        end
        for _, axis in ipairs({ "pitch", "roll", "yaw", "collective" }) do table.insert(cols, "inj_" .. axis) end
        -- external states with a key of their own (doors, gunner ROE): value read here every frame (it
        -- alternates in a seat where two writers disagree) and the crew member's last reported state
        local extArgs = {}
        for arg, g in pairs(UCS.ext.byArg or {}) do if g.prefer[arg] then table.insert(extArgs, arg) end end
        table.sort(extArgs)
        for _, arg in ipairs(extArgs) do
            table.insert(cols, "x" .. arg .. "_read")
            table.insert(cols, "x" .. arg .. "_crew")
        end
        file:write(table.concat(cols, ",") .. "\n")
        UCS.diag = { file = file, name = name, bytes = 0, last = nil, prev = {}, prev2 = {}, flips = {}, lo = {}, hi = {}, nextReport = wall() + 5,
                     extArgs = extArgs }
        log("Diagnostic CSV: " .. name)
        send("DIAG|Recording " .. name)
    end)
    if not ok then
        log("diagnostic open failed: " .. tostring(err))
        send("DIAG|Could not create the diagnostic file: " .. tostring(err))
        UCS.diag = nil
    end
end

diagClose = function()
    if UCS.diag and UCS.diag.file then
        pcall(function() UCS.diag.file:close() end)
        send("DIAG|Diagnostic file closed: " .. UCS.diag.name)
    end
    UCS.diag = nil
end

-- Counts direction reversals frame by frame: a value bouncing between two positions
-- means two sources write the same animation argument.
local function trackFlicker(d, arg, v)
    local p, p2 = d.prev[arg], d.prev2[arg]
    if p and p2 then
        local d1, d2 = p - p2, v - p
        if math.abs(d1) > 0.02 and math.abs(d2) > 0.02 and (d1 > 0) ~= (d2 > 0) then
            d.flips[arg] = (d.flips[arg] or 0) + 1
        end
    end
    d.prev2[arg] = p
    d.prev[arg] = v
    if d.lo[arg] == nil or v < d.lo[arg] then d.lo[arg] = v end
    if d.hi[arg] == nil or v > d.hi[arg] then d.hi[arg] = v end
end

local function pausedAxes(t)
    local out = {}
    for axis, untilT in pairs(UCS.axisPause) do if t < untilT then table.insert(out, axis) end end
    for axis, _ in pairs(UCS.axisOff) do table.insert(out, axis .. "-off") end
    table.sort(out)
    return table.concat(out, " ")
end

local function diagFrame(cockpit, t)
    local d = UCS.diag
    if not d or not d.file then return end
    local frameMs = d.last and (t - d.last) * 1000 or 0
    d.last = t
    local okm, mt = pcall(LoGetModelTime)
    local row = {
        string.format("%.3f", t), string.format("%.3f", (okm and mt) or 0), string.format("%.1f", frameMs),
        UCS.mirroring and "1" or "0", pausedAxes(t),
        UCS.master == nil and "" or (UCS.master and "1" or "0"), UCS.seat == nil and "" or tostring(UCS.seat),
    }
    for i = 1, #UCS.flight do
        local f = UCS.flight[i]
        local v = readArg(cockpit, f.arg)
        if v then trackFlicker(d, f.arg, v) end
        table.insert(row, v and string.format("%.4f", v) or "")
        local rv = UCS.fremote[f.arg]
        table.insert(row, rv and string.format("%.4f", rv) or "")
    end
    for _, axis in ipairs({ "pitch", "roll", "yaw", "collective" }) do
        local iv = UCS.injected[axis]
        table.insert(row, iv and string.format("%.4f", iv) or "")
    end
    for _, arg in ipairs(d.extArgs or {}) do
        local ok, v = pcall(LoGetAircraftDrawArgumentValue, arg)
        table.insert(row, ok and type(v) == "number" and string.format("%.3f", v) or "")
        local rv = UCS.ext.remote and UCS.ext.remote[arg]
        table.insert(row, rv and string.format("%.3f", rv) or "")
    end
    -- Switch args too (flicker counting only, not written to the CSV)
    if UCS.profile then
        for arg, _ in pairs(UCS.profile.args) do
            local v = readArg(cockpit, arg)
            if v then trackFlicker(d, arg, v) end
        end
    end
    local line = table.concat(row, ",") .. "\n"
    if d.bytes < 200 * 1024 * 1024 then
        d.file:write(line)
        d.bytes = d.bytes + #line
    end
    if t >= d.nextReport then
        d.nextReport = t + 5
        pcall(function() d.file:flush() end)
        local found = {}
        for arg, n in pairs(d.flips) do
            if n >= 4 then
                table.insert(found, string.format("%d (%d flips, %.2f..%.2f)", arg, n, d.lo[arg] or 0, d.hi[arg] or 0))
            end
        end
        if #found > 0 then
            send("DIAG|Flickering args in the last 5 s: " .. table.concat(found, "; "))
        end
        d.flips, d.lo, d.hi = {}, {}, {}
    end
end

-- -----------------------------------------------------------------------------
-- Export callbacks (chained)
-- -----------------------------------------------------------------------------
local prevStart = LuaExportStart
local prevAfter = LuaExportAfterNextFrame
local prevStop  = LuaExportStop

LuaExportStart = function()
    if prevStart then pcall(prevStart) end
    local ok, err = pcall(function()
        package.path  = package.path  .. ";.\\LuaSocket\\?.lua"
        package.cpath = package.cpath .. ";.\\LuaSocket\\?.dll"
        UCS.socket = require("socket")
        UCS.udp = UCS.socket.udp()
        UCS.udp:setsockname(UCS.host, UCS.listenPort)
        UCS.udp:settimeout(0)
    end)
    if not ok then
        log("socket init failed: " .. tostring(err))
        UCS.udp = nil
        return
    end
    UCS.profile = nil
    UCS.active = false
    UCS.selfName = getSelfName()
    send("HELLO|" .. UCS.version)
    reportSelf()
    log("UCS-Export " .. UCS.version .. " started")
end

LuaExportAfterNextFrame = function()
    if prevAfter then pcall(prevAfter) end
    if not UCS.udp then return end
    local ok, err = pcall(function()
        local t = now()
        receiveAll()
        if t >= UCS.nextSelf then
            UCS.nextSelf = t + UCS.selfInterval
            local name = getSelfName()
            if name ~= UCS.selfName then
                UCS.selfName = name
                if UCS.profile and name ~= "" and string.lower(name) ~= string.lower(UCS.profile.aircraft) then
                    UCS.profile = nil
                    goStandby("aircraft changed to " .. name)
                end
            end
            reportSelf()
        end
        if UCS.active and t >= UCS.nextPoll then
            UCS.nextPoll = t + UCS.pollInterval
            scanArguments()
        end
        if UCS.active then
            local cockpit = GetDevice(0)
            if cockpit then
                local w = wall()
                updateControl(w)
                hookFrame(w)
                extFrame(w)
                knobFrame(w)
                radioFrame(w)
                sendFlight(cockpit, w)
                injectFlight(cockpit, w)
                if UCS.diag then diagFrame(cockpit, w) end
            end
        end
    end)
    if not ok then log("frame error: " .. tostring(err)) end
end

LuaExportStop = function()
    pcall(function()
        send("BYE")
        if UCS.udp then UCS.udp:close() end
    end)
    diagClose()
    UCS.fdiag = false
    UCS.finject = false
    UCS.mirroring = false
    UCS.udp = nil
    UCS.active = false
    UCS.profile = nil
    if prevStop then pcall(prevStop) end
end
