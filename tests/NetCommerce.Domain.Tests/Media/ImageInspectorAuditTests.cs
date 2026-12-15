using NetCommerce.Media.Application.Services;

namespace NetCommerce.Domain.Tests.Media;

/// <summary>
///     Regression tests for presigned-upload declaration validation and
///     non-seekable stream handling (previously: any fileName/contentType
///     could be presigned onto the public CDN, and non-seekable uploads
///     lost their first 12 bytes and bypassed the size cap).
/// </summary>
public class ImageInspectorAuditTests
{
    [Theory]
    [InlineData("evil.html", "text/html")]
    [InlineData("image.svg", "image/svg+xml")]
    [InlineData("photo.png", "text/html")]
    [InlineData("photo.exe", "image/png")]
    [InlineData("no-extension", "image/png")]
    [InlineData("", "image/png")]
    public void ValidatePresignedUpload_Disallowed_ShouldFail(string fileName, string contentType)
    {
        ImageInspector.ValidatePresignedUpload(fileName, contentType).IsSuccess.ShouldBeFalse();
    }

    [Theory]
    [InlineData("photo.png", "image/png", ".png")]
    [InlineData("photo.JPG", "image/jpeg", ".jpg")]
    [InlineData("photo.jpeg", "image/jpg", ".jpg")]
    [InlineData("anim.gif", "image/gif", ".gif")]
    [InlineData("pic.webp", "image/webp", ".webp")]
    public void ValidatePresignedUpload_Allowed_ShouldSucceedWithCanonicalMime(
        string fileName, string contentType, string expectedExtension)
    {
        var result = ImageInspector.ValidatePresignedUpload(fileName, contentType);

        result.IsSuccess.ShouldBeTrue();
        result.Value.FileExtension.ShouldBe(expectedExtension);
        result.Value.SafeFileName.ShouldEndWith(expectedExtension);
        result.Value.SafeFileName.ShouldNotContain("photo");
    }

    [Fact]
    public async Task EnsureSeekableAsync_NonSeekableStream_ShouldBufferFromStart()
    {
        // Arrange: PNG magic + payload in a forward-only wrapper.
        var payload = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5 };
        await using var inner = new MemoryStream(payload);
        var forwardOnly = new ForwardOnlyStream(inner);

        // Act
        var seekable = await ImageInspector.EnsureSeekableAsync(forwardOnly);
        var result = await ImageInspector.ValidateAsync(seekable, seekable.Length);

        // Assert: header survived (validation passes) and bytes are intact from position 0.
        result.IsSuccess.ShouldBeTrue();
        seekable.Position.ShouldBe(0);
        var stored = new byte[payload.Length];
        (await seekable.ReadAsync(stored)).ShouldBe(payload.Length);
        stored.ShouldBe(payload);
    }

    [Fact]
    public void SanitizeFolder_TraversalSegments_ShouldBeDropped()
    {
        ImageInspector.SanitizeFolder("../../etc").ShouldBe("etc");
        ImageInspector.SanitizeFolder("products\\..\\secret").ShouldBe("products/secret");
        ImageInspector.SanitizeFolder("").ShouldBe("uploads");
        ImageInspector.SanitizeFolder("/products/shoes/").ShouldBe("products/shoes");
    }

    private sealed class ForwardOnlyStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
