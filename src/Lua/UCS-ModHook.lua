-- DCS-UCS mod hook (0.1.13). Loaded by one line that UCS-Client appends to a mod's cockpit scripts
-- (marked "-- UCS hook"; turning the "Mod hook" option off removes it). Runs inside the mod's own
-- cockpit script, never anywhere else, and does nothing in the seat that owns the aircraft.
--
-- Why: in multicrew, a seat that does not own the aircraft (crew index ~= 0) draws the owner's external
-- model arguments received over the network, while its own copy of the mod script writes them too, every
-- frame: doors, door gunners, ROE... flicker between both values (field tests 2026-12-03/04, UH-60L,
-- MH-6J). Here, once an argument is seen written by someone else between two writes of the script (the
-- network), it is left to the network: the script's value is kept for the script itself
-- (get_aircraft_draw_argument_value returns it, so its logic is unchanged) and published as the cockpit
-- parameter UCS_W<arg>, which UCS-Export.lua reads as this seat's own state and sends to the crew.
if UCS_MODHOOK then return end
if type(set_aircraft_draw_argument_value) ~= "function" or type(get_aircraft_draw_argument_value) ~= "function"
    or type(get_player_crew_index) ~= "function" or type(get_param_handle) ~= "function" then
    return
end
UCS_MODHOOK = true

local rawSet, rawGet = set_aircraft_draw_argument_value, get_aircraft_draw_argument_value
local crewIndex, paramHandle = get_player_crew_index, get_param_handle
local abs = math.abs
-- (never name a parameter "arg" in a vararg function: Lua 5.1 shadows it with the implicit vararg table)
local written = {}    -- last value this script drew, per argument
local wanted = {}     -- value this script wants, per argument handed to the network
local networked = {}  -- arguments someone else (the network) writes
local handles = {}

local function owner()
    local ok, i = pcall(crewIndex)
    return not ok or type(i) ~= "number" or i == 0
end

set_aircraft_draw_argument_value = function(a, value, ...)
    if type(a) ~= "number" or type(value) ~= "number" or owner() then
        return rawSet(a, value, ...)
    end
    if not networked[a] then
        local prev = written[a]
        if prev ~= nil then
            local ok, cur = pcall(rawGet, a)
            if ok and type(cur) == "number" and abs(cur - prev) > 0.002 then networked[a] = true end
        end
    end
    if networked[a] then
        wanted[a] = value
        local h = handles[a]
        if not h then
            h = paramHandle("UCS_W" .. a)
            handles[a] = h
        end
        if h then pcall(h.set, h, value) end
        return
    end
    written[a] = value
    return rawSet(a, value, ...)
end

get_aircraft_draw_argument_value = function(a, ...)
    if networked[a] and wanted[a] ~= nil and not owner() then return wanted[a] end
    return rawGet(a, ...)
end
