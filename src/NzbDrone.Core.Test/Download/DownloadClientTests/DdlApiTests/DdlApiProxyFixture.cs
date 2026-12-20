using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.Download.Clients.DdlApi;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Download.DownloadClientTests.DdlApiTests
{
    [TestFixture]
    public class DdlApiProxyFixture : CoreTest<DdlApiProxy>
    {
        private readonly DdlApiConnection _connection = new("http://ddl.local:8080", "/api/v1", "secret");
        private List<HttpRequest> _requests;

        [SetUp]
        public void Setup()
        {
            _requests = new List<HttpRequest>();
        }

        private void GivenResponses(params (HttpStatusCode Status, string Content)[] responses)
        {
            var queue = new Queue<(HttpStatusCode Status, string Content)>(responses);

            Mocker.GetMock<IHttpClient>()
                .Setup(s => s.Execute(It.IsAny<HttpRequest>()))
                .Returns<HttpRequest>(r =>
                {
                    _requests.Add(r);

                    var (status, content) = queue.Count > 1 ? queue.Dequeue() : queue.Peek();

                    return new HttpResponse(r, new HttpHeader(), content, status);
                });
        }

        [Test]
        public void should_send_api_key_as_header_not_in_url()
        {
            GivenResponses((HttpStatusCode.OK, "{\"api\":\"ddl\",\"api_version\":\"1.0.0\",\"server\":{\"name\":\"Quasarr\",\"version\":\"3.0.0\"},\"capabilities\":{\"downloads\":{\"create\":true}},\"extensions\":[\"sources\"],\"future_field\":{}}"));

            var info = Subject.GetInfo(_connection);

            info.Api.Should().Be("ddl");
            info.ApiVersion.Should().Be("1.0.0");
            info.Server.Name.Should().Be("Quasarr");
            info.Capabilities.Downloads.Create.Should().BeTrue();
            DdlApiProxy.GetServerName(info).Should().Be("Quasarr");
            _requests.Single().Url.FullUri.Should().Be("http://ddl.local:8080/api/v1");
            _requests.Single().Url.FullUri.Should().NotContain("secret");
            _requests.Single().Headers.GetSingleValue("X-Api-Key").Should().Be("secret");
        }

        [Test]
        public void should_post_release_id_and_category()
        {
            GivenResponses((HttpStatusCode.Created, "{\"created\":true,\"download\":{\"id\":\"d-movies-abc\",\"state\":\"awaiting_interaction\",\"interaction_required\":true,\"interaction\":{\"type\":\"captcha\",\"url\":\"http://ddl.local:8080/captcha?id=d-movies-abc\"}}}"));

            var download = Subject.AddDownload(_connection, "r1.abc", "movies");

            download.Id.Should().Be("d-movies-abc");
            download.InteractionRequired.Should().BeTrue();
            download.Interaction.Type.Should().Be("captcha");

            var request = _requests.Single();
            request.Method.Should().Be(HttpMethod.Post);
            request.Url.FullUri.Should().Be("http://ddl.local:8080/api/v1/downloads");
            Encoding.UTF8.GetString(request.ContentData).Should().Contain("\"release_id\"").And.Contain("r1.abc").And.Contain("\"download_category\"");
        }

        [Test]
        public void should_read_machine_readable_errors()
        {
            GivenResponses((HttpStatusCode.NotFound, "{\"error\":{\"code\":\"release_not_found\",\"message\":\"Release identifier is invalid or expired\"}}"));

            var ex = Assert.Throws<DdlApiException>(() => Subject.AddDownload(_connection, "r1.gone", "movies"));

            ex.StatusCode.Should().Be(HttpStatusCode.NotFound);
            ex.Code.Should().Be("release_not_found");
            ex.Message.Should().Be("Release identifier is invalid or expired");
        }

        [Test]
        public void should_handle_errors_without_json_body()
        {
            GivenResponses((HttpStatusCode.BadGateway, "<html>Bad gateway</html>"));

            var ex = Assert.Throws<DdlApiException>(() => Subject.GetHealth(_connection));

            ex.StatusCode.Should().Be(HttpStatusCode.BadGateway);
            ex.Code.Should().Be("http_502");
        }

        [Test]
        public void should_read_all_pages_of_downloads()
        {
            GivenResponses(
                (HttpStatusCode.OK, "{\"items\":[{\"id\":\"d-movies-1\",\"state\":\"queued\"}],\"total\":2}"),
                (HttpStatusCode.OK, "{\"items\":[{\"id\":\"d-movies-2\",\"state\":\"downloading\",\"progress\":{\"total_bytes\":null}}],\"total\":2}"));

            var downloads = Subject.GetDownloads(_connection, "movies");

            downloads.Select(d => d.Id).Should().Equal("d-movies-1", "d-movies-2");
            downloads[1].Progress.TotalBytes.Should().BeNull();
            _requests.Should().HaveCount(2);
            _requests[0].Url.Query.Should().Contain("offset=0").And.Contain("category=movies");
            _requests[1].Url.Query.Should().Contain("offset=1");
        }

        [Test]
        public void should_stop_on_empty_page()
        {
            GivenResponses((HttpStatusCode.OK, "{\"items\":[],\"total\":5}"));

            Subject.GetDownloads(_connection, "movies").Should().BeEmpty();
            _requests.Should().HaveCount(1);
        }

        [TestCase(true, "true")]
        [TestCase(false, "false")]
        public void should_remove_download_and_pass_delete_data(bool deleteData, string expected)
        {
            GivenResponses((HttpStatusCode.NoContent, ""));

            Subject.RemoveDownload(_connection, "d-movies-1", deleteData);

            _requests.Single().Method.Should().Be(HttpMethod.Delete);
            _requests.Single().Url.FullUri.Should().Be("http://ddl.local:8080/api/v1/downloads/d-movies-1?delete_data=" + expected);
        }

        [Test]
        public void should_reject_add_response_without_download()
        {
            GivenResponses((HttpStatusCode.Created, "{\"created\":true}"));

            var ex = Assert.Throws<DdlApiException>(() => Subject.AddDownload(_connection, "r1.abc", "movies"));

            ex.Code.Should().Be(DdlApiException.InvalidResponseCode);
        }

        [Test]
        public void should_report_disconnected_downloader_as_transient()
        {
            GivenResponses((HttpStatusCode.OK, "{\"items\":[],\"total\":0,\"downloader_connected\":false}"));

            var ex = Assert.Throws<DdlApiException>(() => Subject.GetDownloads(_connection, "movies"));

            ex.Code.Should().Be(DdlApiException.DownloaderUnavailableCode);
            ex.IsTransient.Should().BeTrue();
        }

        [TestCase(HttpStatusCode.NotFound, "release_not_found")]
        [TestCase(HttpStatusCode.ServiceUnavailable, "removal_failed")]
        public void should_throw_when_removal_fails(HttpStatusCode status, string code)
        {
            GivenResponses((status, "{\"error\":{\"code\":\"" + code + "\",\"message\":\"Removal failed\"}}"));

            var ex = Assert.Throws<DdlApiException>(() => Subject.RemoveDownload(_connection, "d-movies-1", true));

            ex.Code.Should().Be(code);
        }

        [Test]
        public void should_treat_missing_download_as_removed()
        {
            GivenResponses((HttpStatusCode.NotFound, "{\"error\":{\"code\":\"download_not_found\",\"message\":\"Unknown download\"}}"));

            Subject.RemoveDownload(_connection, "d-movies-1", true);

            _requests.Should().ContainSingle();
        }

        [Test]
        public void should_not_return_download_twice_if_queue_shifts_between_pages()
        {
            GivenResponses(
                (HttpStatusCode.OK, "{\"items\":[{\"id\":\"d-1\",\"state\":\"queued\"},{\"id\":\"d-2\",\"state\":\"queued\"}],\"total\":3}"),
                (HttpStatusCode.OK, "{\"items\":[{\"id\":\"d-2\",\"state\":\"queued\"},{\"id\":\"d-3\",\"state\":\"queued\"}],\"total\":3}"));

            Subject.GetDownloads(_connection, "movies").Select(d => d.Id).Should().Equal("d-1", "d-2", "d-3");
            _requests.Should().HaveCount(2);
            _requests[1].Url.Query.Should().Contain("offset=2");
        }

        [Test]
        public void should_stop_reading_downloads_after_page_limit()
        {
            GivenResponses((HttpStatusCode.OK, "{\"items\":[{\"state\":\"queued\"}],\"total\":1000000}"));

            Subject.GetDownloads(_connection, "movies").Should().HaveCount(20);
            _requests.Should().HaveCount(20);
            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_reject_download_list_without_items()
        {
            GivenResponses((HttpStatusCode.OK, "{\"total\":0,\"downloader_connected\":true}"));

            var ex = Assert.Throws<DdlApiException>(() => Subject.GetDownloads(_connection, "movies"));

            ex.Code.Should().Be(DdlApiException.InvalidResponseCode);
            ex.IsTransient.Should().BeFalse();
        }

        [Test]
        public void should_reject_unreadable_success_response()
        {
            GivenResponses((HttpStatusCode.OK, "not json"));

            var ex = Assert.Throws<DdlApiException>(() => Subject.GetInfo(_connection));

            ex.Code.Should().Be("invalid_response");
        }

        [Test]
        public void should_report_unreachable_server_as_transient()
        {
            Mocker.GetMock<IHttpClient>()
                .Setup(s => s.Execute(It.IsAny<HttpRequest>()))
                .Throws(new WebException("Connection refused", WebExceptionStatus.ConnectFailure));

            var ex = Assert.Throws<DdlApiException>(() => Subject.GetDownloads(_connection, "tv"));

            ex.Code.Should().Be(DdlApiException.UnreachableCode);
            ex.IsTransient.Should().BeTrue();
        }

        [TestCase(HttpStatusCode.ServiceUnavailable, true)]
        [TestCase(HttpStatusCode.InternalServerError, true)]
        [TestCase(HttpStatusCode.TooManyRequests, true)]
        [TestCase(HttpStatusCode.Unauthorized, false)]
        [TestCase(HttpStatusCode.Forbidden, false)]
        [TestCase(HttpStatusCode.NotFound, false)]
        [TestCase(HttpStatusCode.BadRequest, false)]
        public void should_only_treat_temporary_errors_as_transient(HttpStatusCode status, bool transient)
        {
            new DdlApiException(status, "x", "y").IsTransient.Should().Be(transient);
        }

        [TestCase("http://ddl.local:8080", "/api/v1", "http://ddl.local:8080/api/v1")]
        [TestCase("http://ddl.local:8080/", "api/v1/", "http://ddl.local:8080/api/v1")]
        [TestCase("http://ddl.local:8080/ddl", "/custom", "http://ddl.local:8080/ddl/custom")]
        [TestCase("http://ddl.local:8080", "", "http://ddl.local:8080")]
        [TestCase("http://ddl.local:8080", null, "http://ddl.local:8080")]
        public void should_join_base_url_and_api_path(string baseUrl, string apiPath, string expected)
        {
            new DdlApiConnection(baseUrl, apiPath, "secret").ApiUrl.Should().Be(expected);
        }

        [TestCase("1.0.0", true)]
        [TestCase("1.7.1", true)]
        [TestCase("0.9.0", false)]
        [TestCase("2.0.0", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void should_check_api_major_version(string version, bool supported)
        {
            DdlApiProxy.IsSupportedApiVersion(version).Should().Be(supported);
        }
    }
}
