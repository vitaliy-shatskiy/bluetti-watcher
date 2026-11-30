// Frame layout ported from bluetti-bt-lib 0.1.8 (registers/DeviceRegister.py, registers/ReadableRegisters.py),
// https://github.com/Patrick762/bluetti-bt-lib, under this notice:
//
// MIT License
//
// Copyright (c) 2025 Patrick762
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

using System.Globalization;

namespace BluettiWatcher.Io.Ble;

/// <summary>
/// READ ONLY, FOREVER: the only Modbus frame this program can build is function 0x03 (read holding registers), and never
/// over a control register (2000 and up). There is no write, pairing, protection-level or encryption code.
/// </summary>
internal static class ModbusRead
{
    public const byte UnitId = 0x01;
    public const byte ReadHoldingRegisters = 0x03;
    /// <summary>The first control register: V1 (UPS mode 3001, AC switch 3007, power off 3060...) and V2 (AC switch 2011, DC 2012, eco 2014-2021) switches all lie at or above it, while no read field does (V1 maps end at register 88, V2 below 2000): never read, never written.</summary>
    public const int ControlRegisterFloor = 2000;
    /// <summary>The most registers one request asks for.</summary>
    public const int MaxQuantity = 32;

    public static ReadRequest Request(int start, int quantity) => ReadRequest.Of(start, quantity);

    /// <summary>The encoder itself; any function code but 0x03 is refused, as is any range reaching the control registers.</summary>
    internal static byte[] Encode(byte function, int start, int quantity)
    {
        if (function != ReadHoldingRegisters)
            throw new ArgumentOutOfRangeException(nameof(function), function, "read only: the only Modbus function is 0x03 (read holding registers)");
        if (quantity is < 1 or > MaxQuantity)
            throw new ArgumentOutOfRangeException(nameof(quantity), quantity, string.Create(CultureInfo.InvariantCulture, $"1 to {MaxQuantity} registers"));
        if (start < 0 || start + quantity > ControlRegisterFloor)
            throw new ArgumentOutOfRangeException(nameof(start), start, string.Create(CultureInfo.InvariantCulture, $"read only: registers {ControlRegisterFloor} and up are never touched"));
        var frame = new byte[8];
        frame[0] = UnitId;
        frame[1] = function;
        // Big-endian and CRC bytes: each cast keeps the low 8 bits on purpose.
        frame[2] = unchecked((byte)(start >> 8));
        frame[3] = unchecked((byte)start);
        frame[4] = unchecked((byte)(quantity >> 8));
        frame[5] = unchecked((byte)quantity);
        ushort crc = ModbusCrc.Compute(frame.AsSpan(0, 6));
        frame[6] = unchecked((byte)crc);
        frame[7] = unchecked((byte)(crc >> 8));
        return frame;
    }
}
