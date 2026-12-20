using Sunny.ClickGui;
using Sunny.ClickGui.Runtime;

namespace Sunny.ClickGui.SampleHost;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? renderPath = null;
        int width = 1400;
        int height = 900;
        bool autoShow = false;
        bool demo = false;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--render" && i + 1 < args.Length) renderPath = args[++i];
            else if (args[i] == "--size" && i + 1 < args.Length)
            {
                var parts = args[++i].Split('x', 'X', ',');
                if (parts.Length == 2)
                {
                    int.TryParse(parts[0], out width);
                    int.TryParse(parts[1], out height);
                }
            }
            else if (args[i] is "--show" or "-s") autoShow = true;
            else if (args[i] == "--demo") demo = true;
        }

        // 1. Register sample modules from this assembly and drop-in plugins from ./plugins/*.dll
        var registry = new ModuleRegistry();
        registry.RegisterFromAssembly(typeof(Program).Assembly);
        registry.LoadPluginsFromDirectory(Path.Combine(AppContext.BaseDirectory, "plugins"));

        using var host = new ClickGuiHost(registry);

        // 2. Optional offscreen PNG render for visual verification / documentation screenshots
        if (!string.IsNullOrEmpty(renderPath))
        {
            host.RenderOffscreen(renderPath, Math.Max(400, width), Math.Max(300, height), demo);
            return 0;
        }

        // 3. Single-instance guard and interactive overlay loop (press Right Shift to toggle)
        using var mutex = new Mutex(true, @"Local\Sunny.ClickGui.SampleHost.SingleInstance", out bool createdNew);
        if (!createdNew) return 0;

        host.Run(autoShow);
        return 0;
    }
}
