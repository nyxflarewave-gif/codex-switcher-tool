<p align="center"><img src="BrandMark.png" width="64" alt=""></p>
<h1 align="center">Switcher Tool</h1>
<p align="center"><strong>Менеджер аккаунтов Codex для Windows</strong><br>
<a href="README.md">English</a> &nbsp;·&nbsp; Русский</p>

<p align="center">
  <strong>Закончился лимит? Продолжайте работу в том же чате.</strong><br>
  Switcher Tool сменит аккаунт и отправит «Продолжай» за вас.
</p>

<p align="center">
  <a href="https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest/download/Switcher-Tool-Windows-x64.zip"><strong>Скачать для Windows x64</strong></a> &nbsp;·&nbsp;
  <a href="#демо">Смотреть демо</a> &nbsp;·&nbsp;
  <a href="docs/guide.ru.md">Инструкция</a>
</p>

![Остатки за 5 часов и неделю на карточках аккаунтов Codex](media/accounts-ru.png)

## Лимиты Codex по всем аккаунтам

Хоть 10, хоть 1 000 аккаунтов ChatGPT в одном окне. На каждой карточке видно, сколько осталось на 5 часов и на неделю. Нажмите на карточку, чтобы узнать, когда обновится каждый лимит.

| Возможность | Как это работает |
| --- | --- |
| **Быстрый вход** | Скопируйте ссылку и войдите в браузере. Switcher Tool автоматически сохранит токен входа. |
| **Автодобавление** | Уже вошли в Codex? При запуске программа добавит найденный профиль. |
| **Сортировка по лимитам** | В один клик отсортируйте аккаунты по остатку на 5 часов. Если он одинаковый, выше окажется аккаунт, где больше осталось на неделю. |
| **Перетаскивание** | Меняйте карточки местами мышью. Листайте ряд колёсиком, не отпуская карточку. |
| **Закрепление** | Закрепите нужные профили булавкой. Они останутся в начале ряда после сортировки и перезапуска. |
| **Ручная смена** | Откройте карточку и нажмите **Выбрать**. Повторный вход не нужен, пока действует авторизация. |
| **Автосмена аккаунтов** | Когда лимит закончится, Switcher Tool сам переключится на аккаунт с доступным лимитом. |
| **Автопродолжение проектов** | Больше не нужно писать «Продолжай» в каждом чате. После смены аккаунта или сброса лимита программа отправит команду в прерванные чаты один раз. |

## Демо

https://github.com/user-attachments/assets/fc70472f-132a-493d-a68d-48641476c324

[Скачать видео](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/download/v1.9.27/Switcher-Tool-ru.mp4) · [Все файлы релиза](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest)

## Первый запуск

1. Распакуйте [архив для Windows x64](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest/download/Switcher-Tool-Windows-x64.zip) и запустите **SwitcherTool.exe**.
2. Если аккаунт уже появился, откройте его карточку. Чтобы добавить другой, нажмите **+ Добавить → Копировать ссылку** и войдите в браузере на этом ПК.
3. Откройте **Настройки**. Автосмена и автопродолжение включены по умолчанию. Каждую функцию можно отключить отдельно.

> При смене аккаунта Codex перезапустится. Прерванная задача может продолжиться под другим аккаунтом с прежними разрешениями. [Какие чаты продолжатся](docs/guide.ru.md#продолжение-чата)

<details>
<summary><b>Вход и настройки на скриншотах</b></summary>

| Добавление аккаунта | Настройки |
| --- | --- |
| [![Вход через браузер](media/login-ru.png)](media/login-ru.png) | [![Настройки автоматизации и языка](media/settings-ru.png)](media/settings-ru.png) |

**Настройки → Установка Codex & CLI** проверяет оба компонента. Если CLI отсутствует, приложение скачает его при входе (около 200 МБ).

</details>

[Инструкция](docs/guide.ru.md) · [Хранение данных](SECURITY.md) · [Файлы и SHA-256](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest) · [Сообщить об ошибке](https://github.com/nyxflarewave-gif/codex-switcher-tool/issues/new?template=bug.md)

### Сборка и тестирование

На Windows x64 установите [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) и откройте PowerShell 7 в корне проекта.

```powershell
.\Build.ps1
.\Test.ps1
```

[MIT](LICENSE) · [Inter](Fonts/LICENSE.txt) · [Сторонние компоненты](THIRD-PARTY-NOTICES.md) · Независимый проект [NyxFlareWave](https://github.com/nyxflarewave-gif). С OpenAI не связан.
