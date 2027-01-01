namespace HeyueGal.Toolbox.Services;
public static class AppPaths
{
    public static string DataDir => Path.GetDirectoryName(ModuleHost.StateFileOverride);
    public static string ModulesDir => Path.Combine(DataDir, "modules");
}
public static class Logger { public static void Write(string text) => Console.WriteLine(text); }
public static class AppInfo { public static string Version => "1.1.0"; public static string UserAgent => "RollbackTest/1.0"; }
