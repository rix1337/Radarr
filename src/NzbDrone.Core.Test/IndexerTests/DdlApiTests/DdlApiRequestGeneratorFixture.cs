using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Indexers.DdlApi;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.IndexerTests.DdlApiTests
{
    [TestFixture]
    public class DdlApiRequestGeneratorFixture : CoreTest<DdlApiRequestGenerator>
    {
        private Movie _movie;

        [SetUp]
        public void SetUp()
        {
            Subject.Settings = new DdlApiIndexerSettings
            {
                BaseUrl = "http://ddl.local:8080/",
                ApiPath = "/api/v1",
                ApiKey = "secret",
                Categories = new[] { 2000, 2040 }
            };

            _movie = new Movie
            {
                MovieMetadata = new MovieMetadata { ImdbId = "tt0000001", TmdbId = 1, Title = "Movie Title", Year = 2024 }
            };
        }

        private static Dictionary<string, string> Query(IndexerRequest request)
        {
            return new Uri(request.Url.ToString()).Query.TrimStart('?')
                .Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('='))
                .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        }

        [Test]
        public void should_request_recent_releases_for_all_categories()
        {
            var chain = Subject.GetRecentRequests();

            chain.Tiers.Should().Be(1);
            var request = chain.GetTier(0).First().First();
            request.Url.ToString().Should().StartWith("http://ddl.local:8080/api/v1/releases");
            request.Url.ToString().Should().NotContain("secret");
            request.HttpRequest.Headers.GetSingleValue("X-Api-Key").Should().Be("secret");

            var query = Query(request);
            query["category"].Should().Be("2000,2040");
            query["offset"].Should().Be("0");
            query["limit"].Should().Be("100");
            query.Should().NotContainKey("imdb_id");
        }

        [Test]
        public void should_use_configured_api_path()
        {
            Subject.Settings.ApiPath = "/ddl/api/v1/";

            var request = Subject.GetRecentRequests().GetTier(0).First().First();

            request.Url.ToString().Should().StartWith("http://ddl.local:8080/ddl/api/v1/releases?");
        }

        [Test]
        public void should_search_movies_by_imdb_id()
        {
            var chain = Subject.GetSearchRequests(new MovieSearchCriteria { Movie = _movie });

            chain.Tiers.Should().Be(1);
            var query = Query(chain.GetTier(0).Single().First());
            query["imdb_id"].Should().Be("tt0000001");
            query["category"].Should().Be("2000,2040");
            query["limit"].Should().Be("100");
            query.Should().NotContainKey("q");
        }

        [Test]
        public void should_page_through_results()
        {
            var pages = Subject.GetSearchRequests(new MovieSearchCriteria { Movie = _movie }).GetTier(0).Single().ToList();

            pages.Should().HaveCount(10);
            Query(pages[1])["offset"].Should().Be("100");
            Query(pages[2])["offset"].Should().Be("200");
        }

        [Test]
        public void should_not_search_movies_without_imdb_id()
        {
            _movie.MovieMetadata.Value.ImdbId = null;

            Subject.GetSearchRequests(new MovieSearchCriteria { Movie = _movie }).GetAllTiers().Should().BeEmpty();
        }
    }
}
