using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FluentValidation.Results;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Localization;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.RemotePathMappings;
using NzbDrone.Core.Validation;

namespace NzbDrone.Core.Download.Clients.DdlApi
{
    public class DdlApi : DownloadClientBase<DdlApiDownloadClientSettings>
    {
        public const string ReleasePathSegment = "/releases/";

        private static readonly TimeSpan UnavailableWarningInterval = TimeSpan.FromMinutes(15);
        private static readonly TimeSpan RemovedDownloadLifetime = TimeSpan.FromHours(1);
        private static readonly object QueueLock = new();

        private readonly IDdlApiProxy _proxy;

        // Last known queue, shown while the server is unavailable
        private readonly ICached<List<DdlApiDownload>> _lastQueueCache;

        // When a download was removed, so a poll that started earlier can't bring it back
        private readonly ICached<DateTime> _removedDownloadCache;
        private readonly ICached<DateTime> _unavailableWarningCache;

        public DdlApi(IDdlApiProxy proxy,
                      ICacheManager cacheManager,
                      IConfigService configService,
                      IDiskProvider diskProvider,
                      IRemotePathMappingService remotePathMappingService,
                      Logger logger,
                      ILocalizationService localizationService)
            : base(configService, diskProvider, remotePathMappingService, logger, localizationService)
        {
            _proxy = proxy;
            _lastQueueCache = cacheManager.GetCache<List<DdlApiDownload>>(GetType(), "lastQueues");
            _removedDownloadCache = cacheManager.GetCache<DateTime>(GetType(), "removedDownloads");
            _unavailableWarningCache = cacheManager.GetCache<DateTime>(GetType(), "unavailableWarnings");
        }

        public override string Name => "DDL API";

        public override DownloadProtocol Protocol => DownloadProtocol.DirectDownload;

        private string QueueKey => $"{Definition?.Id}|{Connection.ApiUrl}|{Settings.MovieCategory}";

        // Download IDs are only unique per server, so the ID Radarr tracks includes the client
        private string DownloadIdPrefix => $"{Definition?.Id}:";

        private DdlApiConnection Connection => GetConnection(Settings);

        public static DdlApiConnection GetConnection(DdlApiDownloadClientSettings settings)
        {
            return new DdlApiConnection(HttpRequestBuilder.BuildBaseUrl(settings.UseSsl, settings.Host, settings.Port, settings.UrlBase), settings.ApiPath, settings.ApiKey);
        }

        private static string GetReleaseApiUrl(string downloadUrl)
        {
            var index = downloadUrl.LastIndexOf(ReleasePathSegment, StringComparison.Ordinal);

            return index < 0 ? null : downloadUrl[..index];
        }

        public static bool TryGetReleaseId(string downloadUrl, out string releaseId)
        {
            releaseId = null;

            if (downloadUrl.IsNullOrWhiteSpace() || !Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri))
            {
                return false;
            }

            var path = uri.AbsolutePath;
            var index = path.LastIndexOf(ReleasePathSegment, StringComparison.Ordinal);

            if (index < 0 || uri.Query.IsNotNullOrWhiteSpace())
            {
                return false;
            }

            var id = Uri.UnescapeDataString(path[(index + ReleasePathSegment.Length)..]);

            if (id.IsNullOrWhiteSpace() || id.Contains('/'))
            {
                return false;
            }

            releaseId = id;

            return true;
        }

        public override Task<string> Download(RemoteMovie remoteMovie, IIndexer indexer)
        {
            var release = remoteMovie.Release;

            if ((indexer != null && indexer is not Indexers.DdlApi.DdlApi) || !TryGetReleaseId(release.DownloadUrl, out var releaseId))
            {
                throw new DownloadClientException("DDL API only accepts releases from a DDL API indexer");
            }

            // Release IDs are only valid on the server that returned them
            if (!Connection.IsSameServer(GetReleaseApiUrl(release.DownloadUrl)))
            {
                throw new DownloadClientException("{0} is from the DDL API server at {1}, but this client uses {2}. Set the indexer's download client to a DDL API client for that server.", release.Title, GetReleaseApiUrl(release.DownloadUrl), Connection.ApiUrl);
            }

            try
            {
                var download = _proxy.AddDownload(Connection, releaseId, Settings.MovieCategory);

                if (download.Id.IsNullOrWhiteSpace())
                {
                    throw new DownloadClientException("DDL API server did not return a download for {0}", release.Title);
                }

                if (IsAwaitingInteraction(download))
                {
                    _logger.Info("DDL API server needs a CAPTCHA to be solved for {0}: {1}", release.Title, GetInteractionUrl(download.Interaction?.Url));
                }

                return Task.FromResult(DownloadIdPrefix + download.Id);
            }
            catch (DdlApiException ex)
            {
                throw MapException(ex, release);
            }
        }

        public override IEnumerable<DownloadClientItem> GetItems()
        {
            var queueKey = QueueKey;
            List<DdlApiDownload> downloads;

            try
            {
                var polledAt = DateTime.UtcNow;
                downloads = _proxy.GetDownloads(Connection, Settings.MovieCategory);

                lock (QueueLock)
                {
                    downloads = downloads.Where(d => !WasRemovedSince(d.Id, polledAt)).ToList();
                    _lastQueueCache.Set(queueKey, downloads);
                }

                _unavailableWarningCache.Remove(queueKey);
            }
            catch (DdlApiException ex) when (ex.IsTransient)
            {
                lock (QueueLock)
                {
                    downloads = _lastQueueCache.Find(queueKey);
                }

                // Without a queue the tracked downloads are treated as missing, so only keep going with a last known queue
                if (downloads == null)
                {
                    throw MapException(ex, null);
                }

                LogUnavailable(queueKey, ex);

                // Only shown until the server answers again, nothing is imported or failed based on it
                return downloads.Where(d => d.Id.IsNotNullOrWhiteSpace()).Select(d => ToLastKnownItem(ToDownloadClientItem(d))).ToList();
            }
            catch (DdlApiException ex)
            {
                throw MapException(ex, null);
            }

            return downloads.Where(d => d.Id.IsNotNullOrWhiteSpace()).Select(ToDownloadClientItem).ToList();
        }

        public override void RemoveItem(DownloadClientItem item, bool deleteData)
        {
            // The server owns its files, its output path may be shared with other downloads
            try
            {
                var downloadId = item.DownloadId.StartsWith(DownloadIdPrefix, StringComparison.Ordinal) ? item.DownloadId[DownloadIdPrefix.Length..] : item.DownloadId;

                _proxy.RemoveDownload(Connection, downloadId, deleteData);
                ForgetDownload(downloadId);
            }
            catch (DdlApiException ex)
            {
                throw MapException(ex, null);
            }
        }

        private void ForgetDownload(string downloadId)
        {
            // A removed download must not come back from the last known queue during an outage
            lock (QueueLock)
            {
                var queueKey = QueueKey;
                var lastQueue = _lastQueueCache.Find(queueKey);

                if (lastQueue != null)
                {
                    _lastQueueCache.Set(queueKey, lastQueue.Where(d => d.Id != downloadId).ToList());
                }

                _removedDownloadCache.Set(QueueKey + downloadId, DateTime.UtcNow, RemovedDownloadLifetime);
            }
        }

        private bool WasRemovedSince(string downloadId, DateTime polledAt)
        {
            var removedAt = _removedDownloadCache.Find(QueueKey + downloadId);

            return removedAt != default && removedAt >= polledAt;
        }

        public override DownloadClientInfo GetStatus()
        {
            return new DownloadClientInfo
            {
                IsLocalhost = Settings.Host == "127.0.0.1" || Settings.Host == "localhost"
            };
        }

        protected override void Test(List<ValidationFailure> failures)
        {
            failures.AddIfNotNull(TestConnection(out var info));

            if (failures.HasErrors())
            {
                return;
            }

            failures.AddIfNotNull(TestCategory(info));
        }

        private ValidationFailure TestConnection(out DdlApiInfo info)
        {
            info = null;

            try
            {
                info = _proxy.GetInfo(Connection);

                if (info?.Api != DdlApiProxy.ApiName)
                {
                    return ApiNotFoundFailure();
                }

                var serverName = DdlApiProxy.GetServerName(info);

                if (!DdlApiProxy.IsSupportedApiVersion(info.ApiVersion))
                {
                    return new NzbDroneValidationFailure(string.Empty, _localizationService.GetLocalizedString("DownloadClientDdlApiValidationUnsupportedVersion", new Dictionary<string, object> { { "version", info.ApiVersion ?? "unknown" } }))
                    {
                        DetailedDescription = _localizationService.GetLocalizedString("DownloadClientDdlApiValidationUnsupportedVersionDetail", new Dictionary<string, object> { { "requiredVersion", $"{DdlApiProxy.SupportedApiMajorVersion}.x" }, { "serverName", serverName } })
                    };
                }

                if (info.Capabilities?.Downloads?.Create != true)
                {
                    return new NzbDroneValidationFailure(string.Empty, _localizationService.GetLocalizedString("DownloadClientDdlApiValidationDownloadsNotSupported", new Dictionary<string, object> { { "serverName", serverName } }));
                }

                var health = _proxy.GetHealth(Connection);

                if (health?.Status == "unavailable")
                {
                    _logger.Warn("{0} cannot download right now. Downloads start once it is available again.", serverName);
                }
            }
            catch (DdlApiException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new NzbDroneValidationFailure("ApiKey", _localizationService.GetLocalizedString("DownloadClientValidationApiKeyIncorrect"));
            }
            catch (DdlApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                return ApiNotFoundFailure();
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Unable to connect to DDL API server");

                return new NzbDroneValidationFailure("Host", _localizationService.GetLocalizedString("DownloadClientValidationUnableToConnect", new Dictionary<string, object> { { "clientName", Name } }))
                {
                    DetailedDescription = ex.Message
                };
            }

            return null;
        }

        private ValidationFailure TestCategory(DdlApiInfo info)
        {
            DdlApiCategories categories;

            try
            {
                categories = _proxy.GetCategories(Connection);
            }
            catch (DdlApiException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new NzbDroneValidationFailure("ApiKey", _localizationService.GetLocalizedString("DownloadClientValidationApiKeyIncorrect"));
            }
            catch (DdlApiException ex) when (ex.IsTransient)
            {
                _logger.Debug(ex, "Unable to read DDL API categories");

                return null;
            }

            if (categories?.Download != null && !categories.Download.Contains(Settings.MovieCategory))
            {
                return new NzbDroneValidationFailure("MovieCategory", _localizationService.GetLocalizedString("DownloadClientValidationCategoryMissing"))
                {
                    DetailedDescription = _localizationService.GetLocalizedString("DownloadClientValidationCategoryMissingDetail", new Dictionary<string, object> { { "clientName", DdlApiProxy.GetServerName(info) } })
                };
            }

            return null;
        }

        private NzbDroneValidationFailure ApiNotFoundFailure()
        {
            return new NzbDroneValidationFailure(string.Empty, _localizationService.GetLocalizedString("DownloadClientDdlApiValidationApiNotFound"))
            {
                DetailedDescription = _localizationService.GetLocalizedString("DownloadClientDdlApiValidationApiNotFoundDetail")
            };
        }

        private DownloadClientItem ToDownloadClientItem(DdlApiDownload download)
        {
            var total = download.Progress?.TotalBytes ?? 0;
            var downloaded = download.Progress?.DownloadedBytes ?? 0;

            var item = new DownloadClientItem
            {
                DownloadClientInfo = DownloadClientItemClientInfo.FromDownloadClient(this, false),
                DownloadId = DownloadIdPrefix + download.Id,
                Title = download.Title,
                Category = download.Category,
                TotalSize = total,
                RemainingSize = Math.Max(total - downloaded, 0),
                RemainingTime = download.Progress?.EtaSeconds is long eta ? TimeSpan.FromSeconds(eta) : null,
                CanMoveFiles = true,
                CanBeRemoved = true
            };

            if (IsAwaitingInteraction(download))
            {
                item.Status = DownloadItemStatus.Warning;
                item.Message = GetInteractionMessage(download.Interaction);

                return item;
            }

            switch (download.State)
            {
                case "queued":
                    item.Status = DownloadItemStatus.Queued;
                    break;
                case "downloading":
                    item.Status = DownloadItemStatus.Downloading;
                    break;
                case "extracting":
                    item.Status = DownloadItemStatus.Downloading;
                    item.Message = "Extracting";
                    break;
                case "paused":
                    item.Status = DownloadItemStatus.Paused;
                    break;
                case "failed":
                    item.Status = DownloadItemStatus.Failed;
                    item.Message = download.Error?.Message ?? "DDL API server reported the download as failed";
                    break;
                case "completed" when download.ImportReady && download.OutputPath.IsNotNullOrWhiteSpace():
                    item.Status = DownloadItemStatus.Completed;
                    item.RemainingSize = 0;
                    item.RemainingTime = TimeSpan.Zero;
                    break;
                case "completed":
                    item.Status = DownloadItemStatus.Warning;
                    item.Message = "DDL API server reports the download as completed but not ready for import";
                    break;
                default:
                    item.Status = DownloadItemStatus.Queued;
                    item.Message = $"DDL API state: {download.State}";
                    break;
            }

            if (download.OutputPath.IsNotNullOrWhiteSpace())
            {
                item.OutputPath = _remotePathMappingService.RemapRemoteToLocal(Settings.Host, new OsPath(download.OutputPath));
            }

            return item;
        }

        private static bool IsAwaitingInteraction(DdlApiDownload download)
        {
            return download.InteractionRequired || download.State == "awaiting_interaction";
        }

        private string GetInteractionMessage(DdlApiInteraction interaction)
        {
            var url = GetInteractionUrl(interaction?.Url);
            var type = interaction?.Type;

            var message = type == "captcha" || type.IsNullOrWhiteSpace()
                ? "Waiting for a CAPTCHA to be solved on the DDL API server"
                : $"Waiting for user action on the DDL API server ({type})";

            if (interaction?.AutomaticSolving == "active")
            {
                message += " (automatic solving is in progress)";
            }

            return url.IsNotNullOrWhiteSpace() ? $"{message}: {url}" : message;
        }

        private string GetInteractionUrl(string url)
        {
            if (url.IsNullOrWhiteSpace() || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return url;
            }

            var serverUrl = new Uri(new Uri(Connection.ApiUrl).GetLeftPart(UriPartial.Authority));

            return new Uri(serverUrl, new Uri(url, UriKind.Relative)).AbsoluteUri;
        }

        private static DownloadClientItem ToLastKnownItem(DownloadClientItem item)
        {
            // A finished or failed download is handled once the server confirms it
            if (item.Status is DownloadItemStatus.Completed or DownloadItemStatus.Failed)
            {
                item.Message = item.Status == DownloadItemStatus.Failed
                    ? $"DDL API server is unavailable, last known state: failed ({item.Message})"
                    : "DDL API server is unavailable, last known state: completed";
                item.Status = DownloadItemStatus.Warning;
            }

            return item;
        }

        private void LogUnavailable(string queueKey, DdlApiException ex)
        {
            var now = DateTime.UtcNow;
            var lastWarning = _unavailableWarningCache.Find(queueKey);

            if (now - lastWarning >= UnavailableWarningInterval)
            {
                _unavailableWarningCache.Set(queueKey, now);
                _logger.Warn("DDL API server is temporarily unavailable, showing its last known queue: {0}", ex.Message);
            }
            else
            {
                _logger.Debug("DDL API server is temporarily unavailable, showing its last known queue: {0}", ex.Message);
            }
        }

        private Exception MapException(DdlApiException ex, ReleaseInfo release)
        {
            if (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new DownloadClientAuthenticationException("DDL API server rejected the API key: {0}", ex.Message);
            }

            if (ex.IsTransient)
            {
                return new DownloadClientUnavailableException("DDL API server is unavailable: {0}", ex.Message);
            }

            if (ex.StatusCode == HttpStatusCode.NotFound && release != null && ex.Code == "release_not_found")
            {
                return new ReleaseUnavailableException(release, "DDL API server does not know this release: {0}", ex.Message);
            }

            return new DownloadClientException("DDL API request failed ({0}): {1}", ex.Code, ex.Message);
        }
    }
}
