using System;
using System.Windows;
using System.Windows.Controls;
using SystemControlPanel.Services;
using SystemControlPanel.ViewModels;

namespace SystemControlPanel.Views;

/// <summary>Окно настроек. Синхронизирует PasswordBox/TextBox ключа с ViewModel без хранения ключа в XAML.</summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;
    private bool _syncingKey;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        WindowTheme.EnableDarkTitleBar(this);
        DataContext = viewModel;
        viewModel.Saved += OnSaved;
        Closed += (_, _) => viewModel.Saved -= OnSaved;
    }

    private void OnSaved(object? sender, EventArgs e)
    {
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnKeyPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingKey)
        {
            return;
        }

        _syncingKey = true;
        try
        {
            _viewModel.NewApiKey = KeyPasswordBox.Password;
            if (KeyTextBox.Text != KeyPasswordBox.Password)
            {
                KeyTextBox.Text = KeyPasswordBox.Password;
            }
        }
        finally
        {
            _syncingKey = false;
        }
    }

    private void OnKeyTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingKey || KeyTextBox.Visibility != Visibility.Visible)
        {
            return;
        }

        _syncingKey = true;
        try
        {
            _viewModel.NewApiKey = KeyTextBox.Text;
            if (KeyPasswordBox.Password != KeyTextBox.Text)
            {
                KeyPasswordBox.Password = KeyTextBox.Text;
            }
        }
        finally
        {
            _syncingKey = false;
        }
    }

    private void OnShowKeyChecked(object sender, RoutedEventArgs e)
    {
        if (KeyPasswordBox is null || KeyTextBox is null)
        {
            return;
        }

        var show = ShowKeyCheckBox.IsChecked == true;
        if (show)
        {
            KeyTextBox.Text = KeyPasswordBox.Password;
            KeyTextBox.Visibility = Visibility.Visible;
            KeyPasswordBox.Visibility = Visibility.Collapsed;
            KeyTextBox.Focus();
            KeyTextBox.CaretIndex = KeyTextBox.Text.Length;
        }
        else
        {
            KeyPasswordBox.Password = KeyTextBox.Text;
            KeyPasswordBox.Visibility = Visibility.Visible;
            KeyTextBox.Visibility = Visibility.Collapsed;
            KeyPasswordBox.Focus();
        }
    }
}
