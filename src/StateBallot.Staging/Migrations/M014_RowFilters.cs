using System.Data;
using FluentMigrator;

namespace StateBallot.Staging.Migrations;

/// <summary>Row filters: each header map version records which source rows are candidates.</summary>
[Migration(14, "Row filters")]
public sealed class M014_RowFilters : Migration
{
    public override void Up()
    {
        Create.Table("RowFilters")
            .WithColumn("RowFilterId").AsInt32().NotNullable().PrimaryKey().Identity()
            .WithColumn("MappingVersionId").AsInt32().NotNullable()
            .WithColumn("SourceTable").AsAnsiString(255).Nullable()
            .WithColumn("SourceColumn").AsAnsiString(255).NotNullable()
            .WithColumn("Operator").AsAnsiString(32).NotNullable()
            .WithColumn("Value").AsCustom("TEXT").Nullable()
            .WithColumn("Position").AsInt32().NotNullable();

        Create.ForeignKey("fk_rowfilters_version")
            .FromTable("RowFilters").ForeignColumn("MappingVersionId")
            .ToTable("MappingVersions").PrimaryColumn("MappingVersionId")
            .OnDelete(Rule.Cascade);
    }

    public override void Down() => Delete.Table("RowFilters");
}
