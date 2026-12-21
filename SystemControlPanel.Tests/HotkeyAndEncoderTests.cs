using System.IO;
using System.Windows.Media.Imaging;
using SystemControlPanel.Application.Input;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Infrastructure.Capture;

namespace SystemControlPanel.Tests;

public sealed class HotkeyGestureTests
{
    [Fact]
    public void TryParse_DefaultsAreValidAndCanonical()
    {
        Assert.True(HotkeyGesture.TryParse("Ctrl+Alt+1", out var gesture, out _));
        Assert.NotNull(gesture);
        Assert.Equal("Ctrl+Alt+1", gesture!.ToDisplayString());
        Assert.Equal((uint)0x31, gesture.VirtualKey);
        Assert.Equal(HotkeyGesture.ModControl | HotkeyGesture.ModAlt, gesture.Modifiers);

        Assert.True(HotkeyGesture.TryParse("ctrl+alt+2", out var listening, out _));
        Assert.True(HotkeyGesture.TryParse("CTRL+ALT+3", out var panel, out _));
        Assert.Equal("Ctrl+Alt+2", listening!.ToDisplayString());
        Assert.Equal("Ctrl+Alt+3", panel!.ToDisplayString());
    }

    [Fact]
    public void TryParse_OrdersModifiersAndNormalizesKeyName()
    {
        Assert.True(HotkeyGesture.TryParse("shift+win+alt+ctrl+f12", out var gesture, out _));

        Assert.Equal("Ctrl+Alt+Shift+Win+F12", gesture!.ToDisplayString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+Alt")]
    [InlineData("A")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+Alt+Ё")]
    [InlineData("Ctrl+Alt+NumLock")]
    public void TryParse_RejectsInvalidCombinations(string? text)
    {
        Assert.False(HotkeyGesture.TryParse(text, out var gesture, out var error));
        Assert.Null(gesture);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void TryParse_SupportsNamedKeys()
    {
        Assert.True(HotkeyGesture.TryParse("Ctrl+Shift+Space", out var gesture, out _));

        Assert.Equal("Ctrl+Shift+Space", gesture!.ToDisplayString());
        Assert.Equal((uint)0x20, gesture.VirtualKey);

        Assert.True(HotkeyGesture.TryParse("ctrl+alt+up", out var scrollUp, out _));
        Assert.True(HotkeyGesture.TryParse("Ctrl+Alt+Down", out var scrollDown, out _));
        Assert.Equal("Ctrl+Alt+Up", scrollUp!.ToDisplayString());
        Assert.Equal("Ctrl+Alt+Down", scrollDown!.ToDisplayString());
        Assert.Equal((uint)0x26, scrollUp.VirtualKey);
        Assert.Equal((uint)0x28, scrollDown.VirtualKey);
    }
}

public sealed class WpfImageEncoderTests
{
    [Fact]
    public void Encode_ScalesLongSideAndBuildsThumbnail()
    {
        const int width = 800;
        const int height = 600;
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 30;       // B
            pixels[i + 1] = 20;   // G
            pixels[i + 2] = 10;   // R
            pixels[i + 3] = 255;  // A
        }

        var encoded = new WpfImageEncoder().Encode(new RawScreenFrame(pixels, width, height), maxLongSide: 400);

        Assert.Equal(400, encoded.Width);
        Assert.Equal(300, encoded.Height);
        Assert.True(encoded.PngBytes.Length > 100);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, encoded.PngBytes.Take(4).ToArray());
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, encoded.ThumbnailPngBytes.Take(4).ToArray());

        using var stream = new MemoryStream(encoded.ThumbnailPngBytes);
        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        Assert.Equal(320, frame.PixelWidth);
        Assert.Equal(240, frame.PixelHeight);
    }

    [Fact]
    public void Encode_DoesNotUpscaleSmallFrame()
    {
        var pixels = new byte[100 * 50 * 4];
        for (var i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }

        var encoded = new WpfImageEncoder().Encode(new RawScreenFrame(pixels, 100, 50), maxLongSide: 1920);

        Assert.Equal(100, encoded.Width);
        Assert.Equal(50, encoded.Height);
    }

    [Fact]
    public void Encode_RejectsBuffersOfWrongSize()
    {
        var frame = new RawScreenFrame(new byte[10], 100, 100);

        Assert.Throws<ArgumentException>(() => new WpfImageEncoder().Encode(frame, 400));
    }
}
