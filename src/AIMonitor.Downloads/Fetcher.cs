using System.Security.Cryptography;

namespace AIMonitor.Downloading;

/// <summary>Downloads a file over HTTPS into a resumable ".part" file, and hashes files. The caller decides what may be
/// fetched; this only refuses redirects to hosts outside <c>allowedHosts</c>.</summary>
public static class Fetcher
{
    static readonly HttpClient Http = MakeHttp();
    static HttpClient MakeHttp()
    {
        var h = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 6, ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("TiredsAIMonitor-Shootout");
        return h;
    }

    /// <summary>Downloads <paramref name="url"/> into <paramref name="part"/> until it holds <paramref name="size"/> bytes.
    /// <paramref name="gate"/> is awaited between chunks so downloads can pause while speed is measured.</summary>
    public static async Task FetchAsync(string url, string part, long size, IReadOnlyCollection<string> allowedHosts, Action<long> progress,
                                        Func<CancellationToken, Task> gate, CancellationToken ct)
    {
        long have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have > size) { File.Delete(part); have = 0; }
        if (have == size) return;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (have > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        var final = resp.RequestMessage?.RequestUri;
        if (final == null || final.Scheme != "https" || !allowedHosts.Any(h => final.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || final.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"The download was sent to an unexpected place ({final?.Host}): stopped.");
        if (have > 0 && resp.StatusCode != System.Net.HttpStatusCode.PartialContent) { have = 0; }   // the server ignored the resume: start over
        resp.EnsureSuccessStatusCode();
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var fs = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
        var buf = new byte[1 << 20];
        long done = have; var last = DateTime.MinValue;
        while (true)
        {
            await gate(ct);
            int n = await src.ReadAsync(buf, ct);
            if (n == 0) break;
            await fs.WriteAsync(buf.AsMemory(0, n), ct);
            done += n;
            if ((DateTime.UtcNow - last).TotalMilliseconds > 500) { progress(done); last = DateTime.UtcNow; }
        }
        progress(done);
        if (done != size) throw new IOException($"got {done:N0} of {size:N0} bytes");
    }

    public static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        using var sha = SHA256.Create();
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 22, FileOptions.SequentialScan | FileOptions.Asynchronous);
        return Convert.ToHexString(await sha.ComputeHashAsync(fs, ct)).ToLowerInvariant();
    }
}
