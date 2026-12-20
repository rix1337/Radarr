using System;
using NzbDrone.Common.Extensions;

namespace NzbDrone.Core.Download.Clients.DdlApi
{
    public class DdlApiConnection
    {
        public const string DefaultApiPath = "/api/v1";

        public DdlApiConnection(string baseUrl, string apiPath, string apiKey)
        {
            ApiUrl = baseUrl?.TrimEnd('/') + (apiPath.IsNullOrWhiteSpace() ? string.Empty : "/" + apiPath.Trim().Trim('/'));
            ApiKey = apiKey;
        }

        public string ApiUrl { get; }
        public string ApiKey { get; }

        // Release and download IDs are only valid on the server that issued them
        public bool IsSameServer(string apiUrl)
        {
            return Uri.TryCreate(ApiUrl, UriKind.Absolute, out var own) &&
                   Uri.TryCreate(apiUrl?.TrimEnd('/'), UriKind.Absolute, out var other) &&
                   Uri.Compare(own, other, UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
        }
    }
}
