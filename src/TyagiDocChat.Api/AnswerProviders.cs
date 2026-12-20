using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TyagiDocChat.Api;

public interface IAnswerProvider
{
    string Name { get; }
    Task<string> AnswerAsync(string question, IReadOnlyList<SearchHit> hits, CancellationToken ct);
}

/// <summary>
/// Default provider: fully local, no keys, no cost.
/// Picks the sentences from retrieved chunks that best match the question
/// and stitches them into an answer with [n] citation markers.
/// </summary>
public sealed class ExtractiveAnswerProvider : IAnswerProvider
{
    public string Name => "extractive (local, free)";

    public Task<string> AnswerAsync(string question, IReadOnlyList<SearchHit> hits, CancellationToken ct)
    {
        if (hits.Count == 0)
            return Task.FromResult(
                "I could not find anything about that in the uploaded documents. " +
                "Try uploading a document that covers it, or rephrase the question.");

        var terms = new HashSet<string>(TfIdfIndex.Tokenize(question));
        var picked = new List<string>();
        for (var i = 0; i < hits.Count && picked.Count < 4; i++)
        {
            var sentences = Regex.Split(hits[i].Text, @"(?<=[.!?])\s+")
                                 .Select(s => Regex.Replace(s, @"^#+\s*", "").Trim())
                                 .Select(s => Regex.Replace(s, @"\s*##\s*[^.]*$", "").Trim())
                                 .Where(s => s.Length > 25 && char.IsUpper(s[0]) && !s.EndsWith("?"))
                                 .OrderByDescending(s => TfIdfIndex.Tokenize(s).Count(t => terms.Contains(t)))
                                 .Take(2);
            foreach (var sentence in sentences)
            {
                if (picked.Count >= 4) break;
                if (!picked.Any(p => p.Contains(sentence.Substring(0, Math.Min(40, sentence.Length)))))
                    picked.Add($"{sentence} [{i + 1}]");
            }
        }

        var answer = picked.Count > 0
            ? "Based on your documents: " + string.Join(" ", picked)
            : $"The closest match is in \"{hits[0].DocumentTitle}\": {hits[0].Text.Substring(0, Math.Min(400, hits[0].Text.Length))} [1]";
        return Task.FromResult(answer);
    }
}

/// <summary>Optional local LLM via Ollama. Enable with LLM_PROVIDER=ollama.</summary>
public sealed class OllamaAnswerProvider : IAnswerProvider
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _model;
    public string Name => $"ollama ({_model})";

    public OllamaAnswerProvider(HttpClient http)
    {
        _http = http;
        _baseUrl = (Environment.GetEnvironmentVariable("OLLAMA_BASE_URL") ?? "http://localhost:11434").TrimEnd('/');
        _model = Environment.GetEnvironmentVariable("OLLAMA_MODEL") ?? "llama3.1";
    }

    public async Task<string> AnswerAsync(string question, IReadOnlyList<SearchHit> hits, CancellationToken ct)
    {
        var prompt = PromptBuilder.Build(question, hits);
        var body = JsonSerializer.Serialize(new { model = _model, prompt, stream = false });
        using var resp = await _http.PostAsync($"{_baseUrl}/api/generate",
            new StringContent(body, Encoding.UTF8, "application/json"), ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        return doc.RootElement.GetProperty("response").GetString()?.Trim() ?? "";
    }
}

/// <summary>Optional Azure OpenAI. Enable with LLM_PROVIDER=azure-openai. Keys come from env vars only.</summary>
public sealed class AzureOpenAiAnswerProvider : IAnswerProvider
{
    private readonly HttpClient _http;
    private readonly string _endpoint;
    private readonly string _key;
    private readonly string _deployment;
    public string Name => $"azure-openai ({_deployment})";

    public AzureOpenAiAnswerProvider(HttpClient http)
    {
        _http = http;
        _endpoint = (Environment.GetEnvironmentVariable("AZURE_OPENAI_ENDPOINT")
            ?? throw new InvalidOperationException("AZURE_OPENAI_ENDPOINT is not set")).TrimEnd('/');
        _key = Environment.GetEnvironmentVariable("AZURE_OPENAI_API_KEY")
            ?? throw new InvalidOperationException("AZURE_OPENAI_API_KEY is not set");
        _deployment = Environment.GetEnvironmentVariable("AZURE_OPENAI_DEPLOYMENT") ?? "gpt-4o-mini";
    }

    public async Task<string> AnswerAsync(string question, IReadOnlyList<SearchHit> hits, CancellationToken ct)
    {
        var url = $"{_endpoint}/openai/deployments/{_deployment}/chat/completions?api-version=2024-02-01";
        var payload = JsonSerializer.Serialize(new
        {
            messages = new[]
            {
                new { role = "system", content = "You answer questions using only the numbered sources provided. Cite sources as [1], [2]. If the sources do not contain the answer, say so." },
                new { role = "user", content = PromptBuilder.Build(question, hits) }
            },
            temperature = 0.2
        });
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        req.Headers.Add("api-key", _key);
        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        return doc.RootElement.GetProperty("choices")[0].GetProperty("message")
                  .GetProperty("content").GetString()?.Trim() ?? "";
    }
}

public static class PromptBuilder
{
    public static string Build(string question, IReadOnlyList<SearchHit> hits)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Sources:");
        for (var i = 0; i < hits.Count; i++)
            sb.AppendLine($"[{i + 1}] ({hits[i].DocumentTitle}) {hits[i].Text}");
        sb.AppendLine();
        sb.AppendLine($"Question: {question}");
        sb.AppendLine("Answer using only the sources above and cite them as [1], [2], etc.");
        return sb.ToString();
    }
}
