using System.Collections.Generic;

namespace NzbDrone.Core.Download.Clients.DdlApi
{
    public class DdlApiCategories
    {
        public List<DdlApiSearchCategory> Search { get; set; }
        public List<string> Download { get; set; }
    }
}
