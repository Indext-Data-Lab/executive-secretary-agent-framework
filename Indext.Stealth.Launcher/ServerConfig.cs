using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Indext.Stealth.Launcher
{
    public class ServerConfig
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        public static ServerConfig Load()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string path = Path.Combine(baseDir, "config.json");
            if (!File.Exists(path))
                return new ServerConfig();
            try
            {
                string json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<ServerConfig>(json, JsonOptions) ?? new ServerConfig();
            }
            catch
            {
                return new ServerConfig();
            }
        }

        public void Save()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string path = Path.Combine(baseDir, "config.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(path, json);
        }
        [JsonPropertyName("prefix")]
        public string Prefix { get; set; } = "http://*:5050/";

        [JsonPropertyName("screenshotsFolder")]
        public string ScreenshotsFolder { get; set; } = "Screenshots";

        [JsonPropertyName("mouseMoveSteps")]
        public int MouseMoveSteps { get; set; } = 20;

        [JsonPropertyName("minDelayAfterClickMs")]
        public int MinDelayAfterClickMs { get; set; } = 400;

        [JsonPropertyName("maxDelayAfterClickMs")]
        public int MaxDelayAfterClickMs { get; set; } = 1200;

        [JsonPropertyName("authToken")]
        public string AuthToken { get; set; } = "";

        [JsonPropertyName("cdpPort")]
        public int CdpPort { get; set; } = 9222;

        // --- WPF launcher specific configuration ---

        [JsonPropertyName("n8nMode")]
        public string N8nMode { get; set; } = ""; // "remote" | "local" | "" = first run

        [JsonPropertyName("tunnelType")]
        public string TunnelType { get; set; } = "cloudflared"; // "cloudflared" | "ngrok" | "none"

        [JsonPropertyName("tunnelUrl")]
        public string? TunnelUrl { get; set; }

        [JsonPropertyName("ngrokToken")]
        public string? NgrokToken { get; set; }

        [JsonPropertyName("anthropicKey")]
        public string? AnthropicKey { get; set; }

        [JsonPropertyName("telegramBotToken")]
        public string? TelegramBotToken { get; set; }

        [JsonPropertyName("telegramUsername")]
        public string? TelegramUsername { get; set; }

        [JsonPropertyName("telegramChatId")]
        public string? TelegramChatId { get; set; }

        [JsonPropertyName("dockerContainerName")]
        public string DockerContainerName { get; set; } = "n8n";

        [JsonPropertyName("myPrompt")]
        public string MyPrompt { get; set; } = "weather in serbia";

        /// <summary>Active dashboard tab: browser | indeed | linkedin</summary>
        [JsonPropertyName("dashboardTab")]
        public string DashboardTab { get; set; } = "browser";

        [JsonPropertyName("promptIndeed")]
        public string PromptIndeed { get; set; } = "";

        [JsonPropertyName("promptLinkedin")]
        public string PromptLinkedin { get; set; } = "";

        [JsonPropertyName("domSelector")]
        public string? DomSelector { get; set; }

        [JsonPropertyName("domMaxElements")]
        public int DomMaxElements { get; set; } = 800;

        /// <summary>
        /// When true, /list appends href for link elements; when false, href lines are omitted.
        /// </summary>
        [JsonPropertyName("domListIncludeHref")]
        public bool DomListIncludeHref { get; set; } = false;

        /// <summary>
        /// Parsed listen port from Prefix (e.g. "http://*:5050/" -> 5050).
        /// </summary>
        public int ListenPort
        {
            get
            {
                if (string.IsNullOrEmpty(Prefix)) return 5050;
                try
                {
                    var uri = new Uri(Prefix);
                    return uri.Port > 0 ? uri.Port : 5050;
                }
                catch
                {
                    return 5050;
                }
            }
        }
    }
}
