using System.Data;
using FluentMigrator;

namespace StateBallot.Staging.Migrations;

/// <summary>
/// Elections as collectors discover them, each with the series it recurs in and the mapping group its
/// candidates are built with; which captures showed each one; and the election each run is for.
/// </summary>
[Migration(16, "Elections")]
public sealed class M016_Elections : Migration
{
    public override void Up()
    {
        Create.Table("Elections")
            .WithColumn("ElectionId").AsInt32().NotNullable().PrimaryKey().Identity()
            .WithColumn("StateCode").AsAnsiString(2).NotNullable()
            .WithColumn("ElectionDate").AsDate().NotNullable()
            .WithColumn("SourceElectionId").AsAnsiString(50).NotNullable()
            .WithColumn("ElectionType").AsAnsiString(50).NotNullable().WithDefaultValue("")
            .WithColumn("ElectionName").AsAnsiString(255).NotNullable().WithDefaultValue("")
            .WithColumn("SeriesKey").AsAnsiString(100).NotNullable()
            .WithColumn("MappingGroupId").AsInt32().Nullable()
            .WithColumn("MappingGroupSource").AsAnsiString(16).Nullable()
            // the retrieves that showed it; no foreign key, so an election outlives its retrieves' rows
            .WithColumn("FirstCaptureId").AsInt32().Nullable()
            .WithColumn("LastCaptureId").AsInt32().Nullable()
            .WithColumn("CreatedAt").AsDateTime().NotNullable()
            .WithColumn("UpdatedAt").AsDateTime().NotNullable();

        Create.Index("ux_elections_identity").OnTable("Elections")
            .OnColumn("StateCode").Ascending()
            .OnColumn("ElectionDate").Ascending()
            .OnColumn("SourceElectionId").Ascending()
            .WithOptions().Unique();

        Create.Index("ix_elections_series").OnTable("Elections")
            .OnColumn("SeriesKey").Ascending()
            .OnColumn("ElectionDate").Ascending();

        Create.ForeignKey("fk_elections_mappinggroup")
            .FromTable("Elections").ForeignColumn("MappingGroupId")
            .ToTable("MappingGroups").PrimaryColumn("MappingGroupId")
            .OnDelete(Rule.SetNull);

        Create.Table("CaptureElections")
            .WithColumn("CaptureId").AsInt32().NotNullable().PrimaryKey()
            .WithColumn("ElectionId").AsInt32().NotNullable().PrimaryKey();
        Create.ForeignKey("fk_captureelections_capture")
            .FromTable("CaptureElections").ForeignColumn("CaptureId")
            .ToTable("Captures").PrimaryColumn("CaptureId")
            .OnDelete(Rule.Cascade);
        Create.ForeignKey("fk_captureelections_election")
            .FromTable("CaptureElections").ForeignColumn("ElectionId")
            .ToTable("Elections").PrimaryColumn("ElectionId")
            .OnDelete(Rule.Cascade);

        Alter.Table("Runs").AddColumn("ElectionId").AsInt32().Nullable();
        Create.ForeignKey("fk_runs_election")
            .FromTable("Runs").ForeignColumn("ElectionId")
            .ToTable("Elections").PrimaryColumn("ElectionId")
            .OnDelete(Rule.SetNull);
    }

    public override void Down()
    {
        Delete.ForeignKey("fk_runs_election").OnTable("Runs");
        Delete.Column("ElectionId").FromTable("Runs");
        Delete.Table("CaptureElections");
        Delete.Table("Elections");
    }
}
