using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients.DdlApi;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.DdlApi;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Localization;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Test.Common;
using DdlApiIndexer = NzbDrone.Core.Indexers.DdlApi.DdlApi;

namespace NzbDrone.Core.Test.IndexerTests.DdlApiTests
{
    [TestFixture]
    public class DdlApiFixture : CoreTest<DdlApiIndexer>
    {
        [SetUp]
        public void Setup()
        {
            Subject.Definition = new IndexerDefinition
            {
                Id = 7,
                Name = "DDL API",
                Implementation = "DdlApi",
                DownloadClientId = 3,
                Settings = new DdlApiIndexerSettings
                {
                    BaseUrl = "http://ddl.local:8080",
                    ApiKey = "secret",
                    Categories = new[] { 2000 }
                }
            };

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetInfo(It.IsAny<DdlApiConnection>()))
                .Returns(new DdlApiInfo { Api = "ddl", ApiVersion = "1.0.0", Server = new DdlApiServer { Name = "Quasarr" } });

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetCategories(It.IsAny<DdlApiConnection>()))
                .Returns(new DdlApiCategories
                {
                    Search = new List<DdlApiSearchCategory>
                    {
                        new() { Id = 5000, BaseId = 5000, Name = "TV", Search = new DdlApiCategorySearch { ImdbId = true, Available = true } },
                        new() { Id = 2000, BaseId = 2000, Name = "Movies", Search = new DdlApiCategorySearch { ImdbId = true, Available = true } }
                    },
                    Download = new List<string> { "movies" }
                });

            GivenDownloadClients(new DownloadClientDefinition { Id = 3, Implementation = "DdlApi", Enable = true });
        }

        private void GivenResponse(HttpStatusCode status, string content)
        {
            Mocker.GetMock<IHttpClient>()
                .Setup(o => o.ExecuteAsync(It.IsAny<HttpRequest>()))
                .ReturnsAsync((HttpRequest r) => new HttpResponse(r, new HttpHeader(), Encoding.UTF8.GetBytes(content), status));
        }

        private void GivenPages(params string[] pages)
        {
            Mocker.GetMock<IHttpClient>()
                .Setup(o => o.ExecuteAsync(It.IsAny<HttpRequest>()))
                .ReturnsAsync((HttpRequest r) =>
                {
                    var offset = int.Parse(System.Web.HttpUtility.ParseQueryString(r.Url.Query)["offset"]);
                    var page = pages[offset / Subject.PageSize];

                    return page == null
                        ? throw new WebException("Connection refused", WebExceptionStatus.ConnectFailure)
                        : new HttpResponse(r, new HttpHeader(), Encoding.UTF8.GetBytes(page), HttpStatusCode.OK);
                });
        }

        private static string ReleasePage(bool hasMore, params string[] ids)
        {
            var items = ids.Select(id => $"{{\"id\":\"{id}\",\"title\":\"Movie.Title.2024.{id}.German.1080p.WEB.h264-GROUP\",\"published_at\":\"2024-03-05T10:20:30Z\"}}");

            return $"{{\"items\":[{string.Join(",", items)}],\"has_more\":{hasMore.ToString().ToLowerInvariant()}}}";
        }

        private static MovieSearchCriteria MovieSearch()
        {
            return new MovieSearchCriteria { Movie = new Movie { MovieMetadata = new MovieMetadata { ImdbId = "tt0000001" } } };
        }

        private void GivenDownloadClients(params DownloadClientDefinition[] downloadClients)
        {
            Mocker.GetMock<IDownloadClientRepository>()
                .Setup(s => s.All())
                .Returns(downloadClients.ToList());
        }

        [Test]
        public async Task should_parse_releases_without_changing_titles()
        {
            GivenResponse(HttpStatusCode.OK, ReadAllText("Files/Indexers/DdlApi/releases.json"));

            var releases = await Subject.FetchRecent();

            releases.Should().HaveCount(2);

            var first = releases.First();
            first.Title.Should().Be("Movie.Title.2024.German.1080p.WEB.h264-GROUP");
            first.Guid.Should().Be("DdlApi-r1.AbCdEf-_123");
            first.DownloadUrl.Should().Be("http://ddl.local:8080/api/v1/releases/r1.AbCdEf-_123");
            first.DownloadProtocol.Should().Be(DownloadProtocol.DirectDownload);
            first.Size.Should().Be(1610612736);
            first.ImdbId.Should().Be(1);
            first.PublishDate.Should().Be(new DateTime(2024, 3, 5, 10, 20, 30, DateTimeKind.Utc));

            var second = releases.Last();
            second.Size.Should().Be(0);
            second.PublishDate.Should().Be(new DateTime(2023, 6, 7, 8, 9, 10, DateTimeKind.Utc));
        }

        [Test]
        public async Task should_mark_indexer_failed_when_response_has_no_items()
        {
            GivenResponse(HttpStatusCode.OK, "{\"has_more\":false}");

            (await Subject.FetchRecent()).Should().BeEmpty();

            Mocker.GetMock<IIndexerStatusService>().Verify(v => v.RecordFailure(It.IsAny<int>(), It.IsAny<TimeSpan>()), Times.Once());
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_mark_indexer_failed_when_api_key_is_rejected()
        {
            GivenResponse(HttpStatusCode.Forbidden, "{\"error\":{\"code\":\"forbidden\",\"message\":\"Invalid API key\"}}");

            var releases = await Subject.FetchRecent();

            releases.Should().BeEmpty();
            Mocker.GetMock<IIndexerStatusService>().Verify(v => v.RecordFailure(It.IsAny<int>(), It.IsAny<TimeSpan>()), Times.Once());
            ExceptionVerification.ExpectedWarns(1);
        }

        [TestCase(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"code\":\"search_unavailable\",\"message\":\"Connect Radarr\"}}")]
        [TestCase(HttpStatusCode.InternalServerError, "{\"error\":{\"code\":\"internal_error\",\"message\":\"Unexpected\"}}")]
        [TestCase(HttpStatusCode.BadGateway, "<html>Bad gateway</html>")]
        public async Task should_not_mark_indexer_failed_while_server_is_temporarily_unavailable(HttpStatusCode status, string content)
        {
            GivenResponse(status, content);

            (await Subject.FetchRecent()).Should().BeEmpty();

            Mocker.GetMock<IIndexerStatusService>().Verify(v => v.RecordFailure(It.IsAny<int>(), It.IsAny<TimeSpan>()), Times.Never());
            Mocker.GetMock<IIndexerStatusService>().Verify(v => v.RecordConnectionFailure(It.IsAny<int>()), Times.Never());
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public async Task should_back_off_for_retry_after_when_rate_limited()
        {
            var headers = new HttpHeader { { "Retry-After", "120" } };

            Mocker.GetMock<IHttpClient>()
                .Setup(o => o.ExecuteAsync(It.IsAny<HttpRequest>()))
                .ReturnsAsync((HttpRequest r) => new HttpResponse(r, headers, Array.Empty<byte>(), HttpStatusCode.TooManyRequests));

            (await Subject.FetchRecent()).Should().BeEmpty();

            Mocker.GetMock<IIndexerStatusService>().Verify(v => v.RecordFailure(7, TimeSpan.FromSeconds(120)), Times.Once());
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public async Task should_read_next_page_while_server_has_more_results()
        {
            GivenPages(ReleasePage(true, "r1.a"), ReleasePage(false, "r1.b"), ReleasePage(true, "r1.c"));

            var releases = await Subject.Fetch(MovieSearch());

            releases.Select(r => r.Guid).Should().Equal("DdlApi-r1.a", "DdlApi-r1.b");
        }

        [Test]
        public async Task should_not_return_partial_results_if_later_page_fails()
        {
            GivenPages(ReleasePage(true, "r1.a"), null);

            (await Subject.Fetch(MovieSearch())).Should().BeEmpty();

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public async Task should_not_mark_indexer_failed_when_server_does_not_answer()
        {
            Mocker.GetMock<IHttpClient>()
                .Setup(o => o.ExecuteAsync(It.IsAny<HttpRequest>()))
                .ThrowsAsync(new WebException("Connection refused", WebExceptionStatus.ConnectFailure));

            (await Subject.FetchRecent()).Should().BeEmpty();

            Mocker.GetMock<IHttpClient>()
                .Setup(o => o.ExecuteAsync(It.IsAny<HttpRequest>()))
                .ThrowsAsync(new TaskCanceledException("The request timed out"));

            (await Subject.FetchRecent()).Should().BeEmpty();

            Mocker.GetMock<IIndexerStatusService>().Verify(v => v.RecordFailure(It.IsAny<int>(), It.IsAny<TimeSpan>()), Times.Never());
            Mocker.GetMock<IIndexerStatusService>().Verify(v => v.RecordConnectionFailure(It.IsAny<int>()), Times.Never());
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public async Task should_mark_indexer_failed_on_unreadable_response()
        {
            GivenResponse(HttpStatusCode.OK, "<html>not json</html>");

            (await Subject.FetchRecent()).Should().BeEmpty();

            Mocker.GetMock<IIndexerStatusService>().Verify(v => v.RecordFailure(It.IsAny<int>(), It.IsAny<TimeSpan>()), Times.Once());
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_pass_test_without_a_linked_download_client()
        {
            GivenResponse(HttpStatusCode.OK, "{\"items\":[]}");

            ((IndexerDefinition)Subject.Definition).DownloadClientId = 0;

            Subject.Test().IsValid.Should().BeTrue();
        }

        [Test]
        public void should_reject_a_linked_client_that_is_not_a_ddl_api_client()
        {
            GivenDownloadClients(new DownloadClientDefinition { Id = 3, Implementation = "Sabnzbd", Enable = true });

            GivenResponse(HttpStatusCode.OK, "{\"items\":[]}");

            var result = Subject.Test();

            result.Errors.Should().Contain(e => e.PropertyName == "DownloadClientId");
        }

        [Test]
        public void should_fail_test_without_a_linked_client_when_several_ddl_api_clients_are_enabled()
        {
            GivenDownloadClients(
                new DownloadClientDefinition { Id = 3, Implementation = "DdlApi", Enable = true },
                new DownloadClientDefinition { Id = 4, Implementation = "DdlApi", Enable = true });

            GivenResponse(HttpStatusCode.OK, "{\"items\":[]}");

            ((IndexerDefinition)Subject.Definition).DownloadClientId = 0;

            Subject.Test().Errors.Should().Contain(e => e.PropertyName == "DownloadClientId");
        }

        [Test]
        public void should_pass_test_with_a_linked_client_when_several_ddl_api_clients_are_enabled()
        {
            GivenDownloadClients(
                new DownloadClientDefinition { Id = 3, Implementation = "DdlApi", Enable = true },
                new DownloadClientDefinition { Id = 4, Implementation = "DdlApi", Enable = true });

            GivenResponse(HttpStatusCode.OK, "{\"items\":[]}");

            Subject.Test().IsValid.Should().BeTrue();
        }

        [Test]
        public void should_fail_test_if_linked_client_uses_another_server()
        {
            GivenDownloadClients(new DownloadClientDefinition
            {
                Id = 3,
                Name = "Other",
                Implementation = "DdlApi",
                Enable = true,
                Settings = new DdlApiDownloadClientSettings { Host = "other.local", Port = 8080 }
            });

            GivenResponse(HttpStatusCode.OK, "{\"items\":[]}");

            var result = Subject.Test();

            result.Errors.Should().Contain(e => e.PropertyName == "DownloadClientId");
            Mocker.GetMock<ILocalizationService>()
                .Verify(v => v.GetLocalizedString("IndexerDdlApiValidationDownloadClientOtherServer", It.IsAny<Dictionary<string, object>>()), Times.Once());
        }

        [Test]
        public void should_pass_test_if_linked_client_uses_same_server()
        {
            GivenDownloadClients(new DownloadClientDefinition
            {
                Id = 3,
                Implementation = "DdlApi",
                Enable = true,
                Settings = new DdlApiDownloadClientSettings { Host = "ddl.local", Port = 8080 }
            });

            GivenResponse(HttpStatusCode.OK, "{\"items\":[]}");

            Subject.Test().IsValid.Should().BeTrue();
        }

        [Test]
        public void should_pass_test_with_linked_client_and_empty_recent_releases()
        {
            GivenResponse(HttpStatusCode.OK, "{\"items\":[]}");

            var result = Subject.Test();

            result.IsValid.Should().BeTrue();
        }

        [Test]
        public void should_fail_test_for_unsupported_api_version()
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetInfo(It.IsAny<DdlApiConnection>()))
                .Returns(new DdlApiInfo { Api = "ddl", ApiVersion = "2.0.0" });

            var result = Subject.Test();

            result.IsValid.Should().BeFalse();

            Mocker.GetMock<ILocalizationService>()
                .Verify(v => v.GetLocalizedString("IndexerDdlApiValidationUnsupportedVersion", It.Is<Dictionary<string, object>>(d => (string)d["version"] == "2.0.0")), Times.Once());
        }

        [Test]
        public void should_fail_test_when_server_cannot_search_movies_right_now()
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetCategories(It.IsAny<DdlApiConnection>()))
                .Returns(new DdlApiCategories
                {
                    Search = new List<DdlApiSearchCategory>
                    {
                        new() { Id = 2000, BaseId = 2000, Name = "Movies", Search = new DdlApiCategorySearch { ImdbId = true, Available = false } }
                    }
                });

            var result = Subject.Test();

            result.Errors.Should().Contain(e => e.PropertyName == "Categories");
        }

        [Test]
        public void should_fail_test_when_server_does_not_offer_ddl_api()
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetInfo(It.IsAny<DdlApiConnection>()))
                .Returns(new DdlApiInfo { ApiVersion = "1.0.0" });

            var result = Subject.Test();

            result.Errors.Should().Contain(e => e.PropertyName == "BaseUrl");
        }

        [Test]
        public void should_offer_quasarr_preset()
        {
            var preset = Subject.DefaultDefinitions.Cast<IndexerDefinition>().Single(d => d.Name == "Quasarr");
            var settings = (DdlApiIndexerSettings)preset.Settings;

            preset.Implementation.Should().Be("DdlApi");
            preset.Protocol.Should().Be(DownloadProtocol.DirectDownload);
            settings.BaseUrl.Should().Be("http://localhost:8080");
            settings.ApiPath.Should().Be("/api/v1");
        }

        [Test]
        public void should_fail_test_on_authentication_error()
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetInfo(It.IsAny<DdlApiConnection>()))
                .Throws(new DdlApiException(HttpStatusCode.Forbidden, "forbidden", "Invalid API key"));

            var result = Subject.Test();

            result.Errors.Should().Contain(e => e.PropertyName == "ApiKey");
        }

        [Test]
        public void should_offer_search_categories_that_support_imdb_search()
        {
            var result = Subject.RequestAction("ddlApiCategories", new Dictionary<string, string>());

            var options = (IEnumerable<NzbDrone.Core.Annotations.FieldSelectOption<int>>)result.GetType().GetProperty("options").GetValue(result);
            options.Select(o => o.Value).Should().Equal(2000);
        }
    }
}
