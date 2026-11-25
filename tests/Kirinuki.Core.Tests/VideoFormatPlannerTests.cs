using Kirinuki.Core.Recording;

namespace Kirinuki.Core.Tests;

public class VideoFormatPlannerTests
{
    [Fact]
    public void Standard_keeps_the_source_size_and_frame_rate()
    {
        var format = VideoFormatPlanner.Plan(3440, 1440, VideoQuality.Standard, 30);

        Assert.Equal((3440, 1440, 30), (format.Width, format.Height, format.Fps));
    }

    [Fact]
    public void Scaled_halves_the_source_size()
    {
        var format = VideoFormatPlanner.Plan(3440, 1440, VideoQuality.Scaled, 30);

        Assert.Equal((1720, 720), (format.Width, format.Height));
    }

    [Theory]
    [InlineData(7680, 4320)]
    [InlineData(6880, 1440)]
    [InlineData(5120, 2880)]
    public void Sizes_beyond_the_encoder_limit_are_scaled_down_keeping_the_aspect_ratio(int width, int height)
    {
        var format = VideoFormatPlanner.Plan(width, height, VideoQuality.High, 30);

        Assert.True(format.Width <= VideoFormatPlanner.MaxDimension);
        Assert.True(format.Height <= VideoFormatPlanner.MaxDimension);
        Assert.Equal((double)width / height, (double)format.Width / format.Height, 0.01);
    }

    [Theory]
    [InlineData(1921, 1081)]
    [InlineData(3441, 1441)]
    public void Dimensions_are_always_even(int width, int height)
    {
        var format = VideoFormatPlanner.Plan(width, height, VideoQuality.Standard, 30);

        Assert.Equal(0, format.Width % 2);
        Assert.Equal(0, format.Height % 2);
    }

    [Fact]
    public void Higher_quality_means_a_higher_bitrate()
    {
        var high = VideoFormatPlanner.Plan(1920, 1080, VideoQuality.High, 30);
        var standard = VideoFormatPlanner.Plan(1920, 1080, VideoQuality.Standard, 30);

        Assert.True(high.BitrateBps > standard.BitrateBps);
    }

    [Fact]
    public void Bitrate_stays_within_the_supported_range()
    {
        var tiny = VideoFormatPlanner.Plan(320, 240, VideoQuality.Standard, 30);
        var huge = VideoFormatPlanner.Plan(4096, 4096, VideoQuality.High, 60);

        Assert.Equal(VideoFormatPlanner.MinBitrate, tiny.BitrateBps);
        Assert.Equal(VideoFormatPlanner.MaxBitrate, huge.BitrateBps);
    }

    [Fact]
    public void Size_estimate_matches_the_numbers_shown_to_the_user()
    {
        var standard = VideoFormatPlanner.Plan(3440, 1440, VideoQuality.Standard, 30);

        Assert.InRange(standard.MegabytesPerMinute, 30, 60);
    }

    [Fact]
    public void Invalid_input_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => VideoFormatPlanner.Plan(0, 1080, VideoQuality.Standard, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => VideoFormatPlanner.Plan(1920, 1080, VideoQuality.Standard, 0));
    }
}
