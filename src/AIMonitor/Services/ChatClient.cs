using System.Diagnostics;
using System.Text;
using AIMonitor.Services.Engines;

namespace AIMonitor.Services;

/// <summary>Counts the tokens an attachment adds: the engine's own counter if it has one, else a llama.cpp
/// llama-tokenize + GGUF named in settings (exact for that model), else an estimate (clearly marked as one).</summary>
public static class TokenCounter
{
    public enum How { Engine, Tokenizer, Estimate }

    public static async Task<(int tokens, How how)> CountAsync(IEngine? engine, string model, string text, CancellationToken ct = default)
    {
        if (engine != null && engine.Caps.CountTokens)
            try { if (await engine.CountTokensAsync(model, text, ct) is int n) return (n, How.Engine); } catch { }
        var exe = Profile.S.TokenizerExe; var gguf = Profile.S.TokenizerModel;
        if (exe.Length > 0 && gguf.Length > 0 && File.Exists(exe) && File.Exists(gguf))
        {
            // the text may be private: keep the scratch copy inside the user's own data folder
            var tmpDir = Path.Combine(Paths.Data, "tmp"); Directory.CreateDirectory(tmpDir);
            var tmp = Path.Combine(tmpDir, $"tok-{Guid.NewGuid():N}.txt");
            try
            {
                await File.WriteAllTextAsync(tmp, text, new UTF8Encoding(false), ct);
                var psi = AIMonitor.Commands.Cmd.Captured(exe);
                foreach (var a in new[] { "-m", gguf, "-f", tmp, "--show-count", "--log-disable", "--ids" }) psi.ArgumentList.Add(a);
                using var p = AIMonitor.Commands.Cmd.Start(psi, "count tokens")!;
                var o = p.StandardOutput.ReadToEndAsync(ct); var e = p.StandardError.ReadToEndAsync(ct);
                await p.WaitForExitAsync(ct);
                var m = System.Text.RegularExpressions.Regex.Match(await o + await e, @"Total number of tokens: (\d+)");
                if (m.Success) return (int.Parse(m.Groups[1].Value), How.Tokenizer);
            }
            catch { }
            finally { try { File.Delete(tmp); } catch { } }
        }
        return ((int)Math.Ceiling(text.Length / 4.0), How.Estimate);
    }
}
