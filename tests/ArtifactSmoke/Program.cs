using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Resources;

if (args.Length != 1) throw new ArgumentException("Pass the built plugin DLL");
var source = Path.GetFullPath(args[0]);
var temp = Path.Combine(Path.GetTempPath(), "strmassistant-artifact-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
    var path = Path.Combine(temp, Path.GetFileName(source));
    File.Copy(source, path);
    var plugin = Assembly.LoadFrom(path);
    int passed = 0;
    void Check(bool condition, string label)
    {
        if (!condition) throw new Exception("FAILED: " + label);
        Console.WriteLine("PASS: " + label);
        passed++;
    }

    Check(plugin.GetName().Version == new Version(2, 1, 0, 0), "fork assembly version");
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
    Check(plugin.GetTypes().Any(t => t.FullName == "StrmAssistant.Plugin"), "plugin type resolves against SDK");
    Check(Directory.GetFiles(temp, "*", SearchOption.AllDirectories).Length == 1, "single DLL distribution");
    Console.WriteLine($"{passed} checks passed.");
}
finally { Directory.Delete(temp, recursive: true); }
