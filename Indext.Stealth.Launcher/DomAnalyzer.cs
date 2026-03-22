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
        internal const string DefaultDomSelector =
            @"a, button, input, textarea, select, img, td, [role=""button""], [contenteditable=""true""], [type=""submit""], [type=""button""], [role=""link""], h1, h2, h3, .primary-btn, .secondary-btn, .copy-btn, .suggestion-item, .modal-item";

        // __SELECTOR__ is replaced at runtime with the configured (or default) CSS selector
        private const string DomScript = @"
(function(){
  var sel = '__SELECTOR__';

  // ── Shadow-DOM-aware querySelectorAll ───────────────────────────────────────
  // Modern SPAs (YouTube, etc.) nest content inside native shadow roots that are
  // invisible to plain document.querySelectorAll().
  // Strategy:
  //   1. BFS-collect every reachable shadow root (safe – each step wrapped).
  //   2. querySelectorAll(selector) on each root, deduplicate results by identity.
  function deepQueryAll(root, selector) {
    var roots = [];
    var visitedRoots = [];

    function addRoot(r) {
      for (var k = 0; k < visitedRoots.length; k++) { if (visitedRoots[k] === r) return; }
      visitedRoots.push(r);
      roots.push(r);
      // Collect nested shadow roots – each element access wrapped individually.
      var all;
      try { all = r.querySelectorAll('*'); } catch(e) { return; }
      for (var i = 0; i < all.length; i++) {
        try { if (all[i].shadowRoot) addRoot(all[i].shadowRoot); } catch(e) {}
      }
    }

    try { addRoot(root); } catch(e) {}

    var seenEls = [];
    var res = [];
    for (var ri = 0; ri < roots.length; ri++) {
      var matches;
      try { matches = roots[ri].querySelectorAll(selector); } catch(e) { continue; }
      for (var mi = 0; mi < matches.length; mi++) {
        var el = matches[mi];
        var found = false;
        for (var si = 0; si < seenEls.length; si++) { if (seenEls[si] === el) { found = true; break; } }
        if (!found) { seenEls.push(el); res.push(el); }
      }
    }
    return res;
  }

  var nodes = deepQueryAll(document, sel);
  var out = [];

  var headers = [];
  var thNodes = document.querySelectorAll('th');
  for (var li = 0; li < thNodes.length; li++) {
    var le = thNodes[li];
    var txt = (le.innerText || le.textContent || '').toString().trim();
    if (!txt) continue;
    var lr = le.getBoundingClientRect();
    if (lr.width < 5 || lr.height < 5) continue;
    headers.push({
      text: txt.substring(0, 80).replace(/\|/g,' ').replace(/\r?\n/g,' '),
      cx: lr.left + lr.width / 2,
      cy: lr.top + lr.height / 2
    });
  }

  function findHeaderForCell(r) {
    if (!headers.length) return null;
    var cx = r.left + r.width / 2;
    var best = null, bestDx = Infinity;
    for (var i = 0; i < headers.length; i++) {
      var h = headers[i];
      if (h.cy > r.top) continue;
      var dx = Math.abs(h.cx - cx);
      if (dx < bestDx) { bestDx = dx; best = h; }
    }
    return best;
  }

  var viewportWidth = window.innerWidth || document.documentElement.clientWidth;
  var viewportHeight = window.innerHeight || document.documentElement.clientHeight;

  for (var i = 0; i < Math.min(nodes.length, __MAX__); i++) {
    // Each element is wrapped individually — one bad element must never kill the loop.
    try {
      var el = nodes[i];
      var r = el.getBoundingClientRect();
      if (r.width < 2 || r.height < 2) continue;

      var isVisible = (r.right > 0 && r.left < viewportWidth && r.bottom > 0 && r.top < viewportHeight);
      var style; try { style = window.getComputedStyle(el); } catch(e2) { style = null; }
      var isFixedOrSticky = style ? (style.position === 'fixed' || style.position === 'sticky') : false;

      var tagName; try { tagName = el.tagName.toLowerCase(); } catch(e2) { continue; }
      if (tagName === 'div' || tagName === 'span') {
        var cls = (el.className || '').toString();
        if (cls.indexOf('primary-btn') !== -1 || cls.indexOf('secondary-btn') !== -1 || cls.indexOf('copy-btn') !== -1)
          tagName = 'button';
      }

      var isField = (tagName === 'input' || tagName === 'textarea' || tagName === 'select');
      var name = '';
      try {
        if (isField) {
          name = (el.getAttribute('aria-label') || el.getAttribute('title') || el.placeholder || el.name || el.id || '').toString().trim().substring(0, 60);
        } else if (tagName === 'td') {
          name = '';
        } else {
          name = (el.innerText || el.getAttribute('aria-label') || el.getAttribute('alt') || el.getAttribute('title') || el.placeholder || el.name || el.id || '').toString().trim().substring(0, 60);
        }
      } catch(e2) {}
      if (!name) name = '[Unnamed]';

      var fieldValue = '';
      try { fieldValue = isField ? (el.value || '').toString().trim().substring(0, 200).replace(/[\r\n]+/g,' ') : ''; } catch(e2) {}

      var href = '';
      try { if (tagName === 'a') href = (el.getAttribute('href') || '').toString().trim().substring(0, 300).replace(/\|/g,' '); } catch(e2) {}

      var cellText = '';
      var tableId = '';
      if (tagName === 'td') {
        try {
          cellText = (el.innerText || '').toString().trim().substring(0, 80).replace(/\|/g,' ').replace(/\r?\n/g,' ');
          var hdr = findHeaderForCell(r);
          name = (hdr && hdr.text) ? hdr.text : '[col]';
          var tbl = el.closest('table');
          if (tbl) {
            tableId = (tbl.id || tbl.getAttribute('aria-label') || tbl.getAttribute('data-id') || tbl.className || 'table')
                        .toString().trim().substring(0, 40).replace(/\|/g,' ');
          } else {
            tableId = 'table';
          }
        } catch(e2) {}
      }

      out.push({
        tag: tagName,
        name: name.replace(/\|/g,' ').replace(/\r?\n/g,' '),
        left: Math.round(r.left),
        top: Math.round(r.top),
        width: Math.round(r.width),
        height: Math.round(r.height),
        visible: (isVisible || isFixedOrSticky),
        text: cellText,
        value: fieldValue,
        tableId: tableId,
        href: href
      });
    } catch(eOuter) { /* skip this element, continue with the rest */ }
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
  var canScrollDown = (maxScrollY > 0) && (sy < maxScrollY - 5);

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


        public static async Task<bool> WaitForLoadAsync(
    int cdpPort, int timeoutMs = 30000, int settleMs = 600,
    CancellationToken cancellationToken = default)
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
            catch (Exception ex)
            {
                Console.WriteLine($"[WaitForLoad] Failed to get wsUrl from CDP: {ex.Message}");
                return false;
            }

            if (string.IsNullOrEmpty(wsUrl))
            {
                Console.WriteLine("[WaitForLoad] No page WebSocket URL found in CDP /json");
                return false;
            }

            const int pollIntervalMs = 300;
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(timeoutMs + 5000);

                using var ws = new ClientWebSocket();
                await ws.ConnectAsync(new Uri(wsUrl), cts.Token);

             
                var enableMsg = new { id = 0, method = "Page.enable" };
                var enableBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(enableMsg));
                await ws.SendAsync(new ArraySegment<byte>(enableBytes), WebSocketMessageType.Text, true, cts.Token);

                int msgId = 0;

                while (DateTime.UtcNow < deadline)
                {
                    int currentId = ++msgId;

                 
                    var request = new
                    {
                        id = currentId,
                        method = "Runtime.evaluate",
                        @params = new { expression = "document.readyState", returnByValue = true }
                    };
                    var reqBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request));
                    await ws.SendAsync(new ArraySegment<byte>(reqBytes), WebSocketMessageType.Text, true, cts.Token);

                 
                    var readDeadline = DateTime.UtcNow.AddMilliseconds(pollIntervalMs + 500);
                    bool gotComplete = false;

                    while (DateTime.UtcNow < readDeadline)
                    {
                        var fullResponse = new MemoryStream();
                        WebSocketReceiveResult result;
                        do
                        {
                            var buffer = new byte[4096];
                            result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
                            if (result.MessageType == WebSocketMessageType.Close)
                            {
                                Console.WriteLine("[WaitForLoad] WebSocket closed by browser");
                                return false;
                            }
                            fullResponse.Write(buffer, 0, result.Count);
                        } while (!result.EndOfMessage);

                        if (fullResponse.Length == 0) break;

                        var responseJson = Encoding.UTF8.GetString(fullResponse.ToArray());

                        JsonDocument respDoc;
                        try
                        {
                            respDoc = JsonDocument.Parse(responseJson);
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine($"[WaitForLoad] Failed to parse CDP message: {ex.Message}");
                            break;
                        }

                        using (respDoc)
                        {
                            var root = respDoc.RootElement;

                           
                            if (root.TryGetProperty("method", out var methodProp))
                            {
                                var method = methodProp.GetString();
                                Console.WriteLine($"[WaitForLoad] CDP event: {method}");

                                if (method == "Page.loadEventFired")
                                {
                                    Console.WriteLine("[WaitForLoad] Got Page.loadEventFired — page is loaded");
                                    gotComplete = true;
                                    break;
                                }
                               
                                continue;
                            }

                     
                            if (!root.TryGetProperty("id", out var idProp) || idProp.GetInt32() != currentId)
                                continue;

                            if (root.TryGetProperty("result", out var resultProp) &&
                                resultProp.TryGetProperty("result", out var inner) &&
                                inner.TryGetProperty("value", out var valueProp))
                            {
                                var state = valueProp.GetString();
                                Console.WriteLine($"[WaitForLoad] readyState = {state}");

                                if (string.Equals(state, "complete", StringComparison.OrdinalIgnoreCase))
                                {
                                    gotComplete = true;
                                }
                            }
                            break; 
                        }
                    }

                    if (gotComplete)
                    {
                        Console.WriteLine($"[WaitForLoad] Page ready, settling {settleMs}ms...");
                        if (settleMs > 0)
                            await Task.Delay(settleMs, cancellationToken);
                        return true;
                    }

                    await Task.Delay(pollIntervalMs, cancellationToken);
                }

                Console.WriteLine($"[WaitForLoad] Timeout after {timeoutMs}ms");
                return false;
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("[WaitForLoad] Cancelled");
                return false;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WaitForLoad] Unexpected error: {ex.Message}");
                return false;
            }
        }

        public static async Task<string?> GetDomElementListAsync(int cdpPort, CancellationToken cancellationToken = default, string? selector = null, int maxElements = 1200)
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
                    string effectiveSelector = string.IsNullOrWhiteSpace(selector) ? DefaultDomSelector : selector;
                    int cap = maxElements > 0 ? maxElements : 1200;
                    string script = DomScript
                        .Replace("__SELECTOR__", effectiveSelector.Replace("'", "\\'"))
                        .Replace("__MAX__", cap.ToString());
                    var request = new { id = 1, method = "Runtime.evaluate", @params = new { expression = script, returnByValue = true } };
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
                                    ? i == 0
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

                    var tdByTable = items
                        .Where(x => x.Tag == "td")
                        .GroupBy(x => x.TableId)
                        .ToDictionary(g => g.Key, g =>
                        {
                            var rows = new List<List<DomItem>>();
                            foreach (var cell in g.OrderBy(c => c.Top).ThenBy(c => c.Left))
                            {
                                var row = rows.LastOrDefault(r => Math.Abs(r[0].Top - cell.Top) <= 4);
                                if (row == null) { row = new List<DomItem>(); rows.Add(row); }
                                row.Add(cell);
                            }
                            return rows;
                        });

                    var tableColHeaders = tdByTable.ToDictionary(
                        kv => kv.Key,
                        kv => kv.Value.Count > 0 ? string.Join("|", kv.Value[0].Select(c => c.Name)) : "");

                    var tableLastFilledRow = tdByTable.ToDictionary(kv => kv.Key, kv =>
                    {
                        int last = -1;
                        for (int ri = 0; ri < kv.Value.Count; ri++)
                            if (kv.Value[ri].Any(c => !string.IsNullOrWhiteSpace(c.Text))) last = ri;
                        return last;
                    });

                    var skippedTd = new HashSet<DomItem>();
                    var skippedRowCounts = new Dictionary<string, int>();
                    foreach (var kv in tdByTable)
                    {
                        int showUpTo = tableLastFilledRow[kv.Key] + 1;
                        int skipped = 0;
                        for (int ri = 0; ri < kv.Value.Count; ri++)
                        {
                            if (ri > showUpTo)
                            {
                                skipped++;
                                foreach (var c in kv.Value[ri]) skippedTd.Add(c);
                            }
                        }
                        if (skipped > 0) skippedRowCounts[kv.Key] = skipped;
                    }

                    string? openTableId = null;
                    int tRow = 0, tCol = 0, tLastTop = -1;

                    foreach (var it in items)
                    {
                        int cx = (int)Math.Round(contentLeft / scale + it.Left + it.Width / 2.0);
                        int cy = (int)Math.Round(contentTop / scale + it.Top + it.Height / 2.0);
                        if (cx < 0 || cy < 0) continue;

                        string name = string.IsNullOrEmpty(it.Name) ? "[Unnamed]" : it.Name;
                        string vis = it.Visible ? "v:1" : "v:0";

                        if (it.Tag == "td")
                        {
                            if (skippedTd.Contains(it)) continue;

                            if (openTableId != it.TableId)
                            {
                                if (openTableId != null)
                                {
                                    if (skippedRowCounts.TryGetValue(openTableId, out int sc))
                                        sb.AppendLine($"... [{sc} empty rows hidden] ...");
                                    sb.AppendLine("=== END TABLE ===");
                                }
                                openTableId = it.TableId;
                                tRow = 0; tCol = 0; tLastTop = -1;
                                string colHdr = tableColHeaders.TryGetValue(it.TableId, out var h) ? h : "...";
                                string tblLabel = !string.IsNullOrWhiteSpace(it.TableId) && it.TableId != "table"
                                    ? $" {it.TableId}" : "";
                                sb.AppendLine($"=== TABLE{tblLabel} [{colHdr}] ===");
                            }

                            if (it.Top != tLastTop) { tRow++; tCol = 1; tLastTop = it.Top; }
                            else { tCol++; }

                            string cellVal = !string.IsNullOrWhiteSpace(it.Text) ? $"|v:{it.Text}" : "";
                            sb.AppendLine($"c{tCol},r{tRow}:{name}|{cx},{cy}|{it.Width}x{it.Height}|{vis}{cellVal}");
                            continue;
                        }

                        if (openTableId != null)
                        {
                            if (skippedRowCounts.TryGetValue(openTableId, out int sc))
                                sb.AppendLine($"... [{sc} empty rows hidden] ...");
                            sb.AppendLine("=== END TABLE ===");
                            openTableId = null;
                            tRow = 0; tCol = 0; tLastTop = -1;
                        }

                        string prefix = it.Tag switch
                        {
                            "input" => "i",
                            "textarea" => "ta",
                            "select" => "sel",
                            "button" => "b",
                            _ => it.Tag
                        };

                        bool isInputLike = it.Tag is "input" or "textarea" or "select";
                        string hrefSuffix = (it.Tag == "a" && !string.IsNullOrEmpty(it.Href))
                            ? $"|href:{it.Href}" : "";
                        if (isInputLike && !string.IsNullOrEmpty(it.Value))
                            sb.AppendLine($"{prefix}:{name}|value:{it.Value}|{cx},{cy}|{it.Width}x{it.Height}|{vis}");
                        else
                            sb.AppendLine($"{prefix}:{name}|{cx},{cy}|{it.Width}x{it.Height}|{vis}{hrefSuffix}");
                    }

                  
                        if (openTableId != null)
                        {
                            if (skippedRowCounts.TryGetValue(openTableId, out int sc2))
                                sb.AppendLine($"... [{sc2} empty rows hidden] ...");
                            sb.AppendLine("=== END TABLE ===");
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
            public string Value { get; set; } = "";
            public string TableId { get; set; } = "";
            public string Href { get; set; } = "";
        }
    }
}