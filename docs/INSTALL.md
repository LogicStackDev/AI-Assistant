# Установка, сборка и удаление

## Требования

- Windows 11 x64 (основная платформа). Windows 10 22H2 x64 — без гарантий.
- .NET SDK 10 или новее для сборки (проверено на SDK 11.0.101, проект целит `net10.0-windows`).
- Для запуска self-contained публикации установленный .NET не нужен.
- Интернет для DeepSeek API (HTTPS) и API-ключ.
- Права администратора не требуются.

## Сборка из исходников

```powershell
cd C:\Users\SergeevMD\source\repos\SystemControlPanel
dotnet restore SystemControlPanel.slnx
dotnet build SystemControlPanel.slnx -c Release
dotnet test SystemControlPanel.Tests\SystemControlPanel.Tests.csproj
```

Запуск собранного приложения:

```powershell
.\SystemControlPanel\bin\Release\net10.0-windows\SystemControlPanel.exe
```

Или из исходников: `dotnet run --project SystemControlPanel\SystemControlPanel.csproj -c Release`.

## Публикация self-contained

```powershell
.\scripts\publish.ps1
```

По умолчанию результат: `artifacts\publish\win-x64\` (`SystemControlPanel.exe` + DLL и runtime .NET/WPF).
Каталог `artifacts` можно скопировать на другой компьютер с Windows 11 x64 и запустить `SystemControlPanel.exe`.
Параметры скрипта: `-Runtime win-x64`, `-Configuration Release`, `-Output <путь>`.

## Установщик MSI (пока не реализован)

ТЗ v1.0 предусматривает MSI per-user на WiX Toolset. В текущей итерации установщик не собирался:
используйте self-contained публикацию или запуск из `bin\Release`. Для полноценного MSI потребуется:
WiX Toolset, ярлык в меню «Пуск», опциональная автозагрузка (выключена по умолчанию), деинсталлятор
с вопросом об удалении данных, подпись кода сертификатом заказчика. Это отмечено в матрице ТЗ (NFR-08, NFR-12).

## Данные приложения

| Что | Где |
|---|---|
| Настройки | `%LOCALAPPDATA%\SystemControlPanel\settings.json` |
| История (SQLite, DPAPI) | `%LOCALAPPDATA%\SystemControlPanel\history.db` (+ `-wal`, `-shm`) |
| Логи | `%LOCALAPPDATA%\SystemControlPanel\logs\log-YYYYMMDD.txt` |
| API-ключ | Windows Credential Manager → Generic Credentials → `SystemControlPanel:DeepSeekApiKey` |

Сырые скриншоты и аудио на диск не сохраняются. Логи не содержат ключей и содержимого переписки.

## Удаление

1. Выйдите из приложения через трей («Выход») или меню «⋯ → Выход».
2. Удалите каталог с программой (или каталог публикации).
3. Удалите данные, если они больше не нужны:
   - `%LOCALAPPDATA%\SystemControlPanel` — настройки, история, логи;
   - ключ API: «Настройки → Провайдер и модель → Удалить ключ» перед удалением либо
     Панель управления → Диспетчер учётных данных → Учётные данные Windows → Обычные учётные данные →
     удалить `SystemControlPanel:DeepSeekApiKey`.
4. Если приложение когда-либо запускалось с созданием ярлыков/автозагрузки (в этой версии не создаются),
   удалите их вручную. В версии 1.0.5 автозагрузка не настраивается.

## Подпись кода

Сборка в этой итерации не подписана (сертификат заказчика не предоставлен). Windows SmartScreen может
показывать предупреждение при первом запуске скачанного файла. Подпись запланирована в NFR-08.

## Конфиденциальность и согласия

Перед использованием убедитесь, что передача изображений экрана и звука в DeepSeek API допустима
в вашей организации и юрисдикции, а запись разговоров производится с согласия участников.
Приложение не скрывает факт захвата и не обходит системы контроля (см. README, ADR-0003).
