using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KimNotes;
using KimNotes.utils;
using KimNotes.Windows.Transfer;

internal static class TransferRegression
{
    private sealed class Wire : IFileTransferConnection
    {
        internal readonly BlockingCollection<byte[]> Incoming = new BlockingCollection<byte[]>();
        internal Action<byte[]> OnWrite;

        public Task<byte[]> ReadAsync(CancellationToken token)
        {
            return Task.Run(() => Incoming.Take(token), token);
        }

        public Task WriteAsync(byte[] data, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            OnWrite(data);
            return Task.FromResult(true);
        }

        public void Dispose() { Incoming.Dispose(); }
    }

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new Exception(message);
    }

    private static void RejectReservedNames()
    {
        var encode = typeof(FileTransferProtocol).GetMethod("EncodeOffer", BindingFlags.Static | BindingFlags.NonPublic);
        foreach (string name in new[] { "CON", "NUL.txt", "LPT1.log", "COM4 .png" })
        using (var wire = new Wire())
        {
            wire.Incoming.Add((byte[])encode.Invoke(null, new object[] { name, "sender", 5L }));
            try { FileTransferProtocol.ReadOfferAsync(wire, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Single-file receipt accepted " + name);
        }
    }

    private static async Task ReceiveWithDroppedReceipt(string root)
    {
        string target = Path.Combine(root, "received.bin");
        byte[] bytes = { 17, 29, 41 };
        int writes = 0;
        using (var wire = new Wire())
        using (var hash = SHA256.Create())
        using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            wire.Incoming.Add(bytes);
            wire.Incoming.Add(hash.ComputeHash(bytes));
            wire.OnWrite = frame =>
            {
                writes++;
                if (File.Exists(target)) throw new EndOfStreamException("Peer closed after publication.");
            };
            var offer = new IncomingTransfer("received.bin", "test", bytes.Length);
            bool saved = await FileTransferProtocol.ReceiveAsync(wire, offer, item => target, new Progress<long>(), stop.Token);
            Check(saved && writes == 3 && File.ReadAllBytes(target).SequenceEqual(bytes), "Saved file or final receipt missing.");
        }
    }

    private static async Task BundleRoundTrip(string root)
    {
        string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
        Directory.CreateDirectory(Path.Combine(source, "empty-dir"));
        File.WriteAllBytes(Path.Combine(source, "empty.bin"), new byte[0]);
        var bytes = new byte[1024 * 1024 + 19];
        new Random(8491).NextBytes(bytes);
        File.WriteAllBytes(Path.Combine(source, "large.bin"), bytes);
        using (var send = new Wire())
        using (var receive = new Wire())
        using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            send.OnWrite = receive.Incoming.Add;
            receive.OnWrite = send.Incoming.Add;
            var sending = FileTransferBundle.SendAsync(send, FileTransferBundle.Create(new[] { source }), null, stop.Token);
            var offer = await FileTransferBundle.ReadOfferAsync(receive, stop.Token);
            var saved = await FileTransferBundle.ReceiveAsync(receive, offer, destination, null, stop.Token);
            Check(await sending && saved == Path.Combine(destination, "source"), "Bundle completion was not acknowledged by both peers.");
            Check(File.ReadAllBytes(Path.Combine(saved, "large.bin")).SequenceEqual(bytes) &&
                new FileInfo(Path.Combine(saved, "empty.bin")).Length == 0 && Directory.Exists(Path.Combine(saved, "empty-dir")),
                "Bundle content changed in transit.");
            Check(!Directory.EnumerateFileSystemEntries(destination, "*.part").Any(), "Temporary transfer data was left behind.");
        }
    }

    private static async Task CancelAndRetry(string root)
    {
        string source = Path.Combine(root, "retry.bin");
        string destination = Directory.CreateDirectory(Path.Combine(root, "retry")).FullName;
        byte[] bytes = { 7, 9, 12 };
        File.WriteAllBytes(source, bytes);
        var bundle = FileTransferBundle.Create(new[] { source });
        foreach (bool cancel in new[] { true, false })
        {
            using (var send = new Wire())
            using (var receive = new Wire())
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                send.OnWrite = frame =>
                {
                    receive.Incoming.Add(frame);
                    if (cancel && frame.SequenceEqual(bytes)) stop.Cancel();
                };
                receive.OnWrite = send.Incoming.Add;
                var sending = FileTransferBundle.SendAsync(send, bundle, null, stop.Token);
                var offer = await FileTransferBundle.ReadOfferAsync(receive, stop.Token);
                var receiving = FileTransferBundle.ReceiveAsync(receive, offer, destination, null, stop.Token);
                try { await Task.WhenAll(sending, receiving); }
                catch (OperationCanceledException) { if (!cancel) throw; }
                if (cancel)
                    Check(sending.IsCanceled && receiving.IsCanceled && !Directory.EnumerateFileSystemEntries(destination).Any(),
                        "Cancelling before publication left a transfer or partial file behind.");
                else
                    Check(sending.Result && receiving.Result == destination &&
                        File.ReadAllBytes(Path.Combine(destination, "retry.bin")).SequenceEqual(bytes),
                        "Retry after cancellation did not save the original bytes.");
            }
        }
    }

    private static void ClosePendingOffer()
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var reception = new FileTransferReception(null, null))
        using (var session = new TransferSession(reception, null))
        using (var operation = new CancellationTokenSource())
        {
            var window = new TransferWindow(session, () => "");
            var choice = new TaskCompletionSource<string>();
            typeof(TransferWindow).GetField("decision", flags).SetValue(window, choice);
            typeof(TransferSession).GetField("operation", flags).SetValue(session, operation);
            var args = new CancelEventArgs();
            try
            {
                typeof(TransferWindow).GetMethod("OnClosing", flags).Invoke(window, new object[] { args });
                Check(args.Cancel && choice.Task.IsCompleted && choice.Task.Result == null && !operation.IsCancellationRequested,
                    "Closing an incoming offer tore down the connection before it could send a refusal.");
            }
            finally { window.CloseForSession(); }
        }
    }

    private sealed class ImmediatePosts : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object state) { callback(state); }
    }

    private static void LateProgressAfterSuccess()
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var reception = new FileTransferReception(null, null))
        using (var session = new TransferSession(reception, null))
        using (var operation = new CancellationTokenSource())
        {
            var window = new TransferWindow(session, () => "");
            var type = typeof(TransferSession);
            var previous = SynchronizationContext.Current;
            try
            {
                type.GetField("operation", flags).SetValue(session, operation);
                SynchronizationContext.SetSynchronizationContext(new ImmediatePosts());
                var queued = (IProgress<long>)type.GetMethod("Feedback", flags).Invoke(session, null);
                queued.Report(1);
                type.GetProperty("Succeeded", flags).SetValue(session, true);
                session.SetStatus("done");
                queued.Report(2);
                var progress = (FrameworkElement)typeof(TransferWindow).GetField("showProgress", flags).GetValue(window);
                var result = (FrameworkElement)typeof(TransferWindow).GetField("showResult", flags).GetValue(window);
                Check(session.Status == "done", "A queued progress callback replaced the final status.");
                Check(progress.Visibility != Visibility.Visible || result.Visibility != Visibility.Visible,
                    "Progress and completion overlap while the pickup registration is closing.");
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
                window.CloseForSession();
            }
        }
    }

    private static void TabFeedback()
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var reception = new FileTransferReception(null, null))
        using (var session = new TransferSession(reception, null))
        {
            var window = new TransferWindow(session, () => "invalid");
            var mode = typeof(TransferWindow).GetMethod("SetMode", flags);
            var label = (TextBlock)typeof(TransferWindow).GetField("status", flags).GetValue(window);
            try
            {
                mode.Invoke(window, new object[] { true });
                typeof(TransferWindow).GetMethod("TakeOrPaste", flags).Invoke(window, null);
                Check(label.Visibility == Visibility.Visible && label.Text.Contains("取件码"), "Missing pickup validation.");
                mode.Invoke(window, new object[] { false });
                Check(label.Visibility != Visibility.Visible, "The send page displays an error from the receive page.");
                mode.Invoke(window, new object[] { true });
                Check(label.Visibility == Visibility.Visible && label.Text.Contains("取件码"), "Original receive feedback lost.");
            }
            finally { window.CloseForSession(); }
        }
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            throw new InvalidOperationException("Unexpected HTTP request in the transfer lifetime test.");
        }
    }

    private static void ExpiredReceiver()
    {
        InitConfig.InitSettings();
        using (var cloud = new CloudSync(new CloudApi(new OfflineHandler()), false))
        {
            var login = new CloudSession { UserId = Guid.NewGuid().ToString(), SessionId = Guid.NewGuid().ToString(), ProtocolVersion = 2 };
            typeof(CloudSync).GetProperty("Session", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(cloud, login);
            using (var reception = new FileTransferReception(cloud, null))
            using (var wire = new Wire())
            {
                int prompts = 0, refusals = 0;
                Func<TransferOffer, CancellationToken, Task<string>> decline = (offer, token) =>
                {
                    prompts++;
                    return Task.FromResult<string>(null);
                };
                wire.OnWrite = frame => { if (frame.SequenceEqual(new byte[] { 0 })) refusals++; };
                var incoming = new IncomingTransfer("demo.txt", "receiver", 1);
                using (var expired = new TransferSession(reception, decline))
                {
                    InitConfig.SetConfigValue("checkBox3", "True");
                    cloud.ApplyPrivacyMode();
                    Check(expired.HasEnded && !reception.IsSignedIn, "Privacy mode did not end the receiver lifetime.");
                    InitConfig.SetConfigValue("checkBox3", "False");
                    cloud.ApplyPrivacyMode();
                    Check(reception.IsSignedIn, "Current account could not resume file transfers.");
                    expired.ReceiveIncomingAsync(wire, incoming, CancellationToken.None).GetAwaiter().GetResult();
                    Check(prompts == 0 && refusals == 1, "An expired transfer session consumed an offer without refusing it.");
                    using (var fresh = new TransferSession(reception, decline))
                        fresh.ReceiveIncomingAsync(wire, incoming, CancellationToken.None).GetAwaiter().GetResult();
                    Check(prompts == 1 && refusals == 2, "A fresh receiver could not handle the next offer.");
                }
            }
        }
    }

    private static string NewTransferCode()
    {
        var bytes = new byte[32];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private sealed class LegacyPeerWire : IFileTransferConnection
    {
        private readonly Wire inner;
        internal LegacyPeerWire(Wire inner) { this.inner = inner; }
        public Task<byte[]> ReadAsync(CancellationToken token) { return inner.ReadAsync(token); }
        public Task WriteAsync(byte[] data, CancellationToken token) { return inner.WriteAsync(data, token); }
        public void Dispose() { inner.Dispose(); }
    }

    private sealed class MockFastTransport : IFileTransferTransport
    {
        private readonly Wire inner;
        internal bool FastEnabled;
        internal MockFastTransport(Wire inner) { this.inner = inner; }
        public string Route { get { return "局域网传输"; } }
        public int FastChunkBytes { get { return 24 * 1024; } }
        public int FastBatchBytes { get { return 40 * 24 * 1024; } }
        public int FastCreditBatches { get { return 4; } }
        public void EnableFastMode() { FastEnabled = true; }
        public Task<byte[]> ReadAsync(CancellationToken token) { return inner.ReadAsync(token); }
        public Task WriteAsync(byte[] data, CancellationToken token) { return inner.WriteAsync(data, token); }
        public void Dispose() { inner.Dispose(); }
    }

    private static async Task LegacyAndNewCompatibility(string root)
    {
        string source = Path.Combine(root, "compat.bin");
        var bytes = new byte[2 * 1024 * 1024 + 37];
        new Random(202612).NextBytes(bytes);
        File.WriteAllBytes(source, bytes);
        string code = NewTransferCode();

        foreach (bool newIsSender in new[] { true, false })
        {
            string dest = Directory.CreateDirectory(Path.Combine(root, newIsSender ? "compat-new-to-old" : "compat-old-to-new")).FullName;
            using (var wireA = new Wire())
            using (var wireB = new Wire())
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            {
                wireA.OnWrite = wireB.Incoming.Add;
                wireB.OnWrite = wireA.Incoming.Add;
                var newSide = new MockFastTransport(newIsSender ? wireA : wireB);
                var oldSide = new LegacyPeerWire(newIsSender ? wireB : wireA);
                IFileTransferConnection senderWire = newIsSender ? (IFileTransferConnection)newSide : oldSide;
                IFileTransferConnection receiverWire = newIsSender ? (IFileTransferConnection)oldSide : newSide;

                var openSender = EncryptedFileTransfer.OpenAsync(senderWire, code, true, stop.Token);
                var openReceiver = EncryptedFileTransfer.OpenAsync(receiverWire, code, false, stop.Token);
                await Task.WhenAll(openSender, openReceiver);
                using (var encSend = openSender.Result)
                using (var encRecv = openReceiver.Result)
                {
                    Check(!newSide.FastEnabled && !((IFileTransferOptions)encSend).FastMode && !((IFileTransferOptions)encRecv).FastMode,
                        "FastMode must stay disabled when talking to an older peer.");
                    var sendTask = FileTransferBundle.SendAsync(encSend, FileTransferBundle.Create(new[] { source }), null, stop.Token);
                    var offer = await FileTransferBundle.ReadOfferAsync(encRecv, stop.Token);
                    var saved = await FileTransferBundle.ReceiveAsync(encRecv, offer, dest, null, stop.Token);
                    Check(await sendTask && saved == dest && File.ReadAllBytes(Path.Combine(dest, "compat.bin")).SequenceEqual(bytes),
                        "New<->Old encrypted transfer corrupted data.");
                }
            }
        }
    }

    private static async Task DirectIpv4TcpFastTransfer(string root)
    {
        string source = Path.Combine(root, "tcp-fast.bin");
        string dest = Directory.CreateDirectory(Path.Combine(root, "tcp-dest")).FullName;
        var bytes = new byte[16 * 1024 * 1024 + 131];
        new Random(99881).NextBytes(bytes);
        File.WriteAllBytes(source, bytes);
        string code = NewTransferCode();

        byte[] senderProof, receiverProof;
        using (var hmac = new HMACSHA256(FileTransferP2p.DecodeCode(code)))
        {
            senderProof = TcpFileTransferConnection.BuildHandshake(hmac.ComputeHash(Encoding.ASCII.GetBytes("KimNotes file transfer TCP v2 s")));
            receiverProof = TcpFileTransferConnection.BuildHandshake(hmac.ComputeHash(Encoding.ASCII.GetBytes("KimNotes file transfer TCP v2 r")));
        }

        var listener = TcpFileTransferConnection.TryStartListener(IPAddress.Loopback, 0, ipv6Only: false);
        Check(listener != null, "IPv4 loopback TCP listener failed to start.");
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                var acceptTask = Task.Run(async () =>
                {
                    var sock = await listener.AcceptSocketAsync();
                    return await TcpFileTransferConnection.AuthenticateAcceptedAsync(sock, receiverProof, senderProof, "局域网传输", stop.Token);
                });
                var connectTask = TcpFileTransferConnection.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), senderProof, receiverProof, "局域网传输", stop.Token);
                await Task.WhenAll(acceptTask, connectTask);
                using (var sTcp = connectTask.Result)
                using (var rTcp = acceptTask.Result)
                {
                    var openS = EncryptedFileTransfer.OpenAsync(sTcp, code, true, stop.Token);
                    var openR = EncryptedFileTransfer.OpenAsync(rTcp, code, false, stop.Token);
                    await Task.WhenAll(openS, openR);
                    using (var encS = openS.Result)
                    using (var encR = openR.Result)
                    {
                        Check(((IFileTransferOptions)encS).FastMode && ((IFileTransferOptions)encR).FastMode,
                            "Expected FastMode enabled over Direct IPv4 TCP.");
                        var sw = Stopwatch.StartNew();
                        var sendTask = FileTransferBundle.SendAsync(encS, FileTransferBundle.Create(new[] { source }), null, stop.Token);
                        var offer = await FileTransferBundle.ReadOfferAsync(encR, stop.Token);
                        var saved = await FileTransferBundle.ReceiveAsync(encR, offer, dest, null, stop.Token);
                        Check(await sendTask && saved == dest, "Direct IPv4 TCP bundle send failed.");
                        sw.Stop();
                        Check(File.ReadAllBytes(Path.Combine(dest, "tcp-fast.bin")).SequenceEqual(bytes), "Direct IPv4 TCP bytes mismatch.");
                        double mbps = bytes.Length / (1024.0 * 1024.0) / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                        Console.WriteLine(string.Format("  [BENCH] Direct IPv4 TCP 16 MiB (AES+HMAC+SHA256+Disk): {0} ms ({1:F1} MB/s)", sw.ElapsedMilliseconds, mbps));
                    }
                }
            }
        }
        finally { listener.Stop(); }
    }

    private static async Task StripedUdpIpv4OnlyTransfer(string root)
    {
        string source = Path.Combine(root, "udp-fast.bin");
        string dest = Directory.CreateDirectory(Path.Combine(root, "udp-dest")).FullName;
        var bytes = new byte[8 * 1024 * 1024 + 59];
        new Random(77412).NextBytes(bytes);
        File.WriteAllBytes(source, bytes);
        string code = NewTransferCode();

        // Local minimal KNFT1 IPv4-only rendezvous (no LAN/IPv6 candidates -> forces pure IPv4 NAT-style UDP path).
        string prevServer = Environment.GetEnvironmentVariable("KIMNOTES_P2P_SERVER");
        using (var rendezvous = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
        {
            int rPort = ((IPEndPoint)rendezvous.Client.LocalEndPoint).Port;
            Environment.SetEnvironmentVariable("KIMNOTES_P2P_SERVER", "127.0.0.1:" + rPort);
            var serverTask = Task.Run(async () =>
            {
                IPEndPoint sEp = null, rEp = null;
                string roomId = null;
                while (!stop.IsCancellationRequested)
                {
                    UdpReceiveResult pkt;
                    try { pkt = await rendezvous.ReceiveAsync(); } catch { break; }
                    if (pkt.Buffer.Length < 2 || pkt.Buffer[0] != 8) continue;
                    var parts = Encoding.ASCII.GetString(pkt.Buffer, 1, pkt.Buffer.Length - 1).Split(' ');
                    if (parts.Length < 4 || parts[0] != "KNFT1") continue;
                    roomId = parts[2];
                    if (parts[1] == "s") sEp = pkt.RemoteEndPoint;
                    else if (parts[1] == "r") rEp = pkt.RemoteEndPoint;
                    if (sEp != null && rEp != null)
                    {
                        byte[] toS = BuildKnft1("KNFT1 peer " + roomId + " " + rEp.Address + " " + rEp.Port);
                        byte[] toR = BuildKnft1("KNFT1 peer " + roomId + " " + sEp.Address + " " + sEp.Port);
                        await rendezvous.SendAsync(toS, toS.Length, sEp);
                        await rendezvous.SendAsync(toR, toR.Length, rEp);
                    }
                }
            });
            try
            {
                var acceptWire = FileTransferP2p.AcceptAsync(code, stop.Token);
                var connectWire = FileTransferP2p.ConnectAsync(code, stop.Token);
                await Task.WhenAll(acceptWire, connectWire);
                using (var sWire = connectWire.Result)
                using (var rWire = acceptWire.Result)
                {
                    Check(!(sWire is TcpFileTransferConnection) && !(rWire is TcpFileTransferConnection),
                        "Expected pure IPv4 UDP transport when no LAN/IPv6 candidates are exchanged.");
                    var openS = EncryptedFileTransfer.OpenAsync(sWire, code, true, stop.Token);
                    var openR = EncryptedFileTransfer.OpenAsync(rWire, code, false, stop.Token);
                    await Task.WhenAll(openS, openR);
                    using (var encS = openS.Result)
                    using (var encR = openR.Result)
                    {
                        Check(((IFileTransferOptions)encS).FastMode && ((IFileTransferOptions)encR).FastMode,
                            "Expected FastMode 31-channel striping over UDP.");
                        var sw = Stopwatch.StartNew();
                        var sendTask = FileTransferBundle.SendAsync(encS, FileTransferBundle.Create(new[] { source }), null, stop.Token);
                        var offer = await FileTransferBundle.ReadOfferAsync(encR, stop.Token);
                        var saved = await FileTransferBundle.ReceiveAsync(encR, offer, dest, null, stop.Token);
                        Check(await sendTask && saved == dest, "31-channel UDP bundle send failed.");
                        sw.Stop();
                        Check(File.ReadAllBytes(Path.Combine(dest, "udp-fast.bin")).SequenceEqual(bytes), "31-channel UDP bytes mismatch.");
                        double mbps = bytes.Length / (1024.0 * 1024.0) / Math.Max(0.001, sw.Elapsed.TotalSeconds);
                        Console.WriteLine(string.Format("  [BENCH] 31-ch Striped IPv4 UDP 8 MiB (AES+HMAC+SHA256+Disk): {0} ms ({1:F1} MB/s)", sw.ElapsedMilliseconds, mbps));
                    }
                }
            }
            finally
            {
                stop.Cancel();
                rendezvous.Close();
                Environment.SetEnvironmentVariable("KIMNOTES_P2P_SERVER", prevServer);
                try { serverTask.Wait(1000); } catch { }
            }
        }
    }

    private static byte[] BuildKnft1(string text)
    {
        var body = Encoding.ASCII.GetBytes(text);
        var buf = new byte[1 + body.Length];
        buf[0] = 8;
        Buffer.BlockCopy(body, 0, buf, 1, body.Length);
        return buf;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", Path.Combine(args[0], "test-data"));
        int failures = 0;
        var checks = new Action[] {
            () => ReceiveWithDroppedReceipt(args[0]).GetAwaiter().GetResult(),
            () => BundleRoundTrip(args[0]).GetAwaiter().GetResult(),
            () => CancelAndRetry(args[0]).GetAwaiter().GetResult(),
            ClosePendingOffer,
            LateProgressAfterSuccess,
            TabFeedback,
            ExpiredReceiver,
            RejectReservedNames,
            () => Task.Run(() => LegacyAndNewCompatibility(args[0])).GetAwaiter().GetResult(),
            () => Task.Run(() => DirectIpv4TcpFastTransfer(args[0])).GetAwaiter().GetResult(),
            () => Task.Run(() => StripedUdpIpv4OnlyTransfer(args[0])).GetAwaiter().GetResult()
        };
        string[] names = { "legacy receipt loss after save", "bundle round trip across batch boundary", "cancel and retry a bundle", "dismiss pending offer", "late progress after success", "independent tab feedback", "receiver lifetime across privacy changes", "single-file name validation", "new<->old bidirectional compatibility", "direct IPv4 TCP fast transfer", "31-channel striped IPv4 UDP transfer" };
        for (int i = 0; i < checks.Length; i++)
        {
            try { checks[i](); Console.WriteLine("PASS " + names[i]); }
            catch (Exception error) { failures++; Console.Error.WriteLine("FAIL " + names[i] + ": " + error.GetBaseException().Message); }
        }
        return failures == 0 ? 0 : 1;
    }
}
