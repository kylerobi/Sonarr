using FluentMigrator;
using NzbDrone.Core.Datastore.Migration.Framework;

namespace NzbDrone.Core.Datastore.Migration
{
    // Numbered far above upstream Sonarr's migrations so a later upstream migration never takes its number
    [Migration(10001)]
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
