using FiapGames.Catalog.Api.Application.Dtos;
using FiapGames.Catalog.Api.Application.Validators;
using FiapGames.Catalog.Api.Domain;

namespace FiapGames.Catalog.Tests;

public class ModerateReviewRequestValidatorTests
{
    private readonly ModerateReviewRequestValidator _sut = new();

    [Theory]
    [InlineData("Spam")]
    [InlineData("Offensive")]
    [InlineData("OffTopic")]
    [InlineData("Spoiler")]
    [InlineData("Other")]
    public void EveryCriterionFromTheClosedList_WithAReason_IsValid(string code) =>
        Assert.True(_sut.Validate(new ModerateReviewRequest(code, "because")).IsValid);

    [Theory]
    [InlineData("spam")]
    [InlineData("Whatever")]
    [InlineData("")]
    public void ACriterionOutsideTheList_IsInvalid(string code) =>
        Assert.False(_sut.Validate(new ModerateReviewRequest(code, "because")).IsValid);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AReasonIsMandatory(string? note) =>
        Assert.False(_sut.Validate(new ModerateReviewRequest(ModerationReasons.Spam, note)).IsValid);

    [Fact]
    public void AReasonOver500Characters_IsInvalid() =>
        Assert.False(_sut.Validate(new ModerateReviewRequest(ModerationReasons.Spam, new string('x', 501))).IsValid);
}
