using System;
using Newtonsoft.Json;

namespace NzbDrone.Core.Indexers.DdlApi
{
    public class DdlApiRelease
    {
        public string Id { get; set; }
        public string Title { get; set; }

        [JsonProperty("imdb_id")]
        public string ImdbId { get; set; }

        [JsonProperty("size_bytes")]
        public long? SizeBytes { get; set; }

        [JsonProperty("published_at")]
        public DateTime? PublishedAt { get; set; }
    }
}
