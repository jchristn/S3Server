namespace S3ServerLibrary
{
    using System;
    using System.IO;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Read-only, forward-only stream that computes the SHA-256 of a request body as the caller reads it, and at the end
    /// of the body compares it with the hash the client signed in x-amz-content-sha256.  When they differ, the read that
    /// reaches the end (the read that reaches the declared length, or the read that returns 0 when no length is declared)
    /// throws S3Exception (400 XAmzContentSHA256Mismatch, as Amazon S3 answers) instead of returning, so the caller never
    /// sees a successful end of body.  A body that ends before Content-Length throws IncompleteBody.
    /// The body is never buffered.  Not thread-safe.
    /// </summary>
    internal sealed class PayloadHashStream : Stream
    {
        #region Public-Members

        /// <summary>
        /// Always true.
        /// </summary>
        public override bool CanRead => true;

        /// <summary>
        /// Always false.
        /// </summary>
        public override bool CanSeek => false;

        /// <summary>
        /// Always false.
        /// </summary>
        public override bool CanWrite => false;

        /// <summary>
        /// Not supported.
        /// </summary>
        public override long Length => throw new NotSupportedException();

        /// <summary>
        /// Bytes returned so far.  Setting is not supported.
        /// </summary>
        public override long Position
        {
            get
            {
                return _BytesRead;
            }
            set
            {
                throw new NotSupportedException();
            }
        }

        #endregion

        #region Internal-Members

        /// <summary>
        /// True once the whole body was read and its hash matched.
        /// </summary>
        internal bool Verified { get; private set; } = false;

        /// <summary>
        /// The error the end of the body produced (XAmzContentSHA256Mismatch or IncompleteBody), or null.
        /// </summary>
        internal S3Exception Failure { get; private set; } = null;

        /// <summary>
        /// Bytes hashed so far.
        /// </summary>
        internal long BytesHashed
        {
            get
            {
                return _BytesRead;
            }
        }

        #endregion

        #region Private-Members

        private readonly Stream _Inner;
        private readonly string _Expected;
        private readonly long? _ExpectedLength;
        private readonly Action<S3Exception> _OnFailure;
        private IncrementalHash _Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private long _BytesRead = 0;
        private bool _Completed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">The request body.  Null is treated as an empty body.</param>
        /// <param name="expected">The x-amz-content-sha256 value the client signed: 64 hexadecimal digits, either case.</param>
        /// <param name="expectedLength">The body length the client declared, or null when it declared none.</param>
        /// <param name="onFailure">Invoked with the error when the end of the body fails the check, or null.</param>
        internal PayloadHashStream(Stream inner, string expected, long? expectedLength, Action<S3Exception> onFailure)
        {
            if (String.IsNullOrEmpty(expected)) throw new ArgumentNullException(nameof(expected));
            _Inner = inner;
            _Expected = expected;
            _ExpectedLength = expectedLength;
            _OnFailure = onFailure;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            CheckArguments(buffer, offset, count);
            if (Failure != null) throw Failure;
            if (_Completed || count == 0) return 0;

            int read = _Inner != null ? _Inner.Read(buffer, offset, count) : 0;
            return Account(buffer, offset, read);
        }

        /// <inheritdoc />
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            CheckArguments(buffer, offset, count);
            if (Failure != null) throw Failure;
            if (_Completed || count == 0) return 0;

            int read = _Inner != null ? await _Inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false) : 0;
            return Account(buffer, offset, read);
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException("A request body cannot be repositioned.");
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

        #region Protected-Methods

        /// <summary>
        /// Release the hash.  The inner stream belongs to the connection and is not disposed.
        /// </summary>
        /// <param name="disposing">Disposing.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && !_Completed)
            {
                _Completed = true;
                _Hash.Dispose();
            }

            base.Dispose(disposing);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Hash body bytes read around this stream (S3Request.ReadChunk reads HTTP chunks from the layer below it).
        /// </summary>
        /// <param name="data">Data.  Null is ignored.</param>
        internal void Observe(byte[] data)
        {
            if (data == null || data.Length == 0 || _Completed) return;
            _Hash.AppendData(data, 0, data.Length);
            _BytesRead += data.Length;
        }

        /// <summary>
        /// The end of the body was reached: compare the hash.
        /// </summary>
        /// <exception cref="S3Exception">The hash differs (XAmzContentSHA256Mismatch) or the body is shorter than declared
        /// (IncompleteBody).</exception>
        internal void Complete()
        {
            if (Failure != null) throw Failure;
            if (_Completed) return;
            _Completed = true;

            byte[] digest = _Hash.GetHashAndReset();
            _Hash.Dispose();
            string computed = ToHex(digest);

            if (_ExpectedLength != null && _BytesRead < _ExpectedLength.Value)
            {
                Fail(new S3Exception(new Error(ErrorCode.IncompleteBody)));
            }

            if (!String.Equals(computed, _Expected, StringComparison.OrdinalIgnoreCase))
            {
                Error mismatch = new Error(ErrorCode.XAmzContentSHA256Mismatch);
                mismatch.ClientComputedContentSHA256 = _Expected;
                mismatch.S3ComputedContentSHA256 = computed;
                Fail(new S3Exception(mismatch));
            }

            Verified = true;
        }

        #endregion

        #region Private-Methods

        private int Account(byte[] buffer, int offset, int read)
        {
            if (read > 0)
            {
                _Hash.AppendData(buffer, offset, read);
                _BytesRead += read;

                // A reader that stops after the declared Content-Length never makes the read that returns 0, so the
                // body is verified on the read that reaches the declared length; on a mismatch that read throws and
                // its bytes are never returned.
                if (_ExpectedLength != null && _BytesRead >= _ExpectedLength.Value) Complete();
                return read;
            }

            Complete();
            return 0;
        }

        private void Fail(S3Exception error)
        {
            Failure = error;
            _OnFailure?.Invoke(error);
            throw error;
        }

        private static void CheckArguments(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count < 0 || offset + count > buffer.Length) throw new ArgumentOutOfRangeException(nameof(count));
        }

        private static string ToHex(byte[] bytes)
        {
            char[] chars = new char[bytes.Length * 2];
            const string digits = "0123456789abcdef";
            for (int i = 0; i < bytes.Length; i++)
            {
                chars[i * 2] = digits[bytes[i] >> 4];
                chars[i * 2 + 1] = digits[bytes[i] & 0xF];
            }

            return new string(chars);
        }

        #endregion
    }
}
