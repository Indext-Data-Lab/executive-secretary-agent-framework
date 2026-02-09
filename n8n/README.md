# n8n workflows for Stealth Launcher

Example workflows for n8n live here.

## How to use

1. Start **Indext Stealth Launcher** on Windows.
2. Start the tunnel:
   ```powershell
   .\cloudflared-windows-amd64.exe tunnel --url http://localhost:5000 --protocol auto --loglevel debug
   ```
3. Copy the given URL (e.g. `https://xxxx.trycloudflare.com`).
4. In n8n: **Import from File** — choose a JSON workflow from this folder.
5. In the imported workflow, set the base URL to your cloudflared URL in all **HTTP Request** nodes.

Example calls (replace with your URL):

- Status: `GET https://YOUR_URL/status`
- Element list: `GET https://YOUR_URL/list`
- Screenshot: `GET https://YOUR_URL/screenshot`
- Click: `GET https://YOUR_URL/?x=100&y=200`
- Type: `GET https://YOUR_URL/?action=type&text=Hello`
- Scroll: `GET https://YOUR_URL/?action=scroll&amount=-120`

If `authToken` is set in `config.json`, add header: `X-Stealth-Token: your_token`.
