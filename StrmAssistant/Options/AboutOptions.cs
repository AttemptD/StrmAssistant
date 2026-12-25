using Emby.Web.GenericEdit;
using Emby.Web.GenericEdit.Elements;
using Emby.Web.GenericEdit.Elements.List;
using MediaBrowser.Model.LocalizationAttributes;
using StrmAssistant.Properties;
using System.ComponentModel;
using System.Reflection;
using StrmAssistant.Mod;
using System.Linq;

namespace StrmAssistant.Options
{
    public class AboutOptions : EditableOptionsBase
    {
        [DisplayNameL("AboutOptions_EditorTitle_About", typeof(Resources))]
        public override string EditorTitle => Resources.AboutOptions_EditorTitle_About;

        public GenericItemList VersionInfoList { get; set; } = new GenericItemList();

        [Browsable(false)]
        public string DefaultUICulture { get; set; } = "zh-CN";

        [Browsable(false)]
        public bool DebugMode { get; set; } = false;

        [Browsable(false)]
        public string GitHubToken { get; set; } = string.Empty;

        [Browsable(false)]
        public string GitHubProxy { get; set; } = string.Empty;
        
        private static string GetVersionHash()
        {
            var assembly = Assembly.GetExecutingAssembly();
            var informationalVersion = assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

            var fullVersion = assembly.GetName().Version?.ToString();

            if (informationalVersion != null)
            {
                var parts = informationalVersion.Split('+');
                var shortCommitHash = parts.Length > 1 && parts[1].Length >= 7 ? parts[1].Substring(0, 7) : "n/a";
                var displayVersion = string.IsNullOrWhiteSpace(parts[0]) ? fullVersion : parts[0];
                return $"{displayVersion}+{shortCommitHash}";
            }

            return fullVersion;
        }

        public void Initialize()
        {
            VersionInfoList.Clear();

            VersionInfoList.Add(
                new GenericListItem
                {
                    PrimaryText = $"AttemptD Community v{GetVersionHash()} | Emby 4.10.3.0",
                    Icon = IconNames.info,
                    IconMode = ItemListIconMode.SmallRegular
                });

            VersionInfoList.Add(
                new GenericListItem
                {
                    PrimaryText = $"{Resources.Repo_Link}: AttemptD/StrmAssistant",
                    Icon = IconNames.code,
                    IconMode = ItemListIconMode.SmallRegular,
                    HyperLink = "https://github.com/AttemptD/StrmAssistant",
                });

            VersionInfoList.Add(
                new GenericListItem
                {
                    PrimaryText = "Upstream: sjtuross/StrmAssistant",
                    Icon = IconNames.code,
                    IconMode = ItemListIconMode.SmallRegular,
                    HyperLink = "https://github.com/sjtuross/StrmAssistant"
                });

            if (!Plugin.Instance.IsModSupported)
            {
                VersionInfoList.Add(new GenericListItem
                {
                    PrimaryText = "Harmony extensions: unavailable on this architecture (core features remain available)",
                    Icon = IconNames.info,
                    IconMode = ItemListIconMode.SmallRegular
                });
            }
            else
            {
                foreach (var tracker in PatchManager.PatchTrackerList.Where(p => !p.IsSupported || p.FallbackPatchApproach != p.DefaultPatchApproach))
                {
                    VersionInfoList.Add(new GenericListItem
                    {
                        PrimaryText = $"{tracker.PatchType.Name}: unavailable / fallback ({tracker.FailureDetail ?? tracker.FallbackPatchApproach.ToString()})",
                        Icon = IconNames.info,
                        IconMode = ItemListIconMode.SmallRegular
                    });
                }
            }

            VersionInfoList.Add(
                new GenericListItem
                {
                    PrimaryText = $"{Resources.Wiki_Link} (upstream)",
                    Icon = IconNames.menu_book,
                    IconMode = ItemListIconMode.SmallRegular,
                    HyperLink = "https://github.com/sjtuross/StrmAssistant/wiki",
                });
        }
    }
}
