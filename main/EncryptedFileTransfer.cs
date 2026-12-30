using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KimNotes
{
    // The UDP rendezvous sees only the hash of the invite. Peers use the invite and
    // fresh nonces to derive independent encryption and authentication keys per direction.
    internal sealed class EncryptedFileTransfer : IFileTransferConnection, IFileTransferOptions
    {
        private const int IvBytes = 16;
        private const int TagBytes = 32;
        private static readonly byte[] PickupReuseMarker = Encoding.ASCII.GetBytes("KimNotesPickup+1");
        private static readonly byte[] FastTransferMarker = { (byte)'K', (byte)'N', (byte)'F', (byte)'T', (byte)'v', (byte)'2', 0, 1 };
        private readonly IFileTransferConnection connection;
        private readonly byte[] sendCipher, sendMac, readCipher, readMac;
        private readonly byte[] sendSeqBytes = new byte[8];
        private readonly byte[] readSeqBytes = new byte[8];
        private readonly Aes sendAes, readAes;
        private readonly HMACSHA256 sendHmac, readHmac;
        private ulong sent, received;

        public bool FastMode { get; }
        public int ChunkBytes { get; }
        public int BatchBytes { get; }
        public int CreditBatches { get; }

        private EncryptedFileTransfer(IFileTransferConnection connection, byte[] sessionKey, bool sender,
            bool fastMode, int chunkBytes, int batchBytes, int creditBatches)
        {
            this.connection = connection;
            FastMode = fastMode;
            ChunkBytes = chunkBytes;
            BatchBytes = batchBytes;
            CreditBatches = creditBatches;
            byte sendDirection = sender ? (byte)1 : (byte)2;
            byte readDirection = sender ? (byte)2 : (byte)1;
            using (var hmac = new HMACSHA256(sessionKey))
            {
                sendCipher = hmac.ComputeHash(new[] { sendDirection, (byte)1 });
                sendMac = hmac.ComputeHash(new[] { sendDirection, (byte)2 });
                readCipher = hmac.ComputeHash(new[] { readDirection, (byte)1 });
                readMac = hmac.ComputeHash(new[] { readDirection, (byte)2 });
            }
            sendAes = Aes.Create();
            sendAes.Key = sendCipher;
            readAes = Aes.Create();
            readAes.Key = readCipher;
            sendHmac = new HMACSHA256(sendMac);
            readHmac = new HMACSHA256(readMac);
        }

        internal static async Task<IFileTransferConnection> OpenAsync(IFileTransferConnection connection, string code, bool sender, CancellationToken token)
            => (await OpenSessionAsync(connection, code, sender, false, token).ConfigureAwait(false)).Connection;

        internal static Task<(IFileTransferConnection Connection, bool CanReuse)> OpenPickupAsync(
            IFileTransferConnection connection, string code, bool sender, CancellationToken token)
            => OpenSessionAsync(connection, code, sender, true, token);

        private static async Task<(IFileTransferConnection Connection, bool CanReuse)> OpenSessionAsync(
            IFileTransferConnection connection, string code, bool sender, bool offerPickupReuse, CancellationToken token)
        {
            var transport = connection as IFileTransferTransport;
            var local = new byte[32];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(local);
            // Preserve the 32-byte nonce format so older peers stay 100% compatible.
            // Pickup reuse marks bytes 0..15; v2 fast transfer marks bytes 0..7 (leaving 192 random bits per peer).
            if (offerPickupReuse) Buffer.BlockCopy(PickupReuseMarker, 0, local, 0, PickupReuseMarker.Length);
            else if (transport != null) Buffer.BlockCopy(FastTransferMarker, 0, local, 0, FastTransferMarker.Length);
            await connection.WriteAsync(local, token).ConfigureAwait(false);
            byte[] remote = await FileTransferProtocol.ReadAsync(connection, token, 15).ConfigureAwait(false);
            if (remote.Length != local.Length) throw new InvalidDataException("对方的配对响应无效。");
            bool canReuse = offerPickupReuse && HasMarker(remote, PickupReuseMarker);
            bool fastMode = !offerPickupReuse && transport != null && HasMarker(remote, FastTransferMarker);
            var salt = new byte[65];
            salt[0] = 1;
            Buffer.BlockCopy(sender ? local : remote, 0, salt, 1, 32);
            Buffer.BlockCopy(sender ? remote : local, 0, salt, 33, 32);
            byte[] secret = FileTransferP2p.DecodeCode(code);
            try
            {
                using (var hmac = new HMACSHA256(secret))
                {
                    if (fastMode) transport.EnableFastMode();
                    int chunkBytes = fastMode ? transport.FastChunkBytes : 32 * 1024;
                    int batchBytes = fastMode ? transport.FastBatchBytes : 1024 * 1024;
                    int creditBatches = fastMode ? transport.FastCreditBatches : 1;
                    return (new EncryptedFileTransfer(connection, hmac.ComputeHash(salt), sender,
                        fastMode, chunkBytes, batchBytes, creditBatches), canReuse);
                }
            }
            finally { Array.Clear(secret, 0, secret.Length); }
        }

        private static bool HasMarker(byte[] nonce, byte[] marker)
        {
            if (nonce.Length < marker.Length) return false;
            for (int i = 0; i < marker.Length; i++)
                if (nonce[i] != marker[i]) return false;
            return true;
        }

        public async Task WriteAsync(byte[] data, CancellationToken token)
        {
            byte[] frame;
            sendAes.GenerateIV();
            using (var cipher = sendAes.CreateEncryptor())
            {
                byte[] encrypted = cipher.TransformFinalBlock(data, 0, data.Length);
                frame = new byte[IvBytes + encrypted.Length + TagBytes];
                Buffer.BlockCopy(sendAes.IV, 0, frame, 0, IvBytes);
                Buffer.BlockCopy(encrypted, 0, frame, IvBytes, encrypted.Length);
            }
            byte[] tag = Authenticate(sendHmac, sent++, sendSeqBytes, frame);
            Buffer.BlockCopy(tag, 0, frame, frame.Length - TagBytes, TagBytes);
            await connection.WriteAsync(frame, token).ConfigureAwait(false);
        }

        public async Task<byte[]> ReadAsync(CancellationToken token)
        {
            byte[] frame = await connection.ReadAsync(token).ConfigureAwait(false);
            if (frame.Length < 64 || (frame.Length - IvBytes - TagBytes) % IvBytes != 0)
                throw new InvalidDataException("收到无效的加密数据。");
            var actual = new byte[TagBytes];
            Buffer.BlockCopy(frame, frame.Length - TagBytes, actual, 0, TagBytes);
            if (!FileTransferProtocol.FixedEquals(Authenticate(readHmac, received, readSeqBytes, frame), actual))
                throw new InvalidDataException("配对校验失败，请重新配对。");
            received++;
            var iv = new byte[IvBytes];
            Buffer.BlockCopy(frame, 0, iv, 0, IvBytes);
            using (var cipher = readAes.CreateDecryptor(readCipher, iv))
                return cipher.TransformFinalBlock(frame, IvBytes, frame.Length - IvBytes - TagBytes);
        }

        private static byte[] Authenticate(HMACSHA256 hmac, ulong sequence, byte[] prefix, byte[] frame)
        {
            hmac.Initialize();
            for (int i = 0; i < 8; i++) prefix[i] = (byte)(sequence >> (i * 8));
            hmac.TransformBlock(prefix, 0, prefix.Length, prefix, 0);
            hmac.TransformFinalBlock(frame, 0, frame.Length - TagBytes);
            return hmac.Hash;
        }

        public void Dispose()
        {
            sendAes.Dispose();
            readAes.Dispose();
            sendHmac.Dispose();
            readHmac.Dispose();
            Array.Clear(sendCipher, 0, sendCipher.Length);
            Array.Clear(sendMac, 0, sendMac.Length);
            Array.Clear(readCipher, 0, readCipher.Length);
            Array.Clear(readMac, 0, readMac.Length);
            connection.Dispose();
        }
    }
}
