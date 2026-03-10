# Indext Stealth Launcher

**Research Preview: Accessibility-First Web Assistant** — lightweight local Windows agent that accepts HTTP commands (click, type, screenshot, UI element list) and runs them via Windows UI Automation and WinAPI. For research in human–computer interaction and integration with orchestrators (n8n, etc.).

---

## Quick start (n8n + ngrok)

1. **Install/run n8n** and open your workflow.
2. **Expose the launcher with ngrok:** in a terminal run:
   ```bash
   .\ngrok.exe http 5050
   ```
   Copy the HTTPS URL ngrok shows (e.g. `https://xxxx.ngrok-free.app`).
3. **Set port 5050 in launcher config:** in `Indext.Stealth.Launcher\config.json` set:
   ```json
   "prefix": "http://*:5050/"
   ```
4. **Start Edge with remote debugging** (needed for DOM in `/list`, `/search-url`, `/wait-for-load`). Run Edge like this (Win-R):
   ```bash
   msedge.exe --remote-debugging-port=9222
   ```
   In `config.json` set `"cdpPort": 9222` (same port).
5. **In n8n**, in the **GLOBAL_CONFIG** node, set the **url** to the ngrok URL you got (e.g. `https://xxxx.ngrok-free.app`). Optionally set **authToken** and the same value in `config.json`.
6. **Run the launcher as Administrator:** start `Indext.Stealth.Launcher.exe` (right‑click → Run as administrator).

After that, n8n can call the launcher via the ngrok URL (e.g. `https://xxxx.ngrok-free.app/list`, `/screenshot`, etc.).

---

## Disclaimer / Legal

This tool is for **research and education only** (Windows UI Automation, accessibility). Using it to automate specific platforms (e.g. LinkedIn) may violate their terms of service. The authors are not responsible for account blocks or other consequences. Positioned as a “smart bridge” between browser and CRM/orchestrator for assisted data entry, not mass outreach.

---

## Requirements

- **Windows 10/11**
- **.NET 8** (Windows)
- **Microsoft Edge** (for `/list` — analyzes Edge window)
- For remote access: **cloudflared** (tunnel) or direct network access

---

## Run

1. Build or run from the project folder:
   ```bash
   dotnet run
   ```
   Or run `Indext.Stealth.Launcher.exe` from `bin\Debug\net8.0-windows\`.

2. At startup the **wizard** asks (see [Local launch](#local-launch) for details):
   - Launch Microsoft Edge with remote debugging? (y/n)
   - Ngrok: start ngrok / enter existing URL / skip
   - Docker (n8n): run container / show command / skip

3. Console will show the listen address and `Ctrl+C to stop.`

4. **Stop:** `Ctrl+C` (graceful shutdown) or `GET /shutdown`.

---

## Local launch

When you run the launcher, it does **not** start the server immediately. First, an interactive wizard runs in the console:

1. **Microsoft Edge**  
   - `y` — runs `msedge.exe --remote-debugging-port=9222` (port from `config.json` → `cdpPort` if set).  
   - `n` or Enter — skip.

2. **Ngrok**  
   - `1` — start `ngrok http [port]` (port from `config.json` → `prefix`, e.g. `http://*:5050/` → 5050). The app tries to read the public URL from the ngrok local API (127.0.0.1:4040). If ngrok is not authenticated, you will be asked for an API token; the app runs `ngrok config add-authtoken <token>`, then you can restart and choose 1 again.  
   - `2` — enter an existing ngrok URL (e.g. if you already started ngrok in another terminal).  
   - `3` or Enter — skip.

3. **Docker (n8n)**  
   - `1` — run `docker run ... n8nio/n8n` with the current ngrok (or entered) URL as `N8N_HOST`, `WEBHOOK_URL`, `N8N_EDITOR_BASE_URL`. If no URL was set, the container is started without these env vars.  
   - `2` — print the same `docker run` command in the console for you to run manually.  
   - `3` or Enter — skip; only the launcher server starts.

After the wizard, the HTTP server starts. All prompts support colored output; errors are shown in red.

---

## Remote access (n8n, etc.) via Cloudflare Tunnel

To let n8n or another service call the agent from another machine, run **cloudflared**:

```powershell
.\cloudflared-windows-amd64.exe tunnel --url http://localhost:5000 --protocol auto --loglevel debug
```

**In n8n:** put the tunnel URL and optional auth token into the node named **GLOBAL_CONFIG**. Set Parameters → Mode to **JSON**. Example:

```json
{
  "url": "https://your-subdomain.trycloudflare.com",
  "authToken": "token123"
}
```

- **url** — the cloudflared tunnel URL (replace with yours).
- **authToken** — optional; if set, workflow nodes must send header `X-Stealth-Token` with this value when calling the launcher (must match `config.json` on the launcher).

Other nodes read the base URL (and token if needed) from GLOBAL_CONFIG. Where to paste it:

![GLOBAL_CONFIG node in workflow](n8n/sc1.png)

![GLOBAL_CONFIG JSON parameters](n8n/sc2.png)

---

## Endpoints

Base URL: `http://localhost:5000` (or your cloudflared/ngrok URL). All GET.

| Path | Description |
|------|-------------|
| `/list` | UI elements of the Edge window (buttons, inputs, links, etc.) + screen size. With **cdpPort** set: first lines are **CURRENT_URL_ADDRESS** and **CURRENT_TAB** (current page URL and tab title), then DOM elements from the active tab. |
| `/screenshot` | Screenshot (PNG) as file. Only the last 5 files are kept on disk. |
| `/wait-for-load` | Waits for the page to finish loading. With **cdpPort**: polls `document.readyState === 'complete'` via CDP + short settle delay. Returns `Page [url] loaded` and `status: complete` or timeout. Params: `timeout` (ms, default 30000), `settle` (ms after load, default 600). |
| `/search-url` | Navigate the current tab. **Requires cdpPort.** Params: `url=` (full URL or domain, e.g. `lapudrug.ru` → `https://lapudrug.ru`) or `q=` (search query → Google search). |
| `/status` | Server status as **JSON**: `running`, `uptime_seconds`, `msedge_running` (is Edge process with window running), `cdp_working` (CDP responds on `cdp_port`), `cdp_port` (from config, 0 if disabled). |
| `/help` | List of all available commands and actions (plain text). |
| `/shutdown` | Graceful shutdown (responds OK then stops). |

**Actions** (query params):

| Path / params | Description |
|---------------|-------------|
| `/?x=100&y=200` | Click at coordinates (x, y). |
| `/?action=type&text=Hello` | Type text. Optional: `&x=300&y=400` to click there first, then type. |
| `/?action=key&text=ENTER` | Press key (e.g. `ENTER`, `TAB`). |
| `/?action=scroll&amount=-120` | Scroll wheel: positive = up, negative = down. |

Full URL examples:

- `http://localhost:5000/list`
- `http://localhost:5000/screenshot`
- `http://localhost:5000/wait-for-load` — wait for page load (optional: `?timeout=15000&settle=800`)
- `http://localhost:5000/search-url?url=https://example.com` — go to URL
- `http://localhost:5000/search-url?url=lapudrug.ru` — go to site (https added automatically)
- `http://localhost:5000/search-url?q=News` — open Google search
- `http://localhost:5000/status` — JSON: `running`, `uptime_seconds`, `msedge_running`, `cdp_working`, `cdp_port`
- `http://localhost:5000/help` — list all commands
- `http://localhost:5000/?x=100&y=200`
- `http://localhost:5000/?action=type&text=Hello`
- `http://localhost:5000/?action=type&text=Hello&x=300&y=400`
- `http://localhost:5000/?action=key&text=ENTER`
- `http://localhost:5000/?action=scroll&amount=-120`

---

## Configuration

Place **`config.json`** next to the exe (copy from repo if needed):

```json
{
  "prefix": "http://*:5000/",
  "screenshotsFolder": "Screenshots",
  "mouseMoveSteps": 20,
  "minDelayAfterClickMs": 400,
  "maxDelayAfterClickMs": 1200,
  "authToken": "",
  "cdpPort": 0
}
```

- **authToken**: if non-empty, all requests must include header **`X-Stealth-Token`** with that value; otherwise 403.
- **cdpPort**: if set to a positive port (e.g. `9222`), the launcher uses Chrome DevTools Protocol (CDP) for:
  - **`/list`** — adds **CURRENT_URL_ADDRESS** and **CURRENT_TAB** at the top and fetches DOM elements (links, buttons, inputs, etc.) under `--- DOM ---`.
  - **`/search-url`** — navigates the current tab to a URL or search query (required).
  - **`/wait-for-load`** — waits for `document.readyState === 'complete'` and returns the loaded page URL.
  Start Edge with remote debugging: `msedge.exe --remote-debugging-port=9222` (use the same port as in config). If 0 or omitted, only UI Automation is used and `/search-url` is unavailable.

---

## n8n setup

1. Start the launcher (`dotnet run` or exe).
2. Start tunnel: `.\cloudflared-windows-amd64.exe tunnel --url http://localhost:5000 --protocol auto --loglevel debug`
3. Import the workflow from **`n8n/`** into n8n.
4. Open the **GLOBAL_CONFIG** node and set the JSON `url` to your cloudflared URL (screenshots below). All launcher requests will use this base URL.

---

## Repo structure

```
Indext.Stealth.Launcher/
├── Indext.Stealth.Launcher/
│   ├── Program.cs, CommandServer.cs, InputSimulator.cs
│   ├── UIAnalyzer.cs, DomAnalyzer.cs, ScreenCapturer.cs, ServerConfig.cs
│   └── config.json
├── n8n/
├── README.md
└── .gitignore
```

R&D project by Indext Data Lab.
