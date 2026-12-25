using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using StrmAssistant.Common;

namespace StrmAssistant.Web.Api
{
    [Route("/StrmAssistant/MediaInfo/TaskStatus", "GET")]
    [Authenticated(Roles = "Admin")]
    public sealed class GetMediaInfoTaskStatus : IReturn<MediaInfoTaskStatus> { }
}
