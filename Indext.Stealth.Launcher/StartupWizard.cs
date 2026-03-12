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

        // ─── 3. Docker (n8n) ───────────────────────────────────────────────
        WriteInfo("[3/3] Docker (n8n):");
        WriteInfo("      1 - Run n8n container with current URL");
        WriteInfo("      2 - Print docker command for manual run");
        WriteInfo("      3 - Skip (only start launcher)");
        Console.Write("      Choice (1/2/3, Enter = 3): ");
        string? dockerChoice = Console.ReadLine()?.Trim();
        string urlForDocker = baseUrl ?? "";
        const string defaultContainerName = "n8n";

        if (dockerChoice == "1")
        {
            try
            {
                var args = new List<string> { "run", "-d", "--name", defaultContainerName, "-p", "5678:5678", "-v", "n8n_data:/home/node/.n8n" };
                if (!string.IsNullOrWhiteSpace(urlForDocker))
                {
                    try
                    {
                        var host = new Uri(urlForDocker).Host;
                        var url = urlForDocker.TrimEnd('/') + "/";
                        args.Add("-e"); args.Add("N8N_HOST=" + host);
                        args.Add("-e"); args.Add("N8N_PROTOCOL=https");
                        args.Add("-e"); args.Add("WEBHOOK_URL=" + url);
                        args.Add("-e"); args.Add("N8N_EDITOR_BASE_URL=" + url);
                        args.Add("-e"); args.Add("N8N_SECURE_COOKIE=false");
                    }
                    catch { }
                }
                args.Add("n8nio/n8n");

                var psi = new ProcessStartInfo
                {
                    FileName = "docker",
                    UseShellExecute = false,
                    CreateNoWindow = false
                };
                foreach (var a in args) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                if (p != null)
                {
                    await p.WaitForExitAsync(cancellationToken);
                    if (p.ExitCode == 0)
                        WriteSuccess("      ✓ n8n Docker container started.");
                    else
                        WriteError("      ✗ docker exited with code: " + p.ExitCode);
                }
                else
                    WriteError("      ✗ Failed to start docker.");
            }
            catch (Exception ex)
            {
                WriteError("      ✗ Error: " + ex.Message);
            }
        }
        else if (dockerChoice == "2")
        {
            Console.Write("      Container name (Enter = " + defaultContainerName + "): ");
            string? containerName = Console.ReadLine()?.Trim();
            if (string.IsNullOrWhiteSpace(containerName)) containerName = defaultContainerName;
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
            catch { }
        }
        sb.Append(" n8nio/n8n");
        return sb.ToString();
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
        catch
        {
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

            // Retry loop with token
            while (true)
            {
                bool tokenSaved = await AskAndSaveNgrokTokenAsync();
                if (!tokenSaved)
                    return null;

                // Kill existing ngrok and restart with new token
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
    private static bool AskAndSaveNgrokToken()
    {
        WriteInfo("      If ngrok is not authenticated, enter API token (or press Enter to skip): ");
        Console.Write("      Token: ");
        string? token = Console.ReadLine()?.Trim();
        if (string.IsNullOrEmpty(token)) return false;

        try
        {
            string? ngrokPath = FindNgrokExe() ?? "ngrok";

            using var auth = new Process();
            auth.StartInfo.FileName = ngrokPath;
            auth.StartInfo.Arguments = "config add-authtoken " + token;
            auth.StartInfo.UseShellExecute = false;
            auth.StartInfo.CreateNoWindow = true;
            auth.StartInfo.RedirectStandardOutput = true;
            auth.StartInfo.RedirectStandardError = true;
            auth.Start();

            string error = auth.StandardError.ReadToEnd();
            auth.WaitForExit(10000);

            if (auth.ExitCode == 0)
            {
                WriteSuccess("      ✓ Token saved.");
                return true;
            }

            WriteError("      ✗ Failed to save token (exit code " + auth.ExitCode + "): " + error);
            return false;
        }
        catch (Exception ex)
        {
            WriteError("      ✗ Error while saving token: " + ex.Message);
            return false;
        }
    }
}
