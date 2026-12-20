using System.Net;
using NzbDrone.Common.Exceptions;

namespace NzbDrone.Core.Download.Clients.DdlApi
{
    public class DdlApiException : NzbDroneException
    {
        public const string UnreachableCode = "server_unreachable";
        public const string InvalidResponseCode = "invalid_response";
        public const string DownloaderUnavailableCode = "downloader_unavailable";
        public const string DownloadNotFoundCode = "download_not_found";

        public DdlApiException(HttpStatusCode statusCode, string code, string message)
            : base(message)
        {
            StatusCode = statusCode;
            Code = code;
        }

        public HttpStatusCode StatusCode { get; }
        public string Code { get; }

        public bool IsTransient => Code == UnreachableCode ||
                                   (int)StatusCode >= 500 ||
                                   StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout;
    }
}
