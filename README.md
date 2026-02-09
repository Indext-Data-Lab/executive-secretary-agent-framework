# Indext Stealth Launcher

**Research Preview: Accessibility-First Web Assistant** — lightweight local Windows agent that accepts HTTP commands (click, type, screenshot, UI element list) and runs them via Windows UI Automation and WinAPI. For research in human–computer interaction and integration with orchestrators (n8n, etc.).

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

2. Console will show the listen address and `Ctrl+C to stop.`

3. **Stop:** `Ctrl+C` (graceful shutdown) or `GET /shutdown`.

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

Base URL: `http://localhost:5000` (or your cloudflared URL). All GET.

| Path | Description |
|------|-------------|
| `/list` | UI elements of the Edge window (buttons, inputs, links, etc.) + screen size. |
| `/screenshot` | Screenshot (PNG) as file. Only the last 5 files are kept on disk. |
| `/status` | Server status: `running` and uptime in seconds. |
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
- `http://localhost:5000/status`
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
  "authToken": ""
}
```

If **`authToken`** is non-empty, all requests must include header **`X-Stealth-Token`** with that value; otherwise 403.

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
│   ├── UIAnalyzer.cs, ScreenCapturer.cs, ServerConfig.cs
│   └── config.json
├── n8n/
├── README.md
└── .gitignore
```

R&D project by Indext Data Lab.
