using UCS.Common;

namespace UCS.ProfileCore;

public sealed class ProfileGenOptions
{
    public bool NoAxes { get; init; }
    public bool KeepFlightAxes { get; init; }
    public bool TextParserOnly { get; init; }
    public bool Verbose { get; init; }
    public string? DcsRoot { get; init; }
    /// <summary>Explicit clickabledata.lua (otherwise searched inside the mod folder).</summary>
    public string? ClickablePath { get; init; }
}

public sealed class ProfileGenResult
{
    public required AircraftProfile Profile { get; init; }
    public required string Method { get; init; }
    public required string ClickablePath { get; init; }
    public string? DevicesPath { get; init; }
    public List<string> Warnings { get; } = new();
    public int ElementsFound { get; set; }
    public int FlightControlsRemoved { get; set; }
    public int AxesRemoved { get; set; }
    public int Duplicates { get; set; }
    public int FlightArgs => Profile.Flight?.Count ?? 0;
}

/// <summary>
/// Builds an aircraft profile from a mod's cockpit scripts. Descriptions are always
/// replaced by neutral labels ("toggle 17"): no text from the mod is copied.
/// </summary>
public static class ProfileBuilder
{
    public static ProfileGenResult Generate(string modDir, string aircraft, ProfileGenOptions? options = null)
    {
        var o = options ?? new ProfileGenOptions();
        if (!Directory.Exists(modDir)) throw new DirectoryNotFoundException($"Mod folder not found: {modDir}");
        var clickable = o.ClickablePath ?? ModLocator.FindFile(modDir, "clickabledata.lua")
                        ?? throw new FileNotFoundException("clickabledata.lua not found inside the mod folder.");
        var scriptsDir = Path.GetDirectoryName(clickable)!;
        var devicesCandidate = Path.Combine(scriptsDir, "devices.lua");
        var devices = File.Exists(devicesCandidate) ? devicesCandidate : ModLocator.FindFile(modDir, "devices.lua");

        var warnings = new List<string>();
        List<ClickableElement> elements = new();
        var method = "lua";
        if (!o.TextParserOnly)
        {
            try
            {
                var eval = new LuaEvaluator(scriptsDir, modDir, o.DcsRoot, o.Verbose);
                elements = eval.Evaluate(clickable);
                warnings.AddRange(eval.Warnings);
                if (eval.Skipped > 0) warnings.Add($"{eval.Skipped} element(s) without a resolvable device/command/arg were skipped.");
            }
            catch (Exception ex)
            {
                warnings.Add("Lua evaluation failed: " + ex.Message);
            }
        }
        if (elements.Count == 0)
        {
            method = "text";
            elements = RegexParser.Parse(clickable, devices, scriptsDir, warnings);
        }

        var profile = new AircraftProfile
        {
            AircraftName = aircraft,
            ModVersion = ModLocator.ReadVersion(modDir),
            Description = "Generated locally by UCS-ProfileGen. Do not redistribute.",
            GeneratedBy = $"UCS-ProfileGen {Protocol.Version} ({method})",
            GeneratedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            Schema = AircraftProfile.CurrentSchema,
        };
        var result = new ProfileGenResult
        {
            Profile = profile,
            Method = method,
            ClickablePath = clickable,
            DevicesPath = devices,
            ElementsFound = elements.Count,
        };
        result.Warnings.AddRange(warnings);

        foreach (var e in elements.OrderBy(e => e.ArgId))
        {
            // The hint is only used for filtering; it is never written to the profile.
            var isFlight = ElementKinds.FlightAxisRegex().IsMatch(e.Hint + " " + e.Key);
            if (e.Kind == ElementKinds.Axis)
            {
                if (o.NoAxes) { result.AxesRemoved++; continue; }
                if (!o.KeepFlightAxes && isFlight) { result.FlightControlsRemoved++; continue; }
            }
            else if (!o.KeepFlightAxes && isFlight && e.Kind == ElementKinds.Unknown)
            {
                result.FlightControlsRemoved++;
                continue;
            }
            if (profile.Args.ContainsKey(e.ArgId)) { result.Duplicates++; continue; }
            profile.Args[e.ArgId] = new ProfileArg
            {
                DeviceId = e.DeviceId,
                CommandId = e.CommandId,
                Description = $"{e.Kind} {e.ArgId}",
                Type = e.Kind,
            };
        }

        // Radios whose frequency only the mod script keeps: synced by their display, not by their switches.
        try
        {
            var (radios, radioSwitches) = RadioParser.Parse(scriptsDir, elements, result.Warnings);
            profile.Radios = radios.Count > 0 ? radios : null;
            if (radios.Count > 0)
                foreach (var arg in profile.Args.Where(kv => radioSwitches.Contains(kv.Value.CommandId)).Select(kv => kv.Key).ToList())
                    profile.Args.Remove(arg);
        }
        catch (Exception ex)
        {
            result.Warnings.Add("Radio scan failed: " + ex.Message);
        }

        // External-model states changed only from the keyboard (doors, landing light...).
        try
        {
            var ext = ExternalStateParser.Parse(scriptsDir, result.Warnings);
            profile.External = ext.Count > 0 ? ext : null;
        }
        catch (Exception ex)
        {
            result.Warnings.Add("External state scan failed: " + ex.Message);
        }

        // Relative knobs (HSI heading / course...): synced by the value they set, not as switches.
        try
        {
            var knobs = KnobParser.Parse(scriptsDir, elements.Where(e => e.Relative && profile.Args.ContainsKey(e.ArgId)), result.Warnings);
            knobs.AddRange(KnobParser.ParseToggles(scriptsDir, result.Warnings));
            knobs.AddRange(KnobParser.ParseSetters(modDir, scriptsDir, result.Warnings));
            knobs.AddRange(KnobParser.ParseDeploys(scriptsDir, result.Warnings));
            profile.Knobs = knobs.Count > 0 ? knobs : null;
        }
        catch (Exception ex)
        {
            result.Warnings.Add("Relative knob scan failed: " + ex.Message);
        }

        // Input commands of the flight axes, from the mod's own joystick bindings.
        try
        {
            var axisCommands = AxisCommandParser.Parse(modDir, scriptsDir, aircraft, result.Warnings);
            profile.FlightCommands = axisCommands.Count > 0 ? axisCommands : null;
        }
        catch (Exception ex)
        {
            result.Warnings.Add("Axis command scan failed: " + ex.Message);
        }

        // Trim commands (EFM command ids): hand the trim over with the controls.
        try
        {
            profile.Trim = ReadTrimCommands(scriptsDir);
        }
        catch (Exception ex)
        {
            result.Warnings.Add("Trim command scan failed: " + ex.Message);
        }

        // Flight-control animations (stick, pedals, collective): mirrored on their own channel.
        try
        {
            var flight = FlightGaugeParser.Parse(scriptsDir, result.Warnings);
            // A clickable arg is synced as a switch: never mirror it as a flight control too.
            flight.RemoveAll(f => profile.Args.ContainsKey(f.Arg));
            profile.Flight = flight;
        }
        catch (Exception ex)
        {
            result.Warnings.Add("Flight control scan failed: " + ex.Message);
            profile.Flight = new();
        }
        return result;
    }

    private static readonly System.Text.RegularExpressions.Regex TrimRegex = new(
        @"^\s*(trimReleaseRelease|trimRelease|trimSet|trimReset)\s*=\s*(\d+)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Multiline);

    /// <summary>Reads trimRelease / trimReleaseRelease / trimSet / trimReset from command_defs.lua (numbers only).</summary>
    public static TrimCommands? ReadTrimCommands(string scriptsDir)
    {
        var path = Path.Combine(scriptsDir, "command_defs.lua");
        if (!File.Exists(path)) return null;
        var t = new TrimCommands();
        foreach (System.Text.RegularExpressions.Match m in TrimRegex.Matches(File.ReadAllText(path)))
        {
            var id = int.Parse(m.Groups[2].Value);
            switch (m.Groups[1].Value.ToLowerInvariant())
            {
                case "trimrelease": t.Release ??= id; break;
                case "trimreleaserelease": t.ReleaseEnd ??= id; break;
                case "trimset": t.Set ??= id; break;
                case "trimreset": t.Reset ??= id; break;
            }
        }
        return t.Release == null && t.ReleaseEnd == null && t.Set == null && t.Reset == null ? null : t;
    }

    public static string FileNameFor(string aircraft)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(aircraft.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim() + ".json";
    }
}
