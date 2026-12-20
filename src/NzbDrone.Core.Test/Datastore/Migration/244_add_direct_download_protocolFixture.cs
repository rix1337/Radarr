using System.Linq;
using Dapper;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Datastore.Migration;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Datastore.Migration
{
    [TestFixture]
    public class add_direct_download_protocolFixture : MigrationTest<add_direct_download_protocol>
    {
        [TestCase(true, true, true)]
        [TestCase(true, false, false)]
        [TestCase(false, true, false)]
        public void should_enable_direct_downloads_only_if_usenet_and_torrent_are_enabled(bool enableUsenet, bool enableTorrent, bool expected)
        {
            var db = WithDapperMigrationTestDb(c =>
            {
                c.Insert.IntoTable("DelayProfiles").Row(new
                {
                    EnableUsenet = enableUsenet,
                    EnableTorrent = enableTorrent,
                    PreferredProtocol = 1,
                    UsenetDelay = 60,
                    TorrentDelay = 0,
                    Order = 1,
                    Tags = "[]",
                    BypassIfHighestQuality = false,
                    BypassIfAboveCustomFormatScore = false,
                    MinimumCustomFormatScore = 0
                });
            });

            var profile = db.Query<DelayProfile244>("SELECT \"EnableUsenet\", \"EnableTorrent\", \"EnableDirectDownload\", \"DirectDownloadDelay\" FROM \"DelayProfiles\" WHERE \"UsenetDelay\" = 60").Single();

            profile.EnableUsenet.Should().Be(enableUsenet);
            profile.EnableTorrent.Should().Be(enableTorrent);
            profile.EnableDirectDownload.Should().Be(expected);
            profile.DirectDownloadDelay.Should().Be(0);
        }
    }

    public class DelayProfile244
    {
        public bool EnableUsenet { get; set; }
        public bool EnableTorrent { get; set; }
        public bool EnableDirectDownload { get; set; }
        public int DirectDownloadDelay { get; set; }
    }
}
