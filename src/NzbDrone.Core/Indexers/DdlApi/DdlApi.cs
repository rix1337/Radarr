using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web;
using FluentValidation.Results;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Http;
using NzbDrone.Core.Annotations;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients.DdlApi;
using NzbDrone.Core.Indexers.Exceptions;
using NzbDrone.Core.Localization;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.ThingiProvider;
using NzbDrone.Core.Validation;

namespace NzbDrone.Core.Indexers.DdlApi
{
    public class DdlApi : HttpIndexerBase<DdlApiIndexerSettings>
    {
        private readonly IDdlApiProxy _proxy;
        private readonly IDownloadClientRepository _downloadClientRepository;
        private readonly ILocalizationService _localizationService;

        public DdlApi(IDdlApiProxy proxy,
                      IDownloadClientRepository downloadClientRepository,
                      IHttpClient httpClient,
                      IIndexerStatusService indexerStatusService,
                      IConfigService configService,
                      IParsingService parsingService,
                      Logger logger,
                      ILocalizationService localizationService)
            : base(httpClient, indexerStatusService, configService, parsingService, logger)
        {
            _proxy = proxy;
            _downloadClientRepository = downloadClientRepository;
            _localizationService = localizationService;
        }

        public override string Name => "DDL API";
        public override DownloadProtocol Protocol => DownloadProtocol.DirectDownload;
        public override bool SupportsRss => true;
        public override bool SupportsSearch => true;
        public override int PageSize => 100;

        private DdlApiConnection Connection => new(Settings.BaseUrl, Settings.ApiPath, Settings.ApiKey);

        public override IEnumerable<ProviderDefinition> DefaultDefinitions
        {
            get
            {
                yield return GetDefinition("Quasarr", new DdlApiIndexerSettings { BaseUrl = "http://localhost:8080" });
            }
        }

        private IndexerDefinition GetDefinition(string name, DdlApiIndexerSettings settings)
        {
            return new IndexerDefinition
            {
                EnableRss = false,
                EnableAutomaticSearch = false,
                EnableInteractiveSearch = false,
                Name = name,
                Implementation = GetType().Name,
                Settings = settings,
                Protocol = DownloadProtocol.DirectDownload,
                SupportsRss = SupportsRss,
                SupportsSearch = SupportsSearch
            };
        }

        public override IIndexerRequestGenerator GetRequestGenerator()
        {
            return new DdlApiRequestGenerator
            {
                Settings = Settings,
                PageSize = PageSize
            };
        }

        public override IParseIndexerResponse GetParser()
        {
            return new DdlApiParser(Settings);
        }

        public override object RequestAction(string action, IDictionary<string, string> query)
        {
            if (action == "ddlApiCategories")
            {
                var options = new List<FieldSelectOption<int>>();

                try
                {
                    if (Settings.BaseUrl.IsNotNullOrWhiteSpace() && Settings.ApiKey.IsNotNullOrWhiteSpace())
                    {
                        var categories = _proxy.GetCategories(Connection);

                        options.AddRange((categories?.Search ?? new List<DdlApiSearchCategory>())
                            .Where(c => c.BaseId == DdlApiIndexerSettings.MovieCategory && c.Search?.ImdbId == true)
                            .Select((c, i) => new FieldSelectOption<int>
                            {
                                Value = c.Id,
                                Name = $"{c.Name} ({c.Id})",
                                Order = i
                            }));
                    }
                }
                catch (Exception ex)
                {
                    _logger.Debug(ex, "Unable to load DDL API categories");
                }

                if (options.Empty())
                {
                    options.Add(new FieldSelectOption<int> { Value = DdlApiIndexerSettings.MovieCategory, Name = $"Movies ({DdlApiIndexerSettings.MovieCategory})" });
                }

                return new { options };
            }

            return base.RequestAction(action, query);
        }

        protected override async Task<IList<ReleaseInfo>> FetchPage(IndexerRequest request, IParseIndexerResponse parser)
        {
            IndexerResponse response;

            try
            {
                response = await FetchIndexerResponse(request);
            }
            catch (Exception ex) when (DdlApiProxy.IsTransportError(ex) && IsFirstPage(request))
            {
                // Don't mark the indexer as failed while the server is temporarily unavailable.
                // A later page fails the fetch instead, so RSS sync doesn't skip the releases it didn't see.
                _logger.Warn("DDL API server is unavailable, no releases this time: {0}", ex.Message);

                return new DdlApiReleasePage();
            }

            try
            {
                // Kept as a page, it tells whether there are more releases
                return parser.ParseResponse(response);
            }
            catch (Exception ex)
            {
                ex.WithData(response.HttpResponse, 128 * 1024);
                _logger.Trace("Unexpected Response content ({0} bytes): {1}", response.HttpResponse.ResponseData.Length, response.HttpResponse.Content);
                throw;
            }
        }

        protected override bool IsFullPage(IList<ReleaseInfo> page)
        {
            return page is DdlApiReleasePage releasePage ? releasePage.HasMore : base.IsFullPage(page);
        }

        public static bool IsFirstPage(IndexerRequest request)
        {
            return HttpUtility.ParseQueryString(request.HttpRequest.Url.Query ?? string.Empty)["offset"] is null or "0";
        }

        protected override async Task Test(List<ValidationFailure> failures)
        {
            failures.AddIfNotNull(TestServer());
            failures.AddIfNotNull(TestDownloadClient());

            if (failures.HasErrors())
            {
                return;
            }

            await base.Test(failures);
        }

        protected override async Task<ValidationFailure> TestConnection()
        {
            // Unlike the base test no recent releases is fine, TestServer already checked the server and its categories
            var request = GetRequestGenerator().GetRecentRequests().GetAllTiers().FirstOrDefault()?.FirstOrDefault();

            if (request == null)
            {
                return new ValidationFailure(string.Empty, _localizationService.GetLocalizedString("IndexerValidationNoRssFeedQueryAvailable"));
            }

            try
            {
                await FetchPage(request, GetParser());
            }
            catch (ApiKeyException ex)
            {
                _logger.Warn("DDL API server rejected the API key: " + ex.Message);

                return new ValidationFailure("ApiKey", _localizationService.GetLocalizedString("IndexerValidationInvalidApiKey"));
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Unable to connect to indexer");

                return new ValidationFailure(string.Empty, _localizationService.GetLocalizedString("IndexerValidationUnableToConnect", new Dictionary<string, object> { { "exceptionMessage", ex.Message } }));
            }

            return null;
        }

        private ValidationFailure TestServer()
        {
            try
            {
                var info = _proxy.GetInfo(Connection);

                if (info?.Api != DdlApiProxy.ApiName)
                {
                    return ApiNotFoundFailure();
                }

                var serverName = DdlApiProxy.GetServerName(info);

                if (!DdlApiProxy.IsSupportedApiVersion(info.ApiVersion))
                {
                    return new NzbDroneValidationFailure(string.Empty, _localizationService.GetLocalizedString("IndexerDdlApiValidationUnsupportedVersion", new Dictionary<string, object> { { "version", info.ApiVersion ?? "unknown" } }))
                    {
                        DetailedDescription = _localizationService.GetLocalizedString("IndexerDdlApiValidationUnsupportedVersionDetail", new Dictionary<string, object> { { "requiredVersion", $"{DdlApiProxy.SupportedApiMajorVersion}.x" }, { "serverName", serverName } })
                    };
                }

                var categories = _proxy.GetCategories(Connection)?.Search ?? new List<DdlApiSearchCategory>();

                foreach (var categoryId in Settings.Categories.Distinct())
                {
                    var category = categories.FirstOrDefault(c => c.Id == categoryId);
                    var tokens = new Dictionary<string, object> { { "serverName", serverName }, { "category", categoryId } };

                    if (category == null)
                    {
                        return new NzbDroneValidationFailure("Categories", _localizationService.GetLocalizedString("IndexerDdlApiValidationCategoryMissing", tokens));
                    }

                    if (category.Search?.ImdbId != true)
                    {
                        return new NzbDroneValidationFailure("Categories", _localizationService.GetLocalizedString("IndexerDdlApiValidationCategoryImdbSearchNotSupported", tokens));
                    }

                    if (category.Search?.Available != true)
                    {
                        return new NzbDroneValidationFailure("Categories", _localizationService.GetLocalizedString("IndexerDdlApiValidationCategoryUnavailable", tokens))
                        {
                            DetailedDescription = _localizationService.GetLocalizedString("IndexerDdlApiValidationCategoryUnavailableDetail")
                        };
                    }
                }
            }
            catch (DdlApiException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new NzbDroneValidationFailure("ApiKey", _localizationService.GetLocalizedString("IndexerValidationInvalidApiKey"));
            }
            catch (DdlApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                return ApiNotFoundFailure();
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Unable to connect to the DDL API server");

                return new NzbDroneValidationFailure("BaseUrl", _localizationService.GetLocalizedString("IndexerValidationUnableToConnect", new Dictionary<string, object> { { "exceptionMessage", ex.Message } }));
            }

            return null;
        }

        private ValidationFailure TestDownloadClient()
        {
            var ddlApiClients = _downloadClientRepository.All()
                .Where(c => c.Implementation == nameof(Download.Clients.DdlApi.DdlApi))
                .ToList();

            var downloadClientId = (Definition as IndexerDefinition)?.DownloadClientId ?? 0;

            if (downloadClientId > 0 && ddlApiClients.All(c => c.Id != downloadClientId))
            {
                return new NzbDroneValidationFailure("DownloadClientId", _localizationService.GetLocalizedString("IndexerDdlApiValidationDownloadClientNotDdlApi"))
                {
                    DetailedDescription = _localizationService.GetLocalizedString("IndexerDdlApiValidationDownloadClientDetail")
                };
            }

            var enabledClients = ddlApiClients.Where(c => c.Enable).ToList();

            // Release IDs are only valid on the server that returned them
            if (downloadClientId == 0 && enabledClients.Count > 1)
            {
                return new NzbDroneValidationFailure("DownloadClientId", _localizationService.GetLocalizedString("IndexerDdlApiValidationDownloadClientRequired"))
                {
                    DetailedDescription = _localizationService.GetLocalizedString("IndexerDdlApiValidationDownloadClientRequiredDetail")
                };
            }

            var downloadClient = downloadClientId > 0 ? ddlApiClients.Single(c => c.Id == downloadClientId) : enabledClients.SingleOrDefault();

            if (downloadClient?.Settings is DdlApiDownloadClientSettings clientSettings &&
                !Connection.IsSameServer(Download.Clients.DdlApi.DdlApi.GetConnection(clientSettings).ApiUrl))
            {
                return new NzbDroneValidationFailure("DownloadClientId", _localizationService.GetLocalizedString("IndexerDdlApiValidationDownloadClientOtherServer", new Dictionary<string, object> { { "clientName", downloadClient.Name } }))
                {
                    DetailedDescription = _localizationService.GetLocalizedString("IndexerDdlApiValidationDownloadClientOtherServerDetail")
                };
            }

            return null;
        }

        private NzbDroneValidationFailure ApiNotFoundFailure()
        {
            return new NzbDroneValidationFailure("BaseUrl", _localizationService.GetLocalizedString("IndexerDdlApiValidationApiNotFound"))
            {
                DetailedDescription = _localizationService.GetLocalizedString("IndexerDdlApiValidationApiNotFoundDetail")
            };
        }
    }
}
