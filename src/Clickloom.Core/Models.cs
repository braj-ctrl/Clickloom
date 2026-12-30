using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Models.Beta.Messages;

namespace Clickloom.Core;

/// <summary>An AI model that answers with one JSON object.</summary>
public interface IModel
{
    Task<string> Ask(string system, string user, JsonObject schema, CancellationToken ct);
}

public sealed class ModelException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>True when the same question may work a little later, such as when the service is busy.</summary>
    public bool MayPass { get; init; }
    /// <summary>True when the question was too long for the model.</summary>
    public bool TooLong { get; init; }
}

public enum JsonMode
{
    /// <summary>The server forces the answer to follow the schema.</summary>
    Schema,
    /// <summary>The server only promises JSON, so the schema goes in the prompt.</summary>
    Object,
}

/// <summary>Bonsai on llama.cpp, DeepSeek, Gemini, and any other server that speaks the OpenAI chat format.</summary>
public sealed class OpenAiFormatModel(HttpClient http, string baseUrl, string model, string? apiKey, JsonMode mode, JsonObject? extra = null) : IModel
{
    public async Task<string> Ask(string system, string user, JsonObject schema, CancellationToken ct)
    {
        if (mode == JsonMode.Object) system += "\n\nAnswer with one JSON object that follows this JSON Schema:\n" + schema.ToJsonString();
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user }),
            ["response_format"] = mode == JsonMode.Object
                ? new JsonObject { ["type"] = "json_object" }
                : new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "step", ["strict"] = true, ["schema"] = schema.DeepClone() } },
        };
        foreach (var (k, v) in extra ?? []) body[k] = v?.DeepClone();
        using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/chat/completions") { Content = JsonContent.Create(body) };
        if (!string.IsNullOrEmpty(apiKey)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        try
        {
            using var response = await http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new ModelException($"The AI service answered with error {(int)response.StatusCode}: {text[..Math.Min(text.Length, 300)]}") { MayPass = (int)response.StatusCode is 408 or 429 or >= 500, TooLong = (int)response.StatusCode is 400 or 413 && text.Contains("context", StringComparison.OrdinalIgnoreCase) };
            return (string?)JsonNode.Parse(text)?["choices"]?[0]?["message"]?["content"] ?? throw new ModelException("The AI service sent an empty answer.");
        }
        catch (HttpRequestException e) { throw new ModelException($"Could not reach the AI service at {baseUrl}.", e) { MayPass = true }; }
        catch (JsonException e) { throw new ModelException("The AI service sent an answer that could not be read.", e); }
    }
}

/// <summary>Claude, through Anthropic's own library.</summary>
public sealed class ClaudeModel(string apiKey, string model) : IModel
{
    readonly AnthropicClient _client = new() { ApiKey = apiKey };

    public async Task<string> Ask(string system, string user, JsonObject schema, CancellationToken ct)
    {
        try
        {
            var response = await _client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = model,
                MaxTokens = 16000,
                System = system,
                Messages = [new BetaUserMessageParam { Content = user }],
                OutputConfig = new BetaOutputConfig
                {
                    Effort = Effort.Medium,
                    Format = new BetaJsonOutputFormat { Schema = schema.ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value)) },
                },
                // If Claude's safety check declines a request, a fallback model may answer instead.
                Fallbacks = new Default(),
                Betas = ["server-side-fallback-2026-07-01"],
            }, ct);
            if (response.StopReason?.Raw() is var stop && stop != "end_turn") throw new ModelException($"Claude did not finish its answer ({stop}).");
            return response.Content.Select(b => b.TryPickText(out var t) ? t.Text : null).LastOrDefault(t => t is not null)
                ?? throw new ModelException("Claude sent an empty answer.");
        }
        catch (Anthropic.Exceptions.AnthropicException e) { throw new ModelException("Claude could not answer: " + e.Message, e); }
        catch (HttpRequestException e) { throw new ModelException("Could not reach Claude.", e) { MayPass = true }; }
    }
}
