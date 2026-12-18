using Microsoft.Data.Sqlite;

namespace AIMonitor.Services;

public sealed record ChatInfo(long Id, string Title, string Persona, bool Thinking, string Updated);
public sealed record ChatMessage(long Id, string Role, string Content, string? Reasoning, string? AttachmentName, string? Stats, string? Extras = null);

/// <summary>What a message carries besides its text (stored as JSON in messages.extras): pictures the user attached,
/// the tool steps shown while answering, the sources list, and pictures the AI made.</summary>
public sealed class MsgExtras
{
    public List<string>? Images { get; set; }                 // user: picture files (in <data>\images\in)
    public List<string>? Steps { get; set; }                  // assistant: "Searching: …", "Reading: site.com", …
    public List<SourceRef>? Sources { get; set; }             // assistant: numbered sources
    public List<MadeRef>? Made { get; set; }                  // assistant: pictures it made
    public string? ModelNote { get; set; }                    // older chats only: no longer written or sent (the model copied it as text)
    public List<ToolLogRef>? ToolLog { get; set; }
    public WsRef? Ws { get; set; }                            // assistant: a 🛠 WORKSPACE answer (folder, session, files, steps with output, screenshots)
    public ConfRef? Conf { get; set; }                        // assistant: confidence (when the meter was on)            // assistant: the tool calls it made and their (short) results                    // assistant: extra context kept for the model's next turns (sources, images made)
    public string ToJson() => System.Text.Json.JsonSerializer.Serialize(this, new System.Text.Json.JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
    public static MsgExtras? Parse(string? s) { if (string.IsNullOrEmpty(s)) return null; try { return System.Text.Json.JsonSerializer.Deserialize<MsgExtras>(s); } catch { return null; } }
}
public sealed record SourceRef(int N, string Title, string Url);
public sealed record WsRef(string Dir, string? Session, List<string>? Files, List<WsStepRef>? Work, List<string>? Shots);
public sealed record WsStepRef(string Line, string? Output, bool Failed);
/// <summary>An answer's confidence as stored: the score, how many words, and the words below the strictest threshold
/// (text, probability, kind, up to 3 alternatives with their probabilities), so any sensitivity can be shown later.</summary>
public sealed record ConfRef(double Score, int Words, List<ConfWord> Unsure);
public sealed record ConfWord(int I, string T, double P, string? K, List<string> A, List<double> AP);
public sealed record ToolLogRef(string Id, string Name, string Args, string Result);
public sealed record MadeRef(string Path, string Prompt, string Engine, string Model, int Width, int Height, double Seconds);

/// <summary>Chat history, in the same local database (<data>\aimonitor.db; the workspace account can't read it).</summary>
public sealed partial class Store
{
    void InitChat() => Exec("""
        CREATE TABLE IF NOT EXISTS chats(id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT, persona TEXT, thinking INT,
          created TEXT, updated TEXT);
        CREATE TABLE IF NOT EXISTS messages(id INTEGER PRIMARY KEY AUTOINCREMENT, chat_id INT, role TEXT, content TEXT,
          reasoning TEXT, attachment_name TEXT, stats TEXT, created TEXT);
        CREATE INDEX IF NOT EXISTS ix_messages_chat ON messages(chat_id, id);
        """);

    /// <summary>Older databases get the extras column (pictures, tool steps, sources) added in place; nothing else changes.</summary>
    void InitChatExtras()
    {
        lock (_l)
        {
            using var c = _db.CreateCommand();
            c.CommandText = "SELECT COUNT(*) FROM pragma_table_info('messages') WHERE name='extras'";
            if ((long)c.ExecuteScalar()! == 0) { c.CommandText = "ALTER TABLE messages ADD COLUMN extras TEXT"; c.ExecuteNonQuery(); }
        }
    }

    static string Now => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    public long NewChat(string title, string persona, bool thinking)
    {
        lock (_l)
        {
            using var c = _db.CreateCommand();
            c.CommandText = "INSERT INTO chats(title,persona,thinking,created,updated) VALUES($t,$p,$th,$n,$n); SELECT last_insert_rowid();";
            c.Parameters.AddWithValue("$t", title); c.Parameters.AddWithValue("$p", persona);
            c.Parameters.AddWithValue("$th", thinking ? 1 : 0); c.Parameters.AddWithValue("$n", Now);
            return (long)c.ExecuteScalar()!;
        }
    }

    public long AddMessage(long chatId, string role, string content, string? reasoning, string? attachment, string? stats, string? extras = null)
    {
        lock (_l)
        {
            using var c = _db.CreateCommand();
            c.CommandText = """
                INSERT INTO messages(chat_id,role,content,reasoning,attachment_name,stats,created,extras) VALUES($c,$r,$x,$re,$a,$s,$n,$e);
                UPDATE chats SET updated=$n WHERE id=$c; SELECT last_insert_rowid();
                """;
            c.Parameters.AddWithValue("$c", chatId); c.Parameters.AddWithValue("$r", role); c.Parameters.AddWithValue("$x", content);
            c.Parameters.AddWithValue("$re", (object?)reasoning ?? DBNull.Value); c.Parameters.AddWithValue("$a", (object?)attachment ?? DBNull.Value);
            c.Parameters.AddWithValue("$s", (object?)stats ?? DBNull.Value); c.Parameters.AddWithValue("$n", Now);
            c.Parameters.AddWithValue("$e", (object?)extras ?? DBNull.Value);
            // the INSERT's rowid is read before the UPDATE runs, so take it via a second query
            c.ExecuteNonQuery();
            c.CommandText = "SELECT MAX(id) FROM messages WHERE chat_id=$c";
            return (long)c.ExecuteScalar()!;
        }
    }

    public void UpdateChat(long id, string? title = null, string? persona = null, bool? thinking = null)
    {
        if (title != null) Exec("UPDATE chats SET title=$t WHERE id=$id", ("$t", title), ("$id", id));
        if (persona != null) Exec("UPDATE chats SET persona=$p WHERE id=$id", ("$p", persona), ("$id", id));
        if (thinking != null) Exec("UPDATE chats SET thinking=$th WHERE id=$id", ("$th", thinking.Value ? 1 : 0), ("$id", id));
    }

    public void DeleteChat(long id)
    {
        Exec("DELETE FROM messages WHERE chat_id=$id", ("$id", id));
        Exec("DELETE FROM chats WHERE id=$id", ("$id", id));
    }

    /// <summary>Chats, newest first; with a search text, only chats whose title or messages contain it.</summary>
    public List<ChatInfo> Chats(string? search = null)
    {
        var list = new List<ChatInfo>();
        lock (_l)
        {
            using var c = _db.CreateCommand();
            c.CommandText = string.IsNullOrWhiteSpace(search)
                ? "SELECT id,title,persona,thinking,updated FROM chats ORDER BY updated DESC, id DESC"
                : """
                  SELECT id,title,persona,thinking,updated FROM chats
                  WHERE title LIKE $q ESCAPE '\' OR id IN (SELECT chat_id FROM messages WHERE content LIKE $q ESCAPE '\')
                  ORDER BY updated DESC, id DESC
                  """;
            if (!string.IsNullOrWhiteSpace(search))
                c.Parameters.AddWithValue("$q", "%" + search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%");
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add(new ChatInfo(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3) == 1, r.GetString(4)));
        }
        return list;
    }

    public List<ChatMessage> Messages(long chatId)
    {
        var list = new List<ChatMessage>();
        lock (_l)
        {
            using var c = _db.CreateCommand();
            c.CommandText = "SELECT id,role,content,reasoning,attachment_name,stats,extras FROM messages WHERE chat_id=$c ORDER BY id";
            c.Parameters.AddWithValue("$c", chatId);
            using var r = c.ExecuteReader();
            string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
            while (r.Read()) list.Add(new ChatMessage(r.GetInt64(0), r.GetString(1), r.GetString(2), S(3), S(4), S(5), S(6)));
        }
        return list;
    }
}
