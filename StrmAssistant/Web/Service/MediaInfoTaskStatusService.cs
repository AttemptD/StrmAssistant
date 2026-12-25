using MediaBrowser.Controller.Api;
using StrmAssistant.Common;
using StrmAssistant.ScheduledTask;
using StrmAssistant.Web.Api;

namespace StrmAssistant.Web.Service
{
    public sealed class MediaInfoTaskStatusService : BaseApiService
    {
        public MediaInfoTaskStatus Get(GetMediaInfoTaskStatus request) => ExtractMediaInfoTask.GetStatus();
    }
}
