# Indext Stealth Launcher

![Indext Stealth Launcher](docs/preview.png)

Windows launcher + local HTTP agent that can control Microsoft Edge (click, type, scroll) and provide UI/DOM element listings for automation workflows (n8n).

## What you do

1. Start the launcher (one instance runs in the tray).
2. On the Dashboard you have **three workflow tabs**:
   - **Browser (Beta)**: a general “do this in the browser” instruction.
   - **Indeed Scraper**: enter a **job title**.
   - **Linkedin Scraper**: enter an **agency name / participants**.
3. Save the prompt for the selected tab.
4. In **n8n**, run the workflow — it will continue the process and call this agent via HTTP.

## Requirements

- Windows 10/11
- .NET 8 (Windows)
- Microsoft Edge

## Run

- Download the latest **Release** build (recommended), then run `Indext.Stealth.Launcher.exe`.

- From source:

```bash
dotnet run --project Indext.Stealth.Launcher/Indext.Stealth.Launcher.csproj
```

- Or run the built exe from `Indext.Stealth.Launcher/bin/.../net8.0-windows/`.

## n8n setup (high level)

1. Complete the launcher setup steps. The workflow can be **generated/exported from the launcher**.
2. Import the generated workflow into n8n.
3. Run the workflow from **n8n** (n8n is the orchestrator).
4. If your agent URL changes (tunnel regenerated / new URL), update the base URL in the workflow config node (for example `GLOBAL_CONFIG`) and run again:
   - Local: `http://host.docker.internal:5050/`
   - Remote: your tunnel URL
5. Any required credentials are configured in the **agent/launcher** (Settings), not inside the browser.

## API (GET)

Base URL (default): `http://127.0.0.1:5050`

### Status / data

- `/status` — JSON server status
- `/mydata` — JSON with the **selected dashboard tab** and its prompt:
  - `tab`: `browser` | `indeed` | `linkedin`
  - `prompt`: the saved text for the selected tab
  - `tgchatid`: saved Telegram Chat ID (if configured)
- `/help` — plain text list of commands
- `/shutdown` — stop the server

### Content / vision

- `/list` — UI/DOM element list (+ URL/tab if CDP enabled)
- `/screenshot` — screenshot (PNG)
- `/wait-for-load?timeout=30000&settle=600` — wait for page load
- `/search-url?url=https://example.com` or `/search-url?q=your+query` — navigate (requires CDP)

### Actions (query)

- `/?x=100&y=200` — click at x,y
- `/?action=type&text=Hello` — type at current focus (or provide x,y to click first)
- `/?action=key&text=ENTER` — press key
- `/?action=scroll&amount=-120` — scroll at current cursor
- `/?action=scroll&x=640&y=420&amount=-120` — move to x,y, then scroll
- `/?action=clear&x=208&y=235` — click then Ctrl+A + Backspace

## Config

The launcher saves settings to `config.json` next to the exe. If `authToken` is set, all requests must include header `X-Stealth-Token`.

## Notes / legal

This project is intended for testing, accessibility automation, and workflow integration. Always comply with the target website’s terms of service.
