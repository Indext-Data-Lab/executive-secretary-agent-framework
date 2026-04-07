# Indext Stealth Launcher
<p align="center">
<img src="docs/preview.png" width="600" height="650">
</p>
A Windows-based launcher with a local HTTP agent that programmatically controls Microsoft Edge (click, input, scroll).

It exposes UI/DOM element data, enabling reliable browser automation workflows in n8n.

## Requirements
- Windows 10/11
- .NET 8 (Windows)
- Microsoft Edge

## Before you start 

Make sure you have:
- Anthropic API key
- Telegram bot created via @BotFather and its API key

---

# 🚀 Quick Start Guide

> Get up and running in 5 steps

---

## Step 1 — Launch the App

- Start the launcher *(only one instance can run at a time)*

<img src="Resources/guide_1.jpg" width="350" height="300">

- Choose a launch method: for quick testing → use **cloudflared**

<img src="Resources/guide_2.jpg" width="350" height="300">

- Enter your Telegram credentials when prompted

<img src="Resources/guide_3.jpg" width="350" height="300">

- Download the custom workflow

<img src="Resources/guide_4.jpg" width="350" height="300">

---

## Step 2 — Choose a Workflow

![Workflow tabs](Resources/guide_5.jpg)

On the main screen you will see three workflow tabs:

| Tab | Description |
|-----|-------------|
| **Browser** *(Beta)* | General browser automation tasks (e.g. "do this on a website") |
| **Indeed Scraper** | Enter a job title to collect job listings |
| **LinkedIn Scraper** | Enter an agency name or participants to collect profiles/data |

---

## Step 3 — Save Your Prompt

- After entering your input, click **Save changes** for the selected tab
- This ensures the workflow uses your data

# ➡️ Click "Start Edge" and "Start Agent" ⬅️

---

## Step 4 — Set Up n8n Workflow

- Open **n8n** in your browser and import the `stealth-workflow` you downloaded earlier

**Required manual configuration:**

| Node | Action |
|------|--------|
| **GLOBAL_CONFIG** | Replace the tunnel URL with your cloudflared tunnel link *(get the address from the main screen)* |
| **Anthropic Chat Model** | Add your credentials (API key) |
| **Send a text message** | Add your credentials (API key) |

![Nodes](Resources/n8n_1.png)

---

## Step 5 — Run the Workflow

- Click **Execute Workflow** in n8n
- The automation will start based on your selected workflow and inputs

# What should happen

- The bot will send you a message with the search results in Telegram

---

## ⚠️ Notes & Troubleshooting

- Make sure the agent and Edge are running **before** executing the workflow
- Go to settings (the flower icon at the top right of the main screen) to download a new workflow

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
