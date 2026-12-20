using FluentMigrator;
using NzbDrone.Core.Datastore.Migration.Framework;

namespace NzbDrone.Core.Datastore.Migration
{
    [Migration(244)]
    public class add_direct_download_protocol : NzbDroneMigrationBase
    {
        protected override void MainDbUpgrade()
        {
            Alter.Table("DelayProfiles")
                .AddColumn("EnableDirectDownload").AsBoolean().NotNullable().WithDefaultValue(true)
                .AddColumn("DirectDownloadDelay").AsInt32().NotNullable().WithDefaultValue(0);

            // Direct download releases are blocklisted by their GUID, distinct releases can share a title and date
            Alter.Table("Blocklist").AddColumn("Guid").AsString().Nullable();

            Update.Table("DelayProfiles").Set(new { EnableDirectDownload = false }).Where(new { EnableUsenet = false });
            Update.Table("DelayProfiles").Set(new { EnableDirectDownload = false }).Where(new { EnableTorrent = false });
        }
    }
}
