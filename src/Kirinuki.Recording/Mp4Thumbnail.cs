using System.Windows.Media;
using System.Windows.Media.Imaging;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Kirinuki.Recording;

/// <summary>Pulls a single frame out of an MP4 so recordings can show a thumbnail.</summary>
public static unsafe class Mp4Thumbnail
{
    private static readonly TimeSpan DefaultPosition = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Decodes one frame near <paramref name="position"/> (or the first frame for short
    /// clips). Returns null when the file cannot be decoded.
    /// </summary>
    public static BitmapSource? TryExtract(string path, TimeSpan? position = null)
    {
        try
        {
            MediaFoundationRuntime.Startup();
            using var attributes = MediaFactory.MFCreateAttributes(1);
            attributes.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1u);
            using var reader = MediaFactory.MFCreateSourceReaderFromURL(path, attributes);

            reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

            using var outputType = MediaFactory.MFCreateMediaType();
            outputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            outputType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
            reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, outputType);

            using var current = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream);
            current.GetUInt64(MediaTypeAttributeKeys.FrameSize, out var frameSize).CheckError();
            var width = (int)(frameSize >> 32);
            var height = (int)(frameSize & 0xFFFFFFFF);
            if (width <= 0 || height <= 0) return null;

            Seek(reader, position ?? DefaultPosition);

            using var sample = ReadVideoSample(reader);
            if (sample is null) return null;
            using var buffer = sample.ConvertToContiguousBuffer();
            buffer.Lock(out var data, out _, out var length);
            try
            {
                var stride = width * 4;
                if (length < stride * height) return null;
                var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, data, length, stride);
                bitmap.Freeze();
                return bitmap;
            }
            finally
            {
                buffer.Unlock();
            }
        }
        catch (Exception e) when (e is SharpGenException or InvalidCastException or IOException or NullReferenceException)
        {
            return null;
        }
    }

    private static void Seek(IMFSourceReader reader, TimeSpan position)
    {
        try
        {
            var durationTicks = Convert.ToInt64(
                reader.GetPresentationAttribute(SourceReaderIndex.MediaSource, PresentationDescriptionAttributeKeys.Duration).Value);
            // Short clips start at zero; anything else gets a frame a little way in, which
            // is more representative than a window still fading in.
            if (position.Ticks <= 0 || durationTicks <= position.Ticks * 2) return;
            Interop.Seek(reader, position);
        }
        catch (SharpGenException)
        {
            // Not seekable: the first frame will do.
        }
    }

    private static IMFSample? ReadVideoSample(IMFSourceReader reader)
    {
        for (var attempt = 0; attempt < 16; attempt++)
        {
            var sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None,
                out _, out var flags, out _);
            if (sample is not null) return sample;
            if (flags.HasFlag(SourceReaderFlag.EndOfStream)) return null;
        }
        return null;
    }
}
