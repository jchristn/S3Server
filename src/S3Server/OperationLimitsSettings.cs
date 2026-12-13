namespace S3ServerLibrary
{
    using System;

    /// <summary>
    /// Boundary conditions for certain operations, e.g. PutObject, GetObject, etc.
    /// </summary>
    public class OperationLimitsSettings
    {
        #region Public-Members

        /// <summary>
        /// Maximum content-length for object write (PutObject) before use of multi-part upload is required.
        /// </summary>
        public long MaxPutObjectSize
        {
            get
            {
                return _MaxPutObjectSize;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxPutObjectSize));
                else _MaxPutObjectSize = value;
            }
        }

        /// <summary>
        /// Largest number of request body bytes a browser-based POST upload may send before the content of its file part
        /// (the boundaries, part headers, and form fields).  Past it, S3Server answers 400 MaxPostPreDataLengthExceeded.
        /// Default is 20480, Amazon S3's limit.  Minimum value is 1.  The fields are held in memory up to this size.
        /// </summary>
        public long MaxPostFormFieldsSize
        {
            get
            {
                return _MaxPostFormFieldsSize;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxPostFormFieldsSize));
                _MaxPostFormFieldsSize = value;
            }
        }

        /// <summary>
        /// Most bytes of an unread request body S3Server reads and discards before it sends a response.  When S3Server, a
        /// hook, or a callback answers an HTTP/1.1 request before its body was read (an early refusal, such as
        /// EntityTooLarge on a PutObject's Content-Length, a refused signature, or a POST upload over its policy's
        /// content-length-range), the webserver closes the connection after the response.  Closing a socket that still
        /// holds unread bytes makes the operating system send a TCP reset, and a client still writing its body (.NET
        /// HttpClient, the AWS SDKs, curl) then reports a connection reset instead of the S3 error.  Reading the rest of
        /// the body first lets the client finish writing and read the response.  The body is discarded, never buffered.
        /// Reading stops at this many bytes or after UnreadBodyDrainTimeoutMs, whichever comes first; a client whose body
        /// is larger still may see a reset.  HTTP/2 and HTTP/3 requests are not drained (the webserver resets only the
        /// request's stream).  A body read through Http.Request directly (not S3Request) is not tracked.
        /// Default is 67108864 (64 MiB).  Minimum 0; 0 disables draining.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set below 0.</exception>
        public long UnreadBodyDrainMaxBytes
        {
            get
            {
                return _UnreadBodyDrainMaxBytes;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(UnreadBodyDrainMaxBytes));
                _UnreadBodyDrainMaxBytes = value;
            }
        }

        /// <summary>
        /// Longest time, in milliseconds, S3Server spends reading and discarding an unread request body before it sends a
        /// response (see UnreadBodyDrainMaxBytes).  Default is 5000.  Minimum 0; 0 disables draining.  Maximum 300000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set below 0 or above 300000.</exception>
        public int UnreadBodyDrainTimeoutMs
        {
            get
            {
                return _UnreadBodyDrainTimeoutMs;
            }
            set
            {
                if (value < 0 || value > 300000) throw new ArgumentOutOfRangeException(nameof(UnreadBodyDrainTimeoutMs));
                _UnreadBodyDrainTimeoutMs = value;
            }
        }

        #endregion

        #region Private-Members

        private long _MaxPutObjectSize = (1024 * 1024 * 128); // 128MB
        private long _MaxPostFormFieldsSize = 20480;
        private long _UnreadBodyDrainMaxBytes = 64L * 1024 * 1024;
        private int _UnreadBodyDrainTimeoutMs = 5000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiates the object.
        /// </summary>
        public OperationLimitsSettings()
        {

        }

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        #endregion
    }
}
