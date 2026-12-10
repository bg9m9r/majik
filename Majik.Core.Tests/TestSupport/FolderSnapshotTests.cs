using FluentAssertions;
using Majik.TestSupport;
using Xunit;

namespace Majik.Core.Tests.TestSupport;

/// <summary>
/// #4898 — the per-record snapshots (the OpenAPI contract and the JSON card
/// parity golden) fail on every kind of unrecorded change.
/// </summary>
[Trait("Category", "Guard")]
public sealed class FolderSnapshotTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("majik-snapshot-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static Dictionary<string, string> Records(params (string Name, string Text)[] files) =>
        files.ToDictionary(f => f.Name, f => f.Text, StringComparer.Ordinal);

    [Fact]
    public void AWrittenSnapshot_HasNoDifference_WhateverItsLineEndings()
    {
        var records = Records(("a.json", "{\n}\n"), ("sub/b.json", "{}\n"));
        FolderSnapshot.Write(_folder, records);
        File.WriteAllText(Path.Combine(_folder, "a.json"), "{\r\n}\r\n");

        FolderSnapshot.Differences(_folder, records).Should().BeEmpty();
    }

    [Fact]
    public void AChangedANewAndAGoneRecord_AreEachADifference()
    {
        FolderSnapshot.Write(_folder, Records(("changed.json", "1\n"), ("gone.json", "{}\n")));

        FolderSnapshot.Differences(_folder, Records(("changed.json", "2\n"), ("new.json", "{}\n")))
            .Should().Equal(
                "changed.json: line 1 is now \"2\", the snapshot has \"1\"",
                "gone.json: in the snapshot, but there is no such record any more",
                "new.json: not in the snapshot");
    }

    [Fact]
    public void Writing_RemovesTheRecordsThatAreGone()
    {
        FolderSnapshot.Write(_folder, Records(("sub/gone.json", "{}\n")));

        FolderSnapshot.Write(_folder, Records(("kept.json", "{}\n")));

        File.Exists(Path.Combine(_folder, "sub", "gone.json")).Should().BeFalse();
    }

    [Fact]
    public void NamesThatDifferOnlyInCase_AreRefused()
    {
        var write = () => FolderSnapshot.Write(_folder, Records(("A.json", "{}\n"), ("a.json", "{}\n")));

        write.Should().Throw<InvalidOperationException>().WithMessage("*differ only in case*");
    }
}
