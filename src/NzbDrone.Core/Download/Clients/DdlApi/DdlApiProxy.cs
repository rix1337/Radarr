using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;

namespace NzbDrone.Core.Download.Clients.DdlApi
{
    public interface IDdlApiProxy
    {
        DdlApiInfo GetInfo(DdlApiConnection connection);
        DdlApiHealth GetHealth(DdlApiConnection connection);
        DdlApiCategories GetCategories(DdlApiConnection connection);
        DdlApiDownload AddDownload(DdlApiConnection connection, string releaseId, string category);
        List<DdlApiDownload> GetDownloads(DdlApiConnection connection, string category);
        void RemoveDownload(DdlApiConnection connection, string downloadId, bool deleteData);
    }

    public class DdlApiProxy : IDdlApiProxy
    {
        public const string ApiName = "ddl";
        public const int SupportedApiMajorVersion = 1;

        private const int DownloadsPageSize = 1000;
        private const int MaxDownloadsPages = 20;

        // Creating a download resolves the release's links first
        private static readonly TimeSpan AddDownloadTimeout = TimeSpan.FromSeconds(150);

        private readonly IHttpClient _httpClient;
        private readonly Logger _logger;

        public DdlApiProxy(IHttpClient httpClient, Logger logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public DdlApiInfo GetInfo(DdlApiConnection connection)
        {
            return Execute<DdlApiInfo>(BuildRequest(connection, string.Empty).Build());
        }

        public DdlApiHealth GetHealth(DdlApiConnection connection)
        {
            return Execute<DdlApiHealth>(BuildRequest(connection, "health").Build());
        }

        public DdlApiCategories GetCategories(DdlApiConnection connection)
        {
            return Execute<DdlApiCategories>(BuildRequest(connection, "categories").Build());
        }

        public DdlApiDownload AddDownload(DdlApiConnection connection, string releaseId, string category)
        {
            var request = BuildRequest(connection, "downloads").Post().Build();

            request.Headers.ContentType = "application/json";
            request.RequestTimeout = AddDownloadTimeout;
            request.SetContent(new Dictionary<string, string>
            {
                { "release_id", releaseId },
                { "download_category", category }
            }.ToJson());

            var download = Execute<DdlApiDownloadResponse>(request)?.Download;

            if (download == null)
            {
                throw new DdlApiException(HttpStatusCode.OK, DdlApiException.InvalidResponseCode, "DDL API server did not return the download");
            }

            return download;
        }

        public List<DdlApiDownload> GetDownloads(DdlApiConnection connection, string category)
        {
            var downloads = new List<DdlApiDownload>();
            var downloadIds = new HashSet<string>();
            var offset = 0;

            for (var page = 0; page < MaxDownloadsPages; page++)
            {
                var requestBuilder = BuildRequest(connection, "downloads")
                    .AddQueryParam("offset", offset)
                    .AddQueryParam("limit", DownloadsPageSize);

                if (category.IsNotNullOrWhiteSpace())
                {
                    requestBuilder.AddQueryParam("category", category);
                }

                var list = Execute<DdlApiDownloadList>(requestBuilder.Build());
                var items = list?.Items;

                if (items == null)
                {
                    throw new DdlApiException(HttpStatusCode.OK, DdlApiException.InvalidResponseCode, "DDL API server returned a download list without items");
                }

                // The list may be partial or empty while the server cannot reach its downloader
                if (list.DownloaderConnected == false)
                {
                    throw new DdlApiException(HttpStatusCode.ServiceUnavailable, DdlApiException.DownloaderUnavailableCode, "DDL API server cannot reach its downloader");
                }

                // Downloads can move between pages while they are read
                downloads.AddRange(items.Where(d => d.Id.IsNullOrWhiteSpace() || downloadIds.Add(d.Id)));
                offset += items.Count;

                if (items.Count == 0 || offset >= list.Total)
                {
                    return downloads;
                }
            }

            _logger.Warn("DDL API server returned more than {0} downloads, only the first {0} are shown", MaxDownloadsPages * DownloadsPageSize);

            return downloads;
        }

        public void RemoveDownload(DdlApiConnection connection, string downloadId, bool deleteData)
        {
            var request = BuildRequest(connection, "downloads/" + Uri.EscapeDataString(downloadId))
                .AddQueryParam("delete_data", deleteData ? "true" : "false")
                .Build();

            request.Method = HttpMethod.Delete;

            try
            {
                EnsureSuccess(Send(request));
            }
            catch (DdlApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound && ex.Code == DdlApiException.DownloadNotFoundCode)
            {
                _logger.Debug("DDL API download {0} was already removed", downloadId);
            }
        }

        public static HttpRequestBuilder BuildRequest(DdlApiConnection connection, string resource)
        {
            var requestBuilder = new HttpRequestBuilder(connection.ApiUrl)
                .Resource(resource)
                .Accept(HttpAccept.Json)
                .SetHeader("X-Api-Key", connection.ApiKey ?? string.Empty);

            requestBuilder.SuppressHttpError = true;
            requestBuilder.LogResponseContent = true;

            return requestBuilder;
        }

        public static string GetServerName(DdlApiInfo info)
        {
            var name = info?.Server?.Name;

            return name.IsNotNullOrWhiteSpace() ? name : "The DDL API server";
        }

        public static bool IsSupportedApiVersion(string apiVersion)
        {
            if (apiVersion.IsNullOrWhiteSpace())
            {
                return false;
            }

            var major = apiVersion.Split('.')[0];

            return int.TryParse(major, out var value) && value == SupportedApiMajorVersion;
        }

        public static bool IsTransportError(Exception ex)
        {
            return ex is WebException or HttpRequestException or TaskCanceledException or IOException ||
                   (ex is HttpException httpException && (int)httpException.Response.StatusCode >= 500);
        }

        public static void EnsureSuccess(HttpResponse response)
        {
            if ((int)response.StatusCode is >= 200 and < 300)
            {
                return;
            }

            string code = null;
            string message = null;

            if (response.Content.IsNotNullOrWhiteSpace() && Json.TryDeserialize<DdlApiErrorResponse>(response.Content, out var error))
            {
                code = error?.Error?.Code;
                message = error?.Error?.Message;
            }

            throw new DdlApiException(response.StatusCode,
                code ?? "http_" + (int)response.StatusCode,
                message ?? $"DDL API server responded with HTTP {(int)response.StatusCode}");
        }

        private T Execute<T>(HttpRequest request)
            where T : new()
        {
            var response = Send(request);

            EnsureSuccess(response);

            try
            {
                return Json.Deserialize<T>(response.Content);
            }
            catch (JsonException ex)
            {
                throw new DdlApiException(response.StatusCode, DdlApiException.InvalidResponseCode, "DDL API server returned a response that could not be read: " + ex.Message);
            }
        }

        private HttpResponse Send(HttpRequest request)
        {
            try
            {
                return _httpClient.Execute(request);
            }
            catch (Exception ex) when (IsTransportError(ex))
            {
                throw new DdlApiException(HttpStatusCode.ServiceUnavailable, DdlApiException.UnreachableCode, "DDL API server is unreachable: " + ex.Message);
            }
        }
    }
}
