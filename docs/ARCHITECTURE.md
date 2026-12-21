# Архитектура SystemControlPanel

Документ описывает фактическую архитектуру реализации версии 1.0.5 и связывает её с ТЗ «ИИ-ассистент рабочего стола» v1.0.

## 1. Назначение и границы

Приложение — настольный ИИ-ассистент для Windows 11: по явной команде пользователя прикрепляет скриншот
и/или распознаёт звук, отправляет данные в DeepSeek API и показывает ответ в плавающей панели.

### Что НЕ внедрено (явные границы)

| Механизм | Статус | Где зафиксировано |
|---|---|---|
| Исключение окна из захвата/демонстрации экрана (`SetWindowDisplayAffinity`, `WDA_EXCLUDEFROMCAPTURE`) | **Не реализовано и не вызывается** | `Domain/Security/SecurityBoundaries.cs`; `Views/MainWindow.xaml.cs` (комментарий класса); вкладка «О программе»; ADR-0003 |
| Сокрытие процесса из диспетчера задач, маскировка, внедрение в процессы, драйверы | **Не реализовано** | `SecurityBoundaries.cs`; ADR-0003; README |
| Обход прокторинга, скрытые режимы, кейлоггер, перехват ввода | **Не реализовано** | `SecurityBoundaries.cs`; ADR-0003; README |
| Скрытый автозапуск | **Не реализовано**; автозапуска нет вовсе | README, матрица ТЗ |
| Трей | Обычная опциональная иконка уведомлений `NotifyIcon`; отключается настройкой | `Services/TrayIconService.cs` |

Окно ассистента — обычное WPF-окно (`WindowStyle=None` + `WindowChrome` для оформления). Оно не пытается
скрыться при демонстрации экрана, не меняет расширенные стили окна (`WS_EX_TOOLWINDOW`/`WS_EX_NOACTIVATE`
не используются) и не влияет на видимость процесса в системе. Топмастость (`Topmost`) — обычное свойство WPF-окна.

## 2. Слои и зависимости

```
SystemControlPanel (WPF, exe)  ──►  Application  ──►  Domain
            │                              ▲
            └──────────►  Infrastructure ──┘
                              │
                              └──►  Domain, Application
Tests ──► App, Application, Infrastructure, Domain
```

| Проект | Ответственность | Не знает о |
|---|---|---|
| `SystemControlPanel.Domain` | Модели (`ChatMessage`, `Dialog`, `AiRequest`, `RawScreenFrame`, `AudioSegment`), `AppSettings`, шаблоны, интерфейсы (`IAiProvider`, `ITranscriber`, `IScreenCapture`, `IImageEncoder`, `IAudioCaptureService`, `IHistoryRepository`, `ISecretStore`, `ISettingsStore`, `IDataProtector`), `AiApiException`, `SecurityBoundaries` | WPF, HTTP, NAudio, SQLite |
| `SystemControlPanel.Application` | `PromptBuilder`, `AiErrorFormatter`, `AudioSegmenter`, `WavEncoder`, `TranscriptionQueue`, `RuntimeSettings`, `HotkeyGesture`, `IRegionSelector` | WPF-окон, конкретного HTTP-клиента |
| `SystemControlPanel.Infrastructure` | `DeepSeekChatProvider`, `DeepSeekAsrTranscriber`, `DeepSeekEndpoint`, `DeepSeekErrorMapper`, `Win32ScreenCapture`, `WpfImageEncoder`, `NAudioAudioCaptureService`, `Pcm16kMonoConverter`, `JsonSettingsStore`, `WindowsCredentialSecretStore`, `DpapiDataProtector`, `SqliteHistoryRepository`, `AppPaths` | ViewModel и окон |
| `SystemControlPanel` (App) | `App` (композиционный корень), `MainWindow`, `SettingsWindow`, `HistoryWindow`, `FirstRunWindow`, `RegionSelectionWindow`, `MarkdownView`, ViewModel, `GlobalHotkeyManager`, `TrayIconService`, `ScreenRegionSelector` | — |

Внедрение зависимостей — через конструкторы; композиционный корень один: `App.xaml.cs`. Контейнер DI
не используется (в ТЗ упомянут `Microsoft.Extensions.DependencyInjection`; осознанное упрощение —
см. матрицу).

### Ключевые классы

- `Application/Ai/PromptBuilder` — системный промпт с языковой директивой, контекст последних N сообщений
  (только `User` и завершённые `Assistant`; системные заметки и транскрипты в контекст не попадают),
  сборка пользовательского текста из введённого вопроса, шаблона и наличия изображения.
- `Application/Audio/AudioSegmenter` — покадровый (20 мс) VAD по RMS; закрывает сегмент по паузе
  (`SilenceTimeoutMs`, по умолчанию 1000 мс) или по `MaxSegmentSeconds` (по умолчанию 45 с); `Flush()` отдаёт
  незакрытый сегмент.
- `Application/Audio/TranscriptionQueue` — `SemaphoreSlim(2)` и буфер готовых результатов; события
  `OutcomeReady` выдаются строго в порядке поступления сегментов, ошибка не блокирует следующие.
- `Infrastructure/Ai/DeepSeekChatProvider` — `POST /chat/completions`, `stream: true`,
  `stream_options.include_usage`, разбор SSE, vision через `image_url` cdata URL, thinking-параметры.
- `Infrastructure/Ai/DeepSeekAsrTranscriber` — `POST /v1/tools/asr`, multipart/form-data (WAV).
- `Infrastructure/Capture/Win32ScreenCapture` — GDI BitBlt, `EnumDisplayMonitors`, DPI V2 через манифест.
- `Infrastructure/Audio/NAudioAudioCaptureService` — WASAPI loopback и `WasapiCapture` для микрофона;
  каждый источник имеет собственный `AudioSegmenter`; сырое аудио не пишется на диск.
- `ViewModels/MainViewModel` — оркестрация UI-состояний, диалога, повторов, цепочки «транскрипт → автоответ»,
  восстановления после сбоя аудиоустройства (до трёх попыток с задержками 2/4/6 с).

## 3. Потоки данных

### 3.1 Вопрос по экрану

1. Глобальная клавиша `Ctrl+Shift+Alt+1` → `MainViewModel.CaptureAndSendScreenshotAsync`: после успешного захвата
   кадр сразу отправляется в модель (с текстом из поля ввода или выбранным шаблоном; если их нет — с вопросом
   по умолчанию для скриншота). Кнопка «Скриншот» вызывает `CaptureScreenshotAsync` и только прикрепляет кадр
   к полю ввода — отправка происходит по Enter/«Отправить».
2. При режиме «Область» показывается `RegionSelectionWindow` (полупрозрачный оверлей на виртуальном экране,
   мышь — выделение, Esc — отмена); главная панель на время выбора скрывается.
3. `Win32ScreenCapture.CaptureAsync` → `RawScreenFrame` (BGRA). Источник: активный/основной/выбранный монитор,
   активное окно (если foreground — не сам ассистент) или область.
4. `WpfImageEncoder` масштабирует кадр до `CaptureMaxLongSide` и кодирует основной PNG и PNG-миниатюру (≤ 320 px).
5. Кадр хранится только в памяти до отправки и показывается миниатюрой в поле ввода.
6. При отправке `MainViewModel` создаёт `ChatMessage` пользователя с `Attachment` (миниатюра — если
   `StoreThumbnails`, иначе null), сохраняет в историю (шифрование DPAPI) и вызывает `PromptBuilder.BuildRequest`
   с `AiImage` (полный PNG, только для текущего запроса; в историю полный кадр не попадает).
7. `DeepSeekChatProvider.StreamAsync` возвращает `AiStreamChunk`; текст обновляется по мере поступления,
   usage сохраняется в `TokenUsage`.
8. По завершении/отмене/ошибке сообщение ассистента обновляется в SQLite.

### 3.2 Вопрос по звуку

1. `Ctrl+Shift+Alt+2` или кнопка «Звук» → `IAudioCaptureService.StartAsync` (NAudio). Источник по умолчанию —
   `AudioSourceKind.Both`: одновременно создаются каналы WASAPI loopback (системный звук) и микрофона.
2. `DataAvailable` → `Pcm16kMonoConverter` (float/PCM, любое число каналов, 8–48 кГц → PCM16, 16 кГц, моно,
   линейная интерполяция с сохранением фазы) → `AudioSegmenter.Push`.
3. Каждый готовый сегмент → `AudioSegment` (WAV 16-bit PCM) → `TranscriptionQueue.Enqueue` (≤ 2 одновременно).
4. `OutcomeReady` → UI-поток через `Dispatcher.BeginInvoke` → сообщение `Transcript` в ленте
   (с меткой времени начала) и сохранение в историю.
5. «По транскрипту» / «Автоответ» → `PromptBuilder.ComposeTranscriptPrompt` → обычный сценарий чата.
   «Автоответ» включён по умолчанию (`AppSettings.AutoAnswer = true`): каждый распознанный фрагмент сразу уходит
   в модель как запрос. В промпте явно указано, что фрагмент может быть на русском, английском или на их смеси
   и должен пониматься целиком как один запрос. DeepSeek ASR автоматически определяет язык аудио; параметра
   выбора языка у API нет. Если автоответ срабатывает во время генерации, последний фрагмент запоминается
   и отправляется после завершения.
6. При неожиданной остановке записи (`Faulted`) выполняется до трёх попыток перезапуска; при неудаче
   пользователь получает сообщение.

## 4. Интеграция с DeepSeek API

| Параметр | Значение |
|---|---|
| Базовый URL | `https://api.deepseek.com` (только HTTPS; настраивается в пределах HTTPS) |
| Чат | `POST /chat/completions`; модели `deepseek-flash` (по умолчанию), `deepseek-v4-pro` |
| Поток | SSE, `stream: true`, `stream_options: {include_usage: true}` |
| Изображение | `content` как массив: `{type:"text"}` и `{type:"image_url", image_url:{url:"data:image/png;base64,..."}}` |
| ASR | `POST /v1/tools/asr`, multipart `file`; лимиты сервиса 120 с / 8 МиБ; приложение режет на сегменты ≤ 110 с |
| Проверка ключа | `GET /models` |
| Авторизация | `Authorization: Bearer <ключ>`; ключ берётся из Windows Credential Manager при каждом запросе |
| Таймауты | соединение/заголовки 60 с, простой SSE-потока 60 с, ASR 180 с, тело ошибки 15 с |
| Повторы | 429, 5xx, сетевые ошибки, таймауты — до 3 попыток; `Retry-After` соблюдается (до 60 с); 400/401/402/413/422 — без повторов |
| Логи | только метаданные: категория, HTTP-статус, request-id, тайминги; содержимое и ключи не пишутся |

## 5. Хранение

- **Настройки:** `%LOCALAPPDATA%\SystemControlPanel\settings.json` (`System.Text.Json`, enum как строки,
  NaN для несохранённой позиции окна). API-ключа в файле нет.
- **Секрет:** Windows Credential Manager, target `SystemControlPanel:DeepSeekApiKey` (generic credential).
- **История:** `%LOCALAPPDATA%\SystemControlPanel\history.db` (SQLite, WAL). Таблицы `Dialogs` и `Messages`.
  - `Dialogs.Id` (TEXT PK), `Title` (BLOB, DPAPI), `CreatedAt`, `UpdatedAt` (ISO-8601 UTC).
  - `Messages`: `Id`, `DialogId` (FK ON DELETE CASCADE), `Role`, `Text` (BLOB, DPAPI), `CreatedAt`, `Status`,
    `Model`, `PromptTokens`, `CompletionTokens`, `ReasoningTokens`, `TotalTokens`, `Error` (BLOB, DPAPI),
    `AttachmentWidth/Height/SizeBytes`, `Thumbnail` (BLOB, DPAPI), `StartOffsetMs`, `DurationMs`.
  - Шифрование — `ProtectedData.Protect(..., DataProtectionScope.CurrentUser)` с фиксированной энтропией
    `SystemControlPanel.History.v1`. Метаданные (время, роли, токены) не шифруются.
  - Срок хранения (по умолчанию 30 дней): очистка при запуске, после сохранения настроек и раз в сутки
    по `DispatcherTimer`. `HistoryRetentionDays = 0` — бессрочно.
- **Логи:** `%LOCALAPPDATA%\SystemControlPanel\logs\log-YYYYMMDD.txt`, до 10 МБ на файл, до 5 файлов (Serilog).
- **Сырые кадры и аудио** на диск не записываются. WAV-сегменты формируются в памяти и отправляются в ASR.

## 6. Обработка ошибок и отмена

- Ожидаемые сетевые/API-ошибки преобразуются в `AiApiException` (`AiErrorKind`) и показываются пользователю
  по-русски через `AiErrorFormatter` (например, 401 → «Ключ API не принят. Проверьте ключ в настройках.»).
- Отмена (`CancellationTokenSource`) применяется к захвату области, ASR и потоковому ответу.
  «Стоп»/Esc отменяет генерацию; частичный текст сохраняется со статусом `Cancelled`; «Повторить» повторно
  использует тот же пузырь ответа, не создавая дублей сообщений.
- Необработанные исключения UI-потока логируются, пользователю показывается сообщение с рекомендацией
  перезапустить приложение; `AppDomain.UnhandledException` пишет FATAL и сбрасывает лог.
- Сбой аудиоустройства → уведомление в ленте, остановка, до трёх попыток перезапуска (2/4/6 с).

## 7. Потоки и UI

- Оформление: тёмная тема в `Themes/Styles.xaml` (графитовые поверхности, серый текст, тёмные шаблоны
  кнопок, полей ввода, `ComboBox`, `TabControl`, `ListBox`, `ScrollBar`, контекстных меню и подсказок).
  Стандартные окна получают тёмный системный заголовок через `Services/WindowTheme`
  (`DwmSetWindowAttribute`, атрибут 20/19). Markdown-палитра — в `Controls/MarkdownView.cs`.
- Прозрачность: главное окно создаётся с `AllowsTransparency="True"` и `Background="Transparent"` (WPF layered
  window) — без этого `Window.Opacity` на обычном окне не показывает содержимое под ним, а только затемняет
  содержимое. Внутренняя тёмная панель — обычный Border. `MainViewModel.WindowOpacityPercent` (20–100)
  ↔ `Window.Opacity` главного окна (двусторонняя привязка через `OpacitySlider` в заголовке). Ползунок
  «Видимость окна» меняет `RuntimeSettings.Current.WindowOpacity` и сохраняется при выходе; в окне настроек
  тот же параметр редактируется как `WindowOpacityValue`. WindowChrome сохраняет изменение размера окна.
- Глобальные клавиши прокрутки ленты (`Ctrl+Alt+Up` / `Ctrl+Alt+Down`, настраиваются в `AppSettings`) →
  `MainWindow.ScrollChatUp/Down` → `ChatScroll.PageUp/PageDown`. Работают через `RegisterHotKey` из любого
  приложения, не активируя окно ассистента.
- UI-поток: WPF Dispatcher. События NAudio приходят из фоновых потоков; `MainViewModel` использует
  `Interlocked` для счётчика распознаваний и `Dispatcher.BeginInvoke` для обновления свойств/ленты.
- Сетевые вызовы асинхронные; UI не блокируется. Захват и кодирование — `Task.Run`.
- `MarkdownView` (RichTextBox + FlowDocument) рендерит заголовки, абзацы, списки, инлайновый код, ссылки
  (только http/https), блоки кода с кнопкой копирования. HTML не исполняется.
- При изменении `ChatFontSize` документ Markdown пересобирается.

## 8. Ограничения реализации

- Windows.Graphics.Capture не используется (ADR-0002); GDI-захват может неверно передавать HDR-контент и
  не захватывает DRM-защищённые области (чёрный экран).
- Оверлей выбора области корректно работает в типовых конфигурациях; на смешанных DPI-мониторах возможны
  неточности координат на вторичном мониторе (ограничение MVP, не проверялось автотестами).
- Автовосстановление аудиоустройства реализовано, но не проверялось на физическом отключении устройства.
- 8-часовой soak-тест и замеры NFR-03/04/05 не проводились.
- Не реализованы пункты Should/Could ТЗ (локальный Whisper, редактирование транскрипта, переключение
  светлой/системной темы, EN-локализация, экспорт диалога, пользовательский OpenAI-совместимый провайдер,
  лимит расходов, автообновление, MSI, подпись). Базовое оформление — тёмная тема.
  Полный перечень — в [TZ_IMPLEMENTATION_MATRIX.md](TZ_IMPLEMENTATION_MATRIX.md).

## 9. Тестирование

- 74 автоматических теста (`dotnet test`), из них 2 — опциональные desktop-тесты
  (`SCP_RUN_DESKTOP_TESTS=1`): реальный захват основного монитора с кодированием PNG и запуск WASAPI loopback.
  В ходе разработки оба пройдены на рабочей машине. Также выполнен smoke-запуск опубликованной сборки:
  окна «Первый запуск» и «ИИ-ассистент рабочего стола» создаются, горячие клавиши регистрируются.
  `WindowSmokeTests` показывает окна за пределами экрана, применяет шаблоны тёмной темы, переключает все
  вкладки настроек и проверяет, что главное окно является layered-окном (`AllowsTransparency`/`WS_EX_LAYERED`),
  а ползунок `OpacitySlider` меняет `Window.Opacity` (1.0 → 0.45 → 1.0).
- Визуальная проверка окна настроек и интерактивных сценариев (выделение области, реальный ответ API)
  требует ручного прохода с действующим API-ключом пользователя.

## 10. Связанные документы

- [ADR-0001](adr/0001-stack.md) — выбор C#/.NET 10/WPF.
- [ADR-0002](adr/0002-gdi-capture.md) — GDI-захват в v1.0 вместо WGC.
- [ADR-0003](adr/0003-security-boundaries.md) — границы безопасности.
- [ADR-0004](adr/0004-storage-and-secrets.md) — SQLite/DPAPI/Credential Manager.
- [ADR-0005](adr/0005-hotkey-defaults.md) — значения горячих клавиш.
- [ADR-0006](adr/0006-composition-root.md) — ручной композиционный корень.
