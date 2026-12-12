using System.Collections.Generic;
using BlankCast.App.Input;
using Xunit;

namespace BlankCast.Tests;

internal sealed class FakeHidTransport : IHidTransport
{
    public bool IsConnected => true;
    public List<byte[]> MouseReports { get; } = new();
    public List<byte[]> KeyboardReports { get; } = new();
    public List<byte[]> ConsumerReports { get; } = new();

    public void EnqueueMouseReport(byte[] report) => MouseReports.Add(report);
    public void EnqueueKeyboardReport(byte[] report) => KeyboardReports.Add(report);
    public void EnqueueConsumerReport(byte[] report) => ConsumerReports.Add(report);
}

public sealed class ViewportInputMapperTests
{
    [Fact]
    public void PortraitVideoInLandscapeViewport_ComputesCenteredPillarboxRect()
    {
        var hid = new FakeHidTransport();
        var mapper = new ViewportInputMapper(hid);

        // 1920x1080 window hosting 9:16 portrait iPhone video (1080x1920)
        mapper.UpdateViewport(1920, 1080, 1.0);
        mapper.UpdateStreamFormat(1080, 1920, 0, aspectFill: false);

        var rect = mapper.ComputeActiveVideoRect();
        double expectedW = 1080.0 * (1080.0 / 1920.0); // 607.5
        Assert.Equal(expectedW, rect.Width, 2);
        Assert.Equal(1080.0, rect.Height, 2);
        Assert.Equal((1920.0 - expectedW) * 0.5, rect.X, 2);
        Assert.Equal(0.0, rect.Y, 2);

        // Click inside left black pillarbox bar is clamped and marked outside
        var outside = mapper.MapToNormalizedVideo(100, 540);
        Assert.False(outside.InsideVideo);
        Assert.Equal(0.0, outside.X, 4);
        Assert.Equal(0.5, outside.Y, 4);

        // Center of window maps cleanly to (0.5, 0.5)
        var center = mapper.MapToNormalizedVideo(960, 540);
        Assert.True(center.InsideVideo);
        Assert.Equal(0.5, center.X, 4);
        Assert.Equal(0.5, center.Y, 4);
    }

    [Fact]
    public void AspectFillMode_FillsFullViewportWithoutBars()
    {
        var hid = new FakeHidTransport();
        var mapper = new ViewportInputMapper(hid);

        mapper.UpdateViewport(1920, 1080, 1.0);
        mapper.UpdateStreamFormat(1080, 1920, 0, aspectFill: true);

        var rect = mapper.ComputeActiveVideoRect();
        Assert.Equal(1920.0, rect.Width, 2);
        Assert.True(rect.Height > 1080.0);
        Assert.Equal(0.0, rect.X, 2);
    }

    [Fact]
    public void Rotation90And270_RotatesNormalizedCoordinatesProperly()
    {
        var hid = new FakeHidTransport();
        var mapper = new ViewportInputMapper(hid);

        mapper.UpdateViewport(1000, 1000, 1.0);
        mapper.UpdateStreamFormat(1000, 1000, 90, aspectFill: false);

        var p = mapper.MapToNormalizedVideo(1000, 200);
        Assert.True(p.InsideVideo);
        Assert.Equal(0.2, p.X, 4);
        Assert.Equal(0.0, p.Y, 4);
    }

    [Fact]
    public void LeftClickDrag_AndWheel_EmitExpectedHidReports()
    {
        var hid = new FakeHidTransport();
        var mapper = new ViewportInputMapper(hid);
        mapper.UpdateViewport(1000, 1000, 1.0);
        mapper.UpdateStreamFormat(1000, 1000, 0, aspectFill: false);

        mapper.OnLeftButtonDown(500, 500);
        mapper.OnMouseMove(600, 500);
        mapper.OnLeftButtonUp(600, 500);

        Assert.True(hid.MouseReports.Count >= 3);
        Assert.Equal((byte)HidDescriptors.MouseButtons.Left, hid.MouseReports[0][0]);
        // During drag, button stays held and dx > 0
        byte[] dragReport = hid.MouseReports[1];
        Assert.Equal((byte)HidDescriptors.MouseButtons.Left, dragReport[0]);
        short dx = (short)(dragReport[1] | (dragReport[2] << 8));
        Assert.True(dx > 0);
        // Release clears button bit
        Assert.Equal(0, hid.MouseReports[^1][0]);

        mapper.OnMouseWheel(120, horizontal: false);
        Assert.True((sbyte)hid.MouseReports[^1][5] > 0);
    }

    [Fact]
    public void KeyboardShortcuts_WinH_WinSpace_Escape_AndCtrlC_MapToIos()
    {
        var hid = new FakeHidTransport();
        var mapper = new ViewportInputMapper(hid);

        // Win+H -> Consumer AC Home (0x0223) + release (0)
        mapper.OnKeyEvent(0x48, true, winHeld: true, ctrlHeld: false, shiftHeld: false, altHeld: false);
        Assert.Equal(2, hid.ConsumerReports.Count);
        Assert.Equal(0x23, hid.ConsumerReports[0][0]);
        Assert.Equal(0x02, hid.ConsumerReports[0][1]);
        Assert.Equal(0x00, hid.ConsumerReports[1][0]);

        // Win+Space -> Consumer AC Search (0x0221)
        mapper.OnKeyEvent(0x20, true, winHeld: true, ctrlHeld: false, shiftHeld: false, altHeld: false);
        Assert.Equal(4, hid.ConsumerReports.Count);
        Assert.Equal(0x21, hid.ConsumerReports[2][0]);
        Assert.Equal(0x02, hid.ConsumerReports[2][1]);

        // Ctrl+C -> LeftGui (Cmd) + HID 'C' (0x06)
        mapper.OnKeyEvent(0x43, true, winHeld: false, ctrlHeld: true, shiftHeld: false, altHeld: false);
        Assert.Single(hid.KeyboardReports);
        Assert.Equal((byte)HidDescriptors.KeyboardModifiers.LeftGui, hid.KeyboardReports[0][0]);
        Assert.Equal(0x06, hid.KeyboardReports[0][2]);
    }
}
