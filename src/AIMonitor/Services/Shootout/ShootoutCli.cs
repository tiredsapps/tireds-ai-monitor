using System.Text;

namespace AIMonitor.Services.Shootout;

/// <summary>Command-line checks (no window): what the Shootout finds on this PC.</summary>
public static class ShootoutCli
{
    public static async Task<int> InventoryAsync(string outFile)
    {
        var sb = new StringBuilder();
        var engines = await Inventory.FindEnginesAsync(CancellationToken.None);
        sb.AppendLine("ENGINES");
        foreach (var e in engines) sb.AppendLine($"  {e.Label} | {e.Exe} | loads: {e.Loads}");
        sb.AppendLine("MODEL FOLDERS");
        foreach (var f in Inventory.ModelFolders()) sb.AppendLine("  " + f);
        sb.AppendLine("MODELS");
        foreach (var m in Inventory.FindModels(engines))
            sb.AppendLine($"  {m.Name} | {m.Format} | {m.Quant} | {m.SizeText} | ctx {m.MaxContext} | kv/token {m.KvBytesPerToken} | {(m.Problem ?? "ok")} | {string.Join(" + ", m.Files.Select(Path.GetFileName))}");
        var cat = Catalog.Load();
        sb.AppendLine($"CATALOG v{cat.Version} ({cat.Source}): {cat.Models.Count} models, {cat.Engines.Count} engines; rejected: {string.Join("; ", cat.Rejected)}");
        sb.AppendLine("CACHE " + Downloads.CacheFolder);
        File.WriteAllText(outFile, sb.ToString());
        return 0;
    }

    /// <summary>Test 10: a pasted link, a lookalike link, and list entries from unknown publishers or forks are all refused.</summary>
    public static async Task<int> RefuseTestAsync(string outFile)
    {
        var sb = new StringBuilder(); int fails = 0;
        void Check(string what, bool refused, string? why) { sb.AppendLine($"{(refused ? "PASS" : "FAIL")}  {what}  →  {(refused ? "refused: " + why : "ALLOWED")}"); if (!refused) fails++; }
        var cat = Catalog.Load();
        var good = cat.Models[0]; var gf = good.Files[0];
        sb.AppendLine($"catalog v{cat.Version} ({cat.Source}): {cat.Models.Count} models, {cat.Engines.Count} engines");
        sb.AppendLine($"control: the listed file {good.UrlOf(gf)} → {(Downloads.Refuse(good.UrlOf(gf), cat) ?? "allowed")}");
        foreach (var url in new[]
        {
            "https://huggingface.co/someone-random/Qwen3-4B-GGUF/resolve/main/Qwen3-4B-Q4_K_M.gguf",            // pasted from a chat
            "https://huggingface.co/unsloth/Qwen3-4B-GGUF/resolve/main/Qwen3-4B-Q4_K_M.gguf",                // right repo, but not the pinned revision
            good.UrlOf(gf).Replace("huggingface.co", "huggingface.co.evil.example"),                         // lookalike host
            good.UrlOf(gf).Replace("https://", "http://"),                                                   // not https
            "https://github.com/someone/llama.cpp/releases/download/b13335/llama-b13335-bin-win-cuda-13.5-x64.zip",   // a fork
            "https://example.com/model.gguf",
        })
            Check("link " + url, Downloads.Refuse(url, cat) is not null, Downloads.Refuse(url, cat));
        // list entries that break the rules (as an updated list might carry them): unknown publisher, fork, an .exe, no checksum
        var bad = $$"""
        { "version": 999, "updated": "2026-12-31", "models": [
          { "id": "x1", "name": "Random", "publisher": "someone-random", "repo": "someone-random/X-GGUF", "revision": "{{new string('a', 40)}}", "format": "GGUF", "quant": "Q4_K_M", "license": "MIT", "engines": ["LlamaCpp"], "files": [ { "path": "x.gguf", "size": 100, "sha256": "{{new string('b', 64)}}" } ] },
          { "id": "x2", "name": "No checksum", "publisher": "unsloth", "repo": "unsloth/X-GGUF", "revision": "{{new string('a', 40)}}", "format": "GGUF", "quant": "Q4_K_M", "license": "MIT", "engines": ["LlamaCpp"], "files": [ { "path": "x.gguf", "size": 100, "sha256": "" } ] },
          { "id": "x3", "name": "A program", "publisher": "unsloth", "repo": "unsloth/X-GGUF", "revision": "{{new string('a', 40)}}", "format": "GGUF", "quant": "Q4_K_M", "license": "MIT", "engines": ["LlamaCpp"], "files": [ { "path": "setup.exe", "size": 100, "sha256": "{{new string('b', 64)}}" } ] } ],
          "engines": [ { "id": "y1", "kind": "LlamaCpp", "name": "fork", "repo": "someone/llama.cpp", "tag": "b1", "license": "MIT", "files": [ { "name": "x.zip", "size": 100, "sha256": "{{new string('b', 64)}}" } ] } ] }
        """;
        var parsed = Catalog.Parse(bad, "test");
        sb.AppendLine($"bad list: {parsed.Models.Count} models and {parsed.Engines.Count} engines accepted; rejected: {string.Join("; ", parsed.Rejected)}");
        if (parsed.Models.Count + parsed.Engines.Count > 0) { fails++; sb.AppendLine("FAIL  a bad entry was accepted"); } else sb.AppendLine("PASS  every bad entry was rejected");
        // and the downloader itself refuses an entry that isn't on the loaded list, even a well-formed one
        var forged = new CatalogEntry { Id = "forged", Kind = "model", Name = "forged", Repo = "unsloth/Forged-GGUF", Revision = new string('c', 40), Format = "GGUF", Quant = "Q4_K_M", License = "MIT", Engines = { "LlamaCpp" }, Files = { new CatalogFile("Forged.gguf", 1000, new string('d', 64)) } };
        try { await Downloads.DownloadAsync(forged, cat, _ => { }, _ => Task.CompletedTask, CancellationToken.None); fails++; sb.AppendLine("FAIL  a well-formed entry not on the list was downloaded"); }
        catch (Exception ex) { sb.AppendLine("PASS  well-formed entry not on the list → " + ex.Message); }
        sb.AppendLine(Directory.Exists(Path.Combine(Downloads.CacheFolder, "models", "unsloth", "forged")) ? "FAIL  a folder was made for it" : "PASS  nothing was written for it");
        sb.AppendLine(fails == 0 ? "RESULT PASS" : $"RESULT FAIL ({fails})");
        File.WriteAllText(outFile, sb.ToString());
        return fails == 0 ? 0 : 1;
    }
}
