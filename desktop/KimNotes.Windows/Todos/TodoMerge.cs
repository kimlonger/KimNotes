using System;
using System.Collections.Generic;

namespace KimNotes.utils
{
    internal static partial class TodoStore
    {
        private static T MergeValue<T>(T original, T local, T remote, ref bool conflict)
        {
            var comparer = EqualityComparer<T>.Default;
            if (comparer.Equals(local, original) || comparer.Equals(local, remote)) return remote;
            if (comparer.Equals(remote, original)) return local;
            conflict = true;
            return remote;
        }

        // PostgreSQL timestamps have microsecond precision. A round trip must not look like an edit.
        private static DateTime? LocalTime(DateTime? value)
        {
            if (!value.HasValue) return null;
            var time = value.Value.Kind == DateTimeKind.Utc ? value.Value.ToLocalTime() : value.Value;
            return time.AddTicks(-(time.Ticks % 10));
        }

        // Keep the original local ticks for open editors, reminders and legacy detail records.
        internal static bool SameTime(DateTime? a, DateTime? b) => LocalTime(a) == LocalTime(b);

        private static DateTime? ReconcileTime(DateTime? local, DateTime? remote) =>
            SameTime(local, remote) ? local : remote?.ToLocalTime();

        private static void PreserveOfflineCopy(TodoItem item)
        {
            var copy = item.Copy();
            copy.Id = nextId++;
            copy.CloudId = null;
            copy.CloudBase = null;
            copy.CloudRevision = copy.CloudSyncedRevision = 0;
            copy.CloudRevisionUnknown = copy.CloudDetailsPending = false;
            copy.DownloadedFromCloud = copy.LocalRecovery = true;
            copy.DeletedAt = null;
            items.Add(copy);
        }

        private static bool MergePending(TodoItem item, TodoCloudEntry remote)
        {
            var original = item.CloudBase;
            var incoming = new TodoValues
            {
                Text = remote.Text,
                Due = LocalTime(remote.DueAt),
                Repeat = remote.Repeat,
                Done = remote.Done,
                DoneAt = LocalTime(remote.DoneAt),
                Priority = remote.Priority ?? item.Priority,
                Pinned = remote.Pinned ?? item.Pinned
            };
            // Old clients did not persist the baseline. Never guess which of two
            // different values was edited when the old version is unavailable.
            bool conflict = false;
            var basis = original ?? new TodoValues(item);
            var text = MergeValue(basis.Text, item.Text, incoming.Text, ref conflict);
            var schedule = MergeValue((LocalTime(basis.Due), basis.Repeat), (LocalTime(item.Due), item.Repeat),
                (incoming.Due, incoming.Repeat), ref conflict);
            // Checking the same task on two devices is a single completion.
            var completion = item.Done && incoming.Done && !basis.Done
                ? (incoming.Done, incoming.DoneAt)
                : MergeValue((basis.Done, LocalTime(basis.DoneAt)), (item.Done, LocalTime(item.DoneAt)),
                    (incoming.Done, incoming.DoneAt), ref conflict);
            var priority = MergeValue(basis.Priority, item.Priority, incoming.Priority, ref conflict);
            var pinned = MergeValue(basis.Pinned, item.Pinned, incoming.Pinned, ref conflict);

            if (original == null && (text != item.Text || schedule != (LocalTime(item.Due), item.Repeat) ||
                completion != (item.Done, LocalTime(item.DoneAt)) || priority != item.Priority ||
                pinned != item.Pinned)) conflict = true;
            if (conflict) PreserveOfflineCopy(item);

            item.Text = text;
            item.Created = ReconcileTime(item.Created, remote.CreatedAt).Value;
            item.Due = ReconcileTime(item.Due, schedule.Item1);
            item.Repeat = schedule.Item2;
            item.Done = completion.Item1;
            item.DoneAt = ReconcileTime(item.DoneAt, completion.Item2);
            item.Priority = priority;
            item.Pinned = pinned;
            item.CloudDetailsPending = (item.CloudDetailsPending && !remote.Priority.HasValue) ||
                priority != incoming.Priority || pinned != incoming.Pinned;
            bool pending = text != incoming.Text || schedule != (incoming.Due, incoming.Repeat) ||
                completion != (incoming.Done, incoming.DoneAt) || (item.CloudDetailsPending && remote.Priority.HasValue);
            item.CloudSyncedRevision = remote.Revision;
            item.CloudRevision = pending ? remote.Revision + 1 : remote.Revision;
            item.CloudBase = pending ? incoming : null;
            item.CloudRevisionUnknown = false;
            return true;
        }
    }
}
