using System.Buffers;
using System.Buffers.Text;
using System.Text;
using System.Text.Json;

namespace VoiceWink.Helpers;

/// <summary>
/// An image-generation reply parsed straight from its UTF-8 bytes
/// (<see cref="HttpResponseExtensions.ReadImageJsonAsync"/>), plus the start of the body for
/// the logs. A 4K image is 20–50 MB of base64; reading it into a string first held several
/// copies of it at once, and a garbage collection under that load froze the app on 2026-10-20.
/// </summary>
internal sealed class ImageReplyJson : IDisposable
{
    /// <summary>How much of the body the logs keep; the guard truncates it to 200 characters.</summary>
    private const int ExcerptBytes = 256;

    /// <summary>IMG-44: a longer string stays in the received bytes; the document holds "#n" in its place.</summary>
    internal const int LongStringBytes = 64 * 1024;

    private readonly List<ReadOnlySequence<byte>> _longStrings;

    private ImageReplyJson(JsonDocument doc, string excerpt, List<ReadOnlySequence<byte>> longStrings)
        => (Doc, Excerpt, _longStrings) = (doc, excerpt, longStrings);

    public JsonDocument Doc { get; }

    public string Excerpt { get; }

    public void Dispose() => Doc.Dispose();

    /// <summary>IMG-44: parses the reply without copying its long strings (the image, the thought signature).</summary>
    public static ImageReplyJson Parse(ReadOnlySequence<byte> body)
    {
        // The StreamReader this replaced dropped a UTF-8 byte-order mark; the parser does not.
        if (body.FirstSpan.StartsWith("﻿"u8))
            body = body.Slice(3);

        var json = new ArrayBufferWriter<byte>();
        var longStrings = new List<ReadOnlySequence<byte>>();
        long copied = 0;
        var reader = new Utf8JsonReader(body);
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.String)
                continue;
            var length = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
            if (length <= LongStringBytes)
                continue;

            var start = reader.TokenStartIndex + 1;
            var text = body.Slice(start, length);
            // shortcut: any other escape in the image costs about 7x the body in the document, unescape from the chunks if a provider sends them.
            if (reader.ValueIsEscaped && !TryUnescapePadding(ref text))
                continue;
            Copy(body.Slice(copied, start - copied));
            json.Write(Encoding.UTF8.GetBytes($"#{longStrings.Count}"));
            longStrings.Add(text);
            copied = start + length;
        }
        Copy(body.Slice(copied));

        return new ImageReplyJson(
            JsonDocument.Parse(json.WrittenMemory),
            Encoding.UTF8.GetString(body.Slice(0, Math.Min(body.Length, ExcerptBytes))),
            longStrings);

        void Copy(ReadOnlySequence<byte> bytes)
        {
            foreach (var segment in bytes)
                json.Write(segment.Span);
        }
    }

    /// <summary>
    /// Decodes a base64 image from the received bytes, without the string <c>GetString()</c>
    /// would allocate. A JSON null reads as absent, as <c>GetString()</c> did; any other
    /// non-string kind still throws <see cref="InvalidOperationException"/> for the drift guard.
    /// </summary>
    public byte[]? Base64OrNull(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null)
            return null;
        // Base64 has no '#', so a marker never stands for a real image.
        for (var i = 0; value.ValueKind == JsonValueKind.String && i < _longStrings.Count; i++)
        {
            if (value.ValueEquals($"#{i}"))
                return Decode(_longStrings[i]);
        }
        return value.GetBytesFromBase64();
    }

    /// <summary>Google's JSON may write the closing "=" of base64 as \u003d; true when those are the only escapes.</summary>
    private static bool TryUnescapePadding(ref ReadOnlySequence<byte> text)
    {
        var escape = text.PositionOf((byte)'\\')!.Value;
        var tail = text.Slice(escape);
        if (tail.Length > 12)
            return false;
        var padding = Encoding.UTF8.GetString(tail).Replace("\\u003d", "=", StringComparison.OrdinalIgnoreCase);
        if (padding is not ("=" or "=="))
            return false;

        ImageReplySegment? first = null, last = null;
        foreach (var part in text.Slice(0, escape))
        {
            last = new ImageReplySegment(part, last);
            first ??= last;
        }
        last = new ImageReplySegment(Encoding.UTF8.GetBytes(padding), last);
        text = new ReadOnlySequence<byte>(first!, 0, last, last.Memory.Length);
        return true;
    }

    private static byte[] Decode(ReadOnlySequence<byte> text)
    {
        var padding = text.Slice(text.Length - 2).ToArray().Count(b => b == '=');
        var image = GC.AllocateUninitializedArray<byte>((int)(text.Length / 4 * 3 - padding));
        var done = 0;
        Span<byte> joint = stackalloc byte[4];
        for (var rest = text; rest.Length >= 4;)
        {
            // Whole groups of four; a group split over two chunks is joined first.
            scoped var group = rest.FirstSpan;
            if (group.Length >= 4)
            {
                group = group[..(group.Length & ~3)];
            }
            else
            {
                rest.Slice(0, 4).CopyTo(joint);
                group = joint;
            }

            var last = group.Length == rest.Length;
            if (Base64.DecodeFromUtf8(group, image.AsSpan(done), out _, out var written, last) != OperationStatus.Done)
                break;
            done += written;
            rest = rest.Slice(group.Length);
            if (last && done == image.Length)
                return image;
        }

        // Line breaks or spaces inside the text, or not base64 at all: the framework accepts the first and throws FormatException on the second.
        return Convert.FromBase64String(Encoding.UTF8.GetString(text));
    }
}

/// <summary>IMG-44: an image reply as received: one copy, in chunks, so it never grows by copying itself.</summary>
internal sealed class ImageReplyBody : HttpContent
{
    private const int ChunkBytes = 1024 * 1024;

    private ImageReplyBody(ReadOnlySequence<byte> bytes) => Bytes = bytes;

    public ReadOnlySequence<byte> Bytes { get; }

    /// <summary>Reads <paramref name="content"/> to its end; past <paramref name="maxBytes"/>, declared or counted, it stops with HttpClient's own over-limit error.</summary>
    public static async Task<ImageReplyBody> ReceiveAsync(HttpContent content, long maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength > maxBytes)
            throw OverLimit(maxBytes);
        var chunks = new ChunkStream(maxBytes);
        // CopyToAsync, not a read loop: it reports a lost connection as HttpRequestException, as buffering did.
        await content.CopyToAsync(chunks, ct).ConfigureAwait(false);
        return new ImageReplyBody(chunks.ToSequence());
    }

    protected override async Task SerializeToStreamAsync(Stream stream, global::System.Net.TransportContext? context)
    {
        foreach (var segment in Bytes)
            await stream.WriteAsync(segment).ConfigureAwait(false);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = Bytes.Length;
        return true;
    }

    private static HttpRequestException OverLimit(long maxBytes)
        => new(HttpRequestError.ConfigurationLimitExceeded, $"The image reply is over the {maxBytes}-byte limit.");

    private sealed class ChunkStream(long maxBytes) : Stream
    {
        private readonly List<byte[]> _chunks = [];
        private long _length;

        public override void Write(ReadOnlySpan<byte> data)
        {
            if (_length + data.Length > maxBytes)
                throw OverLimit(maxBytes);
            while (data.Length > 0)
            {
                var used = (int)(_length % ChunkBytes);
                if (used == 0)
                    _chunks.Add(GC.AllocateUninitializedArray<byte>(ChunkBytes));
                var take = Math.Min(data.Length, ChunkBytes - used);
                data[..take].CopyTo(_chunks[^1].AsSpan(used));
                _length += take;
                data = data[take..];
            }
        }

        public ReadOnlySequence<byte> ToSequence()
        {
            if (_length == 0)
                return default;
            var first = new ImageReplySegment(_chunks[0], null);
            var last = first;
            foreach (var chunk in _chunks.Skip(1))
                last = new ImageReplySegment(chunk, last);
            return new ReadOnlySequence<byte>(first, 0, last, (int)((_length - 1) % ChunkBytes) + 1);
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _length;
        public override long Position { get => _length; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

internal sealed class ImageReplySegment : ReadOnlySequenceSegment<byte>
{
    public ImageReplySegment(ReadOnlyMemory<byte> memory, ImageReplySegment? previous)
    {
        Memory = memory;
        if (previous == null)
            return;
        RunningIndex = previous.RunningIndex + previous.Memory.Length;
        previous.Next = this;
    }
}
