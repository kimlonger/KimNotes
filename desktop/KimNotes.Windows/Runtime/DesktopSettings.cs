using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KimNotes.utils;
using KimNotes.Windows.Notes;
using Microsoft.Win32;

namespace KimNotes.Windows.Runtime
{
    internal sealed class DesktopSettings
    {
        private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string LegacyStartupName = "小羊便签";
        private readonly NoteWorkspace notes;
        private readonly GlobalHotkeys hotkeys;
        private readonly CloudSync cloud;
        private readonly Action<bool> applyWindows;
        private readonly Action applyTransfer;

        internal DesktopSettings(NoteWorkspace notes, GlobalHotkeys hotkeys, CloudSync cloud,
            Action<bool> applyWindows, Action applyTransfer)
        {
            this.notes = notes; this.hotkeys = hotkeys; this.cloud = cloud;
            this.applyWindows = applyWindows; this.applyTransfer = applyTransfer;
        }

        internal string Apply(Dictionary<string, string> changes)
        {
            var before = InitConfig.Snapshot();
            var existingHotkeys = GlobalHotkeys.Read();
            string formerDirectory = notes.Repository.DirectoryPath;
            string formerTodos = TodoStore.DirectoryPath;
            bool wasIncognito = Storage.Incognito;
            bool show = InitConfig.ShowTaskbarIcons;
            bool relocated = false;
            bool privacyChanged = false;
            bool todosChanged = false;
            bool keysChanged = false;
            bool persisted = false;
            bool lockedNotes = false;
            bool notesClosed = false;
            Action restoreCloudDirectory = null;
            var startupBefore = new Dictionary<string, (object Value, RegistryValueKind Kind)>(StringComparer.OrdinalIgnoreCase);
            using var migration = new StorageLocationMigration();
            try
            {
                var updated = new Dictionary<string, string>(changes);
                string Target(string key) => updated.TryGetValue(key, out var proposed) ? proposed : InitConfig.GetConfigValue(key);
                string notesPath = Path.GetFullPath(Path.Combine(Target("notesPath"), "."));
                string imagesPath = Path.GetFullPath(Path.Combine(Target("imagesPath"), "."));
                string todosPath = Path.GetFullPath(Path.Combine(Target(InitConfig.TodoDirectoryKey), "."));
                string formerImages = Path.GetFullPath(Path.Combine(InitConfig.GetConfigValue("imagesPath"), "."));
                bool newPrivacy = bool.Parse(Target("checkBox3"));
                bool directoryChanged = !string.Equals(formerDirectory, notesPath, StringComparison.OrdinalIgnoreCase);
                bool imagesChanged = !string.Equals(formerImages, imagesPath, StringComparison.OrdinalIgnoreCase);
                todosChanged = !string.Equals(formerTodos, todosPath, StringComparison.OrdinalIgnoreCase);
                bool migrateNotes = directoryChanged &&
                    (!updated.TryGetValue("migrateNotesPath", out var notesChoice) || bool.Parse(notesChoice));
                bool migrateImages = imagesChanged &&
                    updated.TryGetValue("migrateImagesPath", out var imagesChoice) && bool.Parse(imagesChoice);
                bool migrateTodos = todosChanged &&
                    (!updated.TryGetValue("migrateTodosPath", out var todosChoice) || bool.Parse(todosChoice));
                updated.Remove("migrateNotesPath");
                updated.Remove("migrateImagesPath");
                updated.Remove("migrateTodosPath");
                privacyChanged = newPrivacy != wasIncognito;
                if ((directoryChanged || todosChanged || privacyChanged) && cloud.IsCloudOperationActive)
                    return "云端操作正在进行，结束后可保存这项更改。";
                if (directoryChanged)
                {
                    lockedNotes = cloud.TryBeginDirectoryChange();
                    if (!lockedNotes) return "云端操作正在进行，结束后可保存这项更改。";
                    updated[CloudStore.OriginalNotesDirectoryKey] = CloudStore.OriginalNotesDirectory;
                }
                // A write to an open note can recreate the previous directory. Check the source first.
                if (migrateNotes) StorageLocationMigration.ReadSource(formerDirectory);
                if (migrateImages) StorageLocationMigration.ReadSource(formerImages);
                if (migrateTodos) StorageLocationMigration.ReadSource(formerTodos);
                if (((directoryChanged || privacyChanged) && !CloudSync.FlushOpen()) ||
                    ((directoryChanged || todosChanged || privacyChanged) && !TodoStore.TryFlush()))
                    return "有未保存的内容，请先处理保存失败再切换。";
                if (updated.TryGetValue(AccountStorageLocations.RequiredEmptyRootKey, out var emptyRoot))
                {
                    updated.Remove(AccountStorageLocations.RequiredEmptyRootKey);
                    AccountStorageLocations.RequireEmptyDirectory(emptyRoot);
                    AccountStorageLocations.RequireEmptyDirectory(notesPath, allowMissing: true);
                    AccountStorageLocations.RequireEmptyDirectory(todosPath, allowMissing: true);
                    AccountStorageLocations.RequireEmptyDirectory(imagesPath, allowMissing: true);
                }
                if (updated.ContainsKey("notesPath")) StorageLocationMigration.CheckWritableDirectory(notesPath);
                if (updated.ContainsKey("imagesPath")) StorageLocationMigration.CheckWritableDirectory(imagesPath);
                if (updated.ContainsKey(InitConfig.TodoDirectoryKey)) StorageLocationMigration.CheckWritableDirectory(todosPath);
                if (migrateNotes)
                {
                    migration.Prepare(formerDirectory, notesPath, isNoteDirectory: true);
                    migration.PrepareNoteSync(formerDirectory, notesPath, CloudStore.OriginalNotesDirectory);
                }
                if (migrateImages) migration.Prepare(formerImages, imagesPath, isNoteDirectory: false);
                if (migrateTodos) migration.PrepareTodos(formerTodos, todosPath);
                migration.Apply();
                if (todosChanged) TodoStore.ValidateStorageDirectory(todosPath);
                // Validate the new index before publishing the directory setting, including its on-disk backup.
                CloudState nextState = directoryChanged && cloud.Session != null
                    ? CloudStore.ReadState(cloud.Session.UserId, notesPath, updated[CloudStore.OriginalNotesDirectoryKey]) : null;
                updated["notesPath"] = notesPath;
                updated["imagesPath"] = imagesPath;
                if (updated.ContainsKey(InitConfig.TodoDirectoryKey)) updated[InitConfig.TodoDirectoryKey] = todosPath;
                var keys = existingHotkeys.Keys.ToDictionary(key => key, Target);
                keysChanged = keys.Any(pair => pair.Value != existingHotkeys[pair.Key]);
                if (keysChanged) hotkeys.Apply(keys);
                if (updated.ContainsKey("checkBox1"))
                {
                    bool enableStartup = bool.Parse(Target("checkBox1"));
                    var entries = StartupEntries(Storage.Root, typeof(DesktopSettings).Assembly.Location, enableStartup);
                    using (var registry = Registry.CurrentUser.CreateSubKey(StartupKey))
                    {
                        foreach (var entry in entries)
                        {
                            var old = registry.GetValue(entry.Key, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                            startupBefore.Add(entry.Key, (old, old == null ? RegistryValueKind.Unknown : registry.GetValueKind(entry.Key)));
                            SetStartupEntry(registry, entry.Key, entry.Value, RegistryValueKind.String);
                        }
                    }
                }
                updated["pasteShortcutVersion"] = "3";
                notes.IncludeCurrentSize(updated);
                InitConfig.SetConfigValues(updated);
                persisted = true;
                if (directoryChanged) restoreCloudDirectory = cloud.SwitchNoteDirectory(nextState);
                if ((privacyChanged || directoryChanged) && !newPrivacy) CloudStore.MigrateLegacyLocalNotes();
                if (privacyChanged) cloud.ApplyPrivacyMode();
                if (privacyChanged || todosChanged) TodoStore.ReloadStorage();
                applyWindows(InitConfig.ShowTaskbarIcons);
                applyTransfer();
                notes.UpdateDefaultTheme();
                if (migrateNotes)
                {
                    relocated = true;
                    notes.RelocateNotes(formerDirectory, notesPath);
                }
                if (privacyChanged)
                {
                    DesktopSession.Restoring = true;
                    notesClosed = true;
                    try { notes.CloseNotesWithoutSaving(); }
                    finally { DesktopSession.Restoring = false; }
                    if (newPrivacy) notes.New();
                    else notes.Restore();
                }
                Storage.NotifyNotesChanged();
                if (directoryChanged && !migrateNotes) notes.ParkNotes(formerDirectory);
                migration.Complete();
                return null;
            }
            catch (Exception error)
            {
                try
                {
                    if (persisted)
                    {
                        string changedDirectory = notes.Repository.DirectoryPath;
                        InitConfig.Restore(before);
                        restoreCloudDirectory?.Invoke();
                        if (privacyChanged) cloud.ApplyPrivacyMode();
                        if (privacyChanged || todosChanged) TodoStore.ReloadStorage();
                        if (relocated) notes.RelocateNotes(changedDirectory, formerDirectory);
                        applyWindows(show);
                        notes.UpdateDefaultTheme();
                        if (notesClosed) notes.Restore();
                        applyTransfer();
                    }
                    if (keysChanged) hotkeys.Apply(existingHotkeys);
                    if (startupBefore.Count > 0)
                        using (var registry = Registry.CurrentUser.CreateSubKey(StartupKey))
                            foreach (var pair in startupBefore) SetStartupEntry(registry, pair.Key, pair.Value.Value, pair.Value.Kind);
                }
                catch (Exception rollbackError) { Program.LogError(rollbackError); }
                Program.LogError(error);
                return error.Message + migration.RollBack();
            }
            finally
            {
                if (lockedNotes) cloud.EndDirectoryChange();
            }
        }

        internal static IReadOnlyDictionary<string, string> StartupEntries(string dataRoot, string executablePath, bool enabled)
        {
            var entries = new Dictionary<string, string>
            {
                [typeof(DesktopSettings).Assembly.GetName().Name] = enabled ? StartupCommand(executablePath) : null
            };
            if (DesktopInstance.UsesLegacyProfile(dataRoot)) entries.Add(LegacyStartupName, null);
            return entries;
        }

        internal static void RefreshStartupCommand(bool manualLaunch)
        {
            if (!DesktopInstance.UsesLegacyProfile(Storage.Root)) return;
            var assembly = typeof(DesktopSettings).Assembly;
            string name = assembly.GetName().Name;
            bool enabled = bool.TryParse(InitConfig.GetConfigValue("checkBox1"), out bool startup) && startup;
            if (!enabled) return;
            bool registerPackage = manualLaunch && NotesProcess.IsPackagedExecutable(assembly.Location);
            try
            {
                using (var registry = registerPackage ? Registry.CurrentUser.CreateSubKey(StartupKey) :
                    Registry.CurrentUser.OpenSubKey(StartupKey, writable: true))
                {
                    if (registry == null) return;
                    object value = registry.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (value != null && !(value is string)) return;
                    var current = (string)value;
                    var replacement = UpdatedStartupCommand(current, assembly.Location, manualLaunch);
                    if (replacement != null) SetStartupEntry(registry, name, replacement, RegistryValueKind.String);
                    if (registerPackage && string.Equals(replacement ?? current, StartupCommand(assembly.Location), StringComparison.OrdinalIgnoreCase))
                        registry.DeleteValue(LegacyStartupName, throwOnMissingValue: false);
                }
            }
            catch (Exception error) when (error is UnauthorizedAccessException || error is System.Security.SecurityException ||
                error is IOException || error is BadImageFormatException || error is ArgumentException)
            {
                Program.LogError(error);
            }
        }

        internal static string UpdatedStartupCommand(string current, string executablePath, bool manualLaunch)
        {
            string desired = StartupCommand(executablePath);
            if (string.Equals(current, QuoteExecutable(executablePath), StringComparison.OrdinalIgnoreCase)) return desired;
            if (!manualLaunch || !NotesProcess.IsPackagedExecutable(executablePath) || string.Equals(current, desired, StringComparison.OrdinalIgnoreCase))
                return null;
            if (string.IsNullOrEmpty(current)) return desired;
            if (current[0] != '"') return null;

            int closingQuote = current.IndexOf('"', 1);
            if (closingQuote <= 1) return null;
            string arguments = current.Substring(closingQuote + 1).Trim();
            if (arguments.Length != 0 && !string.Equals(arguments, DesktopInstance.StartupArgument, StringComparison.OrdinalIgnoreCase))
                return null;
            string previousPath = current.Substring(1, closingQuote - 1);
            if (!Path.IsPathRooted(previousPath)) return null;

            if (File.Exists(previousPath))
            {
                var previousVersion = NotesProcess.GetExecutableVersion(previousPath, NotesProcess.CurrentAssembly);
                return previousVersion != null && previousVersion <= NotesProcess.CurrentVersion ? desired : null;
            }

            string previousName = Path.GetFileName(previousPath);
            return NotesProcess.IsPackagedExecutable(previousPath) ||
                string.Equals(previousName, NotesProcess.CurrentAssembly + ".exe", StringComparison.OrdinalIgnoreCase) ? desired : null;
        }

        private static string QuoteExecutable(string path) => "\"" + path + "\"";

        private static string StartupCommand(string path) => QuoteExecutable(path) + " " + DesktopInstance.StartupArgument;

        private static void SetStartupEntry(RegistryKey registry, string name, object value, RegistryValueKind kind)
        {
            if (value == null) registry.DeleteValue(name, false);
            else registry.SetValue(name, value, kind);
        }
    }
}
