namespace SystemControlPanel.Domain.Security;

/// <summary>
/// Явные границы безопасности продукта. Эти положения намеренно НЕ реализуются
/// и повторяются в README, ARCHITECTURE, разделе «О программе» и настоящем файле,
/// чтобы отсутствие скрытых функций нельзя было принять за недоделку.
/// </summary>
public static class SecurityBoundaries
{
    /// <summary>Окно не исключается из захвата экрана и демонстрации.</summary>
    public const string ScreenCaptureProtectionTitle = "Защита от захвата экрана не внедряется";

    public const string ScreenCaptureProtection =
        "Окно ассистента видно при демонстрации экрана, записи экрана и в инструментах проверки. " +
        "SetWindowDisplayAffinity (WDA_EXCLUDEFROMCAPTURE) и аналогичные механизмы не вызываются.";

    /// <summary>Процесс не скрывается из диспетчера задач и не маскируется под системный.</summary>
    public const string TaskManagerHidingTitle = "Сокрытие из диспетчера задач не внедряется";

    public const string TaskManagerHiding =
        "Процесс SystemControlPanel всегда отображается в диспетчере задач. " +
        "Приложение не повышает привилегии, не устанавливает драйверы и не внедряется в другие процессы.";

    /// <summary>Прокторинг и обход контроля не входят в продукт.</summary>
    public const string ProctoringTitle = "Обход прокторинга и скрытые режимы не внедряются";

    public const string Proctoring =
        "В приложении нет скрытых режимов, кейлоггера, автозапуска без ведома пользователя " +
        "и функций обхода экзаменационного или иного контроля.";

    /// <summary>Трей — обычная опциональная иконка уведомлений.</summary>
    public const string Tray =
        "Иконка в трее — обычная иконка уведомлений. Её можно отключить в настройках; процесс при этом виден в диспетчере задач.";
}
