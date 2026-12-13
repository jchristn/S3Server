namespace S3ServerLibrary
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using S3ServerLibrary.S3Objects;
    using WatsonWebserver.Core;

    /// <summary>
    /// The entity body of an HTTP/1.1 request sent with <c>Transfer-Encoding: chunked</c>, with the HTTP chunk framing
    /// removed.  Reads go through the webserver's chunk reader, so the webserver sees the terminal chunk and can keep the
    /// connection alive.  Forward-only; not thread-safe.
    /// </summary>
    internal class HttpChunkedRequestStream : Stream
    {
        #region Internal-Members

        /// <summary>
        /// Number of body bytes returned so far, across Read and ReadChunkAsync.
        /// </summary>
        internal long BytesRead
        {
            get
            {
                return _BytesRead;
            }
        }

        /// <summary>
        /// Maximum number of body bytes to return before failing with EntityTooLarge.  Null for no limit.
        /// </summary>
        internal long? MaxBytes { get; set; } = null;

        /// <summary>
        /// The S3 error that describes why reading the body failed, or null.
        /// </summary>
        internal S3Exception Failure { get; private set; } = null;

        /// <summary>
        /// True once the terminal chunk has been read.
        /// </summary>
        internal bool Finished
        {
            get
            {
                return _Finished;
            }
        }

        #endregion

        #region Public-Members

        /// <inheritdoc />
        public override bool CanRead
        {
            get
            {
                return true;
            }
        }

        /// <inheritdoc />
        public override bool CanSeek
        {
            get
            {
                return false;
            }
        }

        /// <inheritdoc />
        public override bool CanWrite
        {
            get
            {
                return false;
            }
        }

        /// <inheritdoc />
        public override long Length
        {
            get
            {
                throw new NotSupportedException("The length of a chunked request body is not known in advance.");
            }
        }

        /// <inheritdoc />
        public override long Position
        {
            get
            {
                return _BytesRead - (_Chunk.Length - _Offset);
            }
            set
            {
                throw new NotSupportedException("A chunked request body cannot be repositioned.");
            }
        }

        #endregion

        #region Private-Members

        private HttpRequestBase _Request = null;
        private byte[] _Chunk = Array.Empty<byte>();
        private int _Offset = 0;
        private long _BytesRead = 0;
        private bool _Finished = false;

        #endregion

        #region Constructors-and-Factories

        internal HttpChunkedRequestStream(HttpRequestBase request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            _Request = request;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <inheritdoc />
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count < 0 || offset + count > buffer.Length) throw new ArgumentOutOfRangeException(nameof(count));
            if (count == 0) return 0;

            while (_Offset >= _Chunk.Length)
            {
                if (_Finished) return 0;
                Chunk chunk = await ReadChunkAsync(cancellationToken).ConfigureAwait(false);
                _Chunk = chunk.Data ?? Array.Empty<byte>();
                _Offset = 0;
            }

            int copy = Math.Min(count, _Chunk.Length - _Offset);
            Buffer.BlockCopy(_Chunk, _Offset, buffer, offset, copy);
            _Offset += copy;
            return copy;
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException("A chunked request body cannot be repositioned.");
        }

        /// <inheritdoc />
        public override void SetLength(long value)
        {
            throw new NotSupportedException("A request body cannot be written.");
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException("A request body cannot be written.");
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read the next HTTP chunk, counting its bytes against MaxBytes.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Chunk; IsFinal is true for the terminal chunk.</returns>
        /// <exception cref="IOException">The connection ended, or the framing was malformed, before the terminal chunk.</exception>
        /// <exception cref="S3Exception">The body exceeded MaxBytes (EntityTooLarge).</exception>
        internal async Task<Chunk> ReadChunkAsync(CancellationToken token)
        {
            if (Failure != null) throw Failure;

            if (_Finished)
            {
                Chunk end = new Chunk();
                end.IsFinal = true;
                end.Data = Array.Empty<byte>();
                return end;
            }

            Chunk chunk;

            try
            {
                chunk = await _Request.ReadChunk(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                Failure = new S3Exception(new Error(ErrorCode.IncompleteBody), e);
                throw new IOException("The chunked request body ended or broke its framing before its terminal chunk.", e);
            }

            if (chunk == null)
            {
                Failure = new S3Exception(new Error(ErrorCode.IncompleteBody));
                throw new IOException("The chunked request body ended before its terminal chunk.");
            }

            if (chunk.Data == null) chunk.Data = Array.Empty<byte>();
            if (chunk.IsFinal) _Finished = true;

            _BytesRead += chunk.Data.Length;

            if (MaxBytes != null && _BytesRead > MaxBytes.Value)
            {
                // The body is not read past the limit (the rest is left unread and the webserver closes the
                // connection), so its full size, ProposedSize, is not known and is left out.
                Error tooLarge = new Error(ErrorCode.EntityTooLarge);
                tooLarge.MaxSizeAllowed = MaxBytes.Value;
                Failure = new S3Exception(tooLarge);
                throw Failure;
            }

            return chunk;
        }

        #endregion
    }
}
