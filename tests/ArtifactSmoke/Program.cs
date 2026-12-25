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
Check(!embedded.Any(n => n.StartsWith("costura.emby.") || n.StartsWith("costura.mediabrowser.") || n.StartsWith("costura.sqlitepcl")),
    "no bundled Emby host assemblies");
Check(!embedded.Any(n => n.Contains("chineseconverter")) && embedded.Any(n => n.Contains("strmassistant.localization")) &&
      embedded.Contains("StrmAssistant.OpenCC.TSCharacters.txt") && embedded.Contains("StrmAssistant.OpenCC.TSPhrases.txt"),
    "OpenCC dictionaries and localization included; Microsoft converter excluded");
Check(embedded.Any(n => n.Contains("zh.") || n.Contains("zh/")) &&
      embedded.Any(n => n.Contains("zh-hant.") || n.Contains("zh-hant/")), "both Chinese satellites included");
var utility = plugin.GetType("StrmAssistant.Common.LanguageUtility", throwOnError: true);
var convert = utility.GetMethod("ConvertTraditionalToSimplified");
Check((string)convert.Invoke(null, new object[] { "臺灣電影" }) == "台湾电影", "traditional Chinese converter");
Check((string)convert.Invoke(null, new object[] { "一目瞭然，電影與電視。ABC🙂" }) == "一目了然，电影与电视。ABC🙂" &&
    (string)convert.Invoke(null, new object[] { "" }) == "" && convert.Invoke(null, new object[] { null }) == null,
    "phrase-aware conversion preserves punctuation, non-Chinese and null/empty input");
Check(System.Linq.ParallelEnumerable.All(System.Linq.ParallelEnumerable.AsParallel(Enumerable.Range(0, 100)),
    _ => (string)convert.Invoke(null,new object[]{"繁體中文"}) == "繁体中文"), "concurrent dictionary conversion");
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
// Emby GenericEdit resolves localization attributes through public static getters.
// Check the entire neutral resource set, not only ResourceManager lookups.
var neutralKeys = resources.GetResourceSet(CultureInfo.InvariantCulture, true, false)!
    .Cast<System.Collections.DictionaryEntry>().Select(e => (string)e.Key).ToArray();
var missingGetters = neutralKeys.Where(k => resourceType.GetProperty(k, BindingFlags.Public | BindingFlags.Static)?.PropertyType != typeof(string)).ToArray();
Check(resourceType.IsPublic && missingGetters.Length == 0,
    "all neutral resources have public static string getters: " + string.Join(", ", missingGetters));
var cultureProperty = resourceType.GetProperty("Culture")!;
try
{
    foreach (var cultureName in new[] { "en-US", "zh-CN", "zh-Hant" })
    {
        var cultureInfo = CultureInfo.GetCultureInfo(cultureName);
        cultureProperty.SetValue(null, cultureInfo);
        Check(neutralKeys.All(k => resourceType.GetProperty(k, BindingFlags.Public | BindingFlags.Static)!.GetValue(null) is string val && !string.IsNullOrWhiteSpace(val) && val == resources.GetString(k, cultureInfo)),
            "all resource getters resolve for " + cultureName);
    }
}
finally { cultureProperty.SetValue(null, null); }

// Emby uses localization attributes based on the resource type rather than plugin's static property.
var typeManager = new ResourceManager(resourceType);
Check(typeManager.GetString(key, CultureInfo.GetCultureInfo("zh-CN")) == zh,
    "standard ResourceManager lookup for host UI attributes");
Check(resources.GetString("PluginOptions_EditorTitle_Strm_Assistant", CultureInfo.GetCultureInfo("en-US")) == "Strm Assistant Community · AttemptD" &&
      resources.GetString("PluginOptions_EditorTitle_Strm_Assistant", CultureInfo.GetCultureInfo("zh-CN")) == "神医助手社区版 · AttemptD" &&
      resources.GetString("PluginOptions_EditorTitle_Strm_Assistant", CultureInfo.GetCultureInfo("zh-Hant")) == "神醫助手社區版 · AttemptD",
      "AttemptD menu branding in three languages");
Check(plugin.GetTypes().Any(t => t.FullName == "StrmAssistant.Plugin"), "plugin type resolves against SDK");
Check(Directory.GetFiles(temp, "*", SearchOption.AllDirectories).Length == 1, "single DLL distribution");
Check(embedded.Any(n => n.Contains("0harmony")) && embedded.Any(n => n.Contains("tinypinyin"))
      && !embedded.Any(n => n.Contains("libsimple.so")),
    "community managed extensions included; unvalidated native tokenizer excluded");
Check(!(bool)plugin.GetType("StrmAssistant.Mod.EnhanceChineseSearch", true).GetMethod("IsSupportedHost").Invoke(null, null),
    "unvalidated FTS modifications are disabled");
Check(embedded.Any(n => n.Contains("discutils.udf")) && embedded.Any(n => n.Contains("discutils.iso9660")) &&
      embedded.Any(n => n.Contains("discutils.core")) && embedded.Any(n => n.Contains("discutils.streams")), "managed optical filesystem readers embedded in single DLL");
var pluginType = plugin.GetType("StrmAssistant.Plugin", true);
Check(pluginType.GetInterfaces().Any(i => i.Name == "IHasUIPages") &&
      plugin.GetType("StrmAssistant.Options.View.MainPageController", true).GetInterfaces().Any(i => i.Name == "IHasTabbedUIPages"),
      "original tabbed community settings controllers");
var migrationDir = Path.Combine(Path.GetTempPath(), "strmassistant-migration-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(migrationDir);
try
{
    var root = Path.Combine(migrationDir, "Strm Assistant.json");
    string liteJson = "{\"MediaInfoExtractOptions\":{\"PersistMediaInfoMode\":\"Default\"},\"IntroSkipOptions\":{\"MaxIntroDurationSeconds\":151}}";
    File.WriteAllText(root, liteJson);
    var existing = Path.Combine(migrationDir, "Strm Assistant_IntroSkipOptions.json");
    File.WriteAllText(existing, "{\"MaxIntroDurationSeconds\":200}");
    var migrate = plugin.GetType("StrmAssistant.Options.Store.LiteOptionsMigration", true)
        .GetMethod("SeedMissingSplitFiles", BindingFlags.Static | BindingFlags.NonPublic);
    var seeded = (int)migrate.Invoke(null, new object[]{migrationDir, "Strm Assistant", null});
    Check(seeded == 1 && File.ReadAllText(root) == liteJson &&
          File.ReadAllText(existing).Contains("200") &&
          File.ReadAllText(Path.Combine(migrationDir,"Strm Assistant_MediaInfoExtractOptions.json")).Contains("Default"),
          "Lite migration seeds missing split files without overwriting original community settings");
    Check((int)migrate.Invoke(null, new object[]{migrationDir, "Strm Assistant", null}) == 0,
          "migration is idempotent");
}
finally { Directory.Delete(migrationDir, true); }
Console.WriteLine($"{passed} checks passed.");
