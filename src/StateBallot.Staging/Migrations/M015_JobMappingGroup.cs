using System.Data;
using FluentMigrator;

namespace StateBallot.Staging.Migrations;

/// <summary>
/// The mapping group candidates are built with, on jobs and runs, and the group version each run used.
/// Null means the collector's own mapping.
/// </summary>
[Migration(15, "Mapping group on jobs and runs")]
public sealed class M015_JobMappingGroup : Migration
{
    public override void Up()
    {
        foreach (var table in Tables)
        {
            Alter.Table(table).AddColumn("MappingGroupId").AsInt32().Nullable();
            Create.ForeignKey($"fk_{table.ToLowerInvariant()}_mappinggroup")
                .FromTable(table).ForeignColumn("MappingGroupId")
                .ToTable("MappingGroups").PrimaryColumn("MappingGroupId")
                .OnDelete(Rule.SetNull);
        }

        Alter.Table("Runs").AddColumn("MappingVersionId").AsInt32().Nullable();
        Create.ForeignKey("fk_runs_mappingversion")
            .FromTable("Runs").ForeignColumn("MappingVersionId")
            .ToTable("MappingVersions").PrimaryColumn("MappingVersionId")
            .OnDelete(Rule.SetNull);
    }

    public override void Down()
    {
        Delete.ForeignKey("fk_runs_mappingversion").OnTable("Runs");
        Delete.Column("MappingVersionId").FromTable("Runs");

        foreach (var table in Tables)
        {
            Delete.ForeignKey($"fk_{table.ToLowerInvariant()}_mappinggroup").OnTable(table);
            Delete.Column("MappingGroupId").FromTable(table);
        }
    }

    private static readonly string[] Tables = ["Jobs", "Runs"];
}
