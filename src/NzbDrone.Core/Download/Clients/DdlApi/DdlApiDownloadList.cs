using System.Collections.Generic;
using Newtonsoft.Json;

namespace NzbDrone.Core.Download.Clients.DdlApi
{
    public class DdlApiDownloadList
    {
        public List<DdlApiDownload> Items { get; set; }
        public int Total { get; set; }

        [JsonProperty("downloader_connected")]
        public bool? DownloaderConnected { get; set; }
    }
}
