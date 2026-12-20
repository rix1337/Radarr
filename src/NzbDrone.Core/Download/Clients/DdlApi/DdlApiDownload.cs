using Newtonsoft.Json;

namespace NzbDrone.Core.Download.Clients.DdlApi
{
    public class DdlApiDownload
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Category { get; set; }
        public string State { get; set; }
        public DdlApiProgress Progress { get; set; }

        [JsonProperty("interaction_required")]
        public bool InteractionRequired { get; set; }

        public DdlApiInteraction Interaction { get; set; }

        [JsonProperty("import_ready")]
        public bool ImportReady { get; set; }

        [JsonProperty("output_path")]
        public string OutputPath { get; set; }

        public DdlApiError Error { get; set; }
    }
}
