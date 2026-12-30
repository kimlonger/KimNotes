using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using KimNotes;
using KimNotes.utils;
using KimNotes.Windows.Notes;
using Newtonsoft.Json.Linq;

internal static class WpfHistoryRegression
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int failures;

    private sealed class Server : HttpMessageHandler
    {
        internal string VerifiedUser;
        internal Func<HttpRequestMessage, Task<HttpResponseMessage>> Respond;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken cancel)
        {
            if (req.RequestUri.AbsolutePath.EndsWith("/auth/me"))
                return Task.FromResult(VerifiedUser == null ? Json(new JObject(), HttpStatusCode.ServiceUnavailable)
                    : Json(new JObject { { "user", new JObject { { "id", VerifiedUser } } } }));
            return Respond(req);
        }
    }

    private static HttpResponseMessage Json(JObject body, HttpStatusCode status = HttpStatusCode.OK)
    {
        return new HttpResponseMessage(status) { Content = new StringContent(body.ToString(), Encoding.UTF8, "application/json") };
    }
    private static Task<HttpResponseMessage> Timeout()
    {
        var request = new TaskCompletionSource<HttpResponseMessage>();
        request.SetCanceled();
        return request.Task;
    }
    private static T Field<T>(object owner, string name)
    {
        return (T)owner.GetType().GetField(name, Fields).GetValue(owner);
    }
    private static Task Call(object owner, string name, params object[] args)
    {
        return (Task)owner.GetType().GetMethod(name, Fields).Invoke(owner, args);
    }
    private static void Until(Func<bool> ready)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!ready())
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            if (DateTime.UtcNow > deadline) throw new TimeoutException("History fixture timed out.");
            Thread.Sleep(1);
        }
    }
    private static void Wait(Task task) { Until(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
    private static void Check(bool passed, string text)
    {
        Console.WriteLine((passed ? "PASS " : "FAIL ") + text);
        if (!passed) failures++;
    }
    private static CloudSession Account(char token)
    {
        return new CloudSession {
            UserId = Guid.NewGuid().ToString(), Token = new string(token, 43), SessionId = Guid.NewGuid().ToString(),
            ProtocolVersion = 2, RefreshToken = new string('r', 43), ExpiresUtc = DateTime.UtcNow.AddHours(1),
            RefreshExpiresUtc = DateTime.UtcNow.AddDays(1)
        };
    }
    private static JObject Snapshot(string id, int revision, string text)
    {
        return new JObject { { "id", id }, { "revision", revision }, { "document", new JObject { { "text", text } } } };
    }

    private static void CheckUploadCoalescing(string root)
    {
        var start = new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc);
        var schedule = new SyncSchedule();
        schedule.Begin(true);
        schedule.Saved(start);
        Check(!schedule.UploadDue(start.AddSeconds(29)) && schedule.UploadDue(start.AddSeconds(30)),
            "initial automatic upload still waits around 30 seconds after saving");
        schedule.Begin(true);
        Check(schedule.DeferRecentNoteUpload(start.AddSeconds(20), start) &&
            !schedule.UploadDue(start.AddSeconds(119)) && schedule.UploadDue(start.AddMinutes(2)),
            "a recently uploaded note becomes eligible at the two-minute boundary");
        schedule.Discovered(start.AddSeconds(40));
        Check(schedule.UploadDue(start.AddSeconds(70)),
            "a newly discovered change has a quiet-period deadline independent of other notes");
        schedule.Begin(true);
        schedule.WaitingForInput = true;
        schedule.Complete(start);
        Check(schedule.HasPendingUpload && !schedule.IsDue(start.AddSeconds(5)),
            "An active composition stays pending without repeatedly polling the service.");
        schedule.ResumeInput();
        Check(schedule.IsDue(start.AddSeconds(6)) && schedule.UploadDue(start.AddSeconds(6)),
            "Finishing input makes the skipped upload eligible on the next tick.");
        schedule.Complete(start, TimeSpan.FromSeconds(30));
        schedule.ResumeInput();
        Check(!schedule.IsDue(start.AddSeconds(7)), "Resuming input respects server retry delays.");

        CloudStore.ClearSession();
        InitConfig.SetConfigValue("notesPath", Path.Combine(root, "coalescing"));
        var workspace = new NoteWorkspace();
        var account = Account('j');
        var pushes = new List<JObject>();
        var revisions = new Dictionary<string, int>();
        bool failUpload = false;
        Func<Task> beforeConfirmation = null;
        int pulls = 0;
        Func<HttpRequestMessage, Task<HttpResponseMessage>> respond = async request =>
        {
            string route = request.RequestUri.AbsolutePath.Substring(CloudApi.Prefix.Length);
            if (route == "/config") return Json(new JObject());
            if (route == "/auth/desktop/refresh")
                return Json(JObject.FromObject(new
                {
                    user = new { id = account.UserId, email = "upload@example.invalid" },
                    token = account.Token,
                    refreshToken = account.RefreshToken,
                    sessionId = account.SessionId,
                    protocolVersion = 2,
                    expiresIn = 300,
                    refreshExpiresIn = 86400
                }));
            if (route == "/sync/pull")
            {
                pulls++;
                return Json(new JObject { { "changes", new JArray() }, { "cursor", "0" }, { "hasMore", false } });
            }
            if (route != "/sync/push") throw new InvalidOperationException("Unexpected route " + route);
            var body = JObject.Parse(await request.Content.ReadAsStringAsync());
            var operation = (JObject)body["operations"][0];
            pushes.Add((JObject)operation.DeepClone());
            if (failUpload) throw new HttpRequestException("fixture offline");
            if (beforeConfirmation != null) await beforeConfirmation();
            string id = operation.Value<string>("noteId");
            int revision;
            revisions.TryGetValue(id, out revision);
            revisions[id] = ++revision;
            return Json(new JObject { { "results", new JArray(new JObject
                {
                    { "status", "applied" }, { "note", Snapshot(id, revision, operation["document"].Value<string>("text")) }
                }) } });
        };
        Func<CloudSync> openSync = () => new CloudSync(new CloudApi(new Server
        {
            VerifiedUser = account.UserId, Respond = respond
        }), false, () => workspace.OpenNotes);
        Action<string, string> edit = (path, text) => workspace.Repository.Save(path,
            new FlowDocument(new Paragraph(new Run(text))), text, Storage.Metadata(path));

        string firstPath;
        string firstName;
        using (var sync = openSync())
        {
            Wait(sync.SignIn(account));
            var disposed = new CancellationTokenSource();
            var staleToken = disposed.Token;
            disposed.Dispose();
            Wait(Call(sync, "Synchronize", false, false, false, staleToken));
            Check(!sync.Busy && Field<SemaphoreSlim>(sync, "gate").CurrentCount == 1,
                "a token disposed while starting sync cannot hold the gate or leave the account busy");
            var window = workspace.New("close before autosave");
            window.Close();
            firstPath = window.FilePath;
            firstName = Path.GetFileName(firstPath);
            Check(!workspace.OpenNotes.Any() &&
                File.ReadAllText(firstPath).Contains("close before autosave") && pushes.Count == 0,
                "closing the last note flushes its text to disk before the background upload");
            Wait(Call(sync, "RunSync", true, false));
            var original = CloudStore.ReadState(account.UserId).Notes[firstName];
            Check(pushes.Count == 1 && original.LastNoteUploadUtc.HasValue &&
                sync.NoteStatus(firstName) == "已同步", "the closed note uploads normally and its confirmation is durable");

            edit(firstPath, "intermediate local draft");
            edit(firstPath, "latest local draft");
            var other = workspace.New("unrelated new note");
            other.Close();
            int pullsBefore = pulls;
            Wait(Call(sync, "RunSync", true, false));
            Check(pushes.Count == 2 && pushes[1]["document"].Value<string>("text") == "unrelated new note" &&
                pulls > pullsBefore && sync.NoteStatus(firstName) == "待同步",
                "automatic sync defers a recent edit without delaying another note or cloud pulls");
        }

        using (var restarted = openSync())
        {
            Wait(Call(restarted, "RunSync", true, false));
            Check(pushes.Count == 2 && File.ReadAllText(firstPath).Contains("latest local draft") &&
                restarted.NoteStatus(firstName) == "待同步", "reopening during the cooldown preserves both the deadline and latest draft");
        }
        var recoveredState = CloudStore.ReadState(account.UserId);
        recoveredState.Notes[firstName].LastNoteUploadUtc = DateTime.UtcNow.AddMinutes(-3);
        CloudStore.SaveState(account.UserId, recoveredState);
        using (var restarted = openSync())
        {
            Wait(Call(restarted, "RunSync", true, false));
            Check(pushes.Count == 3 && pushes[2]["document"].Value<string>("text") == "latest local draft" &&
                restarted.NoteStatus(firstName) == "已同步", "the due round sends only the latest coalesced content");

            var sent = new TaskCompletionSource<bool>();
            var confirm = new TaskCompletionSource<bool>();
            beforeConfirmation = () => { sent.TrySetResult(true); return confirm.Task; };
            edit(firstPath, "text currently being uploaded");
            var uploading = restarted.SyncNow();
            Until(() => sent.Task.IsCompleted || uploading.IsCompleted);
            Check(sent.Task.IsCompleted, "manual sync starts before the automatic deadline");
            beforeConfirmation = null;
            edit(firstPath, "final text kept while offline");
            confirm.SetResult(true);
            Wait(uploading);
            Check(pushes.Count == 4 && pushes[3]["document"].Value<string>("text") == "text currently being uploaded" &&
                restarted.NoteStatus(firstName) == "待同步", "confirmation marks only the sent contents and leaves later edits pending");

            failUpload = true;
            using (var exitBudget = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
                Wait(restarted.SyncBeforeExit(exitBudget.Token));

            var pending = CloudStore.ReadState(account.UserId).Notes[firstName].Pending;
            Check(pushes.Count == 5 && pending != null &&
                File.ReadAllText(firstPath).Contains("final text kept while offline") &&
                JObject.DeepEquals(pending, pushes[4]), "an unsuccessful exit upload keeps the exact operation and saved local text");
        }
        failUpload = false;
        using (var restarted = openSync())
        {
            Wait(Call(restarted, "RunSync", true, false));
            Check(pushes.Count == 6 && JObject.DeepEquals(pushes[4], pushes[5]) &&
                restarted.NoteStatus(firstName) == "已同步", "offline recovery reuses the durable operation ID and payload despite cooldown");
        }
    }

    [STAThread] private static int Main(string[] args)
    {
        Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", args[0]);
        InitConfig.InitSettings();
        var application = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var workspace = new NoteWorkspace();
        string guestPath = workspace.Repository.NewPath();
        Directory.CreateDirectory(Path.GetDirectoryName(guestPath));
        File.WriteAllText(guestPath, @"{\rtf1\ansi Previous local text}");
        workspace.Repository.Save(guestPath, new FlowDocument(new Paragraph(new Run("New local text"))), "New local text", new NoteMetadata());
        using (var panel = new NoteVersionsPanel(null, Path.GetFileName(guestPath), "Local fixture", NoteTheme.All[0], delegate { }, workspace))
        {
            var localTab = Field<Button>(panel, "localTab");
            var cloudTab = Field<Button>(panel, "cloudTab");
            var versions = Field<ListBox>(panel, "versions");
            var status = Field<TextBlock>(panel, "status");
            Wait(Call(panel, "LoadMore"));
            var preview = Field<RichTextBox>(panel, "preview").Document;
            Check(versions.Items.Count == 1 && Field<Button>(panel, "restore").IsEnabled &&
                AutomationProperties.GetItemStatus(localTab) == "已选中" && string.IsNullOrEmpty(status.Text) &&
                new TextRange(preview.ContentStart, preview.ContentEnd).Text.Contains("Previous local text"),
                "signing out still allows preview and restore of local versions without a displayed count");
            Wait(Call(panel, "SelectSource", false));
            Check(versions.Items.Count == 0 && AutomationProperties.GetItemStatus(cloudTab) == "已选中" && status.Text.Contains("登录后"),
                "signed-out cloud history shows sign-in guidance without exposing local entries");
            Wait(Call(panel, "SelectSource", true));
            Check(versions.Items.Count == 1 && Field<Button>(panel, "restore").IsEnabled,
                "switching back restores the local timeline and actions");
        }
        foreach (string suffix in Storage.NoteFileSuffixes) File.Delete(guestPath + suffix);
        var first = Account('a');
        var second = Account('b');
        const string filename = "history-test.rtf";
        string path = Path.Combine(InitConfig.GetConfigValue("notesPath"), filename);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, @"{\rtf1\ansi Original}");
        string id = Guid.NewGuid().ToString();
        var state = new CloudState();
        state.Notes[filename] = new CloudRecord { RemoteId = id, Revision = 1, LocalHash = CloudStore.FileHash(path) };
        CloudStore.SaveState(first.UserId, state);
        CloudStore.Claim(filename, first.UserId);
        var server = new Server();
        using (var sync = new CloudSync(new CloudApi(server), false))
        {
            Wait(sync.SignIn(first));
            // Start with the desktop copy from before another client restored an older version.
            // Deliver the server's resulting current snapshot via normal incremental pull.
            server.VerifiedUser = first.UserId;
            server.Respond = req => {
                if (req.RequestUri.AbsolutePath.EndsWith("/config")) return Task.FromResult(Json(new JObject()));
                if (!req.RequestUri.AbsolutePath.EndsWith("/sync/pull")) throw new InvalidOperationException("Unexpected sync route.");
                return Task.FromResult(Json(new JObject { { "changes", new JArray(Snapshot(id, 2, "Restored in browser")) },
                    { "cursor", "2" }, { "hasMore", false } }));
            };
            Wait(sync.SyncNow());
            server.VerifiedUser = null;
            Check(File.ReadAllText(path).Contains("Restored in browser") && CloudStore.ReadState(first.UserId).Notes[filename].Revision == 2,
                "normal desktop pull installs a version restored by another client into the existing local file");
            var older = Snapshot(id, 1, "old");
            older["document"]["attachments"] = new JArray(Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
            var current = Snapshot(id, 2, "current");
            using (var panel = new NoteVersionsPanel(sync, filename, "current", NoteTheme.All[0], delegate { }))
            {
                var status = Field<TextBlock>(panel, "status");
                var versions = Field<ListBox>(panel, "versions");
                server.Respond = req => Timeout();
                Wait(Call(panel, "LoadMore"));
                Check(status.Text.Contains("超时") && Field<Button>(panel, "more").IsEnabled &&
                    (string)Field<Button>(panel, "more").Content == "重试加载", "history timeout offers a working retry");
                server.Respond = req => req.RequestUri.AbsolutePath.EndsWith("/versions")
                    ? Task.FromResult(Json(new JObject { { "versions", new JArray(current, older) } })) : Timeout();
                Wait(Call(panel, "LoadMore"));
                Check(versions.Items.Count == 2, "retry loads both versions");
                versions.SelectedIndex = 1;
                Until(() => Field<CancellationTokenSource>(panel, "loading") == null);
                Check(status.Text.Contains("超时"), "an attachment timeout is visible alongside its text preview");
                versions.SelectedIndex = 0;
                Check(string.IsNullOrEmpty(status.Text), "selecting a healthy version clears the earlier preview error");
                versions.SelectedIndex = -1;
                var preview = Field<RichTextBox>(panel, "preview").Document;
                Check(string.IsNullOrWhiteSpace(new TextRange(preview.ContentStart, preview.ContentEnd).Text),
                    "clearing selection also clears the previous version's contents");
                versions.SelectedIndex = 1;
                Until(() => Field<CancellationTokenSource>(panel, "loading") == null);
                // An already confirmed operation bypasses the Yes/No dialog and is safe to retry.
                string operation = Guid.NewGuid().ToString();
                panel.GetType().GetField("operation", Fields).SetValue(panel, operation);
                server.Respond = req => Timeout();
                Wait(Call(panel, "RestoreVersion"));
                Check(status.Text.Contains("超时") && Field<string>(panel, "operation") == operation &&
                    (string)Field<Button>(panel, "restore").Content == "重试恢复", "restore timeout preserves its retry identity");
            }

            var restoreReply = new TaskCompletionSource<HttpResponseMessage>();
            bool sent = false;
            server.Respond = req => { sent = true; return restoreReply.Task; };
            var restore = sync.RestoreNoteVersion(filename, id, 2, 1, Guid.NewGuid().ToString(), CancellationToken.None);
            Until(() => sent);
            File.WriteAllText(path, @"{\rtf1\ansi Typed while restoring}");
            restoreReply.SetResult(Json(new JObject { { "results", new JArray(new JObject {
                { "status", "applied" }, { "note", Snapshot(id, 3, "old") } }) } }));
            Wait(restore);
            Check(restore.Result && File.ReadAllText(path).Contains("Typed while restoring") &&
                CloudStore.ReadState(first.UserId).Deferred.ContainsKey(id), "remote restore preserves edits made while waiting");

            var listReply = new TaskCompletionSource<HttpResponseMessage>();
            var imageReply = new TaskCompletionSource<HttpResponseMessage>();
            var secondAccountRequests = new List<string>();
            server.Respond = req => {
                if (req.Headers.Authorization.Parameter == second.Token)
                {
                    secondAccountRequests.Add(req.RequestUri.AbsolutePath);
                    return Task.FromResult(Json(new JObject(), HttpStatusCode.NotFound));
                }
                return req.RequestUri.AbsolutePath.EndsWith("/versions") ? listReply.Task : imageReply.Task;
            };
            var read = sync.ReadNoteVersions(filename, null, CancellationToken.None);
            var rich = sync.PreviewNoteVersion(filename, older, CancellationToken.None);
            Wait(sync.SignIn(second, confirmLocations: (account, locations) => locations));
            listReply.SetResult(Json(new JObject { { "code", "access_expired" } }, HttpStatusCode.Unauthorized));
            imageReply.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 0 }) });
            Until(() => read.IsCompleted && rich.IsCompleted);
            Check(read.Status != TaskStatus.RanToCompletion && rich.Status != TaskStatus.RanToCompletion && secondAccountRequests.Count == 0,
                "switching accounts discards the prior history and sends no version or attachment retries as the new user");
            var secondHistory = sync.ReadNoteVersions(filename, null, CancellationToken.None);
            Until(() => secondHistory.IsCompleted);
            Check(Array.IndexOf(workspace.Repository.VisibleFiles(), path) >= 0 && secondHistory.IsFaulted && secondAccountRequests.Count == 0,
                "the second account can see the shared local note while cloud history still requires its own synchronized record");
        }
        CheckUploadCoalescing(args[0]);
        GC.KeepAlive(application);
        return failures == 0 ? 0 : 1;
    }

}
