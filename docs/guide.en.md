# Switcher Tool on Windows

[Home](../README.md) · [Русский](guide.ru.md)

### Sign in

On startup the app checks the Codex folder. It respects an absolute `CODEX_HOME` and defaults to `%USERPROFILE%\.codex`. A valid full file-based sign-in appears before the quota check finishes. For a system credential store, Codex CLI may display the email. Sign in through **+ Add** to save that profile.

![Sign-in options](../media/login-en.png)

1. Open **+ Add**. Choose **Sign in with Codex**, or **Copy link** for a different browser.
2. Leave Switcher Tool open. Verify the official sign-in page and complete the browser prompts. Keep the link private. If the callback is blocked, try **Device code** when available.
3. Verify the address on the card. Signing in to the same account again updates its entry.

### Card order

- **Drag and drop.** Drag a card to its new position. To swap the second and third cards, drag the third card one place to the left.
- **Scroll while dragging.** Each notch of the wheel moves the row by one card. Press Esc to cancel. Use Alt + Left or Alt + Right to move a card with the keyboard.
- **Pin favorites.** Click the pin in the top right or drag a card into the pinned group. Drag it out to unpin it.
- **Sort by quota.** Choose **Settings → Sort by quota** to rank available accounts by their remaining five-hour quota. Weekly quota breaks ties. Pinned cards stay first. Zero means the limit is reached. A dash means the balance is unknown.

The number on each card shows its position. Moving or sorting cards keeps the email and balances with the right account. Your active account stays the same. The order survives refreshes and restarts.

If a restored card says **Sign in**, select it, check the address and sign in through the browser. The card keeps its position. Quota checks start after sign-in.

### Resuming a chat

**Auto-resume chats** is on by default. It can queue “Continue” in English or “Продолжай” in Russian. The setting follows the interface language. A queue receipt confirms that the request was accepted. Check the original chat for the result.

- **After a switch**, Switcher Tool checks up to 30 recent top-level Desktop chats and selects up to 10 interrupted by a quota error. A loaded chat can qualify for 30 minutes. After Desktop exits, an unloaded chat must have stopped within the past five minutes and have no active writer. Work can continue under the new account with the original permissions.
- **After a reset on the same account**, the app checks up to 20 recent chats for new quota errors. This path requires a known reset time and matching account ownership. Keep Switcher Tool running. If the chat is unloaded at reset, open it within an hour. Switching profiles cancels the wait for that profile’s reset.

Both paths skip subtasks, active goals and chats with pending messages. A newer turn supersedes the old one. Keep Codex CLI installed. You can turn off **Auto-resume chats** independently of **Auto-switch accounts**.

### Settings

![Language, import, chat resumption, restart and sorting](../media/settings-en.png)

Hover over a setting or press Tab to focus it and see a short explanation.

New installs enable automatic profile import, chat resumption and automatic account switching. Updates preserve your choices. **Auto** uses Russian for a Russian Windows display language and English otherwise. Select a language to override it.

To switch manually, open a card and click **Select**. This works even when Codex is closed. If the account is already selected and verified, click **Open Codex**.

With **Auto-switch accounts** on, Switcher Tool can pick an account with quota left. When you switch, it restarts Codex or launches it if closed. With auto-switch off, start or restart Codex yourself.

At sign-in, Switcher Tool checks for a working Codex CLI. If needed, it downloads the official Windows x64 CLI 0.177.4 (about 200 MB), verifies SHA-256 and saves it in `%LOCALAPPDATA%\SwitcherTool\Runtime`. No PATH changes or WinGet required for sign-in. [Codex CLI guide](https://developers.openai.com/codex/cli/)

### Troubleshooting

- **New PC.** Open **Codex & CLI setup** from the empty account list. You can install either component separately. If WinGet is unavailable, see [App Installer](https://learn.microsoft.com/windows/package-manager/winget/). Click **Check again** after installation.
- **Sign-in link.** Copy the link and open it in your browser. In the update window, click **Account details** at the bottom right. Check the email in the header and copy the details you need. After sign-in, the window closes and Switcher Tool highlights the account. **Back to sign-in** keeps the current link active.
- **Sign-in issue.** Codex reported an unavailable session. Check your connection. If the warning persists, click **Sign in again**.
- **Missing account.** Check your Codex sign-in and **Import from Codex**. Restart both apps after changing `CODEX_HOME`.
- **Dash.** Click **Check**. If only a weekly quota is reported, the five-hour balance remains unknown.
- **Sign in.** Click **Sign in again** on the card and use the same account. Quotas reappear after a successful check.
- **Check unavailable.** Check your connection and click **Check**. A temporary outage keeps your sign-in intact.
- **No sign-in link.** Open **Settings → Codex & CLI setup** and check the CLI row. After installing or updating, click **Check again**. If the port is busy, close the other sign-in window or choose **Device code**.
- **Account details.** Click the ID card icon next to **Replace** to edit the fields. **Get code** copies the current one-time code. Keep the key private and avoid clipboard sync for sensitive values.
- **Updates.** Closing hides the window. Quit from the tray menu before replacing the EXE. Download the new release and verify its checksum.

[Local data](../SECURITY.md)
