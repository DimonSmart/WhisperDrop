using System;
using System.Runtime.InteropServices;
using WhisperDrop.Dictation;
using Xunit;

namespace WhisperDrop.Tests;

public sealed class WindowsTextInputTargetTests
{
    [Fact]
    public void Unicode_packets_preserve_full_utf16_code_units_and_native_layout()
    {
        Assert.Equal(40, Marshal.SizeOf<WindowsTextInputTarget.Input>());
        Assert.Equal(8, Marshal.OffsetOf<WindowsTextInputTarget.Input>("Keyboard").ToInt32());
        Assert.Equal(2, Marshal.OffsetOf<WindowsTextInputTarget.KeyboardInput>("Scan").ToInt32());
        Assert.Equal(4, Marshal.OffsetOf<WindowsTextInputTarget.KeyboardInput>("Flags").ToInt32());

        const string text = "AñЖ😀";
        var packets = WindowsTextInputTarget.BuildInputs(text);
        Assert.Equal(text.Length * 2, packets.Length);

        var buffer = Marshal.AllocHGlobal(40);
        try
        {
            for (var i = 0; i < packets.Length; i++)
            {
                Marshal.StructureToPtr(packets[i], buffer, false);
                Assert.Equal(1, Marshal.ReadInt32(buffer));
                Assert.Equal(0, Marshal.ReadInt16(buffer, 8));
                Assert.Equal((ushort)text[i / 2], unchecked((ushort)Marshal.ReadInt16(buffer, 10)));
                Assert.Equal(i % 2 == 0 ? 4 : 6, Marshal.ReadInt32(buffer, 12));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\r")]
    [InlineData("\n")]
    public void Newline_is_one_enter_key_pair(string newline)
    {
        var packets = WindowsTextInputTarget.BuildInputs(newline);
        Assert.Equal(2, packets.Length);
        Assert.Equal((ushort)0x0D, packets[0].Keyboard.VirtualKey);
        Assert.Equal((ushort)0x0D, packets[1].Keyboard.VirtualKey);
        Assert.Equal(0u, packets[0].Keyboard.Flags);
        Assert.Equal(2u, packets[1].Keyboard.Flags);
    }
}
