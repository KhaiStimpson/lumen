using Lumen.App.Diff.Outline;

namespace Lumen.App.Tests;

/// <summary>The brace/indentation structure reader behind outlining and the sticky header.</summary>
public sealed class CodeStructureTests
{
    private static string Names(CodeStructure structure, int line) =>
        string.Join(" › ", structure.EnclosingScopes(line).Select(s => s.Name));

    [Fact]
    public void CSharpTypesMembersAndBlocksFoldAndNameTheirScope()
    {
        const string code = """
            using System;
            using System.Linq;
            using System.Text;

            namespace Shop.Web.Services
            {
                /// <summary>
                /// Totals orders.
                /// </summary>
                public sealed class OrderTotals : IOrderTotals
                {
                    private const string Brace = "{ not a block";

                    public int Count { get; private set; }

                    public decimal Total(Order order)
                    {
                        if (order.Lines.Count == 0)
                        {
                            return 0m; // }
                        }

                        return order.Lines.Sum(l => l.Price);
                    }

                    #region Helpers
                    private static decimal Round(decimal value) =>
                        Math.Round(value, 2);
                    #endregion
                }
            }
            """;
        CodeStructure structure = BraceStructureProvider.Read("src/OrderTotals.cs", code);

        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Imports, StartLine: 1, EndLine: 3 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Namespace, Name: "namespace Shop.Web.Services", StartLine: 5, EndLine: 31 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Comment, StartLine: 7, EndLine: 9 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Type, Name: "class OrderTotals", StartLine: 10, EndLine: 30 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Member, Name: "Total()", StartLine: 16, EndLine: 24 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Block, StartLine: 18, EndLine: 21 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Region, Name: "Helpers", StartLine: 26, EndLine: 29 });

        // Braces in strings and comments don't count; a one-line property doesn't fold.
        Assert.DoesNotContain(structure.FoldRanges, r => r.StartLine == 12 || r.StartLine == 14);

        Assert.Equal("class OrderTotals › Total()", Names(structure, 20));
        Assert.Equal("class OrderTotals", Names(structure, 12));
        Assert.Equal("", Names(structure, 2));
    }

    [Fact]
    public void AParameterListOverSeveralLinesIsNamedFromItsFirstLine()
    {
        const string code = """
            public class Exporter
            {
                public Exporter(
                    InvoiceService invoices,
                    ILogger<Exporter> logger)
                {
                    _invoices = invoices;
                }
            }
            """;
        CodeStructure structure = BraceStructureProvider.Read("Exporter.cs", code);
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Member, Name: "Exporter()", StartLine: 3, EndLine: 8 });
        Assert.Equal("class Exporter › Exporter()", Names(structure, 7));
    }

    [Fact]
    public void ALambdaArgumentIsABlockNotAMember()
    {
        const string code = """
            builder.Services.Configure<Options>(options =>
            {
                options.Enabled = true;
            });
            """;
        CodeStructure structure = BraceStructureProvider.Read("Program.cs", code);
        Assert.Equal(StructureKind.Block, structure.Ranges.Single().Kind);
    }

    [Fact]
    public void ScriptsFoldFunctionsClassesAndArrowFunctions()
    {
        const string code = """
            import { a } from './a';
            import { b } from './b';
            import { c } from './c';

            export class Cart {
              add(item) {
                const label = `total: ${item.price}`;
                return label;
              }
            }

            const save = async (order) => {
              await post('/orders', order);
            };

            function refresh() {
              $('#total').text('{');
            }
            """;
        CodeStructure structure = BraceStructureProvider.Read("wwwroot/js/cart.ts", code);

        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Imports, StartLine: 1, EndLine: 3 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Type, Name: "class Cart", StartLine: 5, EndLine: 10 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Member, Name: "add()", StartLine: 6, EndLine: 9 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Member, Name: "save()", StartLine: 12, EndLine: 14 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Member, Name: "refresh()", StartLine: 16, EndLine: 18 });
        Assert.Equal("class Cart › add()", Names(structure, 7));
    }

    [Fact]
    public void StyleSheetsFoldRulesAndMediaBlocks()
    {
        const string code = """
            /* Order lines
               table */
            #order-lines .line-total,
            #order-lines .line-discount {
              text-align: right;
            }

            @media (max-width: 600px) {
              .card {
                padding: 0;
              }
            }
            """;
        CodeStructure structure = BraceStructureProvider.Read("wwwroot/css/site.scss", code);

        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Comment, StartLine: 1, EndLine: 2 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Type, Name: "#order-lines .line-discount", StartLine: 4, EndLine: 6 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Block, Name: "@media (max-width: 600px)", StartLine: 8, EndLine: 12 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Type, Name: ".card", StartLine: 9, EndLine: 11 });
        Assert.Equal(".card", Names(structure, 10));
    }

    [Fact]
    public void RazorFoldsCodeBlocksMarkupAndComments()
    {
        const string code = """
            @page
            @model EditModel
            @* The order's lines:
               one row each *@
            <table class="table">
                <tbody>
                    @foreach (var line in Model.Lines)
                    {
                        <tr><td>Don't break on apostrophes</td></tr>
                    }
                </tbody>
            </table>

            @code {
                private int Count() => 1;
            }
            """;
        CodeStructure structure = BraceStructureProvider.Read("Pages/Orders/Edit.cshtml", code);

        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Comment, StartLine: 3, EndLine: 4 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Markup, Name: "<table>", StartLine: 5, EndLine: 12 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Markup, Name: "<tbody>", StartLine: 6, EndLine: 11 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Block, StartLine: 7, EndLine: 10 });
        Assert.Contains(structure.Ranges, r => r is { Kind: StructureKind.Type, Name: "@code", StartLine: 14, EndLine: 16 });
        Assert.Equal("@code", Names(structure, 15));
    }

    [Fact]
    public void UnknownLanguagesHaveNoStructure()
    {
        Assert.Empty(BraceStructureProvider.Read("README.md", "# Title\n{\n}\n").Ranges);
        Assert.Empty(BraceStructureProvider.Read("a.cs", "").Ranges);
    }
}
