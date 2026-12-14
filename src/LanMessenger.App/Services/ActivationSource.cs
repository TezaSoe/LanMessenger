using Avalonia.Controls.ApplicationLifetimes;

namespace LanMessenger.App.Services;

/// <summary>
/// Platform activation feed: macOS reports a Dock or Finder click as a Reopen activation instead of
/// starting a second process. Avalonia's <see cref="IActivatableLifetime"/> cannot be implemented
/// outside the framework, so the startup wiring talks to this seam instead.
/// </summary>
public interface IActivationSource
{
    IDisposable Subscribe(Action<ActivationKind> onActivated);

    /// <summary>Brings the app itself out of the background, not only the window.</summary>
    bool TryLeaveBackground();
}

internal sealed class AvaloniaActivationSource(IActivatableLifetime lifetime) : IActivationSource
{
    public IDisposable Subscribe(Action<ActivationKind> onActivated)
    {
        void Handler(object? sender, ActivatedEventArgs e) => onActivated(e.Kind);
        lifetime.Activated += Handler;
        return new Subscription(() => lifetime.Activated -= Handler);
    }

    public bool TryLeaveBackground() => lifetime.TryLeaveBackground();

    private sealed class Subscription(Action unsubscribe) : IDisposable
    {
        public void Dispose() => unsubscribe();
    }
}
