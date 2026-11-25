using Vortice.MediaFoundation;

namespace Kirinuki.Recording;

/// <summary>Test seam for the harness; the interop itself stays internal.</summary>
public static class InteropAccess
{
    public static void Seek(IMFSourceReader reader, TimeSpan position) => Interop.Seek(reader, position);
}
