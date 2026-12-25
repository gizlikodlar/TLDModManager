using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace TldModManager
{
    internal enum NotificationLevel { Error, Warning, Information, Success }

    internal readonly record struct ManualDependencyNotice(string Name, string File, string MinimumAssemblyVersion,
        bool Plugin, string Repository);

    internal sealed class ManagerNotification
    {
        public string Key { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        public string Mod { get; set; }
        public string Action { get; set; }
        public NotificationLevel Level { get; set; }
        public DateTimeOffset Time { get; set; }
        public bool Read { get; set; }
        public bool Resolved { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Dismissed { get; set; }
        public bool ToastPending { get; set; }
        public HashSet<string> Targets { get; set; }
        public ManualDependencyNotice? Dependency { get; set; }
    }

    internal sealed class NotificationStore
    {
        internal const string DeferredExitKey = "exit-deferred";
        internal const string ManualDependencyPrefix = "manual-dependency:";
        private const int HistoryLimit = 60;
        private const int FileLimit = 4 * 1024 * 1024;
        private readonly string path;
        internal readonly List<ManagerNotification> Items = new();
        private List<ManagerNotification> visibleItems;
        internal List<ManagerNotification> VisibleItems => visibleItems ??= Items.FindAll(item => !item.Dismissed);
        internal bool Toasts = true;
        internal bool Dirty { get; private set; }

        public sealed class Snapshot
        {
            public bool Toasts { get; set; } = true;
            public List<ManagerNotification> Items { get; set; }
        }

        internal NotificationStore(string path)
        {
            this.path = path;
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length > FileLimit) return;
                var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path));
                if (snapshot?.Items == null) return;
                Toasts = snapshot.Toasts;
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in snapshot.Items)
                    if (item?.Key is { Length: > 0 and <= 512 } && item.Title is { Length: > 0 and <= 240 } &&
                        item.Detail is { Length: <= 3800 } && keys.Add(item.Key))
                    {
                        if (!item.Resolved && IsAttemptHistoryKey(item.Key))
                        {
                            item.Resolved = true;
                            // A previous session's terminal failure should not announce itself again.
                            item.ToastPending = false;
                            Dirty = true;
                        }
                        if (item.Dismissed && !CanDismiss(item)) item.Dismissed = false;
                        if (item.ToastPending && (!Toasts || item.Resolved || item.Read || item.Dismissed ||
                            item.Key.StartsWith("transaction:", StringComparison.Ordinal)))
                        {
                            item.ToastPending = false;
                            Dirty = true;
                        }
                        Items.Add(item);
                    }
                TrimHistory();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }

        internal static bool IsAttemptHistoryKey(string key) =>
            key == DeferredExitKey || key.StartsWith("install:", StringComparison.Ordinal) ||
            key.StartsWith(ManualDependencyPrefix, StringComparison.Ordinal);

        private static bool IsOperationFailure(string key) =>
            key.StartsWith("failure:", StringComparison.Ordinal) || key.StartsWith("file-update:", StringComparison.Ordinal);

        internal static bool CanDismiss(ManagerNotification item) => item.Resolved || item.Action != "recovery" &&
            (IsOperationFailure(item.Key) || item.Key.StartsWith("catalog:", StringComparison.Ordinal));

        internal static bool CanOpenAction(ManagerNotification item) => !item.Resolved ||
            item.Action == "dependency-releases" && item.Key.StartsWith(ManualDependencyPrefix, StringComparison.Ordinal);

        internal void ReconcileRemovedOperationFailures(List<ModRow> inventory)
        {
            foreach (var item in Items.ToArray())
            {
                if (item.Resolved || !IsOperationFailure(item.Key)) continue;
                string file = item.Key.Substring(item.Key.IndexOf(':') + 1);
                if (inventory.Exists(row => string.Equals(row.File, file, StringComparison.OrdinalIgnoreCase)))
                    continue;
                Set(item.Key, null, null, default);
                SuppressToast(item.Key);
            }
        }

        internal bool Set(string key, string title, string detail, NotificationLevel level, string mod = null, string action = null,
            HashSet<string> targets = null, ManualDependencyNotice? dependency = null)
        {
            var existing = Items.Find(item => item.Key == key);
            if (detail == null)
            {
                if (existing == null || existing.Resolved) return false;
                existing.Resolved = true;
                Dirty = true;
                TrimHistory();
                return false;
            }
            if (detail.Length > 3800) detail = detail.Substring(0, 3799) + "...";
            bool sameContent = existing != null && existing.Title == title && existing.Detail == detail &&
                existing.Mod == mod && existing.Action == action && existing.Level == level && existing.Dependency == dependency &&
                (targets == null || existing.Targets != null && targets.SetEquals(existing.Targets));
            bool fresh = existing == null || existing.Resolved ||
                existing.Dismissed && (!sameContent || IsOperationFailure(key)) ||
                targets != null && existing.Targets != null && !targets.IsSubsetOf(existing.Targets);
            if (existing == null)
            {
                existing = new ManagerNotification { Key = key };
                Items.Insert(0, existing);
            }
            else if (!fresh && sameContent) return false;
            if (fresh)
            {
                existing.Time = DateTimeOffset.UtcNow;
                existing.Read = false;
                existing.ToastPending = Toasts;
                existing.Resolved = false;
                existing.Dismissed = false;
                Items.Remove(existing);
                Items.Insert(0, existing);
                visibleItems = null;
            }
            existing.Title = title;
            existing.Detail = detail;
            existing.Level = level;
            existing.Mod = mod;
            existing.Action = action;
            existing.Targets = targets;
            existing.Dependency = dependency;
            if (IsAttemptHistoryKey(key)) existing.Resolved = true;
            Dirty = true;
            TrimHistory();
            return fresh;
        }

        internal void BeginTransaction(string id, bool restart)
        {
            string key = "transaction:" + id;
            var pending = Items.Find(item => item.Key == "pending");
            if (pending != null) pending.Key = key;
            Set(key, restart ? "Restart requested" : "Mod changes queued",
                "Waiting for the transaction helper to verify the approved changes.", NotificationLevel.Information);
            MarkRead(Items.Find(item => item.Key == key));
        }

        internal void UpdateTransaction(string key, string title, string detail, NotificationLevel level, bool terminal)
        {
            var item = Items.Find(entry => entry.Key == key);
            if (item == null || item.Resolved) return;
            Set(key, title, detail, level);
            if (!terminal)
            {
                MarkRead(item);
                return;
            }
            item.Resolved = true;
            item.Time = DateTimeOffset.UtcNow;
            item.Read = false;
            item.ToastPending = Toasts;
            Items.Remove(item);
            Items.Insert(0, item);
            ItemsChanged();
            TrimHistory();
        }

        internal void MarkRead(ManagerNotification item)
        {
            if (item.Read && !item.ToastPending) return;
            item.Read = true;
            item.ToastPending = false;
            Dirty = true;
        }

        internal void MarkAllRead()
        {
            foreach (var item in Items) MarkRead(item);
        }

        internal void ClearResolved()
        {
            if (Items.RemoveAll(item => item.Resolved) != 0) ItemsChanged();
        }

        internal void Remove(string key)
        {
            if (Items.RemoveAll(item => item.Key == key) != 0) ItemsChanged();
        }

        internal void SuppressToast(string key)
        {
            var item = Items.Find(entry => entry.Key == key);
            if (item?.ToastPending != true) return;
            item.ToastPending = false;
            Dirty = true;
        }

        internal void Dismiss(ManagerNotification item)
        {
            if (!CanDismiss(item) || !Items.Contains(item)) return;
            if (item.Resolved) Items.Remove(item);
            else
            {
                item.Dismissed = true;
                item.Read = true;
                item.ToastPending = false;
            }
            ItemsChanged();
        }

        internal void ClearAll()
        {
            ClearResolved();
            MarkAllRead();
        }

        internal int PendingToastCount
        {
            get
            {
                if (!Toasts) return 0;
                int count = 0;
                foreach (var item in Items)
                    if (!item.Dismissed && item.ToastPending) count++;
                return count;
            }
        }

        internal void DismissToasts()
        {
            foreach (var item in Items)
            {
                if (!item.ToastPending) continue;
                item.ToastPending = false;
                Dirty = true;
            }
        }

        internal void SetToasts(bool enabled)
        {
            if (Toasts == enabled) return;
            Toasts = enabled;
            if (!enabled) DismissToasts();
            Dirty = true;
        }

        private void TrimHistory()
        {
            int resolved = 0;
            if (Items.RemoveAll(item => item.Resolved && ++resolved > HistoryLimit) != 0) ItemsChanged();
        }

        private void ItemsChanged()
        {
            visibleItems = null;
            Dirty = true;
        }

        internal void Save()
        {
            if (!Dirty) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Snapshot { Items = Items, Toasts = Toasts }));
            File.Move(temporary, path, overwrite: true);
            Dirty = false;
        }
    }
}
