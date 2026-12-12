using System.Globalization;
using System.Text.RegularExpressions;
using UCS.Common;

namespace UCS.ProfileCore;

/// <summary>
/// Radios whose frequency only the mod script keeps (field test 2026-12-11, MH-6J AN/ARC-182 "radio 2": the
/// copilot joined on another frequency). In Radios/ANARC182/anarc_182.lua:
///     if frequency_mode == 1 then frequency = ((ind_10MHz + 3) * 10 + ind_1MHz * 1 + ind_100KHz * 0.100 + ind_10KHz * 0.025)
///     elseif frequency_mode == 3 then frequency = radio_presets[preset]
///     ...  ANARC182_MHZ:set(mhz) ANARC182_100KHZ:set(khz1) ANARC182_10KHZ:set(khz2)
/// The digits move with spring-loaded up/down switches and the preset with an endless knob: no switch position
/// holds them, and the switch channel replayed only one of each switch's two commands. They are synced by the
/// frequency on the display instead, and their switches are left out of the switch channel. Never guesses: every
/// piece must be found, or the radio is left as it was.
/// </summary>
public static partial class RadioParser
{
    public const int ArgBase = 93000;

    [GeneratedRegex(@"([A-Za-z_]\w*)\s*==\s*(\d+)\s+then\s+(\w+)\s*=\s*\(\s*\(\s*(\w+)\s*\+\s*(\d+)\s*\)\s*\*\s*([\d\.]+)" +
                    @"((?:\s*\+\s*\w+\s*\*\s*[\d\.]+)+)\s*\)")]
    private static partial Regex ManualRegex();

    [GeneratedRegex(@"\+\s*(\w+)\s*\*\s*([\d\.]+)")]
    private static partial Regex TermRegex();

    public static (List<RadioDisplay> Radios, HashSet<int> SwitchCommands) Parse(string scriptsDir, IReadOnlyList<ClickableElement> elements, List<string>? warnings = null)
    {
        var radios = new List<RadioDisplay>();
        var switches = new HashSet<int>();
        if (!Directory.Exists(scriptsDir)) return (radios, switches);
        Dictionary<string, int>? cmds = null;
        foreach (var f in Directory.EnumerateFiles(scriptsDir, "*.lua", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string text;
            try { text = File.ReadAllText(f); } catch { continue; }
            if (!text.Contains("_MHZ\"", StringComparison.Ordinal) || !text.Contains("SetCommand", StringComparison.Ordinal)) continue;
            text = Regex.Replace(text, @"--.*$", "", RegexOptions.Multiline);
            cmds ??= AxisCommandParser.EvaluateCommandDefs(scriptsDir, warnings);
            var r = FromScript(text, cmds, elements, switches);
            if (r == null) continue;
            r.Arg = ArgBase + radios.Count + 1;
            radios.Add(r);
        }
        return (radios, switches);
    }

    private static double Num(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    internal static RadioDisplay? FromScript(string text, Dictionary<string, int> cmds, IReadOnlyList<ClickableElement> elements, HashSet<int> switches)
    {
        int Id(string n) => cmds.TryGetValue(n, out var id) ? id : 0;

        // the display: <prefix>_MHZ, <prefix>_100KHZ, <prefix>_10KHZ
        var mhz = Regex.Match(text, @"get_param_handle\s*\(\s*""(\w*?)_MHZ""\s*\)");
        if (!mhz.Success) return null;
        var prefix = mhz.Groups[1].Value;
        var pars = new List<string> { prefix + "_MHZ", prefix + "_100KHZ", prefix + "_10KHZ" };
        if (pars.Any(p => !text.Contains("\"" + p + "\"", StringComparison.Ordinal))) return null;

        // manual frequency from the digits
        var man = ManualRegex().Match(text);
        if (!man.Success) return null;
        var modeVar = man.Groups[1].Value;
        var manualMode = int.Parse(man.Groups[2].Value, CultureInfo.InvariantCulture);
        var terms = new List<(string Var, double Mhz)> { (man.Groups[4].Value, Num(man.Groups[6].Value)) };
        var baseKhz = (int)Math.Round(int.Parse(man.Groups[5].Value, CultureInfo.InvariantCulture) * Num(man.Groups[6].Value) * 1000);
        foreach (Match t in TermRegex().Matches(man.Groups[7].Value)) terms.Add((t.Groups[1].Value, Num(t.Groups[2].Value)));

        var digits = new List<RadioDigit>();
        var digitFuncs = new List<string>();
        foreach (var (v, w) in terms)
        {
            var max = Regex.Match(text, @"if\s+" + Regex.Escape(v) + @"\s*>\s*(\d+)\s+then\s+" + Regex.Escape(v) + @"\s*=\s*0\b");
            if (!max.Success) return null;
            int up = 0, down = 0;
            foreach (Match fn in Regex.Matches(text, @"function\s+(\w+)\s*\(\s*\)\s+if\s+" + Regex.Escape(modeVar) + @"\s*==\s*\d+\s+then\s+" +
                                                    Regex.Escape(v) + @"\s*=\s*" + Regex.Escape(v) + @"\s*([+-])\s*1\b"))
            {
                var name = fn.Groups[1].Value;
                digitFuncs.Add(name);
                var key = Regex.Match(text, @"command\s*==\s*(Keys\.\w+)\s+then\s+" + Regex.Escape(name) + @"\s*\(\s*\)");
                if (!key.Success) continue;
                if (fn.Groups[2].Value == "+") up = Id(key.Groups[1].Value); else down = Id(key.Groups[1].Value);
            }
            if (up <= 0 || down <= 0) return null;
            digits.Add(new RadioDigit
            {
                Khz = (int)Math.Round(w * 1000),
                Count = int.Parse(max.Groups[1].Value, CultureInfo.InvariantCulture) + 1,
                Up = up,
                Down = down,
            });
        }
        if (digits.Any(d => d.Khz <= 0)) return null;

        // the frequency mode selector: <modeVar> = math.floor(value / <step> ...)
        var sel = Regex.Match(text, @"command\s*==\s*(device_commands\.\w+)\s+then\s+" + Regex.Escape(modeVar) +
                                    @"\s*=\s*math\.floor\s*\(\s*value\s*/\s*([\d\.]+)");
        if (!sel.Success) return null;
        var modeCmd = Id(sel.Groups[1].Value);
        var modeEl = elements.FirstOrDefault(e => e.CommandId == modeCmd);
        if (modeCmd <= 0 || modeEl == null) return null;

        var radio = new RadioDisplay
        {
            ModeArg = modeEl.ArgId,
            ModeStep = Num(sel.Groups[2].Value),
            ManualMode = manualMode,
            Params = pars,
            BaseKhz = baseKhz,
            Digits = digits,
        };

        // presets (optional): <modeVar> == N then frequency = <table>[<preset>]
        var pm = Regex.Match(text, Regex.Escape(modeVar) + @"\s*==\s*(\d+)\s+then\s+\w+\s*=\s*\w+\s*\[\s*(\w+)\s*\]");
        if (pm.Success)
        {
            var pv = Regex.Escape(pm.Groups[2].Value);
            var knob = Regex.Match(text, @"command\s*==\s*(device_commands\.\w+)\s+then\s+if\s+value\s*>\s*0\s+then\s+" + pv +
                                         @"\s*=\s*" + pv + @"\s*\+\s*1\s+if\s+" + pv + @"\s*>\s*(\d+)");
            if (knob.Success)
            {
                var knobCmd = knob.Groups[1].Value;
                var key = Regex.Match(text, @"command\s*==\s*(Keys\.\w+)\s+then\s+dev:performClickableAction\s*\(\s*" +
                                            Regex.Escape(knobCmd) + @"\s*,\s*0?\.\d+");
                if (key.Success && Id(key.Groups[1].Value) > 0)
                {
                    radio.PresetMode = int.Parse(pm.Groups[1].Value, CultureInfo.InvariantCulture);
                    radio.PresetUp = Id(key.Groups[1].Value);
                    radio.PresetCount = int.Parse(knob.Groups[2].Value, CultureInfo.InvariantCulture);
                    if (Id(knobCmd) > 0) switches.Add(Id(knobCmd));
                }
            }
        }

        // the switches that only step the digits: left to this sync
        foreach (var name in digitFuncs.Distinct())
            foreach (Match m in Regex.Matches(text, @"command\s*==\s*(device_commands\.\w+)\s+then\s+if\s+value\s*[<>]\s*-?[\d\.]+\s+then\s+" +
                                                    Regex.Escape(name) + @"\s*\(\s*\)"))
                if (Id(m.Groups[1].Value) > 0) switches.Add(Id(m.Groups[1].Value));
        return radio;
    }
}
