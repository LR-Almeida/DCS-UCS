using System.Text.Json;
using System.Text.Json.Serialization;

namespace UCS.Common;

/// <summary>
/// profiles/&lt;aircraft_name&gt;.json — maps cockpit argument ids to the clickable
/// device/command used to reproduce them on the other cockpit.
/// </summary>
public sealed class AircraftProfile
{
    public string AircraftName { get; set; } = "";
    /// <summary>Version declared by the mod's entry.lua when the profile was generated ("" if unknown).</summary>
    public string ModVersion { get; set; } = "";
    public string? Description { get; set; }
    public string? GeneratedBy { get; set; }
    public string? GeneratedAt { get; set; }
    public string? Source { get; set; }
    public SortedDictionary<int, ProfileArg> Args { get; set; } = new();
    /// <summary>
    /// Profile layout. 1 = 0.1.x switches only (missing field). 2 = also lists the flight-control
    /// animation arguments (<see cref="Flight"/>). Older generated profiles are regenerated.
    /// </summary>
    public int Schema { get; set; } = 1;
    /// <summary>3 = trim commands (<see cref="Trim"/>); 4 = axis commands from the mod's bindings;
    /// 5 = external states (<see cref="External"/>); 6 = external states with per-arg commands;
    /// 7 = cargo doors no longer excluded; 8 = door gunner ROE (AH-6J / MH-6J);
    /// 9 = relative knobs synced by value (<see cref="Knobs"/>), no longer as switches;
    /// 10 = text toggles in <see cref="Knobs"/> (AH-6J / MH-6J gunner burst length);
    /// 11 = states set by value in <see cref="Knobs"/> (UH-60L AI gunner ROE);
    /// 12 = one-way actions in <see cref="Knobs"/> (MH-6J deploy gunners / troops);
    /// 13 = radios synced by their display (<see cref="Radios"/>, MH-6J ARC-182), their switches left out.</summary>
    public const int CurrentSchema = 13;
    /// <summary>Flight-control animation args (stick, pedals, collective...), mirrored from whoever flies.</summary>
    public List<FlightArg>? Flight { get; set; }
    /// <summary>The mod's cyclic trim commands (null when the mod declares none).</summary>
    public TrimCommands? Trim { get; set; }
    /// <summary>
    /// Input command ids the mod binds to each flight axis (pitch, roll, yaw, collective, throttle), from its
    /// Input/joystick/default.lua. First candidates of the flight mirror calibration.
    /// </summary>
    public Dictionary<string, List<int>>? FlightCommands { get; set; }
    /// <summary>External-model states the mod changes only from the keyboard (doors, landing light...).</summary>
    public List<ExternalGroup>? External { get; set; }
    /// <summary>Relative knobs synced by the value they set (UH-60L HSI heading / course).</summary>
    public List<KnobControl>? Knobs { get; set; }
    /// <summary>Radios whose frequency only the mod script keeps, synced by what they display.</summary>
    public List<RadioDisplay>? Radios { get; set; }

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static AircraftProfile Load(string path)
    {
        var profile = JsonSerializer.Deserialize<AircraftProfile>(File.ReadAllText(path), Json)
                      ?? throw new InvalidDataException("Empty profile");
        if (string.IsNullOrWhiteSpace(profile.AircraftName))
            profile.AircraftName = Path.GetFileNameWithoutExtension(path);
        return profile;
    }

    /// <summary>
    /// Short hash of the arg → device/command mapping. Two crew members can only sync when
    /// their fingerprints match (same mapping = same mod cockpit). Descriptions are ignored.
    /// </summary>
    public string Fingerprint()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var (arg, a) in Args) sb.Append(arg).Append(':').Append(a.DeviceId).Append(':').Append(a.CommandId).Append(';');
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash, 0, 6).ToLowerInvariant();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }
}

public sealed class ProfileArg
{
    public int DeviceId { get; set; }
    public int CommandId { get; set; }
    public string Description { get; set; } = "";
    /// <summary>button, toggle, multiposition, axis, unknown (informative only).</summary>
    public string? Type { get; set; }
}

/// <summary>
/// Trim commands of a mod (EFM command ids from command_defs.lua). Used to hand the trim over with
/// the controls: the seat that loses the controls resets its trim, the seat that takes them captures
/// the mirrored stick position as its trim (verified on the OH-6A).
/// </summary>
public sealed class TrimCommands
{
    /// <summary>"Trim release" pressed (force trim: trim follows the stick while held).</summary>
    public int? Release { get; set; }
    /// <summary>"Trim release" released (trim stored at the current stick position).</summary>
    public int? ReleaseEnd { get; set; }
    /// <summary>Single "trim set" command (alternative to Release/ReleaseEnd).</summary>
    public int? Set { get; set; }
    public int? Reset { get; set; }

    public bool CanHandOver => Reset != null && ((Release != null && ReleaseEnd != null) || Set != null);
}

/// <summary>
/// A mod script that animates external draw arguments and listens to key commands: when a crew member's
/// settled value of one of <see cref="Args"/> differs, the other seat presses the mod's own command (learning
/// which one of <see cref="Commands"/> changes that argument).
/// </summary>
/// <summary>
/// A relative knob (each click adds or removes a step to a value the mod keeps, e.g. the UH-60L HSI heading
/// and course set knobs): its animation says nothing about the value, so the value itself is synced, read
/// from the cockpit parameter the mod writes it to, and the other seat clicks until it has the same value.
/// </summary>
public sealed class KnobControl
{
    public int Arg { get; set; }
    public int DeviceId { get; set; }
    public int CommandId { get; set; }
    /// <summary>Cockpit parameter holding the value (get_param_handle name).</summary>
    public string Param { get; set; } = "";
    /// <summary>Value change per click.</summary>
    public double Step { get; set; } = 1;
    /// <summary>Values wrap around at this period (360 for a compass heading), 0 = no wrap.</summary>
    public double Wrap { get; set; }
    /// <summary>
    /// Text toggle (0.1.14): the parameter holds one of these words and each press of <see cref="CommandId"/>
    /// (a key command, <see cref="DeviceId"/> 0) moves to the next one. <see cref="Arg"/> is then a number
    /// of its own (90001...), not a draw argument. Null for a knob.
    /// </summary>
    public List<string>? Values { get; set; }
    /// <summary>
    /// State set by value (0.1.15, UH-60L AI gunner ROE): <see cref="CommandId"/> (a key command) is sent with
    /// the parameter's value itself. <see cref="Arg"/> is a number of its own (91001...).
    /// </summary>
    public bool Set { get; set; }
    /// <summary>
    /// One-way action (0.1.16, MH-6J "Deploy Gunner"): <see cref="Param"/> is "@&lt;draw arg&gt;", the external
    /// argument the mod sets from what is on board, and <see cref="CommandId"/> (a key command) is pressed only
    /// to bring it to this value (it cannot be undone). <see cref="Arg"/> is a number of its own (92001...).
    /// </summary>
    public double? OneWayTo { get; set; }
}

public sealed class ExternalGroup
{
    public List<int> Args { get; set; } = new();
    public List<int> Commands { get; set; } = new();
    /// <summary>
    /// Per argument, the commands that (from the script itself) change the variable animating it, e.g.
    /// arg 115 = taxi_light, set by Keys.LandingLight. Tried first; the other commands only as a fallback.
    /// </summary>
    public Dictionary<int, List<int>>? Prefer { get; set; }
}

/// <summary>Axis names used in <see cref="FlightArg.Axis"/>.</summary>
public static class FlightAxes
{
    public const string Pitch = "pitch";
    public const string Roll = "roll";
    public const string Yaw = "yaw";
    public const string Collective = "collective";
    public const string Throttle = "throttle";
    /// <summary>Trim indicators, collective throttle twist, idle stop... (display only).</summary>
    public const string Other = "other";
}

/// <summary>A cockpit animation argument driven by the flight model (not clickable).</summary>
public sealed class FlightArg
{
    public int Arg { get; set; }
    /// <summary>pitch, roll, yaw, collective, throttle, other.</summary>
    public string Axis { get; set; } = FlightAxes.Other;
    /// <summary>Range of the argument value (gauge output), used to convert to a -1..1 input axis.</summary>
    public double Min { get; set; } = -1;
    public double Max { get; set; } = 1;
}

/// <summary>
/// A radio whose frequency lives only in the mod script (0.1.17, MH-6J AN/ARC-182): the manual digits are set
/// by spring-loaded up/down switches and the preset by an endless knob, so no switch position holds them. Synced
/// by the frequency the radio displays: the other seat presses the mod's own up/down keys until it shows the same.
/// </summary>
public sealed class RadioDisplay
{
    /// <summary>A number of its own (93001...), not a draw argument.</summary>
    public int Arg { get; set; }
    /// <summary>Cockpit argument of the frequency mode selector, and the value of one step of it.</summary>
    public int ModeArg { get; set; }
    public double ModeStep { get; set; }
    /// <summary>Mode index where the display shows the manual digits (-1 = none).</summary>
    public int ManualMode { get; set; } = -1;
    /// <summary>Mode index where the display shows the selected preset (-1 = none).</summary>
    public int PresetMode { get; set; } = -1;
    /// <summary>Cockpit parameters of the display, and what one unit of each is worth in kHz
    /// (ARC-182: MHz, 100 kHz digit, kHz below 100 = 1000, 100, 1; ARC-210: one parameter per digit).</summary>
    public List<string> Params { get; set; } = new();
    public List<double> ParamKhz { get; set; } = new();
    /// <summary>Manual frequency in kHz = BaseKhz + sum(digit index * Khz).</summary>
    public int BaseKhz { get; set; }
    public List<RadioDigit> Digits { get; set; } = new();
    /// <summary>Key command that selects the next preset (0 = none), and how many presets there are.</summary>
    public int PresetUp { get; set; }
    public int PresetCount { get; set; }
    /// <summary>Radios with one up/down for all digits and a cursor that picks the digit (ARC-210): the
    /// cockpit parameter that shows the cursor, the key that moves it on (pressed with CursorValue), and its
    /// positions (CursorFirst .. CursorFirst + CursorCount - 1). Empty = each digit has its own keys.</summary>
    public string? CursorParam { get; set; }
    public int CursorKey { get; set; }
    public int CursorValue { get; set; } = 1;
    public int CursorFirst { get; set; } = 1;
    public int CursorCount { get; set; }
    /// <summary>A two-way choice kept only by the script that applies from a manual frequency up (ARC-210 AM/FM
    /// at 255 MHz and above). Null = none.</summary>
    public RadioToggle? Toggle { get; set; }
    /// <summary>Radios whose manual frequency is typed on a keypad (UH-60L AN/ARC-201): no digits, the other
    /// seat types it. Null = none.</summary>
    public RadioKeypad? Keypad { get; set; }
}

public sealed class RadioKeypad
{
    /// <summary>Device of the keypad commands (sent with value 1).</summary>
    public int Device { get; set; }
    /// <summary>Commands of the keys 0..9.</summary>
    public List<int> Digits { get; set; } = new();
    /// <summary>Keys that open the entry, clear it and store it, and how many digits a frequency has (in kHz).</summary>
    public int Freq { get; set; }
    public int Clear { get; set; }
    public int Enter { get; set; }
    public int Length { get; set; }
}

public sealed class RadioToggle
{
    /// <summary>Cockpit parameter that shows the choice (0/1), and the manual frequency (kHz) from which it applies.</summary>
    public string Param { get; set; } = "";
    public int MinKhz { get; set; }
    /// <summary>Key that flips it (pressed with KeyValue) while the line cursor is on LinePos.</summary>
    public int Key { get; set; }
    public int KeyValue { get; set; } = 1;
    /// <summary>The line cursor: parameter that shows it, key that moves it on, and its positions.</summary>
    public string LineParam { get; set; } = "";
    public int LineKey { get; set; }
    public int LineValue { get; set; } = 1;
    public int LinePos { get; set; }
    public int LineFirst { get; set; }
    public int LineCount { get; set; }
}

public sealed class RadioDigit
{
    public int Khz { get; set; }
    /// <summary>Positions before it wraps to 0.</summary>
    public int Count { get; set; }
    /// <summary>Key commands one step up / down.</summary>
    public int Up { get; set; }
    public int Down { get; set; }
    /// <summary>Cursor position that selects this digit (radios with a cursor only).</summary>
    public int Cursor { get; set; }
    /// <summary>Device of a cockpit command that adds value * step (T-45 spring switches: Up = Down = that
    /// command, sent with +1 / -1 to the device). 0 = Up / Down are key commands.</summary>
    public int Device { get; set; }
    /// <summary>Stops at both ends instead of wrapping around.</summary>
    public bool Clamp { get; set; }
}
