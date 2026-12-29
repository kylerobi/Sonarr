using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using NzbDrone.Core.MediaFiles.Preview;
using Sonarr.Http;
using Sonarr.Http.REST;

namespace Sonarr.Api.V5.ManualImport;

[V5ApiController("manualimport/preview")]
public class ManualImportPreviewController : Controller
{
    private readonly IVideoPreviewService _videoPreviewService;

    public ManualImportPreviewController(IVideoPreviewService videoPreviewService)
    {
        _videoPreviewService = videoPreviewService;
    }

    [HttpGet]
    [Produces("application/json")]
    public Ok<ManualImportPreviewResource> GetPreview(string path)
    {
        try
        {
            return TypedResults.Ok(new ManualImportPreviewResource { RunTime = _videoPreviewService.GetPreview(path).RunTime.TotalSeconds });
        }
        catch (VideoPreviewException ex)
        {
            throw new BadRequestException(ex.Message);
        }
    }

    // Video players can't send headers, so the segments get the API key the playlist was requested with
    [HttpGet("playlist.m3u8")]
    [Produces("application/vnd.apple.mpegurl")]
    public ContentHttpResult GetPlaylist(string path, [FromQuery(Name = "apikey")] string? apiKey = null)
    {
        var query = $"path={Uri.EscapeDataString(path)}";

        if (!string.IsNullOrEmpty(apiKey))
        {
            query += $"&apikey={Uri.EscapeDataString(apiKey)}";
        }

        try
        {
            return TypedResults.Text(_videoPreviewService.GetPlaylist(path, index => $"segment.ts?index={index}&{query}"), "application/vnd.apple.mpegurl");
        }
        catch (VideoPreviewException ex)
        {
            throw new BadRequestException(ex.Message);
        }
    }

    [HttpGet("segment.ts")]
    [Produces("video/mp2t")]
    public async Task<Results<FileContentHttpResult, EmptyHttpResult>> GetSegment(string path, int index, CancellationToken cancellationToken)
    {
        try
        {
            return TypedResults.File(await _videoPreviewService.GetSegment(path, index, cancellationToken), "video/mp2t");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The player jumped to another part or was closed
            return TypedResults.Empty;
        }
        catch (VideoPreviewException ex)
        {
            throw new BadRequestException(ex.Message);
        }
    }
}
