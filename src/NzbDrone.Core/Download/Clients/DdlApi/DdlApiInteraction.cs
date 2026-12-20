using Newtonsoft.Json;

namespace NzbDrone.Core.Download.Clients.DdlApi
{
    public class DdlApiInteraction
    {
        public string Type { get; set; }
        public string Url { get; set; }

        [JsonProperty("automatic_solving")]
        public string AutomaticSolving { get; set; }
    }
}
