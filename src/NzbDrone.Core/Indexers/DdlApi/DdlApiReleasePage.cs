using System.Collections.Generic;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Indexers.DdlApi
{
    // A page can hold fewer releases than requested and still have more after it
    public class DdlApiReleasePage : List<ReleaseInfo>
    {
        public bool HasMore { get; set; }
    }
}
