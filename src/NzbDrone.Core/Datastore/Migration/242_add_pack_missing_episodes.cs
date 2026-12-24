using FluentMigrator;
using NzbDrone.Core.Datastore.Migration.Framework;

namespace NzbDrone.Core.Datastore.Migration
{
    [Migration(242)]
    public class add_pack_missing_episodes : NzbDroneMigrationBase
    {
        protected override void MainDbUpgrade()
        {
            Create.TableForModel("PackMissingEpisodes")
                .WithColumn("SeriesId").AsInt32().Indexed()
                .WithColumn("ReleaseTitle").AsString()
                .WithColumn("EpisodeIds").AsString()
                .WithColumn("Date").AsDateTimeOffset();
        }
    }
}
