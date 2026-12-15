using FluentMigrator;

namespace StateBallot.Staging.Migrations;

/// <summary>
/// A roster URL can name the SourceLinks row it replaces. A retrieve then fetches the roster URL
/// in place of that link's seeded URL. The version table keeps the choice so a revert restores it.
/// </summary>
[Migration(15, "Region URLs replace source links")]
public sealed class M015_RegionUrlLinks : Migration
{
    public override void Up()
    {
        foreach (var table in new[] { "RegionUrls", "RegionUrlVersions" })
        {
            // a SourceLinks LinkKey, or null for a URL kept only for people to read
            Alter.Table(table).AddColumn("LinkKey").AsAnsiString(64).Nullable();
            // the SourceLinks Variant, empty when the key has one URL
            Alter.Table(table).AddColumn("LinkVariant").AsAnsiString(32).NotNullable().WithDefaultValue("");
        }
    }

    public override void Down()
    {
        foreach (var table in new[] { "RegionUrls", "RegionUrlVersions" })
        {
            Delete.Column("LinkVariant").FromTable(table);
            Delete.Column("LinkKey").FromTable(table);
        }
    }
}
