using HarmonyLib;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Library;
using MediaBrowser.Model.Data;
using System.Threading;
using StrmAssistant.Common;
using System.Linq;
using System.Reflection;
using static StrmAssistant.Mod.PatchManager;

namespace StrmAssistant.Mod
{
    public class EnforceLibraryOrder : PatchBase<EnforceLibraryOrder>
    {
        private static MethodInfo _getUserViews;

        public EnforceLibraryOrder()
        {
            Initialize();

            if (Plugin.Instance.ExperienceEnhanceStore.GetOptions().UIFunctionOptions.EnforceLibraryOrder)
            {
                Patch();
            }
        }

        protected override void OnInitialize()
        {
            var embyServerImplementationsAssembly = Assembly.Load("Emby.Server.Implementations");
            var userViewManager =
                embyServerImplementationsAssembly.GetType("Emby.Server.Implementations.Library.UserViewManager");
            _getUserViews = userViewManager.GetMethod("GetUserViews", BindingFlags.Instance | BindingFlags.Public,
                null, new[] { typeof(UserViewQuery), typeof(User), typeof(Folder[]),
                    typeof(IDataContext), typeof(CancellationToken) }, null);
        }

        protected override void Prepare(bool apply)
        {
            PatchUnpatch(PatchTracker, apply, _getUserViews, nameof(GetUserViewsPrefix));
        }

        [HarmonyPrefix]
        private static bool GetUserViewsPrefix(User user)
        {
            if (user?.Configuration != null && LibraryApi.AdminOrderedViews?.Length > 0)
                user.Configuration.OrderedViews = LibraryApi.AdminOrderedViews;

            return true;
        }
    }
}
