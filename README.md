# PZ Server Config

**Українська** · [English](#english)

Програма для зручного налаштування сервера **Project Zomboid (Build 42)** у Windows. Вона редагує файли сервера `<профіль>\Server\<назва>.ini` і `<назва>_SandboxVars.lua`. Ті самі файли використовує сервер, запущений із гри («Хост» → «Створити сервер»), і виділений сервер.

- Усі **145 опцій сервера** і **269 опцій пісочниці** гри 42.23 зібрано в групи, як у меню гри. Окремо показано опції, яких меню гри не показує: **43 опції сервера і 12 опцій пісочниці**.
- Інтерфейс **українською та англійською**. Назви й описи опцій програма бере з вашої гри та ввімкнених модів, а де їх немає — з власного перекладу.
- **Значення перевіряються так само, як їх перевіряє гра**: тип, межі, кількість варіантів, довжина. Гра без попередження замінює недійсне значення типовим, а програма показує таке значення ще до збереження.
- **Перед кожним збереженням робиться резервна копія**: `<профіль>\pzcfg-backups\<сервер>\…`. Копію можна відновити з програми.
- **Змінюється лише текст значення.** Коментарі, порядок рядків і невідомі ключі лишаються як були.
- Пошук за назвою, ключем або описом; фільтр «лише змінені»; скидання до типового значення.
- **Карта появи**: карта світу з гри з точками появи всіх регіонів (`<назва>_spawnregions.lua`). Регіони карт можна вмикати, вимикати й переставляти. У власному регіоні (`<назва>_spawnpoints.lua`) точки ставляться кліком і перетягуються мишею, окремо для кожної професії. Програма перевіряє файли так само, як гра: потрібна хоча б одна точка «unemployed».
- **MCP-сервер у тому самому `.exe`**: Claude чи інший ШІ-клієнт може читати й змінювати налаштування та точки появи з тими самими перевірками й резервними копіями.
- Темна й світла тема (або як у системі).

### Знімки екрана

| Налаштування | Карта появи |
|---|---|
| ![Налаштування сервера](docs/screenshots/settings.png) | ![Карта з точками появи всіх регіонів](docs/screenshots/spawn-map.png) |
| **Власний регіон: точки кліком і перетягуванням** | **Світла тема** |
| ![Редактор власного регіону](docs/screenshots/spawn-editor.png) | ![Світла тема](docs/screenshots/light-theme.png) |

Підкладка карти на знімках — зображення з гри Project Zomboid (© The Indie Stone); програма бере його з вашої встановленої гри і з собою не поширює.

### Завантаження

У [Releases](../../releases) є два файли:

| Файл | Розмір | Що потрібно |
|---|---|---|
| `PzServerConfig.exe` | ≈ 5 МБ | [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) |
| `PzServerConfig-selfcontained.exe` | ≈ 60 МБ | нічого: .NET уже всередині |

Обом файлам потрібен Microsoft Edge WebView2 Runtime. У Windows 10/11 він зазвичай уже встановлений.

Файли підписано **власним (самопідписаним) сертифікатом** автора. На іншому комп'ютері Windows покаже «невідомий видавець», і SmartScreen може попередити. Перевірити, що файл не змінено, можна за контрольною сумою з `SHA256SUMS.txt`.

### Як користуватися

1. Створіть сервер у грі хоча б один раз або запустіть виділений сервер, щоб з'явилися файли `Server\<назва>.ini`.
2. Запустіть `PzServerConfig.exe`. Типовий профіль — `%USERPROFILE%\Zomboid`; кнопка «Змінити…» вибирає інший.
3. Виберіть сервер, змініть значення і натисніть **Зберегти** (Ctrl+S).
4. Зміни діють з наступного запуску сервера. Під час запуску сервер сам перезаписує ці файли.

Ключі командного рядка: `--profile <тека>`, `--server <назва>`, `--lang uk|en`, `--mcp`.

### MCP

```powershell
claude mcp add pz-server-config -- "C:\шлях\до\PzServerConfig.exe" --mcp --lang uk
```

Або в `claude_desktop_config.json` / `.mcp.json`:

```json
{ "mcpServers": { "pz-server-config": { "command": "C:\\шлях\\до\\PzServerConfig.exe", "args": ["--mcp", "--lang", "uk"] } } }
```

Інструменти:
- `list_servers`, `list_sections` — сервери й розділи;
- `get_options` — пошук і фільтри, зокрема «відрізняється від типового»;
- `get_option`, `set_options` — читання й зміна опцій; `set_options` перевіряє всі значення і не пише нічого, якщо бодай одне недійсне;
- `get_spawns` — регіони появи, доступні карти, професії, опція SpawnPoint;
- `set_spawn_regions` — список регіонів і їхній порядок;
- `set_spawn_points` — точки власного регіону (створює регіон і файл, якщо їх немає);
- `list_backups`, `restore_backup` — резервні копії.

Координати — це клітинки світу (x, y) і поверх z, ті самі числа, що показує карта гри.

### Як це влаштовано

- `src/PzCfg.Core` — схема опцій, читання й запис `.ini` і `SandboxVars.lua`, перевірка значень, резервні копії, тексти гри й модів, регіони й точки появи (`Spawns.cs`; файли Lua виконуються в пісочниці MoonSharp без доступу до файлів і системи).
- Підкладка карти — `media/maps/<карта>/spawnSelectImagePyramid.zip` з вашої гри (або карти-мода з `Map=`); у програму вона не входить.
- `src/PzCfg.App` — вікно (WPF + WebView2, інтерфейс у `ui/`) і MCP-режим (`McpMode.cs`).
- `schema/42.23.0.json` — лише факти про опції: назви, типи, межі, типові значення, групи меню. Тексти гри сюди не входять: програма читає їх з вашої копії гри під час роботи.
- `tools/gen_schema.py` створює схему для нової версії гри. Він читає декомпільовані класи `ServerOptions` і `SandboxOptions` (декомпілюйте самі, наприклад Vineflower), таблицю меню `ServerSettingsScreen.lua` і `javap`. Декомпільований код до репозиторію не входить.

### Збирання

```powershell
dotnet test --project tests/PzCfg.Tests
pwsh build/build.ps1            # dist\PzServerConfig.exe і dist\PzServerConfig-selfcontained.exe, підписані
```

Потрібен .NET SDK 10. Для підпису потрібен сертифікат підпису коду в `Cert:\CurrentUser\My`; без нього файли просто лишаються непідписаними.

### Ліцензії

Код — [MIT](LICENSE). Залежності:
- Microsoft.Web.WebView2 — ліцензія Microsoft, дозволяє поширення;
- ModelContextProtocol — Apache-2.0;
- MoonSharp — BSD-3-Clause (текст ліцензії в [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md));
- Microsoft.Extensions.* — MIT.

Це неофіційна програма; вона не пов'язана з The Indie Stone. Project Zomboid — торгова марка The Indie Stone.

---

## English

A Windows app for setting up a **Project Zomboid (Build 42)** server. It edits `<profile>\Server\<name>.ini` and `<name>_SandboxVars.lua`. These are the same files used by a server started from the game (Host → Create server) and by the dedicated server.

- All **145 server options** and **269 sandbox options** of game 42.23 are grouped as in the game menu. Options the game menu does not show (**43 server, 12 sandbox**) have sections of their own.
- **Ukrainian and English** interface. Option names and descriptions come from your game install and enabled mods; where those have none, the app uses its own texts.
- **Values are checked the way the game checks them**: type, range, number of choices, length. The game silently swaps an invalid value for the default; the app shows such a value before you save.
- **A backup is made before every save** in `<profile>\pzcfg-backups\<server>\…`, and the app can restore it.
- **Only the value text changes.** Comments, line order and unknown keys stay as they were.
- Search by name, key or description; a "changed only" filter; reset to default.
- **Spawn map**: the game's world map with the spawn points of every region (`<name>_spawnregions.lua`). Map regions can be added, removed and reordered; in an own region (`<name>_spawnpoints.lua`) points are placed by clicking and dragged with the mouse, per profession. Files are checked like the game checks them (at least one "unemployed" point).
- **An MCP server in the same `.exe`** (`--mcp`): Claude or another AI client can read and change settings and spawn points with the same checks and backups (`get_spawns`, `set_spawn_regions`, `set_spawn_points`).
- Dark and light themes (or follow the system).

Screenshots are in the Ukrainian section above (the map picture there is the game's own, © The Indie Stone; the app reads it from your install and does not ship it).

Downloads: `PzServerConfig.exe` (≈ 5 MB) needs the .NET 10 Desktop Runtime; `PzServerConfig-selfcontained.exe` (≈ 60 MB) needs nothing. Both need the WebView2 Runtime, which Windows 10/11 usually already has. The files are signed with the author's **self-signed** certificate, so other PCs show "unknown publisher"; check them against `SHA256SUMS.txt`.

Command line: `--profile <dir>`, `--server <name>`, `--lang uk|en`, `--mcp`. MCP setup and build steps are in the Ukrainian section above; the commands are the same.

Code under the [MIT](LICENSE) licence. This is an unofficial tool, not affiliated with The Indie Stone.
