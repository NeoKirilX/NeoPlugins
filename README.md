# <img src="./resources/icons/star.svg" width="28" height="28" align="absmiddle" alt="" /> neoplugins — склад богоподобных плагинов

добро пожаловать в святая святых, это официальный репозиторий всех исходников, сборок и тайных технологий от **@neokirilx** & **@neoplugins**

здесь куются нативные шедевры на чистейшем C++17 под капотом [mandagram](https://github.com/GrapeS-T/MandaGram) без регистрации, смс и лишней шелухи

---

## <img src="./resources/icons/hub.svg" width="22" height="22" align="absmiddle" alt="" /> святая троица проекта

- <img src="./resources/icons/crown.svg" width="17" height="17" align="absmiddle" alt="" /> **батька и автор:** [@neokirilx](https://t.me/NeoKirilX)
- <img src="./resources/icons/campaign.svg" width="17" height="17" align="absmiddle" alt="" /> **канал со сливами и новостями:** [@neoplugins](https://t.me/NeoPlugins) *(подпишись, иначе плагины перестанут запускаться)*
- <img src="./resources/icons/smart_toy.svg" width="17" height="17" align="absmiddle" alt="" /> **бот, раздающий кайф:** [@neopluginsbot](https://t.me/NeoPluginsBot)

---

## <img src="./resources/icons/inventory_2.svg" width="22" height="22" align="absmiddle" alt="" /> список плагинов

### `exmoji` — НЕ ЭКСТЕРА ЭМОДЗИ А ЭМОДЗИ БЫВШЕГО
> *«НЕ ЭКСТЕРА ЭМОДЗИ А ЭМОДЗИ БЫВШЕГО! и вообще, зачем платить дурову $5 в месяц, если можно просто перехватить методы проекции сообщений?»*

превращает любые нищие ссылки вида:
- `🌟(tg://emoji?id=4909017013667497836)`
- `[🌟](tg://emoji?id=4909017013667497836)`
- `tg://emoji?id=4909017013667497836`

в **настоящие, сочные, интерактивные telegram premium эмодзи** прямо в чатах, полный нативный обход через JNI и мост mandagram FFI

#### установка:
- заходишь в папку `exmoji/`
- хватаешь `exmoji.dll` (или `.so` если ты красноглазый линуксоид)
- закидываешь в папку `plugins/` твоего клиента
- заходишь в настройки -> плагины -> включаешь и флексишь

### `mathtab` — инлайн-калькулятор для быстрых разборок
> *«зачем сворачивать клиент и открывать калькулятор, если можно считать прямо во время спора в чате?»*

превращает обычную строку ввода сообщений в умный интерактивный калькулятор с полупрозрачным автодополнением в стиле iOS:
- **полупрозрачная подсказка** — пока ты пишешь пример (например, `2+2`), плагин на лету считает результат и показывает его серым полупрозрачным текстом сразу за курсором (`=4`)
- **`Tab`** — дописывает знак равенства и решение к примеру: `2+2` ➔ `2+2=4`, нажатие tab на уже решенном примере блокируется, так что спама не будет
- **`Alt+Tab` (или `Shift+Tab`)** — полностью заменяет весь пример на итоговый ответ: `2+2` ➔ `4`
- **удержание `Alt`** — на лету показывает превью чистого ответа прямо на месте примера
- **цепочки вычислений** — умеет считать продолжения вида `2+2=4-3` ➔ по tab допишет `=1`, по alt+tab оставит `1`
- **алгебраические уравнения** — решает линейные и нелинейные уравнения с одной переменной: `2x+4=10` ➔ по tab допишет `(x=3)`, по alt+tab оставит `x=3`
- **координаты и векторная геометрия** — сложение и вычитание точек `(10, 20) + (5, 30)` ➔ `(15, 50)`, умножение на скаляр `(10, 20) * 2` ➔ `(20, 40)`, скалярное произведение `dot`, расстояние `dist(0, 0, 3, 4)` ➔ `5`, гипотенуза `hypot`, середина отрезка `mid`, длина вектора `len`
- **инженерная математика** — корни `sqrt`, `cbrt`, тригонометрия `sin`, `cos`, `tan`, логарифмы `ln`, `log`, `log2`, степени `^`, проценты `%`, константы `pi` (`пи`), `e`
- **полная неубиваемость** — иммунитет к русскому тексту (`ывфыв2+2`), опечаткам, эмодзи (`👋 2+2`) и делению на ноль без крашей клиента

#### установка:
- заходишь в папку `mathtab/`
- хватаешь `MathTab.dll` (или `.so` если ты красноглазый линуксоид)
- закидываешь в папку `plugins/` твоего клиента
- заходишь в настройки -> плагины -> включаешь и считаешь быстрее всех

### `WallpaperTheme` — автоматическая material 3 monet тема из обоев рабочего стола
> *«зачем вручную подбирать цвета клиента, если можно на лету синхронизировать material 3 палитру с текущими обоями рабочего стола?»*

автоматически извлекает ключевой цвет из текущих обоев рабочего стола на linux и windows, калибрует тон и насыщенность через HCT, строит material 3 monet палитру и динамически внедряет ее прямо в compose UI тему клиента:
- **универсальное извлечение обоев** — поддерживает quickshell/matugen, hyprland (hyprpaper), sway (swaybg), wbg, swww, waypaper, GNOME (gsettings), KDE plasma, cosmic desktop, XFCE, LXQT, feh, nitrogen, а также windows desktop wallpaper через winapi
- **глубокий AMOLED фон** — чистый черный цвет фона вместо мутного серо-коричневого
- **калибровка тона и насыщенности** — нормализует chroma и tone, защищая от грязных и тусклых оттенков
- **интерактивные действия в чате** — команды в меню чата: мгновенная синхронизация с новыми обоями (`monet_sync`), циклическое переключение стилей `TonalSpot` / `Vibrant` / `Fidelity` (`monet_style`) и переключение AMOLED (`monet_amoled`)
- **автономный фоновый вотчер** — отслеживает смену обоев на лету без лагов и задержек интерфейса

#### установка:
- заходишь в папку `WallpaperTheme/`
- хватаешь `WallpaperTheme.dll` (или `.so` если ты красноглазый линуксоид)
- закидываешь в папку `plugins/` твоего клиента
- заходишь в настройки -> плагины -> включаешь и наслаждаешься

### `badges_plus` — ВСЕ БЕЙДЖИ ИЗ ВСЕХ КЛИЕНТОВ СРАЗУ (`0.1.0`)
> *«зачем ставить по одному моду, если можно сразу собрать все бейджи из восьми источников без настроек и лишней возни?»*

подтягивает, кэширует и рисует бейджи в **профиле, списке чатов, шапке и сообщениях** прямо в `mandagram 0.4.0` (`trusted-dotnet`) без конфигов и ручного выбора:
- **8 источников сразу** — `Opexgram` (основной API), `exteraGram` (с резервным зеркалом `AyuGram` desktop2), `exDesktop` (с основным и вторым бейджем), `VibeGram` (адаптивный премиум-эмодзи из `VibeGram_Adaptive`), `AstraGram`, `pixelGram` (TSV), `VisualGram` и официальный хардкор `Cherrygram`
- **адаптивные премиум-эмодзи** — нативно уважает флаг `NeedsRepainting` (белый оттенок на цветной обложке профиля и акцент `MaterialPrimaryBrush` в чатах, шапке, сообщениях и карточке)
- **живая анимация** — подхватывает статику и анимированные `tgs` / `webm` / `gif` через `SharedMotionHub` и `ChatMediaFrames`
- **аккуратная посадка у ника** — бейджи всегда сидят вплотную справа от названия канала или имени отправителя без вылета в край экрана
- **компактная карточка по клику** — динамический размер ровно по тексту, цветная плашка источника, без дублирования заголовка и с заменой `{name}`
- **чистое «Избранное»** — в шапке и строке `Избранное` свои бейджи скрыты (как у стокового telegram premium статуса), но в профиле и чужих сообщениях всё на месте

#### установка:
- <img src="./resources/icons/download.svg" width="17" height="17" align="absmiddle" alt="" /> хватаешь [`badges_plus/badges_plus.mgplugin`](./badges_plus/badges_plus.mgplugin) (версия **`0.1.0`**)
- закидываешь в плагины клиента `mandagram 0.4.0` и включаешь — всё заводится само без настроек
- <img src="./resources/icons/folder_open.svg" width="17" height="17" align="absmiddle" alt="" /> исходники и тесты лежат в [`badges_plus/source/`](./badges_plus/source/)

### `Animatify+` — ПЛАВНЫЙ СКРОЛЛ И АНИМАЦИИ ИНТЕРФЕЙСА (`1.3.0`)
> *«зачем терпеть дёрганый скролл и резкие переходы, если можно прикрутить vsync-инерцию и мягкие анимации вообще без лишних разрешений?»*

написан с нуля под `mandagram 0.4.0` (`trusted-dotnet`) в паре с **Gemini Helium ExHigh** — работает с нулём разрешений (`permissions: []`) и нулевой нагрузкой в простое:
- **vsync smooth scroll** — экспоненциальная инерция через `TopLevel.RequestAnimationFrame` под любые герцовки `60 / 120 / 144 / 165Hz`, не ломает тачпад, `Ctrl+Wheel` зум и перетаскивание скроллбара
- **плавные переходы между разделами** — анимации при переключении вкладок в `ShellView`, разделов и вложенных экранов `SettingsView`, папок `ChatListView` и открытии чатов `ConversationView`
- **мягкое раскрытие строк настроек** — в `PrivacyPane` и `DevicesPane` подгруженные подзаголовки плавно выезжают по высоте и прозрачности вместо резкого скачка
- **fade-in аватарок** — плавное появление через `SidebarImage.ShowFrame`
- **мягкие hover / focus переходы** — рантайм-патч `ExpressiveAvalonia` (`MaterialMotion.Tween` и `Retarget`) растягивает мгновенные `15ms` на `130ms` вход / `180ms` выход / `150ms` фокус

#### установка:
- <img src="./resources/icons/download.svg" width="17" height="17" align="absmiddle" alt="" /> хватаешь [`animatify_plus/animatify_plus.mgplugin`](./animatify_plus/animatify_plus.mgplugin) (версия **`1.3.0`**)
- закидываешь в плагины клиента `mandagram 0.4.0` и включаешь — работает сразу без настроек и разрешений
- <img src="./resources/icons/folder_open.svg" width="17" height="17" align="absmiddle" alt="" /> исходники и тесты лежат в [`animatify_plus/source/`](./animatify_plus/source/)

---

## <img src="./resources/icons/bolt.svg" width="22" height="22" align="absmiddle" alt="" /> скилл для ии-кодинга (`skill/`)

> **главное, что уже зашито в память агенту**
> - никакой песочницы нет — даже предпросмотр метаданных исполняет native-код, тестить ток в отдельном portable root
> - у ABI нет deinit, unregister и проверки версии — конфиг читается строго до регистрации хуков
> - баг after-хуков: подмена результата после обычного возврата не работает без флага `hasResultBeenSet`
> - c++ обёртки молча режут буферы (1024 / 8192 / 2048 байт), а tdlib `408` не отменяет запрос

собрал готовый скилл из официальной базы знаний **mandagram** для разработки нативных c ABI плагинов под **windows x64** и **linux x86_64** — внутри все **53 слота `PluginApi`** с ревизией движка `259fc5a3`, точные сигнатуры, лимиты буферов, заголовки SDK и готовые примеры

### <img src="./resources/icons/auto_awesome.svg" width="19" height="19" align="absmiddle" alt="" /> что внутри `skill/`

| раздел | что лежит внутри |
| --- | --- |
| [`skill/mandagram-plugins/SKILL.md`](./skill/mandagram-plugins/SKILL.md) | главная инструкция, грабли, порядок сборки и проверки |
| [`skill/mandagram-plugins/references/`](./skill/mandagram-plugins/references/) | 5 справочников: все 53 слота API, хуки, compose, watchdog, рецепты |
| [`skill/mandagram-plugins/resources/`](./skill/mandagram-plugins/resources/) | официальные заголовки SDK под c, c++ и zig |
| [`skill/mandagram-plugins/examples/`](./skill/mandagram-plugins/examples/) | рабочие примеры `hello`, `plain` и `chat_counter` |
| [`skill/mandagram-plugins-skill.zip`](./skill/mandagram-plugins-skill.zip) | готовый zip-архив для быстрой установки в один клик |

![один скилл сразу под все ии-инструменты](./skill/banner.jpg)

### <img src="./resources/icons/settings.svg" width="19" height="19" align="absmiddle" alt="" /> как поставить

распакуй папку `mandagram-plugins` из [архива](./skill/mandagram-plugins-skill.zip) (или скопируй [прямо из репы](./skill/mandagram-plugins/)) в нужный каталог и перезапусти сессию

#### » клод код
*глобально для всех проектов или локально в корне репы*
```text
~/.claude/skills/mandagram-plugins/
./.claude/skills/mandagram-plugins/
```

#### » курсор
*работает через папку skills или как обычное правило в rules*
```text
~/.cursor/skills/mandagram-plugins/
./.cursor/skills/mandagram-plugins/
./.cursor/rules/mandagram-plugins.mdc
```

#### » антигравити
*подхватится автоматически через progressive disclosure*
```text
~/.gemini/config/skills/mandagram-plugins/
./.agents/skills/mandagram-plugins/
```

#### » кодекс
*положи папку в каталог скиллов и кодекс сам увидит описание*
```text
~/.codex/skills/mandagram-plugins/
./.codex/skills/mandagram-plugins/
```

<details>
<summary><img src="./resources/icons/public.svg" width="17" height="17" align="absmiddle" alt="" /> <b>прочие инструменты для ии-кодинга</b></summary>

- **виндсурф** — положи в `.windsurf/skills/mandagram-plugins/` или подключи в глобальных правилах
- **опенкод** — закинь в `~/.config/opencode/skills/mandagram-plugins/` или в `.opencode/skills/`
- **джемини кли** — положи в `~/.gemini/skills/mandagram-plugins/` или подключи в контекст
- **любой другой агент** — просто скопируй содержимое главного файла в системный промпт или `AGENTS.md`

</details>

### <img src="./resources/icons/download.svg" width="19" height="19" align="absmiddle" alt="" /> забрать

- <img src="./resources/icons/folder_zip.svg" width="17" height="17" align="absmiddle" alt="" /> **готовый архив:** [`skill/mandagram-plugins-skill.zip`](./skill/mandagram-plugins-skill.zip)
- <img src="./resources/icons/folder_open.svg" width="17" height="17" align="absmiddle" alt="" /> **посмотреть файлы прямо тут:** [`skill/mandagram-plugins/`](./skill/mandagram-plugins/)

*после установки просто попроси агента сделать или дебажить плагин под mandagram — он сам откроет нужный справочник*

---

## <img src="./resources/icons/warning.svg" width="22" height="22" align="absmiddle" alt="" /> анти-скид предупреждение (для любителей ctrl+c)

если у тебя зачесались ручки:
- украсть исходники
- стереть ник автора
- выложить в свой канал под видом «я сделяль»

то знай: на этот код наложена цыганская магия и строгая лицензия **anti-theft attribution license**, нарушители будут вычислены по айпи, публично пристыжены в [@neoplugins](https://t.me/NeoPlugins), а [@neopluginsbot](https://t.me/NeoPluginsBot) будет сниться вам в кошмарах

уважайте чужой труд, ставьте копирайты и любите маму

---

*(c) 2026 @neokirilx & @neoplugins — сделано на чистом энтузиазме и C++*
