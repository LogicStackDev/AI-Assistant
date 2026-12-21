namespace SystemControlPanel.ViewModels;

/// <summary>Пункт выпадающего списка шаблонов в панели ассистента.</summary>
public sealed class TemplateOption
{
    public string? Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Prompt { get; init; }
    public bool IsBuiltIn { get; init; }

    public static TemplateOption None { get; } = new() { Id = null, Title = "Без шаблона", Prompt = null };
}
