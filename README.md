<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/ruben-logo-white.png">
    <source media="(prefers-color-scheme: light)" srcset="assets/ruben-logo-black.png">
    <img alt="RUBEN" src="assets/ruben-logo-black.png" height="54">
  </picture>
</p>

<h1 align="center">Glass Reminders (by RUBEN)</h1>

<p align="center">
  <strong>A calm flat-dark Windows desktop widget + Dynamic Island for subscriptions, to-dos, offline clipboard letters, and live progress.</strong><br/>
  100% local &amp; encrypted on your PC · Zero cloud · Built with native .NET WPF.
</p>

<p align="center">
  <a href="https://github.com/costaderumeth/glassreminder/releases/latest/download/GlassReminders-Setup.exe">
    <img alt="Download Windows Installer" src="https://img.shields.io/badge/Download-GlassReminders--Setup.exe-8B5CF6?style=for-the-badge&logo=windows&logoColor=white" />
  </a>
  <a href="#-sponsor-ruben-ai--open-tools">
    <img alt="Sponsor RUBEN AI" src="https://img.shields.io/badge/Sponsor-RUBEN%20AI-EC4899?style=for-the-badge&logo=githubsponsors&logoColor=white" />
  </a>
  <img alt="Platform" src="https://img.shields.io/badge/Windows-10%20%26%2011-0A0A0C?style=for-the-badge" />
  <img alt="Privacy" src="https://img.shields.io/badge/Privacy-100%25%20Local%20DPAPI-22C55E?style=for-the-badge" />
</p>

<p align="center">
  <img src="assets/glass-reminders-preview.jpg" alt="Glass Reminders Desktop Widget & Dynamic Island Preview" width="840" />
</p>

---

## Quick Download & Install

1. Download **[GlassReminders-Setup.exe](https://github.com/costaderumeth/glassreminder/releases/latest/download/GlassReminders-Setup.exe)** (or grab it directly from the repo root / [Releases](https://github.com/costaderumeth/glassreminder/releases)).
2. Double-click to install — **no admin / UAC prompt required** (per-user install to `%LOCALAPPDATA%\Programs\Glass Reminders` with Start Menu, Desktop shortcut, optional Start with Windows, and clean Windows Settings → Apps uninstaller).
3. Or build from source on any Windows PC (zero installs needed):
   - Right-click `build.ps1` → **Run with PowerShell** to compile `Glass Reminders.exe`.
   - Run `installer\build-installer.ps1` to package a fresh single-file `GlassReminders-Setup.exe`.

---

## What's Inside

### 1. The Dynamic Island
- Slides in smoothly when something needs your attention, expands with spring physics, and tucks away automatically.
- **Morning greetings:** Says hi on unlock/wake with today's due tasks and upcoming subscription renewals.
- **Live Progress:**
  - **Blender renders:** Live `%` done, frame count (`Frame 12 of 250`), and green finish ripple + checkmark (one-click install in *Settings → Add to Blender*).
  - **Claude Code:** Live working sweep + 5-hour token usage summary read from local Claude Code logs.
  - **Browser downloads:** Chrome, Edge, and Firefox download size & speed.
  - **CLI hooks for any script or build:**
    ```powershell
    "Glass Reminders.exe" --done "Build finished"
    "Glass Reminders.exe" --progress <id> <percent|-1> "Title" "detail"
    "Glass Reminders.exe" --finish <id> "Title" "detail"
    "Glass Reminders.exe" --watch <process name or pid> "Label"
    ```

### 2. Subscriptions & To-Do List
- **Subscriptions:** Track multi-currency (`$`, `Rs.`, `€`, etc.) monthly, yearly, or weekly renewals with day-before Dynamic Island alerts so you never get surprised by auto-billing.
- **To-Do List:** Fast desktop checklist with due dates, overdue nudges, and tactile check-off.

### 3. Encrypted Clipboard & Offline Letter / Email Formatter
- Saves your last **60 copied text items** encrypted locally with Windows DPAPI (automatically skips passwords copied from password managers).
- Hover any clip → click **Format** to transform messy raw notes into a clean **Formal Email**, **Formal Letter** (`Date`, `Dear ...`, clean body, `Yours sincerely`), or **Short Note** — **100% rule-based on your PC, no AI, nothing uploaded**.

### 4. Colourful Settings Panel & "Island Only" Pop-Up Blocker
- **6-Spot Island Placement:** Pick Top/Bottom × Left/Center/Right plus Snug/Normal/Roomy edge gap.
- **Live Accent Colours:** Violet, Blue, Pink, Orange, Green, Teal, White, or Custom swatches tinting the island, switches, and buttons.
- **Connected Apps ("Island only"):** Opt-in alerts from WhatsApp, Gmail, Discord, Instagram, YouTube, Slack, Telegram, etc., with a one-click toggle to hide Windows' own corner pop-ups so alerts land exclusively on your island.

---

## Privacy Architecture

- **No RUBEN server:** Nothing is uploaded or tracked.
- **Encrypted on your PC:** Clipboard history, connected-app preferences, and optional OAuth tokens are encrypted with Windows **DPAPI** inside `%LOCALAPPDATA%\GlassReminders`.
- **Read-only notifications:** Notification text is displayed on the island and immediately forgotten.
- **Local named pipe IPC:** `--done` / `--progress` hooks use a private per-user Windows named pipe — zero open network ports.

---

## 💖 Sponsor RUBEN AI & Open Tools

We're building **free, privacy-first Windows tools** (like **Glass Reminders**) alongside our upcoming flagship **RUBEN AI** desktop assistant and workflow platform.

We are actively looking for **sponsors, AI API/compute partners, and launch collaborators** to help fund development and reach thousands of developers, 3D/Blender creators, and Windows power users through our open-source repos, website, YouTube explainers, and Instagram Reels.

| Tier | Contribution | Benefits |
|---|---|---|
| **Community Backer** | `$100` / mo or one-time | Logo & link on this GitHub README + RUBEN Website + early RUBEN AI beta access |
| **AI Launch Partner** | `$500` / launch campaign | Featured placement in our YouTube & Instagram motion-graphics launch reels + README + Website + release notes |
| **Headline AI Sponsor** | Custom (Cash or API / Compute Credits) | Official *"Supported by"* lockup inside RUBEN AI, bespoke Solair-style explainer reel, and deep technical integration showcase |

**Interested in sponsoring our upcoming AI launch or partnering with RUBEN?**
- Email: **[romarumeth@gmail.com](mailto:romarumeth@gmail.com)**
- GitHub: **[@costaderumeth](https://github.com/costaderumeth)**

---

<p align="center">Built with care by <strong>RUBEN</strong>.</p>
