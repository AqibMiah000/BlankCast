using System;
using System.Collections.Generic;
using BlankCast.App.Interop;

namespace BlankCast.App.Input;

public readonly record struct NormalizedPoint(double X, double Y, bool InsideVideo);
public readonly record struct VideoViewportRect(double X, double Y, double Width, double Height);

/// <summary>
/// Maps Win32 viewport coordinates (accounting for letterboxing/pillarboxing, DPI scaling,
/// and Portrait/Landscape rotation) and keyboard/shortcut events into sub-5ms BLE HID reports.
/// </summary>
public sealed class ViewportInputMapper
{
    private readonly IHidTransport _hid;
    private readonly List<byte> _pressedKeys = new(6);

    private double _viewportWidth = 1280;
    private double _viewportHeight = 720;
    private double _dpiScale = 1.0;
    private int _streamWidth = 1170;
    private int _streamHeight = 2532;
    private int _rotationDegrees = 0;
    private bool _aspectFill = false;

    private bool _hasLastPointer;
    private double _lastNormX;
    private double _lastNormY;
    private double _accumDx;
    private double _accumDy;
    private HidDescriptors.MouseButtons _buttons = HidDescriptors.MouseButtons.None;

    // Sensitivity scale from normalized [0..1] viewport delta into relative HID mouse counts
    public double PointerScaleX { get; set; } = 900.0;
    public double PointerScaleY { get; set; } = 900.0;
    public bool Enabled { get; set; } = true;

    public ViewportInputMapper(IHidTransport hidTransport)
    {
        _hid = hidTransport ?? throw new ArgumentNullException(nameof(hidTransport));
    }

    public void UpdateViewport(double widthPx, double heightPx, double dpiScale)
    {
        _viewportWidth = Math.Max(1.0, widthPx);
        _viewportHeight = Math.Max(1.0, heightPx);
        _dpiScale = Math.Max(0.5, dpiScale);
    }

    public void UpdateStreamFormat(int streamWidth, int streamHeight, int rotationDegrees, bool aspectFill)
    {
        if (streamWidth > 0) _streamWidth = streamWidth;
        if (streamHeight > 0) _streamHeight = streamHeight;
        _rotationDegrees = ((rotationDegrees % 360) + 360) % 360;
        _aspectFill = aspectFill;
    }

    public VideoViewportRect ComputeActiveVideoRect()
    {
        bool swapped = (_rotationDegrees == 90 || _rotationDegrees == 270) && (_streamWidth < _streamHeight);
        double srcW = swapped ? _streamHeight : _streamWidth;
        double srcH = swapped ? _streamWidth : _streamHeight;

        double srcAspect = srcW / Math.Max(1.0, srcH);
        double dstAspect = _viewportWidth / Math.Max(1.0, _viewportHeight);

        if (_aspectFill)
        {
            if (dstAspect > srcAspect)
            {
                double h = _viewportWidth / srcAspect;
                return new VideoViewportRect(0, (_viewportHeight - h) * 0.5, _viewportWidth, h);
            }
            else
            {
                double w = _viewportHeight * srcAspect;
                return new VideoViewportRect((_viewportWidth - w) * 0.5, 0, w, _viewportHeight);
            }
        }
        else
        {
            // Letterboxing / Pillarboxing (Fit)
            if (dstAspect > srcAspect)
            {
                double w = _viewportHeight * srcAspect;
                return new VideoViewportRect((_viewportWidth - w) * 0.5, 0, w, _viewportHeight);
            }
            else
            {
                double h = _viewportWidth / srcAspect;
                return new VideoViewportRect(0, (_viewportHeight - h) * 0.5, _viewportWidth, h);
            }
        }
    }

    public NormalizedPoint MapToNormalizedVideo(double clientXPx, double clientYPx)
    {
        var rect = ComputeActiveVideoRect();
        double nx = (clientXPx - rect.X) / Math.Max(1.0, rect.Width);
        double ny = (clientYPx - rect.Y) / Math.Max(1.0, rect.Height);
        bool inside = nx >= 0.0 && nx <= 1.0 && ny >= 0.0 && ny <= 1.0;

        nx = Math.Clamp(nx, 0.0, 1.0);
        ny = Math.Clamp(ny, 0.0, 1.0);

        return _rotationDegrees switch
        {
            90 => new NormalizedPoint(ny, 1.0 - nx, inside),
            180 => new NormalizedPoint(1.0 - nx, 1.0 - ny, inside),
            270 => new NormalizedPoint(1.0 - ny, nx, inside),
            _ => new NormalizedPoint(nx, ny, inside)
        };
    }

    public void OnMouseMove(double clientXPx, double clientYPx)
    {
        if (!Enabled) return;

        var norm = MapToNormalizedVideo(clientXPx, clientYPx);
        if (!_hasLastPointer)
        {
            _hasLastPointer = true;
            _lastNormX = norm.X;
            _lastNormY = norm.Y;
            return;
        }

        // Convert normalized delta (weighted by DPI-independent stream ratio) to HID counts
        double dpiNormFactor = 1.0 / Math.Max(1.0, _dpiScale * 0.25 + 0.75);
        _accumDx += (norm.X - _lastNormX) * PointerScaleX * dpiNormFactor;
        _accumDy += (norm.Y - _lastNormY) * PointerScaleY * dpiNormFactor;

        _lastNormX = norm.X;
        _lastNormY = norm.Y;

        short dx = (short)Math.Clamp((int)Math.Truncate(_accumDx), short.MinValue, short.MaxValue);
        short dy = (short)Math.Clamp((int)Math.Truncate(_accumDy), short.MinValue, short.MaxValue);

        if (dx != 0 || dy != 0)
        {
            _accumDx -= dx;
            _accumDy -= dy;
            _hid.EnqueueMouseReport(HidDescriptors.BuildMouseReport(_buttons, dx, dy));
        }
    }

    public void OnLeftButtonDown(double clientXPx, double clientYPx)
    {
        if (!Enabled) return;
        OnMouseMove(clientXPx, clientYPx);
        _buttons |= HidDescriptors.MouseButtons.Left;
        _hid.EnqueueMouseReport(HidDescriptors.BuildMouseReport(_buttons, 0, 0));
    }

    public void OnLeftButtonUp(double clientXPx, double clientYPx)
    {
        if (!Enabled) return;
        OnMouseMove(clientXPx, clientYPx);
        _buttons &= ~HidDescriptors.MouseButtons.Left;
        _hid.EnqueueMouseReport(HidDescriptors.BuildMouseReport(_buttons, 0, 0));
    }

    /// <summary>
    /// Right-click maps to iOS Home / Back gesture via Consumer Control AC Back + release.
    /// </summary>
    public void OnRightButtonDown()
    {
        if (!Enabled) return;
        SendConsumerTap(HidDescriptors.ConsumerAcBack);
    }

    public void OnMouseWheel(int wheelDelta, bool horizontal)
    {
        if (!Enabled || wheelDelta == 0) return;
        // Standard Windows WHEEL_DELTA = 120
        int steps = Math.Clamp(wheelDelta / 30, -127, 127);
        if (steps == 0) steps = wheelDelta > 0 ? 1 : -1;

        sbyte v = horizontal ? (sbyte)0 : (sbyte)steps;
        sbyte h = horizontal ? (sbyte)steps : (sbyte)0;
        _hid.EnqueueMouseReport(HidDescriptors.BuildMouseReport(_buttons, 0, 0, v, h));
    }

    public void OnKeyEvent(int virtualKey, bool isKeyDown, bool winHeld, bool ctrlHeld, bool shiftHeld, bool altHeld)
    {
        if (!Enabled) return;

        // Escape -> iOS Home / Back when no modifiers are held
        if (isKeyDown && virtualKey == 0x1B && !winHeld && !ctrlHeld && !shiftHeld && !altHeld)
        {
            SendConsumerTap(HidDescriptors.ConsumerAcHome);
            return;
        }

        // Win+H -> Cmd+H (iOS Home)
        if (isKeyDown && winHeld && virtualKey == 0x48)
        {
            SendConsumerTap(HidDescriptors.ConsumerAcHome);
            return;
        }

        // Win+Space -> Cmd+Space (iOS Spotlight Search)
        if (isKeyDown && winHeld && virtualKey == 0x20)
        {
            SendConsumerTap(HidDescriptors.ConsumerAcSearch);
            return;
        }

        var mods = HidDescriptors.KeyboardModifiers.None;
        if (shiftHeld) mods |= HidDescriptors.KeyboardModifiers.LeftShift;
        if (altHeld) mods |= HidDescriptors.KeyboardModifiers.LeftAlt;
        // Map Windows Ctrl shortcuts (Ctrl+C/V/X/A/Z) OR Win key to iOS Cmd (LeftGui)
        if (ctrlHeld || winHeld) mods |= HidDescriptors.KeyboardModifiers.LeftGui;

        if (HidDescriptors.IsModifierVirtualKey(virtualKey, out _))
        {
            _hid.EnqueueKeyboardReport(HidDescriptors.BuildKeyboardReport(mods, _pressedKeys));
            return;
        }

        byte hidUsage = HidDescriptors.VirtualKeyToHidUsage(virtualKey);
        if (hidUsage == 0) return;

        if (isKeyDown)
        {
            if (!_pressedKeys.Contains(hidUsage) && _pressedKeys.Count < 6)
            {
                _pressedKeys.Add(hidUsage);
            }
        }
        else
        {
            _pressedKeys.Remove(hidUsage);
        }

        _hid.EnqueueKeyboardReport(HidDescriptors.BuildKeyboardReport(mods, _pressedKeys));
    }

    public void ResetState()
    {
        _hasLastPointer = false;
        _accumDx = 0;
        _accumDy = 0;
        _buttons = HidDescriptors.MouseButtons.None;
        _pressedKeys.Clear();
        _hid.EnqueueMouseReport(HidDescriptors.BuildMouseReport(HidDescriptors.MouseButtons.None, 0, 0));
        _hid.EnqueueKeyboardReport(HidDescriptors.BuildKeyboardReport(HidDescriptors.KeyboardModifiers.None, _pressedKeys));
    }

    private void SendConsumerTap(ushort usage)
    {
        _hid.EnqueueConsumerReport(HidDescriptors.BuildConsumerReport(usage));
        _hid.EnqueueConsumerReport(HidDescriptors.BuildConsumerReport(0));
    }
}
