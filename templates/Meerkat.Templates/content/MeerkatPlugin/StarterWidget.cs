using System.Windows;
using System.Windows.Threading;
using Meerkat.Abstractions;

namespace Acme.Plugin;

/// <summary>
/// Meerkat finds the class because it is public and implements <see cref="IOverlayWidget"/>, and
/// hands the constructor the services of the shell it asks for.
/// </summary>
public sealed class StarterWidget(IOverlayState overlayState) : IOverlayWidget
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private StarterView? _view;
    private DateTimeOffset _checkedAt;

    public event EventHandler? StatusChanged;

    // The key of what Meerkat stores for the widget, so it must not change once the plugin is in use.
    public string Id => "acme-plugin";

    public string Title => "Starter";

    // A glyph of the Segoe Fluent Icons font.
    public string Icon => "";

    // Asked for on the UI thread when the page is first shown; always the same instance.
    public FrameworkElement View
    {
        get
        {
            if (_view is null)
            {
                _view = new StarterView();
                _view.Show(_checkedAt);
            }

            return _view;
        }
    }

    // The entry in the status bar. Null while there is nothing to say, as before the widget is set up.
    public WidgetStatus? Status { get; private set; }

    // What needs attention right now. An error gets a card in the status bar, a warning a badge in the panel.
    public IReadOnlyList<WidgetAlert> Alerts { get; private set; } = [];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _timer.Tick += OnTick;
        _timer.Start();
        Refresh();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
        return Task.CompletedTask;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        // Keep reporting while the panel is closed, as the status bar depends on it. Only when the
        // user has hidden Meerkat there is nobody to see it.
        if (overlayState.IsVisible)
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        // Replace this with what the widget watches. This runs on the UI thread: whatever takes
        // time, such as a file, a process or the network, belongs into background work.
        _checkedAt = DateTimeOffset.Now;

        Status = new WidgetStatus("Starter", "ok", WidgetSeverity.Ok);
        Alerts = [];
        _view?.Show(_checkedAt);

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }
}
