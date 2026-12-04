namespace UCS.Client;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Uninstaller: take the hook line out of every mod script (no window)
        if (args.Any(a => string.Equals(a, "--remove-mod-hooks", StringComparison.OrdinalIgnoreCase)))
        {
            try { ModHookManager.RemoveAll(); return 0; } catch { return 1; }
        }
        using var mutex = new Mutex(true, "DCS-UCS-Client-SingleInstance", out var created);
        if (!created)
        {
            MessageBox.Show("UCS-Client is already running.", "DCS-UCS", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
        return 0;
    }
}
