using Newtonsoft.Json;

namespace NzbDrone.Core.Download.Clients.DdlApi
{
    public class DdlApiInfo
    {
        public string Api { get; set; }

        [JsonProperty("api_version")]
        public string ApiVersion { get; set; }

        public DdlApiServer Server { get; set; }
        public DdlApiCapabilities Capabilities { get; set; }
    }
}
