namespace S3ServerLibrary
{
    using System;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver.Core;

    /// <summary>
    /// Reads <c>aws-chunked</c> frames (<c>size[;chunk-signature=...]\r\n data \r\n</c>) from a de-framed request body,
    /// and the trailer lines that follow the final frame.  Signatures and checksums are not verified.
    /// </summary>
    internal static class AwsChunkReader
    {
        #region Private-Members

        private const int _MaxLineLength = 65536;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read the next aws-chunked frame.  After the final (zero-length) frame, every trailer line up to the empty line
        /// is read and added to the supplied collection.
        /// </summary>
        /// <param name="stream">Body stream, positioned at the start of a frame.</param>
        /// <param name="trailers">Collection that receives trailer headers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Chunk with Length, Data, Metadata (the text after ';', for example chunk-signature=...), and IsFinal.</returns>
        /// <exception cref="IOException">The body ended early or a frame is malformed.</exception>
        internal static async Task<Chunk> ReadAsync(Stream stream, NameValueCollection trailers, CancellationToken token)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));

            string header = await ReadLineAsync(stream, false, token).ConfigureAwait(false);
            if (header == null) throw new IOException("The aws-chunked body ended before its final chunk.");

            string sizeText = header;
            string metadata = null;
            int semicolon = header.IndexOf(';');
            if (semicolon >= 0)
            {
                sizeText = header.Substring(0, semicolon);
                metadata = header.Substring(semicolon + 1);
            }

            if (!Int32.TryParse(sizeText.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int size) || size < 0)
                throw new IOException("The aws-chunked frame size '" + sizeText + "' is not valid.");

            Chunk chunk = new Chunk();
            chunk.Length = size;
            chunk.Metadata = metadata;

            if (size > 0)
            {
                byte[] data = new byte[size];
                int offset = 0;
                while (offset < size)
                {
                    int read = await stream.ReadAsync(data, offset, size - offset, token).ConfigureAwait(false);
                    if (read < 1) throw new IOException("The aws-chunked body ended inside a chunk.");
                    offset += read;
                }

                string terminator = await ReadLineAsync(stream, false, token).ConfigureAwait(false);
                if (terminator == null || terminator.Length > 0) throw new IOException("An aws-chunked frame is not followed by CRLF.");

                chunk.Data = data;
                chunk.IsFinal = false;
                return chunk;
            }

            chunk.Data = Array.Empty<byte>();
            chunk.IsFinal = true;

            while (true)
            {
                string line = await ReadLineAsync(stream, true, token).ConfigureAwait(false);
                if (String.IsNullOrEmpty(line)) break;

                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                if (trailers != null) trailers.Add(line.Substring(0, colon).Trim(), line.Substring(colon + 1).Trim());
            }

            return chunk;
        }

        #endregion

        #region Private-Methods

        private static async Task<string> ReadLineAsync(Stream stream, bool endOfStreamIsEmpty, CancellationToken token)
        {
            MemoryStream line = new MemoryStream();
            byte[] one = new byte[1];

            while (true)
            {
                int read = await stream.ReadAsync(one, 0, 1, token).ConfigureAwait(false);
                if (read < 1)
                {
                    if (line.Length == 0 && endOfStreamIsEmpty) return "";
                    if (line.Length == 0) return null;
                    throw new IOException("The aws-chunked body ended inside a line.");
                }

                if (one[0] == (byte)'\n') break;
                line.WriteByte(one[0]);
                if (line.Length > _MaxLineLength) throw new IOException("An aws-chunked line exceeds " + _MaxLineLength + " bytes.");
            }

            byte[] bytes = line.ToArray();
            int length = bytes.Length;
            if (length > 0 && bytes[length - 1] == (byte)'\r') length--;
            return Encoding.UTF8.GetString(bytes, 0, length);
        }

        #endregion
    }
}
