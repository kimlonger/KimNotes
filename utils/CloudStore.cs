using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace KimNotes.utils
{
    internal sealed class CloudSession
    {
        public string UserId, Email, Token;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public string Nickname;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public string AvatarId;
        public DateTime ExpiresUtc;
        public string RefreshToken, SessionId, DeviceId, PendingRefreshRequestId, PendingRefreshToken, PendingUpgradeRequestId;
        public DateTime RefreshExpiresUtc;
        public int ProtocolVersion;
        public bool ReauthenticationRequired;

        internal CloudSession Copy() => (CloudSession)MemberwiseClone();
        internal static CloudSession FromResponse(JObject response, string deviceId = null)
        {
            var user = response["user"];
            var session = new CloudSession {
                UserId = user?.Value<string>("id"), Email = user?.Value<string>("email"), Token = response.Value<string>("token"),
                Nickname = user?.Value<string>("nickname"), AvatarId = user?.Value<string>("avatarId"),
                RefreshToken = response.Value<string>("refreshToken"), SessionId = response.Value<string>("sessionId"),
                ProtocolVersion = response.Value<int>("protocolVersion"), DeviceId = deviceId ?? Guid.NewGuid().ToString()
            };
            int seconds = response.Value<int>("expiresIn"), refreshSeconds = response.Value<int>("refreshExpiresIn");
            if (!Guid.TryParse(session.UserId, out _) || session.Token?.Length != 43 || seconds <= 0)
                throw new InvalidDataException("登录响应无效，请稍后重试。");
            // A legacy response must not silently downgrade a v2 desktop installation.
            if (session.ProtocolVersion != 2 || session.RefreshToken?.Length != 43 || !Guid.TryParse(session.SessionId, out _)
                || seconds > 3600 || refreshSeconds <= 0 || refreshSeconds > 366 * 86400)
                throw new InvalidDataException("服务器尚未完成桌面登录升级，请稍后重试。");
            session.ExpiresUtc = DateTime.UtcNow.AddSeconds(seconds);
            session.RefreshExpiresUtc = DateTime.UtcNow.AddSeconds(refreshSeconds);
            return session;
        }
    }
    internal sealed class CloudRecord
    {
        public string RemoteId = Guid.NewGuid().ToString(), LocalHash = "", ConflictOf;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string LocalIdentity;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string PreviousConflictIdentity;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public bool CheckExistingHead;
        public long Revision;
        public bool Deleted, DeleteRequested;
        public JObject Pending;
        public string PendingHash;
        public string LocalStamp, LastError, ErrorStamp;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public DateTime? LastNoteUploadUtc;
        public string SourceDevice;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public DateTime? ContentCreatedAtUtc, ServiceCreatedAtUtc;
        // Older clients did not classify failures; null permits one automatic
        // retry after upgrading, then the actual error supplies the policy.
        public bool? RetryableError;
        public bool LocalOnlyEmpty;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public bool NativePicturesChecked;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public bool LocalRecoveryCopy;
        // Durable identities of the two valid stages of a remote file install:
        // native document written, then its theme sidecar written.
        public string IncomingHash, IncomingFinalHash;
    }
    internal sealed class CloudState
    {
        [JsonIgnore] internal string LocalDirectory;
        public string Cursor = "0";
        public string TodoCursor, TodoFileStamp;
        [JsonIgnore] internal long? TodoStorageGeneration;
        public bool BootstrapComplete;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)] public bool IncludesPastDeletions;
        public string BootstrapCursor, BootstrapAfter;
        public Dictionary<string, CloudRecord> Notes = new Dictionary<string, CloudRecord>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Images = new Dictionary<string, string>();
        // Keep remote changes durable when one local note cannot yet be merged.
        public Dictionary<string, JObject> Deferred = new Dictionary<string, JObject>();
        public Dictionary<string, long> RejectedDocuments = new Dictionary<string, long>();
    }

    internal sealed class AccountStorageLocations
    {
        internal const string RequiredEmptyRootKey = "accountSwitchEmptyRoot";

        internal string Notes { get; }
        internal string Todos { get; }
        internal string Images { get; }

        internal AccountStorageLocations(string notes, string todos, string images)
        {
            Notes = CloudStore.NormalizeDirectory(notes);
            Todos = CloudStore.NormalizeDirectory(todos);
            Images = CloudStore.NormalizeDirectory(images);
        }

        internal static AccountStorageLocations Current => new AccountStorageLocations(
            CloudStore.CurrentNotesDirectory, TodoStore.DirectoryPath, InitConfig.GetConfigValue("imagesPath"));

        internal static AccountStorageLocations InFolder(string folder) => new AccountStorageLocations(
            Path.Combine(folder, "notes"), Path.Combine(folder, "todos"), Path.Combine(folder, "images"));

        internal static void RequireEmptyDirectory(string directory, bool allowMissing = false)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any()) return;
            }
            catch (DirectoryNotFoundException) when (allowMissing && !File.Exists(directory)) { return; }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw new IOException("无法读取这个目录，请选择可访问的空目录。\n" + directory, error);
            }
            throw new IOException("这个目录已有文件或子文件夹，请选择空目录。\n" + directory);
        }

        internal bool Matches(AccountStorageLocations other) =>
            string.Equals(Notes, other.Notes, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Todos, other.Todos, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Images, other.Images, StringComparison.OrdinalIgnoreCase);

        internal Dictionary<string, string> ToSettings(string requiredEmptyRoot = null)
        {
            var settings = new Dictionary<string, string>
            {
                ["notesPath"] = Notes,
                [InitConfig.TodoDirectoryKey] = Todos,
                ["imagesPath"] = Images,
                ["migrateNotesPath"] = bool.FalseString,
                ["migrateTodosPath"] = bool.FalseString,
                ["migrateImagesPath"] = bool.FalseString
            };
            if (requiredEmptyRoot != null) settings[RequiredEmptyRootKey] = requiredEmptyRoot;
            return settings;
        }
    }

    internal static class CloudStore
    {
        internal static string Root => Path.Combine(Storage.Root, "cloud");
        private static string SessionFile => Path.Combine(Root, "session.dat");
        internal static string UserId;
        private static readonly object ownershipLock = new object();
        private static OwnershipSnapshot ownership;
        private static string ownersRoot;
        private static string OwnersFile => Path.Combine(Root, "owners.json");
        private static string OwnershipHistoryFile => Path.Combine(Root, "note-ownership-initialized");
        private static string ReceiptsDirectory => Path.Combine(Root, "note-ownership");
        // Legacy clients already refuse to claim an entry assigned to a different GUID.
        private static readonly string LocalOnlyOwner = Guid.Empty.ToString("D");

        private sealed class OwnershipSnapshot
        {
            // Null is an explicitly local note. An empty owner denotes conflicting evidence.
            internal readonly Dictionary<string, string> Owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, string> Receipts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, string> LegacyOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal bool HasCloudHistory;
            internal bool DamagedReceipt;
        }

        private sealed class OwnershipReceipt
        {
            [JsonProperty(Required = Required.Always)] public string Name { get; set; }
            [JsonProperty(Required = Required.AllowNull)] public string Owner { get; set; }
        }

        private sealed class LegacyNoteMigration
        {
            [JsonProperty(Required = Required.Always)] public DateTime CutoffUtc { get; set; }
            [JsonProperty(Required = Required.Always)] public List<string> Directories { get; set; } = new List<string>();
        }

        private static readonly char[] InvalidNoteNameChars = Path.GetInvalidFileNameChars();
        internal static CloudSession ReadSession()
        {
            if (Storage.Incognito) return null;
            byte[] saved;
            try { saved = File.ReadAllBytes(SessionFile); }
            catch (DirectoryNotFoundException) { return null; }
            catch (FileNotFoundException)
            {
                // A backup may belong to the previous account. Signal recovery without loading it.
                if (File.Exists(SessionFile + ".bak")) throw new InvalidDataException("当前账号凭据文件缺失。");
                return null;
            }
            var data = ProtectedData.Unprotect(saved, null, DataProtectionScope.CurrentUser);
            var session = JsonConvert.DeserializeObject<CloudSession>(Encoding.UTF8.GetString(data));
            if (session == null || !Guid.TryParse(session.UserId, out _) ||
                (!session.ReauthenticationRequired && (session.ProtocolVersion == 2 ? session.RefreshToken?.Length != 43 : session.Token?.Length != 43)))
                throw new InvalidDataException("账号凭证损坏，请重新登录。");
            // v2 access credentials never survive a process restart.
            if (session.ProtocolVersion == 2) session.Token = null;
            return session;
        }
        internal static void SaveSession(CloudSession session)
        {
            lock (ownershipLock) EstablishCloudHistory(Ownership);
            var value = JObject.FromObject(session);
            if (session.ProtocolVersion == 2 || session.ReauthenticationRequired) value.Remove("Token");
            var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(value.ToString(Formatting.None)), null, DataProtectionScope.CurrentUser);
            Storage.Write(SessionFile, temp => File.WriteAllBytes(temp, data));
        }
        internal static void ClearSession()
        {
            foreach (var path in new[] { SessionFile, SessionFile + ".bak" }) if (File.Exists(path)) File.Delete(path);
        }
        private static string LastNotesAccountFile => Path.Combine(Root, "last-notes-account.txt");

        internal static void RememberSignedOutNotesAccount(string userId) =>
            Storage.WriteText(LastNotesAccountFile, userId);

        internal static bool RequiresNotesDirectoryConfirmation(string userId, string activeUserId, string directory)
        {
            if (activeUserId == null)
            {
                try { activeUserId = File.ReadAllText(LastNotesAccountFile).Trim(); }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            if (Guid.TryParse(activeUserId, out var previous)) return previous != Guid.Parse(userId);

            try
            {
                // Older installations may already have signed out. Their note receipts
                // can still reveal that this directory contains another account's files.
                return Directory.EnumerateFiles(directory, "*.rtf").Any(path =>
                {
                    string name = Path.GetFileName(path);
                    if (!IsNoteName(name)) return false;
                    lock (ownershipLock)
                        return Ownership.Owners.TryGetValue(name, out var owner) &&
                            owner != null && owner != LocalOnlyOwner &&
                            !string.Equals(owner, userId, StringComparison.OrdinalIgnoreCase);
                });
            }
            catch (DirectoryNotFoundException) { return false; }
        }
        internal const string OriginalNotesDirectoryKey = "notesSyncOriginalDirectory";
        internal static string CurrentNotesDirectory => NormalizeDirectory(InitConfig.GetConfigValue("notesPath"));
        // Before the first directory change, the existing account-level index belongs to the
        // configured directory. Settings persists this association together with the new path.
        internal static string OriginalNotesDirectory =>
            NormalizeDirectory(InitConfig.GetConfigValue(OriginalNotesDirectoryKey) ?? CurrentNotesDirectory);

        internal static string NormalizeDirectory(string path)
        {
            string full = Path.GetFullPath(Path.Combine(path, "."));
            return full.Length == Path.GetPathRoot(full).Length ? full : full.TrimEnd(Path.DirectorySeparatorChar);
        }

        internal static string StateFile(string id) => StateFile(id, CurrentNotesDirectory, OriginalNotesDirectory);
        internal static string StateFile(string id, string directory, string originalDirectory)
        {
            string root = Path.Combine(Root, Guid.Parse(id).ToString());
            string normalized = NormalizeDirectory(directory);
            if (string.Equals(normalized, originalDirectory, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(root, "sync.json");
            return Path.Combine(root, "directories", Hash(Encoding.UTF8.GetBytes(normalized.ToUpperInvariant())), "sync.json");
        }

        internal static bool StateFileExists(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
                    throw new IOException("便签同步记录不是文件：" + path);
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        internal static CloudState ReadState(string id) => ReadState(id, CurrentNotesDirectory, OriginalNotesDirectory);
        internal static CloudState ReadState(string id, string directory, string originalDirectory, bool restoreBackup = true)
        {
            string path = StateFile(id, directory, originalDirectory);
            bool exists = StateFileExists(path) || StateFileExists(path + ".bak");
            var state = exists ? Storage.ReadJson<CloudState>(path,
                () => throw new IOException("无法读取已有的便签同步记录：" + path), restoreBackup) : new CloudState();
            if (state.Notes == null || state.Images == null || state.Deferred == null || state.RejectedDocuments == null)
                throw new InvalidDataException("便签同步记录不完整：" + path);
            state.LocalDirectory = NormalizeDirectory(directory);
            return state;
        }

        internal static void SaveState(string id, CloudState state) =>
            Storage.Write(StateFile(id, state.LocalDirectory ?? CurrentNotesDirectory, OriginalNotesDirectory), temp =>
            {
                using var writer = new StreamWriter(temp, false, new UTF8Encoding(false));
                using var json = new JsonTextWriter(writer);
                JsonSerializer.CreateDefault().Serialize(json, state);
            });
        private static OwnershipSnapshot Ownership
        {
            get
            {
                if (ownership == null || ownersRoot != Root)
                {
                    ownership = LoadOwnership();
                    ownersRoot = Root;
                }
                return ownership;
            }
        }

        private static OwnershipSnapshot LoadOwnership()
        {
            var result = new OwnershipSnapshot
            {
                HasCloudHistory = HasHistoryFile(OwnersFile) || HasHistoryFile(SessionFile) || HasHistoryFile(OwnershipHistoryFile)
            };
            var primaryOwners = ReadOwnershipEvidence<Dictionary<string, string>>(OwnersFile);
            if (primaryOwners != null)
                foreach (var entry in primaryOwners)
                    if (IsNoteName(entry.Key) && Guid.TryParse(entry.Value, out var id))
                        result.LegacyOwners[entry.Key] = id.ToString("D");

            foreach (var source in new[] { primaryOwners, ReadOwnershipEvidence<Dictionary<string, string>>(OwnersFile + ".bak") })
                if (source != null)
                    foreach (var entry in source)
                        if (Guid.TryParse(entry.Value, out var id)) AddOwnership(result.Owners, entry.Key, id.ToString("D"));

            result.DamagedReceipt = File.Exists(ReceiptsDirectory);
            if (Directory.Exists(ReceiptsDirectory))
                foreach (var file in Directory.EnumerateFiles(ReceiptsDirectory, "*.json*"))
                {
                    bool backup = file.EndsWith(".json.bak", StringComparison.OrdinalIgnoreCase);
                    if (!backup && !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                    var receipt = ReadOwnershipEvidence<OwnershipReceipt>(file);
                    if (receipt == null || !IsNoteName(receipt.Name) ||
                        !string.Equals(file, ReceiptPath(receipt.Name), StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(file, ReceiptPath(receipt.Name) + ".bak", StringComparison.OrdinalIgnoreCase))
                    {
                        result.HasCloudHistory = true;
                        result.DamagedReceipt = true;
                        continue;
                    }
                    if (backup && !File.Exists(ReceiptPath(receipt.Name))) result.DamagedReceipt = true;
                    if (receipt.Owner == null)
                    {
                        // A prior guest receipt cannot reopen a note whose current owner receipt is unavailable.
                        if (backup) result.HasCloudHistory = true;
                        else if (!IsCloudNoteName(receipt.Name)) AddOwnership(result.Receipts, receipt.Name, null);
                    }
                    else if (Guid.TryParse(receipt.Owner, out var id))
                    {
                        result.HasCloudHistory = true;
                        AddOwnership(result.Receipts, receipt.Name, id.ToString("D"));
                    }
                    else { result.HasCloudHistory = true; result.DamagedReceipt = true; }
                }
            foreach (var entry in result.Receipts) AddOwnership(result.Owners, entry.Key, entry.Value);

            if (Directory.Exists(Root))
                foreach (var directory in Directory.EnumerateDirectories(Root))
                {
                    if (!Guid.TryParse(Path.GetFileName(directory), out var id)) continue;
                    result.HasCloudHistory = true;
                    foreach (var stateFile in AccountStateFiles(directory))
                    foreach (var file in new[] { stateFile, stateFile + ".bak" })
                    {
                        var state = ReadOwnershipEvidence<CloudState>(file);
                        if (state?.Notes == null) continue;
                        foreach (var entry in state.Notes)
                        {
                            var note = entry.Value;
                            // Merely discovering a local file during a scan is not evidence of account ownership.
                            if (note != null && (note.Revision > 0 || note.Pending != null || note.IncomingHash != null) &&
                                !(note.LocalRecoveryCopy && IsRecoveredLocal(result, entry.Key)))
                                AddOwnership(result.Owners, entry.Key, id.ToString("D"));
                        }
                    }
                }
            return result;
        }

        private static T ReadOwnershipEvidence<T>(string path) where T : class
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                    return JsonConvert.DeserializeObject<T>(reader.ReadToEnd());
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is JsonException)
            {
                Program.LogError(error);
                return null;
            }
        }

        private static bool HasHistoryFile(string path) => File.Exists(path) || File.Exists(path + ".bak") || Directory.Exists(path);

        private static IEnumerable<string> AccountStateFiles(string accountDirectory)
        {
            yield return Path.Combine(accountDirectory, "sync.json");
            string folders = Path.Combine(accountDirectory, "directories");
            if (Directory.Exists(folders))
                foreach (var directory in Directory.EnumerateDirectories(folders))
                    yield return Path.Combine(directory, "sync.json");
        }

        internal static void MigrateLegacyLocalNotes()
        {
            if (Storage.Incognito) return;
            lock (ownershipLock)
            {
                bool writing = false;
                try
                {
                    string directory = CurrentNotesDirectory;
                    if (!Directory.Exists(directory) || !Directory.Exists(Root)) return;
                    bool markerExists = LegacyEvidenceExists(OwnershipHistoryFile);
                    if (!markerExists && LegacyEvidenceExists(OwnershipHistoryFile + ".bak")) return;
                    string marker = markerExists ? File.ReadAllText(OwnershipHistoryFile) : null;
                    var migration = marker == null || marker == "1" ? null :
                        JsonConvert.DeserializeObject<LegacyNoteMigration>(marker);
                    if (migration != null && migration.Directories.Contains(directory, StringComparer.OrdinalIgnoreCase)) return;

                    string backup = OwnersFile + ".bak";
                    bool hasLedger = LegacyEvidenceExists(OwnersFile);
                    if (hasLedger && !IsReadableLegacyOwnerMap(OwnersFile) ||
                        LegacyEvidenceExists(backup) && (!hasLedger || !IsReadableLegacyOwnerMap(backup)) ||
                        !HasReadableLegacySyncState(out bool hasState, out bool hasTrackedNotes)) return;
                    var snapshot = LoadOwnership();
                    if (snapshot.Owners.Values.Any(owner => owner == string.Empty) || snapshot.DamagedReceipt) return;
                    if ((!hasLedger && (!hasState || hasTrackedNotes)) || (hasLedger && snapshot.LegacyOwners.Count == 0)) return;
                    if (migration == null)
                    {
                        // A bare marker is also written on a fresh account login. Only an earlier
                        // migration wrote the reserved local owner to both copies of the ledger.
                        if (markerExists && (marker != "1" || !snapshot.LegacyOwners.ContainsValue(LocalOnlyOwner) ||
                            ReadOwnershipEvidence<Dictionary<string, string>>(backup)?.ContainsValue(LocalOnlyOwner) != true)) return;
                        if (!markerExists && LegacyEvidenceExists(ReceiptsDirectory)) return;
                        migration = new LegacyNoteMigration { CutoffUtc = markerExists
                            ? File.GetLastWriteTimeUtc(OwnershipHistoryFile) : DateTime.UtcNow };
                    }
                    // Keep the guest view closed when account credentials are damaged or inaccessible.
                    ReadSession();
                    foreach (var name in Directory.GetFiles(directory, "*.rtf").Select(Path.GetFileName))
                        if (IsNoteName(name) && !snapshot.Owners.ContainsKey(name) &&
                            Storage.NoteCreationTimeFromName(name) <= migration.CutoffUtc)
                            snapshot.Owners.Add(name, LocalOnlyOwner);

                    writing = true;
                    if (snapshot.Owners.ContainsValue(LocalOnlyOwner))
                    {
                        string ledger = JsonConvert.SerializeObject(snapshot.Owners.Where(pair => pair.Value != null)
                            .ToDictionary(pair => pair.Key, pair => pair.Value));
                        // Persist both copies before marking the upgrade complete. A rollback to
                        // the legacy client also respects these reservations on either copy.
                        Storage.Write(OwnersFile, temp => File.WriteAllText(temp, ledger), keepBackup: false);
                        Storage.Write(backup, temp => File.WriteAllText(temp, ledger), keepBackup: false);
                    }
                    migration.Directories.Add(directory);
                    Storage.WriteText(OwnershipHistoryFile, JsonConvert.SerializeObject(migration));
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                    error is InvalidDataException || error is CryptographicException || error is JsonException)
                {
                    Program.LogError(error);
                }
                finally { if (writing) ownership = null; }
            }
        }

        private static bool IsReadableLegacyOwnerMap(string path)
        {
            var entries = ReadOwnershipEvidence<Dictionary<string, string>>(path);
            return entries != null && entries.All(pair => IsNoteName(pair.Key) && Guid.TryParse(pair.Value, out _));
        }

        private static bool LegacyEvidenceExists(string path)
        {
            try { File.GetAttributes(path); return true; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        private static bool HasReadableLegacySyncState(out bool hasState, out bool hasTrackedNotes)
        {
            hasState = hasTrackedNotes = false;
            foreach (var directory in Directory.EnumerateDirectories(Root))
            {
                if (!Guid.TryParse(Path.GetFileName(directory), out _)) continue;
                var states = AccountStateFiles(directory).ToList();
                foreach (var state in states)
                {
                    bool original = state == states[0];
                    if (!LegacyEvidenceExists(state))
                    {
                        if (original && states.Count > 1 && !LegacyEvidenceExists(state + ".bak")) continue;
                        return false;
                    }
                    foreach (var path in new[] { state, state + ".bak" })
                    {
                        if (!LegacyEvidenceExists(path)) continue;
                        var document = ReadOwnershipEvidence<JObject>(path);
                        var notes = document?.GetValue("Notes", StringComparison.OrdinalIgnoreCase) as JObject;
                        if (notes == null ||
                            document.ToObject<CloudState>().Notes.Any(pair => !IsNoteName(pair.Key) || pair.Value == null)) return false;
                        hasState |= original;
                        hasTrackedNotes |= notes.HasValues;
                    }
                }
            }
            return true;
        }

        private static bool IsNoteName(string name) =>
            !string.IsNullOrEmpty(name) && name.EndsWith(".rtf", StringComparison.OrdinalIgnoreCase) &&
            name.IndexOfAny(InvalidNoteNameChars) < 0;

        private static bool IsCloudNoteName(string name) =>
            name != null && name.StartsWith("cloud-", StringComparison.OrdinalIgnoreCase) && name.Length >= 46 &&
            Guid.TryParseExact(name.Substring(6, 36), "D", out _);

        private static void AddOwnership(Dictionary<string, string> evidence, string name, string owner)
        {
            if (!IsNoteName(name)) return;
            if (!evidence.TryGetValue(name, out var previous) || previous == null) evidence[name] = owner;
            else if (owner != null && owner != previous) evidence[name] = string.Empty;
        }

        private static string ReceiptPath(string name) =>
            Path.Combine(ReceiptsDirectory, Hash(Encoding.UTF8.GetBytes(name.ToUpperInvariant())) + ".json");

        private static void SaveReceipt(OwnershipSnapshot snapshot, string name, string owner)
        {
            if (snapshot.Receipts.TryGetValue(name, out var present) && present == owner) return;
            Storage.WriteText(ReceiptPath(name), JsonConvert.SerializeObject(new OwnershipReceipt { Name = name, Owner = owner }));
            snapshot.Receipts[name] = owner;
            AddOwnership(snapshot.Owners, name, owner);
        }

        private static void EstablishCloudHistory(OwnershipSnapshot snapshot)
        {
            if (!snapshot.HasCloudHistory)
            {
                var notesDirectory = InitConfig.GetConfigValue("notesPath");
                if (Directory.Exists(notesDirectory))
                    foreach (var name in Directory.EnumerateFiles(notesDirectory, "*.rtf").Select(Path.GetFileName))
                        if (IsNoteName(name) && !IsCloudNoteName(name)) SaveReceipt(snapshot, name, null);
            }
            if (!File.Exists(OwnershipHistoryFile)) Storage.WriteText(OwnershipHistoryFile, "1");
            snapshot.HasCloudHistory = true;
        }

        private static bool AllowsExistingNote(OwnershipSnapshot snapshot, string name, string user) =>
            snapshot.Owners.TryGetValue(name, out var owner)
                ? owner == null || owner.Length != 0 && owner != LocalOnlyOwner &&
                    string.Equals(owner, user, StringComparison.OrdinalIgnoreCase)
                : !snapshot.HasCloudHistory && !IsCloudNoteName(name);

        private static string ActiveNotesAccount
        {
            get
            {
                return UserId == LocalOnlyOwner ? null : UserId;
            }
        }

        private static bool IsInCurrentNotesDirectory(string path, string name)
        {
            if (string.Equals(path, name, StringComparison.OrdinalIgnoreCase)) return true;
            if (!Path.IsPathRooted(path)) return false;
            string directory = Path.GetFullPath(Path.Combine(InitConfig.GetConfigValue("notesPath"), "."));
            return string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), directory, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool CanShow(string path)
        {
            try
            {
                string name = Path.GetFileName(path);
                if (!IsNoteName(name)) return false;
                if (ActiveNotesAccount != null) return IsInCurrentNotesDirectory(path, name)
                    && CloudSync.Current?.IsTombstonedFile(name) != true;
                lock (ownershipLock) return IsRecoveredLocal(Ownership, name) || AllowsExistingNote(Ownership, name, UserId);
            }
            catch (Exception e) { Program.LogError(e); return false; }
        }
        private static bool IsRecoveredLocal(OwnershipSnapshot snapshot, string name) =>
            snapshot.Owners.TryGetValue(name, out var owner) && owner == LocalOnlyOwner;

        internal static bool IsRecoveredLocal(string path)
        {
            string name = Path.GetFileName(path);
            if (!IsNoteName(name)) return false;
            lock (ownershipLock) return IsRecoveredLocal(Ownership, name);
        }

        internal static bool BelongsTo(string path, string user)
        {
            string name = Path.GetFileName(path);
            if (!IsNoteName(name)) return false;
            string activeAccount = ActiveNotesAccount;
            if (activeAccount != null)
                return string.Equals(activeAccount, user, StringComparison.OrdinalIgnoreCase) && IsInCurrentNotesDirectory(path, name);
            lock (ownershipLock) return AllowsExistingNote(Ownership, name, user);
        }

        internal static bool HasDifferentRecordedOwner(string name, string user)
        {
            lock (ownershipLock)
                return Ownership.Owners.TryGetValue(Path.GetFileName(name), out var owner) &&
                    owner != null && !string.Equals(owner, user, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool NoteFamilyExists(string path)
        {
            if (!Path.IsPathRooted(path)) path = Path.Combine(InitConfig.GetConfigValue("notesPath"), path);
            foreach (var suffix in Storage.NoteFileSuffixes)
            {
                try { File.GetAttributes(path + suffix); return true; }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return false;
        }

        // Bind a local edit before the RTF is committed, even while the account is offline or needs to sign in again.
        internal static void ClaimForLocalSave(string path)
        {
            if (Storage.Incognito) return;
            string name = Path.GetFileName(path);
            if (!IsNoteName(name)) throw new InvalidDataException("便签文件名无效。");
            lock (ownershipLock)
            {
                var snapshot = Ownership;
                if (UserId != null) { Claim(path, UserId); return; }
                if (IsRecoveredLocal(snapshot, name)) return;
                if (IsCloudNoteName(name) || snapshot.Owners.TryGetValue(name, out var owner) && owner != null ||
                    !AllowsExistingNote(snapshot, name, null) && NoteFamilyExists(path))
                    throw new InvalidOperationException("无法确认这张便签的归属，请使用原账号打开。");
                SaveReceipt(snapshot, name, null);
            }
        }
        internal static void Claim(string name, string user)
        {
            string path = name;
            name = Path.GetFileName(path);
            if (!IsNoteName(name)) throw new InvalidDataException("便签文件名无效。");
            user = Guid.Parse(user).ToString("D");
            if (user == LocalOnlyOwner) throw new InvalidOperationException("账号归属无效。");
            lock (ownershipLock)
            {
                var snapshot = Ownership;
                string activeAccount = ActiveNotesAccount;
                bool inCurrentDirectory = activeAccount != null &&
                    string.Equals(activeAccount, user, StringComparison.OrdinalIgnoreCase) && IsInCurrentNotesDirectory(path, name);
                if (activeAccount != null && !inCurrentDirectory)
                    throw new InvalidOperationException("只能同步当前账号保存目录中的便签。");
                if (!inCurrentDirectory && !AllowsExistingNote(snapshot, name, user) &&
                    (snapshot.Owners.ContainsKey(name) || NoteFamilyExists(path)))
                    throw new InvalidOperationException("无法确认这张便签属于当前账号，已暂停同步。");
                // The signed-in account has its own sync index for this directory. Keep any
                // older provenance so signing out or rolling back still uses that evidence.
                if (inCurrentDirectory && snapshot.Owners.TryGetValue(name, out var previousOwner) &&
                    previousOwner != null && previousOwner != user) return;
                EstablishCloudHistory(snapshot);
                SaveReceipt(snapshot, name, user);
                if (snapshot.LegacyOwners.TryGetValue(name, out var stored) && stored == user) return;
                var next = new Dictionary<string, string>(snapshot.LegacyOwners, StringComparer.OrdinalIgnoreCase) { [name] = user };
                foreach (var entry in snapshot.Owners)
                    if (!string.IsNullOrEmpty(entry.Value)) next[entry.Key] = entry.Value;
                Storage.WriteText(OwnersFile, JsonConvert.SerializeObject(next));
                foreach (var entry in next) snapshot.LegacyOwners[entry.Key] = entry.Value;
            }
        }
        internal static string Hash(byte[] data)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }
        private const int HashCacheCapacity = 1024;
        private static readonly object hashLock = new object();
        private static readonly Dictionary<string, (string Stamp, string Hash)> hashes =
            new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        internal static void ClearHashCache() { lock (hashLock) hashes.Clear(); }
        internal static void InvalidateHash(string path) {if(path!=null)lock(hashLock)hashes.Remove(Path.GetFullPath(path));}
        internal static string ContentHash(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        private static string CachedHash(string fullPath, string stamp)
        {
            lock (hashLock)
                return hashes.TryGetValue(fullPath, out var entry) && entry.Stamp == stamp ? entry.Hash : null;
        }

        internal static string FileHash(string path)
        {
            path = Path.GetFullPath(path);
            string before = QuickStamp(path);
            return CachedHash(path, before) ?? ComputeHash(path, before);
        }

        internal static Task<string> FileHashAsync(string path, string stamp, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            path = Path.GetFullPath(path);
            var cached = CachedHash(path, stamp);
            return cached != null ? Task.FromResult(cached) : Task.Run(() => ComputeHash(path, stamp), cancel);
        }

        private static string ComputeHash(string path, string before)
        {
            string hash = ContentHash(path);
            var metadata = Storage.Metadata(path);
            if (before != QuickStamp(path, metadata.ThemeId)) throw new IOException("便签正在保存，稍后继续同步。");
            hash += ":" + metadata.ThemeId;
            lock (hashLock)
            {
                // A sequential scan larger than the cache must not evict every hit for the next scan.
                if (hashes.Count < HashCacheCapacity || hashes.ContainsKey(path)) hashes[path] = (before, hash);
            }
            return hash;
        }
        internal static string QuickStamp(string path, int? theme = null)
        {
            var info=new FileInfo(path);
            return info.Exists ? SnapshotStamp(info, theme ?? Storage.Metadata(path).ThemeId) : "";
        }

        internal static string SnapshotStamp(FileInfo file, int theme) =>
            file.Length + ":" + file.LastWriteTimeUtc.Ticks + ":" + theme;
    }
}
