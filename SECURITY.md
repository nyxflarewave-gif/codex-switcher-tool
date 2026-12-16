# Local data and security

At sign-in, Switcher Tool checks for a working Codex CLI. If needed, it downloads the official Windows x64 CLI 0.177.4 (about 200 MB), verifies SHA-256 and saves it in `%LOCALAPPDATA%\SwitcherTool\Runtime`. No PATH changes or WinGet required for sign-in. The archive and executable hashes are pinned in [PortableCli.cs](PortableCli.cs). The download comes from the [OpenAI release](https://github.com/openai/codex/releases/tag/rust-v0.177.4).

Use only accounts you control. Sign-in and quota checks contact OpenAI. Usage endpoints can change. If a check fails, verify the account in Codex.

- The Windows vault is in `%LOCALAPPDATA%\SwitcherTool`. Windows DPAPI protects saved credentials, notes and the previous sign-in for the current Windows user. Profile metadata, settings and quota state can be readable. Protect the entire folder.
- Applying a profile replaces the active Codex `auth.json` in `CODEX_HOME` or `%USERPROFILE%\.codex`. Its format is controlled by Codex. Removing a card does not revoke a login.
- Switcher Tool checks recent local Desktop error events and turn status to detect sign-in failures. It does not copy chat text or log lines into its journal. A temporary Desktop warning does not invalidate saved credentials.
- **Auto-switch accounts** and **Auto-resume chats** are on by default for new installs. While enabled, Switcher Tool reads local chat, queue and goal metadata and stores pending continuation checkpoints encrypted with Windows DPAPI (`continuation.dpapi`). A chat may resume on the switched account using tools with its existing permissions. Turn these off before leaving a sensitive task unattended.
- A copied value can be read by other apps. Store second factors separately when possible. Never share sign-in links, device codes, screenshots with addresses, or vault files.
- Report vulnerabilities through private GitHub security reporting if enabled. Otherwise open an issue asking for a private contact channel with no exploit or personal data.

## Данные и безопасность

Используйте только собственные аккаунты. Вход и проверка лимитов обращаются к OpenAI. При ошибке проверки сверьте данные в Codex.

- Хранилище находится в `%LOCALAPPDATA%\SwitcherTool`. Windows DPAPI защищает данные входа, заметки и предыдущую авторизацию для текущего пользователя Windows. Метаданные профилей, настройки и состояние лимитов могут быть доступны для чтения. Защищайте всю папку.
- Выбор профиля заменяет активный `auth.json` в папке `CODEX_HOME` или `%USERPROFILE%\.codex`. Удаление карточки не отзывает сессию.
- При первой установке включены **Автосмена аккаунтов** и **Автопродолжение чатов**. Они читают локальные метаданные чатов, очереди и целей, а контрольная точка продолжения шифруется через Windows DPAPI (`continuation.dpapi`). Чат может продолжить работу на новом аккаунте с ранее выданными разрешениями. Отключите функции, если задача требует вашего присутствия.
- Для проверки входа Switcher Tool читает недавние события ошибок Codex Desktop и статусы запросов. Текст чатов и строки журнала Codex в свой журнал не копирует. Временное предупреждение Codex не отменяет сохранённый вход.
- Буфер обмена доступен другим приложениям. По возможности храните второй фактор отдельно. Не передавайте ссылки входа, коды, скриншоты с адресами и файлы хранилища.
- Об уязвимости сообщите через закрытый канал GitHub, если он доступен. Иначе запросите приватный способ связи в Issues без описания уязвимости и личных данных.
