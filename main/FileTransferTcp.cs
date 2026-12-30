using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KimNotes
{
    internal interface IFileTransferTransport : IFileTransferConnection
    {
        string Route { get; }
        int FastChunkBytes { get; }
        int FastBatchBytes { get; }
        int FastCreditBatches { get; }
        void EnableFastMode();
    }

    internal interface IFileTransferOptions
    {
        bool FastMode { get; }
        int ChunkBytes { get; }
        int BatchBytes { get; }
        int CreditBatches { get; }
    }

    // Length-prefixed TCP framing used when both peers are reachable directly over LAN IPv4 or global IPv6.
    // Falls back seamlessly to UDP when a peer is older, behind NAT, or blocked by firewall.
    internal sealed class TcpFileTransferConnection : IFileTransferTransport
    {
        internal const int TcpSocketBufferBytes = 512 * 1024;
        private const int HandshakeTimeoutMs = 3000;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("KNFT2T");
        private readonly Socket socket;
        private readonly NetworkStream stream;
        private readonly SemaphoreSlim readGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim writeGate = new SemaphoreSlim(1, 1);
        private int disposed;

        private TcpFileTransferConnection(Socket socket, string route)
        {
            this.socket = socket;
            ConfigureSocket(socket);
            stream = new NetworkStream(socket, ownsSocket: false);
            Route = route;
        }

        public string Route { get; }
        public int FastChunkBytes => 60 * 1024;
        public int FastBatchBytes => 16 * 60 * 1024; // 960 KiB exact multiple of 60 KiB
        public int FastCreditBatches => 4;
        public void EnableFastMode() { }

        internal static byte[] BuildHandshake(byte[] proof)
        {
            var packet = new byte[Magic.Length + proof.Length];
            Buffer.BlockCopy(Magic, 0, packet, 0, Magic.Length);
            Buffer.BlockCopy(proof, 0, packet, Magic.Length, proof.Length);
            return packet;
        }

        internal static TcpListener TryStartListener(IPAddress address, int port, bool ipv6Only)
        {
            TcpListener listener = null;
            try
            {
                listener = new TcpListener(address, port);
                if (ipv6Only && address.AddressFamily == AddressFamily.InterNetworkV6)
                    listener.Server.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.IPv6Only, true);
                listener.Start(8);
                return listener;
            }
            catch (SocketException)
            {
                try { listener?.Stop(); } catch { }
                return null;
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        }

        internal static async Task<TcpFileTransferConnection> ConnectAsync(
            IPEndPoint endpoint, byte[] localHandshake, byte[] expectedRemoteHandshake, string route, CancellationToken token)
        {
            var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                ConfigureSocket(socket);
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(HandshakeTimeoutMs);
                    using (timeout.Token.Register(() => CloseQuietly(socket)))
                    {
                        await Task.Factory.FromAsync(
                            (cb, state) => socket.BeginConnect(endpoint, cb, state),
                            socket.EndConnect, null).ConfigureAwait(false);
                        timeout.Token.ThrowIfCancellationRequested();
                        using (var hs = new NetworkStream(socket, ownsSocket: false))
                        {
                            await hs.WriteAsync(localHandshake, 0, localHandshake.Length, timeout.Token).ConfigureAwait(false);
                            var remote = await ReadExactAsync(hs, expectedRemoteHandshake.Length, timeout.Token).ConfigureAwait(false);
                            if (!FileTransferProtocol.FixedEquals(remote, expectedRemoteHandshake))
                                throw new InvalidDataException("TCP 配对认证失败。");
                        }
                    }
                }
                return new TcpFileTransferConnection(socket, route);
            }
            catch
            {
                CloseQuietly(socket);
                throw;
            }
        }

        internal static async Task<TcpFileTransferConnection> AuthenticateAcceptedAsync(
            Socket socket, byte[] localHandshake, byte[] expectedRemoteHandshake, string route, CancellationToken token)
        {
            try
            {
                ConfigureSocket(socket);
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(HandshakeTimeoutMs);
                    using (timeout.Token.Register(() => CloseQuietly(socket)))
                    using (var hs = new NetworkStream(socket, ownsSocket: false))
                    {
                        var remote = await ReadExactAsync(hs, expectedRemoteHandshake.Length, timeout.Token).ConfigureAwait(false);
                        if (!FileTransferProtocol.FixedEquals(remote, expectedRemoteHandshake))
                            throw new InvalidDataException("TCP 配对认证失败。");
                        await hs.WriteAsync(localHandshake, 0, localHandshake.Length, timeout.Token).ConfigureAwait(false);
                    }
                }
                return new TcpFileTransferConnection(socket, route);
            }
            catch
            {
                CloseQuietly(socket);
                throw;
            }
        }

        public async Task<byte[]> ReadAsync(CancellationToken token)
        {
            await readGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(TcpFileTransferConnection));
                // .NET Framework 4.8 NetworkStream.ReadAsync ignores CancellationToken;
                // aborting the socket on cancellation guarantees timeouts and user cancels never hang.
                using (token.Register(Dispose))
                {
                    byte[] header = await ReadExactAsync(stream, 4, token).ConfigureAwait(false);
                    int length = header[0] | (header[1] << 8) | (header[2] << 16) | (header[3] << 24);
                    if (length <= 0 || length > FileTransferProtocol.MaxFrameBytes)
                        throw new IOException("收到无法识别的传输数据。");
                    return await ReadExactAsync(stream, length, token).ConfigureAwait(false);
                }
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }
            catch (ObjectDisposedException) when (Volatile.Read(ref disposed) == 0)
            {
                throw new EndOfStreamException("另一台电脑已断开连接。");
            }
            finally { readGate.Release(); }
        }

        public async Task WriteAsync(byte[] data, CancellationToken token)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (data.Length == 0 || data.Length > FileTransferProtocol.MaxFrameBytes)
                throw new ArgumentOutOfRangeException(nameof(data));
            await writeGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(TcpFileTransferConnection));
                var packet = new byte[4 + data.Length];
                packet[0] = (byte)data.Length;
                packet[1] = (byte)(data.Length >> 8);
                packet[2] = (byte)(data.Length >> 16);
                packet[3] = (byte)(data.Length >> 24);
                Buffer.BlockCopy(data, 0, packet, 4, data.Length);
                using (token.Register(Dispose))
                    await stream.WriteAsync(packet, 0, packet.Length, token).ConfigureAwait(false);
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }
            catch (ObjectDisposedException) when (Volatile.Read(ref disposed) == 0)
            {
                throw new EndOfStreamException("另一台电脑已断开连接。");
            }
            finally { writeGate.Release(); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { socket.Shutdown(SocketShutdown.Both); } catch { }
            try { stream.Dispose(); } catch { }
            CloseQuietly(socket);
        }

        private static void ConfigureSocket(Socket socket)
        {
            try { socket.NoDelay = true; } catch { }
            try { socket.SendBufferSize = TcpSocketBufferBytes; } catch { }
            try { socket.ReceiveBufferSize = TcpSocketBufferBytes; } catch { }
        }

        private static async Task<byte[]> ReadExactAsync(Stream stream, int count, CancellationToken token)
        {
            var buffer = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int read = await stream.ReadAsync(buffer, offset, count - offset, token).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException("另一台电脑已断开连接。");
                offset += read;
            }
            return buffer;
        }

        private static void CloseQuietly(Socket socket)
        {
            try { socket?.Close(); } catch { }
            try { socket?.Dispose(); } catch { }
        }
    }
}
