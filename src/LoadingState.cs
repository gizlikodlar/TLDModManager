using System.Diagnostics;
using UnityEngine;

namespace TldModManager
{
    internal enum LoadingPhase { Idle, Pending, Ready, Empty, Failed }

    internal readonly record struct LoadingState(LoadingPhase Phase, long Started = 0)
    {
        internal static LoadingState Begin() => new(LoadingPhase.Pending, Stopwatch.GetTimestamp());
        internal static LoadingState Complete(bool empty = false) => new(empty ? LoadingPhase.Empty : LoadingPhase.Ready);
        internal static LoadingState Failed => new(LoadingPhase.Failed);
        internal bool Pending => Phase == LoadingPhase.Pending;
        internal bool ShowAnimation(long now) => Pending && now - Started >= Stopwatch.Frequency * 18 / 100;
    }

    public sealed partial class ManagerMod
    {
        private bool DrawLoadingState(Rect area, LoadingState state, string loading, string empty = null,
            string error = null, bool showAnimation = true)
        {
            if (state.Phase is LoadingPhase.Idle or LoadingPhase.Ready) return false;
            if (state.Pending)
            {
                if (showAnimation && holidaySnowForeground && state.ShowAnimation(Stopwatch.GetTimestamp()))
                {
                    DrawSpinner(new Rect(area.center.x - 11, area.center.y - 26, 22, 22));
                    Text(new Rect(area.x, area.center.y + 1, area.width, 26), loading, 17, Muted,
                        alignment: TextAnchor.MiddleCenter);
                }
                return true;
            }
            string message = state.Phase == LoadingPhase.Failed ? error : empty;
            if (!string.IsNullOrEmpty(message))
                Text(area, message, 18, state.Phase == LoadingPhase.Failed ? ErrorColor : Muted,
                    alignment: TextAnchor.MiddleCenter);
            return true;
        }

        private static Rect LoadingArea(float x, float y, float width, float bottom) =>
            new Rect(x, y, width, Mathf.Max(0, bottom - y));
    }
}
