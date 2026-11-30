using FiapGames.Catalog.Api.Application.Dtos;
using FluentValidation;

namespace FiapGames.Catalog.Api.Application.Validators;

public sealed class UpsertReviewRequestValidator : AbstractValidator<UpsertReviewRequest>
{
    public UpsertReviewRequestValidator()
    {
        RuleFor(x => x.Rating).InclusiveBetween(1, 5);
        RuleFor(x => x.Comment).MaximumLength(1000);
    }
}
