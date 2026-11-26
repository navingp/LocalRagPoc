using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHttpClient("ollama", c => {
    c.BaseAddress = new Uri(builder.Configuration["Ollama:BaseUrl"]!);
    c.Timeout = TimeSpan.FromMinutes(5);
});
builder.Services.AddHttpClient("qdrant", c => {
    c.BaseAddress = new Uri(builder.Configuration["Qdrant:BaseUrl"]!);
    c.Timeout = TimeSpan.FromMinutes(5);
});

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

var factory = app.Services.GetRequiredService<IHttpClientFactory>();
var ollama = factory.CreateClient("ollama");
var qdrant = factory.CreateClient("qdrant");
var collection = app.Configuration["Qdrant:Collection"] ?? "blogs_hybrid";
var embeddingModel = app.Configuration["Ollama:EmbeddingModel"] ?? "nomic-embed-text";
var chatModel = app.Configuration["Ollama:ChatModel"] ?? "llama3.2:3b";
var dimensions = int.Parse(app.Configuration["Ollama:EmbeddingDimensions"] ?? "768");
var indexPath = Path.Combine(app.Environment.ContentRootPath, "data", "hybrid-index.db");
Directory.CreateDirectory(Path.GetDirectoryName(indexPath)!);
var sqliteConnectionString = new SqliteConnectionStringBuilder { DataSource = indexPath }.ToString();

void EnsureLexicalIndex()
{
    using var db = new SqliteConnection(sqliteConnectionString);
    db.Open();
    using var cmd = db.CreateCommand();
    cmd.CommandText = """
        CREATE TABLE IF NOT EXISTS chunks (
            id TEXT PRIMARY KEY,
            source TEXT NOT NULL,
            chunk_index INTEGER NOT NULL,
            text TEXT NOT NULL
        );
        CREATE VIRTUAL TABLE IF NOT EXISTS chunks_fts USING fts5(
            id UNINDEXED,
            source UNINDEXED,
            chunk_index UNINDEXED,
            text,
            tokenize = 'unicode61 remove_diacritics 2'
        );
        CREATE INDEX IF NOT EXISTS ix_chunks_source ON chunks(source);
        """;
    cmd.ExecuteNonQuery();
}

async Task EnsureCollection(CancellationToken ct = default)
{
    using var check = await qdrant.GetAsync($"/collections/{collection}", ct);
    if (check.IsSuccessStatusCode) return;
    if ((int)check.StatusCode != 404)
        throw new InvalidOperationException($"Qdrant check failed: {check.StatusCode} {await check.Content.ReadAsStringAsync(ct)}");

    var create = await qdrant.PutAsJsonAsync($"/collections/{collection}", new {
        vectors = new { size = dimensions, distance = "Cosine" }
    }, ct);
    if (!create.IsSuccessStatusCode)
        throw new InvalidOperationException($"Qdrant create failed: {await create.Content.ReadAsStringAsync(ct)}");
}

async Task<float[]> Embed(string text, bool query, CancellationToken ct = default)
{
    var input = (query ? "search_query: " : "search_document: ") + text;
    var response = await ollama.PostAsJsonAsync("/api/embed", new {
        model = embeddingModel, input, truncate = true
    }, ct);
    response.EnsureSuccessStatusCode();
    var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: ct)
               ?? throw new InvalidOperationException("Empty Ollama embedding response.");
    var arr = json["embeddings"]?[0]?.AsArray()
              ?? throw new InvalidOperationException("No embedding returned by Ollama.");
    var vector = arr.Select(n => n!.GetValue<float>()).ToArray();
    if (vector.Length != dimensions)
        throw new InvalidOperationException($"Embedding dimensions are {vector.Length}, expected {dimensions}. Check appsettings and recreate the collection if needed.");
    return vector;
}

static List<string> Chunk(string text, int size = 1200, int overlap = 180)
{
    text = Regex.Replace(text, @"\s+", " ").Trim();
    var chunks = new List<string>();
    var start = 0;
    while (start < text.Length) {
        var end = Math.Min(start + size, text.Length);
        if (end < text.Length) {
            var breakAt = text.LastIndexOf(' ', end - 1, end - start);
            if (breakAt > start + size / 2) end = breakAt;
        }
        var part = text[start..end].Trim();
        if (part.Length > 0) chunks.Add(part);
        if (end >= text.Length) break;
        start = Math.Max(end - overlap, start + 1);
    }
    return chunks;
}

static string StableId(string source, int chunkIndex)
{
    var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{source}\0{chunkIndex}"));
    return new Guid(bytes.AsSpan(0, 16)).ToString();
}

async Task DeleteSourceFromQdrant(string source, CancellationToken ct)
{
    var response = await qdrant.PostAsJsonAsync($"/collections/{collection}/points/delete?wait=true", new {
        filter = new { must = new[] { new { key = "source", match = new { value = source } } } }
    }, ct);
    if (!response.IsSuccessStatusCode)
        throw new InvalidOperationException($"Qdrant delete failed: {await response.Content.ReadAsStringAsync(ct)}");
}

void DeleteSourceFromSqlite(string source)
{
    using var db = new SqliteConnection(sqliteConnectionString);
    db.Open();
    using var tx = db.BeginTransaction();
    foreach (var table in new[] { "chunks_fts", "chunks" }) {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"DELETE FROM {table} WHERE source = $source";
        cmd.Parameters.AddWithValue("$source", source);
        cmd.ExecuteNonQuery();
    }
    tx.Commit();
}

void SaveLexicalChunk(string id, string source, int chunkIndex, string text)
{
    using var db = new SqliteConnection(sqliteConnectionString);
    db.Open();
    using var tx = db.BeginTransaction();
    using (var cmd = db.CreateCommand()) {
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO chunks(id, source, chunk_index, text) VALUES ($id,$source,$idx,$text) ON CONFLICT(id) DO UPDATE SET source=excluded.source, chunk_index=excluded.chunk_index, text=excluded.text";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$source", source);
        cmd.Parameters.AddWithValue("$idx", chunkIndex);
        cmd.Parameters.AddWithValue("$text", text);
        cmd.ExecuteNonQuery();
    }
    using (var cmd = db.CreateCommand()) {
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM chunks_fts WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }
    using (var cmd = db.CreateCommand()) {
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO chunks_fts(id, source, chunk_index, text) VALUES ($id,$source,$idx,$text)";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$source", source);
        cmd.Parameters.AddWithValue("$idx", chunkIndex);
        cmd.Parameters.AddWithValue("$text", text);
        cmd.ExecuteNonQuery();
    }
    tx.Commit();
}

List<LexicalHit> KeywordSearch(string query, int limit)
{
    // Quote each word so user input cannot inject FTS operators or syntax.
    var terms = Regex.Matches(query, @"[\p{L}\p{N}_]+")
        .Select(m => m.Value)
        .Where(s => !string.IsNullOrWhiteSpace(s))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(s => "\"" + s.Replace("\"", "\"\"") + "\"")
        .ToArray();
    if (terms.Length == 0) return new List<LexicalHit>();
    var matchQuery = string.Join(" OR ", terms);
    var hits = new List<LexicalHit>();
    using var db = new SqliteConnection(sqliteConnectionString);
    db.Open();
    using var cmd = db.CreateCommand();
    cmd.CommandText = """
        SELECT id, source, chunk_index, text, bm25(chunks_fts) AS bm25_score
        FROM chunks_fts
        WHERE chunks_fts MATCH $query
        ORDER BY bm25_score ASC
        LIMIT $limit
        """;
    cmd.Parameters.AddWithValue("$query", matchQuery);
    cmd.Parameters.AddWithValue("$limit", limit);
    using var reader = cmd.ExecuteReader();
    while (reader.Read()) {
        hits.Add(new LexicalHit(
            reader.GetString(0), reader.GetString(1), reader.GetInt32(2),
            reader.GetString(3), reader.GetDouble(4)));
    }
    return hits;
}

async Task<List<HybridHit>> HybridSearch(string query, int requestedLimit, CancellationToken ct)
{
    var candidateLimit = Math.Clamp(requestedLimit * 4, 20, 100);
    var vector = await Embed(query, true, ct);
    var vectorResponse = await qdrant.PostAsJsonAsync($"/collections/{collection}/points/query", new {
        query = vector, limit = candidateLimit, with_payload = true
    }, ct);
    if (!vectorResponse.IsSuccessStatusCode)
        throw new InvalidOperationException($"Qdrant vector search failed: {await vectorResponse.Content.ReadAsStringAsync(ct)}");
    var vectorJson = await vectorResponse.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: ct);
    var points = vectorJson?["result"]?["points"]?.AsArray() ?? new JsonArray();

    var combined = new Dictionary<string, HybridHit>(StringComparer.OrdinalIgnoreCase);
    var denseRank = 0;
    foreach (var p in points) {
        var id = p?["id"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(id)) continue;
        denseRank++;
        var payload = p?["payload"];
        var hit = new HybridHit(
            id,
            payload?["source"]?.GetValue<string>() ?? "",
            payload?["chunkIndex"]?.GetValue<int>() ?? 0,
            payload?["text"]?.GetValue<string>() ?? "",
            p?["score"]?.GetValue<double>() ?? 0,
            denseRank,
            null,
            1.0 / (60 + denseRank));
        combined[id] = hit;
    }

    var keywordHits = KeywordSearch(query, candidateLimit);
    for (var i = 0; i < keywordHits.Count; i++) {
        var k = keywordHits[i];
        var keywordRank = i + 1;
        if (combined.TryGetValue(k.Id, out var existing)) {
            combined[k.Id] = existing with {
                KeywordRank = keywordRank,
                Bm25Score = k.Bm25Score,
                FusionScore = existing.FusionScore + 1.0 / (60 + keywordRank)
            };
        } else {
            combined[k.Id] = new HybridHit(
                k.Id, k.Source, k.ChunkIndex, k.Text, null, null,
                keywordRank, 1.0 / (60 + keywordRank), k.Bm25Score);
        }
    }

    return combined.Values
        .OrderByDescending(h => h.FusionScore)
        .Take(requestedLimit)
        .ToList();
}

EnsureLexicalIndex();

app.MapGet("/api/health", async (CancellationToken ct) => {
    var o = await ollama.GetAsync("/api/tags", ct);
    var q = await qdrant.GetAsync("/", ct);
    return Results.Ok(new {
        ollama = o.IsSuccessStatusCode ? "connected" : "unavailable",
        qdrant = q.IsSuccessStatusCode ? "connected" : "unavailable",
        lexicalIndex = File.Exists(indexPath) ? "ready" : "unavailable",
        embeddingModel, chatModel, collection,
        searchMode = "Hybrid: dense vector + SQLite FTS5 BM25 + Reciprocal Rank Fusion"
    });
});

app.MapPost("/api/ingest", async (CancellationToken ct) => {
    await EnsureCollection(ct);
    EnsureLexicalIndex();
    var folder = Path.Combine(app.Environment.ContentRootPath, "data", "blogs");
    Directory.CreateDirectory(folder);
    var paths = Directory.GetFiles(folder, "*.txt");
    if (paths.Length == 0) return Results.BadRequest(new { error = $"No .txt files found in {folder}" });

    var total = 0;
    foreach (var path in paths) {
        var source = Path.GetFileName(path);
        await DeleteSourceFromQdrant(source, ct);
        DeleteSourceFromSqlite(source);
        var chunks = Chunk(await File.ReadAllTextAsync(path, ct));
        for (var i = 0; i < chunks.Count; i++) {
            var id = StableId(source, i);
            var vector = await Embed(chunks[i], false, ct);
            var response = await qdrant.PutAsJsonAsync($"/collections/{collection}/points?wait=true", new {
                points = new[] { new { id, vector, payload = new { source, chunkIndex = i, text = chunks[i] } } }
            }, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Qdrant upsert failed: {await response.Content.ReadAsStringAsync(ct)}");
            SaveLexicalChunk(id, source, i, chunks[i]);
            total++;
        }
    }
    return Results.Ok(new { filesProcessed = paths.Length, totalChunks = total, collection, lexicalIndex = indexPath });
});

app.MapPost("/api/search", async (SearchRequest request, CancellationToken ct) => {
    if (string.IsNullOrWhiteSpace(request.Query))
        return Results.BadRequest(new { error = "Query is required." });
    await EnsureCollection(ct);
    var results = await HybridSearch(request.Query, Math.Clamp(request.Limit ?? 5, 1, 20), ct);
    return Results.Ok(new {
        query = request.Query,
        searchMode = "hybrid",
        fusion = "Reciprocal Rank Fusion (RRF)",
        results = results.Select(h => new {
            score = h.FusionScore,
            denseScore = h.DenseScore,
            denseRank = h.DenseRank,
            keywordRank = h.KeywordRank,
            bm25Score = h.Bm25Score,
            source = h.Source,
            chunkIndex = h.ChunkIndex,
            text = h.Text
        })
    });
});

app.MapPost("/api/article", async (ArticleRequest request, CancellationToken ct) => {
    if (string.IsNullOrWhiteSpace(request.Topic))
        return Results.BadRequest(new { error = "Topic is required." });
    await EnsureCollection(ct);
    var hits = await HybridSearch(request.Topic, Math.Clamp(request.Limit ?? 8, 1, 20), ct);
    var context = new StringBuilder();
    var sources = new List<string>();
    foreach (var hit in hits) {
        context.AppendLine($"[Source: {hit.Source}, chunk {hit.ChunkIndex}]");
        context.AppendLine(hit.Text);
        context.AppendLine();
        sources.Add(hit.Source);
    }
    if (sources.Count == 0)
        return Results.BadRequest(new { error = "No context found. Ingest blogs first." });

    var prompt = "You are an expert article writer. Write an original, coherent article grounded in the source passages below. " +
        "Do not invent facts, statistics, or quotations. Synthesize ideas rather than copying passages verbatim. " +
        "If the sources do not support a claim, omit it. Include a title, introduction, descriptive headings, conclusion, " +
        "and a short Sources Used list naming source files.\n\nRequested topic: " + request.Topic +
        "\n\nSource passages:\n" + context;
    var generation = await ollama.PostAsJsonAsync("/api/generate", new {
        model = chatModel, prompt, stream = false
    }, ct);
    if (!generation.IsSuccessStatusCode)
        return Results.Problem(await generation.Content.ReadAsStringAsync(ct), statusCode: (int)generation.StatusCode);
    var generated = await generation.Content.ReadFromJsonAsync<JsonObject>(cancellationToken: ct);
    return Results.Ok(new {
        topic = request.Topic,
        searchMode = "hybrid",
        article = generated?["response"]?.GetValue<string>() ?? "",
        sources = sources.Distinct().ToArray()
    });
});

app.Run();

record SearchRequest(string Query, int? Limit);
record ArticleRequest(string Topic, int? Limit);
record LexicalHit(string Id, string Source, int ChunkIndex, string Text, double Bm25Score);
record HybridHit(
    string Id,
    string Source,
    int ChunkIndex,
    string Text,
    double? DenseScore,
    int? DenseRank,
    int? KeywordRank,
    double FusionScore,
    double? Bm25Score = null);
