using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Services;
using SystemControlPanel.ViewModels;

namespace SystemControlPanel.Views;

/// <summary>Окно истории: открытие, удаление и полная очистка локальных диалогов.</summary>
public partial class HistoryWindow : Window
{
    private readonly IHistoryRepository _repository;
    private readonly MainViewModel _mainViewModel;
    private readonly ObservableCollection<DialogSummary> _items = new();

    public HistoryWindow(IHistoryRepository repository, MainViewModel mainViewModel)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _mainViewModel = mainViewModel ?? throw new ArgumentNullException(nameof(mainViewModel));
        InitializeComponent();
        WindowTheme.EnableDarkTitleBar(this);
        DialogsList.ItemsSource = _items;
        Loaded += (_, _) => _ = ReloadSafeAsync();
    }

    private async Task ReloadSafeAsync()
    {
        try
        {
            _items.Clear();
            var dialogs = await _repository.GetDialogsAsync();
            foreach (var dialog in dialogs)
            {
                _items.Add(dialog);
            }

            EmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            EmptyText.Visibility = Visibility.Visible;
            EmptyText.Text = "Не удалось прочитать историю: " + ex.Message;
        }
    }

    private async Task OpenSelectedAsync()
    {
        if (DialogsList.SelectedItem is not DialogSummary summary)
        {
            return;
        }

        try
        {
            var dialog = await _repository.GetDialogAsync(summary.Id);
            if (dialog is null)
            {
                MessageBox.Show(this, "Диалог не найден — возможно, он уже удалён.", "История", MessageBoxButton.OK, MessageBoxImage.Information);
                await ReloadSafeAsync();
                return;
            }

            var opened = await _mainViewModel.OpenDialogAsync(dialog);
            if (opened)
            {
                Close();
            }
            else
            {
                MessageBox.Show(this, "Дождитесь завершения ответа или нажмите «Стоп» на главной панели, затем откройте диалог снова.", "История", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось открыть диалог: " + ex.Message, "История", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnOpenClick(object sender, RoutedEventArgs e)
    {
        await OpenSelectedAsync();
    }

    private async void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        await OpenSelectedAsync();
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (DialogsList.SelectedItem is not DialogSummary summary)
        {
            return;
        }

        var confirmed = MessageBox.Show(this, $"Удалить диалог «{summary.Title}» без возможности восстановления?", "История",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirmed != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await _repository.DeleteDialogAsync(summary.Id);
            _items.Remove(summary);
            EmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            await _mainViewModel.OnHistoryChangedAsync(new[] { summary.Id });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось удалить диалог: " + ex.Message, "История", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnClearAllClick(object sender, RoutedEventArgs e)
    {
        if (_items.Count == 0)
        {
            return;
        }

        var confirmed = MessageBox.Show(this, "Удалить всю историю диалогов без возможности восстановления?", "История",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirmed != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            var ids = _items.Select(d => d.Id).ToArray();
            await _repository.ClearAsync();
            _items.Clear();
            EmptyText.Visibility = Visibility.Visible;
            await _mainViewModel.OnHistoryChangedAsync(ids);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось очистить историю: " + ex.Message, "История", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
