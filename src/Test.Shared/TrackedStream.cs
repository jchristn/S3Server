namespace Test.Shared
{
    using System;
    using System.IO;
    using System.Threading.Tasks;

    /// <summary>
    /// Readable stream of zeros that reports when it is disposed.  It can fail partway through to simulate a storage error.
    /// </summary>
    public class TrackedStream : Stream
    {
        #region Public-Members

        /// <summary>
        /// Completes when the stream is disposed.
        /// </summary>
        public Task Disposed => _Disposed.Task;

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => _Length;

        /// <inheritdoc />
        public override long Position
        {
            get => _Position;
            set => throw new NotSupportedException();
        }

        #endregion

        #region Private-Members

        private readonly long _Length;
        private readonly long _FailAt;
        private readonly TaskCompletionSource<bool> _Disposed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _Position = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="length">Number of bytes to supply.</param>
        /// <param name="failAt">Position at which reads throw, or -1 to never fail.</param>
        public TrackedStream(long length, long failAt = -1)
        {
            _Length = length;
            _FailAt = failAt;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_FailAt >= 0 && _Position >= _FailAt) throw new IOException("Simulated storage failure.");
            int read = (int)Math.Min(count, _Length - _Position);
            Array.Clear(buffer, offset, read);
            _Position += read;
            return read;
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        #endregion

        #region Private-Methods

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            _Disposed.TrySetResult(true);
            base.Dispose(disposing);
        }

        #endregion
    }
}
