using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.Download.Pending;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Delay;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Download.Pending.PendingReleaseServiceTests
{
    [TestFixture]
    public class PendingReleaseServiceFixture : CoreTest<PendingReleaseService>
    {
        private void GivenPendingRelease()
        {
            Mocker.GetMock<IPendingReleaseRepository>()
                              .Setup(v => v.All())
                              .Returns(new List<PendingRelease>
                              {
                                  new PendingRelease { Release = new ReleaseInfo { IndexerId = 1 } }
                              });
        }

        [Test]
        public void should_not_ignore_pending_items_from_available_indexer()
        {
            Mocker.GetMock<IIndexerStatusService>()
                .Setup(v => v.GetBlockedProviders())
                .Returns(new List<IndexerStatus>());

            GivenPendingRelease();

            var results = Subject.GetPending();

            results.Should().NotBeEmpty();
            Mocker.GetMock<IMakeDownloadDecision>()
                  .Verify(v => v.GetRssDecision(It.Is<List<ReleaseInfo>>(d => d.Count == 0), It.IsAny<bool>()), Times.Never());
        }

        [Test]
        public void should_ignore_pending_items_from_unavailable_indexer()
        {
            Mocker.GetMock<IIndexerStatusService>()
                .Setup(v => v.GetBlockedProviders())
                .Returns(new List<IndexerStatus> { new IndexerStatus { ProviderId = 1, DisabledTill = DateTime.UtcNow.AddHours(2) } });

            GivenPendingRelease();

            var results = Subject.GetPending();

            results.Should().BeEmpty();
        }

        [TestCase(DownloadProtocol.Usenet, 120)]
        [TestCase(DownloadProtocol.Torrent, 0)]
        [TestCase(DownloadProtocol.DirectDownload, 0)]
        public void should_only_apply_minimum_age_to_usenet_releases_in_pending_queue(DownloadProtocol protocol, int expectedDelay)
        {
            var publishDate = DateTime.UtcNow;
            var movie = new Movie { Id = 1, Tags = new HashSet<int>(), QualityProfile = new QualityProfile { Items = Qualities.QualityFixture.GetDefaultQualities() } };

            Mocker.GetMock<IPendingReleaseRepository>()
                .Setup(v => v.WithoutFallback())
                .Returns(new List<PendingRelease>
                {
                    new PendingRelease
                    {
                        MovieId = movie.Id,
                        Title = "Movie.Title.2024.720p.WEB-GROUP",
                        ParsedMovieInfo = new ParsedMovieInfo { Languages = new List<Language> { Language.English } },
                        Release = new ReleaseInfo { DownloadProtocol = protocol, PublishDate = publishDate }
                    }
                });

            Mocker.GetMock<IMovieService>()
                .Setup(v => v.GetMovies(It.IsAny<IEnumerable<int>>()))
                .Returns(new List<Movie> { movie });

            Mocker.GetMock<IDelayProfileService>()
                .Setup(v => v.AllForTags(It.IsAny<HashSet<int>>()))
                .Returns(new List<DelayProfile> { new DelayProfile() });

            Mocker.GetMock<IDelayProfileService>()
                .Setup(v => v.BestForTags(It.IsAny<HashSet<int>>()))
                .Returns(new DelayProfile());

            Mocker.GetMock<IConfigService>()
                .SetupGet(v => v.MinimumAge)
                .Returns(120);

            var queueItem = Subject.GetPendingQueue().Single();

            queueItem.EstimatedCompletionTime.Should().Be(publishDate.AddMinutes(expectedDelay));
        }
    }
}
