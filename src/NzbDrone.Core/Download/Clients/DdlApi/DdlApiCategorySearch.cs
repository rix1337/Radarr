using Newtonsoft.Json;

namespace NzbDrone.Core.Download.Clients.DdlApi
{
    public class DdlApiCategorySearch
    {
        [JsonProperty("imdb_id")]
        public bool ImdbId { get; set; }

        public bool Available { get; set; }
    }
}
