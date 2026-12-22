# SystemControlPanel — ИИ-ассистент рабочего стола / Desktop AI Assistant

![Version](https://img.shields.io/badge/version-1.0.5-blue)
![Platform](https://img.shields.io/badge/platform-Windows%2011%20x64-0078D6)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)
![Language](https://img.shields.io/badge/language-C%23%2014-178600)
![Tests](https://img.shields.io/badge/tests-74%20passed-brightgreen)

**[RU](#-описание) | [EN](#-overview)**

---

## 🇷🇺 Описание

Настольное приложение для Windows: по команде пользователя прикрепляет **скриншот экрана** и/или **распознаёт звук** (системный звук и микрофон), отправляет данные в **DeepSeek API** и показывает ответ в плавающей панели.

Реализация выполнена по техническому заданию «ИИ-ассистент рабочего стола» версии 1.0 (файл ТЗ хранится отдельно от репозитория).

**Стек:** C# 14, .NET 10, WPF, NAudio, SQLite + DPAPI, Serilog, Markdig, xUnit.

---

## ✨ Возможности

### Чат с ИИ
- DeepSeek API: `deepseek-flash` (по умолчанию), `deepseek-v4-pro` (альтернатива).
- Потоковый вывод ответа, остановка генерации, повтор последнего запроса.
- Режим размышления (thinking) и отображение расхода токенов.
- Markdown-ответы с блоками кода и кнопкой копирования.
- Шаблоны запросов: 6 встроенных + пользовательские (создание, редактирование, удаление).

### Vision — вопрос по экрану
- Скриншот прикрепляется к вопросу (PNG, data URL base64) и отправляется в модель.
- Режимы захвата: активный монитор, основной монитор, выбранный монитор, активное окно, **прямоугольная область** (интерактивное выделение мышью, `Esc` — отмена).
- Мультимониторность, Per-Monitor DPI V2, превью-миниатюра, ограничение длинной стороны кадра.
- Горячая клавиша скриншота **сразу отправляет** кадр в модель; кнопка «Скриншот» на панели только прикрепляет кадр к вопросу — можно дописать текст и отправить.

### Захват звука и транскрибация
- Источники: системный звук (WASAPI loopback), микрофон или оба сразу — по умолчанию захватываются **оба**.
- Потоковая сегментация по паузам (VAD, ~1 с тишины) и по максимальной длине (10–110 с, по умолчанию 45 с).
- WAV 16-bit PCM, 16 кГц, моно; распознавание через DeepSeek ASR.
- Не более двух распознаваний одновременно с сохранением порядка выдачи; до трёх попыток восстановления при отключении устройства.
- **«Автоответ»** включён по умолчанию: каждый распознанный фрагмент сразу уходит в модель как запрос. Русская, английская и смешанная речь понимаются в одном запросе.

### Интерфейс
- Плавающая панель: поверх окон, перетаскивание, изменение размера, запоминание геометрии.
- Тёмная тема: графитовые панели, приглушённый синий акцент, тёмные Markdown-элементы.
- **Ползунок видимости окна** (20–100 %) прямо в заголовке панели: настоящее alpha-смешивание (layered-окно WPF), сквозь панель видно рабочий стол. Значение сохраняется между запусками.
- Размер шрифта 9–24 pt.
- Иконка в трее с меню «Показать/Скрыть», «Настройки», «Выход» — отключаема в настройках.

### История и приватность
- Локальная SQLite-история диалогов; тексты, заголовки, ошибки и миниатюры **шифруются через DPAPI**.
- Срок хранения: 1 / 7 / 30 / 90 дней или бессрочно; окно истории с открытием, удалением и очисткой.
- **Сырые кадры и аудио не сохраняются.**

### Настройки и прочее
- API-ключ хранится в **Windows Credential Manager** — не в файлах и не в логах.
- JSON-настройки, глобальные горячие клавиши, выбор аудиоустройств и мониторов, параметры VAD, системный промпт, язык ответа.
- Логи: Serilog с ротацией — **без** текстов сообщений, ключей, аудио и изображений.

---

## 🔒 Границы безопасности — что намеренно НЕ внедрено

Эти пункты — не недоделка: они сознательно отсутствуют в продукте и продублированы в коде, интерфейсе и документации, чтобы их нельзя было принять за забытую функцию.

| Что | Статус | Подробности |
|---|---|---|
| Защита от захвата экрана (исключение окна из демонстрации/записи) | ❌ НЕ внедрено | `SetWindowDisplayAffinity`, `WDA_EXCLUDEFROMCAPTURE` и аналоги не вызываются. Окно ассистента видно при демонстрации и записи экрана. |
| Сокрытие из диспетчера задач | ❌ НЕ внедрено | Процесс всегда виден в диспетчере задач. Нет драйверов, повышения привилегий, внедрения в чужие процессы и маскировки под системный процесс. |
| Обход прокторинга, скрытые режимы, кейлоггер | ❌ НЕ внедрено | Нет скрытых режимов, перехвата ввода, скрытого автозапуска и обхода экзаменационного/иного контроля. |
| Иконка в трее | ✅ обычная опция | Иконка уведомлений с меню; отключается в настройках. Процесс остаётся видимым. |

**Где зафиксировано:** `SystemControlPanel.Domain/Security/SecurityBoundaries.cs`, комментарии в `Views/MainWindow.xaml.cs`, `Infrastructure/Capture/Win32ScreenCapture.cs`, вкладка «Настройки → О программе», `docs/ARCHITECTURE.md`, `docs/adr/0003-security-boundaries.md`, `docs/TZ_IMPLEMENTATION_MATRIX.md`.

Приложение работает **открыто**: пользователь видит, когда идёт захват экрана или прослушивание, какие данные отправляются провайдеру, и сам инициирует каждое действие.

---

## 📦 Требования

- **Windows 11 x64** — основная платформа; Windows 10 22H2 x64 — без гарантий.
- Для сборки: **.NET SDK 10** или новее (проверено на SDK 11.0.101, целевая платформа `net10.0-windows`).
- Для запуска опубликованной self-contained сборки установленный .NET не требуется.
- Аккаунт DeepSeek и API-ключ: https://platform.deepseek.com/api_keys

---

## 🚀 Быстрый старт

```powershell
git clone https://github.com/LogicStackDev/AI-Assistant.git
cd AI-Assistant

dotnet build SystemControlPanel.slnx -c Release
dotnet run --project SystemControlPanel\SystemControlPanel.csproj -c Release
```

Или запустить собранный файл:

```powershell
.\SystemControlPanel\bin\Release\net10.0-windows\SystemControlPanel.exe
```

При первом запуске откроется мастер: вставьте API-ключ DeepSeek и нажмите «Проверить и начать» (ключ сохраняется в Windows Credential Manager). Кнопка «Позже» позволяет настроить ключ позже через «Настройки → Провайдер и модель».

---

## ⌨️ Горячие клавиши по умолчанию

| Действие | Сочетание |
|---|---|
| Прикрепить скриншот | `Ctrl+Shift+Alt+1` |
| Включить / остановить прослушивание | `Ctrl+Shift+Alt+2` |
| Показать / скрыть панель | `Ctrl+Shift+Alt+3` |
| Прокрутить чат вверх | `Ctrl+Alt+Up` |
| Прокрутить чат вниз | `Ctrl+Alt+Down` |

> **Примечание.** В ТЗ v1.0 значениями по умолчанию указаны `Ctrl+Alt+1/2/3`. На целевой машине во время разработки эти сочетания уже были заняты другим ПО (`RegisterHotKey` возвращал ошибку 1409), поэтому дефолты изменены на свободные `Ctrl+Shift+Alt+1/2/3`. Все сочетания переназначаются в «Настройки → Горячие клавиши»; при конфликте приложение показывает понятное сообщение.

---

## 📖 Как пользоваться

- **Вопрос по экрану.** `Ctrl+Shift+Alt+1` — приложение сразу захватит экран и отправит кадр в модель. Если в поле ввода набран текст или выбран шаблон, они войдут в запрос; без текста отправится «Проанализируй изображение на скриншоте и ответь по существу». В режиме «Область» сначала выделите область мышью (`Esc` — отмена). Кнопка «Скриншот» на панели только прикрепляет кадр к полю ввода — допишите вопрос и нажмите `Enter` (`Shift+Enter` — новая строка).
- **Шаблон.** Выберите шаблон в списке рядом с кнопками — он добавится к запросу. «Без шаблона» — только ваш текст.
- **Вопрос по звуку.** `Ctrl+Shift+Alt+2` — начнётся прослушивание. Распознанные фрагменты появляются в ленте жёлтыми карточками и при включённом «Автоответе» (по умолчанию) сразу отправляются в модель. Автоответ отключается в «Настройки → Звук» — тогда фрагмент отправляется вручную кнопкой «По транскрипту». По умолчанию захватываются системный звук и микрофон; источники и устройства выбираются в настройках. Длинные фразы ограничены 45 секундами, пауза ~1 с завершает фрагмент.
- **Остановка.** «Стоп» или `Esc` останавливает генерацию; повторное нажатие горячей клавиши — снова прослушивание.
- **Новый диалог / контекст.** «Новый» — чистый диалог. В меню «⋯»: «Очистить контекст» (сообщения остаются в ленте, но модель их больше не видит), «Скрыть окно», «Выход». Ленту чата можно листать глобальными клавишами `Ctrl+Alt+Up` / `Ctrl+Alt+Down` из любого приложения — окно ассистента при этом не активируется.
- **История.** Кнопка «История» — открыть, удалить или очистить локальные диалоги. Подробнее: `docs/USER_GUIDE.md`.

---

## 🗂 Структура репозитория

| Путь | Назначение |
|---|---|
| `SystemControlPanel/` | WPF-приложение: App, окна, ViewModel, MarkdownView, трей, горячие клавиши, выбор области |
| `SystemControlPanel.Domain/` | Модели, настройки, интерфейсы, шаблоны, `SecurityBoundaries`, исключения |
| `SystemControlPanel.Application/` | `PromptBuilder`, `AudioSegmenter`, `WavEncoder`, `TranscriptionQueue`, `RuntimeSettings`, форматирование ошибок, `HotkeyGesture` |
| `SystemControlPanel.Infrastructure/` | DeepSeek (chat/vision/ASR), GDI-захват экрана, WPF-кодирование PNG, NAudio-захват, JSON-настройки, Credential Manager, DPAPI, SQLite-история |
| `SystemControlPanel.Tests/` | 74 автоматических теста, включая 2 опциональных desktop-smoke-теста |
| `docs/` | Архитектура, ADR, руководство пользователя, установка, матрица соответствия ТЗ |
| `scripts/publish.ps1` | Публикация self-contained сборки |

---

## 🧪 Тесты

```powershell
dotnet test SystemControlPanel.Tests\SystemControlPanel.Tests.csproj
```

**Покрыто:** сегментация аудио и WAV, конвертация PCM, промпты и контекст, DeepSeek-клиент (SSE, vision, повторы, Retry-After, ошибки), ASR (multipart, ошибки), настройки JSON, SQLite + DPAPI, шифрование содержимого БД, форматирование ошибок, шаблоны сочетаний клавиш, PNG-кодирование и миниатюры, `MainViewModel` (отправка, потоковый ответ, ошибка/повтор, отсутствие ключа, скриншот-сценарий, немедленная отправка по горячей клавише, шаблоны, видимость окна), загрузка XAML-окон с ресурсами тёмной темы (проверка привязки прозрачности).

**Опциональные проверки на реальном рабочем столе** (захват основного монитора, старт WASAPI loopback):

```powershell
$env:SCP_RUN_DESKTOP_TESTS = '1'
dotnet test SystemControlPanel.Tests\SystemControlPanel.Tests.csproj --filter "FullyQualifiedName~DesktopIntegrationTests"
Remove-Item Env:\SCP_RUN_DESKTOP_TESTS
```

---

## 📤 Публикация self-contained сборки

```powershell
.\scripts\publish.ps1
```

Результат: `artifacts\publish\win-x64\SystemControlPanel.exe` и сопутствующие файлы .NET/WPF. MSI-установщик (WiX) в этой итерации не собирался — см. `docs/INSTALL.md`.

---

## 📚 Документация

- `docs/ARCHITECTURE.md` — слои, потоки данных, хранение, безопасность, границы.
- `docs/USER_GUIDE.md` — руководство пользователя.
- `docs/INSTALL.md` — сборка, публикация, удаление, данные приложения.
- `docs/TZ_IMPLEMENTATION_MATRIX.md` — что реализовано, что отложено и почему.
- `docs/adr/` — архитектурные решения.
- `CHANGELOG.md` — история изменений.

---

## 🔏 Приватность и правовые ограничения

- Изображения экрана, звук и текст запросов отправляются в **DeepSeek API** (или иной указанный HTTPS-шлюз) и обрабатываются по политике провайдера. **Не отправляйте данные, которые нельзя передавать третьим лицам.**
- Запись и транскрибация разговоров допускаются **только с согласия участников** и в соответствии с применимым законодательством. Ответственность за соблюдение требований несёт пользователь.
- API-ключ хранится в Windows Credential Manager. Ключи и содержимое переписки не пишутся в логи.
- Приложение не обходит DRM и защищённые окна: такие области могут быть захвачены как чёрный экран.

---
---

## 🇬🇧 Overview

A Windows desktop application: on the user's command it attaches a **screenshot** and/or **captures audio** (system sound and microphone), sends the data to the **DeepSeek API** and shows the answer in a floating panel.

Built to the technical specification "Desktop AI Assistant" v1.0 (the spec file is kept outside the repository).

**Stack:** C# 14, .NET 10, WPF, NAudio, SQLite + DPAPI, Serilog, Markdig, xUnit.

### Features

**AI chat**
- DeepSeek API: `deepseek-flash` (default), `deepseek-v4-pro` (alternative).
- Streaming responses, generation stop, request retry, thinking mode, token usage display.
- Markdown answers with code blocks and a copy button.
- Prompt templates: 6 built-in + user-defined (create, edit, delete).

**Vision — ask about the screen**
- A screenshot is attached to the question (PNG, base64 data URL) and sent to the model.
- Capture modes: active monitor, primary monitor, selected monitor, active window, **rectangular region** (interactive mouse selection, `Esc` to cancel).
- Multi-monitor support, Per-Monitor DPI V2, thumbnail preview, long-side frame limit.
- The screenshot hotkey **sends the frame immediately**; the panel's "Screenshot" button only attaches the frame to the input box so you can add text first.

**Audio capture and transcription**
- Sources: system sound (WASAPI loopback), microphone, or both (default: **both**).
- Streaming segmentation by pauses (VAD, ~1 s of silence) and max length (10–110 s, default 45 s).
- WAV 16-bit PCM, 16 kHz, mono; transcription via DeepSeek ASR.
- At most two transcriptions in flight, output order preserved; up to three recovery attempts if a device disconnects.
- **Auto-answer** is on by default: every recognized segment is sent to the model right away. Russian, English and mixed speech are understood in a single request.

**UI**
- Floating panel: always on top, draggable, resizable, geometry remembered.
- Dark theme: graphite panels, muted blue accent, dark Markdown elements.
- **Window visibility slider** (20–100 %) right in the panel header: true alpha blending (WPF layered window), the desktop shows through. The value persists between runs.
- Font size 9–24 pt.
- Optional tray icon with Show/Hide, Settings and Exit menu items.

**History and privacy**
- Local SQLite history; texts, titles, errors and thumbnails are **encrypted with DPAPI**.
- Retention: 1 / 7 / 30 / 90 days or unlimited; history window with open, delete and clear actions.
- **Raw frames and audio are never stored.**

**Settings and other**
- The API key is stored in the **Windows Credential Manager** — never in files or logs.
- JSON settings, global hotkeys, audio device and monitor selection, VAD parameters, system prompt, answer language.
- Logging: Serilog with rotation — **no** message texts, keys, audio or images.

### Security boundaries — deliberately NOT implemented

These are intentional omissions, not missing features. They are duplicated in code, UI and documentation.

| Item | Status | Details |
|---|---|---|
| Screen-capture protection (excluding the window from capture/recording) | ❌ Not implemented | `SetWindowDisplayAffinity`, `WDA_EXCLUDEFROMCAPTURE` and similar APIs are never called. The assistant window is visible during screen sharing and recording. |
| Hiding from Task Manager | ❌ Not implemented | The process is always visible in Task Manager. No drivers, privilege escalation, process injection or masquerading as a system process. |
| Proctoring bypass, hidden modes, keylogger | ❌ Not implemented | No hidden modes, input interception, hidden autostart or bypass of exam/monitoring controls. |
| Tray icon | ✅ A regular option | Notification icon with a menu; can be disabled in settings. The process remains visible. |

Where this is documented: `SystemControlPanel.Domain/Security/SecurityBoundaries.cs`, comments in `Views/MainWindow.xaml.cs`, `Infrastructure/Capture/Win32ScreenCapture.cs`, the "Settings → About" tab, `docs/ARCHITECTURE.md`, `docs/adr/0003-security-boundaries.md`, `docs/TZ_IMPLEMENTATION_MATRIX.md`.

The application works **in the open**: the user can see when the screen is being captured or audio is being listened to, which data goes to the provider, and every action is user-initiated.

### Requirements

- **Windows 11 x64** (primary); Windows 10 22H2 x64 — no guarantees.
- To build: **.NET SDK 10** or newer (verified on SDK 11.0.101, target `net10.0-windows`).
- A published self-contained build does not require .NET to be installed.
- A DeepSeek account and API key: https://platform.deepseek.com/api_keys

### Quick start

```powershell
git clone https://github.com/LogicStackDev/AI-Assistant.git
cd AI-Assistant

dotnet build SystemControlPanel.slnx -c Release
dotnet run --project SystemControlPanel\SystemControlPanel.csproj -c Release
```

Or run the built executable:

```powershell
.\SystemControlPanel\bin\Release\net10.0-windows\SystemControlPanel.exe
```

On first launch a setup wizard opens: paste your DeepSeek API key and click "Verify and start" (the key is saved to the Windows Credential Manager). "Later" lets you configure the key via "Settings → Provider and model".

### Default hotkeys

| Action | Shortcut |
|---|---|
| Attach screenshot | `Ctrl+Shift+Alt+1` |
| Start / stop listening | `Ctrl+Shift+Alt+2` |
| Show / hide panel | `Ctrl+Shift+Alt+3` |
| Scroll chat up | `Ctrl+Alt+Up` |
| Scroll chat down | `Ctrl+Alt+Down` |

> **Note.** Spec v1.0 listed `Ctrl+Alt+1/2/3` as defaults. On the development machine those combinations were already taken by other software (`RegisterHotKey` returned error 1409), so the defaults were changed to the free `Ctrl+Shift+Alt+1/2/3`. All shortcuts can be remapped in "Settings → Hotkeys"; on conflict the app shows a clear message.

### Usage

- **Ask about the screen.** Press `Ctrl+Shift+Alt+1` — the app captures the screen and sends the frame right away. Any typed text or selected template is included in the request; without text the default prompt is sent ("Analyze the image on the screenshot and answer to the point"). In "Region" mode first select the area with the mouse (`Esc` cancels). The panel's "Screenshot" button only attaches the frame to the input box — type your question and press `Enter` (`Shift+Enter` for a new line).
- **Template.** Pick a template in the list next to the buttons — it is appended to the request. "No template" means your text only.
- **Ask about the sound.** Press `Ctrl+Shift+Alt+2` — listening starts. Recognized segments appear in the feed as yellow cards and, with "Auto-answer" on (default), are sent to the model immediately. Auto-answer can be disabled in "Settings → Audio" — then the segment is sent manually via the "By transcript" button. By default both system sound and microphone are captured; sources and devices are selected in the audio settings. Long phrases are capped at 45 seconds; a ~1 s pause ends a segment.
- **Stop.** "Stop" or `Esc` stops generation; pressing the hotkey again resumes listening.
- **New chat / context.** "New" starts a clean conversation. In the "⋯" menu: "Clear context" (messages stay in the feed but the model no longer sees them), "Hide window", "Exit". The chat feed can be scrolled with global `Ctrl+Alt+Up` / `Ctrl+Alt+Down` from any application without activating the assistant window.
- **History.** The "History" button opens, deletes or clears local conversations. See `docs/USER_GUIDE.md`.

### Repository layout

| Path | Purpose |
|---|---|
| `SystemControlPanel/` | WPF app: App, windows, ViewModel, MarkdownView, tray, hotkeys, region selection |
| `SystemControlPanel.Domain/` | Models, settings, interfaces, templates, `SecurityBoundaries`, exceptions |
| `SystemControlPanel.Application/` | `PromptBuilder`, `AudioSegmenter`, `WavEncoder`, `TranscriptionQueue`, `RuntimeSettings`, error formatting, `HotkeyGesture` |
| `SystemControlPanel.Infrastructure/` | DeepSeek (chat/vision/ASR), GDI screen capture, WPF PNG encoding, NAudio capture, JSON settings, Credential Manager, DPAPI, SQLite history |
| `SystemControlPanel.Tests/` | 74 automated tests, incl. 2 optional desktop smoke tests |
| `docs/` | Architecture, ADRs, user guide, installation, spec implementation matrix |
| `scripts/publish.ps1` | Self-contained build publishing |

### Tests

```powershell
dotnet test SystemControlPanel.Tests\SystemControlPanel.Tests.csproj
```

Covered: audio segmentation and WAV, PCM conversion, prompts and context, the DeepSeek client (SSE, vision, retries, Retry-After, errors), ASR (multipart, errors), JSON settings, SQLite + DPAPI, DB content encryption, error formatting, hotkey gesture parsing, PNG encoding and thumbnails, `MainViewModel` (send, streaming, error/retry, missing key, screenshot scenario, immediate hotkey send, templates, window visibility), XAML window loading with dark-theme resources (transparency binding checks).

Two desktop tests succeed by default and perform real actions only when `SCP_RUN_DESKTOP_TESTS=1` (primary monitor capture, WASAPI loopback start):

```powershell
$env:SCP_RUN_DESKTOP_TESTS = '1'
dotnet test SystemControlPanel.Tests\SystemControlPanel.Tests.csproj --filter "FullyQualifiedName~DesktopIntegrationTests"
Remove-Item Env:\SCP_RUN_DESKTOP_TESTS
```

### Publishing a self-contained build

```powershell
.\scripts\publish.ps1
```

Output: `artifacts\publish\win-x64\SystemControlPanel.exe` plus the bundled .NET/WPF files. No MSI (WiX) installer in this iteration — see `docs/INSTALL.md`.

### Documentation

- `docs/ARCHITECTURE.md` — layers, data flow, storage, security, boundaries.
- `docs/USER_GUIDE.md` — user guide.
- `docs/INSTALL.md` — building, publishing, uninstalling, app data.
- `docs/TZ_IMPLEMENTATION_MATRIX.md` — what is implemented, what is deferred and why.
- `docs/adr/` — architecture decision records.
- `CHANGELOG.md` — release history.

### Privacy and legal notice

- Screen images, audio and request texts are sent to the **DeepSeek API** (or another configured HTTPS gateway) and processed under the provider's policy. **Do not send data that must not be shared with third parties.**
- Recording and transcribing conversations is allowed **only with the participants' consent** and in accordance with applicable law. The user is responsible for compliance.
- The API key is stored in the Windows Credential Manager. Keys and conversation content are never written to logs.
- The app does not bypass DRM or protected windows: such areas may be captured as a black screen.

---
