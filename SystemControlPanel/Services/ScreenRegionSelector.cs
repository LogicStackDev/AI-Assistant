using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using SystemControlPanel.Application.Abstractions;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Views;

namespace SystemControlPanel.Services;

/// <summary>Показывает оверлей выделения области на UI-потоке, временно скрывая главную панель.</summary>
public sealed class ScreenRegionSelector : IRegionSelector
{
    private readonly Func<Window?> _ownerProvider;
    private readonly Dispatcher _dispatcher;

    public ScreenRegionSelector(Func<Window?> ownerProvider, Dispatcher dispatcher)
    {
        _ownerProvider = ownerProvider ?? throw new ArgumentNullException(nameof(ownerProvider));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <inheritdoc />
    public Task<ScreenRect?> SelectRegionAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<ScreenRect?>(cancellationToken);
        }

        if (!_dispatcher.CheckAccess())
        {
            return _dispatcher.InvokeAsync(() => SelectRegionAsync(cancellationToken)).Task.Unwrap();
        }

        var owner = _ownerProvider();
        var wasVisible = owner?.IsVisible == true;
        if (wasVisible)
        {
            owner!.Hide();
        }

        try
        {
            var window = new RegionSelectionWindow();
            using var registration = cancellationToken.Register(() =>
            {
                if (_dispatcher.CheckAccess())
                {
                    window.Close();
                }
                else
                {
                    _dispatcher.BeginInvoke(window.Close);
                }
            });

            window.ShowDialog();
            return Task.FromResult(window.SelectedRect);
        }
        finally
        {
            if (owner is not null && wasVisible)
            {
                owner.Show();
                owner.Activate();
            }
        }
    }
}
