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
        WriteStep("  Indext Stealth Launcher — Startup");
        WriteStep("═══════════════════════════════════════════════════════════");
        Console.WriteLine();

        // ─── 1. MS Edge ─────────────────────────────────────────────────────
        WriteInfo("[1/3] Запустить Microsoft Edge с remote debugging?");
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
                WriteSuccess("      ✓ Edge запущен (порт CDP: " + cdpPort + ")");
            }
            catch (Exception ex)
            {
                WriteError("      ✗ Ошибка запуска Edge: " + ex.Message);
            }
        }
        else
            WriteInfo("      Пропуск Edge.");
        Console.WriteLine();

        // ─── 2. Ngrok ──────────────────────────────────────────────────────
        WriteInfo("[2/3] Ngrok:");
        WriteInfo("      1 — Запустить ngrok");
        WriteInfo("      2 — Указать существующий URL (клиент уже запустил ngrok)");
        WriteInfo("      3 — Пропустить");
        Console.Write("      Выбор (1/2/3, Enter = 3): ");
        string? ngrokChoice = Console.ReadLine()?.Trim();
        if (ngrokChoice == "1")
        {
            Console.Write("      Порт для ngrok (Enter = " + port + " из config): ");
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
            Console.Write("      Введите URL (например https://xxxx.ngrok-free.app): ");
            baseUrl = Console.ReadLine()?.Trim();
            if (!string.IsNullOrEmpty(baseUrl))
            {
                if (!baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    baseUrl = "https://" + baseUrl;
                WriteSuccess("      ✓ Используем URL: " + baseUrl);
            }
        }
        else
            WriteInfo("      Пропуск ngrok.");
        Console.WriteLine();

        // ─── 3. Docker (n8n) ───────────────────────────────────────────────
        WriteInfo("[3/3] Docker (n8n):");
        WriteInfo("      1 — Запустить контейнер n8n с текущим URL");
        WriteInfo("      2 — Показать команду для ручного запуска");
        WriteInfo("      3 — Пропустить (только запуск лаунчера)");
        Console.Write("      Выбор (1/2/3, Enter = 3): ");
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
                        WriteSuccess("      ✓ Контейнер n8n запущен.");
                    else
                        WriteError("      ✗ docker завершился с кодом: " + p.ExitCode);
                }
                else
                    WriteError("      ✗ Не удалось запустить docker.");
            }
            catch (Exception ex)
            {
                WriteError("      ✗ Ошибка: " + ex.Message);
            }
        }
        else if (dockerChoice == "2")
        {
            Console.Write("      Имя контейнера (Enter = " + defaultContainerName + "): ");
            string? containerName = Console.ReadLine()?.Trim();
            if (string.IsNullOrWhiteSpace(containerName)) containerName = defaultContainerName;
            string dockerCmd = BuildDockerCommand(urlForDocker, containerName);
            WriteStep("      Команда для запуска n8n:");
            Console.WriteLine();
            Console.WriteLine(dockerCmd);
            Console.WriteLine();
        }
        else
            WriteInfo("      Пропуск Docker.");

        Console.WriteLine();
        WriteStep("═══════════════════════════════════════════════════════════");
        WriteSuccess("  Запуск сервера...");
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
                WriteInfo("      Повторная попытка: " + localPath);
                if (!TryStartNgrokProcess(port, localPath))
                {
                    WriteError("      ✗ Не удалось запустить ngrok.");
                    return null;
                }
            }
            else
            {
                WriteInfo("      Повторная попытка: .\\ngrok.exe");
                if (!TryStartNgrokProcess(port, "ngrok.exe") && !TryStartNgrokProcess(port, ".\\ngrok.exe"))
                {
                    WriteError("      ✗ Не удалось запустить ngrok. Положите ngrok.exe в папку с программой или в текущую папку.");
                    return null;
                }
            }
        }
        
        // 🔁 Повторная попытка с ретраями
        string? url = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(1500 * (attempt + 1), cancellationToken); // экспоненциальная задержка
            
            using (var http = new HttpClient())
            {
                http.Timeout = TimeSpan.FromSeconds(3);
                try
                {
                    var json = await http.GetStringAsync(NgrokApiLocal, cancellationToken);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("tunnels", out var tunnels) && tunnels.GetArrayLength() > 0)
                    {
                        var first = tunnels[0];
                        if (first.TryGetProperty("public_url", out var u))
                        {
                            url = u.GetString();
                            break; // успех
                        }
                    }
                }
                catch { /* игнорируем ошибки сети, пробуем снова */ }
            }
        }

        if (!string.IsNullOrEmpty(url))
        {
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                url = "https://" + url;
            return url;
        }

        WriteError("      Не удалось получить URL из ngrok API (127.0.0.1:4040).");
        
        // 🔁 Попытка сохранить токен и ПОВТОРИТЬ запрос
        if (AskAndSaveNgrokToken())
        {
            WriteInfo("      Токен сохранён. Повторная попытка получить URL...");
            await Task.Delay(3000, cancellationToken); // ждём пока ngrok переподключится
            
            // Повторный запрос к API
            using (var http = new HttpClient())
            {
                http.Timeout = TimeSpan.FromSeconds(5);
                try
                {
                    var json = await http.GetStringAsync(NgrokApiLocal, cancellationToken);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("tunnels", out var tunnels) && tunnels.GetArrayLength() > 0)
                    {
                        var first = tunnels[0];
                        if (first.TryGetProperty("public_url", out var u))
                        {
                            url = u.GetString();
                            if (!string.IsNullOrEmpty(url))
                            {
                                if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                                    url = "https://" + url;
                                WriteSuccess("      ✓ Ngrok URL после авторизации: " + url);
                                return url;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    WriteError("      ✗ Ошибка после сохранения токена: " + ex.Message);
                }
            }
        }
        
        return null;
    }
    catch (Exception ex)
    {
        WriteError("      ✗ Ошибка запуска ngrok: " + ex.Message);
        if (ex.Message.Contains("authtoken", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("auth", StringComparison.OrdinalIgnoreCase))
            AskAndSaveNgrokToken();
        return null;
    }
}

   private static bool AskAndSaveNgrokToken()
{
    WriteInfo("      Если ngrok не авторизован, введите API token (или Enter — пропустить): ");
    Console.Write("      Token: ");
    string? token = Console.ReadLine()?.Trim();
    if (string.IsNullOrEmpty(token)) return false;
    
    try
    {
        // 🔍 Используем найденный путь к ngrok, а не просто "ngrok"
        string? ngrokPath = FindNgrokExe() ?? "ngrok";
        
        using var auth = new Process();
        auth.StartInfo.FileName = ngrokPath;
        auth.StartInfo.Arguments = "config add-authtoken " + token;
        auth.StartInfo.UseShellExecute = false;
        auth.StartInfo.CreateNoWindow = true;
        auth.StartInfo.RedirectStandardOutput = true;
        auth.StartInfo.RedirectStandardError = true;
        auth.Start();
        
        // Читаем вывод для отладки (опционально)
        string output = auth.StandardOutput.ReadToEnd();
        string error = auth.StandardError.ReadToEnd();
        
        auth.WaitForExit(10000);
        
        if (auth.ExitCode == 0)
        {
            WriteSuccess("      ✓ Токен сохранён.");
            return true;
        }
        else
        {
            WriteError("      ✗ Ошибка сохранения токена (код " + auth.ExitCode + "): " + error);
            return false;
        }
    }
    catch (Exception ex)
    {
        WriteError("      ✗ Ошибка: " + ex.Message);
        return false;
    }
}
}
