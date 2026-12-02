using System.Net.Http.Headers;
using System.Net.Http.Json;
using FiapGames.Catalog.Api.Application.Abstractions;

namespace FiapGames.Catalog.Api.Infrastructure.Http;

/// <summary>
/// Resolves reviewers' display names from users-api, which is the only thing that knows them (the client never
/// supplies a name). users-api returns a masked name (first name and the initial of the last), never an e-mail.
/// Names are cached briefly; if users-api cannot answer the id is just missing and the caller shows a generic name.
/// </summary>
public sealed class UsersApiDirectory : IUserDirectory
{
    private static readonly TimeSpan NameTtl = TimeSpan.FromMinutes(10);

    private readonly HttpClient _http;
    private readonly ICacheService _cache;
    private readonly ILogger<UsersApiDirectory> _logger;

    public UsersApiDirectory(HttpClient http, ICacheService cache, ILogger<UsersApiDirectory> logger)
    {
        _http = http;
        _cache = cache;
        _logger = logger;
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetDisplayNamesAsync(IEnumerable<Guid> userIds, string? accessToken, CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<Guid, string>();
        var missing = new List<Guid>();

        foreach (var id in userIds.Distinct())
        {
            var cached = await _cache.GetAsync<CachedName>(CacheKey(id), cancellationToken);
            if (cached is not null)
                result[id] = cached.Name;
            else
                missing.Add(id);
        }

        if (missing.Count == 0 || string.IsNullOrWhiteSpace(accessToken))
            return result;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/users/names?ids={string.Join(',', missing)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("users-api answered {Status} when resolving {Count} reviewer names", (int)response.StatusCode, missing.Count);
                return result;
            }

            var names = await response.Content.ReadFromJsonAsync<List<NameEntry>>(cancellationToken) ?? [];
            foreach (var entry in names.Where(n => !string.IsNullOrWhiteSpace(n.DisplayName)))
            {
                result[entry.Id] = entry.DisplayName;
                await _cache.SetAsync(CacheKey(entry.Id), new CachedName(entry.DisplayName), NameTtl, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            _logger.LogWarning(ex, "Could not resolve reviewer names from users-api; showing a generic name");
        }

        return result;
    }

    private static string CacheKey(Guid id) => $"catalog:user-name:{id}";

    private sealed record CachedName(string Name);

    private sealed record NameEntry(Guid Id, string DisplayName);
}
