using System.Text.Json;
using Lumen.Domain;

namespace Lumen.Analysis.Tests;

public class TriageDomainTests
{
    private static HunkTriage Hunk(string path, ChangeClass cls, FoldKind tier, string? group = null) => new()
    {
        Path = path,
        OldStart = 10,
        OldEnd = 14,
        NewStart = 12,
        NewEnd = 18,
        Class = cls,
        Fold = tier,
        Reasons = ["pure rename `Foo`→`Bar`"],
        ChangedLines = 9,
        GroupId = group,
    };

    [Fact]
    public void HunkTriageRoundTripsThroughJson()
    {
        HunkTriage original = Hunk("src/A.cs", ChangeClass.Rename, FoldKind.Mechanical, "g1");

        string json = JsonSerializer.Serialize(original);
        HunkTriage back = JsonSerializer.Deserialize<HunkTriage>(json)!;

        Assert.Equal(original.Path, back.Path);
        Assert.Equal(original.OldStart, back.OldStart);
        Assert.Equal(original.OldEnd, back.OldEnd);
        Assert.Equal(original.NewStart, back.NewStart);
        Assert.Equal(original.NewEnd, back.NewEnd);
        Assert.Equal(original.Class, back.Class);
        Assert.Equal(original.Fold, back.Fold);
        Assert.Equal(original.Reasons, back.Reasons);
        Assert.Equal(9, back.ChangedLines);
        Assert.Equal("g1", back.GroupId);
    }

    [Fact]
    public void EnumsSerialiseAsNames()
    {
        string json = JsonSerializer.Serialize(Hunk("a.cs", ChangeClass.BehaviourChange, FoldKind.Open));

        Assert.Contains("\"BehaviourChange\"", json);
        Assert.Contains("\"Open\"", json);
    }

    [Fact]
    public void AdditionsAndDeletionsKeepNullSpans()
    {
        HunkTriage added = new HunkTriage
        {
            Path = "New.cs",
            NewStart = 1,
            NewEnd = 30,
            Class = ChangeClass.NewCode,
            Fold = FoldKind.Open,
            Reasons = ["new file"],
        };

        HunkTriage back = JsonSerializer.Deserialize<HunkTriage>(JsonSerializer.Serialize(added))!;

        Assert.Null(back.OldStart);
        Assert.Null(back.OldEnd);
        Assert.Null(back.GroupId);
        Assert.Equal(1, back.NewStart);
        Assert.Equal(30, back.NewEnd);
    }

    [Fact]
    public void TriageGroupRoundTripsWithMembers()
    {
        TriageGroup group = new TriageGroup
        {
            Id = "g1",
            Class = ChangeClass.Rename,
            Title = "Renamed `Foo`→`Bar`",
            Members =
            [
                Hunk("src/A.cs", ChangeClass.Rename, FoldKind.Mechanical, "g1"),
                Hunk("src/B.cs", ChangeClass.Rename, FoldKind.Mechanical, "g1"),
            ],
        };

        TriageGroup back = JsonSerializer.Deserialize<TriageGroup>(JsonSerializer.Serialize(group))!;

        Assert.Equal("g1", back.Id);
        Assert.Equal(ChangeClass.Rename, back.Class);
        Assert.Equal("Renamed `Foo`→`Bar`", back.Title);
        Assert.Equal(["src/A.cs", "src/B.cs"], back.Members.Select(m => m.Path));
        Assert.All(back.Members, m => Assert.Equal("g1", m.GroupId));
    }
}
