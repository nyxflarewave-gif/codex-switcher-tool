<p align="center"><img src="BrandMark.png" width="64" alt=""></p>
<h1 align="center">Switcher Tool</h1>
<p align="center"><strong>Codex account switcher and quota monitor for Windows</strong></p>
<p align="center">
  <a href="https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest/download/Switcher-Tool-Windows-x64.zip"><strong>Download for Windows x64</strong></a> &nbsp;·&nbsp;
  <a href="#demo">Watch demo · 39 sec</a> &nbsp;·&nbsp;
  <a href="docs/guide.en.md">Guide</a> &nbsp;·&nbsp;
  <a href="README.ru.md">Русский</a>
</p>

**Hit a limit halfway through a project?** Switcher Tool finds a profile with quota left, switches accounts and restarts Codex. It sends “Continue” once to each eligible chat, so you don’t have to check every account or reopen every conversation yourself.

![Codex profile cards with five-hour and weekly balances, reset times and a pinned account](media/accounts-en.png)

### Your accounts at a glance

| Feature | What it does |
| --- | --- |
| **Sort by quota** | Bring accounts with quota left to the front in one click. Each card shows five-hour and weekly balances. Zero means the limit is reached. A dash means the balance is unknown. |
| **Pins and custom order** | Keep favorites at the front. Drag other cards into place and scroll with the wheel. The order survives restarts. |
| **Manual switching** | Pick a card, check the email and click **Select**. Profiles stay on this PC. |
| **Auto-switch accounts** | When quota runs out, the app looks for a verified account with quota remaining and restarts Codex with it. |
| **Auto-resume chats** | After a switch or a reset on the same account, Switcher Tool checks interrupted chats. It skips work that has already resumed. |
| **Browser sign-in** | Open a sign-in link in the browser profile you want. No need to copy an authentication file by hand. |

### Demo

https://github.com/user-attachments/assets/f70aa84a-b011-4ffb-a4e7-0108c052adbf

[Download MP4](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/download/v1.9.27/Switcher-Tool-en.mp4) · [All release files](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest) · 39 seconds at 60 fps. Sample profiles and simulated browser sign-in.

### Get started

1. Extract the [Windows x64 ZIP](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest/download/Switcher-Tool-Windows-x64.zip) and run **SwitcherTool.exe**. The .NET runtime is included.
2. Already signed in to Codex? Look for your card. For another account, choose **+ Add → Copy link** and sign in through your preferred browser on this PC.
3. Open **Settings**. Auto-switch and auto-resume are on by default for new installs. You can turn either off for manual control. Save your work before switching.

> A task can resume under another account with its existing permissions. Switcher Tool checks recent quota stops. Sending a command does not guarantee completion. [When a chat resumes](docs/guide.en.md#resuming-a-chat)

<details>
<summary><b>See sign-in and settings</b></summary>

| Add an account | Settings |
| --- | --- |
| [![Browser sign-in](media/login-en.png)](media/login-en.png) | [![Automation and language options](media/settings-en.png)](media/settings-en.png) |

**Settings → Codex & CLI setup** checks both components. The app asks before installing the CLI through WinGet.

</details>

[Guide](docs/guide.en.md) · [Local data and security](SECURITY.md) · [Release files and SHA-256](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest) · [Report a bug](https://github.com/nyxflarewave-gif/codex-switcher-tool/issues/new?template=bug.md)

### Build and test

On Windows x64, install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and open PowerShell 7 in the repository root. Tests use synthetic profiles.

```powershell
.\Build.ps1
.\Test.ps1
```

[MIT](LICENSE) · [Inter](Fonts/LICENSE.txt) · [Third-party notices](THIRD-PARTY-NOTICES.md) · An independent project by [NyxFlareWave](https://github.com/nyxflarewave-gif). No OpenAI affiliation.
