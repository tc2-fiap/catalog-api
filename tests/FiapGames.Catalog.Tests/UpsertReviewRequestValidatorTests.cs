using FiapGames.Catalog.Api.Application.Dtos;
using FiapGames.Catalog.Api.Application.Validators;

namespace FiapGames.Catalog.Tests;

public class UpsertReviewRequestValidatorTests
{
    private readonly UpsertReviewRequestValidator _sut = new();

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void Rating_WithinOneToFive_IsValid(int rating) =>
        Assert.True(_sut.Validate(new UpsertReviewRequest(rating, "ok")).IsValid);

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(-1)]
    public void Rating_OutsideOneToFive_IsInvalid(int rating) =>
        Assert.False(_sut.Validate(new UpsertReviewRequest(rating, "ok")).IsValid);

    [Fact]
    public void Comment_IsOptional() =>
        Assert.True(_sut.Validate(new UpsertReviewRequest(4, null)).IsValid);

    [Fact]
    public void Comment_Over1000Characters_IsInvalid() =>
        Assert.False(_sut.Validate(new UpsertReviewRequest(4, new string('x', 1001))).IsValid);
}
