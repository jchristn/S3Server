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

        #endregion

        #region Private-Members

        private long _MaxPutObjectSize = (1024 * 1024 * 128); // 128MB
        private long _MaxPostFormFieldsSize = 20480;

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
