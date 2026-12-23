using Fenrarr.Infrastructure.Data;
using Microsoft.AspNetCore.Components;

namespace Fenrarr.Web.Components.Parts;

/// <summary>A page that loads again when the database changes, at most twice a second.</summary>
public abstract class LivePage : ComponentBase, IDisposable
{
    private readonly CancellationTokenSource _closed = new();
    private volatile bool _changed;

    [Inject]
    protected JobStore Store { get; set; } = default!;

    /// <summary>True while something on the page moves without a database change, such as progress.</summary>
    protected virtual bool IsMoving => false;

    protected override void OnInitialized()
    {
        Store.Changed += MarkChanged;
        _ = RefreshAsync();
    }

    protected override Task OnParametersSetAsync() => LoadAsync();

    protected abstract Task LoadAsync();

    protected virtual void Tick()
    {
    }

    public virtual void Dispose()
    {
        Store.Changed -= MarkChanged;
        _closed.Cancel();
        _closed.Dispose();
        GC.SuppressFinalize(this);
    }

    private void MarkChanged() => _changed = true;

    private async Task RefreshAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            for (var count = 0; await timer.WaitForNextTickAsync(_closed.Token); count++)
            {
                if (_changed)
                {
                    _changed = false;
                    await InvokeAsync(async () =>
                    {
                        await LoadAsync();
                        Tick();
                        StateHasChanged();
                    });
                }
                else if (IsMoving && count % 2 == 0)
                {
                    await InvokeAsync(() =>
                    {
                        Tick();
                        StateHasChanged();
                    });
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // The page was closed.
        }
        catch (Exception ex)
        {
            await DispatchExceptionAsync(ex);
        }
    }
}
