using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.IO;

namespace Indext.Stealth.Launcher;

/// <summary>
/// Interactive console wizard for Edge, ngrok, and Docker before starting the server.
/// </summary>
public static class StartupWizard
{
    private const string NgrokApiLocal = "http://127.0.0.1:4040/api/tunnels";

    public static void WriteSuccess(string text) => WriteColored(text, ConsoleColor.Green);
    public static void WriteError(string text) => WriteColored(text, ConsoleColor.Red);
    public static void WriteInfo(string text) => WriteColored(text, ConsoleColor.Cyan);
    public static void WriteStep(string text) => WriteColored(text, ConsoleColor.Yellow);
    public static void WriteColored(string text, ConsoleColor color)
    {
        var prev = Console.ForegroundColor;
        try { Console.ForegroundColor = color; Console.WriteLine(text); }
        finally { Console.ForegroundColor = prev; }
    }

    /// <summary>
    /// Runs the wizard; returns the chosen webhook/base URL for n8n (if any) for Docker command.
    /// </summary>
    public static async Task<string?> RunAsync(ServerConfig config, CancellationToken cancellationToken = default)
    {
        string? baseUrl = null;
        int port = config.ListenPort;

        Console.WriteLine();
        WriteStep("═══════════════════════════════════════════════════════════");
        WriteStep("  Indext Stealth Launcher - Startup");
        WriteStep("═══════════════════════════════════════════════════════════");
        Console.WriteLine();

        // ─── 1. MS Edge ─────────────────────────────────────────────────────
        WriteInfo("[1/3] Start Microsoft Edge with remote debugging?");
        Console.Write("      (y/n, Enter = n): ");
        string? edgeAnswer = Console.ReadLine()?.Trim().ToLowerInvariant();
        if (edgeAnswer == "y" || edgeAnswer == "yes")
        {
            try
            {
                int cdpPort = config.CdpPort > 0 ? config.CdpPort : 9222;
                var psi = new ProcessStartInfo
                {
                    FileName = "msedge.exe",
                    Arguments = $"--remote-debugging-port={cdpPort}",
                    UseShellExecute = true
                };
                Process.Start(psi);
                WriteSuccess("      ✓ Edge started (CDP port: " + cdpPort + ")");
            }
            catch (Exception ex)
            {
                WriteError("      ✗ Failed to start Edge: " + ex.Message);
            }
        }
        else
            WriteInfo("      Skipping Edge.");
        Console.WriteLine();

        // ─── 2. Ngrok ──────────────────────────────────────────────────────
        WriteInfo("[2/3] Ngrok:");
        WriteInfo("      1 - Start ngrok (public URL for remote access)");
        WriteInfo("      2 - Use existing ngrok URL (already running)");
        WriteInfo("      3 - Skip");
        Console.Write("      Choice (1/2/3, Enter = 3): ");
        string? ngrokChoice = Console.ReadLine()?.Trim();
        if (ngrokChoice == "1")
        {
            Console.Write("      Port for ngrok (Enter = " + port + " from config): ");
            string? portStr = Console.ReadLine()?.Trim();
            int ngrokPort = port;
            if (!string.IsNullOrEmpty(portStr) && int.TryParse(portStr, out int p) && p > 0 && p < 65536)
                ngrokPort = p;
            baseUrl = await RunNgrokAndGetUrlAsync(ngrokPort, cancellationToken);
            if (!string.IsNullOrEmpty(baseUrl))
                WriteSuccess("      ✓ Ngrok URL: " + baseUrl);
        }
        else if (ngrokChoice == "2")
        {
            Console.Write("      Enter existing URL (e.g. https://xxxx.ngrok-free.app): ");
            baseUrl = Console.ReadLine()?.Trim();
            if (!string.IsNullOrEmpty(baseUrl))
            {
                if (!baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    baseUrl = "https://" + baseUrl;
                WriteSuccess("      ✓ Using URL: " + baseUrl);
            }
        }
        else
            WriteInfo("      Skipping ngrok.");
        Console.WriteLine();

        WriteInfo("[3/3] Docker (n8n):");
        WriteInfo("      1 - Auto-setup n8n (recommended, pulls image + starts container)");
        WriteInfo("      2 - Print docker command for manual run");
        WriteInfo("      3 - Skip (only start launcher)");
        Console.Write("      Choice (1/2/3, Enter = 3): ");
        string? dockerChoice = Console.ReadLine()?.Trim();
        string urlForDocker = baseUrl ?? "";

        string containerName = LoadSavedContainerName(); 
        if (dockerChoice == "1" || dockerChoice == "2")
        {
            Console.Write($"      Container name (Enter = {containerName}): ");
            string? cn = Console.ReadLine()?.Trim();
            if (!string.IsNullOrWhiteSpace(cn)) containerName = cn;
            SaveContainerName(containerName); 
        }

        if (dockerChoice == "1")
        {
            await RunDockerN8nAsync(urlForDocker, containerName, cancellationToken);
        }
        else if (dockerChoice == "2")
        {
            string dockerCmd = BuildDockerCommand(urlForDocker, containerName);
            WriteStep("      Docker command for n8n:");
            Console.WriteLine();
            Console.WriteLine(dockerCmd);
            Console.WriteLine();
        }
        else
            WriteInfo("      Skipping Docker.");


        Console.WriteLine();
        WriteStep("═══════════════════════════════════════════════════════════");
        WriteSuccess("  Starting HTTP server...");
        WriteStep("═══════════════════════════════════════════════════════════");
        Console.WriteLine();

        return baseUrl;
    }


    private static async Task RunDockerN8nAsync(
    string baseUrl, string containerName, CancellationToken cancellationToken)
    {
        WriteInfo("      Checking Docker...");
        if (!await IsDockerAvailableAsync(cancellationToken))
        {
            WriteError("      ✗ Docker not found or not running.");
            WriteError("        Install Docker Desktop: https://www.docker.com/products/docker-desktop/");
            WriteError("        After install — restart the launcher.");
            return;
        }
        WriteSuccess("      ✓ Docker is running.");

        WriteInfo($"      Checking for existing container '{containerName}'...");
        bool existed = await RemoveContainerIfExistsAsync(containerName, cancellationToken);
        if (existed)
            WriteInfo($"      Old container '{containerName}' removed.");


        bool imageExists = await IsDockerImagePulledAsync("n8nio/n8n", cancellationToken);
        if (imageExists)
        {
            WriteSuccess("      ✓ n8n image already present, skipping pull.");
        }
        else
        {
            WriteInfo("      Pulling n8nio/n8n image (first run, may take a minute)...");
            bool pulled = await RunDockerCommandAsync(
                new[] { "pull", "n8nio/n8n" },
                printOutput: true,
                cancellationToken: cancellationToken);
            if (!pulled)
            {
                WriteError("      ✗ Failed to pull n8n image. Check your internet connection.");
                return;
            }

            WriteSuccess("      ✓ Image ready.");
        }

      
        WriteInfo("      Starting n8n container...");
        var args = BuildDockerRunArgs(baseUrl, containerName);
        bool started = await RunDockerCommandAsync(args, printOutput: false, cancellationToken: cancellationToken);
        if (!started)
        {
            WriteError("      ✗ Failed to start n8n container.");
            WriteError("        Try running manually:");
            Console.WriteLine("        " + BuildDockerCommand(baseUrl, containerName));
            return;
        }


        WriteInfo("      Waiting for n8n to start");
        bool ready = await WaitForN8nReadyAsync(cancellationToken);
        if (ready)
        {
            WriteSuccess("      ✓ n8n is ready!");
            WriteSuccess("      Open in browser: http://localhost:5678");
            if (!string.IsNullOrEmpty(baseUrl))
                WriteSuccess("      Public URL: " + baseUrl.TrimEnd('/') + ":5678");
        }
        else
        {
            WriteInfo("      n8n is starting (may take 20-30 sec on slow machines).");
            WriteInfo("      Open: http://localhost:5678");
        }
    }

    private static string BuildDockerCommand(string baseUrl, string containerName = "n8n")
    {
        var sb = new StringBuilder();
        sb.Append("docker run -d --name ").Append(containerName).Append(" -p 5678:5678 -v n8n_data:/home/node/.n8n");
        if (!string.IsNullOrWhiteSpace(baseUrl))
        {
            try
            {
                var host = new Uri(baseUrl).Host;
                var url = baseUrl.TrimEnd('/') + "/";
                sb.Append(" -e N8N_HOST=").Append(host)
                  .Append(" -e N8N_PROTOCOL=https")
                  .Append(" -e WEBHOOK_URL=").Append(url)
                  .Append(" -e N8N_EDITOR_BASE_URL=").Append(url)
                  .Append(" -e N8N_SECURE_COOKIE=false");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"      [Docker] URL parse error: {ex.Message}");
            }
        }
        sb.Append(" n8nio/n8n");
        return sb.ToString();
    }


private static async Task<bool> IsDockerImagePulledAsync(string imageName, CancellationToken cancellationToken)
{
    try
    {
        var psi = new ProcessStartInfo
        {
            FileName = "docker",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("images");
        psi.ArgumentList.Add("-q");
        psi.ArgumentList.Add(imageName);

        using var p = Process.Start(psi);
        if (p == null) return false;

        string stdout = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync(cancellationToken);

        return p.ExitCode == 0 && !string.IsNullOrWhiteSpace(stdout);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"      [Docker] Image check error: {ex.Message}");
        return false;
    }
}

    private static async Task<bool> IsDockerAvailableAsync(CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "docker",
                Arguments = "info",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            await p.WaitForExitAsync(cancellationToken);
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"      [Docker] docker info error: {ex.Message}");
            return false;
        }
    }

    private static async Task<bool> RemoveContainerIfExistsAsync(
        string containerName, CancellationToken cancellationToken)
    {
        try
        {
           
            var checkPsi = new ProcessStartInfo
            {
                FileName = "docker",
                Arguments = $"inspect --format={{{{.Id}}}} {containerName}",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var check = Process.Start(checkPsi);
            if (check == null) return false;
            await check.WaitForExitAsync(cancellationToken);
            if (check.ExitCode != 0) return false; 

        
            await RunDockerCommandAsync(
                new[] { "stop", containerName },
                printOutput: false,
                cancellationToken: cancellationToken);

        
            await RunDockerCommandAsync(
                new[] { "rm", containerName },
                printOutput: false,
                cancellationToken: cancellationToken);

            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"      [Docker] Remove container error: {ex.Message}");
            return false;
        }
    }

    private static async Task<bool> RunDockerCommandAsync(
        IEnumerable<string> args, bool printOutput, CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "docker",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var p = Process.Start(psi);
            if (p == null)
            {
                Console.WriteLine("      [Docker] Failed to start docker process.");
                return false;
            }

            var stdoutTask = p.StandardOutput.ReadToEndAsync();
            var stderrTask = p.StandardError.ReadToEndAsync();
            await Task.WhenAll(stdoutTask, stderrTask);
            await p.WaitForExitAsync(cancellationToken);

            if (printOutput)
            {
                string stdout = stdoutTask.Result.Trim();
                string stderr = stderrTask.Result.Trim();
                if (!string.IsNullOrEmpty(stdout))
                    Console.WriteLine("      " + stdout);
                if (!string.IsNullOrEmpty(stderr))
                    Console.WriteLine("      " + stderr);
            }

            if (p.ExitCode != 0)
            {
                string stderr = stderrTask.Result.Trim();
                Console.WriteLine($"      [Docker] Exit code {p.ExitCode}: {stderr}");
            }

            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"      [Docker] Command error: {ex.Message}");
            return false;
        }
    }

    private static string[] BuildDockerRunArgs(string baseUrl, string containerName)
    {
        var args = new List<string>
    {
        "run", "-d",
        "--name", containerName,
        "--restart", "unless-stopped",
        "-p", "5678:5678",
        "-v", "n8n_data:/home/node/.n8n"
    };

        if (!string.IsNullOrWhiteSpace(baseUrl))
        {
            try
            {
                var uri = new Uri(baseUrl);
                string host = uri.Host;
                string url = baseUrl.TrimEnd('/') + "/";

                args.AddRange(new[]
                {
                "-e", $"N8N_HOST={host}",
                "-e", "N8N_PROTOCOL=https",
                "-e", $"WEBHOOK_URL={url}",
                "-e", $"N8N_EDITOR_BASE_URL={url}",
                "-e", "N8N_SECURE_COOKIE=false"
            });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"      [Docker] URL parse error: {ex.Message}");
            }
        }

        args.Add("n8nio/n8n");
        return args.ToArray();
    }

    private static async Task<bool> WaitForN8nReadyAsync(CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        Console.Write("      ");

        for (int i = 0; i < 40; i++)
        {
            try
            {
                await Task.Delay(2000, cancellationToken);
                Console.Write(".");

                var resp = await http.GetAsync("http://localhost:5678/", cancellationToken);
                if ((int)resp.StatusCode < 500)
                {
                    Console.WriteLine(" ready!");
                    return true;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
         
            }
        }

        Console.WriteLine(" timeout.");
        return false;
    }



    private static bool TryStartNgrokProcess(int port, string exePathOrName = "ngrok")
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePathOrName,
                Arguments = "http " + port,
                UseShellExecute = true
            };
            string fullPath = Path.IsPathRooted(exePathOrName) ? exePathOrName : Path.GetFullPath(exePathOrName);
            if (File.Exists(fullPath))
            {
                string? dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir))
                    psi.WorkingDirectory = dir;
            }
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"      [ngrok] Failed to start process: {ex.Message}");
            return false;
        }
    }

    private static string? FindNgrokExe()
    {
        string currentDir = Directory.GetCurrentDirectory();
        string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidates = new[]
        {
            Path.Combine(currentDir, "ngrok.exe"),
            Path.Combine(baseDir, "ngrok.exe"),
            Path.Combine(currentDir, "ngrok"),
            Path.Combine(baseDir, "ngrok")
        };
        foreach (var path in candidates)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                return path;
        }
        return null;
    }

    private static async Task<string?> RunNgrokAndGetUrlAsync(int port, CancellationToken cancellationToken)
    {
        try
        {
            if (!TryStartNgrokProcess(port))
            {
                string? localPath = FindNgrokExe();
                if (!string.IsNullOrEmpty(localPath))
                {
                    WriteInfo("      Retry with: " + localPath);
                    if (!TryStartNgrokProcess(port, localPath))
                    {
                        WriteError("      ✗ Failed to start ngrok.");
                        return null;
                    }
                }
                else
                {
                    WriteInfo("      Retry with .\\ngrok.exe");
                    if (!TryStartNgrokProcess(port, "ngrok.exe") && !TryStartNgrokProcess(port, ".\\ngrok.exe"))
                    {
                        WriteError("      ✗ Failed to start ngrok. Place ngrok.exe next to the launcher or in the current folder.");
                        return null;
                    }
                }
            }

            string? url = await TryGetNgrokUrlAsync(cancellationToken);
            if (!string.IsNullOrEmpty(url))
                return NormalizeUrl(url);

            WriteError("      Failed to get URL from ngrok API (127.0.0.1:4040).");

          
            while (true)
            {
                bool tokenSaved = await AskAndSaveNgrokTokenAsync();
                if (!tokenSaved)
                    return null;

       
                WriteInfo("      Restarting ngrok with new authtoken...");
                KillNgrok();
                await Task.Delay(1000, cancellationToken);

                if (!TryStartNgrokProcess(port))
                {
                    string? localPath = FindNgrokExe();
                    if (!string.IsNullOrEmpty(localPath))
                        TryStartNgrokProcess(port, localPath);
                }

                url = await TryGetNgrokUrlAsync(cancellationToken);
                if (!string.IsNullOrEmpty(url))
                {
                    WriteSuccess("      ✓ Ngrok started successfully after token save.");
                    return NormalizeUrl(url);
                }

                WriteError("      ✗ Still failed to get URL. Token might be incorrect.");
                WriteInfo("      Try again? (y/n): ");
                string? retry = Console.ReadLine()?.Trim().ToLowerInvariant();
                if (retry != "y" && retry != "yes")
                    return null;
            }
        }
        catch (Exception ex)
        {
            WriteError("      ✗ ngrok error: " + ex.Message);
            return null;
        }
    }

    private static async Task<string?> TryGetNgrokUrlAsync(CancellationToken cancellationToken)
    {
        const int maxAttempts = 10;
        Console.Write("      Waiting for ngrok");

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            int delayMs = 800 + attempt * 200;
            await Task.Delay(delayMs, cancellationToken);
            Console.Write(".");

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            try
            {
                var json = await http.GetStringAsync(NgrokApiLocal, cancellationToken);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("tunnels", out var tunnels) && tunnels.GetArrayLength() > 0)
                {
                    var first = tunnels[0];
                    if (first.TryGetProperty("public_url", out var u))
                    {
                        Console.WriteLine(" done");
                        return u.GetString();
                    }
                }
            }
            catch { }
        }

        Console.WriteLine(" failed");
        return null;
    }

    private static void KillNgrok()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("ngrok"))
            {
                try { p.Kill(); p.WaitForExit(3000); } catch { }
            }
        }
        catch { }
    }

    private static string NormalizeUrl(string url)
    {
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return "https://" + url;
        return url;
    }


    private static readonly string ContainerNameFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "container_name.txt");

    private static string LoadSavedContainerName()
    {
        try
        {
            if (File.Exists(ContainerNameFile))
            {
                string saved = File.ReadAllText(ContainerNameFile).Trim();
                if (!string.IsNullOrWhiteSpace(saved)) return saved;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"      [Config] Failed to read container name: {ex.Message}");
        }
        return "n8n";
    }

    private static void SaveContainerName(string name)
    {
        try
        {
            File.WriteAllText(ContainerNameFile, name);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"      [Config] Failed to save container name: {ex.Message}");
        }
    }


    private static async Task<bool> AskAndSaveNgrokTokenAsync()
    {
        WriteInfo("      Enter ngrok authtoken (get it at https://dashboard.ngrok.com/get-started/your-authtoken)");
        WriteInfo("      Press Enter to cancel.");
        Console.Write("      authtoken: ");
        string? token = Console.ReadLine()?.Trim();
        if (string.IsNullOrEmpty(token)) return false;

        try
        {
            string ngrokPath = FindNgrokExe() ?? "ngrok";

            using var auth = new Process();
            auth.StartInfo.FileName = ngrokPath;
            auth.StartInfo.ArgumentList.Add("config");
            auth.StartInfo.ArgumentList.Add("add-authtoken");
            auth.StartInfo.ArgumentList.Add(token);
            auth.StartInfo.UseShellExecute = false;
            auth.StartInfo.CreateNoWindow = true;
            auth.StartInfo.RedirectStandardOutput = true;
            auth.StartInfo.RedirectStandardError = true;

            auth.Start();

            var stdoutTask = auth.StandardOutput.ReadToEndAsync();
            var stderrTask = auth.StandardError.ReadToEndAsync();

            await Task.WhenAll(stdoutTask, stderrTask);
            await auth.WaitForExitAsync();

            string stdout = stdoutTask.Result;
            string stderr = stderrTask.Result;
            string output = (stdout + " " + stderr).Trim();

            WriteInfo("      ngrok output: " + output);

            if (auth.ExitCode == 0)
            {
                WriteSuccess("      ✓ Token saved.");
                return true;
            }

            WriteError($"      ✗ Failed to save authtoken (exit code {auth.ExitCode}): {stderr}");
            return false;
        }
        catch (Exception ex)
        {
            WriteError("      ✗ Error while saving authtoken: " + ex.Message);
            return false;
        }
    }
}
