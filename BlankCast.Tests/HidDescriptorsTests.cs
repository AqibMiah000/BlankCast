using BlankCast.App.Input;
using Xunit;

namespace BlankCast.Tests;

public sealed class HidDescriptorsTests
{
    [Fact]
    public void CompositeReportMap_ContainsAllThreeReportIds()
    {
        byte[] map = HidDescriptors.CompositeReportMap;
        Assert.NotEmpty(map);

        // Verify Report ID tags 0x85 0x01, 0x85 0x02, 0x85 0x03 exist in descriptor
        bool has1 = false, has2 = false, has3 = false;
        for (int i = 0; i < map.Length - 1; i++)
        {
            if (map[i] == 0x85)
            {
                if (map[i + 1] == HidDescriptors.MouseReportId) has1 = true;
                if (map[i + 1] == HidDescriptors.KeyboardReportId) has2 = true;
                if (map[i + 1] == HidDescriptors.ConsumerReportId) has3 = true;
            }
        }
        Assert.True(has1 && has2 && has3);
    }

    [Fact]
    public void VirtualKeyMapping_CoversLettersDigitsAndNavigation()
    {
        Assert.Equal(0x04, HidDescriptors.VirtualKeyToHidUsage('A'));
        Assert.Equal(0x1D, HidDescriptors.VirtualKeyToHidUsage('Z'));
        Assert.Equal(0x1E, HidDescriptors.VirtualKeyToHidUsage('1'));
        Assert.Equal(0x27, HidDescriptors.VirtualKeyToHidUsage('0'));
        Assert.Equal(0x28, HidDescriptors.VirtualKeyToHidUsage(0x0D)); // Enter
        Assert.Equal(0x2C, HidDescriptors.VirtualKeyToHidUsage(0x20)); // Space
    }
}
