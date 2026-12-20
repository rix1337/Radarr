using Newtonsoft.Json;

namespace NzbDrone.Core.Download.Clients.DdlApi
{
    public class DdlApiProgress
    {
        [JsonProperty("total_bytes")]
        public long? TotalBytes { get; set; }

        [JsonProperty("downloaded_bytes")]
        public long? DownloadedBytes { get; set; }

        [JsonProperty("eta_seconds")]
        public long? EtaSeconds { get; set; }
    }
}
