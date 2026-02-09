using System;
using System.Globalization;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.IO;

namespace Indext.Stealth.Launcher
{
    public class CommandServer
    {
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
                    UIAnalyzer analyzer = new UIAnalyzer();
                    string list = analyzer.GetElementList();
                    await SendTextResponse(response, list);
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

            if (action == "type" && !string.IsNullOrEmpty(text))
            {
                if (double.TryParse(xRaw, CultureInfo.InvariantCulture, out double x) &&
                    double.TryParse(yRaw, CultureInfo.InvariantCulture, out double y))
                {
                    _actor.ClickAt((int)x, (int)y);
                    await Task.Delay(500);
                }
                _actor.TypeText(text);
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

            else if (!string.IsNullOrEmpty(xRaw) && !string.IsNullOrEmpty(yRaw))
            {
                if (double.TryParse(xRaw, CultureInfo.InvariantCulture, out double x) &&
                    double.TryParse(yRaw, CultureInfo.InvariantCulture, out double y))
                {
                    _actor.ClickAt((int)x, (int)y);
                }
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
    }
}