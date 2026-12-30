using KimNotes.utils;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace KimNotes
{
    // Owned by the application and called from its UI thread.
    internal sealed class FileTransferReception : IDisposable
    {
        private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        private readonly CloudSync cloud;
        private readonly Func<IFileTransferConnection, IncomingTransfer, CancellationToken, Task> present;
        private CancellationTokenSource listening;
        private CancellationToken observedSession;
        private bool started, suspended, disposed;
        private bool backgroundEnabled, toolActive, receivingFile;
        private string lastDirectFailure;

        internal bool Enabled { get; private set; } = true;
        internal bool IsSignedIn => !disposed && cloud?.CanUseAccountTransfer == true;
        internal CancellationToken TransferLifetime => IsSignedIn
            ? cloud.AccountTransferLifetime(cloud.Session) : new CancellationToken(true);
        internal bool CanWaitForFiles => backgroundEnabled || toolActive;
        internal bool AccountReady { get; private set; }
        internal string LastDirectDiagnostic => IsSignedIn && CanWaitForFiles ? lastDirectFailure : null;
        internal event Action Changed;

        internal FileTransferReception(CloudSync cloud,
            Func<IFileTransferConnection, IncomingTransfer, CancellationToken, Task> present)
        {
            this.cloud = cloud;
            this.present = present;
            observedSession = TransferLifetime;
            if (cloud != null) cloud.Changed += AccountChanged;
        }

        internal void Start()
        {
            started = true;
            UpdateListening();
        }

        internal void SetEnabled(bool enabled)
        {
            if (Enabled == enabled || disposed) return;
            Enabled = enabled;
            if (!enabled) lastDirectFailure = null;
            UpdateListening();
            Changed?.Invoke();
        }

        internal void SetSuspended(bool value)
        {
            if (suspended == value || disposed) return;
            suspended = value;
            UpdateListening();
        }

        internal void SetBackgroundEnabled(bool enabled)
        {
            if (backgroundEnabled == enabled || disposed) return;
            backgroundEnabled = enabled;
            UpdateListening();
            Changed?.Invoke();
        }

        internal void SetToolActive(bool active)
        {
            if (toolActive == active || disposed) return;
            toolActive = active;
            UpdateListening();
            Changed?.Invoke();
        }

        private void UpdateListening()
        {
            if (!started || !IsSignedIn || !Enabled || suspended || (!CanWaitForFiles && !receivingFile))
            {
                listening?.Cancel();
                return;
            }
            if (listening != null) return;
            listening = CancellationTokenSource.CreateLinkedTokenSource(TransferLifetime);
            _ = ListenAsync(listening);
        }

        private async Task ListenAsync(CancellationTokenSource current)
        {
            try
            {
                using (var accepted = await WaitForAccountAsync(current.Token))
                {
                    var offer = await FileTransferProtocol.ReadOfferAsync(accepted, current.Token);
                    current.Token.ThrowIfCancellationRequested();
                    await PresentOfferAsync(accepted, offer, current.Token);
                }
            }
            catch (OperationCanceledException) when (current.IsCancellationRequested) { }
            catch (Exception error) when (!(error is OutOfMemoryException)) { Debug.WriteLine(error); }
            finally
            {
                receivingFile = false;
                listening = null;
                current.Dispose();
                UpdateListening();
            }
        }

        private Task PresentOfferAsync(IFileTransferConnection connection, IncomingTransfer offer, CancellationToken token)
        {
            receivingFile = true;
            UpdateDirectDiagnostic(null);
            return present(connection, offer, token);
        }

        private async Task<IFileTransferConnection> WaitForAccountAsync(CancellationToken token)
        {
            int delay = 5;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                string sessionId = cloud.Session?.SessionId;
                try
                {
                    return await FileTransferAccount.AcceptAsync(token, () =>
                    {
                        if (!token.IsCancellationRequested) SetAccountReady(true);
                    });
                }
                catch (FileTransferDirectTimeoutException error) when (!token.IsCancellationRequested)
                {
                    if (IsSignedIn && cloud.Session?.SessionId == sessionId)
                        UpdateDirectDiagnostic(error.Diagnostic);
                    delay = 5;
                    continue;
                }
                catch (TimeoutException) when (!token.IsCancellationRequested && AccountReady)
                {
                    delay = 5;
                    continue;
                }
                catch (Exception error) when (!token.IsCancellationRequested && !(error is OutOfMemoryException))
                { Debug.WriteLine(error); }
                finally { SetAccountReady(false); }
                await Task.Delay(TimeSpan.FromSeconds(delay), token);
                delay = Math.Min(delay * 2, 120);
            }
        }

        private void SetAccountReady(bool value)
        {
            if (AccountReady == value) return;
            AccountReady = value;
            Changed?.Invoke();
        }

        private void AccountChanged()
        {
            if (!dispatcher.CheckAccess())
            {
                if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(new Action(AccountChanged));
                return;
            }
            if (disposed) return;
            var session = TransferLifetime;
            if (observedSession == session) return;
            observedSession = session;
            lastDirectFailure = null;
            UpdateListening();
            Changed?.Invoke();
        }

        private void UpdateDirectDiagnostic(string diagnostic)
        {
            if (lastDirectFailure == diagnostic) return;
            lastDirectFailure = diagnostic;
            Changed?.Invoke();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (cloud != null) cloud.Changed -= AccountChanged;
            Changed = null;
            listening?.Cancel();
        }
    }
}
