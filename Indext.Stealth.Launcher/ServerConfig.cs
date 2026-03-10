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
        [JsonPropertyName("prefix")]
        public string Prefix { get; set; } = "http://*:5000/";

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
        public int CdpPort { get; set; } = 0;

        /// <summary>
        /// Parsed listen port from Prefix (e.g. "http://*:5050/" -> 5050).
        /// </summary>
        public int ListenPort
        {
            get
            {
                if (string.IsNullOrEmpty(Prefix)) return 5000;
                try
                {
                    var uri = new Uri(Prefix);
                    return uri.Port > 0 ? uri.Port : 5000;
                }
                catch
                {
                    return 5000;
                }
            }
        }
    }
}
