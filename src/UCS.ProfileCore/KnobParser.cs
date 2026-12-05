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
