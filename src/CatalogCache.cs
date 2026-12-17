using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    internal static partial class ReleaseChecks
    {
        private static readonly object CatalogLock = new();
        private static Task<CatalogReport> catalogRefresh;
        private static CatalogReport? lastCatalogAttempt;
        private static List<Entry> lastGoodCatalog;
        private static DateTimeOffset catalogExpires;

        internal sealed class CatalogStatistics
        {
            internal bool Extended;
            internal bool Unified;
            internal int ExtendedRequests;
            internal TimeSpan PolicyTime;
            internal TimeSpan DetailsTime;
            internal int Requests => (PolicyTime != default ? 1 : 0) + (DetailsTime != default ? 1 : 0);
            internal bool CacheHit;
            internal bool Stale;
            internal bool Shared;
            internal string RequestIssue, CacheIssue;

            internal void MarkRequest(bool policy, long started)
            {
                var elapsed = TimeSpan.FromTicks(Math.Max(1, (long)((Stopwatch.GetTimestamp() - started) *
                    (TimeSpan.TicksPerSecond / (double)Stopwatch.Frequency))));
                if (policy) PolicyTime = elapsed;
                else DetailsTime = elapsed;
            }
        }

        internal readonly record struct CatalogReport(List<Entry> Entries, CatalogStatistics Statistics);

        internal static List<Entry> GetFreshCatalogEntries()
        {
            lock (CatalogLock)
                return lastCatalogAttempt is CatalogReport cached && !cached.Statistics.Stale &&
                    DateTimeOffset.UtcNow < catalogExpires && ReferenceEquals(cached.Entries, lastGoodCatalog)
                    ? cached.Entries : null;
        }

        internal static async Task<CatalogReport> ReadCatalogReport(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Task<CatalogReport> task;
            bool shared;
            lock (CatalogLock)
            {
                if (lastCatalogAttempt is CatalogReport cached && DateTimeOffset.UtcNow < catalogExpires)
                    return new CatalogReport(cached.Entries, new CatalogStatistics
                    {
                        CacheHit = true,
                        Stale = cached.Statistics.Stale
                    });
                shared = catalogRefresh != null && !catalogRefresh.IsCompleted;
                if (!shared) catalogRefresh = FetchCatalogReport();
                task = catalogRefresh;
            }
            var result = await task.WaitAsync(token).ConfigureAwait(false);
            return shared ? new CatalogReport(result.Entries, new CatalogStatistics
            {
                Shared = true,
                Stale = result.Statistics.Stale
            }) : result;
        }

        private static async Task<CatalogReport> FetchCatalogReport()
        {
            var statistics = new CatalogStatistics();
            List<Entry> entries;
            string failure = null;
            try { entries = await FetchCatalog(statistics).ConfigureAwait(false); }
            catch (Exception error) when (error is JsonException or InvalidOperationException or
                KeyNotFoundException or UriFormatException or IOException)
            {
                entries = null;
                failure = error.Message;
            }
            lock (CatalogLock)
            {
                if (entries?.Count > 0)
                {
                    lastGoodCatalog = entries;
                    catalogExpires = DateTimeOffset.UtcNow.AddMinutes(5);
                }
                else
                {
                    statistics.Stale = lastGoodCatalog != null;
                    entries = lastGoodCatalog ?? new List<Entry>
                    {
                        new(null, "", "Community catalog unavailable", "", "", "", false, false, "",
                            Array.Empty<string>(), false, "Unknown", CatalogError: failure ?? "No catalog entries could be loaded.")
                    };
                    catalogExpires = DateTimeOffset.UtcNow.AddSeconds(30);
                }
                var result = new CatalogReport(entries, statistics);
                lastCatalogAttempt = result;
                return result;
            }
        }
    }
}
