# Indext Stealth Launcher

**Research Preview: Accessibility-First Web Assistant** — lightweight local Windows agent that accepts HTTP commands (click, type, screenshot, UI element list) and runs them via Windows UI Automation and WinAPI. For research in human–computer interaction and integration with orchestrators (n8n, etc.).

---

## Quick start (n8n + launcher)

Goal: run the Windows launcher, import the example workflow into n8n, and let n8n drive Edge.

1. **Run the launcher as Administrator**  
   - Build/publish and copy the final `Indext.Stealth.Launcher.exe`.  
   - Run `Indext.Stealth.Launcher.exe` **as Administrator**.  
   - The console wizard will appear.

2. **Choose how you run n8n**

   - **Local mode (n8n and launcher on the same machine)**  
     - In the wizard:  
       - Edge step: start Edge with CDP (recommended) or skip.  
       - **Ngrok step: choose `3 - Skip`**.  
       - Docker step: optional (you can skip if n8n is already running).  
     - You will call the launcher from n8n via `http://localhost:PORT` (default from `config.json`).

   - **Remote mode (n8n is not on the same machine)**  
     - In the wizard:  
       - Edge step: start Edge (recommended).  
       - **Ngrok step: choose `1 - Start ngrok`** and wait until you see the public URL.  
       - Docker step: optional.  
     - You will use this **ngrok URL** in the n8n `GLOBAL_CONFIG` node.

3. **Import the workflow into n8n**  
   - In n8n, click **Import from file** and choose `n8n/example.json`.  
   - Open the node **`GLOBAL_CONFIG`** and set:
     - `url`:
       - Local mode: `http://host.docker.internal:5050` (or the port you configured).  
       - Remote mode: the ngrok URL from the launcher wizard (e.g. `https://xxxx.ngrok-free.app`).  
     - The **prompt** field — or leave it empty and use `GET /myprompt` to have the workflow read the prompt dynamically from the launcher dashboard.

4. **Run and observe**  
   - Put **Edge** with the target page on the **left half** of the screen.  
   - Put the **n8n editor** on the **right half**.  
   - Run the workflow and watch:  
     - HTTP calls in n8n (`/list`, `/wait-for-load`, `/screenshot`, etc.),  
     - actual mouse/keyboard actions in Edge.

---

## Disclaimer / Legal

This tool is for **research and education only** (Windows UI Automation, accessibility). Using it to automate specific platforms (e.g. LinkedIn) may violate their terms of service. The authors are not responsible for account blocks or other consequences. Positioned as a “smart bridge” between browser and CRM/orchestrator for assisted data entry, not mass outreach.

---

## Requirements

- **Windows 10/11**
- **.NET 8** (Windows)
- **Microsoft Edge** (for `/list` — analyzes Edge window)
- For remote access: **cloudflared** (tunnel) or direct network access

### Windows Smart App Control / blocking

⚠️ On Windows 11, Smart App Control or related protection may block the Stealth Launcher with a message like *“Smart App Control blocked an app from starting”* or *“App control blocked this app”*. This is standard Microsoft protection against unsigned/unknown executables (it became stricter around 2026).

- The launcher is safe — you are running it from your own source/build.
- To allow it to run:
  1. Open **Settings → Privacy & security → Windows Security → App & browser control → Smart App Control** (or similar, depending on your Windows build).
  2. Turn the feature **Off**.
  3. Reboot Windows if required.
- After that the `.exe` should start without issues.
- If you prefer to keep Smart App Control enabled, you can sign the `.exe` with a trusted code‑signing certificate (we plan to ship signed builds in future versions).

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

## Endpoints

Base URL: `http://localhost:5050` (or your cloudflared/ngrok URL). All GET.

| Path | Description |
|------|-------------|
| `/list` | UI elements of the Edge window (buttons, inputs, links, etc.) + screen size. With **cdpPort** set: first lines are **CURRENT_URL_ADDRESS** and **CURRENT_TAB** (current page URL and tab title), then DOM elements from the active tab. |
| `/screenshot` | Screenshot (PNG) as file. Only the last 5 files are kept on disk. |
| `/wait-for-load` | Waits for the page to finish loading. With **cdpPort**: polls `document.readyState === 'complete'` via CDP + short settle delay. Returns `Page [url] loaded` and `status: complete` or timeout. Params: `timeout` (ms, default 30000), `settle` (ms after load, default 600). |
| `/search-url` | Navigate the current tab. **Requires cdpPort.** Params: `url=` (full URL or domain, e.g. `lapudrug.ru` → `https://lapudrug.ru`) or `q=` (search query → Google search). |
| `/status` | Server status as **JSON**: `running`, `uptime_seconds`, `msedge_running` (is Edge process with window running), `cdp_working` (CDP responds on `cdp_port`), `cdp_port` (from config, 0 if disabled). |
| `/myprompt` | Returns the prompt saved in the Dashboard textarea as **JSON**: `{ "prompt": "..." }`. Useful for n8n workflows to fetch the current task/prompt dynamically. |
| `/help` | List of all available commands and actions (plain text). |
| `/shutdown` | Graceful shutdown (responds OK then stops). |

**Actions** (query params):

| Path / params | Description |
|---------------|-------------|
| `/?x=100&y=200` | Click at coordinates (x, y). |
| `/?action=type&text=Hello` | Type text. Optional: `&x=300&y=400` to click there first, then type. |
| `/?action=key&text=ENTER` | Press key (e.g. `ENTER`, `TAB`). |
| `/?action=scroll&amount=-120` | Scroll wheel: positive = up, negative = down. |
| `/?action=clear&x=208&y=235` | Click at (x, y), then `Ctrl+A` + `Backspace` to clear an input field. |

Full URL examples:

- `http://localhost:5050/list`
- `http://localhost:5050/screenshot`
- `http://localhost:5050/wait-for-load` — wait for page load (optional: `?timeout=15000&settle=800`)
- `http://localhost:5050/search-url?url=https://example.com` — go to URL
- `http://localhost:5050/search-url?url=lapudrug.ru` — go to site (https added automatically)
- `http://localhost:5050/search-url?q=News` — open Google search
- `http://localhost:5050/status` — JSON: `running`, `uptime_seconds`, `msedge_running`, `cdp_working`, `cdp_port`
- `http://localhost:5050/myprompt` — JSON: `{ "prompt": "..." }` (the prompt saved in the launcher dashboard)
- `http://localhost:5050/help` — list all commands
- `http://localhost:5050/?x=100&y=200`
- `http://localhost:5050/?action=type&text=Hello`
- `http://localhost:5050/?action=type&text=Hello&x=300&y=400`
- `http://localhost:5050/?action=key&text=ENTER`
- `http://localhost:5050/?action=scroll&amount=-120`

---

## Configuration

Place **`config.json`** next to the exe (copy from repo if needed):

```json
{
  "prefix": "http://*:5050/",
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
2. Start tunnel: `.\cloudflared-windows-amd64.exe tunnel --url http://localhost:5050 --protocol auto --loglevel debug`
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
