using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace Indext.Stealth.Launcher
{
    internal static class DomAnalyzer
    {
        private const string DomScript = @"
(function(){
  var sel = 'a, button, input, textarea, img, [role=""button""], [contenteditable=""true""], select, [type=""submit""], [type=""button""], [role=""link""], h1, h2, h3, .primary-btn, .secondary-btn, .copy-btn, .suggestion-item, div, span';
  var nodes = document.querySelectorAll(sel);
  var out = [];

  // пїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅ пїЅпїЅпїЅпїЅпїЅпїЅ пїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅ пїЅпїЅпїЅпїЅпїЅпїЅ, пїЅпїЅпїЅпїЅпїЅ пїЅпїЅпїЅпїЅпїЅпїЅ td -> th
  var labelSel = 'th';
  var labelNodes = document.querySelectorAll(labelSel);
  var labels = [];
  for (var li = 0; li < labelNodes.length; li++) {
    var le = labelNodes[li];
    var txt = (le.innerText || le.textContent || '').toString().trim();
    if (!txt) continue;
    var lr = le.getBoundingClientRect();
    if (lr.width < 5 || lr.height < 5) continue;
    labels.push({
      text: txt.substring(0, 80).replace(/\|/g,' ').replace(/\r?\n/g,' '),
      cx: lr.left + lr.width / 2,
      cy: lr.top + lr.height / 2,
      tag: le.tagName.toLowerCase()
    });
  }

  var headers = labels.filter(function(l) { return l.tag === 'th'; });

  function findHeaderForCell(r) {
    if (!headers.length) return null;
    var cx = r.left + r.width / 2;
    var best = null;
    var bestDx = Infinity;
    for (var i = 0; i < headers.length; i++) {
      var h = headers[i];
      if (h.cy > r.top) continue;
      var dx = Math.abs(h.cx - cx);
      if (dx < bestDx) {
        bestDx = dx;
        best = h;
      }
    }
    return best;
  }

  var scrollX = window.scrollX || window.pageXOffset || 0;
  var scrollY = window.scrollY || window.pageYOffset || 0;
  var viewportWidth = window.innerWidth || document.documentElement.clientWidth;
  var viewportHeight = window.innerHeight || document.documentElement.clientHeight;
  
  for (var i = 0; i < Math.min(nodes.length, 300); i++) {
    var r = nodes[i].getBoundingClientRect();
    if (r.width < 2 || r.height < 2) continue;

    var isVisible = (
      r.right > 0 &&
      r.left < viewportWidth &&
      r.bottom > 0 &&
      r.top < viewportHeight
    );
    

    var style = window.getComputedStyle(nodes[i]);
    var isFixedOrSticky = (style.position === 'fixed' || style.position === 'sticky');

    var rawName = (nodes[i].innerText || nodes[i].value || nodes[i].getAttribute('aria-label') || nodes[i].getAttribute('alt') || nodes[i].getAttribute('title') || nodes[i].placeholder || nodes[i].name || nodes[i].id || '').toString().substring(0, 60);
    var name = rawName;
    if (!name) name = '[Unnamed]';

  
    var cellText = '';
    if (nodes[i].tagName === 'TD') {
      cellText = (nodes[i].innerText || '').toString().substring(0, 80).replace(/\|/g,' ').replace(/\r?\n/g,' ');
      var header = findHeaderForCell(r);
      if (header && header.text) {
        name = header.text;
      }
    }

    var tagName = nodes[i].tagName.toLowerCase();
    if (tagName === 'div' || tagName === 'span') {
      var cls = (nodes[i].className || '').toString();
      if (cls.indexOf('primary-btn') !== -1 || cls.indexOf('secondary-btn') !== -1 || cls.indexOf('copy-btn') !== -1) {
        tagName = 'button';
      }
    }

    out.push({ 
      tag: tagName, 
      name: name.replace(/\|/g,' ').replace(/\r?\n/g,' '), 
      left: Math.round(r.left), 
      top: Math.round(r.top), 
      width: Math.round(r.width), 
      height: Math.round(r.height),
      visible: (isVisible || isFixedOrSticky),
      text: cellText  
    });
  }
  return JSON.stringify(out);
})()
";

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        private static (int? Left, int? Top) GetContentViewportScreenOrigin(IntPtr windowHandle)
        {
            try
            {
                var root = AutomationElement.FromHandle(windowHandle);
                if (root == null) return (null, null);
                AutomationElement? content = null;
                double maxArea = 0;
                var docCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document);
                var docs = root.FindAll(TreeScope.Descendants, docCondition);
                foreach (AutomationElement el in docs)
                {
                    try
                    {
                        if (el.Current.IsOffscreen) continue;
                        var r = el.Current.BoundingRectangle;
                        if (r.Width < 50 || r.Height < 50) continue;
                        double area = r.Width * r.Height;
                        if (area > maxArea) { maxArea = area; content = el; }
                    }
                    catch { }
                }
                if (content == null)
                {
                    var paneCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Pane);
                    var panes = root.FindAll(TreeScope.Descendants, paneCondition);
                    foreach (AutomationElement el in panes)
                    {
                        try
                        {
                            if (el.Current.IsOffscreen) continue;
                            var r = el.Current.BoundingRectangle;
                            if (r.Width < 100 || r.Height < 100) continue;
                            double area = r.Width * r.Height;
                            if (area > maxArea) { maxArea = area; content = el; }
                        }
                        catch { }
                    }
                }
                if (content != null)
                {
                    var r = content.Current.BoundingRectangle;
                    return ((int)r.Left, (int)r.Top);
                }
            }
            catch { }
            return (null, null);
        }

        public static async Task<(string? Url, string? Title)> GetCurrentPageInfoAsync(int cdpPort, CancellationToken cancellationToken = default)
        {
            if (cdpPort <= 0) return (null, null);
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                var json = await http.GetStringAsync($"http://127.0.0.1:{cdpPort}/json", cancellationToken);
                using var doc = JsonDocument.Parse(json);
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (el.TryGetProperty("type", out var t) && t.GetString() == "page")
                    {
                        string? url = null, title = null;
                        if (el.TryGetProperty("url", out var u)) url = u.GetString();
                        if (el.TryGetProperty("title", out var tit)) title = tit.GetString();
                        return (url ?? "", title ?? "");
                    }
                }
            }
            catch { }
            return (null, null);
        }

    
        public static async Task<(int ScrollX, int ScrollY, string? FocusedInput)> GetScrollAndFocusAsync(int cdpPort, CancellationToken cancellationToken = default)
        {
            if (cdpPort <= 0) return (0, 0, null);
            string? wsUrl = null;
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                var json = await http.GetStringAsync($"http://127.0.0.1:{cdpPort}/json", cancellationToken);
                using var doc = JsonDocument.Parse(json);
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (el.TryGetProperty("type", out var t) && t.GetString() == "page" &&
                        el.TryGetProperty("webSocketDebuggerUrl", out var url))
                    {
                        wsUrl = url.GetString();
                        break;
                    }
                }
            }
            catch { return (0, 0, null); }
            if (string.IsNullOrEmpty(wsUrl)) return (0, 0, null);

            const string script = @"(function(){
  var sx = window.scrollX || document.documentElement.scrollLeft || 0;
  var sy = window.scrollY || document.documentElement.scrollTop || 0;
  var maxScrollY = document.documentElement.scrollHeight - document.documentElement.clientHeight;
  var canScrollDown = (maxScrollY > 0) && (sy < maxScrollY - 5);  // -5px tolerance пїЅпїЅпїЅ floating point

  var el = document.activeElement;
  var focusInfo = '';
  var focusValue = '';
  if (el && ['INPUT','TEXTAREA','SELECT'].indexOf(el.tagName) !== -1) {
    var name = (el.name || el.id || el.placeholder || el.type || '').toString().substring(0, 80);
    if (!name) name = '[focused]';
    focusInfo = el.tagName.toLowerCase() + ':' + name;
    focusValue = (el.value || '').toString().substring(0, 200).replace(/[\r\n]+/g, ' ').trim();
  }

  return JSON.stringify({
    scrollX: Math.round(sx),
    scrollY: Math.round(sy),
    canScrollDown: canScrollDown,
    focused: focusInfo || '(none)',
    focusedValue: focusValue
  });
})()";

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(5000);
                var ws = new ClientWebSocket();
                await ws.ConnectAsync(new Uri(wsUrl), cts.Token);
                try
                {
                    var request = new { id = 1, method = "Runtime.evaluate", @params = new { expression = script, returnByValue = true } };
                    var reqBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request));
                    await ws.SendAsync(new ArraySegment<byte>(reqBytes), WebSocketMessageType.Text, true, cts.Token);

                    var fullResponse = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        var buffer = new byte[4096];
                        result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
                        if (result.MessageType == WebSocketMessageType.Close) break;
                        fullResponse.Write(buffer, 0, result.Count);
                    } while (!result.EndOfMessage);

                    if (fullResponse.Length == 0) return (0, 0, null);

                    var responseJson = Encoding.UTF8.GetString(fullResponse.ToArray());
                    using var respDoc = JsonDocument.Parse(responseJson);
                    if (!respDoc.RootElement.TryGetProperty("result", out var resultProp)) return (0, 0, null);
                    if (!resultProp.TryGetProperty("result", out var inner)) return (0, 0, null);
                    if (!inner.TryGetProperty("value", out var valueProp)) return (0, 0, null);
                    var valueStr = valueProp.GetString();
                    if (string.IsNullOrEmpty(valueStr)) return (0, 0, null);

                    using var valueDoc = JsonDocument.Parse(valueStr);
                    var root = valueDoc.RootElement;
                    int scrollX = 0, scrollY = 0;
                    string? focused = null;
                    if (root.TryGetProperty("scrollX", out var sx)) scrollX = sx.GetInt32();
                    if (root.TryGetProperty("scrollY", out var sy)) scrollY = sy.GetInt32();
                    if (root.TryGetProperty("focused", out var f)) focused = f.GetString();
                    return (scrollX, scrollY, string.IsNullOrEmpty(focused) ? null : focused);
                }
                finally
                {
                    try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
                }
            }
            catch { return (0, 0, null); }
        }

        public static async Task<bool> NavigateToAsync(int cdpPort, string url, CancellationToken cancellationToken = default)
        {
            if (cdpPort <= 0 || string.IsNullOrWhiteSpace(url)) return false;
            string? wsUrl = null;
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                var json = await http.GetStringAsync($"http://127.0.0.1:{cdpPort}/json", cancellationToken);
                using var doc = JsonDocument.Parse(json);
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (el.TryGetProperty("type", out var t) && t.GetString() == "page" &&
                        el.TryGetProperty("webSocketDebuggerUrl", out var wsu))
                    {
                        wsUrl = wsu.GetString();
                        break;
                    }
                }
            }
            catch { return false; }
            if (string.IsNullOrEmpty(wsUrl)) return false;

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(8000);
                var ws = new ClientWebSocket();
                await ws.ConnectAsync(new Uri(wsUrl), cts.Token);
                try
                {
                    var request = new { id = 1, method = "Page.navigate", @params = new { url } };
                    var reqBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request));
                    await ws.SendAsync(new ArraySegment<byte>(reqBytes), WebSocketMessageType.Text, true, cts.Token);

                    var fullResponse = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        var buffer = new byte[4096];
                        result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
                        if (result.MessageType == WebSocketMessageType.Close) break;
                        fullResponse.Write(buffer, 0, result.Count);
                    } while (!result.EndOfMessage);

                    if (fullResponse.Length > 0)
                    {
                        var responseJson = Encoding.UTF8.GetString(fullResponse.ToArray());
                        using var respDoc = JsonDocument.Parse(responseJson);
                        if (respDoc.RootElement.TryGetProperty("error", out _))
                            return false;
                    }
                    return true;
                }
                finally
                {
                    try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
                }
            }
            catch { return false; }
        }

        
        public static async Task<bool> WaitForLoadAsync(int cdpPort, int timeoutMs = 30000, int settleMs = 600, CancellationToken cancellationToken = default)
        {
            if (cdpPort <= 0) return false;
            string? wsUrl = null;
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                var json = await http.GetStringAsync($"http://127.0.0.1:{cdpPort}/json", cancellationToken);
                using var doc = JsonDocument.Parse(json);
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (el.TryGetProperty("type", out var t) && t.GetString() == "page" &&
                        el.TryGetProperty("webSocketDebuggerUrl", out var wsu))
                    {
                        wsUrl = wsu.GetString();
                        break;
                    }
                }
            }
            catch { return false; }
            if (string.IsNullOrEmpty(wsUrl)) return false;

            const int pollIntervalMs = 300;
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(timeoutMs + 5000);
                var ws = new ClientWebSocket();
                await ws.ConnectAsync(new Uri(wsUrl), cts.Token);
                try
                {
                    while (DateTime.UtcNow < deadline)
                    {
                        var request = new { id = 1, method = "Runtime.evaluate", @params = new { expression = "document.readyState", returnByValue = true } };
                        var reqBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request));
                        await ws.SendAsync(new ArraySegment<byte>(reqBytes), WebSocketMessageType.Text, true, cts.Token);

                        var fullResponse = new MemoryStream();
                        WebSocketReceiveResult result;
                        do
                        {
                            var buffer = new byte[4096];
                            result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
                            if (result.MessageType == WebSocketMessageType.Close) break;
                            fullResponse.Write(buffer, 0, result.Count);
                        } while (!result.EndOfMessage);

                        if (fullResponse.Length > 0)
                        {
                            var responseJson = Encoding.UTF8.GetString(fullResponse.ToArray());
                            using var respDoc = JsonDocument.Parse(responseJson);
                            var root = respDoc.RootElement;
                            if (root.TryGetProperty("result", out var resultProp) &&
                                resultProp.TryGetProperty("result", out var inner) &&
                                inner.TryGetProperty("value", out var valueProp))
                            {
                                var state = valueProp.GetString();
                                if (string.Equals(state, "complete", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (settleMs > 0)
                                        await Task.Delay(settleMs, cancellationToken);
                                    return true;
                                }
                            }
                        }
                        await Task.Delay(pollIntervalMs, cancellationToken);
                    }
                    return false;
                }
                finally
                {
                    try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
                }
            }
            catch { return false; }
        }

        public static async Task<string?> GetDomElementListAsync(int cdpPort, CancellationToken cancellationToken = default)
        {
            if (cdpPort <= 0) return null;
            string? wsUrl = null;
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                var json = await http.GetStringAsync($"http://127.0.0.1:{cdpPort}/json", cancellationToken);
                using var doc = JsonDocument.Parse(json);
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (el.TryGetProperty("type", out var t) && t.GetString() == "page" &&
                        el.TryGetProperty("webSocketDebuggerUrl", out var url))
                    {
                        wsUrl = url.GetString();
                        break;
                    }
                }
            }
            catch { return null; }
            if (string.IsNullOrEmpty(wsUrl)) return null;

            int contentLeft = 0, contentTop = 0;
            double scale = 1.0;
            try
            {
                var edge = Process.GetProcessesByName("msedge").FirstOrDefault();
                if (edge != null && edge.MainWindowHandle != IntPtr.Zero)
                {
                    uint dpi = GetDpiForWindow(edge.MainWindowHandle);
                    if (dpi > 0)
                        scale = dpi / 96.0;
                    var (left, top) = GetContentViewportScreenOrigin(edge.MainWindowHandle);
                    if (left.HasValue && top.HasValue)
                    {
                        contentLeft = left.Value;
                        contentTop = top.Value;
                    }
                    else
                    {
                        var pt = new POINT { X = 0, Y = 0 };
                        if (ClientToScreen(edge.MainWindowHandle, ref pt))
                        {
                            contentLeft = pt.X;
                            contentTop = pt.Y;
                        }
                    }
                }
            }
            catch (TypeInitializationException) { }
            catch (Exception) { }

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(5000);
                var ws = new ClientWebSocket();
                await ws.ConnectAsync(new Uri(wsUrl), cts.Token);
                try
                {
                    var request = new { id = 1, method = "Runtime.evaluate", @params = new { expression = DomScript, returnByValue = true } };
                    var reqBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request));
                    await ws.SendAsync(new ArraySegment<byte>(reqBytes), WebSocketMessageType.Text, true, cts.Token);

                    var fullResponse = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        var buffer = new byte[8192];
                        result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
                        if (result.MessageType == WebSocketMessageType.Close) break;
                        fullResponse.Write(buffer, 0, result.Count);
                    } while (!result.EndOfMessage);

                    if (fullResponse.Length == 0) return null;

                    var responseJson = Encoding.UTF8.GetString(fullResponse.ToArray());
                    using var respDoc = JsonDocument.Parse(responseJson);
                    var root = respDoc.RootElement;
                    if (!root.TryGetProperty("result", out var resultProp)) return null;
                    if (!resultProp.TryGetProperty("result", out var inner)) return null;
                    if (!inner.TryGetProperty("value", out var valueProp)) return null;
                    var valueStr = valueProp.GetString();
                    if (string.IsNullOrEmpty(valueStr)) return null;
                    var items = JsonSerializer.Deserialize<List<DomItem>>(valueStr, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (items == null || items.Count == 0) return null;

                    // пїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅ пїЅпїЅпїЅпїЅпїЅпїЅпїЅ: пїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅ пїЅпїЅпїЅпїЅпїЅпїЅ пїЅ пїЅпїЅпїЅпїЅпїЅпїЅпїЅ пїЅ пїЅпїЅпїЅпїЅ пїЅпїЅпїЅпїЅпїЅпїЅпїЅ пїЅпїЅпїЅпїЅпїЅпїЅ, пїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅ пїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅ.
                    var tableRows = items.Where(it => it.Tag == "td")
                                         .GroupBy(it => it.Top, (y, group) => new
                                         {
                                             Y = y,
                                             Cells = group.ToList(),
                                             IsEmpty = group.All(c => string.IsNullOrWhiteSpace(c.Text))
                                         })
                                         .OrderBy(g => g.Y)
                                         .ToList();

                    var hiddenTableCells = new HashSet<DomItem>();
                    int hiddenRowsCount = 0;
                    if (tableRows.Count > 0)
                    {
                        int lastNonEmptyIndex = -1;
                        for (int i = 0; i < tableRows.Count; i++)
                        {
                            if (!tableRows[i].IsEmpty)
                                lastNonEmptyIndex = i;
                        }

                        for (int i = 0; i < tableRows.Count; i++)
                        {
                            bool keep =
                                lastNonEmptyIndex < 0
                                    ? i == 0 // пїЅпїЅпїЅпїЅ пїЅпїЅпїЅ пїЅпїЅпїЅпїЅпїЅпїЅ пїЅ пїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅпїЅ пїЅпїЅпїЅпїЅпїЅпїЅ пїЅпїЅпїЅпїЅпїЅпїЅ
                                    : (i <= lastNonEmptyIndex || i == lastNonEmptyIndex + 1);

                            if (!keep)
                            {
                                hiddenRowsCount++;
                                foreach (var cell in tableRows[i].Cells)
                                    hiddenTableCells.Add(cell);
                            }
                        }
                    }

                    var sb = new StringBuilder();
                    sb.AppendLine("--- DOM ---");
                    foreach (var it in items)
                    {
                        // if (hiddenTableCells.Contains(it))
                        //     continue;

                        int cx = (int)Math.Round(contentLeft / scale + it.Left + it.Width / 2.0);
                        int cy = (int)Math.Round(contentTop / scale + it.Top + it.Height / 2.0);
                        if (cx < 0 || cy < 0) continue;

                        string name = string.IsNullOrEmpty(it.Name) ? "[Unnamed]" : it.Name;

                        string prefix = it.Tag switch
                        {
                            "input" => "i",
                            "textarea" => "ta",
                            "button" => "b",
                            "td" => "c",
                            _ => it.Tag
                        };
                        string vis = it.Visible ? "v:1" : "v:0";

                        sb.AppendLine($"{prefix}:{name}|{cx},{cy}|{it.Width}x{it.Height}|{vis}");
                    }

                    if (hiddenRowsCount > 0)
                    {
                        sb.AppendLine($"c:... [{hiddenRowsCount} more empty rows hidden] ....|0,0|0x0|v:1");
                    }

                    return sb.ToString();
                }
                finally
                {
                    try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
                }
            }
            catch { return null; }
        }

        private class DomItem
        {
            public string Tag { get; set; } = "";
            public string Name { get; set; } = "";
            public int Left { get; set; }
            public int Top { get; set; }
            public int Width { get; set; }
            public int Height { get; set; }
            public bool Visible { get; set; }
            public string Text { get; set; } = "";
        }
    }
}
