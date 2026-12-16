<p align="center"><img src="BrandMark.png" width="64" alt=""></p>
<h1 align="center">Switcher Tool</h1>
<p align="center"><strong>Codex account switcher and quota monitor for Windows</strong><br>
English &nbsp;·&nbsp; <a href="README.ru.md"><strong>Русский</strong></a></p>

<p align="center">
  <strong>Hit a limit? Keep working in the same chat.</strong><br>
  Switcher Tool switches accounts and sends “Continue” for you.
</p>

<p align="center">
  <a href="https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest/download/Switcher-Tool-Windows-x64.zip"><strong>Download for Windows x64</strong></a> &nbsp;·&nbsp;
  <a href="#demo">Watch demo</a> &nbsp;·&nbsp;
  <a href="docs/guide.en.md">Guide</a>
</p>

![Codex accounts with five-hour and weekly balances](media/accounts-en.png)

## Codex usage limits at a glance

Keep 10 or 1,000 ChatGPT accounts in one window. Each card shows how much of your five-hour and weekly quota is left. Select a card to see when each limit resets.

| Feature | How it works |
| --- | --- |
| **Quick sign-in** | Copy the link and sign in through your browser. Switcher Tool automatically saves the sign-in token. |
| **Automatic import** | Already signed in to Codex? Switcher Tool adds the profile it finds at startup. |
| **Sort by quota** | Sort by remaining five-hour quota in one click. If two accounts are tied, the one with more weekly quota comes first. |
| **Drag and drop** | Drag cards into place. Scroll with the mouse wheel while holding a card to move it farther. |
| **Pin favorites** | Pin the profiles you use most. They stay at the front when you sort the rest or restart the app. |
| **Manual switching** | Open a card and click **Select**. You stay signed in while the session is valid. |
| **Auto-switch accounts** | When you hit a limit, Switcher Tool switches to an account with quota left. |
| **Auto-resume projects** | Skip typing “Continue” in every chat. After a switch or reset, Switcher Tool sends it once to each eligible chat that stopped at the limit. |

## Demo

https://github.com/user-attachments/assets/cffcb36d-7196-4956-995e-306888c15d62

[Download video](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/download/v1.9.27/Switcher-Tool-en.mp4) · [All release files](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest)

## Get started

1. Extract the [Windows x64 ZIP](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest/download/Switcher-Tool-Windows-x64.zip) and run **SwitcherTool.exe**.
2. If your account appears, open its card. To add another, choose **+ Add → Copy link** and sign in through a browser on this PC.
3. Open **Settings**. Auto-switch and auto-resume are on by default. You can turn either off independently.

> Switching accounts restarts Codex. An interrupted task may resume under another account with its existing permissions. [Which chats resume](docs/guide.en.md#resuming-a-chat)

<details>
<summary><b>See sign-in and settings</b></summary>

| Add an account | Settings |
| --- | --- |
| [![Browser sign-in](media/login-en.png)](media/login-en.png) | [![Automation and language options](media/settings-en.png)](media/settings-en.png) |

**Settings → Codex & CLI setup** checks both components. If needed, the CLI downloads automatically at sign-in (about 200 MB).

</details>

[Guide](docs/guide.en.md) · [Local data and security](SECURITY.md) · [Release files and SHA-256](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest) · [Report a bug](https://github.com/nyxflarewave-gif/codex-switcher-tool/issues/new?template=bug.md)

### Build and test

On Windows x64, install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and open PowerShell 7 in the repository root.

```powershell
.\Build.ps1
.\Test.ps1
```

[MIT](LICENSE) · [Inter](Fonts/LICENSE.txt) · [Third-party notices](THIRD-PARTY-NOTICES.md) · An independent project by [NyxFlareWave](https://github.com/nyxflarewave-gif). No OpenAI affiliation.
