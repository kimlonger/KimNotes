using KimNotes.utils;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace KimNotes
{
    internal static class FileTransferAccount
    {
        private const string Receivers = "/transfers/receivers";
        private const string RegistrationUnavailable = "同账号接收暂未启用，请使用取件码。";

        internal static async Task<IFileTransferConnection> AcceptAsync(CancellationToken token, Action onReady)
        {
            var cloud = RequireCloud();
            var login = cloud.Session;
            var operation = CancellationTokenSource.CreateLinkedTokenSource(cloud.AccountTransferLifetime(login), token);
            string receiverPath = null;
            try
            {
                var registration = await Request(cloud, login, HttpMethod.Post, Receivers, new { }, operation.Token);
                receiverPath = ReceiverPath(registration.Value<string>("id"));
                int expiresIn = registration.Value<int>("expiresIn");
                if (expiresIn <= 0 || expiresIn > 600)
                    throw new InvalidDataException("接收设备的有效期格式不正确。");

                onReady?.Invoke();
                string code;
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(operation.Token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(expiresIn));
                    try { code = await WaitForOfferAsync(cloud, login, receiverPath + "/offer", deadline.Token); }
                    catch (OperationCanceledException) when (!operation.IsCancellationRequested)
                    { throw new TimeoutException("接收等待已超时，请重新开启接收。"); }
                }
                return await AcceptDirectAsync(code, operation);
            }
            catch
            {
                operation.Dispose();
                throw;
            }
            finally
            {
                if (receiverPath != null) await CloseRegistrationAsync(cloud, login, receiverPath);
            }
        }

        private static async Task<string> WaitForOfferAsync(CloudSync cloud, CloudSession login, string path, CancellationToken token)
        {
            while (true)
            {
                var offer = await Request(cloud, login, HttpMethod.Get, path, null, token);
                if (offer["code"] != null)
                {
                    string code = offer.Value<string>("code");
                    byte[] decoded;
                    try { decoded = FileTransferP2p.DecodeCode(code); }
                    catch (ArgumentException error) { throw new InvalidDataException("同账号配对响应无效。", error); }
                    Array.Clear(decoded, 0, decoded.Length);
                    return code;
                }
                // A normally held request adds only a short gap; rapid empty responses must not spin.
                await Task.Delay(TimeSpan.FromSeconds(2), token);
            }
        }

        private static async Task<IFileTransferConnection> AcceptDirectAsync(string code, CancellationTokenSource operation)
        {
            var wire = await FileTransferP2p.AcceptAsync(code, operation.Token);
            try
            {
                var encrypted = await EncryptedFileTransfer.OpenAsync(wire, code, false, operation.Token);
                return new AccountConnection(encrypted, operation);
            }
            catch
            {
                wire.Dispose();
                throw;
            }
        }

        private static CloudSync RequireCloud()
        {
            var cloud = CloudSync.Current;
            if (cloud?.CanUseAccountTransfer != true)
                throw new InvalidOperationException("请在两台电脑登录同一个小羊账号后重试。");
            return cloud;
        }

        private static async Task<JObject> Request(CloudSync cloud, CloudSession login, HttpMethod method, string path,
            object body, CancellationToken token)
        {
            try { return await cloud.AccountTransferRequest(method, path, login, body, token); }
            catch (CloudApiException error) when ((error.Status == 404 || error.Status == 405 || error.Status == 501) && path == Receivers)
            { throw new IOException(RegistrationUnavailable, error); }
            catch (CloudApiException error) when (error.Status == 404 || error.Status == 410)
            { throw new IOException("接收设备已离开，请重新查找。", error); }
            catch (HttpRequestException error)
            { throw new IOException("暂时无法连接跨网配对服务，请检查网络。", error); }
        }

        private static async Task CloseRegistrationAsync(CloudSync cloud, CloudSession login, string path)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            {
                try { await cloud.AccountTransferRequest(HttpMethod.Delete, path, login, null, timeout.Token); }
                catch (Exception error) when (error is OperationCanceledException || error is HttpRequestException
                    || error is CloudApiException || error is InvalidOperationException || error is IOException
                    || error is Newtonsoft.Json.JsonException) { }
            }
        }

        private static string ReceiverPath(string id)
        {
            if (!ValidReceiverId(id)) throw new InvalidDataException("接收设备标识格式不正确。");
            return Receivers + "/" + id;
        }

        private static bool ValidReceiverId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 64) return false;
            foreach (char character in id)
                if (!(character >= 'a' && character <= 'z' || character >= 'A' && character <= 'Z'
                    || character >= '0' && character <= '9' || character == '-' || character == '_')) return false;
            return true;
        }

        private sealed class AccountConnection : IFileTransferConnection, IFileTransferOptions
        {
            private readonly IFileTransferConnection inner;
            private readonly IFileTransferOptions options;
            private readonly CancellationTokenSource lifetime;
            private readonly CancellationToken operationToken;
            private int disposed;

            internal AccountConnection(IFileTransferConnection inner, CancellationTokenSource lifetime)
            {
                this.inner = inner;
                options = inner as IFileTransferOptions;
                this.lifetime = lifetime;
                operationToken = lifetime.Token;
            }

            public bool FastMode => options?.FastMode == true;
            public int ChunkBytes => options?.ChunkBytes ?? 32 * 1024;
            public int BatchBytes => options?.BatchBytes ?? 1024 * 1024;
            public int CreditBatches => options?.CreditBatches ?? 1;

            public async Task<byte[]> ReadAsync(CancellationToken token)
            {
                using (var combined = CancellationTokenSource.CreateLinkedTokenSource(operationToken, token))
                    return await inner.ReadAsync(combined.Token).ConfigureAwait(false);
            }

            public async Task WriteAsync(byte[] data, CancellationToken token)
            {
                using (var combined = CancellationTokenSource.CreateLinkedTokenSource(operationToken, token))
                    await inner.WriteAsync(data, combined.Token).ConfigureAwait(false);
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref disposed, 1) != 0) return;
                inner.Dispose();
                lifetime.Dispose();
            }
        }
    }
}
