using BuildMind.Infrastructure.Persistence.DesignTime;
using BuildMind.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace BuildMind.Infrastructure.Tests.Persistence.Land;

/// <summary>
/// BE-M2-D05 land revision relational mapping checks.
/// Inspects EF metadata only; does not connect to MySQL or run migrations.
/// </summary>
public sealed class LandRevisionModelTests
{
    private static IModel Model()
    {
        using var context = BuildMindDesignTimeDbContextFactory.Create(
            DatabaseOptionsTests.ValidConnection);

        return context.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model;
    }

    private static IEntityType LandEntity() =>
        Model().FindEntityType(typeof(LandRevisionRecord))!;

    [Fact]
    public void Land_revision_maps_to_the_expected_table()
    {
        Assert.Equal("land_revisions", LandEntity().GetTableName());
    }

    [Fact]
    public void Geometry_columns_use_required_storage_types()
    {
        var entity = LandEntity();

        var geometry = entity.FindProperty(nameof(LandRevisionRecord.BoundaryGeometryJson))!;
        var hash = entity.FindProperty(nameof(LandRevisionRecord.GeometryHash))!;
        var area = entity.FindProperty(nameof(LandRevisionRecord.AreaM2))!;
        var perimeter = entity.FindProperty(nameof(LandRevisionRecord.PerimeterM))!;

        Assert.Equal("mediumtext", geometry.GetColumnType());
        Assert.False(geometry.IsNullable);

        Assert.Equal("varbinary(32)", hash.GetColumnType());
        Assert.False(hash.IsNullable);

        Assert.Equal("double", area.GetColumnType());
        Assert.False(area.IsNullable);

        Assert.Equal("double", perimeter.GetColumnType());
        Assert.False(perimeter.IsNullable);
    }

    [Fact]
    public void Geometry_hash_uses_the_shared_canonical_digest_converter()
    {
        var property = LandEntity().FindProperty(nameof(LandRevisionRecord.GeometryHash))!;
        var converter = property.GetValueConverter()!;

        Assert.Equal(typeof(string), converter.ModelClrType);
        Assert.Equal(typeof(byte[]), converter.ProviderClrType);

        const string canonicalHash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

        var digest = Assert.IsType<byte[]>(converter.ConvertToProvider(canonicalHash));

        Assert.Equal(32, digest.Length);
        Assert.Equal(canonicalHash, converter.ConvertFromProvider(digest));
    }

    [Fact]
    public void Land_revision_has_a_restrict_project_foreign_key()
    {
        var foreignKey = LandEntity().GetForeignKeys()
            .Single(fk => fk.PrincipalEntityType.ClrType == typeof(ProjectRecord));

        Assert.Equal(
            "fk_land_revisions_projects_project_id",
            foreignKey.GetConstraintName());

        Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior);
        Assert.Equal(
            new[] { "project_id" },
            foreignKey.Properties.Select(p => p.GetColumnName()));
    }

    [Fact]
    public void Project_revision_number_is_unique()
    {
        var index = LandEntity().GetIndexes()
            .Single(i => i.GetDatabaseName() ==
                "ux_land_revisions_project_id_revision_number");

        Assert.True(index.IsUnique);

        Assert.Equal(
            new[] { "project_id", "revision_number" },
            index.Properties.Select(p => p.GetColumnName()));
    }

    [Fact]
    public void Location_fields_are_optional()
    {
        var entity = LandEntity();

        Assert.True(entity.FindProperty(nameof(LandRevisionRecord.LocationLocalityId))!.IsNullable);
        Assert.True(entity.FindProperty(nameof(LandRevisionRecord.LocationLocalityName))!.IsNullable);
        Assert.True(entity.FindProperty(nameof(LandRevisionRecord.LocationLatitude))!.IsNullable);
        Assert.True(entity.FindProperty(nameof(LandRevisionRecord.LocationLongitude))!.IsNullable);
        Assert.True(entity.FindProperty(nameof(LandRevisionRecord.LocationSource))!.IsNullable);
        Assert.True(entity.FindProperty(nameof(LandRevisionRecord.LocationVerificationStatus))!.IsNullable);
        Assert.True(entity.FindProperty(nameof(LandRevisionRecord.LocationVerificationProvider))!.IsNullable);
        Assert.True(entity.FindProperty(nameof(LandRevisionRecord.LocationVerifiedAtUtc))!.IsNullable);
    }

    [Fact]
    public void Location_string_lengths_follow_record_contract()
    {
        var entity = LandEntity();

        Assert.Equal(
            LandRevisionRecord.LocationLocalityIdMaxLength,
            entity.FindProperty(nameof(LandRevisionRecord.LocationLocalityId))!.GetMaxLength());

        Assert.Equal(
            LandRevisionRecord.LocationLocalityNameMaxLength,
            entity.FindProperty(nameof(LandRevisionRecord.LocationLocalityName))!.GetMaxLength());

        Assert.Equal(
            LandRevisionRecord.LocationEnumMaxLength,
            entity.FindProperty(nameof(LandRevisionRecord.LocationSource))!.GetMaxLength());

        Assert.Equal(
            LandRevisionRecord.LocationEnumMaxLength,
            entity.FindProperty(nameof(LandRevisionRecord.LocationVerificationStatus))!.GetMaxLength());

        Assert.Equal(
            LandRevisionRecord.LocationVerificationProviderMaxLength,
            entity.FindProperty(nameof(LandRevisionRecord.LocationVerificationProvider))!.GetMaxLength());
    }

    [Fact]
    public void Reported_area_fields_remain_optional_and_separate()
    {
        var entity = LandEntity();

        Assert.True(entity.FindProperty(
            nameof(LandRevisionRecord.ReportedAreaOriginalValue))!.IsNullable);

        Assert.True(entity.FindProperty(
            nameof(LandRevisionRecord.ReportedAreaUnit))!.IsNullable);

        Assert.True(entity.FindProperty(
            nameof(LandRevisionRecord.ReportedAreaM2))!.IsNullable);

        Assert.True(entity.FindProperty(
            nameof(LandRevisionRecord.ReportedAreaSourceFileId))!.IsNullable);

        Assert.True(entity.FindProperty(
            nameof(LandRevisionRecord.ReportedAreaSourcePageNumber))!.IsNullable);

        Assert.True(entity.FindProperty(
            nameof(LandRevisionRecord.ReportedAreaSourceReferenceText))!.IsNullable);

        Assert.True(entity.FindProperty(
            nameof(LandRevisionRecord.ReportedAreaReviewStatus))!.IsNullable);

        Assert.False(entity.FindProperty(
            nameof(LandRevisionRecord.AreaM2))!.IsNullable);
    }

    [Fact]
    public void Reported_area_string_lengths_follow_record_contract()
    {
        var entity = LandEntity();

        Assert.Equal(
            LandRevisionRecord.ReportedAreaUnitMaxLength,
            entity.FindProperty(nameof(LandRevisionRecord.ReportedAreaUnit))!.GetMaxLength());

        Assert.Equal(
            LandRevisionRecord.ReviewStatusMaxLength,
            entity.FindProperty(nameof(LandRevisionRecord.ReportedAreaReviewStatus))!.GetMaxLength());

        Assert.Equal(
            LandRevisionRecord.SourceReferenceTextMaxLength,
            entity.FindProperty(nameof(LandRevisionRecord.ReportedAreaSourceReferenceText))!.GetMaxLength());
    }
}
