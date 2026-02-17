using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace Indext.Stealth.Launcher
{
    public class CommandServer
    {
        private const int MONITOR_DEFAULTTOPRIMARY = 1;
        private const int MDT_EFFECTIVE_DPI = 0;

        [DllImport("user32.dll")]
        private static extern IntPtr GetDesktopWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        [DllImport("Shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        private readonly HttpListener _listener;
        private readonly InputSimulator _actor;
        private readonly ServerConfig _config;
        private readonly CancellationTokenSource _shutdownCts = new();
        private DateTime _startedAt = DateTime.UtcNow;

        public CommandServer(InputSimulator actor, ServerConfig config)
        {
            _actor = actor;
            _config = config ?? new ServerConfig();
            _listener = new HttpListener();
            _listener.Prefixes.Add(_config.Prefix);
        }

        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                _listener.Start();
                _startedAt = DateTime.UtcNow;
                Console.WriteLine("Server listening on " + _config.Prefix);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Fatal: " + ex.Message);
                return;
            }

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdownCts.Token);
            try
            {
                while (!linkedCts.Token.IsCancellationRequested)
                {
                    var getContextTask = _listener.GetContextAsync();
                    var completed = await Task.WhenAny(getContextTask, Task.Delay(Timeout.Infinite, linkedCts.Token));
                    if (completed == getContextTask)
                    {
                        var context = await getContextTask;
                        _ = Task.Run(() => HandleRequestAsync(context));
                    }
                    else
                        break;
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                try { _listener.Stop(); } catch { }
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext context)
        {
            HttpListenerRequest request = context.Request;
            HttpListenerResponse response = context.Response;
            string path = request.Url?.AbsolutePath?.ToLowerInvariant() ?? "/";

            if (!string.IsNullOrEmpty(_config.AuthToken) &&
                request.Headers["X-Stealth-Token"] != _config.AuthToken)
            {
                response.StatusCode = 403;
                await SendTextResponse(response, "Forbidden: invalid or missing X-Stealth-Token", 403);
                return;
            }

            try
            {
                if (path.EndsWith("/status"))
                {
                    var uptime = DateTime.UtcNow - _startedAt;
                    await SendTextResponse(response, $"running\nuptime_seconds:{(int)uptime.TotalSeconds}");
                    return;
                }
                if (path.EndsWith("/shutdown"))
                {
                    _shutdownCts.Cancel();
                    await SendTextResponse(response, "OK");
                    return;
                }
                if (path.EndsWith("/list"))
                {
                    Console.WriteLine("Request received: /list");
                    string domBlock = "";
                    string uiaBlock = "";
                    string url = "", title = "";
                    if (_config.CdpPort > 0)
                    {
                        (url, title) = await DomAnalyzer.GetCurrentPageInfoAsync(_config.CdpPort);
                        try
                        {
                            var domList = await DomAnalyzer.GetDomElementListAsync(_config.CdpPort);
                            if (!string.IsNullOrEmpty(domList)) domBlock = domList;
                        }
                        catch (TypeInitializationException) { }
                        catch (Exception) { }
                    }
                    try
                    {
                        UIAnalyzer analyzer = new UIAnalyzer();
                        uiaBlock = analyzer.GetElementList() ?? "";
                    }
                    catch (TypeInitializationException) { }
                    catch (Exception) { }

                    var (mergedLines, screenSizeLine) = MergeElementLists(domBlock, uiaBlock);
                    var list = new StringBuilder();
                    list.AppendLine("--- DOM ---");
                    foreach (var line in mergedLines)
                        list.AppendLine(line);
                    list.AppendLine("CURRENT_URL_ADDRESS: " + (url ?? ""));
                    list.AppendLine("CURRENT_TAB: " + (title ?? ""));
                    if (_config.CdpPort > 0)
                    {
                        try
                        {
                            var (scrollX, scrollY, focusedInput) = await DomAnalyzer.GetScrollAndFocusAsync(_config.CdpPort);
                            list.AppendLine("SCROLL_X: " + scrollX);
                            list.AppendLine("SCROLL_Y: " + scrollY);
                            list.AppendLine("FOCUSED_INPUT: " + (focusedInput ?? "(none)"));
                        }
                        catch (Exception) { }
                    }
                    list.AppendLine();
                    if (!string.IsNullOrEmpty(screenSizeLine))
                        list.AppendLine(screenSizeLine);
                    await SendTextResponse(response, list.ToString());
                }
                else if (path.EndsWith("/search-url"))
                {
                    string? urlParam = request.QueryString?["url"];
                    string? qParam = request.QueryString?["q"];
                    string? navigateUrl = null;
                    if (!string.IsNullOrWhiteSpace(urlParam))
                    {
                        navigateUrl = urlParam.Trim();
                        if (!navigateUrl.Contains("://"))
                            navigateUrl = "https://" + navigateUrl;
                    }
                    else if (!string.IsNullOrWhiteSpace(qParam))
                        navigateUrl = "https://www.google.com/search?q=" + Uri.EscapeDataString(qParam.Trim());

                    if (string.IsNullOrEmpty(navigateUrl))
                    {
                        await SendTextResponse(response, "Error: provide query parameter url= or q= (search query)", 400);
                        return;
                    }
                    if (_config.CdpPort <= 0)
                    {
                        await SendTextResponse(response, "Error: CDP required; set cdpPort in config.json", 501);
                        return;
                    }
                    bool ok = await DomAnalyzer.NavigateToAsync(_config.CdpPort, navigateUrl);
                    if (!ok)
                    {
                        await SendTextResponse(response, "Error: navigation failed (is browser running with --remote-debugging-port=" + _config.CdpPort + "?)", 502);
                        return;
                    }
                    await SendTextResponse(response, "OK\nnavigated: " + navigateUrl);
                }
                else if (path.EndsWith("/screenshot"))
                {
                    ScreenCapturer vision = new ScreenCapturer();
                    string filePath = vision.CaptureScreen();
                    if (!File.Exists(filePath))
                    {
                        await SendTextResponse(response, "Error: screenshot file not found", 500);
                        return;
                    }
                    await SendFileResponse(response, filePath, "image/png");
                }
                else if (path.EndsWith("/wait-for-load"))
                {
                    Console.WriteLine("Request: /wait-for-load");

                    int timeoutMs = 30000;
                    string? timeoutStr = request.QueryString?["timeout"];
                    if (!string.IsNullOrEmpty(timeoutStr) && int.TryParse(timeoutStr, out int t) && t > 0)
                        timeoutMs = t;
                    int settleMs = 600;
                    string? settleStr = request.QueryString?["settle"];
                    if (!string.IsNullOrEmpty(settleStr) && int.TryParse(settleStr, out int s) && s >= 0)
                        settleMs = s;

                    bool success = _config.CdpPort > 0
                        ? await DomAnalyzer.WaitForLoadAsync(_config.CdpPort, timeoutMs, settleMs)
                        : await WaitForPageLoadAsync(timeoutMs);

                    string responseText;
                    if (success)
                    {
                        string url = "";
                        if (_config.CdpPort > 0)
                        {
                            var (u, _) = await DomAnalyzer.GetCurrentPageInfoAsync(_config.CdpPort);
                            if (!string.IsNullOrEmpty(u)) url = u;
                        }
                        responseText = string.IsNullOrEmpty(url)
                            ? "Page loaded\nstatus: complete"
                            : $"Page {url} loaded\nstatus: complete";
                    }
                    else
                        responseText = $"Timeout after {timeoutMs} ms\nstatus: timeout";

                    await SendTextResponse(response, responseText, success ? 200 : 504);
                    return;
                }
                else
                {
                    string? action = request.QueryString?["action"];
                    await ProcessAction(action ?? "", request);
                    await SendTextResponse(response, "OK");
                }
            }
            catch (Exception ex)
            {
                await SendTextResponse(response, "Error: " + ex.Message, 500);
            }
        }

        private async Task ProcessAction(string action, HttpListenerRequest request)
        {
            string? text = request.QueryString?["text"];
            string? xRaw = request.QueryString?["x"];
            string? yRaw = request.QueryString?["y"];


            bool isNormalized = request.QueryString?["isNormalized"]?.ToLower() == "true";

            if (!string.IsNullOrEmpty(xRaw) && !string.IsNullOrEmpty(yRaw))
            {
                if (double.TryParse(xRaw, CultureInfo.InvariantCulture, out double x) &&
                    double.TryParse(yRaw, CultureInfo.InvariantCulture, out double y))
                {
                    double scale = GetPrimaryMonitorScale();
                    int finalX = (int)x;
                    int finalY = (int)y;

                    if (isNormalized)
                    {
                        var bounds = Screen.PrimaryScreen!.Bounds;
                        finalX = (int)(x * bounds.Width);
                        finalY = (int)(y * bounds.Height);
                    }

                    finalX = (int)Math.Round(finalX * scale);
                    finalY = (int)Math.Round(finalY * scale);

                    if (action == "type" && !string.IsNullOrEmpty(text))
                    {
                        _actor.ClickAt(finalX, finalY);
                        await Task.Delay(500);
                        _actor.TypeText(text);
                    }
                    else
                    {
                        _actor.ClickAt(finalX, finalY);
                    }
                }
            }
            else if (action == "key" && !string.IsNullOrEmpty(text))
            {
                _actor.PressKey(text);
            }
            else if (action == "scroll")
            {
                string? amountRaw = request.QueryString?["amount"] ?? text;
                if (!string.IsNullOrEmpty(amountRaw) && int.TryParse(amountRaw, out int scrollAmount))
                    _actor.Scroll(scrollAmount);
            }
        }

        private async Task SendTextResponse(HttpListenerResponse response, string text, int statusCode = 200)
        {
            try
            {
                byte[] buffer = Encoding.UTF8.GetBytes(text);
                response.StatusCode = statusCode;
                response.ContentType = "text/plain; charset=utf-8";
                response.ContentLength64 = buffer.Length;
                await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
                response.OutputStream.Close();
            }
            catch { }
        }

        private async Task SendFileResponse(HttpListenerResponse response, string path, string contentType)
        {
            try
            {
                byte[] fileBytes = await File.ReadAllBytesAsync(path);
                response.ContentType = contentType;
                response.ContentLength64 = fileBytes.Length;
                await response.OutputStream.WriteAsync(fileBytes, 0, fileBytes.Length);
                response.OutputStream.Close();
            }
            catch { }
        }
    
        private async Task<bool> WaitForPageLoadAsync(int timeoutMs = 3000)
        {
            const int POLL_INTERVAL_MS = 400;
            var stopwatch = Stopwatch.StartNew();

            while (stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                string? state = GetBrowserReadyState();
                if (state == "complete")
                {
                    Console.WriteLine("Page load complete detected");
                    await Task.Delay(600); 
                    return true;
                }

                await Task.Delay(POLL_INTERVAL_MS);
            }

            Console.WriteLine($"Page load timeout after {timeoutMs} ms");
            return false;
        }

        private const int DedupeRadiusPx = 25;

        private static (List<string> mergedLines, string? screenSizeLine) MergeElementLists(string domBlock, string uiaBlock)
        {
            var screenSizeLine = (string?)null;
            var entries = new List<(int cx, int cy, string line, bool isDom, bool hasInfo)>();

            foreach (var rawLine in (domBlock ?? "").Split('\n'))
            {
                var line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("---")) continue;
                if (TryParseElementLine(line, out int cx, out int cy, out bool isDom, out bool hasInfo))
                    entries.Add((cx, cy, line, isDom, hasInfo));
            }

            var uiaLines = (uiaBlock ?? "").Split('\n');
            for (int i = 0; i < uiaLines.Length; i++)
            {
                var line = uiaLines[i].Trim();
                if (string.IsNullOrEmpty(line)) continue;
                if (line.StartsWith("SCREEN_SIZE:", StringComparison.OrdinalIgnoreCase))
                {
                    screenSizeLine = line;
                    continue;
                }
                if (line.StartsWith("Edge not found") || line.StartsWith("Window not found"))
                    continue;
                if (TryParseElementLine(line, out int cx, out int cy, out bool isDom, out bool hasInfo))
                    entries.Add((cx, cy, line, isDom, hasInfo));
            }

            var sorted = entries.OrderByDescending(e => e.hasInfo).ThenByDescending(e => e.isDom).ToList();
            var merged = new List<string>();
            foreach (var e in sorted)
            {
                bool tooClose = merged.Any(m =>
                {
                    if (!TryParseElementLine(m, out int mx, out int my, out _, out _)) return false;
                    int dx = e.cx - mx, dy = e.cy - my;
                    return dx * dx + dy * dy <= DedupeRadiusPx * DedupeRadiusPx;
                });
                if (!tooClose)
                    merged.Add(e.line);
            }

            merged.Sort((a, b) =>
            {
                TryParseElementLine(a, out int ax, out int ay, out _, out _);
                TryParseElementLine(b, out int bx, out int by, out _, out _);
                int c = ay.CompareTo(by);
                return c != 0 ? c : ax.CompareTo(bx);
            });
            return (merged, screenSizeLine);
        }

        private static bool TryParseElementLine(string line, out int cx, out int cy, out bool isDom, out bool hasInfo)
        {
            cx = 0; cy = 0; isDom = false; hasInfo = false;
            var parts = line.Split('|');
            if (parts.Length != 3) return false;
            var typeName = parts[0].Split(new[] { ':' }, 2);
            if (typeName.Length != 2) return false;
            var coords = parts[1].Split(',');
            if (coords.Length != 2 || !int.TryParse(coords[0], out cx) || !int.TryParse(coords[1], out cy)) return false;
            string type = typeName[0], name = typeName[1];
            isDom = type.Length > 0 && char.IsLower(type[0]);
            hasInfo = name != "[Unnamed]" && !string.IsNullOrWhiteSpace(name);
            return true;
        }

        private static double GetPrimaryMonitorScale()
        {
            try
            {
                IntPtr hwnd = GetDesktopWindow();
                IntPtr hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTOPRIMARY);
                if (hMon == IntPtr.Zero) return 1.0;
                if (GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out uint dpiX, out _) != 0) return 1.0;
                if (dpiX == 0) return 1.0;
                return dpiX / 96.0;
            }
            catch
            {
                return 1.0;
            }
        }

        private string? GetBrowserReadyState()
        {
            try
            {
                var browser = GetActiveBrowserWindow();
                if (browser == null) return null;

             
                var progressBar = browser.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "progressBar")); 

                if (progressBar != null && progressBar.Current.IsEnabled)
                    return "loading";

                return "complete";
            }
            catch
            {
                return null;
            }
        }

        private AutomationElement? GetActiveBrowserWindow()
        {
            var processes = Process.GetProcessesByName("msedge")
                .Concat(Process.GetProcessesByName("chrome"))
                .Where(p => p.MainWindowHandle != IntPtr.Zero)
                .OrderByDescending(p => p.StartTime) 
                .FirstOrDefault();

            return processes != null
                ? AutomationElement.FromHandle(processes.MainWindowHandle)
                : null;
        }
    }
}