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


namespace BluettiWatcher.Io.Ble;

/// <summary>
/// One read of holding registers. Its constructor is private and takes no frame: the frame always comes from
/// <see cref="ModbusRead.Encode"/>, so a link can send nothing else.
/// </summary>
internal sealed class ReadRequest
{
    private ReadRequest(int start, int quantity)
    {
        _frame = ModbusRead.Encode(ModbusRead.ReadHoldingRegisters, start, quantity);
        Start = start;
        Quantity = quantity;
    }

    /// <summary>Only <see cref="ModbusRead.Request"/> calls this.</summary>
    internal static ReadRequest Of(int start, int quantity) => new(start, quantity);

    private readonly byte[] _frame;
    public int Start { get; }
    public int Quantity { get; }
    /// <summary>The 8 bytes to write: unit, function 0x03, address and quantity big-endian, CRC low byte first.</summary>
    public ReadOnlyMemory<byte> Frame => _frame;
    /// <summary>The answer's length: unit, function, byte count, 2 bytes per register, CRC.</summary>
    public int ExpectedLength => 2 * Quantity + 5;
}
