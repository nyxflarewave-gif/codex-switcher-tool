# Switcher Tool on Windows

[Home](../README.md) · [Русский](guide.ru.md)

### Sign in

On startup the app checks the Codex folder. It respects an absolute `CODEX_HOME` and defaults to `%USERPROFILE%\.codex`. A valid full file-based sign-in appears before the quota check finishes. For a system credential store, Codex CLI may display the email. Sign in through **+ Add** to save that profile.

![Sign-in options](../media/login-en.png)

1. Open **+ Add**. Choose **Sign in with Codex**, or **Copy link** for a different browser.
2. Leave Switcher Tool open. Verify the official sign-in page and complete the browser prompts. Keep the link private. If the callback is blocked, try **Device code** when available.
3. Verify the address on the card. Signing in to the same account again updates its entry.

### Card order

Click the pin at the top right of a card to keep it at the front. Drag a card into the pinned group to pin it, or out to unpin it. While dragging, use the wheel to scroll one card at a time. Press Esc to cancel. **Sort by quota** arranges unpinned cards once. Refreshes and restarts keep your order. Use Alt + Left or Right for keyboard moves. Pinning keeps your current Codex sign-in.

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

With **Auto-switch accounts** on, hitting a usage limit automatically selects a verified profile with available quota, restarts Codex Desktop and switches to it. Choosing **Select** on a card also restarts Codex with that account.

If CLI is missing, the app offers setup. Confirming starts WinGet with package and source agreements accepted. Decline to skip installation. [Codex CLI guide](https://developers.openai.com/codex/cli/)

### Troubleshooting

- **Missing account.** Check your Codex sign-in and **Import from Codex**. Restart both apps after changing `CODEX_HOME`.
- **Dash.** Click **Check**. If only a weekly quota is reported, the five-hour balance remains unknown.
- **Sign-in required.** Select **Replace** and sign in to the same account again.
- **Notes.** Open the page icon to edit profile fields. **Get code** copies the current one-time code to the clipboard. Keep the key private and avoid clipboard sync for sensitive values.
- **Updates.** Closing hides the window. Quit from the tray menu before replacing the EXE. Download the new release and verify its checksum.

[Local data](../SECURITY.md)
