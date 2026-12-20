using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TyagiDocChat.Api;

// ---------- Models ----------
public record DocumentRecord(Guid Id, string Title, string Source, DateTimeOffset UploadedAt, List<ChunkRecord> Chunks);
public record ChunkRecord(int Index, string Text);
public record Citation(string DocumentTitle, int ChunkIndex, string Snippet, double Score);
public record ChatMessageRecord(Guid Id, string SessionId, string Question, string Answer, List<Citation> Citations, DateTimeOffset AskedAt);
public record SearchHit(string DocumentTitle, int ChunkIndex, string Text, double Score);

// ---------- Text chunking ----------
public static class Chunker
{
    public static List<ChunkRecord> Chunk(string text, int size = 800, int overlap = 120)
    {
        var clean = Regex.Replace(text ?? "", @"[ \t]+", " ").Trim();
        var chunks = new List<ChunkRecord>();
        if (clean.Length == 0) return chunks;
        var start = 0;
        var index = 0;
        while (start < clean.Length)
        {
            var end = Math.Min(start + size, clean.Length);
            // Prefer breaking on a sentence / paragraph boundary near the end.
            if (end < clean.Length)
            {
                var window = clean.Substring(start, end - start);
                var cut = Math.Max(window.LastIndexOf(". ", StringComparison.Ordinal),
                                   window.LastIndexOf("\n", StringComparison.Ordinal));
                if (cut > size / 2) end = start + cut + 1;
            }
            var piece = clean.Substring(start, end - start).Trim();
            if (piece.Length > 0) chunks.Add(new ChunkRecord(index++, piece));
            if (end >= clean.Length) break;
            start = Math.Max(end - overlap, start + 1);
        }
        return chunks;
    }
}

// ---------- Local TF-IDF "embedding" (no keys, no downloads) ----------
public sealed class TfIdfIndex
{
    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    {
        "the","a","an","and","or","of","to","in","is","are","was","were","for","on","with","as","by","at",
        "what","which","who","when","where","why","how","do","does","did","can","could","should","would",
        "i","you","he","she","it","we","they","this","that","these","those","be","been","has","have","had"
    };

    public static List<string> Tokenize(string text) =>
        Regex.Matches((text ?? "").ToLowerInvariant(), @"[a-z0-9]+")
             .Select(m => m.Value)
             .Where(t => t.Length > 2 && !Stop.Contains(t))
             .ToList();

    private readonly List<(DocumentRecord Doc, ChunkRecord Chunk, Dictionary<string, double> Vector)> _entries = new();
    private readonly Dictionary<string, double> _idf = new();

    public void Rebuild(IReadOnlyList<DocumentRecord> docs)
    {
        _entries.Clear(); _idf.Clear();
        var tokenised = new List<(DocumentRecord, ChunkRecord, List<string>)>();
        foreach (var doc in docs)
            foreach (var chunk in doc.Chunks)
                tokenised.Add((doc, chunk, Tokenize(chunk.Text)));

        var n = Math.Max(tokenised.Count, 1);
        foreach (var (_, _, tokens) in tokenised)
            foreach (var term in tokens.Distinct())
                _idf[term] = _idf.TryGetValue(term, out var c) ? c + 1 : 1;
        foreach (var term in _idf.Keys.ToList())
            _idf[term] = Math.Log(1.0 + (double)n / _idf[term]);

        foreach (var (doc, chunk, tokens) in tokenised)
            _entries.Add((doc, chunk, Vectorize(tokens)));
    }

    private Dictionary<string, double> Vectorize(List<string> tokens)
    {
        var vec = new Dictionary<string, double>();
        if (tokens.Count == 0) return vec;
        foreach (var group in tokens.GroupBy(t => t))
        {
            var tf = 1.0 + Math.Log(group.Count());
            var idf = _idf.TryGetValue(group.Key, out var v) ? v : Math.Log(2.0);
            vec[group.Key] = tf * idf;
        }
        var norm = Math.Sqrt(vec.Values.Sum(v => v * v));
        if (norm > 0) foreach (var k in vec.Keys.ToList()) vec[k] /= norm;
        return vec;
    }

    public List<SearchHit> Search(string query, int topK = 5)
    {
        var q = Vectorize(Tokenize(query));
        if (q.Count == 0) return new List<SearchHit>();
        return _entries
            .Select(e => new SearchHit(e.Doc.Title, e.Chunk.Index, e.Chunk.Text,
                e.Vector.Where(kv => q.ContainsKey(kv.Key)).Sum(kv => kv.Value * q[kv.Key])))
            .Where(h => h.Score > 0.01)
            .OrderByDescending(h => h.Score)
            .Take(Math.Clamp(topK, 1, 20))
            .ToList();
    }
}

// ---------- Store (in-memory + JSON file persistence) ----------
public sealed class Store
{
    private readonly string _file;
    private readonly object _lock = new();
    public List<DocumentRecord> Documents { get; private set; } = new();
    public List<ChatMessageRecord> Chats { get; private set; } = new();
    public TfIdfIndex Index { get; } = new();

    public Store(string contentRoot)
    {
        var dir = Path.Combine(contentRoot, "data");
        Directory.CreateDirectory(dir);
        _file = Path.Combine(dir, "store.json");
        Load();
    }

    private record Snapshot(List<DocumentRecord> Documents, List<ChatMessageRecord> Chats);

    private void Load()
    {
        try
        {
            if (File.Exists(_file))
            {
                var snap = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(_file));
                if (snap != null) { Documents = snap.Documents; Chats = snap.Chats; }
            }
        }
        catch { /* corrupt store -> start clean, demo-safe */ }
        Index.Rebuild(Documents);
    }

    private void Save()
    {
        var json = JsonSerializer.Serialize(new Snapshot(Documents, Chats),
            new JsonSerializerOptions { WriteIndented = false });
        File.WriteAllText(_file, json);
    }

    public DocumentRecord AddDocument(string title, string source, string text)
    {
        lock (_lock)
        {
            var doc = new DocumentRecord(Guid.NewGuid(), title, source, DateTimeOffset.UtcNow, Chunker.Chunk(text));
            Documents.Add(doc);
            Index.Rebuild(Documents);
            Save();
            return doc;
        }
    }

    public bool DeleteDocument(Guid id)
    {
        lock (_lock)
        {
            var removed = Documents.RemoveAll(d => d.Id == id) > 0;
            if (removed) { Index.Rebuild(Documents); Save(); }
            return removed;
        }
    }

    public ChatMessageRecord AddChat(string sessionId, string question, string answer, List<Citation> citations)
    {
        lock (_lock)
        {
            var msg = new ChatMessageRecord(Guid.NewGuid(), sessionId, question, answer, citations, DateTimeOffset.UtcNow);
            Chats.Add(msg);
            Save();
            return msg;
        }
    }
}

// ---------- Minimal PDF text extraction (FlateDecode streams, Tj/TJ operators) ----------
public static class PdfText
{
    public static string Extract(byte[] bytes)
    {
        var sb = new StringBuilder();
        var latin = Encoding.Latin1.GetString(bytes);
        foreach (Match m in Regex.Matches(latin, @"stream\r?\n(.*?)\r?\nendstream", RegexOptions.Singleline))
        {
            var raw = Encoding.Latin1.GetBytes(m.Groups[1].Value);
            string content;
            try
            {
                using var input = new MemoryStream(raw);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                using var reader = new StreamReader(zlib, Encoding.Latin1);
                content = reader.ReadToEnd();
            }
            catch { content = m.Groups[1].Value; }

            foreach (Match t in Regex.Matches(content, @"\((?:\\.|[^\\()])*\)\s*Tj"))
                sb.Append(Unescape(t.Value)).Append(' ');
            foreach (Match t in Regex.Matches(content, @"\[(.*?)\]\s*TJ", RegexOptions.Singleline))
                foreach (Match s in Regex.Matches(t.Groups[1].Value, @"\((?:\\.|[^\\()])*\)"))
                    sb.Append(Unescape(s.Value));
            sb.Append('\n');
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    private static string Unescape(string token)
    {
        var inner = token.Trim();
        if (inner.StartsWith("(")) inner = inner.Substring(1);
        var close = inner.LastIndexOf(')');
        if (close >= 0) inner = inner.Substring(0, close);
        return inner.Replace(@"\(", "(").Replace(@"\)", ")").Replace(@"\\", @"\")
                    .Replace(@"\n", " ").Replace(@"\r", " ");
    }
}
