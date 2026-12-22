namespace IPC.Plc.Drivers.Native;

// Parse ASCII protocol fields directly from the packet or address on .NET Framework.
internal static class NativeText
{
    internal static bool TryDecimal(ReadOnlySpan<char> text, out int value)
    {
        value = 0;
        int number = 0;
        foreach (char c in text)
        {
            int digit = c - '0';
            if (digit is < 0 or > 9 || number > (int.MaxValue - digit) / 10) return false;
            number = number * 10 + digit;
        }
        value = number;
        return !text.IsEmpty;
    }

    internal static bool TryDecimalUInt16(ReadOnlySpan<char> text, out ushort value)
    {
        value = 0;
        if (!TryDecimal(text, out int number) || number > ushort.MaxValue) return false;
        value = (ushort)number;
        return true;
    }

    internal static int HexDigit(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'A' and <= 'F' => c - 'A' + 10,
        >= 'a' and <= 'f' => c - 'a' + 10,
        _ => -1
    };

    internal static bool TryHex(ReadOnlySpan<char> text, out uint value)
    {
        value = 0;
        uint number = 0;
        foreach (char c in text)
        {
            int digit = HexDigit(c);
            if (digit < 0 || number > 0x0fffffff) return false;
            number = (number << 4) | (uint)digit;
        }
        value = number;
        return !text.IsEmpty;
    }

    internal static bool TryHexByte(ReadOnlySpan<byte> bytes, out byte value)
    {
        value = 0;
        if (bytes.Length != 2) return false;
        int high = HexDigit((char)bytes[0]), low = HexDigit((char)bytes[1]);
        if (high < 0 || low < 0) return false;
        value = (byte)((high << 4) | low);
        return true;
    }

    internal static bool TryHexByte(ReadOnlySpan<char> text, out byte value)
    {
        value = 0;
        if (text.Length != 2 || !TryHex(text, out var number)) return false;
        value = (byte)number;
        return true;
    }

    internal static bool IsOctal(ReadOnlySpan<char> digits)
    {
        foreach (char c in digits)
            if (c is < '0' or > '7') return false;
        return !digits.IsEmpty;
    }

    internal static bool IsAscii(ReadOnlySpan<byte> bytes, byte min = 0, byte max = 127)
    {
        foreach (byte b in bytes)
            if (b < min || b > max) return false;
        return true;
    }
}
