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
/// The AN/ARC-210 (Radios/ANARC210/anarc_210.lua, MH-6J "radio 3") keeps its state the same way, with one
/// endless knob for every digit and a cursor that picks the digit:
///     local mhz_100, mhz_10, mhz_1, khz_100, khz_10, khz_1 = get_display_numbers_from_freq(frequency)
///     ANARC210_FREQ_0:set(mhz_100) ...
///     if command == device_commands.ARC210_Channel_Axis then ... if cursor_pos == 1 then increase_10MHz() ...
///     if command == device_commands.ARC210_Channel_Push or command == Keys.arc210_channel_push then
///       if frequency_mode == 4 then if value == 0 then cursor_pos = cursor_pos + 1 if cursor_pos > 4 then cursor_pos = 1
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
            if (!text.Contains("set_frequency", StringComparison.Ordinal) || !text.Contains("SetCommand", StringComparison.Ordinal)) continue;
            text = Regex.Replace(text, @"--.*$", "", RegexOptions.Multiline);
            cmds ??= AxisCommandParser.EvaluateCommandDefs(scriptsDir, warnings);
            var r = FromScript(text, cmds, elements, switches) ?? FromAdditive(text, cmds, elements, switches) ?? FromKeypad(text, cmds, elements);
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

        var (pars, parKhz) = Display(text);
        if (pars.Count == 0) return null;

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
        string? cursorVar = null;
        var axisCmds = new HashSet<string>();
        var cursorPos = 0;
        foreach (var (v, w) in terms)
        {
            var max = Regex.Match(text, @"if\s+" + Regex.Escape(v) + @"\s*>\s*(\d+)\s+then\s+" + Regex.Escape(v) + @"\s*=\s*0\b");
            if (!max.Success) return null;
            int up = 0, down = 0;
            foreach (Match fn in Regex.Matches(text, @"function\s+(\w+)\s*\(\s*\)\s+if\s+" + Regex.Escape(modeVar) + @"\s*==\s*\d+\s+then\s+" +
                                                    Regex.Escape(v) + @"\s*=\s*" + Regex.Escape(v) + @"\s*([+-])\s*1\b"))
            {
                var name = fn.Groups[1].Value;
                var plus = fn.Groups[2].Value == "+";
                digitFuncs.Add(name);
                var key = Regex.Match(text, @"command\s*==\s*(Keys\.\w+)\s+then\s+" + Regex.Escape(name) + @"\s*\(\s*\)");
                if (key.Success)
                {
                    if (plus) up = Id(key.Groups[1].Value); else down = Id(key.Groups[1].Value);
                    continue;
                }
                // one knob for all digits: "if <cursor> == N then <fn>()" inside that knob's command
                var cur = Regex.Match(text, @"if\s+(\w+)\s*==\s*(\d+)\s+then\s+" + Regex.Escape(name) + @"\s*\(\s*\)");
                if (!cur.Success || (cursorVar != null && cursorVar != cur.Groups[1].Value)) continue;
                var axis = CommandAround(text, cur.Index);
                if (axis == null) continue;
                var axisKey = Regex.Match(text, @"command\s*==\s*(Keys\.\w+)\s+then\s+dev:performClickableAction\s*\(\s*" + Regex.Escape(axis) +
                                                @"\s*,\s*" + (plus ? "" : "-") + @"0?\.\d+");
                if (!axisKey.Success || Id(axisKey.Groups[1].Value) <= 0) continue;
                cursorVar = cur.Groups[1].Value;
                axisCmds.Add(axis);
                if (plus) up = Id(axisKey.Groups[1].Value); else down = Id(axisKey.Groups[1].Value);
                cursorPos = int.Parse(cur.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            if (up <= 0 || down <= 0) return null;
            digits.Add(new RadioDigit
            {
                Khz = (int)Math.Round(w * 1000),
                Count = int.Parse(max.Groups[1].Value, CultureInfo.InvariantCulture) + 1,
                Up = up,
                Down = down,
                Cursor = cursorPos,
            });
            cursorPos = 0;
        }
        if (digits.Any(d => d.Khz <= 0)) return null;
        if (cursorVar != null && digits.Any(d => d.Cursor <= 0)) return null;

        // the frequency mode selector: <modeVar> = math.floor(value / <step> ...) or math.floor(value * <steps> ...)
        var sel = Regex.Match(text, @"command\s*==\s*(device_commands\.\w+)\s+then\s+" + Regex.Escape(modeVar) +
                                    @"\s*=\s*math\.floor\s*\(\s*value\s*([/\*])\s*([\d\.]+)");
        if (!sel.Success) return null;
        var selNum = Num(sel.Groups[3].Value);
        if (selNum <= 0) return null;
        var modeCmd = Id(sel.Groups[1].Value);
        var modeEl = elements.FirstOrDefault(e => e.CommandId == modeCmd);
        if (modeCmd <= 0 || modeEl == null) return null;

        var radio = new RadioDisplay
        {
            ModeArg = modeEl.ArgId,
            ModeStep = sel.Groups[2].Value == "/" ? selNum : 1.0 / selNum,
            ManualMode = manualMode,
            Params = pars,
            ParamKhz = parKhz,
            BaseKhz = baseKhz,
            Digits = digits,
        };

        // presets (optional): <modeVar> == N then frequency = <table>[<preset>]
        var pm = Regex.Match(text, Regex.Escape(modeVar) + @"\s*==\s*(\d+)\s+then\s+\w+\s*=\s*\w+\s*\[\s*(\w+)\s*\]");
        if (pm.Success)
        {
            var pv = Regex.Escape(pm.Groups[2].Value);
            var knob = Regex.Match(text, @"command\s*==\s*(device_commands\.\w+)\s+then\s+(?:if\s+" + Regex.Escape(modeVar) +
                                         @"\s*==\s*\d+\s+then\s+)?if\s+value\s*>\s*0\s+then\s+" + pv +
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

        // the cursor: "<cursor> = <cursor> + 1 if <cursor> > N then <cursor> = M", moved on by a key, shown in a parameter
        if (cursorVar != null)
        {
            var c = Stepper(text, cursorVar, cmds);
            if (c == null) return null;
            radio.CursorParam = c.Value.Param;
            radio.CursorKey = c.Value.Key;
            radio.CursorValue = c.Value.Value;
            radio.CursorFirst = c.Value.First;
            radio.CursorCount = c.Value.Count;
            if (digits.Any(d => d.Cursor < c.Value.First || d.Cursor >= c.Value.First + c.Value.Count)) return null;
            foreach (var a in axisCmds) if (Id(a) > 0) switches.Add(Id(a));
            // the push of that knob only moves the cursor: left to this sync too
            if (c.Value.DeviceCommand > 0) switches.Add(c.Value.DeviceCommand);
        }

        // a two-way choice kept by the script from a manual frequency up (ARC-210: AM/FM at 255 MHz and above):
        //   elseif frequency >= 255 then modulation = modulation_switch ...  <display>:set(modulation)
        //   if line_cursor_pos == 1 then if modulation_switch < 0.5 then modulation_switch = 1 else ... (under a key)
        foreach (Match th in Regex.Matches(text, @"\b" + Regex.Escape(man.Groups[3].Value) + @"\s*>=\s*([\d\.]+)\s+then\s+(\w+)\s*=\s*(\w+)\b"))
        {
            var shownVar = th.Groups[2].Value;
            var sw = Regex.Escape(th.Groups[3].Value);
            var flip = Regex.Match(text, @"if\s+(\w+)\s*==\s*(\d+)\s+then\s+if\s+" + sw + @"\s*<\s*0?\.5\s+then\s+" + sw + @"\s*=\s*1\s+else\s+" + sw + @"\s*=\s*0");
            var show = ParamOf(text, shownVar);
            if (!flip.Success || show == null) continue;
            var line = Stepper(text, flip.Groups[1].Value, cmds);
            if (line == null) continue;
            var keyM = Regex.Matches(text[..flip.Index], @"command\s*==\s*(device_commands\.\w+)\s+or\s+command\s*==\s*(Keys\.\w+)\s+then").LastOrDefault();
            if (keyM == null || Id(keyM.Groups[2].Value) <= 0) continue;
            var between = text[keyM.Index..flip.Index];
            var pos = int.Parse(flip.Groups[2].Value, CultureInfo.InvariantCulture);
            if (pos < line.Value.First || pos >= line.Value.First + line.Value.Count) continue;
            radio.Toggle = new RadioToggle
            {
                Param = show,
                MinKhz = (int)Math.Round(Num(th.Groups[1].Value) * 1000),
                Key = Id(keyM.Groups[2].Value),
                KeyValue = Regex.IsMatch(between, @"value\s*==\s*0\b") ? 0 : 1,
                LineParam = line.Value.Param,
                LineKey = line.Value.Key,
                LineValue = line.Value.Value,
                LinePos = pos,
                LineFirst = line.Value.First,
                LineCount = line.Value.Count,
            };
            // both buttons are left to this sync: replaying them too would flip the choice twice
            if (Id(keyM.Groups[1].Value) > 0) switches.Add(Id(keyM.Groups[1].Value));
            if (line.Value.DeviceCommand > 0) switches.Add(line.Value.DeviceCommand);
            break;
        }

        // the switches that only step the digits: left to this sync
        foreach (var name in digitFuncs.Distinct())
            foreach (Match m in Regex.Matches(text, @"command\s*==\s*(device_commands\.\w+)\s+then\s+if\s+value\s*[<>]\s*-?[\d\.]+\s+then\s+" +
                                                    Regex.Escape(name) + @"\s*\(\s*\)"))
                if (Id(m.Groups[1].Value) > 0) switches.Add(Id(m.Groups[1].Value));
        return radio;
    }

    /// <summary>
    /// Digits added to by spring switches that send +1 / -1 (VNAO T-45 Systems/COMM1Controls.lua):
    ///     if command == device_commands.COMM1freqTens then freqTens = freqTens + 10000*value freqTens = limit(freqTens, 0, 400000)
    ///     ... frequency = freqTens + freqOnes + freqTenths + freqHundredths
    ///     if modeSelected==0 then display_frequency:set(frequency)
    ///     elseif command == device_commands.COMM1FreqSelType then modeSelected = math.ceil(value/0.22)
    /// The other modes (guard, preset channel, channel frequency) follow switches that hold their position.
    /// </summary>
    internal static RadioDisplay? FromAdditive(string text, Dictionary<string, int> cmds, IReadOnlyList<ClickableElement> elements, HashSet<int> switches)
    {
        int Id(string n) => cmds.TryGetValue(n, out var id) ? id : 0;
        var parts = new Dictionary<string, (int Cmd, int Step, int Lo, int Hi)>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(text, @"command\s*==\s*(device_commands\.\w+)\s+then\s+(\w+)\s*=\s*\2\s*\+\s*(\d+)\s*\*\s*value\s+" +
                                                @"\2\s*=\s*limit\s*\(\s*\2\s*,\s*(\d+)\s*,\s*(\d+)\s*\)"))
        {
            int I(int g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
            if (Id(m.Groups[1].Value) > 0 && I(3) > 0) parts[m.Groups[2].Value] = (Id(m.Groups[1].Value), I(3), I(4), I(5));
        }
        if (parts.Count < 2) return null;
        foreach (Match sum in Regex.Matches(text, @"(\w+)\s*=\s*(\w+(?:\s*\+\s*\w+)+)"))
        {
            var vars = sum.Groups[2].Value.Split('+').Select(s => s.Trim()).ToList();
            if (vars.Count < 2 || vars.Any(v => !parts.ContainsKey(v)) || vars.Distinct().Count() != vars.Count) continue;
            var freqVar = Regex.Escape(sum.Groups[1].Value);
            var shown = Regex.Match(text, @"if\s+(\w+)\s*==\s*(\d+)\s+then\s+(\w+)\s*:\s*set\s*\(\s*" + freqVar + @"\s*\)");
            if (!shown.Success) continue;
            var handle = Regex.Match(text, @"local\s+" + Regex.Escape(shown.Groups[3].Value) + @"\s*=\s*get_param_handle\s*\(\s*""(\w+)""\s*\)");
            if (!handle.Success) continue;
            var modeVar = Regex.Escape(shown.Groups[1].Value);
            var sel = Regex.Match(text, @"command\s*==\s*(device_commands\.\w+)\s+then\s+" + modeVar +
                                        @"\s*=\s*math\.(?:floor|ceil)\s*\(\s*value\s*/\s*([\d\.]+)\s*\)");
            if (!sel.Success) continue;
            var modeEl = elements.FirstOrDefault(e => e.CommandId == Id(sel.Groups[1].Value));
            var step = Num(sel.Groups[2].Value);
            if (modeEl == null || step <= 0) continue;
            var digits = new List<RadioDigit>();
            var baseKhz = 0;
            foreach (var v in vars)
            {
                var p = parts[v];
                var el = elements.FirstOrDefault(e => e.CommandId == p.Cmd);
                if (el == null || p.Hi <= p.Lo || (p.Hi - p.Lo) % p.Step != 0) return null;
                baseKhz += p.Lo;
                digits.Add(new RadioDigit { Khz = p.Step, Count = (p.Hi - p.Lo) / p.Step + 1, Up = p.Cmd, Down = p.Cmd, Device = el.DeviceId, Clamp = true });
            }
            foreach (var d in digits) switches.Add(d.Up);
            return new RadioDisplay
            {
                ModeArg = modeEl.ArgId,
                ModeStep = step,
                ManualMode = int.Parse(shown.Groups[2].Value, CultureInfo.InvariantCulture),
                Params = new List<string> { handle.Groups[1].Value },
                ParamKhz = new List<double> { 1 },
                BaseKhz = baseKhz,
                Digits = digits,
            };
        }
        return null;
    }

    /// <summary>
    /// A manual frequency typed on a keypad (UH-60L Comms/ARC201/device/ARC201_FM1.lua, _FM2.lua):
    ///     elseif command == device_commands.fm1Btn1 then keypadInput("1") ... keypadInput("FREQ") "CLR" "ENT"
    ///     elseif (pwrMode == 5 or ((pwrMode == 2 or pwrMode == 3) and presetMode == 0)) and ... and key == "FREQ" then
    ///         if displayMode ~= "loadSC" then ...
    ///     elseif canEnterData and string.len(displayString) == 5 and key == "ENT" then ...
    ///         presets[presetMode] = tonumber(displayString * 1e-3)
    ///     elseif command == device_commands.fm1PresetSelector then presetMode = round(value * 100)
    ///     function setFrequency(newFrequency) radioDevice:set_frequency(newFrequency) FM1paramFreq:set(newFrequency) ...
    /// Only the manual preset (MAN), typed without turning any knob: the other presets come from the mission and
    /// are edited only with the function knob on LD.
    /// </summary>
    internal static RadioDisplay? FromKeypad(string text, Dictionary<string, int> cmds, IReadOnlyList<ClickableElement> elements)
    {
        int Id(string n) => cmds.TryGetValue(n, out var id) ? id : 0;
        var keys = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(text, @"command\s*==\s*(device_commands\.\w+)\s+then\s+\w+\s*\(\s*""(\w+)""\s*\)"))
            if (Id(m.Groups[1].Value) > 0) keys.TryAdd(m.Groups[2].Value, Id(m.Groups[1].Value));
        var need = Enumerable.Range(0, 10).Select(i => i.ToString(CultureInfo.InvariantCulture)).Concat(new[] { "FREQ", "CLR", "ENT" });
        if (need.Any(k => !keys.ContainsKey(k))) return null;
        var store = Regex.Match(text, @"(\w+)\s*\[\s*(\w+)\s*\]\s*=\s*tonumber\s*\(\s*(\w+)\s*\*\s*1e-3\s*\)");
        var len = Regex.Match(text, @"len\s*\(\s*\w+\s*\)\s*==\s*(\d+)\s+and\s+key\s*==\s*""ENT""");
        if (!store.Success || !len.Success) return null;
        var pv = Regex.Escape(store.Groups[2].Value);
        var man = Regex.Match(text, pv + @"\s*==\s*(\d+)\s*\)\s*\)[^\n]*key\s*==\s*""FREQ""\s+then\s+if\s+\w+\s*~=\s*""loadSC""");
        var sel = Regex.Match(text, @"command\s*==\s*(device_commands\.\w+)\s+then\s+" + pv + @"\s*=\s*round\s*\(\s*value\s*\*\s*([\d\.]+)\s*\)");
        var setFn = Regex.Match(text, @"function\s+\w+\s*\(\s*(\w+)\s*\)\s+\w+\s*:\s*set_frequency\s*\(\s*\1\s*\)\s+(\w+)\s*:\s*set\s*\(\s*\1\s*\)");
        if (!man.Success || !sel.Success || !setFn.Success) return null;
        var handle = Regex.Match(text, @"local\s+" + Regex.Escape(setFn.Groups[2].Value) + @"\s*=\s*get_param_handle\s*\(\s*""(\w+)""\s*\)");
        var modeEl = elements.FirstOrDefault(e => e.CommandId == Id(sel.Groups[1].Value));
        var keyEl = elements.FirstOrDefault(e => e.CommandId == keys["ENT"]);
        var steps = Num(sel.Groups[2].Value);
        if (!handle.Success || modeEl == null || keyEl == null || steps <= 0) return null;
        return new RadioDisplay
        {
            ModeArg = modeEl.ArgId,
            ModeStep = 1.0 / steps,
            ManualMode = int.Parse(man.Groups[1].Value, CultureInfo.InvariantCulture),
            Params = new List<string> { handle.Groups[1].Value },
            ParamKhz = new List<double> { 0.001 },   // Hz
            Keypad = new RadioKeypad
            {
                Device = keyEl.DeviceId,
                Digits = Enumerable.Range(0, 10).Select(i => keys[i.ToString(CultureInfo.InvariantCulture)]).ToList(),
                Freq = keys["FREQ"],
                Clear = keys["CLR"],
                Enter = keys["ENT"],
                Length = int.Parse(len.Groups[1].Value, CultureInfo.InvariantCulture),
            },
        };
    }

    /// <summary>The cockpit parameter a script variable is shown in: "local H = get_param_handle("P") ... H:set(var)".</summary>
    private static string? ParamOf(string text, string var)
    {
        var show = Regex.Match(text, @"(\w+)\s*:\s*set\s*\(\s*" + Regex.Escape(var) + @"\s*\)");
        if (!show.Success) return null;
        var handle = Regex.Match(text, @"local\s+" + Regex.Escape(show.Groups[1].Value) + @"\s*=\s*get_param_handle\s*\(\s*""(\w+)""\s*\)");
        return handle.Success ? handle.Groups[1].Value : null;
    }

    /// <summary>A cursor variable moved on by a key: "command == Keys.K then [if ... then] v = v + 1 if v > N then v = M",
    /// shown in a parameter. Also the device command handled with that key ("command == device_commands.D or command == Keys.K").</summary>
    private static (string Param, int Key, int Value, int First, int Count, int DeviceCommand)? Stepper(string text, string var, Dictionary<string, int> cmds)
    {
        int Id(string n) => cmds.TryGetValue(n, out var id) ? id : 0;
        var v = Regex.Escape(var);
        var step = Regex.Match(text, @"command\s*==\s*(Keys\.\w+)\s+then\s+((?:if\s+[^\n]*?\s+then\s+)*)" + v + @"\s*=\s*" + v +
                                     @"\s*\+\s*1\s+if\s+" + v + @"\s*>\s*(\d+)\s+then\s+" + v + @"\s*=\s*(\d+)");
        var param = ParamOf(text, var);
        if (!step.Success || Id(step.Groups[1].Value) <= 0 || param == null) return null;
        var first = int.Parse(step.Groups[4].Value, CultureInfo.InvariantCulture);
        var count = int.Parse(step.Groups[3].Value, CultureInfo.InvariantCulture) - first + 1;
        if (count < 1) return null;
        var dev = Regex.Match(text, @"command\s*==\s*(device_commands\.\w+)\s+or\s+command\s*==\s*" + Regex.Escape(step.Groups[1].Value) + @"\b");
        return (param, Id(step.Groups[1].Value), Regex.IsMatch(step.Groups[2].Value, @"value\s*==\s*0\b") ? 0 : 1, first, count,
                dev.Success ? Id(dev.Groups[1].Value) : 0);
    }

    /// <summary>The "command == device_commands.X then" block that contains this position.</summary>
    private static string? CommandAround(string text, int pos)
    {
        string? found = null;
        foreach (Match m in Regex.Matches(text[..pos], @"command\s*==\s*(device_commands\.\w+)\s+then"))
            found = m.Groups[1].Value;
        return found;
    }

    /// <summary>The display parameters and what one unit of each is worth in kHz.</summary>
    private static (List<string> Params, List<double> Khz) Display(string text)
    {
        // <prefix>_MHZ, <prefix>_100KHZ, <prefix>_10KHZ (ARC-182: MHz, the 100 kHz digit, the kHz below 100)
        var mhz = Regex.Match(text, @"get_param_handle\s*\(\s*""(\w*?)_MHZ""\s*\)");
        if (mhz.Success)
        {
            var prefix = mhz.Groups[1].Value;
            var pars = new List<string> { prefix + "_MHZ", prefix + "_100KHZ", prefix + "_10KHZ" };
            if (pars.All(p => text.Contains("\"" + p + "\"", StringComparison.Ordinal)))
                return (pars, new List<double> { 1000, 100, 1 });
        }
        // one parameter per digit (ARC-210): local mhz_100, mhz_10, ..., khz_1 = <fn>(frequency), then <handle>:set(<digit>)
        var dec = Regex.Match(text, @"local\s+(\w+(?:\s*,\s*\w+){2,})\s*=\s*\w+\s*\(\s*frequency\s*\)");
        if (dec.Success)
        {
            var ps = new List<string>();
            var ks = new List<double>();
            foreach (var v in dec.Groups[1].Value.Split(',').Select(s => s.Trim()))
            {
                var w = Regex.Match(v, @"^(?i)(m|k)hz_?(\d+)$");
                var set = Regex.Match(text, @"(\w+)\s*:\s*set\s*\(\s*" + Regex.Escape(v) + @"\s*\)");
                if (!w.Success || !set.Success) return (new(), new());
                var handle = Regex.Match(text, @"local\s+" + Regex.Escape(set.Groups[1].Value) + @"\s*=\s*get_param_handle\s*\(\s*""(\w+)""\s*\)");
                if (!handle.Success) return (new(), new());
                ps.Add(handle.Groups[1].Value);
                ks.Add(int.Parse(w.Groups[2].Value, CultureInfo.InvariantCulture) * (char.ToLowerInvariant(w.Groups[1].Value[0]) == 'm' ? 1000 : 1));
            }
            return (ps, ks);
        }
        return (new(), new());
    }
}
