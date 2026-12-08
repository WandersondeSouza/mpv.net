using System.Threading;
using System.Threading.Tasks;

namespace MpvNet.Windows.Services.MediaTransport;

public sealed record AudioArtworkRequest(string Path, bool HasAudio, bool HasRealVideo, bool HasEmbeddedCover,
    string? SelectedCoverPath, string VideoSelection, string AudioDisplay, bool AllowAdd,
    bool OnlineEnabled, bool PreferOnline, AudioArtworkIdentity Identity, AudioArtistIdentity? Artist = null);

public sealed record AudioArtworkResult(string Path, bool AddToPlayer, string Source = "local");

public sealed class AudioArtworkResolver(AudioArtworkCache cache, OnlineAudioArtwork online)
{
    static readonly Lazy<byte[]> DefaultImage = new(AudioArtworkImage.CreateDefault);
    internal sealed record Result(AudioArtworkCache.Image Image, bool AddToPlayer, string Source = "local");

    public static bool IsEligible(AudioArtworkRequest request) => request.HasAudio && !request.HasRealVideo &&
        request.AudioDisplay != "no" && MediaTransportMetadataBuilder.GetLocalMediaPath(request.Path) != null;

    public async Task<AudioArtworkResult?> ResolveAsync(AudioArtworkRequest request,
        Func<CancellationToken, Task<AlbumArtworkPixels?>> capture, CancellationToken token)
    {
        Result? result = await ResolveImageAsync(request, capture, token).ConfigureAwait(false);
        if (result == null)
            return null;
        string path = result.Image.Path ?? await cache.StoreImageAsync(result.Image.Png, token).ConfigureAwait(false);
        return new(path, result.AddToPlayer, result.Source);
    }

    internal async Task<Result?> ResolveImageAsync(AudioArtworkRequest request,
        Func<CancellationToken, Task<AlbumArtworkPixels?>> capture, CancellationToken token)
    {
        if (!IsEligible(request) || !MediaTransportThumbnailLoader.IsAvailableLocalFile(request.Path))
            return null;
        if (request.AllowAdd && request.PreferOnline)
        {
            var preferred = await online.FindImageAsync(request.Identity, request.OnlineEnabled, token).ConfigureAwait(false);
            if (preferred != null)
                return new(preferred, true, "online");
        }
        try
        {
            byte[]? local = await AudioArtworkImage.ReadLocalAsync(request.SelectedCoverPath, token).ConfigureAwait(false);
            if (local == null && request.HasEmbeddedCover)
            {
                AlbumArtworkPixels? pixels = await capture(token).ConfigureAwait(false);
                if (pixels != null)
                    local = await AudioArtworkImage.EncodeAsync(pixels, token).ConfigureAwait(false);
            }
            if (local != null)
                return new(new(null, local), false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Log.Debug($"Local audio artwork unavailable: {ex.GetType().Name}"); }
        if (request.AllowAdd && !request.PreferOnline)
        {
            var downloaded = await online.FindImageAsync(request.Identity, request.OnlineEnabled, token).ConfigureAwait(false);
            if (downloaded != null)
                return new(downloaded, true, "online");
        }
        if (request.AllowAdd && !request.HasEmbeddedCover && (string.IsNullOrEmpty(request.SelectedCoverPath) ||
            MediaTransportThumbnailLoader.IsAvailableLocalFile(request.SelectedCoverPath)))
        {
            if (request.Artist is { } artist)
            {
                var photo = await online.FindArtistImageAsync(artist, request.OnlineEnabled, token).ConfigureAwait(false);
                if (photo != null)
                    return new(photo, true, "artist");
            }
            token.ThrowIfCancellationRequested();
            return new(new(null, DefaultImage.Value), true, "default");
        }
        return null;
    }

}
