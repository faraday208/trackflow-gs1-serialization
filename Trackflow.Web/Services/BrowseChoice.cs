using Microsoft.JSInterop;

namespace Trackflow.Web.Services;

/// <summary>
/// The visitor's choice to look around without signing in. It lasts for the browser tab (<c>sessionStorage</c>), so a reload
/// or a click on the brand does not send a browsing visitor back to the sign-in page. Where storage is blocked the choice
/// still holds until the panel is reloaded.
/// </summary>
public sealed class BrowseChoice(IJSRuntime js)
{
    private bool _chosen;

    public async Task<bool> IsBrowsingAsync()
    {
        if (_chosen)
            return true;
        try
        {
            _chosen = await js.InvokeAsync<bool>("trackflow.isBrowsing");
        }
        catch (JSException)
        {
            // Storage is not reachable: not browsing as far as can be told
        }
        return _chosen;
    }

    public async Task ChooseAsync()
    {
        _chosen = true;
        try
        {
            await js.InvokeVoidAsync("trackflow.setBrowsing");
        }
        catch (JSException)
        {
            // Held in memory only
        }
    }
}
