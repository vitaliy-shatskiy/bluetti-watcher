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

/// <summary>
/// The library has no per-model encryption flag: <c>use_encryption</c> is the caller's choice, and its <c>bluetti-detect</c>
/// learns it at run time (an encrypted read first, then a plain one). An encrypted station opens with a plain
/// pre-key-exchange message, <c>2A 2A body sum_hi sum_lo</c> (the challenge: body <c>01 04</c> and a 4-byte seed), that
/// no Modbus answer can be (those start with unit 0x01).
/// </summary>
internal static class KeyExchange
{
    /// <summary>The pre-key-exchange types a station sends unencrypted (encryption.py MessageType: CHALLENGE, CHALLENGE_ACCEPTED).</summary>
    private static readonly byte[] PlainTypes = [1, 3];

    /// <summary>True for a whole, well-formed plain pre-key-exchange message: magic, type and the body's 16-bit sum all agree.</summary>
    public static bool IsPreKeyMessage(ReadOnlySpan<byte> note)
    {
        if (note.Length < 5 || note[0] != (byte)'*' || note[1] != (byte)'*') return false;
        var body = note[2..^2];
        if (!PlainTypes.Contains(body[0])) return false;
        int sum = 0;
        foreach (byte b in body) sum += b;
        // The 16-bit sum: its low two bytes, wrapped on purpose.
        return note[^2] == unchecked((byte)(sum >> 8)) && note[^1] == unchecked((byte)sum);
    }

    /// <summary>The first bytes of a link, which may still turn out to be a pre-key message: <c>**</c>, then a plain type (a prefix of one is enough).</summary>
    public static bool MayBePreKey(ReadOnlySpan<byte> head) =>
        head.Length > 0 && head[0] == (byte)'*' && (head.Length < 2 || head[1] == (byte)'*') && (head.Length < 3 || PlainTypes.Contains(head[2]));

    /// <summary>True when the bytes received so far from the start of the link begin with a whole, well-formed pre-key message (it may arrive split over notifications).</summary>
    public static bool StartsWithPreKeyMessage(ReadOnlySpan<byte> head)
    {
        for (int length = 5; length <= head.Length; length++)
            if (IsPreKeyMessage(head[..length])) return true;
        return false;
    }
}
