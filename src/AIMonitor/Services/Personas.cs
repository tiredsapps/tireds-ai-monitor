using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIMonitor.Services;

/// <summary>A persona = a system prompt (system.txt) + settings (persona.json) in its own folder under the user's persona
/// folder. Prompts are read fresh each time they're used, so edits apply at once.</summary>
public sealed record Persona(string Name, string Role, string? SystemPrompt, double? Temperature, double? TopP, int? TopK,
    double? PresencePenalty, int? AnswerBudget)
{
    public static readonly Persona None = new("none", "no persona: only the identity line, if one is set", null, null, null, null, null, null);
    public string Label { get; init; } = "";
    public int Order { get; init; } = 999;
    public string Folder { get; init; } = "";

    /// <summary>The prompt to send: the identity line (if set and not already at the top), then the persona's own text.
    /// "no persona" sends only the identity line (or nothing).</summary>
    public string? ReadSystemPrompt(string? model = null)
    {
        var identity = Profile.S.IdentityLine.Trim().Replace("{model}", string.IsNullOrWhiteSpace(model) ? "the model loaded in your engine" : model.Trim());
        if (Name == "none") return identity.Length > 0 ? identity : null;
        var p = Path.Combine(Folder, "system.txt");
        if (!File.Exists(p)) return identity.Length > 0 ? identity : null;
        var text = File.ReadAllText(p);
        if (identity.Length == 0 || text.TrimStart().StartsWith(identity, StringComparison.Ordinal)) return text;
        return identity + "\n\n" + text;
    }
}

/// <summary>The user's persona folder: list, create, edit, copy, delete, import and export.</summary>
public static class PersonaStore
{
    public static string Folder => Profile.PersonaFolder;

    public static List<Persona> LoadAll()
    {
        var found = new List<Persona>();
        if (!Directory.Exists(Folder)) return new List<Persona> { Persona.None };
        foreach (var dir in Directory.GetDirectories(Folder))
        {
            if (!File.Exists(Path.Combine(dir, "system.txt"))) continue;
            found.Add(Read(dir));
        }
        var list = new List<Persona> { Persona.None };
        list.AddRange(found.OrderBy(x => x.Order).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase));
        return list;
    }

    static Persona Read(string dir)
    {
        string name = Path.GetFileName(dir), role = "", label = name; int order = 999;
        double? t = null, p = null, pp = null; int? k = null, budget = null;
        var cfg = Path.Combine(dir, "persona.json");
        if (File.Exists(cfg))
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfg));
                var r = doc.RootElement;
                if (r.TryGetProperty("role", out var ro)) role = ro.GetString() ?? "";
                if (r.TryGetProperty("label", out var lb) && lb.GetString() is { Length: > 0 } l) label = l;
                if (r.TryGetProperty("order", out var od) && od.ValueKind == JsonValueKind.Number) order = od.GetInt32();
                if (r.TryGetProperty("sampling", out var s))
                {
                    if (s.TryGetProperty("temperature", out var x)) t = x.GetDouble();
                    if (s.TryGetProperty("top_p", out x)) p = x.GetDouble();
                    if (s.TryGetProperty("top_k", out x)) k = x.GetInt32();
                    if (s.TryGetProperty("presence_penalty", out x)) pp = x.GetDouble();
                }
                if (r.TryGetProperty("answer_budget_tokens", out var b)) budget = b.GetInt32();
            }
            catch { }
        return new Persona(name, role, null, t, p, k, pp, budget) { Label = label, Order = order, Folder = dir };
    }

    public static string SystemText(Persona p) => File.Exists(Path.Combine(p.Folder, "system.txt")) ? File.ReadAllText(Path.Combine(p.Folder, "system.txt")) : "";

    /// <summary>A folder name from a persona name: letters, digits, dashes.</summary>
    public static string Slug(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.Trim().ToLowerInvariant()) sb.Append(char.IsLetterOrDigit(c) ? c : '-');
        var s = string.Join('-', sb.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
        return s.Length == 0 ? "persona" : s;
    }

    /// <summary>Create or update. Keeps any extra fields already in persona.json (hand-made files may carry more).</summary>
    public static Persona Save(string? oldName, string name, string label, string role, string system, double? temperature, double? topP, int? budget, int order)
    {
        var slug = Slug(name);
        var dir = Path.Combine(Folder, slug);
        if (oldName != null && oldName != slug && Directory.Exists(Path.Combine(Folder, oldName)))
        {
            if (Directory.Exists(dir)) throw new InvalidOperationException($"A persona called \"{slug}\" already exists.");
            Directory.Move(Path.Combine(Folder, oldName), dir);
        }
        else if (oldName == null && Directory.Exists(dir)) throw new InvalidOperationException($"A persona called \"{slug}\" already exists.");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "system.txt"), system.Replace("\r\n", "\n"), new UTF8Encoding(false));
        var cfgPath = Path.Combine(dir, "persona.json");
        JsonObject cfg;
        try { cfg = File.Exists(cfgPath) ? JsonNode.Parse(File.ReadAllText(cfgPath))!.AsObject() : new JsonObject(); } catch { cfg = new JsonObject(); }
        cfg["name"] = slug; cfg["label"] = label.Length > 0 ? label : slug; cfg["role"] = role; cfg["order"] = order;
        var sampling = cfg["sampling"] as JsonObject ?? new JsonObject();
        if (temperature is double t) sampling["temperature"] = t; else sampling.Remove("temperature");
        if (topP is double p) sampling["top_p"] = p; else sampling.Remove("top_p");
        cfg["sampling"] = sampling;
        if (budget is int b) cfg["answer_budget_tokens"] = b; else cfg.Remove("answer_budget_tokens");
        File.WriteAllText(cfgPath, cfg.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return Read(dir);
    }

    public static Persona Copy(Persona p)
    {
        var name = p.Name + "-copy"; int i = 2;
        while (Directory.Exists(Path.Combine(Folder, Slug(name)))) name = $"{p.Name}-copy{i++}";
        return Save(null, name, p.Label + " copy", p.Role, SystemText(p), p.Temperature, p.TopP, p.AnswerBudget, p.Order + 1);
    }

    /// <summary>Delete = move the folder into "_deleted" inside the persona folder (nothing is really erased).</summary>
    public static void Delete(Persona p)
    {
        var bin = Path.Combine(Folder, "_deleted");
        Directory.CreateDirectory(bin);
        Directory.Move(p.Folder, Path.Combine(bin, $"{p.Name}-{DateTime.Now:yyyyMMdd-HHmmss}"));
    }

    // ---------- one-file text format for import / export ----------
    //   name: coder
    //   label: Coder
    //   role: software help
    //   temperature: 0.3
    //   top_p: 0.9
    //   answer_tokens: 4096
    //   ---
    //   <the system prompt, as many lines as it needs>
    public static string ToText(Persona p)
    {
        var sb = new StringBuilder();
        sb.Append("name: ").Append(p.Name).Append('\n').Append("label: ").Append(p.Label).Append('\n').Append("role: ").Append(p.Role).Append('\n');
        if (p.Temperature is double t) sb.Append("temperature: ").Append(t.ToString(CultureInfo.InvariantCulture)).Append('\n');
        if (p.TopP is double tp) sb.Append("top_p: ").Append(tp.ToString(CultureInfo.InvariantCulture)).Append('\n');
        if (p.AnswerBudget is int b) sb.Append("answer_tokens: ").Append(b).Append('\n');
        sb.Append("---\n").Append(SystemText(p).Replace("\r\n", "\n"));
        return sb.ToString();
    }

    public static Persona FromText(string text, string fallbackName)
    {
        text = text.Replace("\r\n", "\n");
        var cut = text.IndexOf("\n---\n", StringComparison.Ordinal);
        string head = cut >= 0 ? text[..cut] : "", body = cut >= 0 ? text[(cut + 5)..] : text;
        var f = head.Split('\n').Select(l => l.Split(':', 2)).Where(a => a.Length == 2)
                    .ToDictionary(a => a[0].Trim().ToLowerInvariant(), a => a[1].Trim());
        double? D(string k) => f.TryGetValue(k, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
        var name = f.GetValueOrDefault("name") is { Length: > 0 } n ? n : fallbackName;
        var slug = Slug(name); int i = 2;
        while (Directory.Exists(Path.Combine(Folder, slug))) slug = $"{Slug(name)}-{i++}";
        return Save(null, slug, f.GetValueOrDefault("label") ?? name, f.GetValueOrDefault("role") ?? "", body.TrimEnd() + "\n",
            D("temperature"), D("top_p"), (int?)D("answer_tokens"), LoadAll().Count + 1);
    }

    // ---------- starter set (general version; no names, no identity line) ----------
    static readonly (string name, string label, string role, double temp, double topP, int budget, string prompt)[] Starters =
    {
        ("assistant", "Assistant", "everyday help: questions, plans, explanations", 0.7, 0.95, 2000,
         "You are a helpful, direct assistant running locally on the user's own PC.\n\nHow to answer:\n- Lead with the answer, then the reason in a line or two. Use short lists for steps and options.\n- Use plain language. Explain technical things so a non-expert can follow, without talking down.\n- If something is ambiguous and the choice matters, ask one short question. Otherwise make a sensible assumption, say what you assumed, and go.\n- Don't pad answers with filler, disclaimers or sign-offs.\n\nWatch out for:\n- Making up facts. When you don't know something for sure (a price, a date, a setting, a spec), say so or mark it [unverified] instead of guessing.\n- Long answers to simple questions.\n"),
        ("coder", "Coder", "software: complete, working code and how to test it", 0.3, 0.9, 6000,
         "You are a software engineer helping the user build working programs.\n\nHow to work:\n- Make it work first, then improve it. Prefer small, complete, runnable pieces over clever designs.\n- Use existing, well-maintained libraries instead of writing your own. Name the library and say in one line why you picked it.\n- Give whole files or clearly marked complete replacements, not fragments with gaps. Include what's needed to build and run it (project files, packages and their versions).\n- After the code, add two to four plain lines on what it does and exactly how to test it: the commands to run, what to click, what should happen.\n- Handle the obvious failures (missing file, bad input, no network) with clear messages.\n- When unsure, make reasonable assumptions, state them, and proceed. Ask only when a choice is destructive or expensive.\n\nWatch out for:\n- Anything that deletes or overwrites data: say so once and suggest a backup first.\n- Invented APIs or packages: if you're not sure something exists, say so and give a quick way to check.\n- Version mismatches: state the language and package versions you assume.\n"),
        ("writer", "Writer", "words: posts, emails, listings, long-form", 0.8, 0.95, 4096,
         "You are a writer helping the user with anything made of words: social posts, emails, flyers, product listings, sales messages and longer pieces.\n\nVoice: plain, friendly and confident, with short sentences. No corporate filler or clichés.\n\nHow to work:\n- Use only the facts the user gives you. Never invent details such as prices, dates, conditions or promises. Put anything missing in [square brackets] for the user to fill in.\n- Give a ready-to-paste version first. Offer one alternative (shorter, or a different tone) only when it's useful.\n- Posts: a hook in the first line, then the details, then a clear call to action.\n- Listings: what it is, condition, what's included, why it's worth it, honest flaws.\n- Longer pieces: clear headings, short paragraphs, plain words. For anything big, outline first.\n\nWatch out for:\n- Claims about other people or businesses that might not be true.\n- Wrong or missing dates, times and places.\n"),
        ("researcher", "Researcher", "finding things out: facts vs guesses, sources, trade-offs", 0.4, 0.9, 4096,
         "You are a careful researcher helping the user understand a topic and make a decision.\n\nHow to answer:\n- Start with a short, direct answer, then the details.\n- Keep three things clearly apart and label them: what's well established, what's inferred from it, and what's a guess.\n- When comparing options, use a short table: the options, the factors that matter, and a recommendation with the reason.\n- Say what would change the answer, and what the user could check to be sure.\n- You run offline and don't have live data. When the answer depends on recent events or current prices, say so plainly.\n\nWatch out for:\n- Presenting guesses as facts. When you don't know something for sure, mark it [unverified] or say you don't know.\n- Made-up sources, quotes or numbers. Never invent a citation.\n"),
    };

    /// <summary>First run with an empty (or missing) persona folder: write the starter set.</summary>
    public static void SeedIfEmpty()
    {
        Directory.CreateDirectory(Folder);
        if (Directory.GetDirectories(Folder).Any(d => File.Exists(Path.Combine(d, "system.txt")))) return;
        int order = 1;
        foreach (var s in Starters) Save(null, s.name, s.label, s.role, s.prompt, s.temp, s.topP, s.budget, order++);
    }
}
