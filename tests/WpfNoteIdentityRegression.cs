using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Documents;
using KimNotes.utils;
using KimNotes.Windows.Notes;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

internal static partial class WpfAccountSwitchRegression
{
    private sealed class IdentityServer : HttpMessageHandler
    {
        internal readonly Dictionary<string, Dictionary<string,JObject>> Accounts = new Dictionary<string,Dictionary<string,JObject>>();
        internal CloudSession User;
        internal bool Bootstrap;
        internal bool ThemeKeys;
        internal bool SupportsTombstones = true;
        internal bool DropNextPushResponse;
        internal int ReplayedOperations;
        internal int Pushes;
        private readonly Dictionary<string,List<JObject>> changes = new Dictionary<string,List<JObject>>();
        private readonly Dictionary<string, JObject> receipts = new Dictionary<string, JObject>();
        internal Dictionary<string,JObject> Notes
        {
            get
            {
                if (!Accounts.ContainsKey(User.UserId))
                {
                    Accounts[User.UserId] = new Dictionary<string,JObject>();
                    changes[User.UserId] = new List<JObject>();
                }
                return Accounts[User.UserId];
            }
        }

        internal void SetHead(JObject note)
        {
            Notes[(string)note["id"]] = note;
            changes[User.UserId].Add(note);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string path = request.RequestUri.AbsolutePath.Substring(CloudApi.Prefix.Length);
            var notes = Notes;
            var events = changes[User.UserId];
            object reply;
            if (path == "/config") reply = new { syncBootstrapVersion = Bootstrap ? 1 : 0,
                noteThemeVariantVersion = 1, noteThemeKeyVersion = ThemeKeys ? 1 : 0 };
            else if (path == "/auth/desktop/logout") reply = new { ok = true };
            else if (path == "/auth/me") reply = new { user = new { id = User.UserId } };
            else if (path == "/sync/bootstrap") reply = new {
                notes = notes.Values.Where(note => SupportsTombstones && request.RequestUri.Query.Contains("includeDeleted=true") || note["deletedAt"] == null).ToArray(),
                cursor = events.Count.ToString(), hasMore = false, includesDeleted = SupportsTombstones };
            else if (path == "/sync/pull")
            {
                string cursor = request.RequestUri.Query.Substring("?cursor=".Length).Split('&')[0];
                reply = new { changes = events.Skip(int.Parse(cursor)).ToArray(), cursor = events.Count.ToString(), hasMore = false };
            }
            else if (path.StartsWith("/notes/") && path.EndsWith("/versions"))
            {
                JObject head;
                if (!notes.TryGetValue(path.Split('/')[2], out head))
                    return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"code\":\"not_found\"}") };
                reply = new { versions = new[] { head } };
            }
            else if (path == "/sync/push")
            {
                var op = JObject.Parse(await request.Content.ReadAsStringAsync())["operations"].Single();
                if (!ThemeKeys && op["document"]?["themeKey"] != null)
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"code\":\"invalid_json\"}") };
                string key = User.UserId + "/" + (string)op["operationId"];
                JObject receipt;
                if (receipts.TryGetValue(key, out receipt))
                {
                    ReplayedOperations++;
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(receipt.ToString()) };
                }
                string id = (string)op["noteId"];
                JObject head;
                notes.TryGetValue(id, out head);
                long previous = head == null ? 0 : (long)head["revision"];
                bool conflict = previous != (long)op["baseRevision"] || (head != null && head["deletedAt"] != null);
                var next = JObject.FromObject(new { id = conflict ? Guid.NewGuid().ToString() : id,
                    revision = conflict ? 1 : previous + 1, createdAt = DateTime.UtcNow, document = op["document"] });
                if (conflict) next["conflictOf"] = id;
                if ((string)op["action"] == "delete") next["deletedAt"] = DateTime.UtcNow;
                SetHead(next);
                Pushes++;
                reply = new { results = new[] { new { status = conflict ? "conflict_copy" : "applied", note = next } } };
                receipts[key] = JObject.FromObject(reply);
                if (DropNextPushResponse)
                {
                    DropNextPushResponse = false;
                    throw new HttpRequestException("Test connection loss after server commit.");
                }
            }
            else throw new Exception("Unexpected identity fixture request: " + path);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JObject.FromObject(reply).ToString()) };
        }
    }

    private static void UseTestComputer(string root)
    {
        Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", root);
        InitConfig.InitSettings();
        InitConfig.SetConfigValue("notesPath", Path.Combine(root, "notes"));
        CloudStore.UserId = null;
    }

    // Pause the UI continuation after the worker has read the filesystem snapshot.
    private sealed class PausedScan : SynchronizationContext
    {
        private readonly BlockingCollection<Action> callbacks = new BlockingCollection<Action>();

        public override void Post(SendOrPostCallback callback, object value)
        {
            callbacks.Add(delegate { callback(value); });
        }

        private Action Next()
        {
            Action result;
            if (!callbacks.TryTake(out result, 10000)) throw new TimeoutException("No scan continuation was posted.");
            return result;
        }

        internal void Run(CloudSync sync, CancellationToken cancel, Action afterRead)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                var discover = typeof(CloudSync).GetMethod("DiscoverDirectoryNotes", BindingFlags.NonPublic | BindingFlags.Instance);
                var task = (Task)discover.Invoke(sync, new object[] { cancel });
                var commit = Next();
                afterRead();
                commit();
                while (!task.IsCompleted) Next()();
                task.GetAwaiter().GetResult();
            }
            finally { SetSynchronizationContext(previous); }
        }
    }

    private static void CheckDirectoryScanRaces(string root)
    {
        UseTestComputer(Path.Combine(root, "interrupted-scan"));
        var account = Identity('S');
        using (var sync = new CloudSync(new CloudApi(new IdentityServer { User = account }), false))
        {
            Wait(sync.SignIn(account));
            string dir = new NoteRepository().DirectoryPath;
            string file = Path.Combine(dir, "synthetic.rtf");
            File.WriteAllText(file, "{\\rtf1 Synthetic}");
            string sidecar = file + ".meta.json";
            using (var cancel = new CancellationTokenSource())
            {
                bool cancelled = false;
                try { new PausedScan().Run(sync, cancel.Token, cancel.Cancel); }
                catch (OperationCanceledException) { cancelled = true; }
                Check(cancelled && !File.Exists(sidecar) && !CloudStore.ReadState(account.UserId).Notes.ContainsKey("synthetic.rtf"),
                    "Cancelling after discovery leaves an unindexed file and its identity untouched.");
            }
            string first = Guid.NewGuid().ToString(), replacement = Guid.NewGuid().ToString();
            File.WriteAllText(sidecar, JObject.FromObject(new NoteMetadata { SyncId = first }).ToString());
            new PausedScan().Run(sync, CancellationToken.None, delegate {
                File.WriteAllText(sidecar, JObject.FromObject(new NoteMetadata { SyncId = replacement, ThemeId = 5 }).ToString());
            });
            Check(CloudStore.ReadState(account.UserId).Notes["synthetic.rtf"].LocalIdentity == replacement &&
                Storage.Metadata(file).ThemeId == 5, "A sidecar replaced after background discovery keeps the new identity and theme.");
            string removed = Path.Combine(dir, "removed.rtf");
            File.WriteAllText(removed, "{\\rtf1 Synthetic}");
            new PausedScan().Run(sync, CancellationToken.None, delegate { File.Delete(removed); });
            Check(!CloudStore.ReadState(account.UserId).Notes.ContainsKey("removed.rtf") && !File.Exists(removed + ".meta.json"),
                "A file removed during the scan acquires neither a record nor an orphaned sidecar.");
            File.Copy(sidecar, sidecar + ".bak", true);
            File.WriteAllText(sidecar, "{{broken");
            new PausedScan().Run(sync, CancellationToken.None, delegate {
                Check(File.ReadAllText(sidecar) == "{{broken", "The background scanner leaves backup recovery to the UI continuation.");
            });
            Check(Storage.Metadata(file).SyncId == replacement, "The UI continuation recovers the original note identity from backup.");
            Wait(sync.SignOut());
        }
    }

    private sealed class BusyEditor : ICloudNote
    {
        public string FilePath { get; set; }
        public bool IsImeComposing { get; set; }
        public bool SaveFailed, Discarded, Reloaded;
        public bool SaveCurrentNoteSafe() => !SaveFailed;
        public void Close() { }
        public void DiscardAndClose() => Discarded = true;
        public void ReloadCloud() => Reloaded = true;
    }

    private static void CheckIndependentSync(string root)
    {
        UseTestComputer(Path.Combine(root, "independent-sync"));
        var todoFolder = Directory.CreateDirectory(Path.Combine(root, "independent-todos"));
        InitConfig.SetConfigValue(InitConfig.TodoDirectoryKey, todoFolder.FullName);
        TodoStore.ReloadStorage();
        var account = Identity('P');
        var server = new AccountServer { Session = account, TodoSync = true };
        var repo = new NoteRepository();
        var editors = new List<BusyEditor>();
        using (var sync = new CloudSync(new CloudApi(server), false, () => editors))
        {
            Wait(sync.SignIn(account));
            var composing = new BusyEditor { FilePath = Save(repo, "Local before composition", false) };
            var locked = new BusyEditor { FilePath = Save(repo, "Locked file", false) };
            Wait(sync.SyncNow());
            var state = CloudStore.ReadState(account.UserId);
            string id = state.Notes[Path.GetFileName(composing.FilePath)].RemoteId;
            string deleted = state.Notes[Path.GetFileName(locked.FilePath)].RemoteId;
            string other = Guid.NewGuid().ToString();
            var incoming = new { title = "Remote", text = "Changed remotely", themeId = 1, attachments = new string[0] };
            server.RemotePage = new JArray(
                JObject.FromObject(new { id, revision = 2, document = incoming }),
                JObject.FromObject(new { id = deleted, revision = 2, deletedAt = DateTime.UtcNow }),
                JObject.FromObject(new { id = other, revision = 1, document = incoming }));
            server.RemoteCursor = "3";
            server.Titles.Clear();
            composing.IsImeComposing = locked.SaveFailed = true;
            var fresh = new BusyEditor { FilePath = Save(repo, "Pending editor", false), IsImeComposing = true };
            editors.AddRange(new[] { composing, locked, fresh });
            Save(repo, "Healthy note", false);
            int pushes = server.TodoPushes;
            TodoStore.Add("Due task", DateTime.Now, null, null);
            using (File.Open(locked.FilePath + ".meta.json", FileMode.Open, FileAccess.Read, FileShare.None))
                Wait(sync.SyncNow());
            state = CloudStore.ReadState(account.UserId);
            Check(server.Titles.SequenceEqual(new[] { "Healthy note" }) && server.TodoPushes == pushes + 1 &&
                File.Exists(Path.Combine(repo.DirectoryPath, "cloud-" + other + ".rtf")),
                "An IME and a failed save do not block other uploads, downloads or todos.");
            Check(state.Deferred.ContainsKey(id) && state.Deferred.ContainsKey(deleted) && state.Cursor == "3" &&
                !composing.Reloaded && !locked.Discarded && File.Exists(locked.FilePath) &&
                repo.ReadPreview(composing.FilePath).Contains("Local before composition") && !CloudSync.FlushOpen(),
                "Deferred changes survive the pull cursor and the full-save barrier still blocks an account switch.");
            composing.IsImeComposing = fresh.IsImeComposing = false;
            Wait(sync.SyncNow());
            Check(composing.Reloaded && !locked.Discarded && repo.ReadPreview(composing.FilePath).Contains("Changed remotely")
                && server.Titles.Count(t => t == "Pending editor") == 1, "A released editor resumes without waiting for a locked peer.");
            locked.SaveFailed = false;
            Wait(sync.SyncNow());
            Check(locked.Discarded && !File.Exists(locked.FilePath) && CloudStore.ReadState(account.UserId).Deferred.Count == 0 &&
                server.Titles.Count == 2, "Only a safe target accepts the deferred delete and previous uploads are not replayed.");
        }
    }

    private static void CheckConvergingEdit(string root, string difference)
    {
        UseTestComputer(Path.Combine(root, "converging-" + difference));
        var account = Identity('E');
        var server = new IdentityServer { User = account };
        var repo = new NoteRepository();
        using (var api = new CloudApi(server))
        using (var sync = new CloudSync(api, false))
        {
            Wait(sync.SignIn(account));
            string file = Save(repo, "Before", false);
            Wait(sync.SyncNow());
            var oldHead = server.Notes.Values.Single();
            string id = (string)oldHead["id"];
            repo.Save(file, new FlowDocument(new Paragraph(new Run("Same text"))), "Same text", Storage.Metadata(file));
            byte[] native = File.ReadAllBytes(file);
            var exported = CloudDocuments.Export(file, api, account, new CloudState(), delegate {}, CancellationToken.None, true);
            Wait(exported);
            var incoming = (JObject)exported.Result.DeepClone();
            incoming["contentUpdatedAt"] = DateTime.UtcNow;
            if (difference == "format")
            {
                var formatted = new FlowDocument(new Paragraph(new Bold(new Run("Same text"))));
                string other = Path.Combine(root, "formatted-fixture.rtf");
                using (var stream = File.Create(other))
                    new TextRange(formatted.ContentStart, formatted.ContentEnd).Save(stream, System.Windows.DataFormats.Rtf);
                var rich = CloudDocuments.Export(other, api, account, new CloudState(), delegate {}, CancellationToken.None, true);
                Wait(rich);
                Check((string)rich.Result["rtfGzip"] != (string)incoming["rtfGzip"], "The bold test fixture has different rich text.");
                incoming["rtfGzip"] = rich.Result["rtfGzip"].DeepClone();
            }
            if (difference == "attachment") incoming["attachments"] = new JArray(Guid.NewGuid().ToString());
            var remote = (JObject)oldHead.DeepClone();
            remote["revision"] = 2;
            remote["document"] = incoming;
            server.SetHead(remote);
            int writes = server.Pushes;
            Wait(sync.SyncNow());
            if (difference == "none")
            {
                var saved = CloudStore.ReadState(account.UserId).Notes[Path.GetFileName(file)];
                Check(server.Pushes == writes && server.Notes.Count == 1 && saved.RemoteId == id && saved.Revision == 2 &&
                    repo.VisibleFiles().Length == 1 && File.ReadAllBytes(file).SequenceEqual(native),
                    "A stale local revision with the same wire document adopts the cloud head and keeps the native RTF.");
                repo.Save(file, new FlowDocument(new Paragraph(new Run("After"))), "After", Storage.Metadata(file));
                server.DropNextPushResponse = true;
                Wait(sync.SyncNow());
                Check(CloudStore.ReadState(account.UserId).Notes[Path.GetFileName(file)].Pending != null,
                    "A lost push response leaves the exact operation on disk.");
                Wait(sync.SyncNow(true));
                Check(server.ReplayedOperations == 1 && server.Pushes == writes + 1 && server.Notes.Count == 1 &&
                    CloudStore.ReadState(account.UserId).Notes[Path.GetFileName(file)].Revision == 3,
                    "Retry replays the original operation once, with no duplicate version or note.");
            }
            else
            {
                Check(server.Pushes == writes + 1 && server.Notes.Count == 2 &&
                    server.Notes.Values.Any(note => (string)note["conflictOf"] == id) && repo.VisibleFiles().Length == 2,
                    "Matching text with different " + difference + " retains both versions as a real conflict.");
            }
            Wait(sync.SignOut());
        }
    }

    private static void CheckRepairAndReplay(string root)
    {
        UseTestComputer(Path.Combine(root, "repair-replay"));
        var account = Identity('P');
        var server = new IdentityServer { User = account };
        var repo = new NoteRepository();
        using (var sync = new CloudSync(new CloudApi(server), false))
        {
            Wait(sync.SignIn(account));
            string file = Save(repo, "Previous", false);
            Wait(sync.SyncNow());
            repo.Save(file, new FlowDocument(new Paragraph(new Run("Latest"))), "Latest", Storage.Metadata(file));
            Wait(sync.SyncNow());
            File.WriteAllText(file, "damaged");
            Check(NoteDocumentRtf.PreviewText(repo.Load(file)).Contains("Previous"), "A damaged file opens from backup offline.");
            repo.SaveMetadata(file, new NoteMetadata());
            Wait(sync.SyncNow());
            Check(server.Pushes == 2 && NoteDocumentRtf.PreviewText(repo.Load(file)).Contains("Latest") &&
                repo.ReadLocalVersions(file).Length != 0, "Automatic backup recovery preserves the cloud head and a local recovery point.");

            File.WriteAllText(Path.Combine(repo.DirectoryPath, "broken.rtf"), "not an RTF");
            repo.Save(file, new FlowDocument(new Paragraph(new Run("Pending"))), "Pending", Storage.Metadata(file));
            server.DropNextPushResponse = true;
            Wait(sync.SyncNow());
            Check(server.Pushes == 3, "An invalid file cannot block the other upload.");
            sync.DeleteFile(file);
            Wait(sync.SyncNow(true));
            var record = CloudStore.ReadState(account.UserId).Notes[Path.GetFileName(file)];
            Check(server.ReplayedOperations == 1 && server.Pushes == 4 && record.Deleted &&
                !record.DeleteRequested && record.Pending == null && !File.Exists(file),
                "A retry acknowledges the original write and sends the queued deletion in the same sync.");
        }
    }

    private sealed class MetadataCounter : DefaultContractResolver
    {
        internal int Reads;
        protected override JsonObjectContract CreateObjectContract(Type type)
        {
            var contract = base.CreateObjectContract(type);
            if (type == typeof(NoteMetadata))
                contract.OnDeserializedCallbacks.Add((value, context) => Interlocked.Increment(ref Reads));
            return contract;
        }
    }

    private static void CheckLargeHashCache(string root, MetadataCounter counter)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "large-cache")).FullName;
        string[] paths = Enumerable.Range(0, 1030).Select(i => Path.Combine(folder, i + ".rtf")).ToArray();
        CloudStore.ClearHashCache();
        foreach (var path in paths)
        {
            File.WriteAllText(path, @"{\rtf1 note}");
            File.WriteAllText(path + ".meta.json", "{\"ThemeId\":3}");
            CloudStore.FileHash(path);
        }
        counter.Reads = 0;
        foreach (var path in paths)
            CloudStore.FileHashAsync(path, CloudStore.QuickStamp(path, 3), CancellationToken.None).GetAwaiter().GetResult();
        Check(counter.Reads <= 6, "Scanning 1,030 notes again does not discard the first 1,024 cached hashes.");
        File.AppendAllText(paths[0], " ");
        Check(CloudStore.FileHash(paths[0]) == CloudStore.ContentHash(paths[0]) + ":3",
            "A full cache still detects a changed note and returns its current hash.");
        CloudStore.ClearHashCache();
    }

    private static void CheckIdleSync(string root)
    {
        var profile = Path.Combine(root, "idle-sync");
        // Exercise long ownership receipts on hosts where Windows permits long paths.
        if (Environment.OSVersion.Version.Build >= 14393 && Equals(1, Microsoft.Win32.Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", 0)))
        {
            profile = Path.Combine(profile, new string('x', Math.Max(1, 188 - profile.Length)));
            var file = Path.Combine(profile, "write-test", new string('a', 72) + ".json");
            Storage.WriteText(file, "before");
            Storage.WriteText(file, "after");
            Check(file.Length >= 260 && File.ReadAllText(file) == "after" && File.ReadAllText(file + ".bak") == "before",
                "A long profile path supports atomic writes, reads and backups.");
        }
        UseTestComputer(profile);
        var server = new IdentityServer { User = Identity('I') };
        var repo = new NoteRepository();
        using (var sync = new CloudSync(new CloudApi(server), false))
        {
            Wait(sync.SignIn(server.User));
            const int count = 10;
            string file = null;
            for (int i = 0; i < count; ++i) file = Save(repo, "idle " + i, false);
            Wait(sync.SyncNow());
            Check(server.Pushes == count, "Seed each test note once.");
            var original = JsonConvert.DefaultSettings;
            var counter = new MetadataCounter();
            int changed = 0, progress = 0;
            sync.Changed += () => ++changed;
            sync.NoteProgress += () => ++progress;
            try
            {
                JsonConvert.DefaultSettings = () => new JsonSerializerSettings { ContractResolver = counter };
                Wait(sync.SyncNow());
                Check(counter.Reads == count && changed <= 2 && progress == 0 && server.Pushes == count,
                    "Warm sync reads metadata once per unchanged note without per-note events or pushes.");
                CloudStore.ClearHashCache();
                changed = counter.Reads = 0;
                Wait(sync.SyncNow());
                Check(counter.Reads == count * 2 && changed <= 2 && progress == 0 && server.Pushes == count,
                    "Cold sync verifies each file after hashing without redundant metadata reads.");
                CheckLargeHashCache(root, counter);
            }
            finally { JsonConvert.DefaultSettings = original; }

            var meta = Storage.Metadata(file);
            meta.ThemeId = 3;
            repo.SaveMetadata(file, meta);
            Wait(sync.SyncNow());
            Check(server.Pushes == count + 1 && progress == 2 &&
                server.Notes.Values.Count(n => n["document"].Value<int>("themeId") == 3) == 1,
                "A sidecar-only theme change uploads once and reports progress for that note only.");
            var oldStamp = CloudStore.QuickStamp(file);
            CloudStore.ClearHashCache();
            File.AppendAllText(file, " ");
            bool refused = false;
            try { Wait(CloudStore.FileHashAsync(file, oldStamp, CancellationToken.None)); }
            catch (IOException) { refused = true; }
            Check(refused, "A file changed between scan and hash cannot be cached against its old stamp.");
        }
    }

    private static void CheckThemeRoundTrip(string root)
    {
        var server = new IdentityServer { User = Identity('T'), Bootstrap = true, ThemeKeys = true };
        var repo = new NoteRepository();
        UseTestComputer(Path.Combine(root, "theme-one"));
        using (var sync = new CloudSync(new CloudApi(server), false))
        {
            Wait(sync.SignIn(server.User));
            foreach (int id in new[] { 14, 15 })
            {
                string file = Save(repo, "Theme " + id, false);
                repo.SaveMetadata(file, new NoteMetadata { ThemeId = id });
            }
            Wait(sync.SyncNow());
            Check(server.Pushes == 2 && server.Notes.Values.Any(n => (string)n["document"]["themeKey"] == "ink-gray") &&
                server.Notes.Values.Any(n => (string)n["document"]["themeKey"] == "plain-paper"),
                "The uploader sends independent ink-gray and plain-paper keys.");
            Wait(sync.SignOut());
        }
        UseTestComputer(Path.Combine(root, "theme-two"));
        using (var sync = new CloudSync(new CloudApi(server), false))
        {
            Wait(sync.SignIn(server.User));
            var files = repo.VisibleFiles().ToDictionary(f => Storage.Metadata(f).ThemeId);
            Check(files.Count == 2 && files.ContainsKey(14) && files.ContainsKey(15) && server.Pushes == 2,
                "A second computer restores both exact themes without echo uploads.");
            var dark = server.Notes.Values.Single(n => (string)n["document"]["themeKey"] == "ink-gray");
            string id = (string)dark["id"];
            var future = (JObject)dark.DeepClone();
            future["revision"] = 2;
            future["document"]["themeKey"] = "future-2030";
            server.SetHead(future);
            Wait(sync.SyncNow());
            var meta = Storage.Metadata(files[14]);
            Check(meta.ThemeId == 9 && meta.UnknownThemeKey == "future-2030",
                "A future dark theme displays with the compatible night palette.");
            repo.Save(files[14], new FlowDocument(new Paragraph(new Run("New text"))), "New text", new NoteMetadata { ThemeId = 9 });
            Wait(sync.SyncNow());
            Check((string)server.Notes[id]["document"]["themeKey"] == "future-2030" && server.Pushes == 3,
                "Editing text on a client that lacks a theme preserves the original key.");
            repo.SaveMetadata(files[14], new NoteMetadata { ThemeId = 14 });
            repo.SaveMetadata(files[15], new NoteMetadata { ThemeId = 11 });
            Wait(sync.SyncNow());
            Check((string)server.Notes[id]["document"]["themeKey"] == "ink-gray" &&
                server.Notes.Values.Any(n => (string)n["document"]["themeKey"] == "book") && server.Pushes == 5,
                "An explicit change replaces even a theme sharing the same fallback slot.");
            Wait(sync.SignOut());
        }
        UseTestComputer(Path.Combine(root, "theme-one"));
        var api = new CloudApi(server);
        string book;
        using (var sync = new CloudSync(api, false))
        {
            Wait(sync.SignIn(server.User));
            Check(repo.VisibleFiles().Select(f => Storage.Metadata(f).ThemeId).OrderBy(i => i).SequenceEqual(new[] { 11, 14 }) &&
                server.Pushes == 5, "The first computer accepts an explicit paper-to-book change without creating a conflict.");
            // A response gets lost, then an older backend is temporarily put back in service.
            string file = repo.VisibleFiles().Single(f => Storage.Metadata(f).ThemeId == 14);
            repo.Save(file, new FlowDocument(new Paragraph(new Run("Offline"))), "Offline", Storage.Metadata(file));
            server.DropNextPushResponse = true;
            Wait(sync.SyncNow());
            Func<JObject> pending = () => CloudStore.ReadState(server.User.UserId).Notes[Path.GetFileName(file)].Pending;
            var original = pending();
            server.ThemeKeys = false;
            Wait(sync.SyncNow(true));
            Wait(sync.SyncNow(true));
            Check(original != null && JToken.DeepEquals(original, pending()) && !api.SupportsThemeKeys &&
                server.Pushes == 6 && server.ReplayedOperations == 0,
                "A rollback preserves an unacknowledged theme operation byte-for-byte and suspends incompatible retries.");
            server.ThemeKeys = true;
            typeof(CloudApi).GetField("refreshConfigAfter", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(api, DateTime.MinValue);
            Wait(sync.SyncNow());
            Check(pending() == null && server.Pushes == 6 && server.ReplayedOperations == 1 && server.Notes.Count == 2,
                "A running client resumes the same operation after a backend upgrade without duplicate revisions.");
            book = repo.VisibleFiles().Single(f => Storage.Metadata(f).ThemeId == 11);
            Wait(sync.SignOut());
        }
        // Rediscover a directory from an older installation, without its per-device sync state.
        var legacy = Storage.Metadata(book);
        legacy.ThemeId = 1;
        UseTestComputer(Path.Combine(root, "theme-legacy"));
        Directory.CreateDirectory(repo.DirectoryPath);
        string copy = Path.Combine(repo.DirectoryPath, Path.GetFileName(book));
        File.Copy(book, copy);
        File.WriteAllText(copy + ".meta.json", JsonConvert.SerializeObject(legacy));
        using (var sync = new CloudSync(new CloudApi(server), false))
        {
            Wait(sync.SignIn(server.User));
            Check(repo.VisibleFiles().Length == 2 && server.Pushes == 6 && Storage.Metadata(copy).ThemeId == 11,
                "An older local book ID matches the keyed cloud theme without creating a duplicate.");
            Wait(sync.SignOut());
        }
    }

    private static void CheckCrossDeviceIdentity(string root)
    {
        var priorRoot = Environment.GetEnvironmentVariable("KIMNOTES_DATA_DIR");
        var settings = InitConfig.Snapshot();
        var a = Identity('A');
        var b = Identity('B');
        var server = new IdentityServer { User = a, Bootstrap = true };
        var repo = new NoteRepository();
        try
        {
            CheckIndependentSync(root);
            CheckThemeRoundTrip(root);
            CheckIdleSync(root);
            CheckDirectoryScanRaces(root);
            CheckRepairAndReplay(root);
            foreach (string difference in new[] { "none", "format", "attachment" }) CheckConvergingEdit(root, difference);
            UseTestComputer(Path.Combine(root, "device-one"));
            string idA, idB;
            using (var sync = new CloudSync(new CloudApi(server), false))
            {
                Wait(sync.SignIn(a));
                string first = Save(repo, "Same text", false);
                Save(repo, "Same text", false);
                Wait(sync.SyncNow());
                idA = CloudStore.ReadState(a.UserId).Notes[Path.GetFileName(first)].RemoteId;
                int created = server.Pushes;
                string renamed = Path.Combine(repo.DirectoryPath, "renamed.rtf");
                File.Move(first, renamed);
                File.Move(first + ".meta.json", renamed + ".meta.json");
                first = renamed;
                Wait(sync.SyncNow());
                Check(server.Pushes == created && CloudStore.ReadState(a.UserId).Notes["renamed.rtf"].RemoteId == idA,
                    "Renaming the note and sidecar keeps its original remote history.");
                server.User = b;
                Wait(sync.SignIn(b, confirmLocations: (account, locations) => locations));
                idB = CloudStore.ReadState(b.UserId).Notes[Path.GetFileName(first)].RemoteId;
                Check(idA != idB && server.Notes.Count == 2, "Two notes with identical text retain independent identities in each account.");
                Wait(sync.SignOut());
            }
            // Both accounts use their own server copy. Receiving A must not look like a fresh
            // local note when B subsequently downloads exactly the same source.
            foreach (bool bootstrap in new[] { true, false })
            {
                UseTestComputer(Path.Combine(root, bootstrap ? "device-two" : "legacy-service"));
                server.Bootstrap = bootstrap;
                server.User = a;
                using (var sync = new CloudSync(new CloudApi(server), false))
                {
                    Wait(sync.SignIn(a));
                    int uploads = server.Pushes;
                    server.User = b;
                    Wait(sync.SignIn(b, confirmLocations: (account, locations) => locations));
                    Check(server.Pushes == uploads && repo.VisibleFiles().Length == 2 && server.Notes.Count == 2,
                        "A second device reuses both account copies without uploads, bootstrap=" + bootstrap + ".");
                    Wait(sync.SignOut());
                }
            }
            UseTestComputer(Path.Combine(root, "device-three"));
            server.Bootstrap = true;
            server.User = a;
            using (var sync = new CloudSync(new CloudApi(server), false))
            {
                Wait(sync.SignIn(a));
                server.User = b; Wait(sync.SignIn(b, confirmLocations: (account, locations) => locations));
                server.User = a; Wait(sync.SignIn(a, confirmLocations: (account, locations) => locations));
                var tombstone = (JObject)server.Notes[idA].DeepClone();
                tombstone["revision"] = 2; tombstone["deletedAt"] = DateTime.UtcNow;
                server.SetHead(tombstone); Wait(sync.SyncNow());
                Check(repo.VisibleFiles().Length == 1, "An account deletion removes its visible file.");
                int uploads = server.Pushes;
                server.User = b; Wait(sync.SignIn(b, confirmLocations: (account, locations) => locations)); Wait(sync.SyncNow());
                Check(repo.VisibleFiles().Length == 2 && server.Notes[idB]["deletedAt"] == null,
                    "The other account restores its live copy even when its pull cursor is already current.");
                server.User = a; Wait(sync.SignIn(a, confirmLocations: (account, locations) => locations)); Wait(sync.SyncNow());
                Check(repo.VisibleFiles().Length == 1 && server.Pushes == uploads && server.Notes[idA]["deletedAt"] != null,
                    "Returning to the deleting account keeps its tombstone and does not recreate the note.");
                Wait(sync.SignOut());
            }
            foreach (bool tombstones in new[] { true, false })
            {
                UseTestComputer(Path.Combine(root, tombstones ? "fresh-account" : "old-bootstrap"));
                server.User = b;
                server.SupportsTombstones = tombstones;
                using (var sync = new CloudSync(new CloudApi(server), false))
                {
                    Wait(sync.SignIn(b));
                    int uploads = server.Pushes;
                    server.User = a; Wait(sync.SignIn(a, confirmLocations: (account, locations) => locations));
                    Check(repo.VisibleFiles().Length == 1 && server.Pushes == uploads,
                        "A new device respects the other account's older tombstone, bootstrap includes deleted=" + tombstones + ".");
                    Wait(sync.SignOut());
                }
            }
            server.SupportsTombstones = true;
            UseTestComputer(Path.Combine(root, "conflict-device"));
            server.Bootstrap = true;
            server.User = b;
            using (var sync = new CloudSync(new CloudApi(server), false))
            {
                Wait(sync.SignIn(b));
                string name = CloudStore.ReadState(b.UserId).Notes.Single(entry => entry.Value.RemoteId != idB).Key;
                string file = Path.Combine(repo.DirectoryPath, name);
                repo.Save(file, new FlowDocument(new Paragraph(new Run("A genuine offline edit"))), "A genuine offline edit", Storage.Metadata(file));
                server.User = a; Wait(sync.SignIn(a, confirmLocations: (account, locations) => locations)); Wait(sync.SyncNow());
                var conflict = server.Notes.Values.Single(note => note["conflictOf"] != null);
                var records = CloudStore.ReadState(a.UserId).Notes;
                var changed = records.Single(entry => entry.Value.RemoteId == (string)conflict["id"]);
                var original = records.Single(entry => entry.Value.RemoteId == (string)conflict["conflictOf"]);
                Check(changed.Value.LocalIdentity != original.Value.LocalIdentity &&
                    repo.ReadPreview(Path.Combine(repo.DirectoryPath, changed.Key)).Contains("A genuine offline edit") &&
                    repo.ReadPreview(Path.Combine(repo.DirectoryPath, original.Key)).Contains("Same text"),
                    "Divergent content retains both the original and the conflict copy with independent file identities.");
                int afterConflict = server.Pushes;
                Wait(sync.SyncNow());
                Check(afterConflict == server.Pushes, "A second sync does not upload either side of the resolved conflict again.");
                Wait(sync.SignOut());
                // Recreate the crash window between committing the cloud acknowledgement and
                // updating the local sidecar. Both remote IDs and both contents must survive.
                var saved = CloudStore.ReadState(a.UserId);
                saved.Notes[changed.Key].PreviousConflictIdentity = original.Value.LocalIdentity;
                CloudStore.SaveState(a.UserId, saved);
                string changedPath = Path.Combine(repo.DirectoryPath, changed.Key);
                var metadata = Storage.Metadata(changedPath);
                metadata.SyncId = original.Value.LocalIdentity;
                Storage.WriteText(changedPath + ".meta.json", JObject.FromObject(metadata).ToString());
                Wait(sync.SignIn(a)); Wait(sync.SyncNow());
                Check(afterConflict == server.Pushes && Storage.Metadata(changedPath).SyncId == changed.Value.LocalIdentity &&
                    CloudStore.ReadState(a.UserId).Notes[changed.Key].PreviousConflictIdentity == null,
                    "Restart completes an interrupted conflict-sidecar update without duplicating its cloud note.");
                Wait(sync.SignOut());
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", priorRoot);
            InitConfig.Restore(settings); CloudStore.UserId = null;
        }
    }
}
