using System.Globalization;
using System.Text.RegularExpressions;
using UCS.Common;

namespace UCS.ProfileCore;

/// <summary>
/// Relative knobs (clickabledata relative = true): each click adds or removes a step to a variable of the
/// device script, e.g. UH-60L pilotCISP.lua
///     if command == device_commands.pilotHSIHdgSet then pltHeading = formatCompassDir(pltHeading + sign(value))
///     ...  paramHSIHdgBug:set(pltHeading)       with  paramHSIHdgBug = get_param_handle("PILOT_HSI_HDGBUG")
/// Syncing the knob animation replays one click per change, always the same way (field test 2026-12-04:
/// the two seats' HSI heading and course drifted apart). The value is synced instead: the cockpit
/// parameter the script writes it to. Only numbers and parameter names are kept in the profile.
/// </summary>
public static partial class KnobParser
{
    [GeneratedRegex(@"(?<![\w\.])([A-Za-z_]\w*)\s*:\s*set\s*\(\s*([A-Za-z_]\w*)\s*\)")]
    private static partial Regex SetRegex();

    public static List<KnobControl> Parse(string scriptsDir, IEnumerable<ClickableElement> relative, List<string>? warnings = null)
    {
        var knobs = new List<KnobControl>();
        var list = relative.ToList();
        if (list.Count == 0 || !Directory.Exists(scriptsDir)) return knobs;
        var cmds = AxisCommandParser.EvaluateCommandDefs(scriptsDir, warnings);
        var files = new List<(string Path, string Text)>();
        foreach (var f in Directory.EnumerateFiles(scriptsDir, "*.lua", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(f);
            if (name.Equals("clickabledata.lua", StringComparison.OrdinalIgnoreCase) || name.Equals("command_defs.lua", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var text = File.ReadAllText(f);
                if (!text.Contains("SetCommand", StringComparison.Ordinal)) continue;
                files.Add((f, Regex.Replace(text, @"--.*$", "", RegexOptions.Multiline)));
            }
            catch { }
        }

        foreach (var e in list)
        {
            var names = cmds.Where(kv => kv.Value == e.CommandId && kv.Key.StartsWith("device_commands.", StringComparison.Ordinal))
                .Select(kv => kv.Key).ToList();
            KnobControl? found = null;
            foreach (var cmdName in names)
            {
                foreach (var (_, text) in files)
                {
                    found = FromScript(text, cmdName, e);
                    if (found != null) break;
                }
                if (found != null) break;
            }
            if (found != null) knobs.Add(found);
        }
        return knobs;
    }

    /// <summary>First fake argument number of a text toggle (no draw argument of its own).</summary>
    public const int ToggleArgBase = 90000;

    /// <summary>
    /// Text toggles (0.1.14): a key command that flips a script variable between two words, published as a
    /// cockpit parameter, e.g. AH-6J / MH-6J Gunner/gunner.lua
    ///     if command == Keys.toggle_burst_length then if burst_mode == 'SHORT' then burst_mode = 'LONG' else burst_mode = 'SHORT' end
    ///     ...  burst_text:set(burst_mode)       with  burst_text = get_param_handle("BURST_TEXT")
    /// Each PC runs its own copy of the script and no draw argument shows the state (field test 2026-12-05:
    /// the gunner burst length was not synced). Synced like a knob whose value is the word.
    /// </summary>
    public static List<KnobControl> ParseToggles(string scriptsDir, List<string>? warnings = null)
    {
        var toggles = new List<KnobControl>();
        if (!Directory.Exists(scriptsDir)) return toggles;
        Dictionary<string, int>? cmds = null;
        foreach (var f in Directory.EnumerateFiles(scriptsDir, "*.lua", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string text;
            try { text = File.ReadAllText(f); } catch { continue; }
            if (!text.Contains("SetCommand", StringComparison.Ordinal) || !text.Contains("get_param_handle", StringComparison.Ordinal)) continue;
            text = Regex.Replace(text, @"--.*$", "", RegexOptions.Multiline);
            foreach (Match m in ToggleRegex().Matches(text))
            {
                var key = m.Groups[1].Value;
                var v = m.Groups[2].Value;
                string a = m.Groups[3].Value, b = m.Groups[4].Value, back = m.Groups[5].Value;
                if (a == b || back != a) continue;   // only a plain two-word flip
                cmds ??= AxisCommandParser.EvaluateCommandDefs(scriptsDir, warnings);
                if (!cmds.TryGetValue(key, out var id) || id <= 0) continue;
                var set = SetRegex().Matches(text).FirstOrDefault(x => x.Groups[2].Value == v);
                if (set == null) continue;
                var p = Regex.Match(text, @"(?<![\w\.])" + Regex.Escape(set.Groups[1].Value) + @"\s*=\s*get_param_handle\s*\(\s*""([^""]+)""\s*\)");
                if (!p.Success || toggles.Any(t => t.Param == p.Groups[1].Value)) continue;
                toggles.Add(new KnobControl
                {
                    Arg = ToggleArgBase + toggles.Count + 1,
                    DeviceId = 0,
                    CommandId = id,
                    Param = p.Groups[1].Value,
                    Step = 1,
                    Wrap = 2,
                    Values = [a, b],
                });
            }
        }
        return toggles;
    }

    public const int SetterArgBase = 91000;

    /// <summary>
    /// States kept by the mod's flight model (EFM), set by a command whose value is the state itself, e.g.
    /// UH-60L AI gunner ROE (field test 2026-12-05):
    ///     {down = EFM_commands.gunnersROE, value_down = 1.0, name = 'AI Gunner ROE - FIRE'}
    ///     {down = EFM_commands.gunnersROE, value_down = 0.0, name = 'AI Gunner ROE - HOLD'}
    /// and shown by an indicator reading the cockpit parameter GUNNER_ROE (same words as the command).
    /// No draw argument changes: synced by the parameter's value, the other seat sends the command with it.
    /// </summary>
    public static List<KnobControl> ParseSetters(string modDir, string scriptsDir, List<string>? warnings = null)
    {
        var result = new List<KnobControl>();
        var bindings = ModLocator.FindFile(modDir, "default.lua", "keyboard") ?? ModLocator.FindFile(modDir, "default.lua", "joystick");
        if (bindings == null || !Directory.Exists(scriptsDir)) return result;
        string input;
        try { input = Regex.Replace(File.ReadAllText(bindings), @"--.*$", "", RegexOptions.Multiline); } catch { return result; }

        // commands bound once with value 1 and once with value 0, as a plain press (no "up")
        var values = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(input, @"\{[^{}]*\}"))
        {
            var b = m.Value;
            if (Regex.IsMatch(b, @"(?<!\w)up\s*=") || Regex.IsMatch(b, @"cockpit_device_id")) continue;
            var d = Regex.Match(b, @"(?<!\w)down\s*=\s*([A-Za-z_]\w*\.\w+)");
            var v = Regex.Match(b, @"value_down\s*=\s*(-?[\d\.]+)");
            if (!d.Success || !v.Success) continue;
            if (!double.TryParse(v.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val)) continue;
            if (!values.TryGetValue(d.Groups[1].Value, out var set)) values[d.Groups[1].Value] = set = new();
            set.Add(val == 0 ? "0" : val == 1 ? "1" : "x");
        }
        var setters = values.Where(kv => kv.Value.Contains("0") && kv.Value.Contains("1") && !kv.Value.Contains("x"))
                            .Select(kv => kv.Key).ToList();
        if (setters.Count == 0) return result;

        // parameters shown by the cockpit indicators
        var pars = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateFiles(scriptsDir, "*.lua", SearchOption.AllDirectories))
        {
            string text;
            try { text = File.ReadAllText(f); } catch { continue; }
            foreach (Match m in Regex.Matches(text, @"element_params\s*=\s*\{\s*""(\w+)""")) pars.Add(m.Groups[1].Value);
        }

        Dictionary<string, int>? cmds = null;
        foreach (var key in setters.OrderBy(k => k, StringComparer.Ordinal))
        {
            var words = Words(key[(key.IndexOf('.') + 1)..]);
            var param = pars.Where(p => Words(p) == words).OrderBy(p => p, StringComparer.Ordinal).FirstOrDefault();
            if (param == null || result.Any(r => r.Param == param)) continue;
            cmds ??= AxisCommandParser.EvaluateCommandDefs(scriptsDir, warnings);
            if (!cmds.TryGetValue(key, out var id) || id <= 0) continue;
            result.Add(new KnobControl
            {
                Arg = SetterArgBase + result.Count + 1,
                DeviceId = 0,
                CommandId = id,
                Param = param,
                Step = 1,
                Wrap = 0,
                Set = true,
            });
        }
        return result;
    }

    public const int DeployArgBase = 92000;

    // a key that puts people out of the aircraft: drop_gunner, deploy_troops, dismount_pax...
    [GeneratedRegex(@"(drop|deploy|dismount|disembark|unload)_?(the_)?(gunner|troop|pax|passenger|soldier)|(gunner|troop|pax|passenger|soldier)s?_?(drop|deploy|dismount|disembark|unload|out)",
        RegexOptions.IgnoreCase)]
    private static partial Regex DeployKeyRegex();

    // if gunner_on_board then set_aircraft_draw_argument_value(605, 0.0) else set_aircraft_draw_argument_value(605, 1.0) end
    [GeneratedRegex(@"if\s+([A-Za-z_]\w*)\s+then\s+set_aircraft_draw_argument_value\s*\(\s*(\d+)\s*,\s*([\d\.]+)\s*\)\s+else\s+set_aircraft_draw_argument_value\s*\(\s*\2\s*,\s*([\d\.]+)\s*\)\s+end")]
    private static partial Regex OnBoardArgRegex();

    /// <summary>
    /// One-way actions (0.1.16): a key that drops the people on board, e.g. MH-6J Systems/Weapons.lua
    ///     if command == Keys.drop_gunner then ... WeaponSystem:emergency_jettison(9-1) ... (stations 9-12)
    /// and the external argument the same script sets from what is still on board:
    ///     if gunner_on_board then set_aircraft_draw_argument_value(605, 0.0) else ...(605, 1.0) end
    /// Each PC runs its own copy of the script, so the key pressed in one seat left the gunners in the other
    /// one. The argument is synced towards "dropped" only: the other seat presses the same key once.
    /// </summary>
    public static List<KnobControl> ParseDeploys(string scriptsDir, List<string>? warnings = null)
    {
        var result = new List<KnobControl>();
        if (!Directory.Exists(scriptsDir)) return result;
        Dictionary<string, int>? cmds = null;
        foreach (var f in Directory.EnumerateFiles(scriptsDir, "*.lua", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string text;
            try { text = File.ReadAllText(f); } catch { continue; }
            if (!text.Contains("emergency_jettison", StringComparison.Ordinal)) continue;
            text = Regex.Replace(text, @"--.*$", "", RegexOptions.Multiline);

            // keys whose own block jettisons stores
            var tests = Regex.Matches(text, @"command\s*==\s*(Keys\.(\w+))").ToList();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < tests.Count; i++)
            {
                if (!DeployKeyRegex().IsMatch(tests[i].Groups[2].Value)) continue;
                var end = i + 1 < tests.Count ? tests[i + 1].Index : Math.Min(text.Length, tests[i].Index + 2000);
                if (text[tests[i].Index..end].Contains("emergency_jettison", StringComparison.Ordinal)) keys.Add(tests[i].Groups[1].Value);
            }
            // the argument that tells whether anyone is still on board
            var boards = OnBoardArgRegex().Matches(text)
                .Where(m => Regex.IsMatch(m.Groups[1].Value, "board|loaded", RegexOptions.IgnoreCase)).ToList();
            if (keys.Count != 1 || boards.Select(m => m.Groups[2].Value).Distinct().Count() != 1) continue;   // never guess
            var b = boards[0];
            if (!double.TryParse(b.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var aboard) ||
                !double.TryParse(b.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var gone) ||
                Math.Abs(aboard - gone) < 0.5) continue;
            cmds ??= AxisCommandParser.EvaluateCommandDefs(scriptsDir, warnings);
            if (!cmds.TryGetValue(keys.First(), out var id) || id <= 0) continue;
            var param = "@" + b.Groups[2].Value;
            if (result.Any(r => r.Param == param)) continue;
            result.Add(new KnobControl
            {
                Arg = DeployArgBase + result.Count + 1,
                DeviceId = 0,
                CommandId = id,
                Param = param,
                Step = 1,
                Wrap = 0,
                OneWayTo = gone,
            });
        }
        return result;
    }

    // "gunnersROE" / "GUNNER_ROE" -> "gunner roe" (lower case, singular)
    private static string Words(string name)
    {
        var parts = Regex.Matches(name, @"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+").Select(m =>
        {
            var w = m.Value.ToLowerInvariant();
            return w.Length > 3 && w.EndsWith('s') ? w[..^1] : w;
        });
        return string.Join(" ", parts);
    }

    // command == Keys.X then if v == 'A' then v = 'B' else v = 'A' end
    [GeneratedRegex(@"command\s*==\s*(Keys\.\w+)\s+then\s+if\s+([A-Za-z_]\w*)\s*==\s*['""](\w+)['""]\s+then\s+\2\s*=\s*['""](\w+)['""]\s+else\s+\2\s*=\s*['""](\w+)['""]\s+end")]
    private static partial Regex ToggleRegex();

    internal static KnobControl? FromScript(string text, string cmdName, ClickableElement e)
    {
        // "command == device_commands.X then <var> = <expression using var and sign(value)>"
        var m = Regex.Match(text, @"command\s*==\s*" + Regex.Escape(cmdName) + @"\s+then\s+([A-Za-z_]\w*)\s*=\s*([^\n]*)");
        if (!m.Success) return null;
        var v = m.Groups[1].Value;
        var expr = m.Groups[2].Value;
        var self = @"(?<![\w\.])" + Regex.Escape(v) + @"(?!\w)";
        if (!Regex.IsMatch(expr, self)) return null;
        double step;
        Match s;
        if ((s = Regex.Match(expr, self + @"\s*\+\s*sign\s*\(\s*value\s*\)\s*\*\s*([\d\.]+)")).Success ||
            (s = Regex.Match(expr, self + @"\s*\+\s*([\d\.]+)\s*\*\s*sign\s*\(\s*value\s*\)")).Success)
        {
            if (!double.TryParse(s.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out step) || step <= 0) return null;
        }
        else if (Regex.IsMatch(expr, self + @"\s*\+\s*sign\s*\(\s*value\s*\)"))
        {
            step = 1;
        }
        else return null;   // any other rule: never guess
        var wrap = Regex.IsMatch(expr, @"CompassDir|%\s*360|fmod\s*\([^)]*360") ? 360 : 0;

        // the parameter the variable is published to
        var set = SetRegex().Matches(text).FirstOrDefault(x => x.Groups[2].Value == v);
        if (set == null) return null;
        var handle = set.Groups[1].Value;
        var p = Regex.Match(text, @"(?<![\w\.])" + Regex.Escape(handle) + @"\s*=\s*get_param_handle\s*\(\s*""([^""]+)""\s*\)");
        if (!p.Success) return null;
        return new KnobControl
        {
            Arg = e.ArgId,
            DeviceId = e.DeviceId,
            CommandId = e.CommandId,
            Param = p.Groups[1].Value,
            Step = step,
            Wrap = wrap,
        };
    }
}
