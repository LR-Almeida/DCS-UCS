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
