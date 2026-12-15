<p align="center"><img src="BrandMark.png" width="64" alt=""></p>
<h1 align="center">Switcher Tool</h1>
<p align="center"><strong>Аккаунты и лимиты Codex в одном окне Windows</strong></p>
<p align="center">
  <a href="https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest/download/Switcher-Tool-Windows-x64.zip"><strong>Скачать для Windows x64</strong></a> &nbsp;·&nbsp;
  <a href="https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest/download/Switcher-Tool-ru.mp4">Демо · 39 с</a> &nbsp;·&nbsp;
  <a href="docs/guide.ru.md">Инструкция</a> &nbsp;·&nbsp;
  <a href="README.md">English</a>
</p>

![Карточки профилей Codex с остатками на пять часов и на неделю, датами сброса и закреплённым аккаунтом](media/accounts-ru.png)

Сколько осталось на ближайшие пять часов? Когда обновится недельный лимит? Я сделал Switcher Tool, чтобы видеть ответы по всем своим аккаунтам рядом. Окно открывается из трея, порядок карточек сохраняется.

### Первый запуск

1. Распакуйте [архив для Windows x64](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest/download/Switcher-Tool-Windows-x64.zip) и запустите **SwitcherTool.exe**. Среда .NET уже в комплекте.
2. Если вы вошли в Codex, найдите свою карточку. Для другого аккаунта нажмите **+ Добавить → Копировать ссылку**. Откройте её в нужном браузере на этом компьютере и войдите. Переносить `auth.json` вручную не нужно.
3. Проверьте адрес на карточке. Сохраните работу перед нажатием **Выбрать**. При смене профиля Codex может перезапуститься.

> **При первом запуске автоматические функции включены.** Автосмена выбирает доступный профиль при исчерпании лимита и перезапускает Codex. Автопродолжение может один раз отправить «Продолжай» в прерванный чат. Задача может продолжиться с прежними разрешениями под другим аккаунтом. Эти функции отключаются отдельно в **Настройках**. [Когда возобновляется чат](docs/guide.ru.md#продолжение-чата)

### Что на карточке

- **5 часов** и **Неделя** показывают остаток. Прочерк означает, что сервис не вернул данные. В подробностях видно время до сброса.
- **Золотая плашка** появляется в последние десять дней подписки. Дата берётся из данных входа и может отличаться от даты оплаты.
- **Булавка** закрепляет профиль в начале ряда. Перетащите карточку мышью и прокрутите ряд колёсиком. Сортировка по лимитам оставляет закреплённые карточки на месте.

<details>
<summary><b>Вход и настройки на скриншотах</b></summary>

| Добавление аккаунта | Настройки |
| --- | --- |
| [![Вход через браузер](media/login-ru.png)](media/login-ru.png) | [![Настройки автоматизации и языка](media/settings-ru.png)](media/settings-ru.png) |

**Настройки → Установка Codex & CLI** проверяет оба компонента. Для установки CLI через WinGet нужно подтверждение. Скриншоты и демо сняты на вымышленных профилях. Вход в браузере показан на макете.

</details>

[Инструкция](docs/guide.ru.md) · [Хранение данных](SECURITY.md) · [Файлы и SHA-256](https://github.com/nyxflarewave-gif/codex-switcher-tool/releases/latest) · [Сообщить об ошибке](https://github.com/nyxflarewave-gif/codex-switcher-tool/issues/new?template=bug.md)

### Сборка и тестирование

На Windows x64 установите [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) и откройте PowerShell 7 в корне проекта. Тесты используют вымышленные профили.

```powershell
.\Build.ps1
.\Test.ps1
```

[MIT](LICENSE) · [Inter](Fonts/LICENSE.txt) · [Сторонние компоненты](THIRD-PARTY-NOTICES.md) · Независимый проект [NyxFlareWave](https://github.com/nyxflarewave-gif). С OpenAI не связан.
