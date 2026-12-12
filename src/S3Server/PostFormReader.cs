namespace S3ServerLibrary
{
    using System;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Buffered, forward-only reader over a multipart/form-data body, shared by the form field parser and the stream
    /// that returns the file part.  Not thread-safe.
    /// </summary>
    internal sealed class PostFormReader
    {
        #region Internal-Members

        /// <summary>
        /// Bytes handed to callers (consumed) so far.
        /// </summary>
        internal long Consumed { get; private set; } = 0;

        /// <summary>
        /// Number of buffered, unconsumed bytes.
        /// </summary>
        internal int Available
        {
            get
            {
                return _Count;
            }
        }

        /// <summary>
        /// True once the source returned end of stream.
        /// </summary>
        internal bool EndOfStream
        {
            get
            {
                return _Eof;
            }
        }

        #endregion

        #region Private-Members

        private readonly Stream _Source;
        private byte[] _Buffer = new byte[65536];
        private int _Offset = 0;
        private int _Count = 0;
        private bool _Eof = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="source">Body stream.</param>
        internal PostFormReader(Stream source)
        {
            _Source = source ?? throw new ArgumentNullException(nameof(source));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Buffer at least the given number of bytes, or everything left before end of stream.
        /// </summary>
        /// <param name="needed">Bytes needed.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task FillAsync(int needed, CancellationToken token)
        {
            while (_Count < needed && !_Eof)
            {
                if (_Offset > 0 && _Offset + _Count == _Buffer.Length)
                {
                    Buffer.BlockCopy(_Buffer, _Offset, _Buffer, 0, _Count);
                    _Offset = 0;
                }

                if (_Count == _Buffer.Length || needed > _Buffer.Length)
                {
                    byte[] larger = new byte[Math.Max(_Buffer.Length * 2, needed)];
                    Buffer.BlockCopy(_Buffer, _Offset, larger, 0, _Count);
                    _Buffer = larger;
                    _Offset = 0;
                }

                int start = _Offset + _Count;
                int read = await _Source.ReadAsync(_Buffer, start, _Buffer.Length - start, token).ConfigureAwait(false);
                if (read < 1) _Eof = true;
                else _Count += read;
            }
        }

        /// <summary>
        /// Read more bytes from the source into the buffer, growing it if it is full.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False at end of stream.</returns>
        internal async Task<bool> FillMoreAsync(CancellationToken token)
        {
            if (_Eof) return false;
            int before = _Count;
            await FillAsync(_Count + 1, token).ConfigureAwait(false);
            return _Count > before;
        }

        /// <summary>
        /// Position of a byte pattern in the buffered bytes, or -1.
        /// </summary>
        /// <param name="pattern">Pattern.</param>
        /// <returns>Index relative to the unconsumed bytes.</returns>
        internal int IndexOf(byte[] pattern)
        {
            return new ReadOnlySpan<byte>(_Buffer, _Offset, _Count).IndexOf(pattern);
        }

        /// <summary>
        /// Copy buffered bytes out and consume them.
        /// </summary>
        /// <param name="destination">Destination.</param>
        /// <param name="offset">Destination offset.</param>
        /// <param name="count">Bytes, at most Available.</param>
        internal void Take(byte[] destination, int offset, int count)
        {
            Buffer.BlockCopy(_Buffer, _Offset, destination, offset, count);
            Skip(count);
        }

        /// <summary>
        /// Decode buffered bytes as UTF-8 and consume them.
        /// </summary>
        /// <param name="count">Bytes, at most Available.</param>
        /// <returns>String.</returns>
        internal string TakeString(int count)
        {
            string ret = Encoding.UTF8.GetString(_Buffer, _Offset, count);
            Skip(count);
            return ret;
        }

        /// <summary>
        /// Consume buffered bytes.
        /// </summary>
        /// <param name="count">Bytes, at most Available.</param>
        internal void Skip(int count)
        {
            _Offset += count;
            _Count -= count;
            Consumed += count;
            if (_Count == 0) _Offset = 0;
        }

        /// <summary>
        /// Read a CRLF-terminated line, without the CRLF.
        /// </summary>
        /// <param name="maxLength">Longest line accepted.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Line, or null at end of stream.</returns>
        /// <exception cref="IOException">The line is longer than maxLength.</exception>
        internal async Task<string> ReadLineAsync(int maxLength, CancellationToken token)
        {
            byte[] crlf = new byte[] { 13, 10 };
            while (true)
            {
                int index = IndexOf(crlf);
                if (index >= 0)
                {
                    string line = TakeString(index);
                    Skip(2);
                    return line;
                }

                if (_Count > maxLength) throw new IOException("A multipart/form-data line is too long.");
                if (!await FillMoreAsync(token).ConfigureAwait(false))
                {
                    if (_Count == 0) return null;
                    return TakeString(_Count);
                }
            }
        }

        #endregion
    }
}
