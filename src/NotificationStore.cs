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
        public bool ToastPending { get; set; }
        public HashSet<string> Targets { get; set; }
        public ManualDependencyNotice? Dependency { get; set; }
    }

    internal sealed class NotificationStore
    {
        internal const string DeferredExitKey = "exit-deferred";
        private const int HistoryLimit = 60;
        private const int FileLimit = 4 * 1024 * 1024;
        private readonly string path;
        internal readonly List<ManagerNotification> Items = new();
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
                            Dirty = true;
                        }
                        if (item.Resolved && item.Key.StartsWith("transaction:", StringComparison.Ordinal)) continue;
                        Items.Add(item);
                    }
                TrimHistory();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }

        private static bool IsAttemptHistoryKey(string key) =>
            key == DeferredExitKey || key.StartsWith("install:", StringComparison.Ordinal);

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
            bool fresh = existing == null || existing.Resolved ||
                targets != null && existing.Targets != null && !targets.IsSubsetOf(existing.Targets);
            if (existing == null)
            {
                existing = new ManagerNotification { Key = key };
                Items.Insert(0, existing);
            }
            else if (!fresh && existing.Title == title && existing.Detail == detail && existing.Mod == mod &&
                existing.Action == action && existing.Level == level && existing.Dependency == dependency &&
                (targets == null || existing.Targets != null && targets.SetEquals(existing.Targets))) return false;
            if (fresh)
            {
                existing.Time = DateTimeOffset.UtcNow;
                existing.Read = false;
                existing.ToastPending = Toasts;
                existing.Resolved = false;
                Items.Remove(existing);
                Items.Insert(0, existing);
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

        internal void MarkRead(ManagerNotification item)
        {
            if (item.Read) return;
            item.Read = true;
            Dirty = true;
        }

        internal void MarkAllRead()
        {
            foreach (var item in Items) MarkRead(item);
        }

        internal void ClearResolved() => Dirty |= Items.RemoveAll(item => item.Resolved) != 0;

        internal void Remove(string key) => Dirty |= Items.RemoveAll(item => item.Key == key) != 0;

        internal void SuppressToast(string key)
        {
            var item = Items.Find(entry => entry.Key == key);
            if (item?.ToastPending != true) return;
            item.ToastPending = false;
            Dirty = true;
        }

        internal void Dismiss(ManagerNotification item)
        {
            if (item.Resolved) Dirty |= Items.Remove(item);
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
                    if (item.ToastPending) count++;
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
            Items.RemoveAll(item => item.Resolved && ++resolved > HistoryLimit);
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
