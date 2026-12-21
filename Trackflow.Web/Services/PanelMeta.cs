using Trackflow.Shared.DTOs;

namespace Trackflow.Web.Services;

/// <summary>Loads <c>/api/meta</c> once per page load and shares it with the shell and the screens; a failure gives null (the panel works without it).</summary>
public sealed class PanelMeta
{
    private readonly TrackflowApi _api;
    private Task<MetaDto?>? _meta;

    public PanelMeta(TrackflowApi api) => _api = api;

    public Task<MetaDto?> GetAsync() => _meta ??= LoadAsync();

    private async Task<MetaDto?> LoadAsync()
    {
        try
        {
            return await _api.GetMetaAsync();
        }
        catch (Exception e) when (e is HttpRequestException or Trackflow.Shared.Http.ApiException)
        {
            _meta = null; // try again on the next ask
            return null;
        }
    }
}
