using System;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Resources;

if (args.Length == 1)
{
    // Run the actual assembly loads in a child process. Windows keeps a loaded DLL
    // locked until process exit, even when all assertions succeeded.
    var source = Path.GetFullPath(args[0]);
    var sandbox = Path.Combine(Path.GetTempPath(), "strmassistant-artifact-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(sandbox);
    try
    {
        var copyPath = Path.Combine(sandbox, Path.GetFileName(source));
        File.Copy(source, copyPath);
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        start.ArgumentList.Add("--child");
        start.ArgumentList.Add(copyPath);
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Cannot start artifact smoke process");
        child.WaitForExit();
        Environment.ExitCode = child.ExitCode;
    }
    finally { Directory.Delete(sandbox, recursive: true); }
    return;
}
if (args.Length != 2 || args[0] != "--child")
    throw new ArgumentException("Pass the built plugin DLL");
var path = Path.GetFullPath(args[1]);
var temp = Path.GetDirectoryName(path)!;
var plugin = Assembly.LoadFrom(path);
int passed = 0;
void Check(bool condition, string label)
{
    if (!condition) throw new Exception("FAILED: " + label);
    Console.WriteLine("PASS: " + label);
    passed++;
}

Check(plugin.GetName().Version == new Version(1, 0, 0, 0), "fork assembly version");
Check(plugin.GetCustomAttribute<AssemblyProductAttribute>()?.Product.Contains("AttemptD") == true &&
      plugin.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company == "AttemptD (fork)", "AttemptD assembly branding");
var embedded = plugin.GetManifestResourceNames();
Check(!embedded.Any(n => n.StartsWith("costura.emby.") || n.StartsWith("costura.mediabrowser.")),
    "no bundled Emby host assemblies");
Check(embedded.Any(n => n.Contains("chineseconverter")) && embedded.Any(n => n.Contains("strmassistant.localization")),
    "converter and localization included");
Check(embedded.Any(n => n.Contains("zh.") || n.Contains("zh/")) &&
      embedded.Any(n => n.Contains("zh-hant.") || n.Contains("zh-hant/")), "both Chinese satellites included");
var utility = plugin.GetType("StrmAssistant.Common.LanguageUtility", throwOnError: true);
var convert = utility.GetMethod("ConvertTraditionalToSimplified");
Check((string)convert.Invoke(null, new object[] { "臺灣電影" }) == "台湾电影", "traditional Chinese converter");
var localization = Assembly.Load("StrmAssistant.Localization");
var resourceType = localization.GetType("StrmAssistant.Properties.Resources", throwOnError: true);
var resources = (ResourceManager)resourceType.GetProperty("ResourceManager").GetValue(null);
var key = "AboutOptions_EditorTitle_About";
var en = resources.GetString(key, CultureInfo.GetCultureInfo("en-US"));
var zh = resources.GetString(key, CultureInfo.GetCultureInfo("zh-CN"));
var hant = resources.GetString(key, CultureInfo.GetCultureInfo("zh-Hant"));
Console.WriteLine($"Localized values: {en} / {zh} / {hant}");
Check(en == "About", "English resource");
Check(zh == "关于", "Simplified Chinese resource");
Check(hant == "關於", "Traditional Chinese resource");
// Emby uses localization attributes based on the resource type rather than plugin's static property.
var typeManager = new ResourceManager(resourceType);
Check(typeManager.GetString(key, CultureInfo.GetCultureInfo("zh-CN")) == zh,
    "standard ResourceManager lookup for host UI attributes");
Check(resources.GetString("PluginOptions_EditorTitle_Strm_Assistant", CultureInfo.GetCultureInfo("en-US")) == "Strm Assistant · AttemptD" &&
      resources.GetString("PluginOptions_EditorTitle_Strm_Assistant", CultureInfo.GetCultureInfo("zh-CN")) == "神医助手 · AttemptD" &&
      resources.GetString("PluginOptions_EditorTitle_Strm_Assistant", CultureInfo.GetCultureInfo("zh-Hant")) == "神醫助手 · AttemptD",
      "AttemptD menu branding in three languages");
Check(plugin.GetTypes().Any(t => t.FullName == "StrmAssistant.Plugin"), "plugin type resolves against SDK");
Check(Directory.GetFiles(temp, "*", SearchOption.AllDirectories).Length == 1, "single DLL distribution");
Console.WriteLine($"{passed} checks passed.");
