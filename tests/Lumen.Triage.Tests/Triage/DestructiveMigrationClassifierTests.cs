using Lumen.Domain;
using Lumen.Triage.Tests.Support;

namespace Lumen.Triage.Tests.Triage;

public class DestructiveMigrationClassifierTests
{
    private const string Path = "src/Data/Migrations/20260101_Invoices.cs";

    private static string Migration(string up) => $$"""
        using Microsoft.EntityFrameworkCore.Migrations;

        namespace Shop.Data.Migrations;

        public partial class Invoices : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
            {
                migrationBuilder.AddColumn<string>(
                    name: "Notes",
                    table: "Invoices",
                    nullable: true);
        {{up}}
            }

            protected override void Down(MigrationBuilder migrationBuilder)
            {
                migrationBuilder.DropColumn(name: "Notes", table: "Invoices");
            }
        }
        """;

    private static IReadOnlyList<HunkTriage> Added(string up) =>
        TriageHarness.Run(new TestFile(Path, null, Migration(up))).Hunks;

    [Fact]
    public void DropColumnIsCriticalAndTheRestStaysSkip()
    {
        IReadOnlyList<HunkTriage> hunks = Added("""
                    migrationBuilder.DropColumn(
                        name: "Total",
                        table: "Invoices");
            """);

        HunkTriage critical = Assert.Single(hunks, h => h.Fold == FoldKind.Open);
        Assert.Equal(["drops column `Invoices.Total`"], critical.Reasons);
        int line = TestDiffs.LineOf(Migration("migrationBuilder.DropColumn("), "migrationBuilder.DropColumn(");
        Assert.Equal((line, line + 2), (critical.NewStart, critical.NewEnd));
        Assert.All(hunks.Where(h => h != critical), h => Assert.Equal((ChangeClass.Generated, FoldKind.Mechanical), (h.Class, h.Fold)));
    }

    [Theory]
    [InlineData("migrationBuilder.DropTable(name: \"Payments\");", "drops table `Payments`")]
    [InlineData("migrationBuilder.RenameColumn(name: \"Total\", table: \"Invoices\", newName: \"Amount\");", "renames column `Invoices.Total` to `Amount`")]
    [InlineData("migrationBuilder.RenameTable(name: \"Invoices\", newName: \"Bills\");", "renames table `Invoices` to `Bills`")]
    [InlineData("migrationBuilder.Sql(\"UPDATE Invoices SET Total = 0\");", "runs raw SQL")]
    [InlineData("migrationBuilder.DeleteData(table: \"Plans\", keyColumn: \"Id\", keyValue: 3);", "deletes rows from `Plans`")]
    [InlineData("migrationBuilder.AlterColumn<string>(name: \"Code\", table: \"Invoices\", maxLength: 20, oldMaxLength: 100);", "narrows column `Invoices.Code` to 20 characters")]
    [InlineData("migrationBuilder.AlterColumn<int>(name: \"Qty\", table: \"Lines\", type: \"int\", oldType: \"bigint\");", "changes column `Lines.Qty` from `bigint` to `int`")]
    [InlineData("migrationBuilder.AlterColumn<string>(name: \"Email\", table: \"Users\", nullable: false, oldNullable: true);", "makes column `Users.Email` required")]
    public void DestructiveOperationsAreCriticalInWords(string statement, string reason)
    {
        HunkTriage critical = Assert.Single(Added("        " + statement), h => h.Fold == FoldKind.Open);

        Assert.Equal([reason], critical.Reasons);
    }

    [Fact]
    public void WideningAlterColumnIsNotCritical()
    {
        IReadOnlyList<HunkTriage> hunks = Added("        migrationBuilder.AlterColumn<string>(name: \"Code\", table: \"Invoices\", maxLength: 200, oldMaxLength: 100);");

        Assert.DoesNotContain(hunks, h => h.Fold == FoldKind.Open);
    }

    [Fact]
    public void DropsInDownAreNotCritical()
    {
        IReadOnlyList<HunkTriage> hunks = Added(string.Empty);

        Assert.All(hunks, h => Assert.Equal((ChangeClass.Generated, FoldKind.Mechanical), (h.Class, h.Fold)));
    }

    [Fact]
    public void AddedMigrationWorksWithoutLoadedSources()
    {
        string diff = TriageHarness.Diff(Path, null, Migration("        migrationBuilder.DropTable(name: \"Payments\");"));

        IReadOnlyList<HunkTriage> hunks = Lumen.Code.Triage.RoslynTriage.CreatePipeline().Run(TestDiffs.Snapshot(diff)).Hunks;

        Assert.Contains(hunks, h => h.Fold == FoldKind.Open && h.Reasons.SequenceEqual(["drops table `Payments`"]));
    }
}
