<p align="center"><img src="BrandMark.png" width="64" alt=""></p>
<h1 align="center">Switcher Tool</h1>
<p align="center"><strong>Codex account switcher and quota monitor for Windows</strong></p>
<p align="center">
  <a href="https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest/download/Switcher-Tool-Windows-x64.zip"><strong>Download for Windows x64</strong></a> &nbsp;·&nbsp;
  <a href="https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest/download/Switcher-Tool-en.mp4">Demo · 39 sec</a> &nbsp;·&nbsp;
  <a href="docs/guide.en.md">Guide</a> &nbsp;·&nbsp;
  <a href="README.ru.md">Русский</a>
</p>

![Codex profile cards with five-hour and weekly balances, reset times and a pinned account](media/accounts-en.png)

How much quota is left? When does the weekly window reset? I built Switcher Tool so I could check all my Codex profiles side by side from the Windows tray.

### Get started

1. Extract the [Windows x64 ZIP](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest/download/Switcher-Tool-Windows-x64.zip) and run **SwitcherTool.exe**. The .NET runtime is included.
2. Already signed in to Codex? Look for your card. For another account, choose **+ Add → Copy link**, then open the link in your preferred browser on this PC and sign in. You can leave `auth.json` where it is.
3. Check the email on the card. Save your work before clicking **Select**. Codex may restart when you switch profiles.

> **Automation is on by default for new installs.** Auto-switch selects an available profile when quota runs out and restarts Codex. Auto-resume can send “Continue” once to an interrupted chat. Work may resume under another account with the original permissions. You can turn these features off independently in **Settings**. [When a chat resumes](docs/guide.en.md#resuming-a-chat)

### Reading the cards

- **5 hours** and **Weekly** show how much quota remains. A dash means the service didn’t report a balance. Select a card for reset times.
- **Gold labels** appear in the final ten days of a subscription. Dates come from sign-in data and may differ from billing dates.
- **Pin** a profile to keep it at the front. Drag to reorder and scroll with the wheel while dragging. Sorting by quota leaves pinned profiles in place.

<details>
<summary><b>See sign-in and settings</b></summary>

| Add an account | Settings |
| --- | --- |
| [![Browser sign-in](media/login-en.png)](media/login-en.png) | [![Automation and language options](media/settings-en.png)](media/settings-en.png) |

**Settings → Codex & CLI setup** checks both components. The app asks before installing the CLI through WinGet. Screenshots and demos use sample profiles and a simulated browser sign-in.

</details>

[Guide](docs/guide.en.md) · [Local data and security](SECURITY.md) · [Release files and SHA-256](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest) · [Report a bug](https://github.com/nyxflarewave-gif/codex-switcher-tool/issues/new?template=bug.md)

### Build and test

On Windows x64, install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and open PowerShell 7 in the repository root. Tests use synthetic profiles.

```powershell
.\Build.ps1
.\Test.ps1
```

[MIT](LICENSE) · [Inter](Fonts/LICENSE.txt) · [Third-party notices](THIRD-PARTY-NOTICES.md) · An independent project by [NyxFlareWave](https://github.com/nyxflarewave-gif). No OpenAI affiliation.
