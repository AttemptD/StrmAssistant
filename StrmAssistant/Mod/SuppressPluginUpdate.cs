using HarmonyLib;
using MediaBrowser.Model.Updates;
using MediaBrowser.Model.Logging;
using System.Threading;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using static StrmAssistant.Mod.PatchManager;

namespace StrmAssistant.Mod
{
    public class SuppressPluginUpdate : PatchBase<SuppressPluginUpdate>
    {
        private static MethodInfo _getAvailablePluginUpdates;

        public SuppressPluginUpdate()
        {
            Initialize();

            var suppressPluginUpdates = Plugin.Instance.ExperienceEnhanceStore.GetOptions().SuppressPluginUpdates;

            if (!string.IsNullOrWhiteSpace(suppressPluginUpdates))
            {
                Patch();
            }
        }

        protected override void OnInitialize()
        {
            var embyServerImplementationsAssembly = Assembly.Load("Emby.Server.Implementations");
            var installationManager =
                embyServerImplementationsAssembly.GetType("Emby.Server.Implementations.Updates.InstallationManager");
            _getAvailablePluginUpdates = installationManager.GetMethod("GetAvailablePluginUpdates",
                BindingFlags.Instance | BindingFlags.Public, null,
                new[] { typeof(Version), typeof(LogSeverity), typeof(CancellationToken) }, null);
        }
        protected override void Prepare(bool apply)
        {
            PatchUnpatch(PatchTracker, apply, _getAvailablePluginUpdates,
                postfix: nameof(GetAvailablePluginUpdatesPostfix));
        }

        [HarmonyPostfix]
        private static async Task<PackageVersionInfo[]> GetAvailablePluginUpdatesPostfix(Task<PackageVersionInfo[]> __result)
        {
            if (__result == null) return Array.Empty<PackageVersionInfo>();
            var result = await __result.ConfigureAwait(false);
            if (result is null) return Array.Empty<PackageVersionInfo>();

            var suppressPluginUpdates = new HashSet<string>(
                Plugin.Instance.ExperienceEnhanceStore.GetOptions().SuppressPluginUpdates
                    .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.Trim()), StringComparer.OrdinalIgnoreCase);

            result = result.Where(p =>
                    !suppressPluginUpdates.Contains(p.name) &&
                    !suppressPluginUpdates.Contains(Path.GetFileNameWithoutExtension(p.targetFilename)))
                .ToArray();

            return result;
        }
    }
}
