using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace TldModManager
{
    internal enum AutomaticCheckInterval
    {
        EveryMenu, Minutes5, Minutes15, Minutes30, Hour, Hours3, Hours6, Hours12, Hours24
    }

    internal sealed class UpdateCheckHistory
    {
        internal readonly record struct RepositoryVisit(DateTimeOffset LastAttempt, DateTimeOffset LastSuccess, bool Pending);

        private sealed class State
        {
            public State() { }
            public DateTimeOffset LastAutomaticAttempt { get; set; }
            public Dictionary<string, RepositoryVisit> Repositories { get; set; }
        }

        private static readonly Lazy<UpdateCheckHistory> Current =
            new(() => new UpdateCheckHistory(Path.Combine(DllPackage.Root, "UpdateCheckHistory.json")));
        internal static UpdateCheckHistory Session => Current.Value;

        private readonly string path;
        private readonly Dictionary<string, RepositoryVisit> repositories;
        private DateTimeOffset lastAutomaticAttempt;
        private bool dirty;

        internal UpdateCheckHistory(string path)
        {
            this.path = path;
            State state = null;
            try
            {
                if (File.Exists(path)) state = JsonSerializer.Deserialize<State>(File.ReadAllText(path));
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { }
            lastAutomaticAttempt = state?.LastAutomaticAttempt ?? default;
            repositories = new(StringComparer.OrdinalIgnoreCase);
            if (state?.Repositories != null)
                foreach (var item in state.Repositories) repositories[item.Key] = item.Value;
        }

        internal bool IsDue(AutomaticCheckInterval interval, DateTimeOffset now)
        {
            if (interval == AutomaticCheckInterval.EveryMenu || lastAutomaticAttempt == default ||
                lastAutomaticAttempt > now) return true;
            return now - lastAutomaticAttempt >= TimeSpan.FromMinutes(interval switch
            {
                AutomaticCheckInterval.Minutes5 => 5,
                AutomaticCheckInterval.Minutes15 => 15,
                AutomaticCheckInterval.Minutes30 => 30,
                AutomaticCheckInterval.Hours3 => 180,
                AutomaticCheckInterval.Hours6 => 360,
                AutomaticCheckInterval.Hours12 => 720,
                AutomaticCheckInterval.Hours24 => 1440,
                _ => 60
            });
        }

        internal void StartAutomatic(DateTimeOffset now)
        {
            lastAutomaticAttempt = now;
            dirty = true;
            Save();
        }

        internal RepositoryVisit Visit(string repository) =>
            repository != null && repositories.TryGetValue(repository, out var visit) ? visit : default;

        internal int Compare(string left, string right)
        {
            var a = Visit(left);
            var b = Visit(right);
            bool aPending = a.Pending || a.LastSuccess == default;
            bool bPending = b.Pending || b.LastSuccess == default;
            int priority = bPending.CompareTo(aPending);
            if (priority != 0) return priority;
            priority = aPending ? a.LastAttempt.CompareTo(b.LastAttempt) : a.LastSuccess.CompareTo(b.LastSuccess);
            return priority != 0 ? priority : StringComparer.OrdinalIgnoreCase.Compare(left, right);
        }

        internal void Record(string repository, DateTimeOffset attempt, DateTimeOffset success, bool pending)
        {
            var previous = Visit(repository);
            if (attempt == default && success <= previous.LastSuccess && !pending) return;
            var updated = new RepositoryVisit(attempt > previous.LastAttempt ? attempt : previous.LastAttempt,
                !pending && success > previous.LastSuccess ? success : previous.LastSuccess, pending);
            if (updated == previous) return;
            repositories[repository] = updated;
            dirty = true;
        }

        internal void Save()
        {
            if (!dirty) return;
            string temporary = path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(temporary, JsonSerializer.Serialize(new State
                {
                    LastAutomaticAttempt = lastAutomaticAttempt,
                    Repositories = repositories
                }));
                File.Move(temporary, path, true);
                dirty = false;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
