using System.Diagnostics;
using System.Text.Json;

namespace MahjongXiv.Engine.Akagi;

/// <summary>Scores legal Akagi action ids for a table snapshot. Null means "no answer" (callers fall back).</summary>
public interface IAkagiScorer
{
    /// <summary>action id -> probability, softmaxed over the legal ids that were sent.</summary>
    IReadOnlyDictionary<int, double>? Eval(string requestJson);
}

/// <summary>
/// Talks to the <c>akagi_stdio</c> helper process (the Akagi native bot) over line-based JSON.
/// One request line in, one reply line out. A hung or dead helper is killed and restarted on the
/// next call, so the plugin never blocks the game thread for longer than <c>timeoutMs</c>.
/// </summary>
public sealed class AkagiBotClient : IAkagiScorer, IDisposable
{
    private readonly string exePath;
    private readonly int timeoutMs;
    private readonly object gate = new();
    private Process? proc;
    private int failures;

    public AkagiBotClient(string exePath, int timeoutMs = 1500)
    {
        this.exePath = exePath;
        this.timeoutMs = timeoutMs;
    }

    public string? LastError { get; private set; }

    public bool IsAlive => proc is { HasExited: false };

    /// <summary>Find the helper next to the plugin, in a dev checkout, or via the AKAGI_STDIO variable.</summary>
    public static string? FindExecutable(string? pluginDir)
    {
        string name = OperatingSystem.IsWindows() ? "akagi_stdio.exe" : "akagi_stdio";
        var candidates = new List<string>();

        string? env = Environment.GetEnvironmentVariable("AKAGI_STDIO");
        if (!string.IsNullOrWhiteSpace(env))
            candidates.Add(env);

        if (pluginDir is not null)
        {
            candidates.Add(Path.Combine(pluginDir, name));
            candidates.Add(Path.Combine(pluginDir, "akagi_bot", name));
        }

        // Dev checkout: walk up from the binary looking for akagi_bot/target/release.
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir is not null; i++, dir = Path.GetDirectoryName(dir))
            candidates.Add(Path.Combine(dir, "akagi_bot", "target", "release", name));

        return candidates.FirstOrDefault(File.Exists);
    }

    public IReadOnlyDictionary<int, double>? Eval(string requestJson)
    {
        lock (gate)
        {
            if (failures >= 3)
                return null; // give up for this session rather than stall every turn

            try
            {
                string? line = RoundTrip(requestJson);
                if (line is null)
                    return Fail("no reply (timeout or helper exited)");

                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement root = doc.RootElement;
                if (root.TryGetProperty("error", out JsonElement err))
                    return Fail($"helper error: {err.GetString()}");
                if (!root.TryGetProperty("scores", out JsonElement scores))
                    return Fail("reply had no scores");

                var result = new Dictionary<int, double>();
                foreach (JsonElement s in scores.EnumerateArray())
                    result[s.GetProperty("id").GetInt32()] = s.GetProperty("p").GetDouble();

                failures = 0;
                return result;
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }
    }

    private IReadOnlyDictionary<int, double>? Fail(string message)
    {
        failures++;
        LastError = message;
        Kill();
        return null;
    }

    private string? RoundTrip(string requestJson)
    {
        if (proc is not { HasExited: false })
            Start();

        proc!.StandardInput.WriteLine(requestJson);
        proc.StandardInput.Flush();

        Task<string?> read = proc.StandardOutput.ReadLineAsync();
        return read.Wait(timeoutMs) ? read.Result : null;
    }

    private void Start()
    {
        Kill();
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty,
        };
        psi.ArgumentList.Add("--players");
        psi.ArgumentList.Add("4");
        proc = Process.Start(psi) ?? throw new InvalidOperationException("could not start " + exePath);
        proc.ErrorDataReceived += (_, _) => { };
        proc.BeginErrorReadLine();
    }

    private void Kill()
    {
        try
        {
            if (proc is { HasExited: false })
                proc.Kill(entireProcessTree: true);
        }
        catch
        {
            // already gone
        }

        proc?.Dispose();
        proc = null;
    }

    public void Dispose()
    {
        lock (gate)
            Kill();
    }
}
