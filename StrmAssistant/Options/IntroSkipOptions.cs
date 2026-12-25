using Emby.Media.Common.Extensions;
using Emby.Web.GenericEdit;
using Emby.Web.GenericEdit.Common;
using Emby.Web.GenericEdit.Elements;
using Emby.Web.GenericEdit.Elements.List;
using Emby.Web.GenericEdit.Validation;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Attributes;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.LocalizationAttributes;
using StrmAssistant.Common;
using StrmAssistant.Common.OfflineMarkers;
using StrmAssistant.Properties;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;

namespace StrmAssistant.Options
{
    public class IntroSkipOptions : EditableOptionsBase
    {
        [DisplayNameL("PluginOptions_IntroSkipOptions_Intro_Credits_Detection", typeof(Resources))]
        public override string EditorTitle => Resources.PluginOptions_IntroSkipOptions_Intro_Credits_Detection;
        
        [DisplayNameL("OfflineMarkers_Enable", typeof(Resources))]
        [DescriptionL("OfflineMarkers_Enable_Description", typeof(Resources))]
        public bool EnableOfflineMarkers { get; set; } = false;

        [DisplayNameL("OfflineMarkers_Preview", typeof(Resources))]
        [DescriptionL("OfflineMarkers_Preview_Description", typeof(Resources))]
        [VisibleCondition(nameof(EnableOfflineMarkers), SimpleCondition.IsTrue)]
        public bool OfflinePreviewOnly { get; set; } = true;

        [DisplayNameL("OfflineMarkers_Scope", typeof(Resources))]
        [DescriptionL("OfflineMarkers_Scope_Description", typeof(Resources))]
        [EditMultilSelect]
        [SelectItemsSource(nameof(LibraryList))]
        [VisibleCondition(nameof(EnableOfflineMarkers), SimpleCondition.IsTrue)]
        public string OfflineLibraryScope { get; set; } = string.Empty;

        [VisibleCondition(nameof(EnableOfflineMarkers), SimpleCondition.IsTrue)]
        public StatusItem OfflineTaskState { get; set; } = new StatusItem();
        [VisibleCondition(nameof(EnableOfflineMarkers), SimpleCondition.IsTrue)]
        public StatusItem OfflineTaskProgress { get; set; } = new StatusItem();
        [VisibleCondition(nameof(EnableOfflineMarkers), SimpleCondition.IsTrue)]
        public StatusItem OfflineTaskPhase { get; set; } = new StatusItem();
        [VisibleCondition(nameof(EnableOfflineMarkers), SimpleCondition.IsTrue)]
        public StatusItem OfflineTaskUpdated { get; set; } = new StatusItem();
        [VisibleCondition(nameof(EnableOfflineMarkers), SimpleCondition.IsTrue)]
        public StatusItem OfflineTaskResults { get; set; } = new StatusItem();
        [VisibleCondition(nameof(EnableOfflineMarkers), SimpleCondition.IsTrue)]
        public StatusItem OfflineTaskProblems { get; set; } = new StatusItem();
        [VisibleCondition(nameof(EnableOfflineMarkers), SimpleCondition.IsTrue)]
        public StatusItem OfflineTaskCache { get; set; } = new StatusItem();
        [VisibleCondition(nameof(EnableOfflineMarkers), SimpleCondition.IsTrue)]
        public ButtonItem RefreshOfflineStatistics { get; set; } = new ButtonItem { Icon = IconNames.refresh, Data1 = "RefreshOfflineStatistics" };

        internal void ClearOfflineStatistics()
        {
            OfflineTaskState = new StatusItem(); OfflineTaskProgress = new StatusItem(); OfflineTaskPhase = new StatusItem(); OfflineTaskUpdated = new StatusItem(); OfflineTaskResults = new StatusItem(); OfflineTaskProblems = new StatusItem(); OfflineTaskCache = new StatusItem();
            RefreshOfflineStatistics = new ButtonItem { Icon = IconNames.refresh, Data1 = "RefreshOfflineStatistics" };
        }
        internal void UpdateOfflineStatistics()
        {
            var value = OfflineMarkerStatusStore.Get();
            string state = value == null ? Resources.QueueStatus_NotRun : value.State == "running" ? Resources.QueueStatus_Running :
                value.State == "cancelled" ? Resources.QueueStatus_Cancelled : value.State == "interrupted" ? Resources.QueueStatus_Interrupted :
                value.State == "completed" ? Resources.QueueStatus_Completed : Resources.OfflineMarkers_Failed;
            if (value != null) state += " · " + (value.Preview ? Resources.OfflineMarkers_Preview : Resources.OfflineMarkers_Write);
            OfflineTaskState = new StatusItem { Caption = Resources.OfflineMarkers_Stats, StatusText = state,
                Status = value?.State == "running" ? ItemStatus.InProgress : value?.State == "completed" ? ItemStatus.Succeeded : value == null ? ItemStatus.None : ItemStatus.Warning };
            OfflineTaskProgress = new StatusItem { Caption = Resources.OfflineMarkers_Progress, StatusText = value == null ? "" :
                $"{value.Percent:F3}% · {value.Inspected}/{value.Total} · {value.Fingerprinted}" };
            var phase = value?.Phase switch
            {
                "prepare" => Resources.OfflineMarkers_Phase_Prepare,
                "resolve" => Resources.OfflineMarkers_Phase_Resolve,
                "head" => Resources.OfflineMarkers_Phase_Head,
                "tail" => Resources.OfflineMarkers_Phase_Tail,
                "cache" => Resources.OfflineMarkers_Cache,
                "probe_done" => Resources.OfflineMarkers_Phase_ProbeDone,
                "compare" => Resources.OfflineMarkers_Phase_Compare,
                "preview" => Resources.OfflineMarkers_Preview,
                "write" => Resources.OfflineMarkers_Write,
                "skip" => Resources.OfflineMarkers_Phase_Skip,
                "finished" => Resources.QueueStatus_Completed,
                _ => ""
            };
            if (value?.CurrentItemId.HasValue == true) phase += " · ID " + value.CurrentItemId.Value;
            if (value?.StepTotal > 0) phase += $" · {value.StepCurrent}/{value.StepTotal}" + (value.Phase == "head" || value.Phase == "tail" ? "s" : "");
            if (value?.StepElapsedSeconds > 0) phase += $" · {Resources.OfflineMarkers_Elapsed} {value.StepElapsedSeconds}s";
            OfflineTaskPhase = new StatusItem { Caption = Resources.OfflineMarkers_Phase, StatusText = phase };
            OfflineTaskUpdated = new StatusItem { Caption = Resources.OfflineMarkers_Updated, StatusText = value?.UpdatedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz") ?? "" };
            OfflineTaskResults = new StatusItem { Caption = Resources.OfflineMarkers_Results, StatusText = value == null ? "" :
                $"{value.Processed}/{value.Total} · {value.Intros}/{value.Credits}" };
            OfflineTaskProblems = new StatusItem { Caption = Resources.OfflineMarkers_Problems, StatusText = value == null ? "" :
                $"{value.Uncertain}/{value.Skipped}/{value.Failed}", Status = value?.Failed > 0 ? ItemStatus.Warning : ItemStatus.None };
            OfflineTaskCache = new StatusItem { Caption = Resources.OfflineMarkers_Cache, StatusText = value == null ? "" : value.Reused.ToString() };
            RefreshOfflineStatistics = new ButtonItem { Caption = Resources.QueueStatus_Refresh, Icon = IconNames.refresh, Data1 = "RefreshOfflineStatistics" };
        }

        [DisplayNameL("IntroSkipOptions_UnlockIntroSkip_Built_in_Intro_Skip_Enhanced", typeof(Resources))]
        [DescriptionL("IntroSkipOptions_UnlockIntroSkip_Unlock_Strm_support_for_built_in_intro_skip_detection", typeof(Resources))]
        [Required]
        public bool UnlockIntroSkip { get; set; } = false;

        [DisplayNameL("IntroSkipOptions_IntroDetectionFingerprintMinutes_Intro_Detection_Fingerprint_Minutes", typeof(Resources))]
        [DescriptionL("IntroSkipOptions_IntroDetectionFingerprintMinutes_It_must_be_between_2_and_20__Default_is_10_", typeof(Resources))]
        [MinValue(2), MaxValue(20)]
        [Required]
        [VisibleCondition(nameof(UnlockIntroSkip), SimpleCondition.IsTrue)]
        public int IntroDetectionFingerprintMinutes { get; set; } = 10;

        [Browsable(false)]
        public List<EditorSelectOption> MarkerEnabledLibraryList { get; set; } = new List<EditorSelectOption>();

        [DisplayNameL("IntroSkipOptions_MarkerEnabledLibraryScope_Library_Scope", typeof(Resources))]
        [DescriptionL("IntroSkipOptions_MarkerEnabledLibraryScope_Intro_detection_enabled_library_scope__Blank_includes_all_", typeof(Resources))]
        [EditMultilSelect]
        [SelectItemsSource(nameof(MarkerEnabledLibraryList))]
        [VisibleCondition(nameof(UnlockIntroSkip), SimpleCondition.IsTrue)]
        [EnabledCondition(nameof(IsModSupported),SimpleCondition.IsTrue)]
        public string MarkerEnabledLibraryScope { get; set; } = string.Empty;

        [DisplayNameL("IntroSkipOptions_BlacklistShows_Optional_Blacklist_Shows", typeof(Resources))]
        [DescriptionL("IntroSkipOptions_BlacklistShows_List_of_Series_Id_or_Season_Id_separated_by_comma_or_semicolon__Default_is_EMPTY", typeof(Resources))]
        [VisibleCondition(nameof(UnlockIntroSkip), SimpleCondition.IsTrue)]
        [EnabledCondition(nameof(IsModSupported),SimpleCondition.IsTrue)]
        public string FingerprintBlacklistShows { get; set; } = string.Empty;

        [VisibleCondition(nameof(UnlockIntroSkip), SimpleCondition.IsTrue)]
        public GenericItemList FingerprintBlacklistShowsResult { get; set; } = new GenericItemList();

        [VisibleCondition(nameof(UnlockIntroSkip), SimpleCondition.IsTrue)]
        public SpacerItem FingerprintBlacklistShowsResultSeparator { get; set; } = new SpacerItem(SpacerSize.Medium);

        [DisplayNameL("PluginOptions_EnableIntroSkip_Enable_Intro_Skip__Experimental_", typeof(Resources))]
        [DescriptionL("PluginOptions_EnableIntroSkip_Enable_intro_skip_and_credits_skip_for_episodes__Default_is_False_", typeof(Resources))]
        public bool EnableIntroSkip { get; set; } = false;

        [DisplayNameL("IntroSkipOptions_MaxIntroDurationSeconds", typeof(Resources))]
        [MinValue(10), MaxValue(600)]
        [Required]
        [VisibleCondition(nameof(EnableIntroSkip), SimpleCondition.IsTrue)]
        public int MaxIntroDurationSeconds { get; set; } = 150;

        [DisplayNameL("IntroSkipOptions_MaxCreditsDurationSeconds", typeof(Resources))]
        [MinValue(10), MaxValue(600)]
        [Required]
        [VisibleCondition(nameof(EnableIntroSkip), SimpleCondition.IsTrue)]
        public int MaxCreditsDurationSeconds { get; set; } = 360;

        [DisplayNameL("IntroSkipOptions_MinOpeningPlotDurationSeconds", typeof(Resources))]
        [MinValue(30), MaxValue(120)]
        [Required]
        [VisibleCondition(nameof(EnableIntroSkip), SimpleCondition.IsTrue)]
        public int MinOpeningPlotDurationSeconds { get; set; } = 60;

        [Browsable(false)]
        public List<EditorSelectOption> LibraryList { get; set; } = new List<EditorSelectOption>();

        [DisplayNameL("IntroSkipOptions_LibraryScope_Library_Scope", typeof(Resources))]
        [DescriptionL("IntroSkipOptions_LibraryScope_TV_shows_library_scope_to_detect__Blank_includes_all_", typeof(Resources))]
        [EditMultilSelect]
        [SelectItemsSource(nameof(LibraryList))]
        [VisibleCondition(nameof(EnableIntroSkip), SimpleCondition.IsTrue)]
        public string LibraryScope { get; set; } = string.Empty;

        [Browsable(false)]
        public List<EditorSelectOption> UserList { get; set; } = new List<EditorSelectOption>();

        [DisplayNameL("IntroSkipOptions_UserScope_User_Scope", typeof(Resources))]
        [DescriptionL("IntroSkipOptions_UserScope_Users_allowed_to_detect__Blank_includes_all", typeof(Resources))]
        [EditMultilSelect]
        [SelectItemsSource(nameof(UserList))]
        [VisibleCondition(nameof(EnableIntroSkip), SimpleCondition.IsTrue)]
        public string UserScope { get; set; } = string.Empty;

        [DisplayNameL("IntroSkipOptions_ClientScope_Client_Scope", typeof(Resources))]
        [DescriptionL("IntroSkipOptions_ClientScope_Allowed_clients__Default_is_Emby_Infuse_SenPlayer", typeof(Resources))]
        [Required]
        [VisibleCondition(nameof(EnableIntroSkip), SimpleCondition.IsTrue)]
        public string ClientScope { get; set; } = "Emby,Infuse,SenPlayer";

        public enum IntroSkipPreference
        {
            [DescriptionL("IntroSkipControl_ResetAndOverwrite_ResetAndOverwrite", typeof(Resources))]
            ResetAndOverwrite,
            [DescriptionL("IntroSkipPreference_NoDetectionButReset_NoDetectionButReset", typeof(Resources))]
            NoDetectionButReset
        }

        [Browsable(false)]
        public List<EditorSelectOption> IntroSkipPreferenceList { get; set; } = new List<EditorSelectOption>();

        [DisplayNameL("IntroSkipOptions_IntroSkipPreferences_IntroSkip_Preferences", typeof(Resources))]
        [EditMultilSelect]
        [SelectItemsSource(nameof(IntroSkipPreferenceList))]
        [VisibleCondition(nameof(EnableIntroSkip), SimpleCondition.IsTrue)]
        public string IntroSkipPreferences { get; set; } = string.Empty;

        [VisibleCondition(nameof(EnableIntroSkip), SimpleCondition.IsTrue)]
        public ButtonItem ClearIntroButton =>
            new ButtonItem(
                Resources.ClearChapterMarkersTask_Description_Clears_behavior_based_intro_and_credits_markers)
            {
                Icon = IconNames.clear_all, Data1 = "ClearIntroCreditsMarkers",
                ConfirmationPrompt = Resources.AreYouSureToContinue
            };

        [VisibleCondition(nameof(EnableIntroSkip), SimpleCondition.IsTrue)]
        public GenericItemList ClearIntroResult { get; set; } = new GenericItemList();

        [VisibleCondition(nameof(EnableIntroSkip), SimpleCondition.IsTrue)]
        public SpacerItem ClearIntroResultSeparator { get; set; } = new SpacerItem(SpacerSize.Small);

        [Browsable(false)]
        public bool IsModSupported => RuntimeInformation.ProcessArchitecture == Architecture.X64;

        protected override void Validate(ValidationContext context)
        {
            if (MarkerEnabledLibraryList.All(o => o.Value == "-1") &&
                MarkerEnabledLibraryScope.Contains("-1"))
            {
                context.AddValidationError(Resources.InvalidMarkerEnabledLibraryScope);
            }

            ValidateShowIds(context, FingerprintBlacklistShows, Resources.InvalidShowSeasonIds);
        }

        public void ValidateShowIds(ValidationContext context, string showIds, string errorMessage)
        {
            if (!string.IsNullOrWhiteSpace(showIds))
            {
                var ids = showIds.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(id => id.Trim())
                    .ToArray();

                var allInvalidIds = new List<string>();

                var invalidIds = ids.Where(id => !long.TryParse(id, out _));
                allInvalidIds.AddRange(invalidIds);

                var validIds = ids.Where(id => long.TryParse(id, out _)).Select(long.Parse).ToArray();
                var items = Plugin.LibraryApi.GetItemsByIds(validIds);

                var missingItems = validIds.Where(id => items.All(item => item.InternalId != id));
                allInvalidIds.AddRange(missingItems.Select(id => id.ToString()));

                var invalidItemTypes = items.Where(i => !(i is Season || i is Series))
                    .Select(i => i.InternalId.ToString());
                allInvalidIds.AddRange(invalidItemTypes);

                if (allInvalidIds.Any())
                {
                    context.AddValidationError(string.Format(errorMessage, string.Join(", ", allInvalidIds)));
                }
            }
        }

        public void Initialize(ILibraryManager libraryManager)
        {
            LibraryList.Clear();
            UserList.Clear();
            MarkerEnabledLibraryList.Clear();

            MarkerEnabledLibraryList.Add(new EditorSelectOption
            {
                Value = "-1",
                Name = Resources.Favorites,
                IsEnabled = true
            });

            var libraries = libraryManager.GetVirtualFolders();

            foreach (var item in libraries)
            {
                var selectOption = new EditorSelectOption
                {
                    Value = item.ItemId,
                    Name = item.Name,
                    IsEnabled = true,
                };

                if (item.CollectionType == CollectionType.TvShows.ToString() || item.CollectionType is null)
                {
                    LibraryList.Add(selectOption);

                    if (item.LibraryOptions.EnableMarkerDetection)
                    {
                        MarkerEnabledLibraryList.Add(selectOption);
                    }
                }
            }

            var allUsers = LibraryApi.AllUsers;

            foreach (var user in allUsers)
            {
                var selectOption = new EditorSelectOption
                {
                    Value = user.Key.InternalId.ToString(),
                    Name = (user.Value ? "\ud83d\udc51" : "\ud83d\udc64") + user.Key.Name,
                    IsEnabled = true,
                };

                UserList.Add(selectOption);
            }

            IntroSkipPreferenceList.Clear();

            foreach (Enum item in Enum.GetValues(typeof(IntroSkipPreference)))
            {
                var selectPreference = new EditorSelectOption
                {
                    Value = item.ToString(),
                    Name = EnumExtensions.GetDescription(item),
                    IsEnabled = true,
                };

                IntroSkipPreferenceList.Add(selectPreference);
            }
        }
    }
}
