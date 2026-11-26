namespace LiveRecorder.Config;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var configPath = ResolveConfigPath(args);
        Application.Run(new MainForm(configPath));
    }

    /// <summary>
    /// 默认管理 exe 同目录下的 appsettings.json；
    /// 也支持通过命令行传入配置文件或目录。
    /// </summary>
    private static string ResolveConfigPath(string[] args)
    {
        var defaultPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
        {
            return defaultPath;
        }

        try
        {
            var fullPath = Path.GetFullPath(args[0]);
            return Directory.Exists(fullPath)
                ? Path.Combine(fullPath, "appsettings.json")
                : fullPath;
        }
        catch
        {
            return defaultPath;
        }
    }
}
