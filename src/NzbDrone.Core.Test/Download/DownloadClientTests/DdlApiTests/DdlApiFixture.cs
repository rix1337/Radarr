using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using NLog;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.Clients.DdlApi;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.Localization;
using NzbDrone.Core.RemotePathMappings;
using NzbDrone.Test.Common;
using DdlApiClient = NzbDrone.Core.Download.Clients.DdlApi.DdlApi;

namespace NzbDrone.Core.Test.Download.DownloadClientTests.DdlApiTests
{
    [TestFixture]
    public class DdlApiFixture : DownloadClientFixtureBase<DdlApiClient>
    {
        private const string ReleaseId = "r1.AbCdEf-_123";
        private const string DownloadId = "d-movies-0123456789abcdef0123456789abcdef";

        [SetUp]
        public void Setup()
        {
            Mocker.SetConstant<ICacheManager>(new CacheManager());

            Subject.Definition = new DownloadClientDefinition
            {
                Id = 3,
                Name = "DDL API",
                Implementation = "DdlApi",
                Settings = new DdlApiDownloadClientSettings
                {
                    Host = "ddl.local",
                    Port = 8080,
                    ApiKey = "secret",
                    MovieCategory = "movies"
                }
            };

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.AddDownload(It.IsAny<DdlApiConnection>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(new DdlApiDownload { Id = DownloadId, State = "queued" });
        }

        private void GivenDownloads(params DdlApiDownload[] downloads)
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetDownloads(It.IsAny<DdlApiConnection>(), "movies"))
                .Returns(downloads.ToList());
        }

        private static DdlApiDownload Download(string state, Action<DdlApiDownload> configure = null)
        {
            var download = new DdlApiDownload
            {
                Id = DownloadId,
                Title = "Movie.Title.2024.German.1080p.WEB.h264-GROUP",
                Category = "movies",
                State = state,
                Progress = new DdlApiProgress { TotalBytes = 1000, DownloadedBytes = 250, EtaSeconds = 30 }
            };

            configure?.Invoke(download);

            return download;
        }

        private static DdlApiDownload Captcha(string automaticSolving = "unavailable")
        {
            return Download("awaiting_interaction", d =>
            {
                d.InteractionRequired = true;
                d.Interaction = new DdlApiInteraction
                {
                    Type = "captcha",
                    Url = "http://ddl.local:8080/captcha?id=" + DownloadId,
                    AutomaticSolving = automaticSolving
                };
            });
        }

        [Test]
        public async Task should_grab_release_by_its_release_id()
        {
            var remoteMovie = CreateRemoteMovie();
            remoteMovie.Release.DownloadUrl = "http://ddl.local:8080/api/v1/releases/" + ReleaseId;

            var id = await Subject.Download(remoteMovie, null);

            id.Should().Be("3:" + DownloadId);
            Mocker.GetMock<IDdlApiProxy>()
                .Verify(s => s.AddDownload(It.Is<DdlApiConnection>(c => c.ApiUrl == "http://ddl.local:8080/api/v1" && c.ApiKey == "secret"), ReleaseId, "movies"), Times.Once());
        }

        [Test]
        public void should_decline_releases_from_other_indexers()
        {
            var remoteMovie = CreateRemoteMovie();

            Assert.ThrowsAsync<DownloadClientException>(async () => await Subject.Download(remoteMovie, CreateIndexer()));

            remoteMovie.Release.DownloadUrl = "http://ddl.local:8080/api/v1/releases/" + ReleaseId;
            Assert.ThrowsAsync<DownloadClientException>(async () => await Subject.Download(remoteMovie, CreateIndexer()));

            Mocker.GetMock<IDdlApiProxy>()
                .Verify(s => s.AddDownload(It.IsAny<DdlApiConnection>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never());
        }

        [TestCase("http://other.local:8080/api/v1/releases/")]
        [TestCase("http://ddl.local:9090/api/v1/releases/")]
        [TestCase("http://ddl.local:8080/other/v1/releases/")]
        public void should_decline_releases_from_another_server(string releasesUrl)
        {
            var remoteMovie = CreateRemoteMovie();
            remoteMovie.Release.DownloadUrl = releasesUrl + ReleaseId;

            Assert.ThrowsAsync<DownloadClientException>(async () => await Subject.Download(remoteMovie, null));

            Mocker.GetMock<IDdlApiProxy>()
                .Verify(s => s.AddDownload(It.IsAny<DdlApiConnection>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never());
        }

        [TestCase("http://ddl.local:8080/api/v1/releases/r1.abc", "r1.abc")]
        [TestCase("https://example.invalid/ddl/api/v1/releases/r1.abc", "r1.abc")]
        [TestCase("http://ddl.local:8080/api/v1/releases/", null)]
        [TestCase("http://ddl.local:8080/download/?payload=abc", null)]
        [TestCase("http://ddl.local:8080/api/v1/releases/r1.abc?apikey=x", null)]
        [TestCase("not a url", null)]
        public void should_read_release_ids_from_download_urls(string url, string expected)
        {
            DdlApiClient.TryGetReleaseId(url, out var releaseId).Should().Be(expected != null);
            releaseId.Should().Be(expected);
        }

        [Test]
        public void should_map_unknown_release_to_release_unavailable()
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.AddDownload(It.IsAny<DdlApiConnection>(), It.IsAny<string>(), It.IsAny<string>()))
                .Throws(new DdlApiException(HttpStatusCode.NotFound, "release_not_found", "Release identifier is invalid or expired"));

            var remoteMovie = CreateRemoteMovie();
            remoteMovie.Release.DownloadUrl = "http://ddl.local:8080/api/v1/releases/" + ReleaseId;

            Assert.ThrowsAsync<ReleaseUnavailableException>(async () => await Subject.Download(remoteMovie, null));
        }

        [Test]
        public void should_map_unavailable_and_authentication_errors()
        {
            var remoteMovie = CreateRemoteMovie();
            remoteMovie.Release.DownloadUrl = "http://ddl.local:8080/api/v1/releases/" + ReleaseId;

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.AddDownload(It.IsAny<DdlApiConnection>(), It.IsAny<string>(), It.IsAny<string>()))
                .Throws(new DdlApiException(HttpStatusCode.ServiceUnavailable, "downloader_unavailable", "Downloader is not connected"));
            Assert.ThrowsAsync<DownloadClientUnavailableException>(async () => await Subject.Download(remoteMovie, null));

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.AddDownload(It.IsAny<DdlApiConnection>(), It.IsAny<string>(), It.IsAny<string>()))
                .Throws(new DdlApiException(HttpStatusCode.Forbidden, "forbidden", "Invalid API key"));
            Assert.ThrowsAsync<DownloadClientAuthenticationException>(async () => await Subject.Download(remoteMovie, null));
        }

        [Test]
        public void should_report_pending_captcha_as_warning_not_failure()
        {
            GivenDownloads(Captcha());

            var item = Subject.GetItems().Single();

            VerifyIdentifiable(item);
            item.Status.Should().Be(DownloadItemStatus.Warning);
            item.Status.Should().NotBe(DownloadItemStatus.Failed);
            item.Message.Should().Contain("CAPTCHA");
            item.Message.Should().Contain("http://ddl.local:8080/captcha?id=" + DownloadId);
            item.Title.Should().Be("Movie.Title.2024.German.1080p.WEB.h264-GROUP");
        }

        [Test]
        public void should_report_awaiting_interaction_state_as_warning()
        {
            GivenDownloads(Download("awaiting_interaction"));

            Subject.GetItems().Single().Status.Should().Be(DownloadItemStatus.Warning);
        }

        [Test]
        public void should_resolve_relative_interaction_url_against_server()
        {
            var download = Captcha();
            download.Interaction.Url = "/captcha?id=" + DownloadId;

            GivenDownloads(download);

            Subject.GetItems().Single().Message.Should().EndWith("http://ddl.local:8080/captcha?id=" + DownloadId);
        }

        [Test]
        public void should_mention_automatic_solving_in_progress()
        {
            GivenDownloads(Captcha("active"));

            Subject.GetItems().Single().Message.Should().Contain("automatic solving");
        }

        [Test]
        public void should_continue_after_captcha_is_solved()
        {
            GivenDownloads(Captcha());
            Subject.GetItems().Single().Status.Should().Be(DownloadItemStatus.Warning);

            GivenDownloads(Download("queued"));
            var queued = Subject.GetItems().Single();
            queued.Status.Should().Be(DownloadItemStatus.Queued);
            queued.Message.Should().BeNull();

            GivenDownloads(Download("downloading"));
            var downloading = Subject.GetItems().Single();
            downloading.Status.Should().Be(DownloadItemStatus.Downloading);
            downloading.RemainingSize.Should().Be(750);
            downloading.RemainingTime.Should().Be(TimeSpan.FromSeconds(30));
        }

        [Test]
        public void should_map_lifecycle_states()
        {
            GivenDownloads(Download("paused"));
            Subject.GetItems().Single().Status.Should().Be(DownloadItemStatus.Paused);

            GivenDownloads(Download("extracting"));
            var extracting = Subject.GetItems().Single();
            extracting.Status.Should().Be(DownloadItemStatus.Downloading);
            extracting.Message.Should().Be("Extracting");
        }

        [Test]
        public void should_report_completed_download_ready_for_import()
        {
            GivenDownloads(Download("completed", d =>
            {
                d.ImportReady = true;
                d.OutputPath = "/downloads/Movie.Title.2024";
                d.Progress.DownloadedBytes = 1000;
            }));

            var item = Subject.GetItems().Single();

            item.Status.Should().Be(DownloadItemStatus.Completed);
            item.OutputPath.Should().Be(new OsPath("/downloads/Movie.Title.2024"));
            item.RemainingSize.Should().Be(0);
            item.CanMoveFiles.Should().BeTrue();
            item.CanBeRemoved.Should().BeTrue();
        }

        [Test]
        public void should_not_import_completed_download_without_output_path()
        {
            GivenDownloads(Download("completed", d => d.ImportReady = false));

            Subject.GetItems().Single().Status.Should().Be(DownloadItemStatus.Warning);
        }

        [Test]
        public void should_report_failures_with_server_message()
        {
            GivenDownloads(Download("failed", d => d.Error = new DdlApiError { Code = "link_resolution_failed", Message = "No links found" }));

            var item = Subject.GetItems().Single();

            item.Status.Should().Be(DownloadItemStatus.Failed);
            item.Message.Should().Be("No links found");
        }

        [Test]
        public void should_show_unknown_future_states_as_queued()
        {
            GivenDownloads(Download("verifying_archives"));

            var item = Subject.GetItems().Single();

            item.Status.Should().Be(DownloadItemStatus.Queued);
            item.Message.Should().Contain("verifying_archives");
        }

        [TestCase(HttpStatusCode.ServiceUnavailable, "downloader_unavailable")]
        [TestCase(HttpStatusCode.InternalServerError, "internal_error")]
        [TestCase(HttpStatusCode.ServiceUnavailable, DdlApiException.UnreachableCode)]
        public void should_keep_last_queue_while_server_is_temporarily_unavailable(HttpStatusCode status, string code)
        {
            GivenDownloads(Download("downloading"));
            Subject.GetItems().Should().ContainSingle();

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetDownloads(It.IsAny<DdlApiConnection>(), It.IsAny<string>()))
                .Throws(new DdlApiException(status, code, "temporarily unavailable"));

            var items = Subject.GetItems().ToList();

            items.Should().ContainSingle();
            items.Single().DownloadId.Should().Be("3:" + DownloadId);
            ExceptionVerification.IgnoreWarns();
        }

        [TestCase("completed")]
        [TestCase("failed")]
        public void should_not_act_on_finished_downloads_while_server_is_temporarily_unavailable(string state)
        {
            GivenDownloads(Download(state, d =>
            {
                d.ImportReady = true;
                d.OutputPath = "/downloads/Movie.Title.2024";
            }));
            Subject.GetItems().Single().Status.Should().Be(state == "completed" ? DownloadItemStatus.Completed : DownloadItemStatus.Failed);

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetDownloads(It.IsAny<DdlApiConnection>(), It.IsAny<string>()))
                .Throws(new DdlApiException(HttpStatusCode.ServiceUnavailable, DdlApiException.UnreachableCode, "connection refused"));

            var item = Subject.GetItems().Single();

            item.Status.Should().Be(DownloadItemStatus.Warning);
            item.Message.Should().Contain("last known state: " + state);
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_not_return_removed_download_while_server_is_temporarily_unavailable()
        {
            GivenDownloads(Download("completed"));
            Subject.GetItems().Should().ContainSingle();

            Subject.RemoveItem(new DownloadClientItem { DownloadId = DownloadId, Title = "x" }, false);

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetDownloads(It.IsAny<DdlApiConnection>(), It.IsAny<string>()))
                .Throws(new DdlApiException(HttpStatusCode.ServiceUnavailable, DdlApiException.UnreachableCode, "connection refused"));

            Subject.GetItems().Should().BeEmpty();
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_only_forget_removed_download_for_this_client()
        {
            var otherClient = new DdlApiClient(Mocker.GetMock<IDdlApiProxy>().Object,
                                               Mocker.Resolve<ICacheManager>(),
                                               Mocker.GetMock<IConfigService>().Object,
                                               Mocker.GetMock<IDiskProvider>().Object,
                                               Mocker.GetMock<IRemotePathMappingService>().Object,
                                               LogManager.CreateNullLogger(),
                                               Mocker.GetMock<ILocalizationService>().Object)
            {
                Definition = new DownloadClientDefinition
                {
                    Id = 4,
                    Name = "Other DDL API",
                    Implementation = "DdlApi",
                    Settings = Subject.Definition.Settings
                }
            };

            GivenDownloads(Download("completed"));
            Subject.GetItems().Should().ContainSingle();
            otherClient.GetItems().Should().ContainSingle();

            Subject.RemoveItem(new DownloadClientItem { DownloadId = DownloadId, Title = "x" }, false);

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetDownloads(It.IsAny<DdlApiConnection>(), It.IsAny<string>()))
                .Throws(new DdlApiException(HttpStatusCode.ServiceUnavailable, DdlApiException.UnreachableCode, "connection refused"));

            Subject.GetItems().Should().BeEmpty();
            otherClient.GetItems().Should().ContainSingle();
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_keep_last_queue_while_downloader_is_disconnected()
        {
            GivenDownloads(Download("downloading"));
            Subject.GetItems().Should().ContainSingle();

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetDownloads(It.IsAny<DdlApiConnection>(), It.IsAny<string>()))
                .Throws(new DdlApiException(HttpStatusCode.ServiceUnavailable, DdlApiException.DownloaderUnavailableCode, "DDL API server cannot reach its downloader"));

            Subject.GetItems().Should().ContainSingle();
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_throw_unavailable_while_downloader_is_disconnected_without_earlier_queue()
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetDownloads(It.IsAny<DdlApiConnection>(), It.IsAny<string>()))
                .Throws(new DdlApiException(HttpStatusCode.ServiceUnavailable, DdlApiException.DownloaderUnavailableCode, "DDL API server cannot reach its downloader"));

            Assert.Throws<DownloadClientUnavailableException>(() => Subject.GetItems().ToList());
        }

        [Test]
        public void should_remove_download_by_its_server_id()
        {
            Subject.RemoveItem(new DownloadClientItem { DownloadId = "3:" + DownloadId, Title = "x" }, true);

            Mocker.GetMock<IDdlApiProxy>()
                .Verify(s => s.RemoveDownload(It.IsAny<DdlApiConnection>(), DownloadId, true), Times.Once());
        }

        [Test]
        public void should_not_return_download_removed_while_queue_was_being_read()
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetDownloads(It.IsAny<DdlApiConnection>(), It.IsAny<string>()))
                .Returns(() =>
                {
                    Subject.RemoveItem(new DownloadClientItem { DownloadId = "3:" + DownloadId, Title = "x" }, false);

                    return new List<DdlApiDownload> { Download("downloading") };
                });

            Subject.GetItems().Should().BeEmpty();
        }

        [Test]
        public void should_throw_unavailable_while_unavailable_without_earlier_queue()
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetDownloads(It.IsAny<DdlApiConnection>(), It.IsAny<string>()))
                .Throws(new DdlApiException(HttpStatusCode.ServiceUnavailable, DdlApiException.UnreachableCode, "connection refused"));

            Assert.Throws<DownloadClientUnavailableException>(() => Subject.GetItems().ToList());
        }

        [Test]
        public void should_throw_when_api_key_is_rejected()
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetDownloads(It.IsAny<DdlApiConnection>(), It.IsAny<string>()))
                .Throws(new DdlApiException(HttpStatusCode.Forbidden, "forbidden", "Invalid API key"));

            Assert.Throws<DownloadClientAuthenticationException>(() => Subject.GetItems().ToList());
        }

        [TestCase(true)]
        [TestCase(false)]
        public void should_let_server_remove_download_and_its_data(bool deleteData)
        {
            Subject.RemoveItem(new DownloadClientItem { DownloadId = DownloadId, Title = "x", OutputPath = new OsPath("/downloads/Movie.Title.2024") }, deleteData);

            Mocker.GetMock<IDdlApiProxy>()
                .Verify(s => s.RemoveDownload(It.IsAny<DdlApiConnection>(), DownloadId, deleteData), Times.Once());

            Mocker.GetMock<IDiskProvider>()
                .Verify(s => s.DeleteFolder(It.IsAny<string>(), It.IsAny<bool>()), Times.Never());

            Mocker.GetMock<IDiskProvider>()
                .Verify(s => s.DeleteFile(It.IsAny<string>()), Times.Never());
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
                .Verify(v => v.GetLocalizedString("DownloadClientDdlApiValidationUnsupportedVersion", It.Is<Dictionary<string, object>>(d => (string)d["version"] == "2.0.0")), Times.Once());
        }

        [Test]
        public void should_fail_test_when_server_does_not_offer_ddl_api()
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetInfo(It.IsAny<DdlApiConnection>()))
                .Returns(new DdlApiInfo { Api = "other", ApiVersion = "1.0.0" });

            var result = Subject.Test();

            result.IsValid.Should().BeFalse();
        }

        [Test]
        public async Task should_use_configured_url_base_and_api_path()
        {
            var settings = (DdlApiDownloadClientSettings)Subject.Definition.Settings;
            settings.UrlBase = "/ddl";
            settings.ApiPath = "/custom/v1/";

            var remoteMovie = CreateRemoteMovie();
            remoteMovie.Release.DownloadUrl = "http://ddl.local:8080/ddl/custom/v1/releases/" + ReleaseId;

            await Subject.Download(remoteMovie, null);

            Mocker.GetMock<IDdlApiProxy>()
                .Verify(s => s.AddDownload(It.Is<DdlApiConnection>(c => c.ApiUrl == "http://ddl.local:8080/ddl/custom/v1"), ReleaseId, "movies"), Times.Once());
        }

        [Test]
        public void should_fail_test_on_wrong_api_key()
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetInfo(It.IsAny<DdlApiConnection>()))
                .Throws(new DdlApiException(HttpStatusCode.Unauthorized, "unauthorized", "Missing API key"));

            var result = Subject.Test();

            result.Errors.Should().Contain(e => e.PropertyName == "ApiKey");
        }

        [Test]
        public void should_pass_test_while_server_is_unavailable_but_flag_unknown_category()
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetInfo(It.IsAny<DdlApiConnection>()))
                .Returns(new DdlApiInfo
                {
                    Api = "ddl",
                    ApiVersion = "1.0.0",
                    Server = new DdlApiServer { Name = "Quasarr" },
                    Capabilities = new DdlApiCapabilities { Downloads = new DdlApiDownloadCapabilities { Create = true } }
                });
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetHealth(It.IsAny<DdlApiConnection>()))
                .Returns(new DdlApiHealth { Status = "unavailable" });

            // Any failure, even a warning, marks a saved client as failed.
            Subject.Test().Errors.Should().BeEmpty();
            ExceptionVerification.ExpectedWarns(1);

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetCategories(It.IsAny<DdlApiConnection>()))
                .Returns(new DdlApiCategories { Download = new List<string> { "tv" } });

            var result = Subject.Test();
            result.Errors.Should().Contain(e => e.PropertyName == "MovieCategory");
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_fail_test_on_api_key_when_categories_are_rejected()
        {
            GivenValidServer();

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetCategories(It.IsAny<DdlApiConnection>()))
                .Throws(new DdlApiException(HttpStatusCode.Forbidden, "forbidden", "Invalid API key"));

            Subject.Test().Errors.Should().Contain(e => e.PropertyName == "ApiKey");
        }

        [Test]
        public void should_fail_test_when_categories_are_unreadable()
        {
            GivenValidServer();

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetCategories(It.IsAny<DdlApiConnection>()))
                .Throws(new DdlApiException(HttpStatusCode.OK, DdlApiException.InvalidResponseCode, "not json"));

            Subject.Test().IsValid.Should().BeFalse();
            ExceptionVerification.ExpectedErrors(1);
        }

        [Test]
        public void should_pass_test_when_categories_are_temporarily_unavailable()
        {
            GivenValidServer();

            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetCategories(It.IsAny<DdlApiConnection>()))
                .Throws(new DdlApiException(HttpStatusCode.ServiceUnavailable, DdlApiException.UnreachableCode, "connection refused"));

            Subject.Test().IsValid.Should().BeTrue();
        }

        private void GivenValidServer()
        {
            Mocker.GetMock<IDdlApiProxy>()
                .Setup(s => s.GetInfo(It.IsAny<DdlApiConnection>()))
                .Returns(new DdlApiInfo
                {
                    Api = "ddl",
                    ApiVersion = "1.0.0",
                    Capabilities = new DdlApiCapabilities { Downloads = new DdlApiDownloadCapabilities { Create = true } }
                });
        }
    }
}
