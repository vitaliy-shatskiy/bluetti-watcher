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

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace BluettiWatcher.Io.Ble;

/// <summary>
/// Wraps a link: a pre-key-exchange message on the notification channel ends the poll with
/// <see cref="EncryptedStationException"/> (the reader turns it into a miss with that text); everything else passes unchanged.
/// </summary>
internal sealed class KeyExchangeGuardLink(IBleLink inner) : IBleLink
{
    private readonly GuardedReader _reader = new(inner.Notifications);

    public ChannelReader<byte[]> Notifications => _reader;

    public Task WriteAsync(ReadRequest request, CancellationToken ct) => inner.WriteAsync(request, ct);

    public ValueTask DisposeAsync() => inner.DisposeAsync();

    /// <summary>
    /// The first notifications of a link are held while they could still be the start of a pre-key message (it may arrive split over
    /// notifications: "**" alone, then the rest); the first byte of a Modbus answer is 0x01, so a plain answer is never held. Held notifications
    /// that turn out plain are passed on in order. A whole pre-key message anywhere later is caught too.
    /// </summary>
    private sealed class GuardedReader(ChannelReader<byte[]> notes) : ChannelReader<byte[]>
    {
        /// <summary>The longest start held while undecided: past it the link is plain.</summary>
        private const int MaxHead = 64;

        private readonly List<byte> _head = [];
        private readonly List<byte[]> _held = [];
        private readonly Queue<byte[]> _ready = new();
        private bool _decided;
        private bool _encrypted;

        public override Task Completion => notes.Completion;

        public override bool TryRead([MaybeNullWhen(false)] out byte[] item)
        {
            while (true)
            {
                if (_encrypted) throw new EncryptedStationException();
                if (_ready.TryDequeue(out item)) return true;
                if (!notes.TryRead(out var raw)) return false;
                Take(raw);
            }
        }

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default)
        {
            if (_encrypted) return ValueTask.FromException<bool>(new EncryptedStationException());
            if (_ready.Count > 0) return ValueTask.FromResult(true);
            return notes.WaitToReadAsync(cancellationToken);
        }

        public override async ValueTask<byte[]> ReadAsync(CancellationToken cancellationToken = default)
        {
            while (true)
            {
                if (_encrypted) throw new EncryptedStationException();
                if (_ready.TryDequeue(out var item)) return item;
                Take(await notes.ReadAsync(cancellationToken));
            }
        }

        private void Take(byte[] raw)
        {
            if (_decided)
            {
                if (KeyExchange.IsPreKeyMessage(raw)) Encrypted();
                _ready.Enqueue(raw);
                return;
            }
            _head.AddRange(raw);
            _held.Add(raw);
            if (KeyExchange.StartsWithPreKeyMessage(CollectionsMarshal.AsSpan(_head))) Encrypted();
            if (_head.Count < MaxHead && KeyExchange.MayBePreKey(CollectionsMarshal.AsSpan(_head))) return;
            _decided = true;
            foreach (var h in _held) _ready.Enqueue(h);
            _held.Clear();
            _head.Clear();
        }

        private void Encrypted()
        {
            _encrypted = true;
            throw new EncryptedStationException();
        }
    }
}