using System.Collections.Generic;
using Newtonsoft.Json;

namespace NzbDrone.Core.Indexers.DdlApi
{
    public class DdlApiReleaseList
    {
        public List<DdlApiRelease> Items { get; set; }

        [JsonProperty("has_more")]
        public bool HasMore { get; set; }

        public bool? Complete { get; set; }
    }
}
