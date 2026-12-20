using System;
using System.Collections.Generic;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Blocklisting;
using NzbDrone.Core.Download;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Blocklisting
{
    [TestFixture]
    public class BlocklistServiceFixture : CoreTest<BlocklistService>
    {
        private readonly DateTime _publishDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private DownloadFailedEvent _event;

        [SetUp]
        public void Setup()
        {
            _event = new DownloadFailedEvent
            {
                MovieId = 69,
                Quality = new QualityModel(),
                SourceTitle = "series.title.s01e01",
                DownloadClient = "SabnzbdClient",
                DownloadId = "Sabnzbd_nzo_2dfh73k"
            };

            _event.Data.Add("publishedDate", DateTime.UtcNow.ToString("s") + "Z");
            _event.Data.Add("size", "1000");
            _event.Data.Add("indexer", "nzbs.org");
            _event.Data.Add("protocol", "1");
            _event.Data.Add("message", "Marked as failed");
        }

        [Test]
        public void should_add_to_repository()
        {
            Subject.Handle(_event);

            Mocker.GetMock<IBlocklistRepository>()
                .Verify(v => v.Insert(It.Is<Blocklist>(b => b.MovieId == _event.MovieId)), Times.Once());
        }

        [Test]
        public void should_add_to_repository_missing_size_and_protocol()
        {
            Subject.Handle(_event);

            _event.Data.Remove("size");
            _event.Data.Remove("protocol");

            Mocker.GetMock<IBlocklistRepository>()
                .Verify(v => v.Insert(It.Is<Blocklist>(b => b.MovieId == _event.MovieId)), Times.Once());
        }

        private void GivenBlocklisted(DownloadProtocol protocol, string guid = null)
        {
            Mocker.GetMock<IBlocklistRepository>()
                .Setup(s => s.BlocklistedByTitle(69, "movie.title.2024"))
                .Returns(new List<Blocklist>
                {
                    new Blocklist
                    {
                        MovieId = 69,
                        SourceTitle = "movie.title.2024",
                        Indexer = "Indexer",
                        PublishedDate = _publishDate,
                        Protocol = protocol,
                        Guid = guid
                    }
                });
        }

        [Test]
        public void should_be_blocklisted_if_direct_download_release_matches()
        {
            GivenBlocklisted(DownloadProtocol.DirectDownload);

            var release = new ReleaseInfo { Title = "movie.title.2024", Indexer = "Indexer", PublishDate = _publishDate, DownloadProtocol = DownloadProtocol.DirectDownload };

            Subject.Blocklisted(69, release).Should().BeTrue();
        }

        [Test]
        public void should_be_blocklisted_if_direct_download_guid_matches()
        {
            GivenBlocklisted(DownloadProtocol.DirectDownload, "DdlApi-1");

            var release = new ReleaseInfo { Title = "movie.title.2024", Guid = "DdlApi-1", Indexer = "Indexer", PublishDate = _publishDate, DownloadProtocol = DownloadProtocol.DirectDownload };

            Subject.Blocklisted(69, release).Should().BeTrue();
        }

        [Test]
        public void should_not_be_blocklisted_if_direct_download_guid_differs()
        {
            GivenBlocklisted(DownloadProtocol.DirectDownload, "DdlApi-1");

            var release = new ReleaseInfo { Title = "movie.title.2024", Guid = "DdlApi-2", Indexer = "Indexer", PublishDate = _publishDate, DownloadProtocol = DownloadProtocol.DirectDownload };

            Subject.Blocklisted(69, release).Should().BeFalse();
        }

        [Test]
        public void should_store_guid_of_failed_direct_download()
        {
            _event.Data["protocol"] = ((int)DownloadProtocol.DirectDownload).ToString();
            _event.Data["guid"] = "DdlApi-1";

            Subject.Handle(_event);

            Mocker.GetMock<IBlocklistRepository>()
                .Verify(v => v.Insert(It.Is<Blocklist>(b => b.Guid == "DdlApi-1")), Times.Once());
        }

        [Test]
        public void should_not_be_blocklisted_if_protocol_differs()
        {
            GivenBlocklisted(DownloadProtocol.Usenet);

            var release = new ReleaseInfo { Title = "movie.title.2024", Indexer = "Indexer", PublishDate = _publishDate, DownloadProtocol = DownloadProtocol.DirectDownload };

            Subject.Blocklisted(69, release).Should().BeFalse();
        }
    }
}
