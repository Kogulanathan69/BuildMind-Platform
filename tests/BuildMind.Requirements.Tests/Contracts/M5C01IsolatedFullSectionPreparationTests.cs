using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Requirements.Tests.Fixtures;
using Xunit;

namespace BuildMind.Requirements.Tests.Contracts;

public sealed class M5C01IsolatedFullSectionPreparationTests
{
    private static RequirementRevisionDto Baseline() => new(SyntheticRequirementFixtures.Revision());

    [Fact]
    public void Spaces_PreservesUntouchedSections()
    {
        var before = Baseline();
        var submitted = M5C01IsolatedSectionComposer.Spaces(before,
            new(before.RevisionId, before.CatalogueVersion, [new("SPACE_A", null)]));
        Assert.Equal(before.RevisionId, submitted.ExpectedRevisionId);
        Assert.Equal(before.GroundFloorRooms, submitted.GroundFloorRooms);
        Assert.Equal(before.Relationships, submitted.Relationships);
        Assert.Equal(before.DesignMethod, submitted.DesignMethod);
        Assert.Single(submitted.AdditionalSpaces);
    }

    [Fact]
    public void Relationships_PreservesUntouchedSections()
    {
        var before = Baseline();
        var submitted = M5C01IsolatedSectionComposer.Relationships(before,
            new(before.RevisionId, before.CatalogueVersion, []));
        Assert.Equal(before.GroundFloorRooms, submitted.GroundFloorRooms);
        Assert.Equal(before.AdditionalSpaces, submitted.AdditionalSpaces);
        Assert.Equal(before.DesignMethod, submitted.DesignMethod);
        Assert.Empty(submitted.Relationships);
    }

    [Fact]
    public void DesignMethod_PreservesUntouchedSections()
    {
        var before = Baseline();
        var submitted = M5C01IsolatedSectionComposer.DesignMethod(before,
            new(before.RevisionId, before.CatalogueVersion, null));
        Assert.Equal(before.GroundFloorRooms, submitted.GroundFloorRooms);
        Assert.Equal(before.AdditionalSpaces, submitted.AdditionalSpaces);
        Assert.Equal(before.Relationships, submitted.Relationships);
        Assert.Null(submitted.DesignMethod);
    }

    [Fact]
    public void Spaces_RejectsStaleRevision()
    {
        var before = Baseline();
        Assert.Throws<M5C01StaleSectionException>(() => M5C01IsolatedSectionComposer.Spaces(before,
            new(Guid.NewGuid(), before.CatalogueVersion, [])));
    }

    [Fact]
    public void Relationships_RejectsStaleRevision()
    {
        var before = Baseline();
        Assert.Throws<M5C01StaleSectionException>(() => M5C01IsolatedSectionComposer.Relationships(before,
            new(Guid.NewGuid(), before.CatalogueVersion, [])));
    }

    [Fact]
    public void Method_RejectsStaleRevision()
    {
        var before = Baseline();
        Assert.Throws<M5C01StaleSectionException>(() => M5C01IsolatedSectionComposer.DesignMethod(before,
            new(Guid.NewGuid(), before.CatalogueVersion, "METHOD_A")));
    }

    [Fact]
    public void Spaces_RejectsCatalogueMismatch()
    {
        var before = Baseline();
        Assert.Throws<M5C01StaleSectionException>(() => M5C01IsolatedSectionComposer.Spaces(before,
            new(before.RevisionId, "other-version", [])));
    }

    [Fact]
    public void Relationships_RejectsCatalogueMismatch()
    {
        var before = Baseline();
        Assert.Throws<M5C01StaleSectionException>(() => M5C01IsolatedSectionComposer.Relationships(before,
            new(before.RevisionId, "other-version", [])));
    }

    [Fact]
    public void Method_RejectsCatalogueMismatch()
    {
        var before = Baseline();
        Assert.Throws<M5C01StaleSectionException>(() => M5C01IsolatedSectionComposer.DesignMethod(before,
            new(before.RevisionId, "other-version", "METHOD_A")));
    }

    [Fact]
    public void Composer_RequiresBaseSnapshot()
    {
        var before = Baseline();
        Assert.Throws<ArgumentNullException>(() => M5C01IsolatedSectionComposer.Spaces(null!,
            new(before.RevisionId, before.CatalogueVersion, [])));
    }

    [Fact]
    public void Composer_DoesNotMutatePriorSnapshot()
    {
        var before = Baseline();
        var originalSpace = before.AdditionalSpaces.ToArray();
        _ = M5C01IsolatedSectionComposer.Spaces(before,
            new(before.RevisionId, before.CatalogueVersion, []));
        Assert.Equal(originalSpace, before.AdditionalSpaces);
    }
}