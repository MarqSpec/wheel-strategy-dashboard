using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MarqSpec.WheelStrategyDashboard.IntegrationTests;

// reference: CONVENTIONS.md §8.2
/// <summary>
/// The real API as a child process, started from <c>APP_SERVER_COMMAND</c> (default: <c>dotnet run</c> from
/// source) on a free loopback port, with its stdout and stderr captured for the tests to read.
/// </summary>
public sealed class AppServer : IAsyncDisposable
{
    private const string DefaultCommand =
        "dotnet run --project src/MarqSpec.WheelStrategyDashboard.Api --no-launch-profile";

    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(4);

    private readonly Process _process;
    private readonly StringBuilder _output = new();
    private readonly Lock _gate = new();

    private AppServer(Process process, Uri baseAddress)
    {
        _process = process;
        BaseAddress = baseAddress;
    }

    /// <summary>Where the server listens: <c>http://127.0.0.1:&lt;port&gt;</c>.</summary>
    public Uri BaseAddress { get; }

    /// <summary>Everything the process has written to stdout and stderr so far.</summary>
    public string Output
    {
        get
        {
            lock (_gate)
            {
                return _output.ToString();
            }
        }
    }

    /// <summary>
    /// Starts the server with <paramref name="environment"/> added to a copy of this process's environment, from
    /// which every inherited <c>ApiKeys__</c> variable is removed so a test sees only the keys it sets.
    /// </summary>
    public static AppServer Start(IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var port = FreePort();
        var command = Environment.GetEnvironmentVariable("APP_SERVER_COMMAND") is { Length: > 0 } configured
            ? configured
            : DefaultCommand;
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe") { ArgumentList = { "/d", "/c", command } }
            : new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", command } };
        info.WorkingDirectory = RepositoryRoot();
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.UseShellExecute = false;

        foreach (var name in info.Environment.Keys.Where(k => k.StartsWith("ApiKeys__", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            info.Environment.Remove(name);
        }

        info.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";

        // `dotnet run` builds first, and a reusable MSBuild node or build server it leaves behind inherits the
        // redirected output and holds it open after the API exits. The child builds without either.
        info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        info.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        foreach (var (name, value) in environment)
        {
            info.Environment[name] = value;
        }

        var process = new Process { StartInfo = info };
        var server = new AppServer(process, new Uri($"http://127.0.0.1:{port}"));
        process.OutputDataReceived += (_, e) => server.Append(e.Data);
        process.ErrorDataReceived += (_, e) => server.Append(e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return server;
    }

    /// <summary>
    /// Waits until <c>GET /metrics</c> answers: 200 from a keyless API (D-18), 401 from one with a key configured,
    /// since the probe presents none (D-24). Throws with the output if the process exits first.
    /// </summary>
    public async Task WaitUntilReadyAsync()
    {
        using var client = new HttpClient { BaseAddress = BaseAddress, Timeout = TimeSpan.FromSeconds(5) };
        var deadline = DateTimeOffset.UtcNow + StartTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (_process.HasExited)
            {
                throw new InvalidOperationException($"The server exited with {_process.ExitCode}:\n{Output}");
            }

            try
            {
                using var response = await client.GetAsync(new Uri("/metrics", UriKind.Relative));
                if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Unauthorized)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
            }
            catch (TaskCanceledException)
            {
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }

        throw new TimeoutException($"The server did not answer within {StartTimeout}:\n{Output}");
    }

    /// <summary>
    /// Waits for the process to exit by itself and returns its exit code. It waits on the exit, not on the end of
    /// the redirected output, which a grandchild that inherited the pipe can hold open; the output is then given a
    /// bounded moment to drain.
    /// </summary>
    public async Task<int> WaitForExitAsync()
    {
        var deadline = DateTimeOffset.UtcNow + StartTimeout;
        while (!_process.HasExited)
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException($"The server did not exit within {StartTimeout}:\n{Output}");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200));
        }

        _process.WaitForExit(TimeSpan.FromSeconds(5));
        return _process.ExitCode;
    }

    /// <summary>Waits until the output holds a line containing every one of <paramref name="parts"/>.</summary>
    public async Task<string> WaitForLineAsync(params string[] parts)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var line = Output.Split('\n').FirstOrDefault(l => parts.All(p => l.Contains(p, StringComparison.Ordinal)));
            if (line is not null)
            {
                return line;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200));
        }

        throw new TimeoutException($"No output line held all of [{string.Join(", ", parts)}]:\n{Output}");
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync();
        }

        _process.Dispose();
    }

    private void Append(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_gate)
        {
            _output.AppendLine(line);
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "global.json")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("No global.json above the test assembly: cannot find the repository root.");
    }
}

/// <summary>Every class that starts a server joins this collection, so two builds never race.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AppServerGroup
{
    /// <summary>The collection's name.</summary>
    public const string Name = "AppServer";
}
