[**Download for Windows x64**](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/download/v1.9.29/Switcher-Tool-Windows-x64.zip) · [English guide](https://github.com/nyxflarewave-gif/codex-switcher-tool/blob/v1.9.29/docs/guide.en.md) · [Русская инструкция](https://github.com/nyxflarewave-gif/codex-switcher-tool/blob/v1.9.29/docs/guide.ru.md)

### English

At sign-in, Switcher Tool checks for a working Codex CLI. If needed, it downloads the official Windows x64 CLI 0.177.4 (about 200 MB), verifies SHA-256 and saves it in `%LOCALAPPDATA%\SwitcherTool\Runtime`. No PATH changes or WinGet required for sign-in.

**Account details are now at the bottom right of the update window.** Copy the sign-in link, open it in your browser and check the email beside the account number. After sign-in, the dialog closes and the updated card scrolls into view.

To edit saved details, click the matching ID card icon next to **Replace**. Long email addresses wrap within the header and leave room for both buttons.

Chat continuation now uses the same CLI version check as sign-in. If the first CLI fails, Switcher Tool looks for another working copy.

To update, quit Switcher Tool from the tray, extract the Windows ZIP and replace **SwitcherTool.exe**. Your profiles and settings stay in place.

### Русский

При первом входе Switcher Tool проверит Codex CLI. Если рабочей копии нет, он скачает официальный CLI 0.177.4 для Windows x64 (около 200 МБ) и проверит SHA-256. Установка в `%LOCALAPPDATA%\SwitcherTool\Runtime` не меняет PATH. Для входа WinGet не нужен.

**Кнопка «Данные аккаунта» переехала в правый нижний угол окна обновления профиля.** Откройте ссылку в браузере и сверьте почту рядом с номером аккаунта. После входа окно закроется, и карточка аккаунта появится в видимой части списка.

Чтобы изменить данные, нажмите такой же значок карточки рядом с кнопкой **Заменить**. Длинные адреса переносятся в заголовке, оставляя место для кнопок.

Автопродолжение проверяет CLI так же, как вход через браузер. Если первая копия не запускается, Switcher Tool ищет рабочую.

Для обновления выйдите из Switcher Tool через трей, распакуйте архив для Windows и замените **SwitcherTool.exe**. Профили и настройки сохранятся.

[English demo](https://github.com/nyxflarewave-gif/codex-switcher-tool/blob/main/README.md#demo) · [Демо на русском](https://github.com/nyxflarewave-gif/codex-switcher-tool/blob/main/README.ru.md#демо)
