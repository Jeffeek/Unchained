using Microsoft.JSInterop;

namespace Unchained.Studio.Services;

/// <summary>
///     Fire-and-forget JS interop helpers that swallow the exceptions thrown when the circuit
///     is already gone (disconnect / disposal / prerender). Using these keeps call sites free of
///     repeated try/catch and silences analyzer BL0016 (unguarded JS interop).
/// </summary>
internal static class JsInteropSafe
{
    /// <summary>Invokes a void JS function, ignoring failures caused by a disconnected circuit.</summary>
    public static async Task TryInvokeVoidAsync(this IJSRuntime js, string identifier, params object?[] args)
    {
        try
        {
            await js.InvokeVoidAsync(identifier, args);
        }
        catch (JSDisconnectedException)
        {
            // Circuit gone — nothing to render to.
        }
        catch (OperationCanceledException)
        {
            // Teardown in progress.
        }
    }
}
