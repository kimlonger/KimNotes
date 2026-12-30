using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;

namespace KimNotes.utils
{
    internal interface ICloudNote
    {
        string FilePath { get; }
        bool IsImeComposing { get; }
        bool SaveCurrentNoteSafe();
        void Close();
        void DiscardAndClose();
        void ReloadCloud();
    }

    internal sealed partial class CloudSync : IDisposable
    {
        private const string PrivacyPausedStatus = "无痕模式，已暂停同步";
        internal static CloudSync Current { get; private set; }
        internal CloudSession Session { get; private set; }
        internal byte[] AvatarImage { get; private set; }
        internal string Status { get; private set; } = "未登录";
        internal bool NeedsLogin { get; private set; }
        internal bool Busy { get; private set; }
        internal bool IsCloudOperationActive => gate.CurrentCount == 0 || authGate.CurrentCount == 0;
        internal DateTime? LastSyncUtc { get; private set; }
        internal event Action Changed;
        internal event Action NoteProgress;
        private CloudState state;
        private readonly CloudApi api;
        private readonly Func<IEnumerable<ICloudNote>> openNotes;
        // Only accessed under the sync gate. Never push stale disk content from
        // an editor that couldn't flush, even if input finishes during the pull.
        private readonly HashSet<string> heldPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly bool automaticSync;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim authGate = new SemaphoreSlim(1, 1);
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private CancellationTokenSource running;
        private CancellationTokenSource accountLifetime = new CancellationTokenSource();
        internal CancellationToken AccountLifetimeToken => accountLifetime.Token;
        private readonly SyncSchedule schedule=new SyncSchedule();
        private bool disposed;
        private DateTime legacyUpgradeRetryUtc;
        private int authAttempt;
        private Exception lastAuthFailure;
        private string activeFile;
        private bool retryTodos;
        private string todoStatus;
        private Guid? avatarVersion;
        private CancellationTokenSource avatarDownload;
        // Retry cached export failures from the earlier RTF validator once after upgrade.
        private static string FailureStamp(string stamp) => "rtf2:" + stamp;

        internal string NoteStatus(string name, string stamp = null)
        {
            name=Path.GetFileName(name);
            if(Session==null)return CloudStore.IsRecoveredLocal(name) ? "仅本地" : null;
            if(!CloudStore.BelongsTo(name,Session.UserId))return null;
            if(NeedsLogin)return "需重新登录";
            if(state==null || !state.Notes.TryGetValue(name,out var record))return "待同步";
            if(activeFile==name)return "同步中";
            stamp ??= CloudStore.QuickStamp(PathOf(name));
            if(record.LastError!=null && record.ErrorStamp==FailureStamp(stamp))return "同步失败";
            if(record.LocalOnlyEmpty && record.LocalStamp==stamp)return "仅本地";
            return record.Revision>0 && record.Pending==null && !record.DeleteRequested && record.LocalStamp==stamp ? "已同步" : "待同步";
        }
        internal string NoteError(string name, string stamp = null)
        {
            name=Path.GetFileName(name);
            return NoteStatus(name, stamp)=="同步失败" && state.Notes.TryGetValue(name,out var record) ? record.LastError : null;
        }
        internal string NoteSourceDevice(string name)
        {
            name = Path.GetFileName(name);
            if (Session == null || !CloudStore.BelongsTo(name, Session.UserId) ||
                state == null || !state.Notes.TryGetValue(name, out var record) || record.Revision <= 0) return null;
            return record.SourceDevice;
        }
        internal DateTime? NoteCreatedAtUtc(string name, DateTime? localCreatedAtUtc = null)
        {
            name = Path.GetFileName(name);
            if (Session == null || !CloudStore.BelongsTo(name, Session.UserId) ||
                state == null || !state.Notes.TryGetValue(name, out var record) || record.Revision <= 0 || record.Deleted)
                return localCreatedAtUtc;
            return record.ContentCreatedAtUtc ?? localCreatedAtUtc ?? record.ServiceCreatedAtUtc;
        }

        private CloudRecord HistoryRecord(string name)
        {
            if (disposed || Storage.Incognito || Session == null || NeedsLogin)
                throw new InvalidOperationException("请登录后查看已同步便签的历史版本。");
            if (state == null || !CloudStore.BelongsTo(name, Session.UserId) ||
                !state.Notes.TryGetValue(name, out var record) || record.Revision <= 0 || record.Deleted ||
                record.DeleteRequested || !Guid.TryParse(record.RemoteId, out _))
                throw new InvalidOperationException("这张便签同步后可查看历史版本。");
            return record;
        }

        private async Task<T> ReadDuringAccountSession<T>(CancellationToken cancel, Func<CancellationToken, Task<T>> read)
        {
            var session = accountLifetime.Token;
            using (var request = CancellationTokenSource.CreateLinkedTokenSource(cancel, session))
            {
                try
                {
                    var result = await read(request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    return result;
                }
                catch (OperationCanceledException) when (session.IsCancellationRequested && !cancel.IsCancellationRequested)
                {
                    throw new InvalidOperationException("便签或账号已变更，请重新打开历史。");
                }
            }
        }

        internal async Task<JArray> ReadNoteVersions(string name, long? before, CancellationToken cancel)
        {
            var account = state;
            var record = HistoryRecord(name);
            string id = record.RemoteId;
            string query = before.HasValue ? "?before=" + before.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
            JObject result;
            try { result = await ReadDuringAccountSession(cancel, token => api.Json("/notes/" + id + "/versions" + query, token: Session.Token, cancel: token)); }
            catch (CloudApiException error) when (error.Status == 404 && error.Code == "not_found")
            {
                result = new JObject { ["versions"] = new JArray() };
            }
            if (state != account || HistoryRecord(name).RemoteId != id)
                throw new InvalidOperationException("便签或账号已变更，请重新打开历史。");
            var versions = result["versions"] as JArray;
            if (versions == null || versions.Any(value => value.Value<string>("id") != id ||
                value.Value<long>("revision") <= 0 || (before.HasValue && value.Value<long>("revision") >= before.Value) ||
                !(value["document"] is JObject)))
                throw new InvalidDataException("云端历史版本数据无效。");
            return versions;
        }

        internal async Task<string> PreviewNoteVersion(string name, JObject version, CancellationToken cancel)
        {
            var account = state;
            string id = version.Value<string>("id");
            if (HistoryRecord(name).RemoteId != id) throw new InvalidOperationException("请重新打开这张便签的历史。");
            var preview = await ReadDuringAccountSession(cancel, token =>
                CloudDocuments.Import((JObject)version["document"], api, Session.Token, token));
            if (state != account || HistoryRecord(name).RemoteId != id)
                throw new InvalidOperationException("便签或账号已变更，请重新打开历史。");
            return preview;
        }

        internal async Task<bool> RestoreNoteVersion(string name, string id, long revision, long fromRevision,
            string operationId, CancellationToken cancel)
        {
            var account = state;
            await gate.WaitAsync(cancel);
            try
            {
                var record = HistoryRecord(name);
                if (state != account || record.RemoteId != id)
                    throw new InvalidOperationException("便签或账号已变更，请重新打开历史。");
                if (record.Revision > revision) return false;
                string path = PathOf(name);
                if (!File.Exists(path) || !await CanInstall(path, record, cancel))
                    throw new InvalidOperationException("这张便签有未同步的本机修改，请先同步再恢复。");
                CheckSyncAllowed(cancel);
                var operation = new JObject { ["operationId"] = operationId, ["noteId"] = id,
                    ["baseRevision"] = revision, ["fromRevision"] = fromRevision, ["action"] = "restore_version" };
                var response = await api.Json("/sync/push", new JObject { ["operations"] = new JArray(operation) },
                    Session.Token, cancel: cancel);
                CheckSyncAllowed(cancel);
                var result = (JObject)response["results"]?[0] ?? throw new IOException("恢复响应无效，请重试。");
                var remote = result["note"] as JObject;
                if (remote == null || remote.Value<string>("id") != id)
                    throw new IOException("恢复响应无效，请重试。");
                // Receiving the new revision follows the normal deferred install path if
                // the user starts editing locally while the restore request is in flight.
                await Receive(remote, cancel);
                return result.Value<string>("status") == "applied";
            }
            finally { gate.Release(); }
        }

        private static readonly string[] IsoTimestampFormats =
        {
            "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
            "yyyy-MM-dd'T'HH:mm:ssK"
        };

        private static DateTime? ReadCreationTime(JToken value)
        {
            if (value is JValue date && date.Type == JTokenType.Date)
            {
                if (date.Value is DateTime time) return time.ToUniversalTime();
                if (date.Value is DateTimeOffset offset) return offset.UtcDateTime;
            }
            if (value?.Type == JTokenType.String &&
                DateTimeOffset.TryParseExact(value.Value<string>(), IsoTimestampFormats,
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
                return parsed.UtcDateTime;
            return null;
        }

        private static DateTime? ReadRemoteModifiedTime(JObject remote, JObject document)
        {
            var candidate = ReadCreationTime(document?["contentUpdatedAt"])
                ?? ReadCreationTime(remote?["updatedAt"])
                ?? ReadCreationTime(remote?["contentCreatedAt"])
                ?? ReadCreationTime(remote?["createdAt"]);
            if (!candidate.HasValue) return null;
            var utc = candidate.Value;
            if (utc < new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc) || utc > DateTime.UtcNow.AddDays(1))
                return null;
            return utc;
        }

        private static void ApplyRemoteModifiedTime(string path, JObject remote, JObject document)
        {
            var modifiedUtc = ReadRemoteModifiedTime(remote, document);
            if (!modifiedUtc.HasValue) return;
            try { File.SetLastWriteTimeUtc(path, modifiedUtc.Value); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Could not restore synced note modified time: " + error.Message);
            }
        }

        private static bool CaptureCreationTimes(CloudRecord record, JObject remote)
        {
            var content = ReadCreationTime(remote["contentCreatedAt"]) ?? record.ContentCreatedAtUtc;
            var service = ReadCreationTime(remote["createdAt"]) ?? record.ServiceCreatedAtUtc;
            bool changed = content != record.ContentCreatedAtUtc || service != record.ServiceCreatedAtUtc;
            record.ContentCreatedAtUtc = content;
            record.ServiceCreatedAtUtc = service;
            return changed;
        }

        private static void CacheCreationTime(string path, CloudRecord record, bool conflictCopy = false)
        {
            if (Storage.Incognito || record.Deleted || !File.Exists(path) ||
                (!record.ContentCreatedAtUtc.HasValue && !record.ServiceCreatedAtUtc.HasValue)) return;
            try
            {
                var metadata = Storage.MetadataForUpdate(path);
                var createdAt = record.ContentCreatedAtUtc;
                if (conflictCopy) createdAt = createdAt ?? record.ServiceCreatedAtUtc;
                createdAt = createdAt ?? Storage.NoteCreatedAtUtc(path, metadata) ?? record.ServiceCreatedAtUtc;
                if (metadata.CreatedAtUtc == createdAt) return;
                metadata.CreatedAtUtc = createdAt;
                Storage.WriteText(path + ".meta.json", Newtonsoft.Json.JsonConvert.SerializeObject(metadata));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Could not cache note creation time: " + error.Message);
            }
        }

        private static bool CaptureSourceDevice(CloudRecord record, JObject remote)
        {
            if (record.SourceDevice != null || !(remote["sourceDevice"] is JObject source)) return false;
            string kind = source["kind"]?.Type == JTokenType.String ? (string)source["kind"] : null;
            if (kind == "web") record.SourceDevice = "网页端";
            if (kind == "desktop")
            {
                string name = source["name"]?.Type == JTokenType.String ? (string)source["name"] : "";
                name = new string(name.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)
                    .Take(120).ToArray()).Trim();
                if (name.Length != 0) record.SourceDevice = name;
            }
            return record.SourceDevice != null;
        }
        internal CloudSync(CloudApi api = null, bool start = true, Func<IEnumerable<ICloudNote>> openNotes = null)
        {
            this.api = api ?? new CloudApi(); Current = this;
            this.openNotes = openNotes ?? DefaultOpenNotes;
            automaticSync = start;
            this.api.AccessToken = cancel => EnsureAccess(null, cancel);
            this.api.RenewAccessToken = (rejected, cancel) => EnsureAccess(rejected, cancel);
            RestoreSavedSession();
            TodoStore.LocalChanged += TodoChanged;
            timer.Tick += async (s, e) =>
            {
                try
                {
                    if (schedule.WaitingForInput && !Busy && !this.openNotes().Any(note => note.IsImeComposing))
                        schedule.ResumeInput();
                    var now = DateTime.UtcNow;
                    if (schedule.IsDue(now)) await RunSync(schedule.UploadDue(now), false);
                }
                catch (Exception error) { Program.LogError(error); }
            };
            UpdateTimer();
        }
        private void Update(string status) { Status = status; if (!disposed) Changed?.Invoke(); }
        private void RestoreSavedSession()
        {
            try { Session = CloudStore.ReadSession(); }
            catch (Exception error)
            {
                Session = null;
                CloudStore.UserId = null;
                state = null;
                NeedsLogin = true;
                Status = "无法读取账号凭据。本机便签已保留，请登录原账号。";
                Program.LogError(error);
                return;
            }
            CloudStore.UserId = Session?.UserId;
            try
            {
                state = Session == null ? null : CloudStore.ReadState(Session.UserId);
                NeedsLogin = Session?.ReauthenticationRequired == true;
                Status = Storage.Incognito ? PrivacyPausedStatus : Session == null ? "未登录" :
                    NeedsLogin ? "登录已失效，本机内容已保留，请重新登录" : "已登录，等待连接云端";
            }
            catch (Exception error) { Status = error.Message; NeedsLogin = true; }
        }
        private static bool InvalidCredential(CloudApiException error) =>
            error.Code == "session_revoked" || error.Code == "refresh_expired" || error.Code == "refresh_revoked"
            || error.Code == "refresh_reused" || error.Code == "account_disabled" || error.Code == "invalid_credentials"
            || error.Code == "session_expired" || error.Code == "legacy_expired";

        private static void CheckSyncAllowed(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (Storage.Incognito) throw new OperationCanceledException(PrivacyPausedStatus);
        }

        internal bool CanUseAccountTransfer => TransferLoginAvailable(Session);
        internal bool CanUseWorkSummary => TransferLoginAvailable(Session);

        internal async Task<JObject> WorkSummaryRequest(HttpMethod method, string path, object body, CancellationToken cancel)
        {
            var expected = Session;
            if (!TransferLoginAvailable(expected))
                throw new InvalidOperationException("请先登录小羊账号后再生成工作总结。");
            using (var scope = CancellationTokenSource.CreateLinkedTokenSource(cancel, AccountLifetimeToken))
            {
                string token = await EnsureAccess(null, scope.Token);
                if (!TransferLoginAvailable(Session) || Session?.UserId != expected.UserId)
                    throw new InvalidOperationException("当前账号状态已变化，请重试。");
                try { return await api.SummaryJson(method, path, body, token, scope.Token); }
                catch (CloudApiException error) when (error.Status == 401 && error.Code == "access_expired")
                {
                    token = await EnsureAccess(token, scope.Token);
                    if (!TransferLoginAvailable(Session) || Session?.UserId != expected.UserId)
                        throw new InvalidOperationException("当前账号状态已变化，请重试。");
                    return await api.SummaryJson(method, path, body, token, scope.Token);
                }
            }
        }

        internal async Task<string> IssueBrowserProfileCode(string challenge, CancellationToken cancel)
        {
            using (var scope = CancellationTokenSource.CreateLinkedTokenSource(cancel, AccountLifetimeToken))
            {
                CheckSyncAllowed(scope.Token);
                var response = await api.Json("/auth/browser-handoff", new { challenge }, cancel: scope.Token);
                CheckSyncAllowed(scope.Token);
                return response.Value<string>("code");
            }
        }

        private bool TransferLoginAvailable(CloudSession login) => Current == this && !disposed && api.IsConfigured && !Storage.Incognito && !NeedsLogin
            && login?.ProtocolVersion == 2 && !login.ReauthenticationRequired && Guid.TryParse(login.SessionId, out _);

        internal CancellationToken AccountTransferLifetime(CloudSession expected)
        {
            var current = Session;
            if (!TransferLoginAvailable(current) || expected == null || expected.UserId != current.UserId || expected.SessionId != current.SessionId)
                throw new InvalidOperationException("请在两台电脑登录同一个小羊账号后重试。");
            return accountLifetime.Token;
        }

        internal async Task<JObject> AccountTransferRequest(HttpMethod method, string path, CloudSession expected,
            object body, CancellationToken cancel)
        {
            AccountTransferLifetime(expected);
            string token = await EnsureAccess(null, cancel);
            AccountTransferLifetime(expected);
            JObject response;
            try { response = await api.TransferJson(method, path, body, token, cancel); }
            catch (CloudApiException error) when (error.Status == 401 && error.Code == "access_expired")
            {
                AccountTransferLifetime(expected);
                token = await EnsureAccess(token, cancel);
                AccountTransferLifetime(expected);
                response = await api.TransferJson(method, path, body, token, cancel);
            }
            AccountTransferLifetime(expected);
            return response;
        }

        private void ResetAccountLifetime()
        {
            var previous = accountLifetime;
            accountLifetime = new CancellationTokenSource();
            previous.Cancel();
            previous.Dispose();
        }

        private void RequireLogin()
        {
            if (Session == null || NeedsLogin || Session.ReauthenticationRequired) return;
            var identity = Session.Copy();
            identity.Token = identity.RefreshToken = identity.PendingRefreshToken = null;
            identity.PendingRefreshRequestId = identity.PendingUpgradeRequestId = null;
            identity.ReauthenticationRequired = true;
            // Even if disk is temporarily unavailable, stop all authenticated networking.
            Session = identity; NeedsLogin = true;
            ResetAccountLifetime();
            ClearAvatar();
            try { CloudStore.SaveSession(identity); }
            catch (Exception error)
            {
                Program.LogError(error);
                Update("登录已失效，登录状态未能写入，请重新登录");
                return;
            }
            Update("登录已失效，本机内容已保留，请重新登录");
        }

        private async Task<string> EnsureAccess(string rejectedToken, CancellationToken cancel)
        {
            api.EnsureConfigured();
            int observedAttempt = Volatile.Read(ref authAttempt);
            await authGate.WaitAsync(cancel);
            bool attempted = false;
            try {
                CheckSyncAllowed(cancel);
                var current = Session;
                if (disposed) throw new OperationCanceledException();
                if (current == null || NeedsLogin || current.ReauthenticationRequired)
                    throw new CloudApiException(401, "请重新登录，本机内容已保留。", "session_revoked");
                bool refresh = !string.IsNullOrEmpty(current.RefreshToken);
                bool pending = !string.IsNullOrEmpty(current.PendingRefreshRequestId);
                // A concurrent request may already have rotated the rejected access token.
                if (refresh && !pending && current.Token?.Length == 43 && current.ExpiresUtc > DateTime.UtcNow.AddSeconds(45)
                    && (rejectedToken == null || rejectedToken != current.Token)) return current.Token;
                if (!refresh && current.ExpiresUtc <= DateTime.UtcNow) {
                    throw new CloudApiException(401, "原有登录已过期，请重新登录。", "legacy_expired");
                }
                if (refresh && !pending && current.RefreshExpiresUtc <= DateTime.UtcNow) {
                    throw new CloudApiException(401, "长期未连接云端，请重新登录。", "refresh_expired");
                }
                if (!refresh && legacyUpgradeRetryUtc > DateTime.UtcNow && rejectedToken == null) return current.Token;
                // Requests already waiting for one failed renewal share its result as well.
                // A later scheduled/manual sync can retry the durable pending request.
                if (observedAttempt != authAttempt && lastAuthFailure != null)
                    ExceptionDispatchInfo.Capture(lastAuthFailure).Throw();
                attempted = true; lastAuthFailure = null;
                var requested = current.Copy();
                JObject response;
                if (refresh) {
                    if (!pending) {
                        requested.PendingRefreshRequestId = Guid.NewGuid().ToString();
                        requested.PendingRefreshToken = requested.RefreshToken;
                        CloudStore.SaveSession(requested); Session = requested;
                    }
                    Session = requested;
                    response = await api.Json("/auth/desktop/refresh", new {
                        refreshToken = requested.PendingRefreshToken, requestId = requested.PendingRefreshRequestId
                    }, cancel: cancel);
                } else {
                    if (string.IsNullOrEmpty(requested.PendingUpgradeRequestId)) {
                        requested.PendingUpgradeRequestId = Guid.NewGuid().ToString();
                        requested.DeviceId = requested.DeviceId ?? Guid.NewGuid().ToString();
                        CloudStore.SaveSession(requested); Session = requested;
                    }
                    Session = requested;
                    try {
                        response = await api.Json("/auth/desktop/upgrade", new {
                            requestId = requested.PendingUpgradeRequestId, deviceName = Environment.MachineName, deviceId = requested.DeviceId
                        }, requested.Token, cancel: cancel);
                    } catch (CloudApiException error) when (error.Status == 404) {
                        // During a rolling server deployment a valid legacy identity remains usable.
                        CheckSyncAllowed(cancel);
                        legacyUpgradeRetryUtc = DateTime.UtcNow.AddMinutes(5);
                        if (rejectedToken != null) throw;
                        return requested.Token;
                    }
                }
                CheckSyncAllowed(cancel);
                var renewed = CloudSession.FromResponse(response, requested.DeviceId);
                if (renewed.UserId != requested.UserId || refresh && renewed.SessionId != requested.SessionId) {
                    RequireLogin();
                    throw new InvalidDataException("续期账号校验不一致，已停止同步。");
                }
                if (disposed || !ReferenceEquals(Session, requested)) throw new OperationCanceledException();
                // Persist the replacement refresh token before using either replacement credential.
                CloudStore.SaveSession(renewed); Session = renewed;
                return renewed.Token;
            } catch (CloudApiException error) {
                if (attempted) lastAuthFailure = error;
                if (InvalidCredential(error) && !cancel.IsCancellationRequested && !Storage.Incognito) RequireLogin();
                throw;
            } catch (Exception error) {
                if (attempted && !(error is OperationCanceledException)) lastAuthFailure = error;
                throw;
            } finally {
                if (attempted) Interlocked.Increment(ref authAttempt);
                authGate.Release();
            }
        }
        private string DirectoryPath => state?.LocalDirectory ?? CloudStore.CurrentNotesDirectory;

        // Hold the same gate as upload, download, sign-in and restore throughout a settings transaction.
        internal bool TryBeginDirectoryChange() => gate.Wait(0);
        internal void EndDirectoryChange() => gate.Release();

        internal Action SwitchNoteDirectory(CloudState selected)
        {
            var previous = state;
            var lastSync = LastSyncUtc;
            string previousStatus = Status;
            bool neededLogin = NeedsLogin;
            state = selected;
            CloudStore.ClearHashCache();
            if (Session != null) NeedsLogin = Session.ReauthenticationRequired;
            Status = Storage.Incognito ? PrivacyPausedStatus : Session == null ? previousStatus :
                NeedsLogin ? "请重新登录" : "已登录，等待同步";
            LastSyncUtc = null;
            schedule.Reset();
            return () =>
            {
                state = previous;
                CloudStore.ClearHashCache();
                LastSyncUtc = lastSync;
                Status = previousStatus;
                NeedsLogin = neededLogin;
                schedule.Reset();
            };
        }
        private string PathOf(string name)
        {
            if (name != Path.GetFileName(name) || !name.EndsWith(".rtf", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("同步索引中的文件名无效。");
            return Path.Combine(DirectoryPath, name);
        }
        private void Persist() => CloudStore.SaveState(Session.UserId, state);
        internal string DisplayTitle(string filename, string title) =>
            state != null && state.Notes.TryGetValue(filename, out var record) && record.ConflictOf != null ? title + "（冲突副本）" : title;
        internal void Saved(string path=null)
        {
            CloudStore.InvalidateHash(path);
            if (Session == null || Storage.Incognito || NeedsLogin) return;
            schedule.Saved(DateTime.UtcNow);
            if(!Busy)Update("本机已保存，等待同步");
            else if(!disposed)Changed?.Invoke();
        }
        private void TodoChanged() => Saved();

        internal void ApplyPrivacyMode()
        {
            if (disposed) return;
            ResetAccountLifetime();
            ClearAvatar();
            if (Storage.Incognito)
            {
                UpdateTimer();
                running?.Cancel();
                Update(PrivacyPausedStatus);
            }
            else
            {
                schedule.Reset();
                if (Session == null)
                {
                    RestoreSavedSession();
                    Changed?.Invoke();
                }
                else Update(NeedsLogin ? "请重新登录" : "已登录，等待同步");
                UpdateTimer();
            }
        }

        private void UpdateTimer()
        {
            if (automaticSync && api.IsConfigured && !Storage.Incognito) timer.Start();
            else timer.Stop();
        }

        internal static bool FlushOpen()
        {
            foreach (var form in OpenNotes()) if (!form.SaveCurrentNoteSafe()) return false;
            return true;
        }

        private static ICloudNote[] OpenNotes() => (Current?.openNotes() ?? DefaultOpenNotes()).ToArray();

        private static IEnumerable<ICloudNote> OpenNotesAt(string fullPath) =>
            OpenNotes().Where(note => string.Equals(note.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));

        private bool FlushTarget(string path) => !heldPaths.Contains(path) &&
            OpenNotesAt(path).All(note => !note.IsImeComposing && note.SaveCurrentNoteSafe());

        private static IEnumerable<ICloudNote> DefaultOpenNotes()
        {
            return Enumerable.Empty<ICloudNote>();
        }

        internal async Task<bool> SignIn(CloudSession session, CancellationToken cancel = default, bool waitForSync = true,
            Func<CloudSession, AccountStorageLocations, AccountStorageLocations> confirmLocations = null)
        {
            cancel.ThrowIfCancellationRequested();
            if (Storage.Incognito) throw new InvalidOperationException("无痕模式下不启用账号同步。");
            var requestedDuring = accountLifetime.Token;
            var locations = AccountStorageLocations.Current;
            AccountStorageLocations approved = null;
            if (CloudStore.RequiresNotesDirectoryConfirmation(session.UserId, Session?.UserId, locations.Notes))
            {
                approved = confirmLocations?.Invoke(session, locations);
                if (approved == null) return false;
                locations = approved;
            }
            running?.Cancel();
            await gate.WaitAsync(cancel);
            try
            {
                await authGate.WaitAsync(cancel);
                try
                {
                    cancel.ThrowIfCancellationRequested();
                    requestedDuring.ThrowIfCancellationRequested();
                    if (Storage.Incognito) throw new InvalidOperationException("无痕模式下不启用账号同步。");
                    if (!FlushOpen()) throw new IOException("便签尚未保存，请先处理保存失败提示。");
                    // The folder chooser and sign-in can yield to other windows. Tie the
                    // approval to the directory that would actually become active.
                    if (!locations.Matches(AccountStorageLocations.Current) ||
                        (approved == null && CloudStore.RequiresNotesDirectoryConfirmation(session.UserId, Session?.UserId, locations.Notes)))
                        return false;
                    var loaded = CloudStore.ReadState(session.UserId);
                    cancel.ThrowIfCancellationRequested();
                    CloudStore.SaveSession(session);
                    if (Session?.UserId != session.UserId) LastSyncUtc = null;
                    Session = session; state = loaded; CloudStore.UserId = session.UserId; NeedsLogin = false;
                    ResetAccountLifetime();
                    ClearAvatar();
                    retryTodos = false; todoStatus = null;
                    legacyUpgradeRetryUtc = DateTime.MinValue;
                    lastAuthFailure = null;
                    TodoStore.AccountChanged();
                    CloseOtherAccountNotes(); Storage.NotifyNotesChanged(); schedule.Reset(); Update("已登录，等待同步");
                }
                finally { authGate.Release(); }
            }
            finally { gate.Release(); }
            if (waitForSync) await RunSync(true, false);
            return true;
        }
        private static void CloseOtherAccountNotes()
        {
            foreach (var form in OpenNotes())
                if (form.FilePath != null && !CloudStore.CanShow(form.FilePath)) form.Close();
        }
        internal async Task SignOut()
        {
            var requestedDuring = accountLifetime.Token;
            running?.Cancel(); await gate.WaitAsync();
            await authGate.WaitAsync();
            try {
                requestedDuring.ThrowIfCancellationRequested();
                if (!FlushOpen()) throw new IOException("便签尚未保存，暂不能退出账号。");
                var old = Session;
                if (old != null) CloudStore.RememberSignedOutNotesAccount(old.UserId);
                CloudStore.ClearSession(); Session = null; state = null; CloudStore.UserId = null; NeedsLogin = false;
                LastSyncUtc = null;
                ResetAccountLifetime();
                ClearAvatar();
                retryTodos = false; todoStatus = null;
                schedule.Reset();
                TodoStore.AccountChanged();
                CloseOtherAccountNotes(); Storage.NotifyNotesChanged(); Update("已退出，本地副本仍保留在原目录");
                if (old != null) {
                    using (var revoke = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
                        try {
                            if (old.RefreshToken?.Length == 43)
                                await api.Json("/auth/desktop/logout", new { refreshToken = old.PendingRefreshToken ?? old.RefreshToken }, cancel: revoke.Token);
                            else if (old.Token?.Length == 43) await api.Json("/auth/logout", new { }, old.Token, cancel: revoke.Token);
                        } catch (Exception) { Update("已在本机退出；网络未连接，云端设备可在官网撤销"); }
                }
            } finally { authGate.Release(); gate.Release(); }
        }
        internal void Deleted(string path) => RequestDeletion(path, removeFile: false);

        internal void DeleteFile(string path) => RequestDeletion(path, removeFile: true);

        private void RequestDeletion(string path, bool removeFile)
        {
            if (Storage.Incognito || Session == null || state == null || !CloudStore.BelongsTo(path, Session.UserId) ||
                !state.Notes.TryGetValue(Path.GetFileName(path), out var record))
            {
                if (removeFile) File.Delete(path);
                return;
            }
            bool previous = record.DeleteRequested;
            record.DeleteRequested = true;
            try { Persist(); }
            catch { record.DeleteRequested = previous; throw; }
            if (removeFile)
            {
                try { File.Delete(path); }
                catch
                {
                    record.DeleteRequested = previous;
                    Persist();
                    throw;
                }
            }
            schedule.Saved(DateTime.UtcNow);
            // A UI listener cannot roll back the committed deletion.
            try { Update(NeedsLogin ? "本机删除已保存，重新登录后继续同步" : "删除操作等待同步"); }
            catch (Exception error) { Program.LogError(error); }
        }
        internal Task SyncNow(bool retryFailures=false) => Synchronize(true, retryFailures, true);
        private Task RunSync(bool upload,bool retryFailures) => Synchronize(upload, retryFailures, false);

        internal async Task SyncBeforeExit(CancellationToken cancel)
        {
            if (disposed || Session == null || NeedsLogin || Storage.Incognito) return;
            try
            {
                await gate.WaitAsync(cancel);
                gate.Release();
                if (schedule.HasPendingUpload)
                    await Synchronize(true, false, true, cancel);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }

        private async Task Synchronize(bool upload, bool retryFailures, bool bypassUploadInterval,
            CancellationToken cancellation = default)
        {
            if (disposed || Busy || Session == null || Storage.Incognito || NeedsLogin) return;
            if (!api.IsConfigured) { Update(DesktopEndpoints.MissingMessage); return; }
            if (!await gate.WaitAsync(0, cancellation)) return;
            TimeSpan? retryDelay = null;
            try {
                Busy = true;
                running = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                var cancel = running.Token;
                bool saveFailed = false;
                schedule.WaitingForInput = false;
                foreach (var form in OpenNotes())
                {
                    if (form.IsImeComposing) schedule.WaitingForInput = true;
                    else if (form.SaveCurrentNoteSafe()) continue;
                    else saveFailed = true;
                    if (!string.IsNullOrEmpty(form.FilePath)) heldPaths.Add(form.FilePath);
                }
                schedule.Begin(upload);
                if (saveFailed) schedule.Saved(DateTime.UtcNow);
                Update("正在同步…");
                // Verify identity before adopting any local files into this account.
                var me = await api.Json("/auth/me", token: Session.Token, cancel: cancel);
                CheckSyncAllowed(cancel);
                var user = me["user"];
                if (user?.Value<string>("id") != Session.UserId) throw new IOException("账号校验不一致，已停止同步。");
                string nickname = user.Value<string>("nickname"), avatar = user.Value<string>("avatarId");
                if (Session.Nickname != nickname || Session.AvatarId != avatar)
                {
                    Session.Nickname = nickname;
                    Session.AvatarId = avatar;
                    try { CloudStore.SaveSession(Session); }
                    catch (Exception error) { Program.LogError(error); }
                    Changed?.Invoke();
                }
                RefreshAvatar(user["avatarUrl"]);
                await SyncTodos(upload, cancel);
                if (!Directory.Exists(DirectoryPath)) Directory.CreateDirectory(DirectoryPath);
                bool checkedPictures = false;
                var (pulledBeforeUpload, scanned) = await DiscoverDirectoryNotes(cancel);
                await Bootstrap(cancel);
                if (pulledBeforeUpload) await PullChanges(cancel);
                bool waitingForServerSupport = false;
                var slice = System.Diagnostics.Stopwatch.StartNew();
                foreach (var item in state.Notes.ToArray()) {
                    if (slice.ElapsedMilliseconds >= 10)
                    {
                        await Task.Delay(1, cancel);
                        slice.Restart();
                    }
                    CheckSyncAllowed(cancel);
                    if (!state.Notes.TryGetValue(item.Key, out var active) || active != item.Value ||
                        !CloudStore.BelongsTo(item.Key, Session.UserId)) continue;
                    var record = item.Value; var path = PathOf(item.Key);
                    if (heldPaths.Contains(path)) continue;
                    // The local delete may have been interrupted after its intent reached disk.
                    // A still-present file cancels an unsent deletion; an in-flight request must be replayed.
                    if (record.DeleteRequested && record.Pending?.Value<string>("action") != "delete" && File.Exists(path))
                    {
                        record.DeleteRequested = false;
                        Persist();
                    }
                    int? theme = null;
                    if (scanned.TryGetValue(item.Key, out var scan)) theme = scan.CurrentTheme(path, record);
                    string stamp = CloudStore.QuickStamp(path, theme);
                    if(!retryFailures && record.RetryableError==false && record.LastError!=null && record.ErrorStamp==FailureStamp(stamp) && !record.DeleteRequested)continue;
                    try {
                    if (record.CheckExistingHead && record.Revision == 0 && record.Pending == null &&
                        !record.DeleteRequested && !state.IncludesPastDeletions)
                    {
                        // Older bootstrap responses only included live notes. Verify an adopted
                        // file against this account before creating a copy of a deleted note.
                        var head = await ReadCurrentHead(record.RemoteId, cancel);
                        if (head != null) await Receive(head, cancel);
                        record.CheckExistingHead = false;
                        Persist();
                        stamp = CloudStore.QuickStamp(path);
                    }
                    if (!record.Deleted && !record.DeleteRequested && record.Pending == null && record.Revision > 0 &&
                        record.IncomingHash == null && !File.Exists(path))
                    {
                        await ReloadCurrentNote(path, record, cancel);
                        continue;
                    }
                    if(record.IncomingHash!=null && !record.DeleteRequested) {
                        if (!File.Exists(path) || MatchesLocal(record, await CloudStore.FileHashAsync(path, stamp, cancel))) continue;
                        // A real user edit takes precedence over retrying a partial install.
                        record.IncomingHash=record.IncomingFinalHash=null;Persist();
                        stamp = CloudStore.QuickStamp(path);
                    }
                    // Keep the exact persisted payload for idempotent retries across a service rollback.
                    if ((record.Pending?["contentCreatedAt"] != null && !api.SupportsNoteCreationTime) ||
                        (record.Pending?["document"]?["themeKey"] != null && !api.SupportsThemeKeys))
                    {
                        waitingForServerSupport = true;
                        continue;
                    }
                    if(!upload){
                        if(record.Pending!=null || record.DeleteRequested || File.Exists(path) && !record.Deleted && await CloudStore.FileHashAsync(path, stamp, cancel)!=record.LocalHash)
                        {
                            var now = DateTime.UtcNow;
                            if (record.Pending == null && !record.DeleteRequested &&
                                schedule.DeferRecentNoteUpload(now, record.LastNoteUploadUtc)) continue;
                            schedule.Discovered(now);
                        }
                        continue;
                    }
                    if (record.Pending == null) {
                        string action = null; JObject document = null; string hash = null;
                        if (record.DeleteRequested) {
                            if (record.Revision == 0) { record.Deleted = true; record.DeleteRequested = false; Persist(); continue; }
                            action = "delete";
                        } else if (File.Exists(path) && !record.Deleted && CloudStore.BelongsTo(item.Key, Session.UserId)) {
                            hash = await CloudStore.FileHashAsync(path, stamp, cancel);
                            if (!record.NativePicturesChecked && hash == record.LocalHash)
                            {
                                await CheckLegacyPictures(path, record, cancel);
                                checkedPictures = true;
                                CheckSyncAllowed(cancel);
                                if (record.DeleteRequested || !File.Exists(path)) continue;
                            }
                            if (hash != record.LocalHash) {
                                if (record.Revision > 0 && Storage.Metadata(path).RecoveredHash == hash)
                                {
                                    await ReloadCurrentNote(path, record, cancel, hash);
                                    continue;
                                }
                                if (!bypassUploadInterval &&
                                    schedule.DeferRecentNoteUpload(DateTime.UtcNow, record.LastNoteUploadUtc)) continue;
                                // Compare a new local edit with already-committed changes before
                                // submitting its optimistic revision. Persisted operations below
                                // still replay their original operation ID and exact payload.
                                if (!pulledBeforeUpload && record.Revision > 0)
                                {
                                    await PullChanges(cancel);
                                    pulledBeforeUpload = true;
                                    CheckSyncAllowed(cancel);
                                    if (!state.Notes.TryGetValue(item.Key, out var current) || current != record ||
                                        record.Deleted || record.DeleteRequested || record.Pending != null || record.LocalHash == hash) continue;
                                }
                                if (!IdentityStillMatches(path, record)) throw new IOException("便签标识已变化，稍后重新同步。");
                                CloudStore.Claim(item.Key, Session.UserId);
                                document = await CloudDocuments.Export(path, api, Session, state, Persist, cancel, includeEmpty: record.Revision > 0);
                                // Network image uploads may have allowed further local edits.
                                if (hash != await Task.Run(()=>CloudStore.FileHash(path),cancel)) continue;
                                if (!IdentityStillMatches(path, record)) throw new IOException("便签标识已变化，稍后重新同步。");
                                if (document != null && AcceptMatchingHead(path, record, document, hash)) continue;
                                record.NativePicturesChecked = true;
                                if(document==null) {
                                    record.LocalHash=hash;record.LocalStamp=CloudStore.QuickStamp(path);record.LocalOnlyEmpty=true;
                                    record.LastError=record.ErrorStamp=null;record.RetryableError=false;Persist();continue;
                                }
                                record.LocalOnlyEmpty=false;
                                if (CloudStore.IsRecoveredLocal(path)) record.LocalRecoveryCopy = true;
                                action = "upsert";
                            } else if(record.LocalStamp!=stamp || record.LastError!=null || record.RetryableError==true) {
                                record.LocalStamp=stamp;record.LastError=record.ErrorStamp=null;record.RetryableError=false;Persist();
                            }
                        }
                        if (action == null) continue;
                        record.Pending = NewOperation(record, action);
                        if (document != null)
                        {
                            record.Pending["document"] = document;
                            if (api.SupportsNoteCreationTime && !record.ContentCreatedAtUtc.HasValue)
                            {
                                var createdAt = Storage.NoteCreatedAtUtc(path);
                                if (createdAt.HasValue && createdAt != record.ServiceCreatedAtUtc &&
                                    createdAt.Value >= new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc) &&
                                    createdAt.Value <= DateTime.UtcNow.AddMinutes(5))
                                    record.Pending["contentCreatedAt"] = createdAt.Value.ToString("O", CultureInfo.InvariantCulture);
                            }
                        }
                        record.PendingHash = hash; Persist();
                    }
                    activeFile = item.Key;
                    NoteProgress?.Invoke();
                    await SendPending(path, record, cancel);
                    // A lost upload reply must be replayed before deleting its exact revision.
                    if (record.DeleteRequested && !record.Deleted && !File.Exists(path))
                    {
                        record.Pending = NewOperation(record, "delete");
                        Persist();
                        await SendPending(path, record, cancel);
                    }
                    // The push cursor is deliberately ignored: other devices' unread events remain in pull.
                    } catch(Exception error) when(NoteFailure(error)) {
                        record.LastError=FailureMessage(error);record.ErrorStamp=FailureStamp(stamp);
                        record.RetryableError=error is IOException && !(error is InvalidDataException);
                        // A service rollback can reject the retry of an operation already committed.
                        // Keep its exact ID and payload until the service advertises support again.
                        if (error is CloudApiException { Code: "invalid_json" } && record.Pending?["document"]?["themeKey"] != null)
                            record.RetryableError = true;
                        else if (error is CloudApiException) { record.Pending = null; record.PendingHash = null; }
                        Persist();
                    } finally {
                        if (activeFile != null) { activeFile = null; NoteProgress?.Invoke(); }
                    }
                }
                if (checkedPictures) Persist();
                foreach(var deferred in state.Deferred.Values.ToArray())await Receive(deferred,cancel);
                await PullChanges(cancel);
                LastSyncUtc = DateTime.UtcNow;
                int failures=state.Notes.Count(p=>p.Value.LastError!=null && p.Value.ErrorStamp==FailureStamp(CloudStore.QuickStamp(PathOf(p.Key))));
                if(state.Notes.Values.Any(r=>r.LastError!=null && r.RetryableError==true))retryDelay=TimeSpan.FromSeconds(30);
                string status = saveFailed ? "部分便签保存失败，稍后重试" :
                    schedule.WaitingForInput ? "部分便签正在输入，稍后同步" :
                    failures>0 ? failures+" 条便签同步失败，其他便签已同步" :
                    state.RejectedDocuments.Count>0 ? state.RejectedDocuments.Count+" 条云端便签格式异常，其他便签已同步" :
                    state.Deferred.Count>0 ? "部分便签正在编辑，稍后继续同步" : waitingForServerSupport || schedule.HasPendingUpload ||
                    state.Notes.Values.Any(r => r.Pending != null || r.DeleteRequested) ? "本机已保存，等待同步" : "已同步";
                // The completion notification below also publishes the new status and Busy=false.
                Status = todoStatus == null ? status : status + "；" + todoStatus;
            } catch (OperationCanceledException) { if (!disposed) Update(Storage.Incognito ? PrivacyPausedStatus : "本机内容已保留，稍后继续同步"); }
            catch (CloudApiException e) {
                if (InvalidCredential(e)) {
                    RequireLogin();
                }
                else if (e.Code == "access_expired") Update("连接云端暂未完成，本机已保存，稍后继续同步");
                else Update("同步未完成：" + e.Message);
                retryDelay=TimeSpan.FromSeconds(e.Status==429 ? 120 : 30);
            } catch (Exception e) { Update("同步未完成，本机内容已保留：" + e.Message); retryDelay=TimeSpan.FromSeconds(30); }
            finally
            {
                var completed = running;
                heldPaths.Clear();
                activeFile = null;
                Busy = false;
                running = null;
                try
                {
                    completed?.Dispose();
                    schedule.Complete(DateTime.UtcNow, retryDelay);
                }
                finally { gate.Release(); }
                if (!disposed) Changed?.Invoke();
            }
        }

        private static JObject NewOperation(CloudRecord record, string action) => new JObject {
            ["operationId"] = Guid.NewGuid().ToString(), ["noteId"] = record.RemoteId,
            ["baseRevision"] = record.Revision, ["action"] = action
        };

        private async Task SendPending(string path, CloudRecord record, CancellationToken cancel)
        {
            var response = await api.Json("/sync/push", new JObject { ["operations"] = new JArray(record.Pending.DeepClone()) }, Session.Token, cancel: cancel);
            CheckSyncAllowed(cancel);
            var result = (JObject)response["results"]?[0] ?? throw new IOException("同步响应无效。");
            var remote = (JObject)result["note"];
            string outcome = result.Value<string>("status");
            if (outcome == "conflict") {
                record.DeleteRequested = false; record.Pending = null; record.PendingHash = null;
                if (File.Exists(path)) { Persist(); throw new IOException("便签有新的本机修改，稍后保留冲突副本。"); }
                // A stale delete must preserve the newer cloud note, including locally.
                record.LocalHash = ""; record.Revision = 0; Persist();
                await Apply(remote, cancel, true); return;
            }
            if (record.Pending.Value<string>("action") == "upsert") {
                record.LocalHash = record.PendingHash;
                var uploadedStamp = CloudStore.QuickStamp(path);
                record.LocalStamp = uploadedStamp.Length != 0 &&
                    record.LocalHash == await Task.Run(() => CloudStore.FileHash(path), cancel) &&
                    uploadedStamp == CloudStore.QuickStamp(path) ? uploadedStamp : null;
                record.LastNoteUploadUtc = DateTime.UtcNow;
                if (record.LocalStamp == null && File.Exists(path))
                    schedule.DeferRecentNoteUpload(record.LastNoteUploadUtc.Value, record.LastNoteUploadUtc);
            }
            if (outcome == "conflict_copy") {
                record.ConflictOf = record.RemoteId;
                record.SourceDevice = null;
                record.ContentCreatedAtUtc = record.ServiceCreatedAtUtc = null;
                record.PreviousConflictIdentity = IdentityOf(record);
                record.LocalIdentity = MapNoteId(remote.Value<string>("id"));
            }
            record.RemoteId = remote.Value<string>("id"); record.Revision = remote.Value<long>("revision");
            CaptureSourceDevice(record, remote);
            CaptureCreationTimes(record, remote);
            record.Deleted = remote["deletedAt"]?.Type == JTokenType.String || remote["deletedAt"]?.Type == JTokenType.Date;
            CacheCreationTime(path, record, outcome == "conflict_copy");
            if (record.Pending.Value<string>("action") == "delete") record.DeleteRequested = false;
            record.Pending = null; record.PendingHash = null;record.LastError=record.ErrorStamp=null;record.RetryableError=false;
            record.IncomingHash=record.IncomingFinalHash=null;Persist();
            if (record.PreviousConflictIdentity != null && File.Exists(path))
            {
                FinishConflictIdentity(path, record, Storage.Metadata(path));
                Persist();
            }
        }

        private void RefreshAvatar(JToken url)
        {
            var version = CloudApi.AvatarVersion(url?.Type == JTokenType.String ? (string)url : null);
            if (avatarVersion != version)
            {
                bool hadImage = AvatarImage != null;
                ClearAvatar();
                avatarVersion = version;
                if (hadImage) Changed?.Invoke();
            }
            if (!version.HasValue || AvatarImage != null || avatarDownload != null || NeedsLogin ||
                disposed || string.IsNullOrEmpty(Session?.Token)) return;

            avatarDownload = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            _ = LoadAvatar(version.Value, Session.Token, avatarDownload);
        }

        private async Task LoadAvatar(Guid version, string token, CancellationTokenSource download)
        {
            try
            {
                var data = await api.DownloadAvatar(version, token, download.Token);
                if (download.IsCancellationRequested || !ReferenceEquals(avatarDownload, download)) return;
                AvatarImage = data;
                Changed?.Invoke();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!download.IsCancellationRequested) Program.LogError(error); }
            finally
            {
                if (ReferenceEquals(avatarDownload, download)) avatarDownload = null;
                download.Dispose();
            }
        }

        private void ClearAvatar()
        {
            var previous = avatarDownload;
            avatarDownload = null;
            avatarVersion = null;
            AvatarImage = null;
            previous?.Cancel();
        }

        private async Task SyncTodos(bool upload, CancellationToken cancel)
        {
            upload |= retryTodos;
            try
            {
                int version = await api.TodoSyncVersion(cancel);
                var current = state;
                var generation = TodoStore.StorageGeneration;
                var stamp = TodoStore.SyncStamp();
                // Resume only against the file that was actually flushed. A restored
                // backup, different folder or older app rewrite triggers a full read.
                bool canResume = current.TodoStorageGeneration == generation ||
                    (stamp != null && current.TodoFileStamp == stamp);
                string since = null;
                if (version >= 3)
                    since = canResume && long.TryParse(current.TodoCursor, out long cursor) && cursor >= 0
                        ? cursor.ToString(CultureInfo.InvariantCulture) : "0";
                if (version >= 1) since = await TodoCloudDownload.Pull(api, Session, since, cancel);
                cancel.ThrowIfCancellationRequested();
                if (generation != TodoStore.StorageGeneration || current != state) throw new IOException("待办目录已切换。");
                if (upload) todoStatus = await PushTodos(version, cancel);
                cancel.ThrowIfCancellationRequested();
                if (generation != TodoStore.StorageGeneration || current != state) throw new IOException("待办目录已切换。");
                stamp = TodoStore.SyncStamp();
                if (current.TodoCursor != since || current.TodoFileStamp != stamp)
                {
                    current.TodoCursor = since;
                    current.TodoFileStamp = stamp;
                    Persist();
                }
                current.TodoStorageGeneration = generation;
                const string pendingOnLegacy = "部分待办修改已保存在本机，等待云端支持回传";
                const string detailsOnLegacy = "待办优先级和置顶保存在本机";
                if (todoStatus == pendingOnLegacy) todoStatus = null;
                if (todoStatus == detailsOnLegacy) todoStatus = null;
                if (todoStatus == null && TodoStore.HasPendingLegacySync(Session.UserId)) todoStatus = pendingOnLegacy;
                if (todoStatus == null && version < 2 && TodoStore.HasUnsyncedDetails(Session.UserId)) todoStatus = detailsOnLegacy;
                retryTodos = false;
            }
            catch (Exception error) when (!cancel.IsCancellationRequested && !(error is CloudApiException failed && InvalidCredential(failed)))
            {
                Program.LogError(error);
                retryTodos = true;
                todoStatus = "待办同步未完成，本机已保留，稍后重试";
            }
        }

        private async Task<string> PushTodos(int version, CancellationToken cancel)
        {
            const int textLimit = 256 * 1024;
            const int batchLimit = 3 * 1024 * 1024;
            string owner = Session.UserId;
            bool includeDetails = version >= 2;
            if (!TodoStore.TryFlush()) throw new IOException("待办尚未保存，暂缓同步。");
            if (!TodoStore.HasPendingCloudChanges(owner, includeDetails)) return null;
            if (version < 1) return "当前服务暂不支持待办同步";
            cancel.ThrowIfCancellationRequested();

            var batch = new JArray();
            var sent = new List<TodoItem>();
            int size = 0, skipped = 0;
            foreach (var item in TodoStore.PrepareCloudChanges(owner, includeDetails))
            {
                JObject change;
                if (item.DeletedAt.HasValue)
                {
                    change = JObject.FromObject(new {
                        id = item.CloudId, revision = item.CloudRevision, deletedAt = item.DeletedAt.Value.ToUniversalTime()
                    });
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(item.Text) || item.Text.IndexOf('\0') >= 0 ||
                        Encoding.UTF8.GetByteCount(item.Text) > textLimit)
                    {
                        skipped++;
                        continue;
                    }
                    change = JObject.FromObject(new {
                        id = item.CloudId, revision = item.CloudRevision, text = item.Text,
                        createdAt = item.Created == default(DateTime) ? new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc) : item.Created.ToUniversalTime(),
                        dueAt = item.Due?.ToUniversalTime(), done = item.Done, doneAt = item.DoneAt?.ToUniversalTime(),
                        repeat = (int)item.Repeat
                    });
                    if (includeDetails && item.CloudDetailsPending)
                    {
                        change["priority"] = (int)item.Priority;
                        change["pinned"] = item.Pinned;
                    }
                }
                if (version >= 3) change["baseRevision"] = item.CloudSyncedRevision;
                int bytes = Encoding.UTF8.GetByteCount(change.ToString(Newtonsoft.Json.Formatting.None)) + 1;
                if (sent.Count == 50 || size + bytes > batchLimit)
                {
                    await PushTodoBatch(batch, sent, owner, includeDetails, cancel);
                    batch = new JArray();
                    sent.Clear();
                    size = 0;
                }
                batch.Add(change);
                sent.Add(item);
                size += bytes;
            }
            if (sent.Count > 0) await PushTodoBatch(batch, sent, owner, includeDetails, cancel);
            return skipped == 0 ? null : skipped + " 条待办超出云端内容限制或为空，本机已保留";
        }

        private async Task PushTodoBatch(JArray batch, IReadOnlyList<TodoItem> sent, string owner, bool includedDetails, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            long scope = TodoStore.CurrentScopeVersion(), generation = TodoStore.StorageGeneration;
            var response = await api.Json("/todos", new JObject { ["todos"] = batch }, Session.Token, cancel: cancel);
            cancel.ThrowIfCancellationRequested();
            if (scope != TodoStore.CurrentScopeVersion() || generation != TodoStore.StorageGeneration)
                throw new IOException("待办目录或账号已切换。");
            if (response.Value<bool?>("ok") != true) throw new InvalidDataException("待办同步响应无效。");
            if (!includedDetails)
            {
                TodoStore.AcknowledgeCloudChanges(owner, sent, false);
                return;
            }
            if (!(response["accepted"] is JArray accepted)) throw new InvalidDataException("待办同步缺少保存回执。");
            var savedIds = new HashSet<string>(accepted.Values<string>(), StringComparer.OrdinalIgnoreCase);
            var saved = sent.Where(item => savedIds.Contains(item.CloudId)).ToList();
            TodoStore.AcknowledgeCloudChanges(owner, saved, true);
            if (saved.Count != sent.Count) throw new IOException("部分待办需下载最新版本后再同步。");
        }

        private async Task PullChanges(CancellationToken cancel)
        {
            bool fromStart = state.Cursor == "0";
            bool more;
            do
            {
                var response = await api.Json("/sync/pull?cursor=" + Uri.EscapeDataString(state.Cursor) + "&limit=20", token: Session.Token, cancel: cancel);
                string cursor = response.Value<string>("cursor");
                more = response.Value<bool>("hasMore");
                if (!long.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var next) ||
                    !long.TryParse(state.Cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var previous) ||
                    next < previous || more && next == previous)
                    throw new InvalidDataException("云端同步分页无效，已保留上次同步位置。");
                var changes = (response["changes"] as JArray ?? throw new InvalidDataException("云端便签列表无效。")).ToArray();
                response = null;
                for (int i = 0; i < changes.Length; i++)
                {
                    await Receive(changes[i], cancel);
                    changes[i] = null;
                }
                if (state.Cursor != cursor) { state.Cursor = cursor; Persist(); }
            } while (more);
            if (fromStart && !state.IncludesPastDeletions) { state.IncludesPastDeletions = true; Persist(); }
        }

        private async Task Bootstrap(CancellationToken cancel)
        {
            if(state.BootstrapComplete || state.Cursor!="0")return;
            if(!await api.SupportsBootstrap(cancel)){state.BootstrapComplete=true;Persist();return;}
            Update("正在下载云端便签…");
            bool more;
            do{
                string query="/sync/bootstrap?limit=20";
                query += "&includeDeleted=true";
                if(state.BootstrapCursor!=null)query+="&cursor="+Uri.EscapeDataString(state.BootstrapCursor);
                if(state.BootstrapAfter!=null)query+="&after="+Uri.EscapeDataString(state.BootstrapAfter);
                var response=await api.Json(query,token:Session.Token,cancel:cancel);
                string cursor=response.Value<string>("cursor"),after=response.Value<string>("nextAfter");
                if(!long.TryParse(cursor,out var sequence) || sequence<0 || state.BootstrapCursor!=null && state.BootstrapCursor!=cursor)
                    throw new InvalidDataException("云端初次同步检查点无效。");
                more=response.Value<bool>("hasMore");
                if(more && (!Guid.TryParseExact(after,"D",out _) || after==state.BootstrapAfter))throw new InvalidDataException("云端初次同步分页无效。");
                if(state.BootstrapCursor==null){state.BootstrapCursor=cursor;Persist();}
                bool includesDeleted = response.Value<bool?>("includesDeleted") == true;
                var notes = (response["notes"] as JArray ?? throw new InvalidDataException("云端便签列表无效。")).ToArray();
                response = null;
                for (int i = 0; i < notes.Length; i++)
                {
                    await Receive(notes[i], cancel);
                    notes[i] = null;
                }
                state.BootstrapAfter=more ? after : null;
                if(!more){state.Cursor=cursor;state.BootstrapComplete=true;state.BootstrapCursor=null;
                    state.IncludesPastDeletions = includesDeleted;
                }
                Persist();
            }while(more);
            Update("正在同步…");
        }
        private static bool NoteFailure(Exception error) => error is InvalidDataException || error is IOException || error is CloudApiException apiError && (apiError.Status==400 || apiError.Status==413 || apiError.Status==422);
        private static string FailureMessage(Exception error)
        {
            if (error is CloudApiException apiError && apiError.Status == 413)
            {
                switch (apiError.Code)
                {
                    case "note_limit": return "云端便签已达 1000 张上限，本机内容已保留。";
                    case "storage_limit": return "云端空间不足，本机内容已保留。";
                    case "image_size": return "单张图片超过云端大小限制，本机原图已保留。";
                    case "response_limit": return "本批同步内容过多，本机内容已保留。";
                    default: return "同步内容超过云端限制，本机内容已保留。";
                }
            }
            return error.Message;
        }
        private static bool MatchesLocal(CloudRecord record,string hash) => hash==record.LocalHash ||
            record.IncomingHash!=null && (hash==record.IncomingHash || hash==record.IncomingFinalHash);
        private async Task<bool> CanInstall(string path,CloudRecord record,CancellationToken cancel)
        {
            if(!FlushTarget(path) || record.Pending!=null || record.DeleteRequested)return false;
            string stamp=CloudStore.QuickStamp(path);
            string hash=File.Exists(path) ? await Task.Run(()=>CloudStore.FileHash(path),cancel) : null;
            bool clean = hash == null || MatchesLocal(record, hash);
            // An automatic repair is safe to replace only until its first real edit.
            if (!clean && record.Revision > 0) clean = Storage.Metadata(path).RecoveredHash == hash;
            // Hashing yields to the message loop. Flush once more, then compare the
            // exact file generation and delete intent without another asynchronous gap.
            return FlushTarget(path) && stamp==CloudStore.QuickStamp(path) && record.Pending==null && !record.DeleteRequested &&
                IdentityStillMatches(path, record) &&
                clean;
        }
        private static bool ReadRevision(JObject remote, out long revision)
        {
            revision = 0;
            var value = remote?["revision"];
            return (value?.Type == JTokenType.Integer || value?.Type == JTokenType.String) && long.TryParse(value.ToString(), NumberStyles.None,
                CultureInfo.InvariantCulture, out revision) && revision > 0;
        }
        private sealed class RejectedDocumentException : IOException
        {
            internal RejectedDocumentException(string message, Exception inner = null) : base(message, inner) { }
        }

        private async Task Receive(JToken entry,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (!(entry is JObject remote) || remote["id"]?.Type != JTokenType.String ||
                !Guid.TryParse((string)remote["id"], out var noteId) || !ReadRevision(remote, out long revision))
            {
                // Without a note identity and revision, there is no safe local target or retry key.
                Program.LogError(new InvalidDataException("云端便签记录缺少有效标识或版本，已跳过该条记录。"));
                return;
            }
            string id=noteId.ToString();
            if(state.Deferred.TryGetValue(id,out var newer) && ReadRevision(newer, out long newerRevision) && newerRevision>revision)
            {
                remote=newer;
                revision=newerRevision;
            }
            if (state.RejectedDocuments.TryGetValue(id, out long rejectedRevision) && revision <= rejectedRevision) return;
            bool changed=false;
            try
            {
                await Apply(remote,cancel);
                changed=state.Deferred.Remove(id);
                changed|=state.RejectedDocuments.Remove(id);
            }
            catch(Exception error) when(NoteFailure(error)) {
                if (error is RejectedDocumentException)
                {
                    // Only a later revision can correct a document with a deterministic format error.
                    state.RejectedDocuments[id]=revision;
                    state.Deferred.Remove(id);
                    changed=true;
                }
                else if(!state.Deferred.TryGetValue(id,out var old) || !JToken.DeepEquals(remote,old)) {state.Deferred[id]=(JObject)remote.DeepClone();changed=true;}
                var record=state.Notes.Values.FirstOrDefault(r=>r.RemoteId==id);
                if(record!=null && (error is InvalidDataException || error is RejectedDocumentException || error is CloudApiException)) {
                    string name=state.Notes.First(p=>p.Value==record).Key;
                    string message=FailureMessage(error),stamp=CloudStore.QuickStamp(PathOf(name));
                    if(record.LastError!=message || record.ErrorStamp!=FailureStamp(stamp) || record.RetryableError!=false) {
                        record.LastError=message;record.ErrorStamp=FailureStamp(stamp);record.RetryableError=false;changed=true;
                    }
                }
            }
            if(changed)Persist();
        }
        private async Task Apply(JObject remote, CancellationToken cancel, bool force = false)
        {
            CheckSyncAllowed(cancel);
            string id = Guid.Parse(remote.Value<string>("id")).ToString();
            var item = state.Notes.FirstOrDefault(pair => pair.Value.RemoteId == id);
            var name = item.Key ?? "cloud-" + id + ".rtf";
            if (item.Key != null && !CloudStore.BelongsTo(name, Session.UserId))
                throw new InvalidDataException("此本地便签属于其他账号，已暂停合并。");
            if (item.Key == null && (state.Notes.ContainsKey(name) || CloudStore.NoteFamilyExists(PathOf(name)) || CloudStore.HasDifferentRecordedOwner(name, Session.UserId)))
                name = "cloud-" + id + "-" + Guid.NewGuid().ToString("N") + ".rtf";
            var record = item.Value ?? new CloudRecord { RemoteId = id };
            long revision = remote.Value<long>("revision");
            if (revision <= record.Revision && !force) {
                bool changed = CaptureSourceDevice(record, remote);
                if (revision == record.Revision && CaptureCreationTimes(record, remote))
                {
                    CacheCreationTime(PathOf(name), record);
                    changed = true;
                }
                if (changed) { Persist(); Changed?.Invoke(); }
                return;
            }
            var path = Path.GetFullPath(PathOf(name));
            if (!FlushTarget(path)) throw new IOException("打开的便签尚未保存，暂缓接收云端版本。");
            // A second account may already have materialized this exact identity on the device.
            // Compare its rendered RTF before deciding whether the native local copy is clean.
            bool sharedFile = record.Revision == 0 && record.Pending == null && !record.DeleteRequested &&
                string.IsNullOrEmpty(record.LocalHash) && File.Exists(path) && Storage.Metadata(path).SyncId == IdentityOf(record);
            // Never overwrite edits typed while an HTTP request was in flight.
            if (!force && !sharedFile && !await CanInstall(path,record,cancel))
                throw new IOException("便签仍有本机修改，稍后合并云端版本。");
            CheckSyncAllowed(cancel);
            bool deleted = remote["deletedAt"] != null && remote["deletedAt"].Type != JTokenType.Null;
            if (deleted && !ReadCreationTime(remote["deletedAt"]).HasValue)
                throw new RejectedDocumentException("云端便签的删除时间无效；本机内容仍保留。");
            var conflict = remote["conflictOf"];
            if (conflict != null && conflict.Type != JTokenType.Null && conflict.Type != JTokenType.String)
                throw new RejectedDocumentException("云端便签的冲突信息无效；本机内容仍保留。");
            if (deleted) {
                if (!sharedFile && File.Exists(path)) {
                    var backup = Path.Combine(CloudStore.Root, Session.UserId, "recycle", id + "-" + revision + ".rtf");
                    Storage.Write(backup, temp => File.Copy(path, temp));
                    File.Delete(path);
                    NoteIndex.ForgetDeleted(path);
                }
                foreach (var opened in OpenNotesAt(path)) opened.DiscardAndClose();
            } else {
                var document = remote["document"] as JObject;
                if (document == null) throw new RejectedDocumentException("云端便签缺少内容；本机内容仍保留。");
                byte[] native;
                try
                {
                    string rtf = await CloudDocuments.Import(document, api, Session.Token, cancel);
                    native = await CloudDocuments.NativeBytes(rtf, cancel);
                }
                catch (InvalidDataException error) { throw new RejectedDocumentException(error.Message, error); }
                // Downloads may have allowed a user edit. Check again before touching disk.
                string contentHash=await Task.Run(()=>CloudStore.Hash(native),cancel);
                if (sharedFile)
                {
                    var sharedStamp = CloudStore.QuickStamp(path);
                    var localHash = await Task.Run(() => CloudStore.FileHash(path), cancel);
                    int themeId = Storage.Metadata(path).ThemeId;
                    int receivedTheme = CloudDocuments.ReadThemeId(document, themeId);
                    bool sameTheme = NoteTheme.ResolveLegacyId(themeId) == NoteTheme.ResolveLegacyId(receivedTheme);
                    if (!sameTheme ||
                        localHash != contentHash + ":" + themeId || !FlushTarget(path) || sharedStamp != CloudStore.QuickStamp(path))
                        throw new IOException("同一张便签有不同的本机修改，稍后保留冲突副本。");
                    record.LocalHash = localHash;
                }
                // A new cloud edit can arrive before the first upgrade upload checks
                // for pictures omitted by an older client. Keep the local original.
                bool missingPictures = !record.NativePicturesChecked && record.Revision > 0 &&
                    document["attachments"]?.HasValues != true && File.Exists(path) &&
                    await CloudDocuments.HasNativePictures(path, cancel);
                if (!await CanInstall(path,record,cancel))
                    throw new IOException("便签正在编辑，稍后合并云端版本。");
                CheckSyncAllowed(cancel);
                CloudStore.Claim(name, Session.UserId);
                var metadata = Storage.MetadataForUpdate(path);
                var metadataPath = path + ".meta.json";
                // Snapshot only after the download and final edit check succeeded.
                if ((missingPictures || metadata.RecoveredHash != null) && File.Exists(path) &&
                    CloudStore.FileHash(path) != contentHash + ":" + metadata.ThemeId)
                    KimNotes.Windows.Notes.NoteLocalHistory.PreserveBeforeRestore(path);
                record.LocalIdentity = IdentityOf(record);
                metadata.SyncId = record.LocalIdentity;
                metadata.RecoveredHash = null;
                int localTheme = CloudDocuments.ReadThemeId(document,
                    File.Exists(metadataPath) || File.Exists(metadataPath + ".bak") ? metadata.ThemeId : -1);
                record.IncomingHash=contentHash+":"+metadata.ThemeId;
                record.IncomingFinalHash=contentHash+":"+localTheme;
                state.Notes[name]=record;state.Deferred[id]=(JObject)remote.DeepClone();Persist();
                Storage.Write(path,temp=>File.WriteAllBytes(temp,native));
                ApplyRemoteModifiedTime(path, remote, document);
                metadata.ThemeId = localTheme;
                string themeKey = document.Value<string>("themeKey");
                metadata.UnknownThemeKey = NoteTheme.FromSyncKey(themeKey) == null ? themeKey : null;
                metadata.CreatedAtUtc = ReadCreationTime(remote["contentCreatedAt"]) ?? record.ContentCreatedAtUtc ??
                    Storage.NoteCreatedAtUtc(path, metadata) ?? ReadCreationTime(remote["createdAt"]) ?? record.ServiceCreatedAtUtc;
                Storage.WriteText(metadataPath, Newtonsoft.Json.JsonConvert.SerializeObject(metadata));
                foreach (var opened in OpenNotesAt(path)) opened.ReloadCloud();
                CloudStore.InvalidateHash(path);
                record.NativePicturesChecked = true;
                record.LocalHash = record.IncomingFinalHash;
                record.LocalStamp=CloudStore.QuickStamp(path);record.LastError=record.ErrorStamp=null;record.RetryableError=false;record.LocalOnlyEmpty=false;
            }
            record.IncomingHash=record.IncomingFinalHash=null;
            record.Revision = revision; record.Deleted = deleted; record.ConflictOf = remote.Value<string>("conflictOf");
            CaptureSourceDevice(record, remote);
            CaptureCreationTimes(record, remote);
            state.Deferred.Remove(id);
            state.Notes[name] = record; Persist(); Storage.NotifyNotesChanged();
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true; TodoStore.LocalChanged -= TodoChanged;
            accountLifetime.Cancel(); accountLifetime.Dispose();
            ClearAvatar();
            timer.Stop();
            running?.Cancel(); api.Dispose();
            if (Current == this) Current = null;
        }
    }
}
