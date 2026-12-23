using Microsoft.JSInterop;

namespace BookTrak.Components;

internal static class JsRuntimeExtensions
{
    /// <summary>Shows the browser's confirm dialog. Counts as "no" when it can't be shown or answered
    /// (tab closed, connection lost, timed out), so a failed prompt never deletes anything.</summary>
    public static async Task<bool> ConfirmAsync(this IJSRuntime js, string message)
    {
        try
        {
            return await js.InvokeAsync<bool>("confirm", message);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or OperationCanceledException)
        {
            return false;
        }
    }
}
