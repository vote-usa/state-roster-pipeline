using System.Data;
using FluentMigrator;

namespace StateBallot.Staging.Migrations;

/// <summary>
/// Versioned header maps. A group's mapping is saved as numbered versions instead of being
/// overwritten, so TargetMappings hang off a version, not the group. A group's existing mapping
/// becomes its version 1. Inputs name the extracted table they read, and each version records
/// the source columns marked ignored.
/// </summary>
[Migration(13, "Mapping versions")]
public sealed class M013_MappingVersions : Migration
{
    public override void Up()
    {
        Create.Table("MappingVersions")
            .WithColumn("MappingVersionId").AsInt32().NotNullable().PrimaryKey().Identity()
            .WithColumn("MappingGroupId").AsInt32().NotNullable()
            .WithColumn("Version").AsInt32().NotNullable()
            // the retrieve the mapping was made against; no foreign key, so a version outlives its retrieve's row
            .WithColumn("CaptureId").AsInt32().Nullable()
            .WithColumn("SavedBy").AsAnsiString(100).NotNullable().WithDefaultValue("")
            .WithColumn("Note").AsCustom("TEXT").Nullable()
            .WithColumn("CreatedAt").AsDateTime().NotNullable();

        Create.ForeignKey("fk_mappingversions_group")
            .FromTable("MappingVersions").ForeignColumn("MappingGroupId")
            .ToTable("MappingGroups").PrimaryColumn("MappingGroupId")
            .OnDelete(Rule.Cascade);

        Create.Index("ux_mappingversions_version").OnTable("MappingVersions")
            .OnColumn("MappingGroupId").Ascending()
            .OnColumn("Version").Ascending()
            .WithOptions().Unique();

        Alter.Table("TargetMappings").AddColumn("MappingVersionId").AsInt32().Nullable();

        Execute.Sql(
            """
            INSERT INTO MappingVersions (MappingGroupId, Version, SavedBy, Note, CreatedAt)
            SELECT g.MappingGroupId, 1, '', 'Saved before mappings had versions', g.UpdatedAt
            FROM MappingGroups g
            WHERE EXISTS (SELECT 1 FROM TargetMappings t WHERE t.MappingGroupId = g.MappingGroupId);

            UPDATE TargetMappings t
            JOIN MappingVersions v ON v.MappingGroupId = t.MappingGroupId
            SET t.MappingVersionId = v.MappingVersionId;
            """);

        Delete.ForeignKey("fk_targetmappings_group").OnTable("TargetMappings");
        Delete.Index("ux_targetmappings_target").OnTable("TargetMappings");
        Delete.Column("MappingGroupId").FromTable("TargetMappings");
        Alter.Column("MappingVersionId").OnTable("TargetMappings").AsInt32().NotNullable();

        Create.ForeignKey("fk_targetmappings_version")
            .FromTable("TargetMappings").ForeignColumn("MappingVersionId")
            .ToTable("MappingVersions").PrimaryColumn("MappingVersionId")
            .OnDelete(Rule.Cascade);

        Create.Index("ux_targetmappings_target").OnTable("TargetMappings")
            .OnColumn("MappingVersionId").Ascending()
            .OnColumn("TargetColumn").Ascending()
            .WithOptions().Unique();

        Alter.Table("MappingInputs").AddColumn("SourceTable").AsAnsiString(255).Nullable();

        Create.Table("IgnoredColumns")
            .WithColumn("IgnoredColumnId").AsInt32().NotNullable().PrimaryKey().Identity()
            .WithColumn("MappingVersionId").AsInt32().NotNullable()
            .WithColumn("SourceTable").AsAnsiString(255).Nullable()
            .WithColumn("SourceColumn").AsAnsiString(255).NotNullable()
            .WithColumn("Position").AsInt32().NotNullable();

        Create.ForeignKey("fk_ignoredcolumns_version")
            .FromTable("IgnoredColumns").ForeignColumn("MappingVersionId")
            .ToTable("MappingVersions").PrimaryColumn("MappingVersionId")
            .OnDelete(Rule.Cascade);
    }

    /// <summary>Keeps each group's newest version as its mapping and drops the rest, with the ignored columns.</summary>
    public override void Down()
    {
        Delete.Table("IgnoredColumns");
        Delete.Column("SourceTable").FromTable("MappingInputs");

        Execute.Sql(
            """
            DELETE t FROM TargetMappings t
            JOIN MappingVersions v ON v.MappingVersionId = t.MappingVersionId
            WHERE v.Version < (SELECT m.Latest FROM (
                SELECT MappingGroupId, MAX(Version) AS Latest FROM MappingVersions GROUP BY MappingGroupId) m
                WHERE m.MappingGroupId = v.MappingGroupId);
            """);

        Alter.Table("TargetMappings").AddColumn("MappingGroupId").AsInt32().Nullable();
        Execute.Sql(
            """
            UPDATE TargetMappings t
            JOIN MappingVersions v ON v.MappingVersionId = t.MappingVersionId
            SET t.MappingGroupId = v.MappingGroupId;
            """);

        Delete.ForeignKey("fk_targetmappings_version").OnTable("TargetMappings");
        Delete.Index("ux_targetmappings_target").OnTable("TargetMappings");
        Delete.Column("MappingVersionId").FromTable("TargetMappings");
        Alter.Column("MappingGroupId").OnTable("TargetMappings").AsInt32().NotNullable();

        Create.ForeignKey("fk_targetmappings_group")
            .FromTable("TargetMappings").ForeignColumn("MappingGroupId")
            .ToTable("MappingGroups").PrimaryColumn("MappingGroupId")
            .OnDelete(Rule.Cascade);
        Create.Index("ux_targetmappings_target").OnTable("TargetMappings")
            .OnColumn("MappingGroupId").Ascending()
            .OnColumn("TargetColumn").Ascending()
            .WithOptions().Unique();

        Delete.Table("MappingVersions");
    }
}
