// Register maps and field decoding ported from bluetti-bt-lib 0.1.8 (base_devices/base_device_v1.py, devices/ac200l.py,
// ac200m.py, ac200pl.py, ac300.py, ac500.py, eb3a.py, ep500.py, ep500p.py, fields/*.py, enums/output_mode.py),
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

/// <summary>How a field's registers decode (the library's field classes that the V1 read maps use).</summary>
internal enum FieldKind
{
    /// <summary>UIntField: one big-endian u16.</summary>
    UInt,
    /// <summary>DecimalField: (raw / 10^scale) x multiplier.</summary>
    Decimal,
    /// <summary>EnumField of OutputMode: the member name; an unknown value is null.</summary>
    OutputMode,
    /// <summary>VersionField: (word0 + word1 &lt;&lt; 16) / 100, 2 registers.</summary>
    Version,
    /// <summary>StringField: ASCII, trailing NULs dropped.</summary>
    Ascii,
    /// <summary>SerialNumberField: word0 + word1 &lt;&lt; 16 + word2 &lt;&lt; 32 + word3 &lt;&lt; 48, 4 registers.</summary>
    SerialNumber,
}
