# Local RAG POC with Hybrid Search (Windows)

Stack: .NET 8 Minimal API, Ollama, Qdrant for dense vector search, SQLite FTS5/BM25 for keyword search, and a plain HTML frontend. Search results are combined with Reciprocal Rank Fusion (RRF). No external AI API is called at runtime.

## Requirements
- .NET 8 SDK
- Docker Desktop running
- Ollama for Windows

## 1. Download local models
```powershell
ollama pull nomic-embed-text
ollama pull llama3.2:3b
ollama list
```

## 2. Start Qdrant
```powershell
docker run -d --name local-qdrant --restart unless-stopped -p 6333:6333 -p 6334:6334 -v qdrant_data:/qdrant/storage qdrant/qdrant
```
If the container already exists, run `docker start local-qdrant`.

## 3. Run the API and web UI
From this folder:
```powershell
dotnet restore
dotnet run --urls http://localhost:5080
```
Open http://localhost:5080.

## 4. Ingest and test
1. Click **Check services**.
2. Put UTF-8 `.txt` files in `data/blogs`.
3. Click **Ingest text files**. This creates dense embeddings in Qdrant and a local SQLite FTS5 index at `data/hybrid-index.db`.
4. Try a broad semantic query such as `How can AI help customer service agents?`.
5. Try an exact-term query such as `Cashfree webhook`.
6. Generate an article. The article endpoint also uses hybrid retrieval.

## How hybrid search works
- **Dense retrieval:** Ollama `nomic-embed-text` embeds the query; Qdrant returns semantically similar chunks.
- **Keyword retrieval:** SQLite FTS5 searches the chunk text and ranks matches with its BM25 function.
- **Fusion:** the API combines the two ranked lists using Reciprocal Rank Fusion (RRF), then returns the top results to the UI or article generator.

The local SQLite index is not a second vector database. It is a full-text keyword index that complements Qdrant.

## Important notes
- `nomic-embed-text` is expected to return 768-dimensional vectors. If you change embedding models, change the dimension and use a new Qdrant collection or recreate the old one.
- Nomic prefixes are used: `search_document:` for chunks and `search_query:` for queries.
- Chunking remains character-based (about 1,200 characters with 180 characters of overlap). You can replace it with token-aware/structure-aware chunking independently of hybrid retrieval.
- This version uses a new Qdrant collection named `blogs_hybrid`, so it won't mix old vector-only results from the original `blogs` collection.
- Re-ingesting the same source files deletes that source's existing records first and then re-adds them, avoiding duplicates for unchanged file names. If you rename a file, its old records under the old name will remain until you remove them or reset the collection/index.
- SQLite database file: `data/hybrid-index.db`. Keep this file with the project; it stores the keyword index.
- This is a local proof of concept. Search quality should be evaluated against your own queries before production use.
