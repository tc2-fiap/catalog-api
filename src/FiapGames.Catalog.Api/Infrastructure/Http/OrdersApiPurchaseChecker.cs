using System.Net.Http.Headers;
using System.Net.Http.Json;
using FiapGames.Catalog.Api.Application.Abstractions;

namespace FiapGames.Catalog.Api.Infrastructure.Http;

/// <summary>
/// Asks orders-api (service to service, with the caller's own token) whether the caller has a Paid order for the
/// game. Any failure — timeout, refusal, bad body — yields null ("unknown") instead of an error, because a review
/// must still be saved when orders-api is down (notes.md 108).
/// </summary>
public sealed class OrdersApiPurchaseChecker : IPurchaseChecker
{
    private readonly HttpClient _http;
    private readonly ILogger<OrdersApiPurchaseChecker> _logger;

    public OrdersApiPurchaseChecker(HttpClient http, ILogger<OrdersApiPurchaseChecker> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<bool?> HasPurchasedAsync(Guid gameId, string? accessToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            return null;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/orders/purchased/{gameId}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("orders-api answered {Status} when checking a purchase of game {GameId}", (int)response.StatusCode, gameId);
                return null;
            }

            var body = await response.Content.ReadFromJsonAsync<PurchasedResponse>(cancellationToken);
            return body?.Purchased;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            _logger.LogWarning(ex, "Could not check whether the user bought game {GameId}; saving the review with the flag unknown", gameId);
            return null;
        }
    }

    private sealed record PurchasedResponse(bool Purchased);
}
