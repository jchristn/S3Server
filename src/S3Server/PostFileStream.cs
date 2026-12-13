namespace S3ServerLibrary
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Read-only, forward-only stream returning the content of the file part of a multipart/form-data POST upload,
    /// read from the request body as the caller reads, without buffering the file.  Ends at the part's boundary.
    /// Not thread-safe.
    /// </summary>
    internal sealed class PostFileStream : Stream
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

        #region Private-Members

        private readonly PostFormReader _Reader;
        private readonly byte[] _Delimiter;
        private readonly long _MaxBytes;
        private readonly Action<S3Exception> _OnFailure;
        private long _BytesRead = 0;
        private bool _Done = false;
        private long? _PolicyMinimum = null;
        private long? _PolicyMaximum = null;
        private S3Exception _Failure = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="reader">Form reader positioned at the first byte of the file content.</param>
        /// <param name="delimiter">CRLF, two hyphens, and the boundary.</param>
        /// <param name="maxBytes">Largest file accepted.</param>
        /// <param name="onFailure">Receives the error S3Server answers with when reading fails.</param>
        internal PostFileStream(PostFormReader reader, byte[] delimiter, long maxBytes, Action<S3Exception> onFailure)
        {
            _Reader = reader ?? throw new ArgumentNullException(nameof(reader));
            _Delimiter = delimiter ?? throw new ArgumentNullException(nameof(delimiter));
            _MaxBytes = maxBytes;
            _OnFailure = onFailure;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Enforce a policy's content-length-range while the file streams: past the maximum, reading fails with
        /// EntityTooLarge; at the end of a file below the minimum, with EntityTooSmall.
        /// </summary>
        /// <param name="minimum">Smallest size allowed, or null.</param>
        /// <param name="maximum">Largest size allowed, or null.</param>
        internal void SetLengthRange(long? minimum, long? maximum)
        {
            _PolicyMinimum = minimum;
            _PolicyMaximum = maximum;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read file bytes.
        /// </summary>
        /// <param name="buffer">Buffer.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="count">Count.</param>
        /// <returns>Bytes read; 0 at the end of the file part.</returns>
        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Read file bytes.
        /// </summary>
        /// <param name="buffer">Buffer.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="count">Count.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read; 0 at the end of the file part.</returns>
        /// <exception cref="IOException">The body ended before the file part's boundary.</exception>
        /// <exception cref="S3Exception">The file is larger than the limit or the policy's content-length-range
        /// (EntityTooLarge), or ends below the policy's minimum (EntityTooSmall).</exception>
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count < 0 || offset + count > buffer.Length) throw new ArgumentOutOfRangeException(nameof(count));
            if (_Failure != null) throw _Failure;
            if (_Done || count == 0) return 0;

            await _Reader.FillAsync(_Delimiter.Length + 1, cancellationToken).ConfigureAwait(false);

            int index = _Reader.IndexOf(_Delimiter);
            int available;
            if (index >= 0)
            {
                available = index;
                if (available == 0)
                {
                    _Done = true;
                    if (_PolicyMinimum != null && _BytesRead < _PolicyMinimum.Value)
                    {
                        S3Exception tooSmall = new S3Exception(PostPolicy.TooSmall(_BytesRead, _PolicyMinimum.Value));
                        _OnFailure?.Invoke(tooSmall);
                        throw tooSmall;
                    }

                    return 0;
                }
            }
            else if (_Reader.EndOfStream)
            {
                S3Exception incomplete = new S3Exception(new Error(ErrorCode.IncompleteBody));
                _OnFailure?.Invoke(incomplete);
                throw new IOException("The request body ended before the end of the file part.");
            }
            else
            {
                // The delimiter may begin in the last bytes buffered, so keep them for the next read.
                available = _Reader.Available - (_Delimiter.Length - 1);
            }

            int n = Math.Min(count, available);
            // A policy maximum at or below MaxPutObjectSize is the limit reported when the file breaks it.
            if (_PolicyMaximum != null && _PolicyMaximum.Value <= _MaxBytes && _BytesRead + n > _PolicyMaximum.Value)
            {
                // Amazon S3 reports the file's size as ProposedSize, so the rest of the file part is counted (and
                // discarded) up to OperationLimits.MaxPutObjectSize, the most S3Server reads for a file.  Past that limit
                // the size is not known and ProposedSize is left out.
                long? size = await CountRestAsync(cancellationToken).ConfigureAwait(false);
                Fail(new S3Exception(PostPolicy.TooLarge(size, _PolicyMaximum.Value)));
            }

            if (_BytesRead + n > _MaxBytes)
            {
                // S3Server reads no further than OperationLimits.MaxPutObjectSize: the rest of the body is left unread
                // (the webserver closes the connection), so the file's full size, ProposedSize, is not known.
                Error error = new Error(ErrorCode.EntityTooLarge);
                error.MaxSizeAllowed = _MaxBytes;
                Fail(new S3Exception(error));
            }

            _Reader.Take(buffer, offset, n);
            _BytesRead += n;
            return n;
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        public override void Flush()
        {
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <param name="origin">Origin.</param>
        /// <returns>Never returns.</returns>
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        /// <param name="value">Value.</param>
        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        /// <param name="buffer">Buffer.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="count">Count.</param>
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        #endregion

        #region Private-Methods

        private void Fail(S3Exception error)
        {
            _Failure = error;
            _OnFailure?.Invoke(error);
            throw error;
        }

        /// <summary>
        /// Count the file's size by reading and discarding the rest of the file part.  Returns null when the body ends
        /// before the part's boundary or the file is larger than the largest file S3Server reads.
        /// </summary>
        private async Task<long?> CountRestAsync(CancellationToken token)
        {
            long total = _BytesRead;

            while (true)
            {
                await _Reader.FillAsync(_Delimiter.Length + 1, token).ConfigureAwait(false);

                int index = _Reader.IndexOf(_Delimiter);
                if (index >= 0)
                {
                    total += index;
                    if (total > _MaxBytes) return null;
                    _Reader.Skip(index);
                    _Done = true;
                    return total;
                }

                if (_Reader.EndOfStream) return null;

                int skip = _Reader.Available - (_Delimiter.Length - 1);
                if (skip <= 0)
                {
                    if (!await _Reader.FillMoreAsync(token).ConfigureAwait(false)) return null;
                    continue;
                }

                total += skip;
                if (total > _MaxBytes) return null;
                _Reader.Skip(skip);
            }
        }

        #endregion
    }
}
