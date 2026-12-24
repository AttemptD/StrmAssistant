using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace StrmAssistant.Options.Store
{
    /// <summary>
    /// Retain existing community split settings. If a user has only used the Lite
    /// layout, seed absent split files once without touching their original JSON.
    /// </summary>
    internal static class LiteOptionsMigration
    {
        private static readonly string[] Sections =
        {
            nameof(MediaInfoExtractOptions),
            nameof(MetadataEnhanceOptions),
            nameof(IntroSkipOptions),
            nameof(ExperienceEnhanceOptions)
        };

        internal static int SeedMissingSplitFiles(string configDirectory, string pluginName, Action<string> log)
        {
            var source = Path.Combine(configDirectory, pluginName + ".json");
            if (!File.Exists(source)) return 0;
            int count = 0;
            try
            {
                using var input = File.OpenRead(source);
                using var document = JsonDocument.Parse(input, new JsonDocumentOptions { MaxDepth = 128 });
                if (document.RootElement.ValueKind != JsonValueKind.Object) return 0;
                foreach (var section in Sections)
                {
                    var destination = Path.Combine(configDirectory, pluginName + "_" + section + ".json");
                    if (File.Exists(destination)) continue;
                    var value = document.RootElement.EnumerateObject().FirstOrDefault(p =>
                        string.Equals(p.Name, section, StringComparison.OrdinalIgnoreCase)).Value;
                    if (value.ValueKind != JsonValueKind.Object) continue;
                    var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(temp, value.GetRawText());
                        // Never overwrite an existing full community configuration.
                        File.Move(temp, destination, false);
                        count++;
                        log?.Invoke("Migrated missing Lite option section: " + section);
                    }
                    catch (Exception e)
                    {
                        log?.Invoke("Cannot migrate Lite option section " + section + ": " + e.GetType().Name);
                    }
                    finally
                    {
                        try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                    }
                }
            }
            catch (Exception e)
            {
                log?.Invoke("Cannot read Lite settings for migration: " + e.GetType().Name);
            }
            return count;
        }
    }
}
