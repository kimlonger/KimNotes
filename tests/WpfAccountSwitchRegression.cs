using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KimNotes.utils;
using KimNotes.Windows.Notes;
using KimNotes.Windows.Runtime;
using KimNotes.Windows.Settings;
using Newtonsoft.Json.Linq;
using Forms = System.Windows.Forms;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
internal static partial class WpfAccountSwitchRegression
{
    private sealed class AccountServer : HttpMessageHandler
    {
        internal readonly List<string> Titles = new List<string>();
        internal int Images;
        internal bool TodoSync;
        internal int TodoPulls;
        internal int TodoPushes;
        internal byte[] LastImage;
        internal string ImageId;
        internal JObject Uploaded;
        internal JObject RemoteChange;
        internal JArray RemotePage;
        internal string RemoteCursor = "0";
        internal CloudSession Session;
        internal bool Revoked;
        internal int BrowserCodes;
        internal string Challenge;
        internal int RegistrationExchanges;
        internal string RegistrationChallenge;
        internal bool RejectRegistration;
        internal int AuthChecks;
        internal readonly List<string> Activity = new List<string>();
        internal int RefreshRequests;
        internal Func<JToken, Task> BeforePush;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            string path = request.RequestUri.AbsolutePath.Substring(CloudApi.Prefix.Length);
            if (request.Headers.TryGetValues("X-Kim-Note-Activity", out var values))
            {
                if (path != "/auth/me" || request.Method != HttpMethod.Get || request.Headers.Authorization == null)
                    throw new Exception("Unexpected activity header at " + path);
                Activity.Add(values.Single());
            }
            object reply;
            if (path == "/auth/desktop/logout") reply = new { ok = true };
            else if (path == "/config")
                reply = new { inlineImageAttachmentsVersion = 1, noteCreationTimeVersion = 1, todoSyncVersion = TodoSync ? 1 : 0 };
            else if (path == "/auth/desktop/refresh")
            {
                var body = JObject.Parse(await request.Content.ReadAsStringAsync());
                Guid requestId;
                if (request.Method != HttpMethod.Post || request.Headers.Authorization != null ||
                    body.Value<string>("refreshToken") != Session.RefreshToken ||
                    !Guid.TryParse(body.Value<string>("requestId"), out requestId))
                    throw new Exception("Unexpected desktop refresh exchange.");
                RefreshRequests++;
                if (Revoked)
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    {
                        Content = new StringContent("{\"code\":\"session_revoked\",\"message\":\"test refresh revoked\"}", Encoding.UTF8, "application/json")
                    };
                reply = new
                {
                    user = new { id = Session.UserId, email = Session.Email },
                    token = Session.Token, refreshToken = Session.RefreshToken, sessionId = Session.SessionId,
                    protocolVersion = 2, expiresIn = 300, refreshExpiresIn = 86400
                };
            }
            else if (path == "/auth/desktop-registration/consume")
            {
                var body = JObject.Parse(await request.Content.ReadAsStringAsync());
                string verifier = body.Value<string>("verifier");
                Guid deviceId;
                if (request.Method != HttpMethod.Post || request.RequestUri.Scheme != "https" ||
                    request.Headers.Authorization != null || body.Value<string>("code") != new string('R', 43) ||
                    verifier == null || verifier.Length != 43 || RegistrationChallenge != ComputeChallenge(verifier) ||
                    !Guid.TryParse(body.Value<string>("deviceId"), out deviceId) ||
                    string.IsNullOrWhiteSpace(body.Value<string>("deviceName")))
                    throw new Exception("Unexpected desktop registration exchange.");
                RegistrationExchanges++;
                if (RejectRegistration)
                    return new HttpResponseMessage(HttpStatusCode.BadRequest)
                    {
                        Content = new StringContent("{\"code\":\"expired\",\"message\":\"Expired fixture\"}", Encoding.UTF8, "application/json")
                    };
                reply = new
                {
                    user = new { id = Session.UserId, email = Session.Email },
                    token = Session.Token, refreshToken = Session.RefreshToken, sessionId = Session.SessionId,
                    protocolVersion = 2, expiresIn = 300, refreshExpiresIn = 86400
                };
            }
            else
            {
                if (request.Headers.Authorization == null || request.Headers.Authorization.Parameter != Session.Token)
                    throw new Exception("Unexpected credential at " + path);
                switch (path)
                {
                    case "/auth/browser-handoff":
                        if (request.Method != HttpMethod.Post) throw new Exception("A browser code must be requested with POST.");
                        Challenge = JObject.Parse(await request.Content.ReadAsStringAsync()).Value<string>("challenge");
                        BrowserCodes++;
                        reply = new { code = new string('C', 43) }; break;
                    case "/auth/me":
                        AuthChecks++;
                        if (Revoked) return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                            { Content = new StringContent("{\"code\":\"session_revoked\",\"message\":\"test session revoked\"}", Encoding.UTF8, "application/json") };
                        reply = new { user = new { id = Session.UserId } }; break;
                    case "/sync/pull":
                        var changes = RemotePage ?? new JArray();
                        RemotePage = null;
                        if (RemoteChange != null) { changes.Add(RemoteChange); RemoteChange = null; }
                        reply = new { changes, cursor = RemoteCursor, hasMore = false }; break;
                    case "/todos" when TodoSync && request.Method == HttpMethod.Get:
                        TodoPulls++;
                        reply = new { todos = new JArray() }; break;
                    case "/todos" when TodoSync && request.Method == HttpMethod.Post:
                        TodoPushes++;
                        reply = new { ok = true }; break;
                    case "/attachments":
                        Images++;
                        LastImage = await request.Content.ReadAsByteArrayAsync();
                        ImageId = Guid.NewGuid().ToString();
                        reply = new { id = ImageId }; break;
                    case "/sync/push":
                        var body = JObject.Parse(await request.Content.ReadAsStringAsync());
                        var op = body["operations"].Single();
                        if (BeforePush != null) await BeforePush(op);
                        Titles.Add((string)op["document"]["title"]);
                        if (op["document"]["attachments"].Any()) Uploaded = (JObject)op.DeepClone();
                        reply = new { results = new[] { new { status = "applied", note = new
                        {
                            id = (string)op["noteId"], revision = 1, createdAt = DateTime.UtcNow,
                            contentCreatedAt = (DateTime?)op["contentCreatedAt"]
                        } } } };
                        break;
                    default:
                        if (path == "/attachments/" + ImageId)
                            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(LastImage) };
                        throw new Exception("Unexpected request to " + path);
                }
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JObject.FromObject(reply).ToString(), Encoding.UTF8, "application/json") };
        }
    }

    private static CloudSession Identity(char key)
    {
        return new CloudSession { UserId = Guid.NewGuid().ToString(), Email = key + "@example.invalid",
            Token = new string(key, 43), ExpiresUtc = DateTime.UtcNow.AddHours(1),
            RefreshToken = new string(char.ToLowerInvariant(key), 43), RefreshExpiresUtc = DateTime.UtcNow.AddDays(5),
            SessionId = Guid.NewGuid().ToString(), ProtocolVersion = 2 };
    }

    private static async Task CheckClientActivity()
    {
        var server = new AccountServer { Session = Identity('A'), Revoked = true };
        string idPath = Path.Combine(Storage.Root, "client-activity.id");
        using (var api = new CloudApi(server))
        {
            InitConfig.SetConfigValue("checkBox3", "True");
            using (var request = new HttpRequestMessage())
                Check(NoteClientActivity.Attach(request, false) == null && !File.Exists(idPath),
                    "Incognito mode creates no local device ID.");
            InitConfig.SetConfigValue("checkBox3", "False");
            InitConfig.SetConfigValue("clientActivityEnabled", "False");
            using (var request = new HttpRequestMessage())
                Check(NoteClientActivity.Attach(request, true) == null && !File.Exists(idPath),
                    "An opted-out client omits the report.");
            InitConfig.SetConfigValue("clientActivityEnabled", "True");
            await api.Json("/config");
            try { await api.Json("/auth/me", token: server.Session.Token); }
            catch (CloudApiException error) when (error.Status == 401) { }
            server.Revoked = false;
            await api.Json("/auth/me", token: server.Session.Token);
            await api.Json("/auth/me", token: server.Session.Token);
            var version = NotesProcess.FileVersionOf(typeof(CloudApi).Assembly.Location);
            string build = version.ToString(version.Revision == 0 ? 3 : 4);
            string id = File.ReadAllText(idPath);
            Check(server.AuthChecks == 3 && server.Activity.Count == 2 && Guid.TryParseExact(id, "D", out _) &&
                server.Activity.All(value => value == id + ";" + build + ";portable"),
                "The desktop reports the running build on identity checks, retries a failed check and throttles successes.");
        }
    }

    private static void Wait(Task task)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!task.IsCompleted && DateTime.UtcNow < until) { Forms.Application.DoEvents(); Thread.Sleep(2); }
        if (!task.IsCompleted) throw new TimeoutException("Account switch timed out.");
        task.GetAwaiter().GetResult();
    }

    private static string Save(NoteRepository repo, string title, bool picture, DateTime? createdAtUtc = null)
    {
        var paragraph = new Paragraph(new Run(title));
        if (picture)
        {
            var pixels = Enumerable.Range(0, 32 * 16).Select(i => 0xff461400u + (uint)(i % 256)).ToArray();
            var bitmap = BitmapSource.Create(32, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 32 * 4);
            paragraph.Inlines.Add(new InlineUIContainer(new Image { Source = bitmap, Width = 32, Height = 16 }));
        }
        string path = repo.NewPath(createdAtUtc);
        repo.Save(path, new FlowDocument(paragraph), title, new NoteMetadata { CreatedAtUtc = createdAtUtc });
        return path;
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }

    private static async Task CheckProfileHandoff(CloudSync sync, AccountServer wire)
    {
        var website = new Uri("https://notes.example.invalid/");
        Uri entry = null;
        Task handoff = ProfileBrowserHandoff.Open(website, path => { entry = new Uri(website, path); return null; },
            sync.IssueBrowserProfileCode, sync.AccountLifetimeToken);
        Check(entry != null && entry.AbsolutePath == "/login/" && entry.Query == "?desktop=profile" &&
            !entry.Fragment.Contains(wire.Session.Token) && !entry.Fragment.Contains(wire.Session.RefreshToken),
            "The profile pencil opens the browser handshake without either desktop credential.");
        var fields = entry.Fragment.TrimStart('#').Split('&').Select(item => item.Split('=')).ToDictionary(item => item[0], item => item[1]);
        var host = "127.0.0.1:" + fields["port"];
        var challenge = new string('D', 43);
        var callback = "http://" + host + "/profile/" + fields["state"] + "?challenge=" + challenge;
        using (var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }))
        {
            using (var invalid = await browser.GetAsync(callback.Replace(fields["state"], "other-state")))
                Check(invalid.StatusCode == HttpStatusCode.BadRequest && wire.BrowserCodes == 0, "A mismatched callback state leaves the legitimate attempt open.");
            using (var request = new HttpRequestMessage(HttpMethod.Get, callback))
            {
                request.Headers.Host = "localhost:" + fields["port"];
                using (var invalid = await browser.SendAsync(request))
                    Check(invalid.StatusCode == HttpStatusCode.BadRequest && wire.BrowserCodes == 0, "Only the expected loopback Host can complete the request.");
            }
            using (var redirect = await browser.GetAsync(callback))
                Check(redirect.StatusCode == HttpStatusCode.Redirect && redirect.Headers.CacheControl.NoStore &&
                    redirect.Headers.Location == new Uri(website, "login/?desktop=profile#code=" + new string('C', 43)) &&
                    wire.Challenge == challenge && wire.BrowserCodes == 1,
                    "The valid callback requests one browser-bound code and redirects to the profile sign-in page.");
        }
        await handoff;
    }

    private static string ComputeChallenge(string verifier)
    {
        using (var hash = SHA256.Create())
            return Convert.ToBase64String(hash.ComputeHash(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static async Task CheckRegistrationHandoff(CloudSync sync, AccountServer wire)
    {
        var website = new Uri("https://notes.example.invalid/");
        using (var api = new CloudApi(wire))
        {
            using (var cancellation = new CancellationTokenSource())
            {
                Task abandoned = DesktopRegistrationHandoff.Open(website, path => null, api, sync, cancellation.Token);
                cancellation.Cancel();
                bool cancelled = false;
                try { await abandoned; } catch (OperationCanceledException) { cancelled = true; }
                Check(cancelled && sync.Session == null && wire.RegistrationExchanges == 0,
                    "Cancelling registration closes the pending callback without signing in.");
            }

            var rejectedWire = new AccountServer { Session = wire.Session, RejectRegistration = true };
            using (var rejectedApi = new CloudApi(rejectedWire))
            {
                Uri rejectedEntry = null;
                Task rejected = DesktopRegistrationHandoff.Open(website, path => { rejectedEntry = new Uri(website, path); return null; },
                    rejectedApi, sync, CancellationToken.None);
                var rejectedFields = rejectedEntry.Fragment.TrimStart('#').Split('&')
                    .Select(item => item.Split('=')).ToDictionary(item => item[0], item => item[1]);
                rejectedWire.RegistrationChallenge = rejectedFields["challenge"];
                var rejectedCallback = "http://127.0.0.1:" + rejectedFields["port"] + "/register/" + rejectedFields["state"] +
                    "?code=" + new string('R', 43);
                using (var browser = new HttpClient(new HttpClientHandler { UseProxy = false }))
                using (var fallback = await browser.GetAsync(rejectedCallback))
                {
                    var page = await fallback.Content.ReadAsStringAsync();
                    Check(fallback.StatusCode == HttpStatusCode.ServiceUnavailable && fallback.Headers.CacheControl.NoStore &&
                        page.Contains("注册成功") && page.Contains("用刚注册的邮箱和密码登录") && page.Contains("打开网页版便签") &&
                        page.Contains(new Uri(website, "notes/").AbsoluteUri) && !page.Contains("Expired fixture"),
                        "The failed automatic login provides a usable post-registration fallback.");
                }
                bool exchangeFailed = false;
                try { await rejected; } catch (CloudApiException) { exchangeFailed = true; }
                Check(exchangeFailed && rejectedWire.RegistrationExchanges == 1 && sync.Session == null,
                    "A rejected registration exchange leaves the desktop signed out.");
            }

            var siteFallbackWire = new AccountServer { Session = wire.Session, RejectRegistration = true };
            using (var siteFallbackApi = new CloudApi(siteFallbackWire))
            {
                Uri fallbackEntry = null;
                Task fallbackRegistration = DesktopRegistrationHandoff.Open(website,
                    path => { fallbackEntry = new Uri(website, path); return null; }, siteFallbackApi, sync, CancellationToken.None);
                var fallbackFields = fallbackEntry.Fragment.TrimStart('#').Split('&')
                    .Select(item => item.Split('=')).ToDictionary(item => item[0], item => item[1]);
                siteFallbackWire.RegistrationChallenge = fallbackFields["challenge"];
                var fallbackUrl = "http://127.0.0.1:" + fallbackFields["port"] + "/register/" + fallbackFields["state"] +
                    "?code=" + new string('R', 43) + "&result=site";
                using (var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }))
                using (var fallback = await browser.GetAsync(fallbackUrl))
                {
                    Check(fallback.StatusCode == HttpStatusCode.SeeOther && fallback.Headers.CacheControl.NoStore &&
                        fallback.Headers.Location == new Uri(website, "login/?desktop=result&status=manual"),
                        "A site callback with a failed exchange returns to the website's manual-login result.");
                }
                try { await fallbackRegistration; } catch (CloudApiException) { }
            }

            CloudStore.RememberSignedOutNotesAccount(wire.Session.UserId);
            var unconfirmedWire = new AccountServer { Session = Identity('B') };
            var currentLocations = AccountStorageLocations.Current;
            using (var unconfirmedApi = new CloudApi(unconfirmedWire))
            {
                Uri unconfirmedEntry = null;
                bool prompted = false;
                var unconfirmed = DesktopRegistrationHandoff.Open(website,
                    path => { unconfirmedEntry = new Uri(website, path); return null; }, unconfirmedApi, sync, CancellationToken.None,
                    (account, locations) =>
                    {
                        prompted = account.UserId == unconfirmedWire.Session.UserId && locations.Notes == currentLocations.Notes &&
                            locations.Todos == currentLocations.Todos && locations.Images == currentLocations.Images;
                        return null;
                    });
                var unconfirmedFields = unconfirmedEntry.Fragment.TrimStart('#').Split('&')
                    .Select(item => item.Split('=')).ToDictionary(item => item[0], item => item[1]);
                unconfirmedWire.RegistrationChallenge = unconfirmedFields["challenge"];
                string unconfirmedUrl = "http://127.0.0.1:" + unconfirmedFields["port"] + "/register/" +
                    unconfirmedFields["state"] + "?code=" + new string('R', 43) + "&result=site";
                using (var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }))
                using (var result = await browser.GetAsync(unconfirmedUrl))
                    Check(result.StatusCode == HttpStatusCode.SeeOther &&
                        result.Headers.Location == new Uri(website, "login/?desktop=result&status=manual"),
                        "Declining the new account's directory returns its registration to the manual-login result.");
                Check(!await unconfirmed && prompted && sync.Session == null && CloudStore.ReadSession() == null,
                    "The registration entry checks the same directory approval before activating the new account.");
            }

            Uri entry = null;
            Task registration = DesktopRegistrationHandoff.Open(website, path => { entry = new Uri(website, path); return null; },
                api, sync, CancellationToken.None);
            Check(entry != null && entry.AbsolutePath == "/login/" && entry.Query == "?mode=register&desktop=register&result=site",
                "Register opens the dedicated website entry.");
            var fields = entry.Fragment.TrimStart('#').Split('&').Select(item => item.Split('=')).ToDictionary(item => item[0], item => item[1]);
            Check(fields.Count == 3 && int.Parse(fields["port"]) >= 1024 && fields["state"].Length == 43 && fields["challenge"].Length == 43,
                "The registration entry only carries the loopback port, state and S256 challenge.");
            wire.RegistrationChallenge = fields["challenge"];
            var callback = "http://127.0.0.1:" + fields["port"] + "/register/" + fields["state"] + "?code=" + new string('R', 43);
            using (var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }))
            {
                using (var wrong = await browser.GetAsync(callback.Replace(fields["state"], "other-state")))
                    Check(wrong.StatusCode == HttpStatusCode.BadRequest && wire.RegistrationExchanges == 0,
                        "An unrelated callback cannot start the desktop exchange.");
                using (var request = new HttpRequestMessage(HttpMethod.Get, callback))
                {
                    request.Headers.Host = "localhost:" + fields["port"];
                    using (var wrong = await browser.SendAsync(request))
                        Check(wrong.StatusCode == HttpStatusCode.BadRequest && wire.RegistrationExchanges == 0,
                            "Registration requires the exact loopback Host.");
                }
                using (var result = await browser.GetAsync(callback + "&result=site"))
                {
                    var confirmation = await result.Content.ReadAsStringAsync();
                    Check(result.StatusCode == HttpStatusCode.SeeOther && result.Headers.CacheControl.NoStore &&
                        result.Headers.Location == new Uri(website, "login/?desktop=result&status=success") &&
                        confirmation.Length == 0 && wire.RegistrationExchanges == 1,
                        "The completed callback returns to the website without exposing credentials.");
                }
            }
            await registration;
            Check(sync.Session.UserId == wire.Session.UserId && CloudStore.ReadSession().SessionId == wire.Session.SessionId,
                "Register establishes and persists the registered account's normal desktop session.");
            bool openedWhileSignedIn = false, rejectedWhileSignedIn = false;
            try
            {
                await DesktopRegistrationHandoff.Open(website, path => { openedWhileSignedIn = true; return null; },
                    api, sync, CancellationToken.None);
            }
            catch (OperationCanceledException) { rejectedWhileSignedIn = true; }
            Check(rejectedWhileSignedIn && !openedWhileSignedIn && wire.RegistrationExchanges == 1,
                "A signed-in instance cannot be switched by starting another registration handoff.");
        }
    }

    private static void CheckCredentialRecovery(NoteRepository repo, CloudSession previous, CloudSession latest)
    {
        CloudStore.SaveSession(previous);
        CloudStore.SaveSession(latest);
        string sessionPath = Path.Combine(CloudStore.Root, "session.dat");
        string backupPath = sessionPath + ".bak";
        byte[] backup = File.ReadAllBytes(backupPath);
        var ownedNotes = Directory.GetFiles(repo.DirectoryPath, "*.rtf")
            .ToDictionary(path => path, File.ReadAllBytes);
        Check(ownedNotes.Count > 0, "The recovery fixture has data owned by the two accounts.");

        File.WriteAllText(sessionPath, "Unreadable credential fixture");
        using (var sync = new CloudSync(new CloudApi(new AccountServer()), false))
            Check(sync.NeedsLogin && sync.Session == null && CloudStore.UserId == null &&
                sync.Status.Contains("登录原账号") && repo.VisibleFiles().Length == 0,
                "An unreadable credential asks for the original account and never adopts the previous identity.");

        File.Delete(sessionPath);
        using (var sync = new CloudSync(new CloudApi(new AccountServer()), false))
            Check(sync.NeedsLogin && sync.Session == null && CloudStore.UserId == null && repo.VisibleFiles().Length == 0 &&
                File.ReadAllBytes(backupPath).SequenceEqual(backup),
                "Missing credentials leave the previous account backup untouched and keep both accounts hidden.");

        CloudStore.SaveSession(latest);
        using (var sync = new CloudSync(new CloudApi(new AccountServer()), false))
            Check(!sync.NeedsLogin && sync.Session.UserId == latest.UserId && repo.VisibleFiles().Length > 0 &&
                ownedNotes.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)),
                "Restoring valid credentials reveals the matching notes without changing any local content.");

        CloudStore.ClearSession();
        using (var sync = new CloudSync(new CloudApi(new AccountServer()), false))
            Check(!sync.NeedsLogin && sync.Session == null, "A normal signed-out profile does not show a credential recovery warning.");
    }

    private static void CheckOwnershipCompatibility(string root, CloudSession a, CloudSession b)
    {
        Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", Path.Combine(root, "ownership-first-sign-in"));
        InitConfig.SetConfigValue("notesPath", Path.Combine(Storage.Root, "notes"));
        var repo = new NoteRepository();
        Directory.CreateDirectory(repo.DirectoryPath);
        string legacyGuest = Path.Combine(repo.DirectoryPath, "original-local.rtf");
        File.WriteAllText(legacyGuest, @"{\rtf1\ansi An original local note}");

        // Neither the note list nor the ownership index is opened before the first sign-in.
        CloudStore.SaveSession(a);
        CloudStore.UserId = a.UserId;
        Check(repo.VisibleFiles().Contains(legacyGuest) && CloudStore.BelongsTo(legacyGuest, a.UserId),
            "First sign-in preserves discoverability of existing notes from a local-only profile.");
        CloudStore.Claim(legacyGuest, a.UserId);
        CloudStore.ClearSession();
        CloudStore.UserId = null;
        string laterGuest = Save(repo, "New signed-out note after first sign-in", false);
        string missingOwnerReceipt = Save(repo, "Existing note whose owner receipt needs recovery", false);
        CloudStore.Claim(missingOwnerReceipt, a.UserId);

        string firstRoot = Storage.Root;
        File.Delete(Path.Combine(CloudStore.Root, "owners.json"));
        string ownerReceiptId = CloudStore.Hash(Encoding.UTF8.GetBytes(Path.GetFileName(missingOwnerReceipt).ToUpperInvariant()));
        File.Delete(Path.Combine(CloudStore.Root, "note-ownership", ownerReceiptId + ".json"));
        Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", Path.Combine(root, "ownership-read-elsewhere"));
        Check(!CloudStore.CanShow("cloud-" + Guid.NewGuid().ToString("D") + ".rtf"),
            "A cloud-generated filename is not adopted solely because a profile has no ownership history.");
        Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", firstRoot);
        Check(CloudStore.CanShow(laterGuest) && !CloudStore.CanShow(legacyGuest) &&
            CloudStore.BelongsTo(legacyGuest, a.UserId) && !CloudStore.BelongsTo(legacyGuest, b.UserId),
            "Local and claimed notes keep distinct ownership when the aggregate index is unavailable.");
        Check(File.Exists(missingOwnerReceipt) && !CloudStore.BelongsTo(missingOwnerReceipt, a.UserId) &&
            !CloudStore.BelongsTo(missingOwnerReceipt, b.UserId),
            "An unavailable owner receipt does not restore the note to its previous guest ownership.");

        Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", Path.Combine(root, "ownership-legacy-snapshots"));
        InitConfig.SetConfigValue("notesPath", Path.Combine(Storage.Root, "notes"));
        repo = new NoteRepository();
        Directory.CreateDirectory(repo.DirectoryPath);
        var families = new[] { "owned-in-ledger.rtf", "owned-in-backup.rtf", "owned-in-sync.rtf",
            "owned-in-sync-backup.rtf", "discovered-only.rtf", "unclassified.rtf", "conflicting.rtf" };
        foreach (var name in families)
            foreach (var suffix in Storage.NoteFileSuffixes)
                File.WriteAllText(Path.Combine(repo.DirectoryPath, name + suffix), @"{\rtf1\ansi Ownership fixture}");
        string recoveryCopy = "unclassified.rtf.damaged-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(repo.DirectoryPath, recoveryCopy), "note recovery fixture");
        File.WriteAllText(Path.Combine(repo.DirectoryPath, "unrelated.txt"), "unrelated fixture");

        Directory.CreateDirectory(CloudStore.Root);
        string ledger = Path.Combine(CloudStore.Root, "owners.json");
        File.WriteAllText(ledger, new JObject
        {
            new JProperty("owned-in-ledger.rtf", b.UserId),
            new JProperty("conflicting.rtf", b.UserId)
        }.ToString());
        File.WriteAllText(ledger + ".bak", new JObject(new JProperty("owned-in-backup.rtf", a.UserId)).ToString());
        var aState = new CloudState();
        aState.Notes.Add("owned-in-sync.rtf", new CloudRecord { Revision = 2 });
        aState.Notes.Add("conflicting.rtf", new CloudRecord { Revision = 2 });
        CloudStore.SaveState(a.UserId, aState);
        string aStateBackup = Path.Combine(CloudStore.Root, a.UserId, "sync.json.bak");
        File.WriteAllText(aStateBackup, new JObject(new JProperty("Notes", new JObject(
            new JProperty("owned-in-sync-backup.rtf", new JObject(new JProperty("Revision", 1)))))).ToString());
        var bState = new CloudState();
        bState.Notes.Add("discovered-only.rtf", new CloudRecord());
        CloudStore.SaveState(b.UserId, bState);

        CloudStore.UserId = null;
        Check(new HashSet<string>(families.Where(name => CloudStore.BelongsTo(name, a.UserId))).SetEquals(
            new[] { "owned-in-backup.rtf", "owned-in-sync-backup.rtf", "owned-in-sync.rtf" }),
            "Without an active account, legacy index and sync snapshots confirm only consistent ownership.");
        Check(families.Where(name => CloudStore.BelongsTo(name, b.UserId)).SequenceEqual(new[] { "owned-in-ledger.rtf" }) &&
            !CloudStore.BelongsTo("discovered-only.rtf", b.UserId) &&
            !CloudStore.BelongsTo("unclassified.rtf", b.UserId),
            "Without an active account, unclassified files do not gain a recorded owner.");
        CloudStore.UserId = b.UserId;
        Check(new HashSet<string>(repo.VisibleFiles().Select(Path.GetFileName)).SetEquals(families) &&
            families.All(name => CloudStore.BelongsTo(name, b.UserId)),
            "An active account can use all existing notes in the currently selected folder.");
        string originalDirectory = repo.DirectoryPath;
        string destination = Path.Combine(Storage.Root, "migrated");
        Storage.CopyNotes(originalDirectory, destination);
        var migratedNames = families.SelectMany(name => Storage.NoteFileSuffixes.Select(suffix => name + suffix))
            .Concat(new[] { recoveryCopy }).ToArray();
        Check(new HashSet<string>(Directory.GetFiles(destination).Select(Path.GetFileName)).SetEquals(migratedNames) &&
            migratedNames.All(name => File.ReadAllBytes(Path.Combine(repo.DirectoryPath, name))
                .SequenceEqual(File.ReadAllBytes(Path.Combine(destination, name)))) &&
            File.Exists(Path.Combine(repo.DirectoryPath, "unrelated.txt")),
            "Migrating a note directory copies all note families and the recovery copy, and keeps the original files.");

        InitConfig.SetConfigValue("notesPath", destination);
        Check(new HashSet<string>(repo.VisibleFiles().Select(Path.GetFileName)).SetEquals(families) &&
            CloudStore.BelongsTo(Path.Combine(destination, "owned-in-sync.rtf"), b.UserId) &&
            !CloudStore.BelongsTo(Path.Combine(originalDirectory, "owned-in-sync.rtf"), b.UserId),
            "Active-folder access applies to the selected target after migration, apart from other directories.");
        CloudStore.UserId = a.UserId;
        Check(new HashSet<string>(repo.VisibleFiles().Select(Path.GetFileName)).SetEquals(families),
            "The other active account also sees the contents of the selected folder.");
        CloudStore.UserId = null;
    }

    private const string LegacyGuestName = "20250102123456789-28380be2cbb94bb4b58ea586d9eea475.rtf";
    private const string LegacyOwnerName = "20250103123456789-707179d702f946018af925393ab736ae.rtf";
    private const string UnknownCloudName = "cloud-e44ea6ae-ca87-4d38-b3ae-ec65a6be1849.rtf";

    private static NoteRepository SeedPreLedgerProfile(string root, CloudSession owner)
    {
        Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", root);
        CloudStore.UserId = null;
        InitConfig.SetConfigValue("notesPath", Path.Combine(root, "notes"));
        var repo = new NoteRepository();
        Directory.CreateDirectory(repo.DirectoryPath);
        string guest = Path.Combine(repo.DirectoryPath, LegacyGuestName);
        string owned = Path.Combine(repo.DirectoryPath, LegacyOwnerName);
        File.WriteAllText(guest, @"{\rtf1\ansi Guest note from the old desktop}");
        File.WriteAllText(owned, @"{\rtf1\ansi Owner A note from the old desktop}");
        File.WriteAllText(Path.Combine(repo.DirectoryPath, UnknownCloudName), @"{\rtf1\ansi Unattributed cloud copy}");
        File.WriteAllText(Path.Combine(repo.DirectoryPath, "unknown.rtf"), @"{\rtf1\ansi Unattributed non-native file}");
        foreach (string path in new[] { guest, owned })
            File.WriteAllText(path + ".meta.json", JObject.FromObject(new { ThemeId = 2, CreatedOnMachine = Environment.MachineName }).ToString());

        Directory.CreateDirectory(CloudStore.Root);
        File.WriteAllText(Path.Combine(CloudStore.Root, "owners.json"),
            new JObject(new JProperty(LegacyOwnerName, owner.UserId)).ToString());
        var savedSession = JObject.FromObject(owner);
        savedSession.Remove("Token");
        byte[] encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(savedSession.ToString()), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Path.Combine(CloudStore.Root, "session.dat"), encrypted);
        var state = new CloudState { Cursor = "41", BootstrapComplete = true };
        state.Notes[LegacyOwnerName] = new CloudRecord { Revision = 3, LocalHash = CloudStore.FileHash(owned) };
        CloudStore.SaveState(owner.UserId, state);
        DesktopSession.RememberOpenPaths(new[] { guest, owned });
        return repo;
    }

    private static void CheckLegacyLocalRecovery(string root, CloudSession a, CloudSession b)
    {
        string previousRoot = Storage.Root;
        var previousConfig = InitConfig.Snapshot();
        try
        {
            string mixedRoot = Path.Combine(root, "legacy-mixed");
            var repo = SeedPreLedgerProfile(mixedRoot, a);
            string guest = Path.Combine(repo.DirectoryPath, LegacyGuestName);
            string owned = Path.Combine(repo.DirectoryPath, LegacyOwnerName);
            byte[] originalGuest = File.ReadAllBytes(guest), originalOwned = File.ReadAllBytes(owned);
            Check(!File.Exists(Path.Combine(CloudStore.Root, "note-ownership-initialized")) &&
                !Directory.Exists(Path.Combine(CloudStore.Root, "note-ownership")) && CloudStore.ReadSession().UserId == a.UserId,
                "The mixed upgrade fixture has valid legacy ownership and login data without the new ledger.");

            CloudStore.MigrateLegacyLocalNotes();
            Check(repo.VisibleFiles().SequenceEqual(new[] { guest }) && DesktopSession.Read().SequenceEqual(new[] { guest }) &&
                originalGuest.SequenceEqual(File.ReadAllBytes(guest)) && originalOwned.SequenceEqual(File.ReadAllBytes(owned)),
                "Upgrading restores the legacy guest's visibility and session without rewriting either original note.");
            CloudStore.UserId = a.UserId;
            Check(repo.VisibleFiles().Contains(guest) && repo.VisibleFiles().Contains(owned) &&
                CloudStore.BelongsTo(guest, a.UserId) && CloudStore.BelongsTo(owned, a.UserId),
                "The original active account sees both notes in the selected folder.");
            CloudStore.UserId = b.UserId;
            Check(repo.VisibleFiles().Contains(guest) && repo.VisibleFiles().Contains(owned) &&
                CloudStore.BelongsTo(guest, b.UserId) && CloudStore.BelongsTo(owned, b.UserId) &&
                repo.ReadPreview(repo.Resolve(guest)).Contains("Guest note from the old desktop"),
                "Another active account can open both notes from the same selected folder.");

            CloudStore.UserId = null;
            const string edited = "Edited local recovery without signing in";
            repo.Save(guest, new FlowDocument(new Paragraph(new Run(edited))), edited, Storage.Metadata(guest));
            Check(repo.ReadPreview(guest).Contains(edited) && !CloudStore.BelongsTo(guest, a.UserId) &&
                !CloudStore.BelongsTo(guest, b.UserId) &&
                (string)JObject.Parse(File.ReadAllText(Path.Combine(CloudStore.Root, "owners.json")))[LegacyOwnerName] == a.UserId,
                "Editing the recovered note preserves its local-only status and the existing account's ownership.");

            Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", Path.Combine(root, "legacy-cold-ownership"));
            CloudStore.CanShow(LegacyGuestName);
            Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", mixedRoot);
            CloudStore.UserId = null;
            CloudStore.MigrateLegacyLocalNotes();
            Check(repo.VisibleFiles().SequenceEqual(new[] { guest }) && repo.ReadPreview(guest).Contains(edited),
                "The original and modified content is rediscoverable when the ownership index is reopened.");
            const string reopenedEdit = "Edited again without a session after reopening";
            repo.Save(guest, new FlowDocument(new Paragraph(new Run(reopenedEdit))), reopenedEdit, Storage.Metadata(guest));
            Check(repo.ReadPreview(guest).Contains(reopenedEdit) &&
                !CloudStore.BelongsTo(guest, a.UserId) && !CloudStore.BelongsTo(guest, b.UserId),
                "The recovered note remains editable and local-only after the ownership index is reopened.");

            string ownedRemoteId = CloudStore.ReadState(a.UserId).Notes[LegacyOwnerName].RemoteId;
            var denied = new AccountServer { Session = a, Revoked = true, RemoteCursor = "41" };
            using (var failed = new CloudSync(new CloudApi(denied), false))
            {
                Wait(failed.SyncNow(true));
                Check(denied.RefreshRequests == 1 && denied.AuthChecks == 0 && denied.Titles.Count == 0 &&
                    failed.NeedsLogin && !CloudStore.ReadState(a.UserId).Notes.ContainsKey(LegacyGuestName),
                    "An expired saved login cannot upload any file or add the recovered note to its sync index.");
            }

            CloudStore.SaveSession(a);
            var resumeWire = new AccountServer { Session = a, RemoteCursor = "41" };
            string recoveredId;
            using (var resumed = new CloudSync(new CloudApi(resumeWire), false))
            {
                Wait(resumed.SyncNow());
                var restoredState = CloudStore.ReadState(a.UserId);
                Check(resumeWire.RefreshRequests == 1 && resumeWire.AuthChecks == 1 && resumeWire.Titles.Count == 3 &&
                    resumeWire.Titles.Contains(reopenedEdit) && restoredState.Notes[LegacyGuestName].Revision > 0 &&
                    restoredState.Notes[LegacyOwnerName].RemoteId == ownedRemoteId,
                    "A verified saved session uploads the recovered file and other unsynced selected-folder files to its own account.");
                recoveredId = restoredState.Notes[LegacyGuestName].RemoteId;
            }
            resumeWire = new AccountServer { Session = a, RemoteCursor = "41" };
            using (var resumedAgain = new CloudSync(new CloudApi(resumeWire), false))
            {
                Wait(resumedAgain.SyncNow());
                Check(resumeWire.RefreshRequests == 1 && resumeWire.AuthChecks == 1 && resumeWire.Titles.Count == 0 &&
                    CloudStore.ReadState(a.UserId).Notes[LegacyGuestName].RemoteId == recoveredId,
                    "Resuming again reuses the same synced file without uploading another copy.");
            }
            CloudStore.ClearSession();
            CloudStore.UserId = null;
            Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", Path.Combine(root, "legacy-copy-reload"));
            CloudStore.CanShow(LegacyGuestName);
            Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", mixedRoot);
            Check(repo.VisibleFiles().Contains(guest) && !repo.VisibleFiles().Contains(owned) &&
                repo.ReadPreview(guest).Contains(reopenedEdit),
                "A synchronized copy does not hide the recovered local note the next time the signed-out profile opens.");

            repo = SeedPreLedgerProfile(Path.Combine(root, "legacy-delete-local"), a);
            CloudStore.MigrateLegacyLocalNotes();
            guest = Path.Combine(repo.DirectoryPath, LegacyGuestName);
            var staleDiscovery = CloudStore.ReadState(a.UserId);
            staleDiscovery.Notes[LegacyGuestName] = new CloudRecord();
            CloudStore.SaveState(a.UserId, staleDiscovery);
            CloudStore.ClearSession();
            using (var sync = new CloudSync(new CloudApi(new AccountServer()), false))
            {
                repo.Delete(guest);
                Check(!File.Exists(guest) &&
                    Directory.EnumerateFiles(Path.Combine(Storage.Root, "recycle"), LegacyGuestName, SearchOption.AllDirectories).Any() &&
                    !CloudStore.ReadState(a.UserId).Notes[LegacyGuestName].DeleteRequested,
                    "Deleting a recovered note keeps the recycle copy and never queues a cloud deletion for a stale discovery.");
            }

            string emptySyncRoot = Path.Combine(root, "legacy-empty-account");
            Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", emptySyncRoot);
            InitConfig.SetConfigValue("notesPath", Path.Combine(emptySyncRoot, "notes"));
            var emptySyncRepo = new NoteRepository();
            Directory.CreateDirectory(emptySyncRepo.DirectoryPath);
            File.WriteAllText(Path.Combine(emptySyncRepo.DirectoryPath, LegacyGuestName), @"{\rtf1\ansi Offline note}");
            CloudStore.SaveState(a.UserId, new CloudState { BootstrapComplete = true });
            CloudStore.MigrateLegacyLocalNotes();
            Check(emptySyncRepo.VisibleFiles().Select(Path.GetFileName).SequenceEqual(new[] { LegacyGuestName }) &&
                CloudStore.IsRecoveredLocal(LegacyGuestName),
                "The old client could finish an empty account sync and then save its first offline note without creating owners.json.");

            foreach (bool previousBuild in new[] { false, true })
            {
                string twoFolders = Path.Combine(root, "legacy-two-folders-" + previousBuild);
                repo = SeedPreLedgerProfile(twoFolders, a);
                string firstFolder = repo.DirectoryPath;
                string second = Path.Combine(twoFolders, "second");
                Directory.CreateDirectory(second);
                const string secondGuest = "20250106120000000-269d4c971d8443769292b8103a5a5834.rtf";
                File.WriteAllText(Path.Combine(second, secondGuest), @"{\rtf1\ansi Earlier second folder}");
                CloudStore.MigrateLegacyLocalNotes();
                if (previousBuild) File.WriteAllText(Path.Combine(CloudStore.Root, "note-ownership-initialized"), "1");
                InitConfig.SetConfigValue("notesPath", second);
                CloudStore.MigrateLegacyLocalNotes();
                Check(repo.VisibleFiles().Select(Path.GetFileName).SequenceEqual(new[] { secondGuest }) &&
                    CloudStore.IsRecoveredLocal(secondGuest), "Switching folders can recover older offline notes after an earlier migration.");
                InitConfig.SetConfigValue("notesPath", firstFolder);
                CloudStore.MigrateLegacyLocalNotes();
                Check(repo.VisibleFiles().Select(Path.GetFileName).SequenceEqual(new[] { LegacyGuestName }),
                    "Switching back keeps the first guest note visible and account notes private.");
            }

            foreach (string evidence in new[] { "marker", "receipt", "damaged-ledger", "damaged-session", "missing-ledger-with-tracked-notes" })
            {
                repo = SeedPreLedgerProfile(Path.Combine(root, "legacy-guard-" + evidence), a);
                if (evidence == "marker")
                    File.WriteAllText(Path.Combine(CloudStore.Root, "note-ownership-initialized"), "1");
                else if (evidence == "receipt")
                {
                    string receiptDirectory = Path.Combine(CloudStore.Root, "note-ownership");
                    Directory.CreateDirectory(receiptDirectory);
                    string receipt = CloudStore.Hash(Encoding.UTF8.GetBytes(LegacyOwnerName.ToUpperInvariant())) + ".json";
                    File.WriteAllText(Path.Combine(receiptDirectory, receipt),
                        JObject.FromObject(new { Name = LegacyOwnerName, Owner = a.UserId }).ToString());
                }
                else if (evidence == "damaged-session") File.WriteAllText(Path.Combine(CloudStore.Root, "session.dat"), "damaged");
                else if (evidence == "missing-ledger-with-tracked-notes") File.Delete(Path.Combine(CloudStore.Root, "owners.json"));
                else File.WriteAllText(Path.Combine(CloudStore.Root, "owners.json"), "{damaged");

                CloudStore.MigrateLegacyLocalNotes();
                Check(!repo.VisibleFiles().Any() && !CloudStore.BelongsTo(LegacyGuestName, b.UserId),
                    "The " + evidence + " guard keeps unclassified content out of automatic signed-out recovery.");
            }
        }
        finally
        {
            CloudStore.UserId = null;
            Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", previousRoot);
            InitConfig.Restore(previousConfig);
        }
    }

    private static void CheckDirectorySync()
    {
        string previousRoot = Storage.Root;
        var originalConfig = InitConfig.Snapshot();
        string root = Path.Combine(previousRoot, "directory-sync");
        string former = Path.Combine(root, "old"), selected = Path.Combine(root, "new"), moved = Path.Combine(root, "migrated");
        string formerTodos = Path.Combine(root, "old-todos"), formerImages = Path.Combine(root, "old-images");
        var workspace = new NoteWorkspace();
        var login = Identity('D');
        var wire = new AccountServer { Session = login };
        string name = null, oldId = null;
        Func<string, bool, Dictionary<string, string>> change = (directory, migrate) =>
            new Dictionary<string, string> { { "notesPath", directory }, { "migrateNotesPath", migrate.ToString() } };
        try
        {
            Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", root);
            foreach (string dir in new[] { former, selected, moved, formerTodos, formerImages }) Directory.CreateDirectory(dir);
            InitConfig.SetConfigValues(new Dictionary<string, string>
            {
                { "notesPath", former }, { InitConfig.TodoDirectoryKey, formerTodos }, { "imagesPath", formerImages },
                { CloudStore.OriginalNotesDirectoryKey, "" }
            });
            TodoStore.ReloadStorage();
            using (var sync = new CloudSync(new CloudApi(wire), false))
            {
                bool interrupt = false;
                var settings = new DesktopSettings(workspace, null, sync, visible => { }, () =>
                {
                    if (interrupt) throw new IOException("fixture: settings interrupted");
                });
                Wait(sync.SignIn(login));
                var first = Save(workspace.Repository, "First directory", false);
                Wait(sync.SyncNow(true));
                name = Path.GetFileName(first);
                oldId = CloudStore.ReadState(login.UserId).Notes[name].RemoteId;
                Check(File.Exists(Path.Combine(CloudStore.Root, login.UserId, "sync.json")),
                    "Upgrading in place continues using the existing account index.");

                wire.BeforePush = op => { throw new HttpRequestException("fixture offline"); };
                string queued = Path.GetFileName(Save(workspace.Repository, "Queued in first directory", false));
                Wait(sync.SyncNow(true));
                string operation = (string)CloudStore.ReadState(login.UserId).Notes[queued].Pending["operationId"];
                File.WriteAllText(Path.Combine(selected, name), @"{\rtf1\ansi Independent document}");
                Check(settings.Apply(change(selected, false)) == null, "Switching without copying selects an independent index.");
                var sent = new List<JObject>();
                wire.BeforePush = op => { sent.Add((JObject)op.DeepClone()); return Task.FromResult(0); };
                Wait(sync.SyncNow(true));
                var request = sent.Single();
                Check((string)request["document"]["title"] == "Independent document" &&
                    (string)request["noteId"] != oldId && (long)request["baseRevision"] == 0,
                    "The same filename in a different directory is a new remote note; the old pending body stays parked.");
                string newId = (string)request["noteId"];
                Check(settings.Apply(change(former, false)) == null, "The previous directory can be selected again.");
                sent.Clear(); Wait(sync.SyncNow(true));
                Check(sent.Count == 1 && (string)sent[0]["operationId"] == operation &&
                    CloudStore.ReadState(login.UserId).Notes[name].RemoteId == oldId,
                    "Returning resumes the original queue with the original operation and note IDs.");

                interrupt = true;
                Check(settings.Apply(change(selected, true)) != null && workspace.Repository.DirectoryPath == former &&
                    CloudStore.ReadState(login.UserId).Notes[name].RemoteId == oldId &&
                    CloudStore.ReadState(login.UserId, selected, former).Notes[name].RemoteId == newId &&
                    File.ReadAllText(Path.Combine(selected, name)).Contains("Independent document"),
                    "A late settings failure restores both content and both directory bindings.");
                interrupt = false;
                var entered = new TaskCompletionSource<bool>();
                var release = new TaskCompletionSource<bool>();
                wire.BeforePush = op => { entered.TrySetResult(true); return release.Task; };
                Save(workspace.Repository, "During upload", false);
                Task upload = sync.SyncNow(true); Wait(entered.Task);
                try
                {
                    Check(settings.Apply(change(moved, false)) != null && workspace.Repository.DirectoryPath == former,
                        "An in-flight upload prevents the selected directory from changing.");
                }
                finally { release.SetResult(true); Wait(upload); }
                wire.BeforePush = op => { throw new HttpRequestException("fixture offline before migration"); };
                string moving = Path.GetFileName(Save(workspace.Repository, "Queued when copying", false));
                Wait(sync.SyncNow(true));
                string movingOperation = (string)CloudStore.ReadState(login.UserId).Notes[moving].Pending["operationId"];
                wire.BeforePush = op => { sent.Add((JObject)op.DeepClone()); return Task.FromResult(0); };
                sent.Clear();
                Check(settings.Apply(change(moved, true)) == null && File.Exists(Path.Combine(moved, name)),
                    "Explicit migration copies notes and changes to the destination index.");
                Wait(sync.SyncNow(true));
                Check(sent.Count == 1 && (string)sent[0]["operationId"] == movingOperation &&
                    CloudStore.ReadState(login.UserId).Notes[name].RemoteId == oldId,
                    "Explicit migration inherits pending operations without uploading acknowledged copies again.");
                string broken = Path.Combine(root, "damaged");
                string index = CloudStore.StateFile(login.UserId, broken, former);
                Directory.CreateDirectory(Path.GetDirectoryName(index));
                File.WriteAllText(index, "{invalid");
                Check(settings.Apply(change(broken, false)) != null && workspace.Repository.DirectoryPath == moved &&
                    CloudStore.ReadState(login.UserId).Notes[name].RemoteId == oldId && File.ReadAllText(index) == "{invalid",
                    "An unreadable destination index leaves the active folder, mapping and damaged evidence intact.");
            }
            var reopenedServer = new AccountServer { Session = login };
            string parkedPath, parkedOperation;
            byte[] parkedDocument;
            string todoFile = Path.Combine(formerTodos, "todos.json");
            string imageFile = Path.Combine(formerImages, "screenshot.png");
            var parkedImage = new byte[] { 137, 80, 78, 71 };
            File.WriteAllBytes(imageFile, parkedImage);
            using (var reopened = new CloudSync(new CloudApi(reopenedServer), false))
            {
                Wait(reopened.SyncNow(true));
                Check(reopenedServer.Titles.Count == 0 && CloudStore.ReadState(login.UserId).Notes[name].RemoteId == oldId,
                    "Reopening the application resumes the selected directory without resending migrated notes.");
                parkedPath = Save(workspace.Repository, "Original account offline edit", true);
                parkedDocument = File.ReadAllBytes(parkedPath);
                TodoStore.Add("Original account offline todo", null, null, null);
                reopenedServer.BeforePush = op => { throw new HttpRequestException("fixture offline before account switch"); };
                Wait(reopened.SyncNow(true));
                parkedOperation = (string)CloudStore.ReadState(login.UserId).Notes[Path.GetFileName(parkedPath)].Pending["operationId"];
                Wait(reopened.SignOut());
            }
            string guestPath = Save(workspace.Repository, "Local note in the original folder", true);
            var guestDocument = File.ReadAllBytes(guestPath);
            TodoStore.Add("Local todo in the original folder", null, null, null);
            Check(TodoStore.TryFlush(), "The original folder has both a local todo and the old account's pending todo.");
            var parkedTodos = File.ReadAllBytes(todoFile);

            var nextAccount = Identity('E');
            var nextServer = new AccountServer { Session = nextAccount, TodoSync = true };
            string nextRoot = Path.Combine(root, "b");
            var nextLocations = AccountStorageLocations.InFolder(nextRoot);
            string nextNotes = Path.Combine(nextRoot, "notes");
            string nextTodos = Path.Combine(nextRoot, "todos");
            string nextImages = Path.Combine(nextRoot, "images");
            using (var next = new CloudSync(new CloudApi(nextServer), false))
            {
                var staleApproval = next.SignIn(nextAccount, confirmLocations: (account, locations) => nextLocations);
                Wait(staleApproval);
                var staleTodoApproval = next.SignIn(nextAccount, confirmLocations: (account, locations) =>
                    new AccountStorageLocations(locations.Notes, nextTodos, locations.Images));
                Wait(staleTodoApproval);
                var staleImageApproval = next.SignIn(nextAccount, confirmLocations: (account, locations) =>
                    new AccountStorageLocations(locations.Notes, locations.Todos, nextImages));
                Wait(staleImageApproval);
                Check(!staleApproval.Result && !staleTodoApproval.Result && !staleImageApproval.Result &&
                    next.Session == null && CloudStore.ReadSession() == null && nextServer.AuthChecks == 0 &&
                    workspace.Repository.DirectoryPath == moved && TodoStore.DirectoryPath == formerTodos &&
                    InitConfig.GetConfigValue("imagesPath") == formerImages && !Directory.Exists(nextRoot),
                    "Signing in requires approval of all three saved paths and creates no folders before the selection is saved.");

                var settings = new DesktopSettings(workspace, null, next, visible => { }, () => { });
                var originalLocations = AccountStorageLocations.Current;
                string occupiedRoot = Path.Combine(root, "occupied-account-root");
                Directory.CreateDirectory(occupiedRoot);
                string unrelatedFile = Path.Combine(occupiedRoot, "keep.txt");
                File.WriteAllText(unrelatedFile, "unrelated local data");
                var occupiedLocations = AccountStorageLocations.InFolder(occupiedRoot);
                Check(settings.Apply(occupiedLocations.ToSettings(occupiedRoot)) != null &&
                    AccountStorageLocations.Current.Matches(originalLocations) && !Directory.Exists(occupiedLocations.Notes) &&
                    !Directory.Exists(occupiedLocations.Todos) && !Directory.Exists(occupiedLocations.Images) &&
                    File.ReadAllText(unrelatedFile) == "unrelated local data",
                    "A populated total folder is rejected before writing settings or creating any child directories.");

                string rootWithSubfolder = Path.Combine(root, "account-root-with-subfolder");
                string unrelatedFolder = Path.Combine(rootWithSubfolder, "unrelated-folder");
                Directory.CreateDirectory(unrelatedFolder);
                Check(settings.Apply(AccountStorageLocations.InFolder(rootWithSubfolder).ToSettings(rootWithSubfolder)) != null &&
                    AccountStorageLocations.Current.Matches(originalLocations) &&
                    Directory.EnumerateFileSystemEntries(rootWithSubfolder).SequenceEqual(new[] { unrelatedFolder }),
                    "An otherwise empty total folder with even one empty subfolder is rejected without touching it.");

                Directory.CreateDirectory(nextRoot);
                var approved = next.SignIn(nextAccount, confirmLocations: (account, locations) =>
                {
                    if (account.UserId != nextAccount.UserId || locations.Notes != moved ||
                        locations.Todos != formerTodos || locations.Images != formerImages) return null;
                    Check(settings.Apply(nextLocations.ToSettings(nextRoot)) == null,
                        "Saving the empty selected account folder configures all three data paths.");
                    return nextLocations;
                });
                Wait(approved);
                Check(approved.Result && next.Session?.UserId == nextAccount.UserId &&
                    CloudStore.ReadSession()?.UserId == nextAccount.UserId &&
                    workspace.Repository.DirectoryPath == nextNotes && TodoStore.DirectoryPath == nextTodos &&
                    InitConfig.GetConfigValue("imagesPath") == nextImages &&
                    new[] { nextNotes, nextTodos, nextImages }.All(dir => Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()),
                    "The selected account folder contains empty notes, todos and images folders used by the new session.");
                var parked = CloudStore.ReadState(login.UserId, moved, former).Notes[Path.GetFileName(parkedPath)];
                Check(nextServer.TodoPulls > 0 && nextServer.TodoPushes == 0 && nextServer.Titles.Count == 0 && nextServer.Images == 0 &&
                    (string)parked.Pending["operationId"] == parkedOperation &&
                    File.ReadAllBytes(parkedPath).SequenceEqual(parkedDocument) &&
                    File.ReadAllBytes(guestPath).SequenceEqual(guestDocument) &&
                    File.ReadAllBytes(todoFile).SequenceEqual(parkedTodos) && File.ReadAllBytes(imageFile).SequenceEqual(parkedImage),
                    "Sync uses the new folder while the original note, upload queue, todo and screenshot remain intact.");

                string accountTodoFile = Path.Combine(nextTodos, "todos.json");
                string accountImageFile = Path.Combine(nextImages, "screenshot.png");
                TodoStore.Add("Todo before independently changing folders", null, null, null);
                Check(TodoStore.TryFlush(), "The active account's todo is on disk before individually editing its folders.");
                byte[] accountTodo = File.ReadAllBytes(accountTodoFile);
                File.WriteAllBytes(accountImageFile, parkedImage);

                var customAccount = Identity('F');
                nextServer.Session = customAccount;
                string customRoot = Path.Combine(root, "custom-account-root");
                Directory.CreateDirectory(customRoot);
                var customLocations = new AccountStorageLocations(nextNotes, Path.Combine(root, "custom-todos"), Path.Combine(root, "custom-images"));
                Directory.CreateDirectory(customLocations.Todos);
                Directory.CreateDirectory(customLocations.Images);
                var occupiedCustom = new AccountStorageLocations(customLocations.Notes, formerTodos, customLocations.Images);
                Check(settings.Apply(occupiedCustom.ToSettings(customRoot)) != null &&
                    AccountStorageLocations.Current.Matches(nextLocations) &&
                    !Directory.EnumerateFileSystemEntries(customRoot).Any() &&
                    File.ReadAllBytes(todoFile).SequenceEqual(parkedTodos),
                    "An independently selected occupied todo folder leaves the original settings and its data intact.");
                bool displayedOriginalPaths = false;
                var customApproval = next.SignIn(customAccount, confirmLocations: (account, locations) =>
                {
                    displayedOriginalPaths = account.UserId == customAccount.UserId && locations.Matches(nextLocations);
                    Check(settings.Apply(customLocations.ToSettings(customRoot)) == null,
                        "Confirming accepts empty custom todo and image paths independently of the notes path.");
                    return customLocations;
                });
                Wait(customApproval);
                Check(displayedOriginalPaths && customApproval.Result && next.Session?.UserId == customAccount.UserId &&
                    AccountStorageLocations.Current.Matches(customLocations) && workspace.Repository.DirectoryPath == nextNotes &&
                    Directory.Exists(customLocations.Todos) && Directory.Exists(customLocations.Images),
                    "Changing the todo and image folders leaves the notes path unchanged and persists the exact approved paths.");
                Check(File.ReadAllBytes(accountTodoFile).SequenceEqual(accountTodo) &&
                    File.ReadAllBytes(accountImageFile).SequenceEqual(parkedImage) && nextServer.TodoPushes == 0,
                    "Individually changing folders preserves old todo and image files without uploading the old todo.");
            }
        }
        finally
        {
            CloudStore.UserId = null;
            Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", previousRoot);
            InitConfig.Restore(originalConfig);
            TodoStore.ReloadStorage();
        }
    }

    private static void CheckOverwrittenNoteFamily()
    {
        string source = Path.Combine(Storage.Root, "no-sidecars"), target = Path.Combine(Storage.Root, "stale-sidecars");
        Directory.CreateDirectory(source); Directory.CreateDirectory(target);
        const string name = "replacement.rtf";
        File.WriteAllText(Path.Combine(source, name), @"{\rtf1\ansi Replacement}");
        File.WriteAllText(Path.Combine(target, name), @"{\rtf1\ansi Original}");
        var oldFiles = Storage.NoteFileSuffixes.Where(suffix => suffix.Length > 0).Select(suffix => Path.Combine(target, name + suffix)).ToArray();
        foreach (string file in oldFiles) File.WriteAllText(file, "original backup or identity");
        using (var migration = new StorageLocationMigration())
        {
            migration.Prepare(source, target, true); migration.Apply();
            Check(!oldFiles.Any(File.Exists), "An incoming RTF cannot inherit stale metadata or RTF backups from a replaced file.");
            Check(migration.RollBack() == "" && oldFiles.All(file => File.ReadAllText(file) == "original backup or identity") &&
                File.ReadAllText(Path.Combine(target, name)).Contains("Original"), "Failed migration restores the entire replaced note family.");
        }
    }

    private static void CheckStorageMigration()
    {
        string migrationRoot = Path.Combine(Storage.Root, "storage-location-test");
        string noteSource = Path.Combine(migrationRoot, "original-notes");
        string imageSource = Path.Combine(migrationRoot, "original-images");
        string noteTarget = Path.Combine(migrationRoot, "new-notes");
        string imageTarget = Path.Combine(migrationRoot, "new-images");
        string oldNote = Path.Combine(noteSource, "shared-name.rtf");
        string incomingNote = Path.Combine(noteSource, "source-only.rtf");
        string oldImage = Path.Combine(imageSource, "shared-name.png");
        string targetNote = Path.Combine(noteTarget, Path.GetFileName(oldNote));
        string targetExtra = Path.Combine(noteTarget, Path.GetFileName(incomingNote));
        string targetImage = Path.Combine(imageTarget, Path.GetFileName(oldImage));
        const string sourceRtf = @"{\rtf1 Source note}";
        const string targetRtf = @"{\rtf1 Existing target note}";
        const string sidecar = "{\"ThemeId\":2}";
        const string targetSidecar = "{\"ThemeId\":3}";
        var sourceImage = new byte[] { 137, 80, 78, 71, 1 };
        var presentImage = new byte[] { 137, 80, 78, 71, 2 };
        var originalConfig = InitConfig.Snapshot();
        var workspace = new NoteWorkspace();
        using (var cloud = new CloudSync(new CloudApi(new AccountServer()), false, () => workspace.OpenNotes))
        {
            bool interruptApply = false;
            bool copiesVisibleAtFailure = false;
            const string failure = "Test failure after both directory copies.";
            var settings = new DesktopSettings(workspace, null, cloud, visible => { }, () =>
            {
                if (!interruptApply) return;
                interruptApply = false;
                copiesVisibleAtFailure = File.ReadAllText(targetNote) == sourceRtf && File.Exists(targetExtra) &&
                    File.ReadAllBytes(targetImage).SequenceEqual(sourceImage);
                throw new IOException(failure);
            });

            try
            {
                InitConfig.SetConfigValues(new Dictionary<string, string>
                {
                    { "notesPath", noteSource }, { "imagesPath", imageSource }
                });
                var changes = new Dictionary<string, string>
                {
                    { "notesPath", noteTarget }, { "migrateNotesPath", "True" },
                    { "imagesPath", imageTarget }, { "migrateImagesPath", "True" }
                };
                Directory.CreateDirectory(imageSource);
                Directory.CreateDirectory(noteTarget);
                Directory.CreateDirectory(imageTarget);
                File.WriteAllText(targetNote, targetRtf);
                File.WriteAllText(targetNote + ".meta.json", targetSidecar);
                File.WriteAllBytes(oldImage, sourceImage);
                File.SetAttributes(oldImage, File.GetAttributes(oldImage) | FileAttributes.ReadOnly);
                File.WriteAllBytes(targetImage, presentImage);

                string error = settings.Apply(changes);
                Check(!string.IsNullOrEmpty(error) && error.Contains(noteSource) &&
                    workspace.Repository.DirectoryPath == noteSource && InitConfig.GetConfigValue("imagesPath") == imageSource &&
                    File.ReadAllText(targetNote) == targetRtf && File.ReadAllBytes(targetImage).SequenceEqual(presentImage),
                    "A missing original note folder stops the combined save and keeps both configured paths and targets.");

                Directory.CreateDirectory(noteSource);
                File.WriteAllText(oldNote, sourceRtf);
                File.WriteAllText(oldNote + ".meta.json", sidecar);
                File.WriteAllText(incomingNote, sourceRtf);

                string blockedImage = Path.Combine(imageSource, "blocked.png");
                string blockedTarget = Path.Combine(imageTarget, Path.GetFileName(blockedImage));
                File.WriteAllBytes(blockedImage, sourceImage);
                Directory.CreateDirectory(blockedTarget);
                error = settings.Apply(changes);
                Check(!string.IsNullOrEmpty(error) && workspace.Repository.DirectoryPath == noteSource &&
                    InitConfig.GetConfigValue("imagesPath") == imageSource && File.ReadAllText(targetNote) == targetRtf &&
                    !File.Exists(targetExtra) && Directory.Exists(blockedTarget),
                    "A directory with the image's name blocks migration before the new note files take effect.");
                Directory.Delete(blockedTarget);
                File.Delete(blockedImage);

                interruptApply = true;
                error = settings.Apply(changes);
                Check(error == failure && copiesVisibleAtFailure && workspace.Repository.DirectoryPath == noteSource &&
                    InitConfig.GetConfigValue("imagesPath") == imageSource && File.ReadAllText(targetNote) == targetRtf &&
                    File.ReadAllText(targetNote + ".meta.json") == targetSidecar && !File.Exists(targetExtra) &&
                    File.ReadAllBytes(targetImage).SequenceEqual(presentImage),
                    "Failure after both copies restores overwritten destinations, removes the new copy, and restores both paths.");

                error = settings.Apply(changes);
                Check(error == null && workspace.Repository.DirectoryPath == noteTarget &&
                    InitConfig.GetConfigValue("imagesPath") == imageTarget && File.ReadAllText(targetNote) == sourceRtf &&
                    File.ReadAllText(targetNote + ".meta.json") == sidecar && File.ReadAllText(targetExtra) == sourceRtf &&
                    File.ReadAllBytes(targetImage).SequenceEqual(sourceImage) && File.ReadAllText(oldNote) == sourceRtf &&
                    File.ReadAllBytes(oldImage).SequenceEqual(sourceImage) &&
                    (File.GetAttributes(oldImage) & FileAttributes.ReadOnly) != 0 &&
                    (File.GetAttributes(targetImage) & FileAttributes.ReadOnly) == 0,
                    "Combined migration copies new files, overwrites destination names with their source versions, and retains the originals.");
            }
            finally
            {
                if (File.Exists(oldImage)) File.SetAttributes(oldImage, File.GetAttributes(oldImage) & ~FileAttributes.ReadOnly);
                InitConfig.Restore(originalConfig);
            }
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", args[0]);
            SynchronizationContext.SetSynchronizationContext(new Forms.WindowsFormsSynchronizationContext());
            InitConfig.InitSettings();
            Wait(CheckClientActivity());
            CheckStorageMigration();
            CheckOverwrittenNoteFamily();
            CheckDirectorySync();
            var a = Identity('A');
            var b = Identity('B');
            var wire = new AccountServer { Session = a };
            var repo = new NoteRepository();
            using (var sync = new CloudSync(new CloudApi(wire), false))
            {
                Wait(CheckRegistrationHandoff(sync, new AccountServer { Session = a }));
                Wait(CheckProfileHandoff(sync, wire));
                string ledger = Path.Combine(CloudStore.Root, "owners.json");
                Directory.CreateDirectory(ledger);
                string unsaved = repo.NewPath();
                try
                {
                    bool refused = false;
                    try { repo.Save(unsaved, new FlowDocument(new Paragraph(new Run("must not leak"))), "must not leak", new NoteMetadata()); }
                    catch (IOException) { refused = true; }
                    catch (UnauthorizedAccessException) { refused = true; }
                    Check(refused && !File.Exists(unsaved), "A failed ownership write cannot leave an unowned local document.");
                }
                finally { Directory.Delete(ledger); }
                string typed = Save(repo, "Account A offline text", false);
                var originalCreation = new DateTime(2024, 6, 7, 8, 9, 10, DateTimeKind.Utc);
                string pending = Save(repo, "Account A offline picture", true, originalCreation);
                var owners = JObject.Parse(File.ReadAllText(ledger));
                Check((string)owners[Path.GetFileName(typed)] == a.UserId && (string)owners[Path.GetFileName(pending)] == a.UserId,
                    "A's ownership is already durable before any network sync.");
                string typedName = Path.GetFileName(typed), pictureName = Path.GetFileName(pending);
                Wait(sync.SyncNow());
                Check(wire.Titles.Count == 2 && wire.Titles.Contains("Account A offline picture") &&
                    wire.Titles.Contains("Account A offline text") && wire.Images == 1,
                    "The first active account sends both local files and exactly one embedded attachment.");
                var aUpload = wire.Uploaded;
                byte[] aImage = wire.LastImage;
                string aImageId = wire.ImageId;
                var aStateBeforeSwitch = CloudStore.ReadState(a.UserId);
                string aStatePath = Path.Combine(CloudStore.Root, a.UserId, "sync.json");
                byte[] aStateBytes = File.ReadAllBytes(aStatePath);
                Check((DateTime?)aUpload["contentCreatedAt"] == originalCreation &&
                    Storage.Metadata(pending).CreatedAtUtc == originalCreation,
                    "The first sync sends the original offline creation time and keeps it after acknowledgement.");

                Task waitingProfile = ProfileBrowserHandoff.Open(new Uri("https://notes.example.invalid/"),
                    path => null, sync.IssueBrowserProfileCode, sync.AccountLifetimeToken);
                Wait(sync.SignOut());
                bool closedProfile = false;
                try { Wait(waitingProfile); } catch (OperationCanceledException) { closedProfile = true; }
                Check(closedProfile && wire.BrowserCodes == 1, "Signing out cancels a waiting browser handoff without issuing another code.");
                string guest = Save(repo, "Guest note", false);
                Check(repo.VisibleFiles().SequenceEqual(new[] { guest }) && File.Exists(typed) && File.Exists(pending),
                    "Signing out keeps the guest note visible and leaves previously synced notes on disk.");
                wire.Session = b;
                wire.Titles.Clear();
                wire.Images = 0;
                string directory = repo.DirectoryPath;
                var currentLocations = AccountStorageLocations.Current;
                var localFiles = new[] { typed, pending, guest }
                    .SelectMany(path => Storage.NoteFileSuffixes.Select(suffix => path + suffix))
                    .Where(File.Exists).ToDictionary(path => path, File.ReadAllBytes);
                int authChecks = wire.AuthChecks;
                var unconfirmed = sync.SignIn(b);
                Wait(unconfirmed);
                Check(!unconfirmed.Result, "Switching to B requires explicit confirmation of the populated directory.");

                bool prompted = false;
                var declined = sync.SignIn(b, confirmLocations: (account, selected) =>
                {
                    prompted = account.UserId == b.UserId && selected.Notes == directory &&
                        selected.Todos == currentLocations.Todos && selected.Images == currentLocations.Images;
                    return null;
                });
                Wait(declined);
                Wait(sync.SyncNow(true));
                Check(prompted && !declined.Result && sync.Session == null && CloudStore.ReadSession() == null &&
                    wire.AuthChecks == authChecks && wire.Titles.Count == 0 && wire.Images == 0,
                    "Cancelling the switch keeps B signed out and prevents manual sync from uploading notes or attachments.");
                Check(repo.DirectoryPath == directory && TodoStore.DirectoryPath == currentLocations.Todos &&
                    AccountStorageLocations.Current.Images == currentLocations.Images &&
                    repo.VisibleFiles().SequenceEqual(new[] { guest }) &&
                    localFiles.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                    File.ReadAllBytes(aStatePath).SequenceEqual(aStateBytes),
                    "Cancelling keeps all storage paths and preserves the original notes, sidecars and A's sync index.");

                var confirmed = sync.SignIn(b, confirmLocations: (account, selected) =>
                    account.UserId == b.UserId && selected.Notes == directory &&
                        selected.Todos == currentLocations.Todos && selected.Images == currentLocations.Images ? selected : null);
                Wait(confirmed);
                var savedSession = CloudStore.ReadSession();
                Check(confirmed.Result && sync.Session != null && sync.Session.UserId == b.UserId &&
                    savedSession != null && savedSession.UserId == b.UserId,
                    "Approving the current directory signs in to B and persists that session.");
                Console.WriteLine("B note pushes: " + string.Join(", ", wire.Titles) + " | B attachment uploads: " + wire.Images);
                var bStateAfterSwitch = CloudStore.ReadState(b.UserId);
                Check(wire.Titles.Count == 3 && new HashSet<string>(wire.Titles).SetEquals(
                    new[] { "Guest note", "Account A offline text", "Account A offline picture" }) && wire.Images == 1 &&
                    new HashSet<string>(repo.VisibleFiles()).SetEquals(new[] { typed, pending, guest }),
                    "B sees and uploads each file in the selected folder, including the original rich note.");
                Check(bStateAfterSwitch.Notes[typedName].Revision > 0 && bStateAfterSwitch.Notes[pictureName].Revision > 0 &&
                    bStateAfterSwitch.Notes[typedName].RemoteId != aStateBeforeSwitch.Notes[typedName].RemoteId &&
                    bStateAfterSwitch.Notes[pictureName].RemoteId != aStateBeforeSwitch.Notes[pictureName].RemoteId &&
                    File.ReadAllBytes(aStatePath).SequenceEqual(aStateBytes),
                    "B receives its own remote note IDs while A's existing cloud sync state remains unchanged.");
                Check(new[] { typed, pending, guest }.All(path => File.ReadAllBytes(path).SequenceEqual(localFiles[path])),
                    "The confirmed switch preserves the original note bodies, including the embedded picture.");

                wire.Session = a;
                wire.Titles.Clear();
                wire.Images = 0;
                Wait(sync.SignIn(a, confirmLocations: (account, selected) => selected));
                Console.WriteLine("A note pushes: " + string.Join(", ", wire.Titles) + " | A attachment uploads: " + wire.Images + " | " + sync.Status);
                var aStateAfterReturn = CloudStore.ReadState(a.UserId);
                string guestName = Path.GetFileName(guest);
                Check(wire.Titles.SequenceEqual(new[] { "Guest note" }) && wire.Images == 0 &&
                    new HashSet<string>(repo.VisibleFiles()).SetEquals(new[] { typed, pending, guest }) &&
                    aStateAfterReturn.Notes[typedName].RemoteId == aStateBeforeSwitch.Notes[typedName].RemoteId &&
                    aStateAfterReturn.Notes[pictureName].RemoteId == aStateBeforeSwitch.Notes[pictureName].RemoteId &&
                    aStateAfterReturn.Notes[guestName].RemoteId != bStateAfterSwitch.Notes[guestName].RemoteId,
                    "Returning to A reuses its existing copies and only syncs the newly discovered file.");
                wire.Session = b;
                wire.Titles.Clear();
                Wait(sync.SignIn(b, confirmLocations: (account, selected) => selected));
                var bStateAfterReturn = CloudStore.ReadState(b.UserId);
                Check(wire.Titles.Count == 0 && wire.Images == 0 &&
                    bStateAfterReturn.Notes.All(pair => pair.Value.RemoteId == bStateAfterSwitch.Notes[pair.Key].RemoteId),
                    "Returning to B again reuses all of its remote copies without any duplicate upload.");
                var sameAccount = sync.SignIn(b);
                Wait(sameAccount);
                Check(sameAccount.Result && wire.Titles.Count == 0 && wire.Images == 0,
                    "Signing in again to the same account requires no confirmation and leaves acknowledged notes intact.");
                wire.Session = a;
                Wait(sync.SignIn(a, confirmLocations: (account, selected) => selected));
                wire.Uploaded = aUpload;
                wire.LastImage = aImage;
                wire.ImageId = aImageId;
                var webId = Guid.NewGuid().ToString();
                var browserCreated = new DateTime(2024, 8, 1, 18, 20, 30, DateTimeKind.Utc);
                wire.RemoteChange = JObject.FromObject(new { id = webId, revision = 1, createdAt = browserCreated,
                    document = new { title = "Browser note", text = "Web content", themeId = 1, attachments = new[] { wire.ImageId } } });
                Wait(sync.SyncNow());
                string downloaded = Path.Combine(repo.DirectoryPath, "cloud-" + webId + ".rtf");
                var webNote = repo.Load(downloaded);
                Check(NoteDocumentRtf.PreviewText(webNote).Contains("Web content") && NoteDocumentRtf.PreviewText(webNote).Contains("[图片]"),
                    "A text-and-image web note opens with its text and embedded picture in the WPF editor.");
                string coldPreview = repo.ReadPreview(downloaded);
                Check(coldPreview.Contains("Web content") && coldPreview.Contains("[图片]"),
                    "An uncached image note retains text and the picture marker in the sanitized preview.");
                Check(sync.NoteCreatedAtUtc(Path.GetFileName(downloaded)) == browserCreated,
                    "Cloud records without an original client timestamp use their server creation time.");
                string copyId = Guid.NewGuid().ToString();
                wire.RemoteChange = JObject.FromObject(new { id = copyId, revision = 1, createdAt = browserCreated,
                    contentCreatedAt = originalCreation, document = wire.Uploaded["document"].DeepClone() });
                Wait(sync.SyncNow());
                string cloudCopyPath = Path.Combine(repo.DirectoryPath, "cloud-" + copyId + ".rtf");
                var cloudCopy = repo.Load(cloudCopyPath);
                Check(NoteDocumentRtf.PreviewText(cloudCopy).Contains("[图片]"),
                    "The native inline attachment also survives a full download into a new WPF document.");
                Check(Storage.Metadata(cloudCopyPath).CreatedAtUtc == originalCreation,
                    "A freshly downloaded note records the first device's creation time on disk.");
                wire.RemoteChange = JObject.FromObject(new { id = copyId, revision = 2, createdAt = browserCreated,
                    document = wire.Uploaded["document"].DeepClone() });
                Wait(sync.SyncNow());
                Check(Storage.Metadata(cloudCopyPath).CreatedAtUtc == originalCreation &&
                    sync.NoteCreatedAtUtc(Path.GetFileName(cloudCopyPath)) == originalCreation,
                    "A later compatible sync without the optional timestamp preserves the installed creation time.");

                string laterId = Guid.NewGuid().ToString("D");
                byte[] previousVersion = File.ReadAllBytes(cloudCopyPath);
                wire.RemotePage = new JArray(JObject.FromObject(new { id = copyId, revision = 3 }),
                    JObject.FromObject(new { id = laterId, revision = 1, document = new { title = "Later note", text = "Still synced" } }));
                wire.RemoteCursor = "4";
                Wait(sync.SyncNow());
                var recoveryState = CloudStore.ReadState(a.UserId);
                long rejected;
                Check(recoveryState.Cursor == "4" && recoveryState.RejectedDocuments.TryGetValue(copyId, out rejected) &&
                    rejected == 3 && !recoveryState.Deferred.ContainsKey(copyId) &&
                    previousVersion.SequenceEqual(File.ReadAllBytes(cloudCopyPath)) &&
                    repo.ReadPreview(Path.Combine(repo.DirectoryPath, "cloud-" + laterId + ".rtf")).Contains("Still synced"),
                    "An incomplete remote note keeps the previous file while the published cursor and other notes advance.");
                wire.RemoteChange = JObject.FromObject(new { id = copyId, revision = 4,
                    document = new { title = "Corrected revision", text = "Recovered content" } });
                Wait(sync.SyncNow());
                Check(!CloudStore.ReadState(a.UserId).RejectedDocuments.ContainsKey(copyId) &&
                    repo.ReadPreview(cloudCopyPath).Contains("Recovered content"),
                    "A newer complete revision replaces the rejected revision and clears its status.");

                wire.Revoked = true;
                Wait(sync.SyncNow());
                Check(sync.NeedsLogin && sync.Session.UserId == a.UserId, "The revoked session retains A's offline identity.");
                var expired = Save(repo, "Offline after expiry", false);
                Check(!CloudStore.BelongsTo(expired, b.UserId), "Offline saves under an expired identity retain that identity.");
            }
            CheckCredentialRecovery(repo, b, a);
            CheckOwnershipCompatibility(args[0], a, b);
            CheckLegacyLocalRecovery(args[0], a, b);
            CheckCrossDeviceIdentity(args[0]);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
