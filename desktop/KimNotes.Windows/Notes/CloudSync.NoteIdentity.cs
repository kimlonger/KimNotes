using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    internal sealed partial class CloudSync
    {
        // The account UUID is public metadata, not an encryption key. This reversible
        // mapping keeps note IDs account-scoped while letting a second PC reconstruct
        // the same file identity without a server change or a content comparison.
        private string MapNoteId(string id)
        {
            byte[] bytes = Guid.Parse(id).ToByteArray();
            using (var sha = SHA256.Create())
            {
                var mask = sha.ComputeHash(Encoding.ASCII.GetBytes("KimNotes note identity v1/" + Guid.Parse(Session.UserId).ToString("D")));
                mask[7] &= 0x0f;
                mask[8] &= 0x3f;
                for (int i = 0; i < bytes.Length; i++) bytes[i] ^= mask[i];
            }
            return new Guid(bytes).ToString("D");
        }

        private string IdentityOf(CloudRecord record) => record.LocalIdentity ?? MapNoteId(record.RemoteId);

        internal bool IsTombstonedFile(string name)
        {
            if (Session == null || state == null || !state.Notes.TryGetValue(name, out var record) || !record.Deleted)
                return false;
            return IdentityOf(record) == Storage.Metadata(PathOf(name)).SyncId;
        }

        private static bool IdentityStillMatches(string path, CloudRecord record) =>
            record.LocalIdentity == null || !File.Exists(path) || record.LocalIdentity == Storage.Metadata(path).SyncId;

        private static void WriteIdentity(string path, NoteMetadata metadata, string identity)
        {
            if (identity == metadata.SyncId) return;
            if (!File.Exists(path)) throw new IOException("便签位置已变化，稍后重新同步。");
            var latest = Storage.MetadataForUpdate(path);
            if (latest.SyncId != metadata.SyncId) throw new IOException("便签标识已变化，稍后重新同步。");
            latest.SyncId = identity;
            Storage.WriteText(path + ".meta.json", JsonConvert.SerializeObject(latest));
            metadata.SyncId = identity;
        }

        private static void FinishConflictIdentity(string path, CloudRecord record, NoteMetadata metadata)
        {
            if (metadata.SyncId == null || metadata.SyncId == record.PreviousConflictIdentity)
                WriteIdentity(path, metadata, record.LocalIdentity);
            record.PreviousConflictIdentity = null;
        }

        private readonly struct ScannedNote
        {
            internal readonly string Identity;
            private readonly int theme;
            private readonly long length, modified;

            internal ScannedNote(string path)
            {
                var file = new FileInfo(path + ".meta.json");
                length = file.Length;
                modified = file.LastWriteTimeUtc.Ticks;
                var metadata = JsonConvert.DeserializeObject<NoteMetadata>(File.ReadAllText(file.FullName));
                Identity = metadata?.SyncId;
                theme = metadata?.ThemeId ?? 0;
            }

            // Only the initial stamp can use the scan. Writes, retries and post-hash
            // checks must still use fresh on-disk metadata.
            internal int? CurrentTheme(string path, CloudRecord record)
            {
                if (Identity == null || Identity != record.LocalIdentity) return null;
                var file = new FileInfo(path + ".meta.json");
                if (!file.Exists || file.Length != length || file.LastWriteTimeUtc.Ticks != modified) return null;
                return theme;
            }
        }

        private static Dictionary<string, ScannedNote> ReadDirectoryIdentities(string directory, CancellationToken cancel)
        {
            // Storage.Metadata can restore backups and update evidence files. This worker only
            // reads the current sidecar. The UI reconciles missing, damaged or changed entries.
            var result = new Dictionary<string, ScannedNote>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in Directory.EnumerateFiles(directory, "*.rtf"))
            {
                cancel.ThrowIfCancellationRequested();
                ScannedNote note = default;
                try
                {
                    note = new ScannedNote(path);
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is JsonException)
                {
                    // Fall back to the normal recovery policy on the UI thread for this file.
                }
                result.Add(Path.GetFileName(path), note);
            }
            return result;
        }

        private async Task<(bool PullFirst, Dictionary<string, ScannedNote> Files)> DiscoverDirectoryNotes(CancellationToken cancel)
        {
            string directory = DirectoryPath, user = Session.UserId;
            var expectedState = state;
            void CheckDirectory()
            {
                CheckSyncAllowed(cancel);
                if (state != expectedState || Session?.UserId != user ||
                    !string.Equals(DirectoryPath, directory, StringComparison.OrdinalIgnoreCase))
                    throw new OperationCanceledException(cancel);
            }
            var snapshot = await Task.Run(() => ReadDirectoryIdentities(directory, cancel), cancel);
            CheckDirectory();
            var local = new Dictionary<string, NoteMetadata>(StringComparer.OrdinalIgnoreCase);
            var slice = Stopwatch.StartNew();
            foreach (var item in snapshot)
            {
                if (!CloudStore.BelongsTo(item.Key, user)) continue;
                var id = item.Value.Identity;
                if (id != null && state.Notes.TryGetValue(item.Key, out var prior) &&
                    prior.LocalIdentity == id && prior.PreviousConflictIdentity == null)
                    local.Add(item.Key, new NoteMetadata { SyncId = id });
                else
                {
                    string path = PathOf(item.Key);
                    if (File.Exists(path)) local.Add(item.Key, Storage.Metadata(path));
                }
                if (slice.ElapsedMilliseconds >= 10)
                {
                    await Task.Delay(1, cancel);
                    CheckDirectory();
                    slice.Restart();
                }
            }
            var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool changed = false;
            bool lookForRemote = false;
            // The same filename may now contain a different note (replacement, rename,
            // or a conflict copy). Keep the old remote identity available for reattachment.
            foreach (var item in local)
            {
                if (slice.ElapsedMilliseconds >= 10)
                {
                    await Task.Delay(1, cancel);
                    CheckDirectory();
                    slice.Restart();
                }
                if (!state.Notes.TryGetValue(item.Key, out var previous)) continue;
                if (heldPaths.Count != 0 && heldPaths.Contains(PathOf(item.Key))) continue;
                if (previous.PreviousConflictIdentity != null ||
                    previous.LocalIdentity != null && item.Value.SyncId != null && previous.LocalIdentity != item.Value.SyncId)
                {
                    string path = PathOf(item.Key);
                    if (!File.Exists(path) || Storage.Metadata(path).SyncId != item.Value.SyncId)
                        throw new IOException("便签标识已变化，稍后重新同步。");
                }
                if (previous.PreviousConflictIdentity != null)
                {
                    FinishConflictIdentity(PathOf(item.Key), previous, item.Value);
                    changed = true;
                }
                if (previous.LocalIdentity == null || !Guid.TryParseExact(item.Value.SyncId, "D", out var currentId) ||
                    previous.LocalIdentity == currentId.ToString()) continue;
                var spare = "cloud-" + previous.RemoteId + ".rtf";
                while (state.Notes.ContainsKey(spare) || CloudStore.NoteFamilyExists(PathOf(spare)))
                    spare = "cloud-" + previous.RemoteId + "-" + Guid.NewGuid().ToString("N") + ".rtf";
                state.Notes.Add(spare, previous);
                state.Notes.Remove(item.Key);
                changed = true;
            }
            var moved = state.Notes.Where(pair => !local.ContainsKey(pair.Key) && !pair.Value.DeleteRequested)
                .ToLookup(pair => IdentityOf(pair.Value), StringComparer.OrdinalIgnoreCase);
            // If Explorer copied the RTF and its sidecar, the known original keeps the identity.
            foreach (var name in local.Keys.OrderByDescending(key => state.Notes.ContainsKey(key))
                .ThenBy(key => key, StringComparer.OrdinalIgnoreCase))
            {
                if (slice.ElapsedMilliseconds >= 10)
                {
                    await Task.Delay(1, cancel);
                    CheckDirectory();
                    slice.Restart();
                }
                string path = PathOf(name);
                var metadata = local[name];
                state.Notes.TryGetValue(name, out var record);
                // A failed save can leave the sidecar locked. Reserve known IDs
                // without repairing or replacing them until the editor is ready.
                if (heldPaths.Contains(path) && (record != null || metadata.SyncId == null))
                {
                    if (record != null) occupied.Add(IdentityOf(record));
                    continue;
                }
                if (record == null || record.LocalIdentity != metadata.SyncId)
                {
                    if (!File.Exists(path)) continue;
                    metadata = Storage.Metadata(path);
                    if (local[name].SyncId != metadata.SyncId) throw new IOException("便签标识已变化，稍后重新同步。");
                }
                string id = Guid.TryParseExact(metadata.SyncId, "D", out var existing) ? existing.ToString() : null;
                if (id != null && (record == null || record.Revision == 0 && !record.LocalOnlyEmpty && record.Pending == null))
                    lookForRemote = true;
                if (id == null && record != null && !record.Deleted) id = IdentityOf(record);
                if (id == null || !occupied.Add(id))
                {
                    id = Guid.NewGuid().ToString();
                    occupied.Add(id);
                }
                WriteIdentity(path, metadata, id);
                if (record == null)
                {
                    var previous = moved[id].FirstOrDefault(entry => state.Notes.ContainsKey(entry.Key));
                    if (previous.Key != null)
                    {
                        record = previous.Value;
                        state.Notes.Remove(previous.Key);
                    }
                }
                if (record == null || record.Deleted && !record.DeleteRequested && record.Pending == null && IdentityOf(record) != id)
                    record = new CloudRecord { RemoteId = MapNoteId(id), CheckExistingHead = existing != Guid.Empty };
                if (!state.Notes.TryGetValue(name, out var current) || current != record || record.LocalIdentity != id)
                {
                    state.Notes[name] = record;
                    record.LocalIdentity = id;
                    changed = true;
                }
            }
            if (changed) Persist();
            return (lookForRemote, snapshot);
        }

        private bool AcceptMatchingHead(string path, CloudRecord record, JObject document, string localHash)
        {
            if (record.Deleted || record.DeleteRequested || record.Pending != null ||
                !state.Deferred.TryGetValue(record.RemoteId, out var head) || head.Value<string>("id") != record.RemoteId ||
                !ReadRevision(head, out long revision) || revision <= record.Revision ||
                head["deletedAt"] != null && head["deletedAt"].Type != JTokenType.Null ||
                !(head["document"] is JObject incoming)) return false;

            // The service stamps every stored document. All other properties, including
            // unknown fields, packed rich text, theme and exact attachment references, matter.
            if (incoming.Count - (incoming.Property("contentUpdatedAt") == null ? 0 : 1) != document.Count ||
                document.Properties().Any(property => !JToken.DeepEquals(property.Value, incoming[property.Name]))) return false;

            record.Revision = revision;
            record.LocalHash = localHash;
            record.CheckExistingHead = record.LocalOnlyEmpty = false;
            record.LastError = record.ErrorStamp = null;
            record.RetryableError = false;
            record.ConflictOf = head.Value<string>("conflictOf");
            CaptureSourceDevice(record, head);
            CaptureCreationTimes(record, head);
            CacheCreationTime(path, record);
            record.LocalStamp = CloudStore.QuickStamp(path);
            state.Deferred.Remove(record.RemoteId);
            Persist();
            return true;
        }

        private async Task<JObject> ReadCurrentHead(string id, CancellationToken cancel)
        {
            JObject result;
            try { result = await api.Json("/notes/" + id + "/versions", token: Session.Token, cancel: cancel); }
            catch (CloudApiException error) when (error.Status == 404 && error.Code == "not_found") { return null; }
            var head = (result["versions"] as JArray)?.First as JObject;
            if (head?.Value<string>("id") != id || !ReadRevision(head, out _))
                throw new IOException("云端便签版本无效，稍后重试。");
            return head;
        }

        // The released RichEdit exporter could acknowledge a file hash while
        // silently omitting WPF images. Check only unchanged, pre-upgrade files.
        private async Task CheckLegacyPictures(string path, CloudRecord record, CancellationToken cancel)
        {
            if (await CloudDocuments.HasNativePictures(path, cancel))
            {
                var head = record.Revision == 0 ? null : await ReadCurrentHead(record.RemoteId, cancel);
                if (head?["document"]?["attachments"]?.HasValues != true)
                {
                    // Use the normal optimistic upload. A newer cloud edit will
                    // produce a conflict copy instead of losing either document.
                    record.LocalHash = record.LocalStamp = null;
                    record.LocalOnlyEmpty = false;
                }
            }
            record.NativePicturesChecked = true;
        }

        private async Task ReloadCurrentNote(string path, CloudRecord record, CancellationToken cancel, string recoveredHash = null)
        {
            // A different account may have removed this file while our pull cursor
            // was already current. The history endpoint includes the current head.
            var head = await ReadCurrentHead(record.RemoteId, cancel);
            if (record.DeleteRequested || record.Pending != null || !FlushOpen()) return;
            if ((File.Exists(path) ? CloudStore.FileHash(path) : null) != recoveredHash)
                throw new IOException("本机便签已变化，稍后重新核对。");
            if (head == null || head.Value<long>("revision") < record.Revision)
                throw new IOException("未能取得这张便签的最新版本，稍后重试。");
            await Apply(head, cancel, true);
        }
    }
}
