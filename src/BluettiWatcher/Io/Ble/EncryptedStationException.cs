// The pre-key-exchange message layout ("**", body, 2-byte sum) follows bluetti-bt-lib 0.1.8 (bluetooth/encryption.py,
// class Message, hexsum, msg_challenge), https://github.com/Patrick762/bluetti-bt-lib, under this notice:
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

/// <summary>The station opened the encrypted protocol's key exchange; the native reader speaks the unencrypted protocol only.</summary>
internal sealed class EncryptedStationException : Exception
{
    internal const string Cause =
        "the station started the encrypted Bluetooth handshake (key exchange \"**\"); the native reader reads unencrypted stations only, so the cloud reader answers instead";

    public EncryptedStationException() : base(Cause) { }
    public EncryptedStationException(string message) : base(message) { }
    public EncryptedStationException(string message, Exception innerException) : base(message, innerException) { }
}
