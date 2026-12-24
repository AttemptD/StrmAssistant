using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using StrmAssistant.Common.Optical;
using StrmAssistant.Web.Api;
using System.Linq;

namespace StrmAssistant.Web.Service
{
    public sealed class OpticalTitlesService : BaseApiService
    {
        private readonly ILibraryManager _library;
        public OpticalTitlesService(ILibraryManager library) { _library=library; }
        public OpticalDiscInfo Get(GetOpticalTitles request)
        {
            // Never perform probing from a public API request. Require a real authenticated user's library access.
            var user=GetUserForRequest(null);
            if(user==null||string.IsNullOrWhiteSpace(request.Id))throw new ResourceNotFoundException("Optical catalog unavailable.");
            var item=_library.GetItemById(request.Id);
            if(!(item is Video)||!OpticalMediaInfoApi.IsIso(item.Path,item.Container)||!item.IsVisible(user)||
                !_library.GetItemList(new InternalItemsQuery {User=user,ItemIds=new[]{item.InternalId}}).Any(i=>i.InternalId==item.InternalId))
                throw new ResourceNotFoundException("Optical catalog unavailable.");
            return Plugin.MediaInfoApi.ReadOpticalDiscInfo(item)??throw new ResourceNotFoundException("Optical catalog unavailable.");
        }
    }
}
