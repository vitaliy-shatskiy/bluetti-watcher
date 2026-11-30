// Register maps and field decoding ported from bluetti-bt-lib 0.1.8 (base_devices/base_device_v2.py, devices/ac2a.py,
// ac2p.py, ac50b.py, ac60.py, ac60p.py, ac70.py, ac70p.py, ac180.py, ac180p.py, ac180t.py, ap300.py, el10.py, el30v2.py,
// el100v2.py, ep600.py, ep760.py, ep800.py, ep2000.py, handsfree1.py, pr30v2.py, pr100v2.py, fields/*.py),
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

/// <summary>How a V2 field's registers decode (the library's field classes that the V2 read maps use).</summary>
internal enum V2Kind
{
    /// <summary>UIntField: one big-endian u16; with a multiplier other than 1, round(raw x multiplier, 2).</summary>
    UInt,
    /// <summary>DecimalField: (raw / 10^scale) x multiplier.</summary>
    Decimal,
    /// <summary>BoolField: 0 false, 1 true, anything else the library's None.</summary>
    Bool,
    /// <summary>SwapStringField: the bytes of each register swapped, then ASCII with trailing NULs dropped.</summary>
    SwapAscii,
    /// <summary>SerialNumberField: word0 + word1 &lt;&lt; 16 + word2 &lt;&lt; 32 + word3 &lt;&lt; 48, 4 registers.</summary>
    SerialNumber,
}
