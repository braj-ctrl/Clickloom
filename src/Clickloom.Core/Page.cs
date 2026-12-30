using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clickloom.Core;

/// <summary>How the agents see a page, and how text from websites and models is made safe to use.</summary>
static class Page
{
    public static async Task<JsonNode?> Snapshot(BrowserHub hub, string browser, CancellationToken ct)
    {
        // The browser may restart the extension at any moment. It connects again by itself within seconds.
        for (var end = DateTime.UtcNow.AddSeconds(30); !hub.Browsers.Contains(browser) && DateTime.UtcNow < end;) await Task.Delay(300, ct);
        try { return await hub.Send(browser, new { name = "snapshot" }, ct); }
        catch (BrowserException e) when (e.Code == "no_page") { return null; }
        catch (BrowserException e) when (e.Code != "not_connected") { return new JsonObject { ["problem"] = e.Message }; }
    }

    public static string Describe(JsonNode? page)
    {
        var s = new StringBuilder("<page>\n");
        if (page is null) s.Append("No page is open yet.\n");
        else if (page["problem"] is { } p) s.Append($"The page could not be read: {p}\n");
        else
        {
            s.Append($"Address: {page["url"]}\nTitle: {Safe((string?)page["title"])}\n\nElements:\n");
            foreach (var i in page["items"]!.AsArray())
            {
                s.Append($"[{i!["ref"]}] {i["role"]} \"{Safe((string?)i["name"])}\"");
                if (i["value"] is { } v) s.Append($" value=\"{Safe((string?)v)}\"");
                if (i["checked"] is { } c) s.Append((bool)c ? " checked" : " not checked");
                if (i["disabled"] is not null) s.Append(" disabled");
                if (i["options"] is JsonArray o) s.Append(" options: " + Safe(string.Join(" | ", o.Select(x => (string?)x))));
                s.Append('\n');
            }
            if ((int?)page["hiddenItems"] is > 0 and var more) s.Append($"({more} more elements are not listed)\n");
            s.Append($"\nStart of the page text:\n{Safe((string?)page["text"])}\n");
        }
        return s.Append("</page>").ToString();
    }

    /// <summary>Small models sometimes wrap the JSON in other text.</summary>
    public static JsonNode ParseJson(string raw)
    {
        int from = raw.IndexOf('{'), to = raw.LastIndexOf('}');
        if (from < 0 || to < from) throw new FormatException("The answer was not JSON.");
        try { return JsonNode.Parse(raw[from..(to + 1)])!; }
        catch (JsonException) { throw new FormatException("The answer was not valid JSON."); }
    }

    /// <summary>Stops a page from pretending that the page section has ended.</summary>
    public static string Safe(string? s) => (s ?? "").Replace("<page>", "", StringComparison.OrdinalIgnoreCase).Replace("</page>", "", StringComparison.OrdinalIgnoreCase);
    public static string Cut(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
