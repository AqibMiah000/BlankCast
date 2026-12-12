using System;
using System.Collections.Generic;

namespace BlankCast.App.Input;

/// <summary>
/// USB/BLE HID-over-GATT Profile (HOGP) composite Report Map and packet encoders
/// for iOS/iPadOS AssistiveTouch Mouse + Standard Keyboard + Consumer Control.
/// </summary>
public static class HidDescriptors
{
    public const byte MouseReportId = 0x01;
    public const byte KeyboardReportId = 0x02;
    public const byte ConsumerReportId = 0x03;

    public const int MouseReportLength = 7;    // buttons(1) + dx(2) + dy(2) + wheel(1) + hwheel(1)
    public const int KeyboardReportLength = 8; // modifiers(1) + reserved(1) + keys[6]
    public const int ConsumerReportLength = 2; // usage(2)

    [Flags]
    public enum MouseButtons : byte
    {
        None = 0,
        Left = 1 << 0,
        Right = 1 << 1,
        Middle = 1 << 2
    }

    [Flags]
    public enum KeyboardModifiers : byte
    {
        None = 0,
        LeftCtrl = 1 << 0,
        LeftShift = 1 << 1,
        LeftAlt = 1 << 2,
        LeftGui = 1 << 3,   // Maps to Command (Cmd) on iOS
        RightCtrl = 1 << 4,
        RightShift = 1 << 5,
        RightAlt = 1 << 6,
        RightGui = 1 << 7
    }

    // Standard Consumer Control Usages (Usage Page 0x0C)
    public const ushort ConsumerAcSearch = 0x0221;
    public const ushort ConsumerAcHome = 0x0223;
    public const ushort ConsumerAcBack = 0x0224;
    public const ushort ConsumerPlayPause = 0x00CD;
    public const ushort ConsumerVolumeUp = 0x00E9;
    public const ushort ConsumerVolumeDown = 0x00EA;

    /// <summary>
    /// Composite HID Report Descriptor (Mouse ID=1, Keyboard ID=2, Consumer Control ID=3).
    /// Compatible natively with iOS/iPadOS HOGP without any companion app.
    /// </summary>
    public static readonly byte[] CompositeReportMap =
    {
        // --- Report ID 1: Relative Mouse with 3 buttons, 16-bit X/Y, V/H Wheel ---
        0x05, 0x01,       // Usage Page (Generic Desktop)
        0x09, 0x02,       // Usage (Mouse)
        0xA1, 0x01,       // Collection (Application)
        0x85, MouseReportId,
        0x09, 0x01,       //   Usage (Pointer)
        0xA1, 0x00,       //   Collection (Physical)
        0x05, 0x09,       //     Usage Page (Button)
        0x19, 0x01,       //     Usage Minimum (Button 1)
        0x29, 0x03,       //     Usage Maximum (Button 3)
        0x15, 0x00,       //     Logical Minimum (0)
        0x25, 0x01,       //     Logical Maximum (1)
        0x95, 0x03,       //     Report Count (3)
        0x75, 0x01,       //     Report Size (1)
        0x81, 0x02,       //     Input (Data, Variable, Absolute)
        0x95, 0x01,       //     Report Count (1)
        0x75, 0x05,       //     Report Size (5) padding
        0x81, 0x03,       //     Input (Constant)
        0x05, 0x01,       //     Usage Page (Generic Desktop)
        0x09, 0x30,       //     Usage (X)
        0x09, 0x31,       //     Usage (Y)
        0x16, 0x01, 0x80, //     Logical Minimum (-32767)
        0x26, 0xFF, 0x7F, //     Logical Maximum (32767)
        0x75, 0x10,       //     Report Size (16)
        0x95, 0x02,       //     Report Count (2)
        0x81, 0x06,       //     Input (Data, Variable, Relative)
        0x09, 0x38,       //     Usage (Wheel)
        0x15, 0x81,       //     Logical Minimum (-127)
        0x25, 0x7F,       //     Logical Maximum (127)
        0x75, 0x08,       //     Report Size (8)
        0x95, 0x01,       //     Report Count (1)
        0x81, 0x06,       //     Input (Data, Variable, Relative)
        0x05, 0x0C,       //     Usage Page (Consumer)
        0x0A, 0x38, 0x02, //     Usage (AC Pan)
        0x15, 0x81,       //     Logical Minimum (-127)
        0x25, 0x7F,       //     Logical Maximum (127)
        0x75, 0x08,       //     Report Size (8)
        0x95, 0x01,       //     Report Count (1)
        0x81, 0x06,       //     Input (Data, Variable, Relative)
        0xC0,             //   End Collection
        0xC0,             // End Collection

        // --- Report ID 2: Standard Boot-Compatible 6KRO Keyboard ---
        0x05, 0x01,       // Usage Page (Generic Desktop)
        0x09, 0x06,       // Usage (Keyboard)
        0xA1, 0x01,       // Collection (Application)
        0x85, KeyboardReportId,
        0x05, 0x07,       //   Usage Page (Keyboard/Keypad)
        0x19, 0xE0,       //   Usage Minimum (Left Control)
        0x29, 0xE7,       //   Usage Maximum (Right GUI)
        0x15, 0x00,       //   Logical Minimum (0)
        0x25, 0x01,       //   Logical Maximum (1)
        0x75, 0x01,       //   Report Size (1)
        0x95, 0x08,       //   Report Count (8)
        0x81, 0x02,       //   Input (Data, Variable, Absolute)
        0x95, 0x01,       //   Report Count (1)
        0x75, 0x08,       //   Report Size (8) reserved byte
        0x81, 0x01,       //   Input (Constant)
        0x95, 0x06,       //   Report Count (6)
        0x75, 0x08,       //   Report Size (8)
        0x15, 0x00,       //   Logical Minimum (0)
        0x26, 0xFF, 0x00, //   Logical Maximum (255)
        0x05, 0x07,       //   Usage Page (Keyboard/Keypad)
        0x19, 0x00,       //   Usage Minimum (0)
        0x29, 0xFF,       //   Usage Maximum (255)
        0x81, 0x00,       //   Input (Data, Array)
        0xC0,             // End Collection

        // --- Report ID 3: Consumer Control (iOS Home, Back, Search, Media) ---
        0x05, 0x0C,       // Usage Page (Consumer)
        0x09, 0x01,       // Usage (Consumer Control)
        0xA1, 0x01,       // Collection (Application)
        0x85, ConsumerReportId,
        0x15, 0x00,       //   Logical Minimum (0)
        0x26, 0xFF, 0x03, //   Logical Maximum (1023)
        0x19, 0x00,       //   Usage Minimum (0)
        0x2A, 0xFF, 0x03, //   Usage Maximum (1023)
        0x75, 0x10,       //   Report Size (16)
        0x95, 0x01,       //   Report Count (1)
        0x81, 0x00,       //   Input (Data, Array)
        0xC0              // End Collection
    };

    public static byte[] BuildMouseReport(MouseButtons buttons, short dx, short dy, sbyte wheel = 0, sbyte hWheel = 0)
    {
        return new byte[]
        {
            (byte)buttons,
            (byte)(dx & 0xFF),
            (byte)((dx >> 8) & 0xFF),
            (byte)(dy & 0xFF),
            (byte)((dy >> 8) & 0xFF),
            unchecked((byte)wheel),
            unchecked((byte)hWheel)
        };
    }

    public static byte[] BuildKeyboardReport(KeyboardModifiers modifiers, IReadOnlyList<byte> pressedKeys)
    {
        byte[] report = new byte[KeyboardReportLength];
        report[0] = (byte)modifiers;
        report[1] = 0x00;
        int count = Math.Min(6, pressedKeys.Count);
        for (int i = 0; i < count; i++)
        {
            report[2 + i] = pressedKeys[i];
        }
        return report;
    }

    public static byte[] BuildConsumerReport(ushort usage)
    {
        return new byte[]
        {
            (byte)(usage & 0xFF),
            (byte)((usage >> 8) & 0xFF)
        };
    }

    /// <summary>
    /// Maps a Windows Virtual Key (VK_*) code to a standard USB HID Keyboard Usage ID (Usage Page 0x07).
    /// Returns 0 if unmapped or if the key is a modifier handled separately.
    /// </summary>
    public static byte VirtualKeyToHidUsage(int vk)
    {
        // Letters A-Z (VK 0x41..0x5A -> HID 0x04..0x1D)
        if (vk >= 0x41 && vk <= 0x5A)
        {
            return (byte)(0x04 + (vk - 0x41));
        }

        // Top-row Digits 1-9 (VK 0x31..0x39 -> HID 0x1E..0x26), 0 (VK 0x30 -> HID 0x27)
        if (vk >= 0x31 && vk <= 0x39)
        {
            return (byte)(0x1E + (vk - 0x31));
        }
        if (vk == 0x30) return 0x27;

        // Function keys F1-F12 (VK 0x70..0x7B -> HID 0x3A..0x45)
        if (vk >= 0x70 && vk <= 0x7B)
        {
            return (byte)(0x3A + (vk - 0x70));
        }

        return vk switch
        {
            0x0D => 0x28, // Enter
            0x1B => 0x29, // Escape
            0x08 => 0x2A, // Backspace
            0x09 => 0x2B, // Tab
            0x20 => 0x2C, // Space
            0xBD => 0x2D, // - _
            0xBB => 0x2E, // = +
            0xDB => 0x2F, // [ {
            0xDD => 0x30, // ] }
            0xDC => 0x31, // \ |
            0xBA => 0x33, // ; :
            0xDE => 0x34, // ' "
            0xC0 => 0x35, // ` ~
            0xBC => 0x36, // , <
            0xBE => 0x37, // . >
            0xBF => 0x38, // / ?
            0x14 => 0x39, // Caps Lock
            0x2C => 0x46, // PrintScreen
            0x91 => 0x47, // ScrollLock
            0x13 => 0x48, // Pause
            0x2D => 0x49, // Insert
            0x24 => 0x4A, // Home
            0x21 => 0x4B, // PageUp
            0x2E => 0x4C, // Delete
            0x23 => 0x4D, // End
            0x22 => 0x4E, // PageDown
            0x27 => 0x4F, // RightArrow
            0x25 => 0x50, // LeftArrow
            0x28 => 0x51, // DownArrow
            0x26 => 0x52, // UpArrow
            _ => 0x00
        };
    }

    public static bool IsModifierVirtualKey(int vk, out KeyboardModifiers modifierBit)
    {
        modifierBit = vk switch
        {
            0xA2 or 0x11 => KeyboardModifiers.LeftCtrl,
            0xA3 => KeyboardModifiers.RightCtrl,
            0xA0 or 0x10 => KeyboardModifiers.LeftShift,
            0xA1 => KeyboardModifiers.RightShift,
            0xA4 or 0x12 => KeyboardModifiers.LeftAlt,
            0xA5 => KeyboardModifiers.RightAlt,
            0x5B => KeyboardModifiers.LeftGui,
            0x5C => KeyboardModifiers.RightGui,
            _ => KeyboardModifiers.None
        };
        return modifierBit != KeyboardModifiers.None;
    }
}
