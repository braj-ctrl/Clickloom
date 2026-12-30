using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Clickloom.Core;

/// <summary>A helper program that runs in the background and answers on this PC only.</summary>
public sealed class LocalServer : IDisposable
{
    readonly Process _process;
    readonly Queue<string> _lastLines = new();
    public string BaseUrl { get; }

    LocalServer(Process p, string baseUrl) { _process = p; BaseUrl = baseUrl; }

    public static async Task<LocalServer> Start(string exe, Func<int, IEnumerable<string>> args, string healthPath, HttpClient http, TimeSpan timeout,
        IDictionary<string, string>? env = null, string? workDir = null, CancellationToken ct = default)
    {
        int port;
        using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); port = ((IPEndPoint)l.LocalEndpoint).Port; }
        var info = new ProcessStartInfo(exe, args(port)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = workDir ?? "" };
        foreach (var (k, v) in env ?? new Dictionary<string, string>()) info.Environment[k] = v;
        var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {exe}.");
        var server = new LocalServer(process, $"http://127.0.0.1:{port}");
        void Keep(object _, DataReceivedEventArgs e) { if (e.Data is null) return; lock (server._lastLines) { server._lastLines.Enqueue(e.Data); if (server._lastLines.Count > 20) server._lastLines.Dequeue(); } }
        process.OutputDataReceived += Keep; process.ErrorDataReceived += Keep;
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        try
        {
            for (var end = DateTime.UtcNow + timeout; DateTime.UtcNow < end;)
            {
                if (process.HasExited) throw new InvalidOperationException($"{Path.GetFileName(exe)} stopped while starting:\n{server.LastLines()}");
                try { using var r = await http.GetAsync(server.BaseUrl + healthPath, ct); if (r.IsSuccessStatusCode) return server; }
                catch (HttpRequestException) { }
                await Task.Delay(300, ct);
            }
            throw new TimeoutException($"{Path.GetFileName(exe)} did not start in time:\n{server.LastLines()}");
        }
        catch { server.Dispose(); throw; }
    }

    string LastLines() { lock (_lastLines) return string.Join('\n', _lastLines); }

    public void Dispose()
    {
        try { _process.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _process.Dispose();
    }
}

public static class Searx
{
    /// <param name="dir">The packed "search" folder next to the app.</param>
    public static Task<LocalServer> Start(string dir, string dataDir, HttpClient http, CancellationToken ct = default)
    {
        Directory.CreateDirectory(dataDir);
        return LocalServer.Start(Path.Combine(dir, "python", "python.exe"),
            port => ["-I", Path.Combine(dir, "run.py"), port.ToString()], "/healthz", http, TimeSpan.FromSeconds(60),
            new Dictionary<string, string>
            {
                ["SEARXNG_SETTINGS_PATH"] = Path.Combine(dir, "settings.yml"),
                ["SEARXNG_SECRET"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                ["TEMP"] = dataDir, ["TMP"] = dataDir,
            }, dir, ct);
    }
}

/// <summary>The built-in Bonsai model: downloads it once, then runs it with llama.cpp.</summary>
public sealed class Bonsai(string dataDir, HttpClient http)
{
    public const string LlamaTag = "b11669";
    public static readonly string[] Sizes = ["4B", "9B"];

    static string FileName(string size) => $"Ternary-Bonsai-2-{size}-Q2_0.gguf";
    static string Repo(string size) => $"https://huggingface.co/prism-ml/Ternary-Bonsai-2-{size}-gguf/resolve/main/";
    string ModelPath(string size) => Path.Combine(dataDir, "models", FileName(size));
    string LlamaDir => Path.Combine(dataDir, "llama-" + LlamaTag);

    public bool IsReady(string size) => File.Exists(ModelPath(size)) && FindServer() is not null;

    string? FindServer() => Directory.Exists(LlamaDir) ? Directory.EnumerateFiles(LlamaDir, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault() : null;

    public async Task Download(string size, IProgress<(string What, double Share)> progress, CancellationToken ct)
    {
        if (FindServer() is null)
        {
            var release = JsonNode.Parse(await http.GetStringAsync($"https://api.github.com/repos/ggml-org/llama.cpp/releases/tags/{LlamaTag}", ct))!;
            // The Vulkan build uses the graphics card when there is one and the processor when there is not.
            var asset = release["assets"]!.AsArray().FirstOrDefault(a => ((string)a!["name"]!).EndsWith("bin-win-vulkan-x64.zip"))
                ?? throw new InvalidOperationException("The AI engine's download was not found.");
            var hash = ((string?)asset["digest"])?.Replace("sha256:", "") ?? throw new InvalidOperationException("The AI engine's download has no checksum.");
            var zip = Path.Combine(dataDir, "llama.zip");
            await Fetch((string)asset["browser_download_url"]!, zip, hash, "AI engine", progress, ct);
            var temp = LlamaDir + ".part";
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            System.IO.Compression.ZipFile.ExtractToDirectory(zip, temp);
            Directory.Move(temp, LlamaDir);
            File.Delete(zip);
        }
        if (!File.Exists(ModelPath(size)))
        {
            var sums = await http.GetStringAsync(Repo(size) + "SHA256SUMS", ct);
            var line = sums.Split('\n').FirstOrDefault(l => l.TrimEnd().EndsWith(FileName(size))) ?? throw new InvalidOperationException("The model's checksum was not found.");
            await Fetch(Repo(size) + FileName(size), ModelPath(size), line.Trim().Split(' ', '\t')[0], $"Bonsai {size}", progress, ct);
        }
    }

    async Task Fetch(string url, string path, string sha256, string what, IProgress<(string, double)> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + ".part";
        using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            await using var from = await response.Content.ReadAsStreamAsync(ct);
            await using var to = File.Create(part);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 20];
            long done = 0, total = response.Content.Headers.ContentLength ?? 0;
            for (int n; (n = await from.ReadAsync(buffer, ct)) > 0;)
            {
                hash.AppendData(buffer, 0, n);
                await to.WriteAsync(buffer.AsMemory(0, n), ct);
                done += n;
                if (total > 0) progress.Report((what, (double)done / total));
            }
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"The download of {what} was damaged. Please try again.");
        }
        File.Move(part, path, true);
    }

    public Task<LocalServer> Start(string size, CancellationToken ct = default) =>
        LocalServer.Start(FindServer() ?? throw new InvalidOperationException("The AI engine is not installed."),
            port => ["-m", ModelPath(size), "--host", "127.0.0.1", "--port", port.ToString(), "-c", "16384", "-ngl", "99", "--jinja"],
            "/health", http, TimeSpan.FromMinutes(3), ct: ct);

    /// <summary>Thinking is off: it makes each step several times slower on an ordinary PC.</summary>
    public static IModel Model(HttpClient http, LocalServer server) => new OpenAiFormatModel(http, server.BaseUrl + "/v1", "bonsai", null, JsonMode.Schema,
        new JsonObject { ["temperature"] = 0.2, ["max_tokens"] = 1024, ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false } });
}
