using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private const string CatalogWorkflowUrl =
            "https://raw.githubusercontent.com/gizlikodlar/TLDModCatalog/main/.github/workflows/refresh-unified-catalog.yml";
        private const int CatalogWorkflowLimit = 64 * 1024;
        private static readonly Regex WorkflowCron = new(
            @"(?m)^[ \t]*-[ \t]*cron:[ \t]*['""]([^'""]+)['""]", RegexOptions.CultureInvariant);
        private static readonly Regex DailyCron = new(
            @"\A([0-9]{1,2}) (\*|[0-9]{1,2}(?:-[0-9]{1,2})?)(?:/([0-9]{1,2}))? \* \* \*\z",
            RegexOptions.CultureInvariant);
        private Task<int[]> developerScheduleRequest;
        private int[] developerSchedule;
        private DateTimeOffset developerScheduleRetryAt;
        private DateTimeOffset? developerNextCatalogSyncAt;
        private string developerNextCatalogSync = "Unavailable";

        internal static int[] ReadCatalogWorkflowSchedule(string workflow)
        {
            var slots = new SortedSet<int>();
            foreach (Match cron in WorkflowCron.Matches(workflow))
            {
                var daily = DailyCron.Match(cron.Groups[1].Value);
                if (!daily.Success) return Array.Empty<int>();
                int minute = int.Parse(daily.Groups[1].Value);
                string hour = daily.Groups[2].Value;
                int separator = hour.IndexOf('-');
                int first = hour == "*" ? 0 : int.Parse(separator < 0 ? hour : hour[..separator]);
                int last = hour == "*" ? 23 : separator < 0 ? first : int.Parse(hour[(separator + 1)..]);
                int step = daily.Groups[3].Success ? int.Parse(daily.Groups[3].Value) : 1;
                if (minute >= 60 || last >= 24 || first > last || step < 1) return Array.Empty<int>();
                for (int current = first; current <= last; current += step) slots.Add(current * 60 + minute);
            }
            var schedule = new int[slots.Count];
            slots.CopyTo(schedule);
            return schedule;
        }

        internal static DateTimeOffset? NextCatalogSync(DateTimeOffset now, DateTimeOffset? announced, int[] schedule)
        {
            if (announced > now) return announced;
            if (schedule == null || schedule.Length == 0) return null;
            var midnight = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
            foreach (int minute in schedule)
            {
                var occurrence = midnight.AddMinutes(minute);
                if (occurrence > now) return occurrence;
            }
            return midnight.AddDays(1).AddMinutes(schedule[0]);
        }

        private static async Task<int[]> FetchCatalogWorkflowSchedule(CancellationToken token)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                using var response = await CatalogHttp.GetAsync(CatalogWorkflowUrl, HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync(CatalogWorkflowLimit).WaitAsync(timeout.Token).ConfigureAwait(false);
                return ReadCatalogWorkflowSchedule(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
            {
                // Use the published time while it is current and retry the public workflow later.
                return Array.Empty<int>();
            }
        }

        private string DeveloperScheduledSync(DateTimeOffset now)
        {
            var announced = developerCatalog.Sync.NextScheduled;
            if (announced > now) return FormatNextSync(announced);

            if (developerScheduleRequest?.IsCompleted == true)
            {
                if (developerScheduleRequest.IsCompletedSuccessfully && developerScheduleRequest.Result.Length > 0)
                {
                    developerSchedule = developerScheduleRequest.Result;
                    developerNextCatalogSyncAt = null;
                    developerScheduleRetryAt = now.AddHours(6);
                }
                else if (developerScheduleRequest.IsFaulted)
                    LoggerInstance.Warning("Could not read the catalog workflow schedule: " + developerScheduleRequest.Exception.GetBaseException().Message);
                developerScheduleRequest = null;
            }
            if (developerScheduleRequest == null && now >= developerScheduleRetryAt)
            {
                developerScheduleRetryAt = now.AddMinutes(5);
                var token = shutdown.Token;
                developerScheduleRequest = Task.Run<Task<int[]>>(() => FetchCatalogWorkflowSchedule(token), token).Unwrap();
            }

            return developerNextCatalogSyncAt > now ? developerNextCatalogSync :
                FormatNextSync(NextCatalogSync(now, announced, developerSchedule));
        }

        private string FormatNextSync(DateTimeOffset? time)
        {
            if (developerNextCatalogSyncAt != time)
            {
                developerNextCatalogSyncAt = time;
                developerNextCatalogSync = LocalCatalogTime(time);
            }
            return developerNextCatalogSync;
        }

        internal static string LocalCatalogTime(DateTimeOffset? time) => time?.ToLocalTime().ToString("g") ?? "Unavailable";
    }
}
