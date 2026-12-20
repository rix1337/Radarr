using Newtonsoft.Json;

namespace NzbDrone.Core.Download.Clients.DdlApi
{
    public class DdlApiSearchCategory
    {
        public int Id { get; set; }
        public string Name { get; set; }

        [JsonProperty("base_id")]
        public int BaseId { get; set; }

        public DdlApiCategorySearch Search { get; set; }
    }
}
