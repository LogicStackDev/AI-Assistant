# ADR-0004. Хранение истории (SQLite + DPAPI) и секретов (Credential Manager)

- Статус: принято
- Дата: 2026-12-21

## Контекст

История содержит чувствительный текст и миниатюры; API-ключ нельзя хранить в JSON, логах или открытом виде.

## Решение

- Настройки — `%LOCALAPPDATA%\SystemControlPanel\settings.json`, без секретов.
- API-ключ — Windows Credential Manager (generic credential `SystemControlPanel:DeepSeekApiKey`, persist local machine),
  P/Invoke `CredWriteW/CredReadW/CredDeleteW`. Ключ читается при каждом запросе.
- История — SQLite (`Microsoft.Data.Sqlite`) в `%LOCALAPPDATA%\SystemControlPanel\history.db` (WAL).
  Тексты сообщений, заголовки диалогов, ошибки и миниатюры шифруются DPAPI (`DataProtectionScope.CurrentUser`)
  с энтропией `SystemControlPanel.History.v1` до записи. Метаданные (время, роли, токены) открыты.
- Пул соединений; каждое соединение включает `PRAGMA foreign_keys=ON`; удаление диалога каскадно удаляет сообщения.
- Срок хранения очищается при запуске, после сохранения настроек и раз в сутки.
- Сырые кадры и аудио не хранятся; миниатюры можно отключить (`StoreThumbnails`).

## Последствия

- Прочитать тексты можно только под той же учётной записью Windows; резервное копирование файла БД само по себе
  не раскрывает содержимое (но метаданные видны).
- Утеря профиля Windows делает историю нечитаемой — это ожидаемое свойство DPAPI.
- При удалении приложения пользователь должен решить, удалять ли `%LOCALAPPDATA%\SystemControlPanel`
  (см. docs/INSTALL.md); установщик пока не автоматизирует этот шаг.
