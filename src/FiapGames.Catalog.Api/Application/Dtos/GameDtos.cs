namespace FiapGames.Catalog.Api.Application.Dtos;

public sealed record CreateGameRequest(
    string Title,
    string Genre,
    string Platform,
    decimal Price,
    DateOnly ReleaseDate,
    string? Description,
    string? CoverImageUrl = null);

public sealed record UpdateGameRequest(
    string Title,
    string Genre,
    string Platform,
    decimal Price,
    DateOnly ReleaseDate,
    string? Description,
    string? CoverImageUrl = null);

public sealed record GameResponse(
    Guid Id,
    string Title,
    string Genre,
    string Platform,
    decimal Price,
    DateOnly ReleaseDate,
    string? Description,
    string? CoverImageUrl,
    DateTime CreatedAtUtc,
    decimal? RatingAverage = null,
    int RatingCount = 0)
{
    public static GameResponse FromDomain(Domain.Game game) => new(
        game.Id,
        game.Title,
        game.Genre,
        game.Platform,
        game.Price,
        game.ReleaseDate,
        game.Description,
        game.CoverImageUrl,
        game.CreatedAtUtc,
        game.RatingAverage,
        game.RatingCount);
}
