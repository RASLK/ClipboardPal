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
        public static async Task<ProtectedArchiveStream> OpenWriteAsync(FileStream file, string password, CancellationToken token)
        {
            var header = new byte[ProtectedHeaderSize];
            ProtectedHeader.CopyTo(header);
            RandomNumberGenerator.Fill(header.AsSpan(ProtectedHeader.Length));
            var cipher = PasswordProtection.CreateCipher(password, header, token);
            try
            {
                await file.WriteAsync(header, token).ConfigureAwait(false);
                return new ProtectedArchiveStream(file, header, cipher, writing: true, plaintextLength: 0);
            }
            catch
            {
                cipher.Dispose();
                throw;
            }
        }

        /// <summary>Validates framing and derives the plaintext length without reading or allocating a full archive.</summary>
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
                return new ProtectedArchiveStream(file, header, cipher, writing: false, plaintextLength);
            }
            catch
            {
                cipher.Dispose();
                throw;
            }
        }

        /// <summary>Writes full authenticated blocks while buffering at most one partial block.</summary>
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
        public ValueTask CompleteWriteAsync(CancellationToken token) => WriteFrameAsync(final: true, token);

        /// <summary>Checks the terminal tag even when the last plaintext block ended on a frame boundary.</summary>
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
        private async ValueTask WriteFrameAsync(bool final, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            // The archive key is unique to the salt. Zero-based block numbers form unique 96-bit
            // nonces for that key. The final flag is authenticated to reject a truncated prefix.
            SetFrameContext((_position - _bufferedBytes) / ProtectionBlockSize, final);
            var ciphertext = _frame.AsSpan(0, _bufferedBytes);
            var tag = _frame.AsSpan(_bufferedBytes, PasswordProtection.TagSize);
            _cipher.Encrypt(_nonce, _plaintext.AsSpan(0, _bufferedBytes), ciphertext, tag, _associatedData);
            await _file.WriteAsync(_frame.AsMemory(0, _bufferedBytes + PasswordProtection.TagSize), token).ConfigureAwait(false);
            _bufferedBytes = 0;
            _finished = final;
        }

        /// <summary>Verifies the tag, record order and final marker before exposing the decrypted bytes.</summary>
        private async ValueTask ReadFrameAsync(int length, bool final, CancellationToken token)
        {
            await _file.ReadExactlyAsync(_frame.AsMemory(0, length + PasswordProtection.TagSize), token).ConfigureAwait(false);
            SetFrameContext(_position / ProtectionBlockSize, final);
            _cipher.Decrypt(_nonce, _frame.AsSpan(0, length), _frame.AsSpan(length, PasswordProtection.TagSize),
                _plaintext.AsSpan(0, length), _associatedData);
            token.ThrowIfCancellationRequested();
            _readOffset = 0;
            _bufferedBytes = length;
            _finished = final;
        }

        /// <summary>Authenticates the fixed envelope header and the final flag with the frame's indexed nonce.</summary>
        private void SetFrameContext(long frameIndex, bool final)
        {
            BinaryPrimitives.WriteInt64BigEndian(_nonce.AsSpan(4), frameIndex);
            _associatedData[^1] = final ? (byte)1 : (byte)0;
        }

        /// <summary>Clears plaintext and releases the key without writing pending data.</summary>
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
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <summary>Synchronous reads are not supported by this archive adapter.</summary>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <summary>Each archive is processed in forward order.</summary>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <summary>The archive length is determined by the framed data.</summary>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <summary>The caller flushes the file after explicitly completing the final frame.</summary>
        public override void Flush() => throw new NotSupportedException();
    }
}
