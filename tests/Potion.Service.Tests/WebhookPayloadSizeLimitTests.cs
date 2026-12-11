using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Potion.Service.Tests;

public sealed class WebhookPayloadSizeLimitTests
{
    private const int MaxBytes = 64;

    [Fact]
    public async Task ReadWebhookPayloadAsync_BodyOverLimit_ReturnsTooLarge()
    {
        var body = new MemoryStream(new byte[MaxBytes + 1]);

        var (payload, tooLarge) = await Startup.ReadWebhookPayloadAsync(body, MaxBytes);

        Assert.True(tooLarge);
        Assert.Null(payload);
    }

    [Fact]
    public async Task ReadWebhookPayloadAsync_ChunkedBodyOverLimit_ReturnsTooLarge()
    {
        // A non-seekable stream stands in for a chunked request body that has
        // no Content-Length: the read must still stop at the limit.
        var body = new NonSeekableStream(new byte[MaxBytes + 100]);

        var (payload, tooLarge) = await Startup.ReadWebhookPayloadAsync(body, MaxBytes);

        Assert.True(tooLarge);
        Assert.Null(payload);
    }

    [Fact]
    public async Task ReadWebhookPayloadAsync_BodyUnderLimit_ReturnsFullPayload()
    {
        var json = "{\"alerts\":[{\"status\":\"firing\"}]}";
        var body = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var (payload, tooLarge) = await Startup.ReadWebhookPayloadAsync(body, MaxBytes);

        Assert.False(tooLarge);
        Assert.NotNull(payload);
        using var document = JsonDocument.Parse(payload);
        Assert.True(Startup.TryGetAlertsArray(document.RootElement, out _));
    }

    [Fact]
    public async Task ReadWebhookPayloadAsync_BodyExactlyAtLimit_ReturnsFullPayload()
    {
        var body = new MemoryStream(new byte[MaxBytes]);

        var (payload, tooLarge) = await Startup.ReadWebhookPayloadAsync(body, MaxBytes);

        Assert.False(tooLarge);
        Assert.NotNull(payload);
        Assert.Equal(MaxBytes, payload.Length);
    }

    [Fact]
    public async Task ReadWebhookPayloadAsync_EmptyBody_ReturnsEmptyPayload()
    {
        var (payload, tooLarge) = await Startup.ReadWebhookPayloadAsync(Stream.Null, MaxBytes);

        Assert.False(tooLarge);
        Assert.NotNull(payload);
        Assert.Empty(payload);
    }

    [Fact]
    public async Task ReadWebhookPayloadAsync_OversizedRealLimitPayload_IsRejectedBeforeParsing()
    {
        // The production limit: a body just over 1 MiB must not reach the parser.
        var body = new NonSeekableStream(new byte[Startup.MaxWebhookPayloadBytes + 1]);

        var (payload, tooLarge) = await Startup.ReadWebhookPayloadAsync(body, Startup.MaxWebhookPayloadBytes);

        Assert.True(tooLarge);
        Assert.Null(payload);
    }

    private sealed class NonSeekableStream : Stream
    {
        private readonly MemoryStream _inner;

        public NonSeekableStream(byte[] data) => _inner = new MemoryStream(data);

        public override bool CanSeek => false;
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer, cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
