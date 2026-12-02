using FiapGames.Catalog.Api.Application.Dtos;
using FiapGames.Catalog.Api.Domain;
using FluentValidation;

namespace FiapGames.Catalog.Api.Application.Validators;

/// <summary>Removing someone's review needs both a criterion from a closed list and an explanation (notes.md 108).</summary>
public sealed class ModerateReviewRequestValidator : AbstractValidator<ModerateReviewRequest>
{
    public ModerateReviewRequestValidator()
    {
        RuleFor(x => x.ReasonCode)
            .Must(code => ModerationReasons.All.Contains(code))
            .WithMessage($"ReasonCode must be one of: {string.Join(", ", ModerationReasons.All)}.");

        RuleFor(x => x.Note)
            .NotEmpty().WithMessage("A reason is required to remove a review.")
            .MaximumLength(500);
    }
}
