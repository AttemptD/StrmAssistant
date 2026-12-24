using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using StrmAssistant.Common.Optical;

namespace StrmAssistant.Web.Api
{
    [Route("/StrmAssistant/Items/{Id}/OpticalTitles", "GET")]
    [Authenticated]
    public sealed class GetOpticalTitles : IReturn<OpticalDiscInfo>
    {
        [ApiMember(Name="Id",Description="Accessible Emby item ID",IsRequired=true,DataType="string",ParameterType="path")]
        public string Id { get; set; }
    }
}
