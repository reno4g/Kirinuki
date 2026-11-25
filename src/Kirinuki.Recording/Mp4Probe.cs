using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Kirinuki.Recording;

public sealed record VideoInfo(TimeSpan Duration, int Width, int Height, bool HasAudio);

public static class Mp4Probe
{
    /// <summary>Reads duration and size from an MP4. Returns null when the file cannot be read.</summary>
    public static VideoInfo? TryRead(string path)
    {
        try
        {
            MediaFactory.MFStartup(false).CheckError();
            using var reader = MediaFactory.MFCreateSourceReaderFromURL(path, null);

            var durationTicks = Convert.ToInt64(
                reader.GetPresentationAttribute(SourceReaderIndex.MediaSource, PresentationDescriptionAttributeKeys.Duration).Value);
            var duration = TimeSpan.FromTicks(durationTicks);

            using var video = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream);
            video.GetUInt64(MediaTypeAttributeKeys.FrameSize, out var frameSize).CheckError();
            var width = (int)(frameSize >> 32);
            var height = (int)(frameSize & 0xFFFFFFFF);

            return new VideoInfo(duration, width, height, HasAudio(reader));
        }
        catch (Exception e) when (e is SharpGenException or InvalidCastException or NullReferenceException or IOException)
        {
            return null;
        }
    }

    private static bool HasAudio(IMFSourceReader reader)
    {
        try
        {
            using var audio = reader.GetCurrentMediaType(SourceReaderIndex.FirstAudioStream);
            return audio is not null;
        }
        catch (SharpGenException)
        {
            return false;
        }
    }
}
