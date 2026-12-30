using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clickloom.Core;

public sealed record SearchHit(string Title, string Url, string Snippet);

public interface ISearch { Task<IReadOnlyList<SearchHit>> Find(string query, CancellationToken ct); }

/// <summary>Asks the SearXNG program that runs on this PC.</summary>
public sealed class SearxSearch(HttpClient http, string baseUrl) : ISearch
{
    const int MaxHits = 8;
    static readonly TimeSpan MinGap = TimeSpan.FromSeconds(2); // fast automatic searching gets a PC blocked
    readonly SemaphoreSlim _lock = new(1);
    DateTime _last;

    public async Task<IReadOnlyList<SearchHit>> Find(string query, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var wait = _last + MinGap - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            _last = DateTime.UtcNow;
            using var response = await http.GetAsync($"{baseUrl}/search?format=json&q={Uri.EscapeDataString(query)}", ct);
            if (!response.IsSuccessStatusCode) return [];
            var results = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))?["results"]?.AsArray() ?? [];
            return [.. results.Where(r => r?["url"] is not null).Take(MaxHits)
                .Select(r => new SearchHit((string?)r!["title"] ?? "", (string)r["url"]!, (string?)r["content"] ?? ""))];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException) { return []; }
        finally { _lock.Release(); }
    }
}
