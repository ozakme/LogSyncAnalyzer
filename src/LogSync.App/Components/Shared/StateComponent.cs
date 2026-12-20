using LogSync.App.Services;
using Microsoft.AspNetCore.Components;

namespace LogSync.App.Components.Shared;

/// <summary>UiState değişince kendini yeniden çizen bileşen tabanı (en çok ~30 fps).</summary>
public abstract class StateComponent : ComponentBase, IDisposable
{
    private long _lastRender;
    private int _pending;

    [Inject] protected UiState Ui { get; set; } = default!;
    [Inject] protected LogSession Session { get; set; } = default!;

    protected override void OnInitialized() => Ui.Changed += OnUiChanged;

    private void OnUiChanged()
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastRender) >= 33)
        {
            Interlocked.Exchange(ref _lastRender, now);
            _ = InvokeAsync(StateHasChanged);
            return;
        }
        // Çok sık bildirimde son durumu kaçırmamak için tek bir gecikmeli çizim planla.
        if (Interlocked.Exchange(ref _pending, 1) == 0)
        {
            _ = Task.Delay(40).ContinueWith(_ =>
            {
                Interlocked.Exchange(ref _pending, 0);
                Interlocked.Exchange(ref _lastRender, Environment.TickCount64);
                return InvokeAsync(StateHasChanged);
            });
        }
    }

    public virtual void Dispose() => Ui.Changed -= OnUiChanged;
}
