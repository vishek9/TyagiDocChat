using TyagiDocChat.Api;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpClient();
builder.Services.AddSingleton(sp => new Store(builder.Environment.ContentRootPath));
builder.Services.AddSingleton<IAnswerProvider>(sp =>
{
    var provider = (Environment.GetEnvironmentVariable("LLM_PROVIDER") ?? "extractive").ToLowerInvariant();
    var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient();
    return provider switch
    {
        "ollama" => new OllamaAnswerProvider(http),
        "azure-openai" => new AzureOpenAiAnswerProvider(http),
        _ => new ExtractiveAnswerProvider()
    };
});

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

var store = app.Services.GetRequiredService<Store>();
SeedSampleDocuments(store, builder.Environment.ContentRootPath);

// ---------- API ----------
app.MapGet("/api/health", (IAnswerProvider provider) => Results.Ok(new
{
    status = "ok",
    app = "TyagiDocChat",
    provider = provider.Name
}));

app.MapGet("/api/stats", () => Results.Ok(new
{
    documents = store.Documents.Count,
    chunks = store.Documents.Sum(d => d.Chunks.Count),
    chats = store.Chats.Count,
    sessions = store.Chats.Select(c => c.SessionId).Distinct().Count()
}));

app.MapGet("/api/documents", () => Results.Ok(store.Documents
    .OrderByDescending(d => d.UploadedAt)
    .Select(d => new { d.Id, d.Title, d.Source, d.UploadedAt, chunks = d.Chunks.Count })));

app.MapPost("/api/documents", async (HttpRequest request) =>
{
    if (!request.HasFormContentType) return Results.BadRequest(new { error = "Send multipart form data with a 'file' field." });
    var form = await request.ReadFormAsync();
    var file = form.Files.GetFile("file");
    if (file == null || file.Length == 0) return Results.BadRequest(new { error = "No file uploaded." });
    if (file.Length > 10 * 1024 * 1024) return Results.BadRequest(new { error = "File too large (max 10 MB for the demo)." });

    using var ms = new MemoryStream();
    await file.CopyToAsync(ms);
    var bytes = ms.ToArray();
    var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
    string text;
    if (ext == ".pdf")
    {
        text = PdfText.Extract(bytes);
        if (text.Length < 20)
            return Results.BadRequest(new { error = "Could not extract text from this PDF (scanned/image PDFs need OCR, not included in the demo)." });
    }
    else if (ext is ".txt" or ".md" or ".markdown" or ".csv")
    {
        text = System.Text.Encoding.UTF8.GetString(bytes);
    }
    else
    {
        return Results.BadRequest(new { error = "Supported file types: .txt, .md, .csv, .pdf" });
    }

    var doc = store.AddDocument(Path.GetFileNameWithoutExtension(file.FileName), "upload", text);
    return Results.Ok(new { doc.Id, doc.Title, chunks = doc.Chunks.Count });
});

app.MapPost("/api/documents/text", (TextDocumentRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.Title) || string.IsNullOrWhiteSpace(req.Content))
        return Results.BadRequest(new { error = "Title and content are required." });
    var doc = store.AddDocument(req.Title.Trim(), "paste", req.Content);
    return Results.Ok(new { doc.Id, doc.Title, chunks = doc.Chunks.Count });
});

app.MapDelete("/api/documents/{id:guid}", (Guid id) =>
    store.DeleteDocument(id) ? Results.Ok(new { deleted = true }) : Results.NotFound());

app.MapPost("/api/search", (SearchRequest req) =>
    Results.Ok(store.Index.Search(req.Query ?? "", req.TopK ?? 5)));

app.MapPost("/api/chat", async (ChatRequest req, IAnswerProvider provider, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(req.Question))
        return Results.BadRequest(new { error = "Question is required." });

    var sessionId = string.IsNullOrWhiteSpace(req.SessionId) ? Guid.NewGuid().ToString("N") : req.SessionId!;
    var hits = store.Index.Search(req.Question, 5);
    string answer;
    try
    {
        answer = await provider.AnswerAsync(req.Question, hits, ct);
    }
    catch (Exception ex)
    {
        // Never leak provider internals/keys to the client.
        app.Logger.LogError(ex, "Answer provider failed");
        return Results.Problem("The configured answer provider is unavailable. Check LLM_PROVIDER settings.");
    }

    var citations = hits.Select(h => new Citation(
        h.DocumentTitle, h.ChunkIndex,
        h.Text.Substring(0, Math.Min(280, h.Text.Length)) + (h.Text.Length > 280 ? "…" : ""),
        Math.Round(h.Score, 3))).ToList();

    var saved = store.AddChat(sessionId, req.Question, answer, citations);
    return Results.Ok(new { saved.Id, sessionId, answer, citations, provider = provider.Name });
});

app.MapGet("/api/chat/history", (string? sessionId) => Results.Ok(store.Chats
    .Where(c => sessionId == null || c.SessionId == sessionId)
    .OrderBy(c => c.AskedAt)
    .TakeLast(100)));

app.MapFallbackToFile("index.html");
app.Run();

static void SeedSampleDocuments(Store store, string contentRoot)
{
    if (store.Documents.Count > 0) return;
    // Look for ../../sample-docs relative to the API project, then ./sample-docs.
    var candidates = new[]
    {
        Path.GetFullPath(Path.Combine(contentRoot, "..", "..", "sample-docs")),
        Path.Combine(contentRoot, "sample-docs")
    };
    var dir = candidates.FirstOrDefault(Directory.Exists);
    if (dir == null) return;
    foreach (var path in Directory.GetFiles(dir, "*.md").OrderBy(p => p))
        store.AddDocument(Path.GetFileNameWithoutExtension(path), "sample", File.ReadAllText(path));
}

public record TextDocumentRequest(string Title, string Content);
public record SearchRequest(string? Query, int? TopK);
public record ChatRequest(string Question, string? SessionId);
