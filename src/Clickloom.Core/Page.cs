using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Clickloom.Core;

/// <summary>How the agents see a page, and how text from websites and models is made safe to use.</summary>
static class Page
{
    public static async Task<JsonNode?> Snapshot(BrowserHub hub, string browser, CancellationToken ct)
    {
        await Connected(hub, browser, ct);
        try { return await hub.Send(browser, new { name = "snapshot" }, ct); }
        catch (BrowserException e) when (e.Code == "no_page") { return null; }
        catch (BrowserException e) when (e.Code != "not_connected") { return new JsonObject { ["problem"] = e.Message }; }
    }

    /// <summary>The browser may restart the extension at any moment. It connects again by itself within seconds.</summary>
    public static async Task Connected(BrowserHub hub, string browser, CancellationToken ct)
    {
        for (var end = DateTime.UtcNow.AddSeconds(30); !hub.Browsers.Contains(browser) && DateTime.UtcNow < end;) await Task.Delay(300, ct);
    }

    public static string Describe(JsonNode? page)
    {
        var s = new StringBuilder("<page>\n");
        if (page is null) s.Append("No page is open yet.\n");
        else if (page["problem"] is { } p) s.Append($"The page could not be read: {p}\n");
        else
        {
            if (Safe((string?)page["dialog"]) is { Length: > 0 } d) s.Append($"A pop-up is open on top of the page. Deal with it first: {d}\n");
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
            if ((int?)page["hiddenItems"] is > 0 and var more) s.Append($"({more} more elements are not listed. Scroll, or use find.)\n");
            s.Append($"\n{((bool?)page["whole"] == true ? "All the text of the page (nothing more to read or scroll to)" : "Start of the page text")}:\n{Safe((string?)page["text"])}\n");
        }
        return s.Append("</page>").ToString();
    }

    /// <summary>Says in words what happened in the browser, such as a new tab. Empty when nothing did.</summary>
    public static string News(JsonNode? result) => string.Join(" ", (result?["events"] as JsonArray ?? []).Select(e => (string?)e!["kind"] switch
    {
        "tab" => $"A new tab opened, and the work goes on there: {Where(e)}.",
        "popup" => $"A popup window opened, and the work goes on there: {Where(e)}.",
        "closed" => $"The tab or window closed. Now back at: {Where(e)}.",
        "download" => "A download started.",
        "downloaded" => $"The file {Safe((string?)e["title"])} was downloaded.",
        "download_failed" => $"The download of {Safe((string?)e["title"])} did not finish.",
        _ => "",
    }));
    static string Where(JsonNode e) => $"\"{Cut(Safe((string?)e["title"]), 100)}\" {Cut(Safe((string?)e["url"]), 300)}";

    /// <summary>The first thing that a replay of this step should wait for, or null.</summary>
    public static string? Caused(JsonNode? result) => (result?["events"] as JsonArray)?.Select(e => (string?)e!["kind"]).FirstOrDefault(k => k is "tab" or "popup" or "closed" or "download");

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
