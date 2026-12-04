using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using UCS.Common;
using UCS.ProfileCore;

namespace UCS.Client;

/// <summary>
/// "Mod hook" option (0.1.13, on by default): appends one line, marked "-- UCS hook", to the cockpit scripts
/// of a community mod that animate the external model (set_aircraft_draw_argument_value), for the mods UCS
/// has a profile for. The line loads Saved Games\DCS\Scripts\UCS\UCS-ModHook.lua, which stops the flicker of
/// doors / gunners in the seat that does not own the aircraft (see that file). Checked at every start and
/// after a profile is generated, so a mod update (which replaces the files) or a new mod gets it again.
/// Turning the option off, or uninstalling UCS, removes the line. Only Saved Games\DCS*\Mods is touched;
/// a copy of each file as it was before the first change is kept in %APPDATA%\DCS-UCS\mod-hook-backup.
/// </summary>
public static partial class ModHookManager
{
    public const string Marker = "-- UCS hook";
    public const string HookFileName = "UCS-ModHook.lua";
    private static readonly object Gate = new();
    private static readonly Encoding Latin1 = Encoding.Latin1;   // byte-preserving for any mod file encoding

    [GeneratedRegex(@"\bset_aircraft_draw_argument_value\s*\(")]
    private static partial Regex DrawWriteRegex();

    /// <summary>The script calls set_aircraft_draw_argument_value outside a comment.</summary>
    private static bool WritesDrawArgs(string text) =>
        text.Split('\n').Any(l =>
        {
            var c = l.IndexOf("--", StringComparison.Ordinal);
            return DrawWriteRegex().IsMatch(c >= 0 ? l[..c] : l);
        });

    // the hook line at the very end without a line break of its own (the file had none): drop the break we added
    [GeneratedRegex(@"\r?\n[^\r\n]*-- UCS hook[^\r\n]*\z")]
    private static partial Regex HookAtEndRegex();

    [GeneratedRegex(@"^[^\r\n]*-- UCS hook[^\r\n]*(\r?\n|\z)", RegexOptions.Multiline)]
    private static partial Regex HookLineRegex();

    public static string BackupDir => Path.Combine(AppPaths.UserDir, "mod-hook-backup");

    /// <summary>Adds (enabled) or removes (disabled) the hook. Returns a short summary of what changed (null = nothing).</summary>
    public static string? Sync(bool enabled, Func<string, bool> hasProfile, IReadOnlyList<ModInfo>? mods = null)
    {
        lock (Gate)
        {
            int added = 0, updated = 0, removed = 0, failed = 0;
            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var all = mods ?? ModLocator.ScanAll(refresh: true);
            foreach (var mod in all)
            {
                if (mod.ScriptsDir == null || !Directory.Exists(mod.ScriptsDir) || !done.Add(mod.ScriptsDir)) continue;
                var want = enabled && all.Where(m => string.Equals(m.ScriptsDir, mod.ScriptsDir, StringComparison.OrdinalIgnoreCase))
                    .Any(m => hasProfile(m.Aircraft));
                string? line = null;
                if (want)
                {
                    var hookFile = WriteHookFile(mod.ModDir);
                    if (hookFile == null) { failed++; continue; }
                    line = HookLine(hookFile);
                }
                foreach (var file in Directory.EnumerateFiles(mod.ScriptsDir, "*.lua", SearchOption.AllDirectories))
                {
                    try
                    {
                        var r = SyncFile(file, mod.ModDir, line);
                        if (r == 1) added++; else if (r == 2) updated++; else if (r == 3) removed++;
                    }
                    catch
                    {
                        failed++;
                    }
                }
            }
            if (added + updated + removed + failed == 0) return null;
            var parts = new List<string>();
            if (added > 0) parts.Add($"added to {added} mod script(s)");
            if (updated > 0) parts.Add($"updated in {updated}");
            if (removed > 0) parts.Add($"removed from {removed}");
            if (failed > 0) parts.Add($"{failed} file(s) could not be changed");
            return "Mod hook: " + string.Join(", ", parts) + ".";
        }
    }

    /// <summary>Removes every hook line from every mod (uninstall).</summary>
    public static string? RemoveAll() => Sync(false, _ => false);

    public static string HookLine(string hookFile) =>
        "pcall(function() local f = loadfile([[" + hookFile.Replace('\\', '/') + "]]); if f then " +
        "if setfenv and getfenv then setfenv(f, getfenv(1)) end; f() end end) " + Marker +
        " (DCS-UCS: stops door / gunner flicker in multicrew; turn the UCS option off to remove)";

    /// <summary>0 = no change, 1 = added, 2 = updated, 3 = removed.</summary>
    private static int SyncFile(string file, string modDir, string? line)
    {
        var bytes = File.ReadAllBytes(file);
        var text = Latin1.GetString(bytes);
        var hasHook = text.Contains(Marker, StringComparison.Ordinal);
        if (line == null)
        {
            if (!hasHook) return 0;
            File.WriteAllBytes(file, Latin1.GetBytes(Strip(text)));
            return 3;
        }
        if (!hasHook && !WritesDrawArgs(text)) return 0;   // the script does not animate the model
        var nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (hasHook)
        {
            var current = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Contains(Marker, StringComparison.Ordinal)).ToList();
            if (current.Count == 1 && current[0] == line) return 0;
            var stripped = Strip(text);
            File.WriteAllBytes(file, Latin1.GetBytes(Append(stripped, line, nl)));
            return 2;
        }
        Backup(file, modDir, bytes);
        File.WriteAllBytes(file, Latin1.GetBytes(Append(text, line, nl)));
        return 1;
    }

    /// <summary>
    /// Adds the line so that <see cref="Strip"/> gives the file back byte for byte: after a final line break
    /// it gets its own; when the file had none, the line goes after a new break and has none itself.
    /// </summary>
    private static string Append(string text, string line, string nl)
    {
        if (text.Length == 0 || text.EndsWith('\n')) return text + line + nl;
        return text + nl + line;
    }

    /// <summary>The text without the hook line(s), exactly as it was before <see cref="Append"/>.</summary>
    private static string Strip(string text)
    {
        text = HookAtEndRegex().Replace(text, "");
        return HookLineRegex().Replace(text, "");
    }

    private static void Backup(string file, string modDir, byte[] original)
    {
        try
        {
            var rel = Path.GetRelativePath(Path.GetDirectoryName(modDir)!, file);
            var dest = Path.Combine(BackupDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.WriteAllBytes(dest, original);   // latest original (a mod update replaces the previous one)
        }
        catch
        {
            // a backup failure must not stop the hook: the line is always removable by its marker
        }
    }

    /// <summary>Writes the hook script next to UCS-Export.lua (Saved Games\DCS*\Scripts\UCS) of the mod's DCS folder.</summary>
    private static string? WriteHookFile(string modDir)
    {
        try
        {
            // ...\Saved Games\DCS\Mods\aircraft\<mod>  ->  ...\Saved Games\DCS
            var dcsDir = Directory.GetParent(modDir)?.Parent?.Parent?.FullName;
            if (dcsDir == null) return null;
            var path = Path.Combine(dcsDir, "Scripts", "UCS", HookFileName);
            var content = ReadResource();
            if (content == null) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(content)) File.WriteAllBytes(path, content);
            return path;
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? ReadResource()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(HookFileName);
        if (s == null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
