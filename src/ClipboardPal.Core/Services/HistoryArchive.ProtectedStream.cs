using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ClipboardPal.Core.Services;

public static partial class HistoryArchive
{
    private static ReadOnlySpan<byte> ProtectedHeader => "CPALHIST\x03"u8;
    private const int ProtectedHeaderSize = 9 + PasswordProtection.SaltSize;
    private const int ProtectionBlockSize = 64 * 1024;
    private const int ProtectedBlockSize = ProtectionBlockSize + PasswordProtection.TagSize;
    private const long MaxProtectedArchiveBytes = ProtectedHeaderSize + MaxArchiveBytes +
        (MaxArchiveBytes / ProtectionBlockSize + 1) * PasswordProtection.TagSize;

    /// <summary>Wraps the legacy byte stream in sequential authenticated records.</summary>
    private sealed class ProtectedArchiveStream : Stream
    {
        private readonly FileStream _file;
        private readonly AesGcm _cipher;
        private readonly byte[] _associatedData;
        private readonly byte[] _plaintext = new byte[ProtectionBlockSize];
        private readonly byte[] _frame = new byte[ProtectedBlockSize];
        private readonly byte[] _nonce = new byte[PasswordProtection.NonceSize];
        private readonly bool _writing;
        private readonly long _plaintextLength;
        private long _position;
        private int _bufferedBytes;
        private int _readOffset;
        private bool _finished;

        /// <summary>Owns the AES-GCM instance and stream buffers. The caller owns the underlying file.</summary>
        /// <param name="file">Underlying file kept open and owned by the caller</param>
        /// <param name="header">Complete protected envelope header, including the salt</param>
        /// <param name="cipher">AES-GCM instance whose ownership passes to the adapter</param>
        /// <param name="writing">True for an encrypting writer and false for a decrypting reader</param>
        /// <param name="plaintextLength">Plaintext length computed from framing when reading, unused when writing</param>
        private ProtectedArchiveStream(FileStream file, byte[] header, AesGcm cipher, bool writing, long plaintextLength)
        {
            _file = file;
            _cipher = cipher;
            _associatedData = new byte[ProtectedHeaderSize + 1];
            header.CopyTo(_associatedData, 0);
            _writing = writing;
            _plaintextLength = plaintextLength;
        }

        public override bool CanRead => !_writing;
        public override bool CanSeek => false;
        public override bool CanWrite => _writing;
        public override long Length => _writing ? _position : _plaintextLength;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        /// <summary>Starts a protected envelope using a fresh per-archive salt.</summary>
        /// <param name="file">New underlying file that receives the header and encrypted frames</param>
        /// <param name="password">Password used to derive the archive key</param>
        /// <param name="token">Cancellation token for key derivation checks and writing the header</param>
        /// <returns>Encrypting stream ready for the first plaintext block</returns>
        public static async Task<ProtectedArchiveStream> OpenWriteAsync(FileStream file, string password, CancellationToken token)
        {
            var header = new byte[ProtectedHeaderSize];
            ProtectedHeader.CopyTo(header);
            RandomNumberGenerator.Fill(header.AsSpan(ProtectedHeader.Length));
            var cipher = PasswordProtection.CreateCipher(password, header, token);
            try
            {
                await file.WriteAsync(header, token).ConfigureAwait(false);
                return new ProtectedArchiveStream(
                    file: file,
                    header: header,
                    cipher: cipher,
                    writing: true,
                    plaintextLength: 0);
            }
            catch
            {
                cipher.Dispose();
                throw;
            }
        }

        /// <summary>Validates framing and derives the plaintext length without reading or allocating a full archive.</summary>
        /// <param name="file">Underlying file positioned after the protected header prefix</param>
        /// <param name="prefix">Format and version bytes already read from the file</param>
        /// <param name="password">Password used to derive the archive key</param>
        /// <param name="token">Cancellation token for reading the salt and checking cancellation around key derivation</param>
        /// <returns>Decrypting stream that authenticates each frame as it is read</returns>
        public static async Task<ProtectedArchiveStream> OpenReadAsync(FileStream file, byte[] prefix, string password,
            CancellationToken token)
        {
            // Every non-final frame carries a full block. The mandatory final frame carries zero
            // to blockSize - 1 bytes, including an empty authenticated frame for exact multiples.
            var fileLength = file.Length;
            var encodedLength = fileLength - ProtectedHeaderSize;
            var remainder = encodedLength % ProtectedBlockSize;
            if (encodedLength < PasswordProtection.TagSize || remainder < PasswordProtection.TagSize ||
                fileLength > MaxProtectedArchiveBytes)
            {
                throw new InvalidDataException("The protected history archive has an invalid length.");
            }

            var plaintextLength = encodedLength / ProtectedBlockSize * ProtectionBlockSize +
                remainder - PasswordProtection.TagSize;
            var header = new byte[ProtectedHeaderSize];
            prefix.CopyTo(header, 0);
            await file.ReadExactlyAsync(header.AsMemory(prefix.Length), token).ConfigureAwait(false);
            var cipher = PasswordProtection.CreateCipher(password, header, token);
            try
            {
                return new ProtectedArchiveStream(
                    file: file,
                    header: header,
                    cipher: cipher,
                    writing: false,
                    plaintextLength: plaintextLength);
            }
            catch
            {
                cipher.Dispose();
                throw;
            }
        }

        /// <summary>Writes full authenticated blocks while buffering at most one partial block.</summary>
        /// <param name="buffer">Plaintext to append to the current block or split across full blocks</param>
        /// <param name="cancellationToken">Cancellation token for writing completed blocks</param>
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_writing || _finished)
            {
                throw new InvalidOperationException();
            }
            if (buffer.Length > MaxArchiveBytes - _position)
            {
                throw new InvalidDataException("The history archive exceeds its maximum size.");
            }
            while (!buffer.IsEmpty)
            {
                var count = Math.Min(ProtectionBlockSize - _bufferedBytes, buffer.Length);
                buffer[..count].CopyTo(_plaintext.AsMemory(_bufferedBytes));
                _bufferedBytes += count;
                _position += count;
                buffer = buffer[count..];
                if (_bufferedBytes == ProtectionBlockSize)
                {
                    await WriteFrameAsync(final: false, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>Returns bytes only from an authenticated block.</summary>
        /// <param name="buffer">Destination memory for plaintext from the current authenticated block</param>
        /// <param name="cancellationToken">Cancellation token for reading and authenticating the next block</param>
        /// <returns>Number of bytes copied, or zero when the destination is empty or no plaintext remains</returns>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_writing)
            {
                throw new InvalidOperationException();
            }
            if (buffer.IsEmpty || _position == Length)
            {
                return 0;
            }
            if (_readOffset == _bufferedBytes)
            {
                var left = Length - _position;
                await ReadFrameAsync((int)Math.Min(left, ProtectionBlockSize), left < ProtectionBlockSize, cancellationToken)
                    .ConfigureAwait(false);
            }

            var count = Math.Min(buffer.Length, _bufferedBytes - _readOffset);
            _plaintext.AsMemory(_readOffset, count).CopyTo(buffer);
            _readOffset += count;
            _position += count;
            return count;
        }

        /// <summary>Writes the authenticated final frame before the staging file is flushed and published.</summary>
        /// <param name="token">Cancellation token for writing the mandatory final frame</param>
        public ValueTask CompleteWriteAsync(CancellationToken token) => WriteFrameAsync(final: true, token);

        /// <summary>Checks the terminal tag even when the last plaintext block ended on a frame boundary.</summary>
        /// <param name="token">Cancellation token for reading the final tag when it has not already been checked</param>
        public async ValueTask CompleteReadAsync(CancellationToken token)
        {
            if (_position != Length)
            {
                throw new InvalidDataException("The protected history archive has unread content.");
            }
            if (!_finished)
            {
                await ReadFrameAsync(0, final: true, token).ConfigureAwait(false);
            }
            if (_file.Position != _file.Length)
            {
                throw new InvalidDataException("The protected history archive has trailing data.");
            }
        }

        /// <summary>Writes an authenticated frame at the current block index.</summary>
        /// <param name="final">True for the terminal frame, including an empty one at a block boundary</param>
        /// <param name="token">Cancellation token for sealing and writing the frame</param>
        private async ValueTask WriteFrameAsync(bool final, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            // The archive key is unique to the salt. Zero-based block numbers form unique 96-bit
            // nonces for that key. The final flag is authenticated to reject a truncated prefix.
            SetFrameContext((_position - _bufferedBytes) / ProtectionBlockSize, final);
            var ciphertext = _frame.AsSpan(0, _bufferedBytes);
            var tag = _frame.AsSpan(_bufferedBytes, PasswordProtection.TagSize);
            _cipher.Encrypt(
                nonce: _nonce,
                plaintext: _plaintext.AsSpan(0, _bufferedBytes),
                ciphertext: ciphertext,
                tag: tag,
                associatedData: _associatedData);
            await _file.WriteAsync(_frame.AsMemory(0, _bufferedBytes + PasswordProtection.TagSize), token).ConfigureAwait(false);
            _bufferedBytes = 0;
            _finished = final;
        }

        /// <summary>Verifies the tag, record order and final marker before exposing the decrypted bytes.</summary>
        /// <param name="length">Frame payload size in bytes, excluding the tag</param>
        /// <param name="final">True when the frame is expected to carry the authenticated final marker</param>
        /// <param name="token">Cancellation token for reading the frame and checking cancellation after authentication</param>
        private async ValueTask ReadFrameAsync(int length, bool final, CancellationToken token)
        {
            await _file.ReadExactlyAsync(_frame.AsMemory(0, length + PasswordProtection.TagSize), token).ConfigureAwait(false);
            SetFrameContext(_position / ProtectionBlockSize, final);
            _cipher.Decrypt(
                nonce: _nonce,
                ciphertext: _frame.AsSpan(0, length),
                tag: _frame.AsSpan(length, PasswordProtection.TagSize),
                plaintext: _plaintext.AsSpan(0, length),
                associatedData: _associatedData);
            token.ThrowIfCancellationRequested();
            _readOffset = 0;
            _bufferedBytes = length;
            _finished = final;
        }

        /// <summary>Authenticates the fixed envelope header and the final flag with the frame's indexed nonce.</summary>
        /// <param name="frameIndex">Zero-based frame index encoded in the nonce</param>
        /// <param name="final">Final-frame flag recorded with the authenticated header</param>
        private void SetFrameContext(long frameIndex, bool final)
        {
            BinaryPrimitives.WriteInt64BigEndian(_nonce.AsSpan(4), frameIndex);
            _associatedData[^1] = final ? (byte)1 : (byte)0;
        }

        /// <summary>Clears plaintext and releases the key without writing pending data.</summary>
        /// <param name="disposing">True when disposing the cipher and clearing the managed plaintext buffer</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CryptographicOperations.ZeroMemory(_plaintext);
                _cipher.Dispose();
            }
            base.Dispose(disposing);
        }

        /// <summary>Synchronous writes are not supported by this archive adapter.</summary>
        /// <param name="buffer">Source array from the synchronous stream contract</param>
        /// <param name="offset">Starting byte index in the source array</param>
        /// <param name="count">Number of bytes requested by the caller</param>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <summary>Synchronous reads are not supported by this archive adapter.</summary>
        /// <param name="buffer">Destination array from the synchronous stream contract</param>
        /// <param name="offset">Starting byte index in the destination array</param>
        /// <param name="count">Maximum number of bytes requested by the caller</param>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <summary>Each archive is processed in forward order.</summary>
        /// <param name="offset">Relative byte displacement from the synchronous stream contract</param>
        /// <param name="origin">Reference point for the requested displacement</param>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <summary>The archive length is determined by the framed data.</summary>
        /// <param name="value">Requested stream length in bytes</param>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <summary>The caller flushes the file after explicitly completing the final frame.</summary>
        public override void Flush() => throw new NotSupportedException();
    }
}
