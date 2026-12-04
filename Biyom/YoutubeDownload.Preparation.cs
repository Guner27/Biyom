using Biyom.Bridge;
using System.ComponentModel;
using System.IO;

namespace Biyom;

internal sealed record PreparedYoutubeSource(string Format, long? SourceBytes, long? Mp3Bytes, YoutubeMusicInfo? Music,
    MediaTrackOption[] Audio, MediaTrackOption[] Subtitles, bool FromPanel = false);

internal static class YoutubePreparation
{
    internal const long LifetimeMs = 5 * 60 * 1000;
    internal static DownloadPreparation<PreparedYoutubeSource> Begin(string root, DownloadJob job, MediaSourceEstimate? hint)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var fromPanel = FromHint(job, hint, now);
        return new DownloadPreparation<PreparedYoutubeSource>(
            token => fromPanel is null ? ProbeAsync(root, job, token) : Task.FromResult<PreparedYoutubeSource?>(fromPanel),
            (fromPanel is null ? now : hint!.ObservedAt) + LifetimeMs);
    }

    private static async Task<PreparedYoutubeSource?> ProbeAsync(string root, DownloadJob job, CancellationToken token)
    {
        try { return await YoutubeDownload.PrepareAsync(root, job, token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or OperationCanceledException or Win32Exception or System.Text.Json.JsonException or OverflowException)
        {
            // A failed advance lookup is retried by the normal download path after confirmation.
            return null;
        }
    }

    private static bool Fresh(long observed, long now) => observed >= now - LifetimeMs && observed <= now;

    internal static PreparedYoutubeSource? FromHint(DownloadJob job, MediaSourceEstimate? hint, long now)
    {
        if (hint is not { SourceBytes: > 0 and <= (1L << 50) } || !Fresh(hint.ObservedAt, now) ||
            job.SelectedMediaTracks is not null || job.UsesNativeStream)
            return null;
        bool mp3 = job.Container == "mp3";
        bool needsMusic = mp3 && YoutubeTools.IsMusicPage(job.Url);
        if (mp3 && hint.DurationSeconds is not (> 0 and <= 8640000) ||
            needsMusic && hint.Music is not { IsValid: true } ||
            !mp3 && job.VideoId.Length == 0 && !YoutubeTools.IsSourceAudio(job.Container))
            return null;
        long? mp3Bytes = mp3 ? checked((long)Math.Ceiling(hint.DurationSeconds!.Value * job.AudioBitrate * 125)) : null;
        return new(YoutubeDownload.SelectFormat(job), hint.SourceBytes, mp3Bytes, needsMusic ? hint.Music : null, [], [], FromPanel: true);
    }
}

public static partial class YoutubeDownload
{
    internal static string SelectFormat(DownloadJob job) =>
        YoutubeTools.FormatSelector(job.VideoHeight, job.Container, job.AudioBitrate, job.VideoId, job.AudioId);

    internal static async Task<PreparedYoutubeSource> PrepareAsync(string root, DownloadJob job, CancellationToken token)
    {
        string format = SelectFormat(job);
        var selected = job.SelectedMediaTracks;
        MediaTrackOption[] audio = [], subtitles = [];
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
        lookup.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            if (selected is not null)
                (format, audio, subtitles) = await YoutubeTools.ResolveExtraTracksAsync(root, job.Url, job.VideoHeight,
                    job.VideoId, job.AudioId, selected, lookup.Token, job.StreamMime, job.SourcePage);
            var size = await YoutubeTools.EstimateSizeAsync(root, job.Url, format, job.AudioBitrate, lookup.Token,
                job.StreamMime, job.SourcePage, multiAudio: selected is not null);
            return new(format, size.SourceBytes, size.Mp3Bytes, size.Music, audio, subtitles);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new IOException("Medya boyutu sorgusu zaman aşımına uğradı. Devam Et ile yeniden deneyin."); }
    }
}
