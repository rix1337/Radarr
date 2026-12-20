using System;
using System.Collections.Generic;
using System.Linq;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Download.Clients.DdlApi;
using NzbDrone.Core.IndexerSearch.Definitions;

namespace NzbDrone.Core.Indexers.DdlApi
{
    public class DdlApiRequestGenerator : IIndexerRequestGenerator
    {
        private const int MaxPages = 10;

        public DdlApiIndexerSettings Settings { get; set; }
        public int PageSize { get; set; } = 100;

        public Func<IDictionary<string, string>> GetCookies { get; set; }
        public Action<IDictionary<string, string>, DateTime?> CookiesUpdater { get; set; }

        public virtual IndexerPageableRequestChain GetRecentRequests()
        {
            var chain = new IndexerPageableRequestChain();

            chain.Add(GetPagedRequests(new Dictionary<string, object>()));

            return chain;
        }

        public virtual IndexerPageableRequestChain GetSearchRequests(MovieSearchCriteria searchCriteria)
        {
            var chain = new IndexerPageableRequestChain();
            var imdbId = searchCriteria.Movie?.MovieMetadata?.Value?.ImdbId;

            if (imdbId.IsNullOrWhiteSpace())
            {
                return chain;
            }

            chain.Add(GetPagedRequests(new Dictionary<string, object>
            {
                { "imdb_id", imdbId }
            }));

            return chain;
        }

        private IEnumerable<IndexerRequest> GetPagedRequests(Dictionary<string, object> parameters)
        {
            var categoryList = Settings.Categories.Distinct().ToList();

            if (categoryList.Empty())
            {
                yield break;
            }

            for (var page = 0; page < MaxPages; page++)
            {
                var builder = DdlApiProxy.BuildRequest(new DdlApiConnection(Settings.BaseUrl, Settings.ApiPath, Settings.ApiKey), "releases")
                    .AddQueryParam("category", string.Join(",", categoryList));

                foreach (var parameter in parameters)
                {
                    builder.AddQueryParam(parameter.Key, parameter.Value);
                }

                builder.AddQueryParam("offset", page * PageSize)
                    .AddQueryParam("limit", PageSize);

                yield return new IndexerRequest(builder.Build());
            }
        }
    }
}
