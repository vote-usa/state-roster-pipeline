using System.Data;
using FluentMigrator;

namespace StateBallot.Staging.Migrations;

/// <summary>The elections a normalize job asked for, and that its pass was limited to. None means every election.</summary>
[Migration(17, "Chosen elections on jobs and passes")]
public sealed class M017_ChosenElections : Migration
{
    public override void Up()
    {
        foreach (var (table, key, parent) in Tables)
        {
            Create.Table(table)
                .WithColumn(key).AsInt32().NotNullable().PrimaryKey()
                .WithColumn("ElectionId").AsInt32().NotNullable().PrimaryKey();
            Create.ForeignKey($"fk_{table.ToLowerInvariant()}_{parent.ToLowerInvariant()}")
                .FromTable(table).ForeignColumn(key)
                .ToTable(parent).PrimaryColumn(key)
                .OnDelete(Rule.Cascade);
            Create.ForeignKey($"fk_{table.ToLowerInvariant()}_election")
                .FromTable(table).ForeignColumn("ElectionId")
                .ToTable("Elections").PrimaryColumn("ElectionId")
                .OnDelete(Rule.Cascade);
        }
    }

    public override void Down()
    {
        foreach (var (table, _, _) in Tables)
            Delete.Table(table);
    }

    private static readonly (string Table, string Key, string Parent)[] Tables =
    [
        ("JobElections", "JobId", "Jobs"),
        ("PassElections", "PassId", "CollectionPasses"),
    ];
}
