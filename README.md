# PZ Server Studio

**Українська** · [English](#english)

Програма для Windows, яка збирає в одному вікні все для сервера **Project Zomboid (Build 42)**: налаштування сервера й світу, моди, гравців і ролі, запуск і керування, а ще **редактор світу** (підвали, бункери, зміни карти). Вона працює з сервером, запущеним із гри («Хост» → «Створити сервер»), з виділеним сервером і з одиночною грою. Змінює ті самі файли, що й гра: `<профіль>\Server\<назва>.ini`, `<назва>_SandboxVars.lua`, регіони появи, базу гравців.

> Раніше програма називалася **PZ Server Config**, а репозиторій — `pz-server-config`. Старі посилання ведуть сюди, а версія 0.9.0 сама знаходить оновлення. Файл програми й далі називається `PzServerConfig.exe`, а налаштування лежать там само (`%LOCALAPPDATA%\PzServerConfig`).

### Налаштування сервера

- Усі **145 опцій сервера** і **269 опцій пісочниці** гри 42.23 зібрано в групи, як у меню гри. Окремо показано опції, яких меню гри не показує: **43 опції сервера і 12 опцій пісочниці**.
- Інтерфейс **українською та англійською**. Назви й описи опцій програма бере з вашої гри та ввімкнених модів, а де їх немає — з власного перекладу.
- **Значення перевіряються так само, як їх перевіряє гра**: тип, межі, кількість варіантів, довжина. Гра без попередження замінює недійсне значення типовим, а програма показує таке значення ще до збереження.
- **Перед кожним збереженням робиться резервна копія**: `<профіль>\pzcfg-backups\<сервер>\…`. Копію можна відновити з програми.
- **Змінюється лише текст значення.** Коментарі, порядок рядків і невідомі ключі лишаються як були.
- Пошук за назвою, ключем або описом; фільтр «лише змінені»; скидання до типового значення.
- **Налаштування модів**: параметри, які моди додають через `media\sandbox-options.txt`, з'являються окремими сторінками в розділі «Налаштування модів» (з назвами й описами з перекладу мода) і перевіряються так само, як параметри гри. Програма читає файл мода так само, як гра, тож показує саме ті параметри, які буде на сервері.
- **Простий і розширений режими**: у простому заблоковані параметри, що можуть зламати запуск сервера чи вхід гравців (порти, мапа, ідентифікатор світу, античит тощо); розширений відкриває все.
- **Набори налаштувань світу**: кнопка «Набори…». Набори гри («Апокаліпсис», «Шість місяців потому» та інші) і свої (`<профіль>\Sandbox Presets\*.cfg`) застосовуються так само, як у грі: спершу все типове, потім значення набору. Зміни з'являються серед незбережених, тож їх можна переглянути перед записом. Теперішні налаштування світу можна зберегти як свій набір: гра покаже його в «Новій грі» і в налаштуваннях сервера. Працює і для сервера, і для одиночної гри.
  - **Випробування гри** («Бункер», «Зима близько», «28 хвилин потому» та інші) там само: їхні налаштування світу, а кнопка «Точка появи» робить точку появи випробування єдиною на сервері. Подій сценарію (ключ і генератор у бункері, холод, хвилі) на сервері не буде, бо гра виконує їх лише в одиночній грі.
  - Типові значення світу такі ж, як у грі: значення набору «Апокаліпсис» (гра вантажить його як типовий), а для налаштувань, яких у ньому немає, числа з коду гри.
- **Сервери профілю**: кнопка «Сервери…» поруч зі списком серверів. Новий сервер з типовими налаштуваннями гри й регіонами появи всіх її карт (як «Хост → Керувати налаштуваннями → Створити» в грі), копія під іншою назвою (за бажанням разом зі світом і гравцями), перейменування разом зі світом, гравцями й резервними копіями, видалення без стирання: файли переносяться в `pzcfg-backups\_deleted`. Програма показує ті самі сервери, що й гра на екрані «Хост», і не дає назв, яких гра не покаже (з `. ; : "` чи `_zombies`).
- **Одиночна гра**: перемикач «Сервер / Одиночна гра» вгорі. В одиночній грі програма сама знаходить збереження профілю (`Saves\<режим>\<назва>`, найсвіжіше першим) і змінює налаштування світу вибраного збереження у файлі `map_sand.bin`. Гра читає їх, коли наступного разу завантажує це збереження. Перед записом робиться резервна копія (`pzcfg-backups\_saves\…`). Поки гра відкрита, програма не записує: гра перезаписує цей файл під час кожного збереження. Початкові дата й час та інше, що гра бере лише під час створення світу, у вже розпочатій грі нічого не змінять.
- **Внутрішній сервер («Хост» у грі)** використовує ті самі файли профілю, тож усе налаштоване тут діє і для нього.

### Світ і карта

- **Світ: підвали, бункери й зміни карти.** Вкладка «Світ» — це [редактор світу](https://github.com/RiasJ1Dar/pz-world-editor), вбудований у програму: його exe лежить усередині `.exe` конфігуратора, розпаковується в `%LOCALAPPDATA%\PzServerConfig\WorldEditor\<версія>` і працює, лише поки відкрите вікно. Проєкти, зібрані моди й інструменти редактор тримає у своїй робочій теці. Це тека окремо встановленого редактора, якщо його знайдено, інакше `%USERPROFILE%\PZWorldEditor`. Іншу теку можна вибрати кнопкою «Тека проєктів…» у смузі під редактором; якщо вказати саму теку `mods`, береться тека над нею. Кнопка «Поставити на сервер» у редакторі збирає мод, копіює його в `<профіль>\mods\<тека>` (стару копію відкладає в `pzcfg-backups\_mods`) і вмикає в `Mods=`, а власну карту мода — у `Map=` перед Muldraugh, KY. Смуга під редактором показує, що вже стоїть на сервері, і має кнопки «Зробити копію світу» й «Створити новий світ». Біля мода з бункером є кнопка «Поява тут»: нові персонажі з'являтимуться в бункері. Точку дає редактор (`42\worlded-spawns.json` у зібраному моді): вільний квадрат у найбільшій кімнаті бункера. Для мода, зібраного раніше, це верхня зупинка ліфта під землею, а без ліфта — верх сходів. Теперішні області появи замінюються однією, а старий файл іде в резервні копії. Гра розставляє підвали лише під час створення світу, а старий світ не видаляється, а переноситься в `<профіль>\pzcfg-backups\_worlds`. **Ліфт у бункерах** — окремий необов'язковий мод **Bunker Lift** ([Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3857720053), id `BunkerLift`): у бункерах, глибших за один поверх, гравці їздять ліфтом (правий клік біля сходів чи всередині → «Ліфт бункера»), без нього спускаються сходами. Для мода з ліфтами програма разом з ним додає й Bunker Lift з `WorkshopItems=3857720053`, тож сервер сам завантажить його зі Steam Workshop.
- **Карта появи**: карта світу з гри з точками появи всіх регіонів (`<назва>_spawnregions.lua`). Регіони карт можна вмикати, вимикати й переставляти. У власному регіоні (`<назва>_spawnpoints.lua`) точки ставляться кліком і перетягуються мишею, окремо для кожної професії. Програма перевіряє файли так само, як гра: потрібна хоча б одна точка «unemployed».
  - **Детальна карта**: коли наблизити, програма малює будинки, дороги, воду й дерева з файлів карти сервера, і з карт модів теж. Будинки можна розфарбувати за призначенням (житло, магазини, поліція, медицина…) з легендою, а регіони появи підписано.
  - **Ізометрія**: ділянка навколо вибраної точки, як її малює гра, з точками появи. Спрайти програма бере з текстур установленої гри й модів, нічого з гри в програмі немає.
- **Копії світу** (у «Резервних копіях» і в смузі під редактором): кнопка «Зробити копію світу» і список збережених копій: свої (`pzcfg-backups\_worlds`) і ті, що гра робить сама (`backups\startup`, `period`, `version` профілю, коли ввімкнено резервні копії в налаштуваннях сервера). «Відновити» повертає лише світ: облікові записи гравців і налаштування лишаються як є. Перед відновленням теперішній світ відкладається, тож нічого не губиться. Сервер має бути зупинений.
  - **Місце на диску**: «Резервні копії» показують, скільки займають копії програми (налаштування, світи, старі копії модів, видалені сервери). Копій налаштувань лишається 100 найновіших на сервер, старих копій кожного мода — 3. Копію світу, зроблену програмою, можна видалити кнопкою ✕: вона йде в Кошик Windows. Видалені сервери теж можна відправити в Кошик однією кнопкою.

### Моди, гравці й запуск

- **Моди сервера**: список усіх встановлених модів (Workshop і локальні), кнопка «Мої активні моди з гри» (бере моди, увімкнені в головному меню гри) і порядок завантаження. Програма заповнює `Mods=`, `WorkshopItems=` і `Map=` так само, як екран сервера в грі: ставить потрібні моди (`require=`) перед тими, кому вони потрібні, додає карти модів перед Muldraugh, KY і їхні регіони появи. Вона перевіряє, чи гра завантажить мод (версія гри, несумісні моди, моди для Build 41). Локальні моди, яких немає у профілі сервера, копіює в його теку `mods`.
- **Запуск окремого виділеного сервера**: перед стартом steamcmd (офіційна програма Valve, вхід анонімний) завантажує нові версії модів з `WorkshopItems=` у папку сервера. Потім сервер запускається у власному вікні з вашим профілем і назвою сервера. Програма записує скрипт `<профіль>\pzcfg-launch\<сервер>.bat`, який робить те саме й без неї. Режим без Steam теж є: тоді моди ще й копіюються в теку `mods` профілю. Сервер, створений у грі через «Хост», цього не потребує: його моди оновлює Steam.
- **Перезапуск за розкладом** (вкладка «Запуск», за замовчуванням вимкнено): години на кшталт 06:00, 18:00 і хвилини попередження. Лише для окремого сервера, запущеного кнопкою «Запустити» або його скриптом. У гри такого немає, тож стартовий скрипт ходить по колу, а поруч із сервером працює помічник програми. О заданій годині він через RCON попереджає гравців, зберігає світ і зупиняє сервер, а скрипт запускає його знову, спершу оновивши моди. Сервер, закритий вручну, знову не запускається. Сервер, запущений з гри через «Хост», так не перезапускається, та й не потребує цього: він працює, лише поки ви граєте.
- **Гравці й ролі** (база сервера `db\<сервер>.db`): облікові записи з паролем (так само, як їх зберігає гра), ролі з правами (права згруповані, мають зрозумілі назви й опис при наведенні), типові ролі, бани за іменем, Steam ID та IP. Вбудовані ролі гра щоразу відновлює зі свого коду, тож «Змінити» для admin, moderator, gm, observer чи priority створює вашу версію ролі на тому ж рівні й переводить на неї гравців і типові ролі. Технічні banned і user можна лише копіювати. Змінювати можна, лише коли сервер зупинений, і перед кожною зміною робиться копія бази.
- **Як друзям підключитися** (кнопка у «Гравцях»): програма перевіряє цей ПК і роутер, без сторонніх сервісів. Брандмауер Windows (чи є правило для UDP-портів сервера `DefaultPort` і `UDPPort`), переадресацію портів на роутері через UPnP і адресу роутера в інтернеті. Показує адресу для друзів, а якщо провайдер дає одну адресу на багатьох (CGNAT) чи перед роутером стоїть ще один, пояснює, що робити. Правило брандмауера (Windows попросить права адміністратора) і переадресацію на роутері можна додати кнопкою, програма питає перед кожною зміною.
- **Керування запущеним сервером (RCON)**: хто зараз грає, повідомлення всім гравцям, вигнати гравця, зберегти світ, правильно зупинити сервер, а в розширеному режимі — будь-яка команда адміністратора. Працює для окремого сервера й для «Хоста». Кнопка «Увімкнути RCON» сама задає пароль у налаштуваннях сервера.

### Програма

- **Оновлення програми**: під час запуску (раз на добу) програма питає GitHub про новий реліз і показує смугу «Є нова версія». «Оновити» завантажує exe того самого виду (звичайний чи з вбудованим .NET), звіряє його з `SHA256SUMS.txt` релізу, ставить на місце цього й перезапускає програму. Старий файл лишається поруч як `.old` і зникає під час наступного запуску. На GitHub надсилається лише назва й версія програми. Перевірку можна вимкнути або зробити вручну в діалозі MCP.
- **MCP-сервер у тому самому `.exe`**: Claude чи інший ШІ-клієнт може читати й змінювати налаштування, моди та точки появи з тими самими перевірками й резервними копіями.
- Темна й світла тема (або як у системі).

### Знімки екрана

| Налаштування | Карта появи |
|---|---|
| ![Налаштування сервера](docs/screenshots/settings.png) | ![Карта з точками появи всіх регіонів](docs/screenshots/spawn-map.png) |
| **Власний регіон: точки кліком і перетягуванням** | **Світла тема** |
| ![Редактор власного регіону](docs/screenshots/spawn-editor.png) | ![Світла тема](docs/screenshots/light-theme.png) |
| **Моди: свої активні моди з гри на сервер** | **Запуск окремого сервера з оновленням модів** |
| ![Моди сервера](docs/screenshots/mods.png) | ![Запуск окремого сервера](docs/screenshots/launch.png) |
| **Детальна карта: будинки за призначенням** | **Ізометрія місця появи** |
| ![Детальна карта з легендою](docs/screenshots/detail-map.png) | ![Ізометрія ділянки з точками появи](docs/screenshots/iso-view.png) |
| **Світ: моди з редактора світу на сервер** | **Одиночна гра: налаштування збереження** |
| ![Вкладка «Світ»](docs/screenshots/world.png) | ![Одиночна гра](docs/screenshots/single-player.png) |

Підкладка карти, файли карти й спрайти ізометрії на знімках — з гри Project Zomboid (© The Indie Stone); програма бере їх з вашої встановленої гри і з собою не поширює.

### Завантаження

У [Releases](../../releases) є два файли:

| Файл | Розмір | Що потрібно |
|---|---|---|
| `PzServerConfig.exe` | ≈ 38 МБ (з них 30 МБ — вбудований редактор світу) | [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) |
| `PzServerConfig-selfcontained.exe` | ≈ 92 МБ | нічого: .NET уже всередині |

Обом файлам потрібен Microsoft Edge WebView2 Runtime. У Windows 10/11 він зазвичай уже встановлений.

Файли підписано **власним (самопідписаним) сертифікатом** автора. На іншому комп'ютері Windows покаже «невідомий видавець», і SmartScreen може попередити. Перевірити, що файл не змінено, можна за контрольною сумою з `SHA256SUMS.txt`.

### Як користуватися

1. Створіть сервер у грі хоча б один раз або запустіть виділений сервер, щоб з'явилися файли `Server\<назва>.ini`.
2. Запустіть `PzServerConfig.exe`. Типовий профіль — `%USERPROFILE%\Zomboid`; кнопка «Змінити…» вибирає інший.
3. Виберіть сервер, змініть значення і натисніть **Зберегти** (Ctrl+S).
4. Зміни діють з наступного запуску сервера. Під час запуску сервер сам перезаписує ці файли.

Ключі командного рядка: `--profile <тека>`, `--server <назва>`, `--lang uk|en`, `--mcp`. Для окремого сервера: `--install <тека сервера>` і `--steamcmd <steamcmd.exe>` (у MCP це типові значення для `update_workshop_mods` і `start_server`).

### MCP

```powershell
claude mcp add pz-server-studio -- "C:\шлях\до\PzServerConfig.exe" --mcp --lang uk
```

Або в `claude_desktop_config.json` / `.mcp.json`:

```json
{ "mcpServers": { "pz-server-studio": { "command": "C:\\шлях\\до\\PzServerConfig.exe", "args": ["--mcp", "--lang", "uk"] } } }
```

Інструменти:
- `list_servers`, `list_sections` — сервери й розділи;
- `get_options` — пошук і фільтри, зокрема «відрізняється від типового»;
- `get_option`, `set_options` — читання й зміна опцій; `set_options` перевіряє всі значення і не пише нічого, якщо бодай одне недійсне;
- `list_mods`, `set_server_mods` — моди сервера: перегляд, перевірка, «мої активні моди з гри», додати чи прибрати мод (з `preview` — лише показати, що буде записано);
- `update_workshop_mods`, `start_server` — оновити моди Workshop через steamcmd і запустити окремий сервер;
- `get_spawns` — регіони появи, доступні карти, професії, опція SpawnPoint;
- `set_spawn_regions` — список регіонів і їхній порядок;
- `set_spawn_points` — точки власного регіону (створює регіон і файл, якщо їх немає);
- `set_restart_schedule`, `get_players`, `edit_player`, `ban` — гравці й бани; `save_role`, `delete_role`, `set_default_role` — ролі (`replaces` — своя версія вбудованої ролі, `after` — рівень);
- `enable_rcon`, `online_players`, `rcon` — запущений сервер через RCON: хто онлайн, повідомлення, кік, збереження, зупинка, будь-яка команда;
- `map_picture`, `place_view` — картинки світу сервера: карта згори (будинки за призначенням) та ізометрія, як у грі, з мітками й точками появи;
- `list_backups`, `restore_backup` — резервні копії.

Параметри модів (`media\sandbox-options.txt`) — звичайні опції: `list_sections` показує їхні сторінки з `kind: "mods"`.

Координати — це клітинки світу (x, y) і поверх z, ті самі числа, що показує карта гри.

### Як це влаштовано

- `src/PzCfg.Core` — схема опцій, читання й запис `.ini` і `SandboxVars.lua`, перевірка значень, резервні копії, тексти гри й модів, регіони й точки появи (`Spawns.cs`; файли Lua виконуються в пісочниці MoonSharp без доступу до файлів і системи).
- Підкладка карти — `media/maps/<карта>/spawnSelectImagePyramid.zip` з вашої гри (або карти-мода з `Map=`); у програму вона не входить.
- `src/PzCfg.App` — вікно (WPF + WebView2, інтерфейс у `ui/`) і MCP-режим (`McpMode.cs`).
- Редактор світу — окремий проєкт [pz-world-editor](https://github.com/RiasJ1Dar/pz-world-editor). Окремих релізів з exe у нього немає: exe виходить лише в релізах PZ Server Studio. `build/worlded.json` називає тег і коміт редактора та SHA-256 exe, зібраного з цього тегу (`build_exe\build.cmd`). `build/build.ps1 -WorldEditorExe <шлях>` звіряє контрольну суму й вкладає exe в програму. Як вони працюють разом (запуск з `--embedded`, обмін повідомленнями, кнопка «Поставити на сервер»), описано в його `docs/INTEGRATION.md`.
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

A Windows app that brings everything a **Project Zomboid (Build 42)** server needs into one window: server and world settings, mods, players and roles, starting and controlling the server, and a **world editor** (basements, bunkers, map changes). It works with a server started from the game (Host → Create server), with the dedicated server and with single player. It changes the same files the game uses: `<profile>\Server\<name>.ini`, `<name>_SandboxVars.lua`, spawn regions, the players database.

> The app used to be called **PZ Server Config**, and the repository `pz-server-config`. Old links lead here, and version 0.9.0 finds its updates by itself. The program file is still `PzServerConfig.exe`, and its settings stay where they were (`%LOCALAPPDATA%\PzServerConfig`).

### Server settings

- All **145 server options** and **269 sandbox options** of game 42.23 are grouped as in the game menu. Options the game menu does not show (**43 server, 12 sandbox**) have sections of their own.
- **Ukrainian and English** interface. Option names and descriptions come from your game install and enabled mods; where those have none, the app uses its own texts.
- **Values are checked the way the game checks them**: type, range, number of choices, length. The game silently swaps an invalid value for the default; the app shows such a value before you save.
- **A backup is made before every save** in `<profile>\pzcfg-backups\<server>\…`, and the app can restore it.
- **Only the value text changes.** Comments, line order and unknown keys stay as they were.
- Search by name, key or description; a "changed only" filter; reset to default.
- **Mod settings**: options that mods add in `media\sandbox-options.txt` show up as their own pages under "Mod settings" (with names and descriptions from the mod's translation) and are checked like the game's options. The app reads a mod's file the way the game does, so it shows exactly the options the server will have.
- **Simple and advanced modes**: the simple mode locks options that can break the server start or players joining (ports, map, world id, anticheat and so on); the advanced mode unlocks everything.
- **World option presets**: a "Presets…" button. The game's presets (Apocalypse, Six Months Later and the others) and your own (`<profile>\Sandbox Presets\*.cfg`) apply the way the game applies them: first everything at its default, then the preset's values. The changes appear among the unsaved ones, so you can look them over before writing. The current world options can be saved as your own preset, which the game lists in New game and in the server settings. Works for a server and for single player.
  - **The game's challenges** (The Bunker, Winter is Coming, 28 Minutes Later and the others) are there too: their world options, and a "Spawn point" button makes the challenge's spawn point the server's only one. Their scripted events (the key and generator in the bunker, the cold, the hordes) do not happen on a server: the game runs them in single player only.
  - The world option defaults are the game's: the values of the Apocalypse preset (the game loads it as its defaults), and the numbers in the game's code for options it lacks.
- **Servers of the profile**: a "Servers…" button next to the server list. A new server with the game's defaults and the spawn regions of all its maps (like Host > Manage settings > Create new in the game), a copy under another name (optionally with the world and the players), a rename that takes the world, the players and the backups along, and a delete that erases nothing: the files move to `pzcfg-backups\_deleted`. The app lists the same servers as the game's Host screen and refuses names the game would not list (with `. ; : "` or `_zombies`).
- **Single player**: a "Server / Single player" switch at the top. In single player the app finds the profile's saves itself (`Saves\<mode>\<name>`, the latest first) and changes the chosen save's world settings in its `map_sand.bin`; the game reads them the next time it loads that save. A backup is made first (`pzcfg-backups\_saves\…`). While the game is open the app does not write, because the game rewrites that file every time it saves. The start date and time and anything else the game only uses when it creates the world change nothing in a game already started.
- **The built-in server (the game's Host button)** uses the same profile files, so everything set up here applies to it too.

### World and map

- **World: basements, bunkers and map changes.** The World tab is the [world editor](https://github.com/RiasJ1Dar/pz-world-editor) built into the app: its exe sits inside the configurator's `.exe`, is unpacked to `%LOCALAPPDATA%\PzServerConfig\WorldEditor\<version>` and runs only while the window is open. The editor keeps its projects, built mods and tools in its work folder. That is the folder of a separately installed editor when one is found, otherwise `%USERPROFILE%\PZWorldEditor`. Another folder can be chosen with the "Project folder…" button in the bar under the editor; choosing the `mods` folder itself means the folder above it. Its "Put on the server" button builds the mod, copies it to `<profile>\mods\<folder>` (the old copy goes to `pzcfg-backups\_mods`) and turns it on in `Mods=`, with the mod's own map in `Map=` before Muldraugh, KY. A bar under the editor shows what is already on the server and has "Copy the world" and "Make a new world" buttons. A mod with a bunker has a "Start here" button: new characters start in the bunker, on a free square in the bunker's biggest room, which the editor writes to `42\worlded-spawns.json` in the built mod (for a mod built before that: the lift's top stop underground, or the top of the stairs without a lift). The current spawn regions are replaced by one; the old file goes to backups. The game places basements only when it creates a world; the old world is not deleted but moved to `<profile>\pzcfg-backups\_worlds`. **Bunker lifts** are a separate, optional mod, **Bunker Lift** ([Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3857720053), id `BunkerLift`): in bunkers deeper than one floor players ride a lift (right-click by the stairs or inside → "Bunker lift"); without it they take the stairs. For a mod with lifts the app adds Bunker Lift with `WorkshopItems=3857720053` too, so the server downloads it from the Steam Workshop.
- **Spawn map**: the game's world map with the spawn points of every region (`<name>_spawnregions.lua`). Map regions can be added, removed and reordered; in an own region (`<name>_spawnpoints.lua`) points are placed by clicking and dragged with the mouse, per profession. Files are checked like the game checks them (at least one "unemployed" point).
  - **Detailed map**: zoomed in, the program draws buildings, roads, water and trees from the server's map files, mod maps included; buildings can be coloured by purpose (homes, shops, police, medical…) with a legend, and spawn regions are labelled.
  - **Isometric view**: the area around a point as the game draws it, with spawn points. Sprites come from the installed game's and mods' textures; the program ships nothing from the game.
- **World copies** (in Backups and in the bar under the editor): a "Copy the world" button and a list of saved copies: this app's (`pzcfg-backups\_worlds`) and the game's own (the profile's `backups\startup`, `period`, `version`, when backups are on in the server settings). "Restore" brings back only the world: the players' accounts and the settings stay as they are. The world in place is put aside first, so nothing is lost. The server must be stopped.
  - **Disk space**: Backups shows how much room this app's copies take (settings, worlds, old mod copies, deleted servers). The 100 newest settings backups per server are kept, and the 3 newest copies of each mod. A world copy made by the app can be deleted with ✕: it goes to the Windows Recycle Bin. Deleted servers can be sent there with one button too.

### Mods, players and starting

- **Server mods**: every installed mod (Workshop and local), a "My active mods from the game" button (the mods enabled in the game main menu) and load order. The app fills `Mods=`, `WorkshopItems=` and `Map=` the way the game's server screen does: required mods (`require=`) go before the mods that need them, mod maps go before Muldraugh, KY with their spawn regions. It checks whether the game will load each mod (game version, incompatible mods, Build 41 mods) and copies local mods the server profile lacks into its `mods` folder.
- **Starting a separate dedicated server**: before the start, steamcmd (Valve's official tool, anonymous login) downloads new versions of the `WorkshopItems=` mods into the server folder; then the server starts in its own window with your profile and server name. The app writes `<profile>\pzcfg-launch\<server>.bat`, which does the same without the app. A no-Steam mode copies the mods into the profile's `mods` folder too. A server hosted from the game does not need this: Steam updates its mods.
- **Scheduled restarts** (Start tab, off by default): times such as 06:00, 18:00 and warning minutes. Only for a dedicated server started with the Start button or its script. The game has none of its own, so the start script runs in a loop and a helper of this app runs next to the server: at each time it warns the players over RCON, saves the world and stops the server, and the script starts it again, updating the mods first. A server closed by hand does not start again. A server hosted from the game is not restarted this way, and does not need it: it runs only while you play.
- **Players and roles** (the server database `db\<server>.db`): accounts with passwords (stored the way the game stores them), roles with capabilities (grouped, with readable names and a description on hover), default roles, bans by name, Steam ID and IP. The game restores built-in roles from its code on every start, so "Edit" on admin, moderator, gm, observer or priority makes your own version of the role at the same level and moves its players and defaults to it; the technical banned and user can only be copied. Changes are allowed only while the server is stopped, and the database is backed up first.
- **How friends connect** (a button on Players): the app checks this PC and the router, with no outside service. Windows Firewall (is there a rule for the server's UDP ports `DefaultPort` and `UDPPort`), port forwarding on the router over UPnP, and the router's internet address. It shows the address for friends, and explains what to do when the provider shares one address among many customers (CGNAT) or another router sits in front. The firewall rule (Windows asks for administrator rights) and the router forwarding can be added with a button; the app asks before each change.
- **Controlling a running server (RCON)**: who is online, a message to all players, kick a player, save the world, stop the server properly, and in the advanced mode any admin command. Works for a dedicated server and for Host. "Turn on RCON" sets the password in the server settings.

### The app

- **App updates**: at start (once a day) the app asks GitHub for a new release and shows a "new version" bar. "Update" downloads the exe of the same kind (plain or with .NET inside), checks it against the release's `SHA256SUMS.txt`, puts it in place of this one and restarts. The old file stays next to it as `.old` and goes at the next start. Only the app's name and version are sent to GitHub. The check can be turned off, or run by hand, in the MCP dialog.
- **An MCP server in the same `.exe`** (`--mcp`): Claude or another AI client can read and change settings, mods and spawn points with the same checks and backups (`list_mods`, `set_server_mods`, `update_workshop_mods`, `set_restart_schedule`, `start_server`, `get_spawns`, `set_spawn_regions`, `set_spawn_points`, `get_players`, `edit_player`, `ban`, `save_role`, `delete_role`, `set_default_role`, `enable_rcon`, `online_players`, `rcon`, `map_picture`, `place_view`).
- Dark and light themes (or follow the system).

Screenshots are in the Ukrainian section above (the map picture, map files and isometric sprites there are the game's own, © The Indie Stone; the app reads them from your install and does not ship them).

Downloads: `PzServerConfig.exe` (≈ 38 MB, 30 MB of it the built-in world editor) needs the .NET 10 Desktop Runtime; `PzServerConfig-selfcontained.exe` (≈ 92 MB) needs nothing. Both need the WebView2 Runtime, which Windows 10/11 usually already has. The files are signed with the author's **self-signed** certificate, so other PCs show "unknown publisher"; check them against `SHA256SUMS.txt`.

Command line: `--profile <dir>`, `--server <name>`, `--lang uk|en`, `--mcp`; for a separate dedicated server `--install <server dir>` and `--steamcmd <steamcmd.exe>` (defaults for `update_workshop_mods` and `start_server` in MCP). MCP setup and build steps are in the Ukrainian section above; the commands are the same.

The world editor is a separate project, [pz-world-editor](https://github.com/RiasJ1Dar/pz-world-editor). It has no releases with an exe of its own: the exe ships only in PZ Server Studio releases. `build/worlded.json` names the editor's tag and commit and the SHA-256 of the exe built from that tag (`build_exe\build.cmd`); `build/build.ps1 -WorldEditorExe <path>` checks the checksum and embeds the exe in the app. How the two work together (starting with `--embedded`, messages, the "Install on server" button) is described in its `docs/INTEGRATION.md`.

Code under the [MIT](LICENSE) licence. This is an unofficial tool, not affiliated with The Indie Stone.
