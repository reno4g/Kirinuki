using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Kirinuki.Recording;

/// <summary>Small helpers shared by the Media Foundation readers and writers.</summary>
internal static class Mp4Io
{
    /// <summary>
    /// ReadSample reports real stream indexes, not the "first video/audio" shorthands, so
    /// the actual ones are looked up once up front.
    /// </summary>
    public static (int? Video, int? Audio) FindStreams(IMFSourceReader reader)
    {
        int? video = null;
        int? audio = null;
        for (var index = 0; index < 16 && (video is null || audio is null); index++)
        {
            IMFMediaType type;
            try
            {
                type = reader.GetNativeMediaType(index, 0);
            }
            catch (SharpGenException)
            {
                break;
            }
            using (type)
            {
                var major = type.MajorType;
                if (video is null && major == MediaTypeGuids.Video) video = index;
                else if (audio is null && major == MediaTypeGuids.Audio) audio = index;
            }
        }
        return (video, audio);
    }

    public static bool IsKeyFrame(IMFSample sample)
    {
        // A missing attribute means "not a key frame"; Vortice leaves the value untouched
        // when the lookup fails, so the result has to be checked.
        var found = sample.GetUInt32(SampleAttributeKeys.CleanPoint, out var cleanPoint);
        return found.Success && cleanPoint != 0;
    }

    /// <summary>A sink writer that copies compressed samples straight through.</summary>
    public static IMFSinkWriter CreatePassthroughWriter(string destinationPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);
        using var attributes = MediaFactory.MFCreateAttributes(1);
        // Samples are copied compressed; no converter should get in the way.
        attributes.Set(SinkWriterAttributeKeys.ReadwriteDisableConverters, 1u);
        return MediaFactory.MFCreateSinkWriterFromURL(destinationPath, null, attributes);
    }
}

internal static class MediaFoundationRuntime
{
    private static bool _started;
    private static readonly object Gate = new();

    public static void Startup()
    {
        lock (Gate)
        {
            if (_started) return;
            MediaFactory.MFStartup(false).CheckError();
            _started = true;
        }
    }
}
