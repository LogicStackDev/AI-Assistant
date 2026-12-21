namespace SystemControlPanel.ViewModels;

/// <summary>Элемент выпадающего списка: значение и его отображаемая подпись.</summary>
public sealed record LabeledValue<T>(T Value, string Label);

/// <summary>Элемент выбора аудиоустройства (Id = null означает устройство по умолчанию).</summary>
public sealed record DeviceChoice(string? Id, string Name);
