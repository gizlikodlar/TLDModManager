using System;
using System.Collections.Generic;
using System.IO;

namespace TldModManager
{
    internal sealed class DependencyGraph
    {
        private readonly Dictionary<ModRow, List<ModRow>> dependencies = new();
        private readonly Dictionary<ModRow, List<ModRow>> requiredBy = new();
        private readonly Dictionary<ModRow, List<string>> missing = new();

        internal void Add(ModRow row)
        {
            dependencies[row] = new List<ModRow>();
            requiredBy[row] = new List<ModRow>();
            missing[row] = new List<string>();
        }

        internal void Require(ModRow row, ModRow prerequisite)
        {
            if (dependencies[row].Contains(prerequisite)) return;
            dependencies[row].Add(prerequisite);
            requiredBy[prerequisite].Add(row);
        }

        internal void MarkMissing(ModRow row, string name)
        {
            if (!missing[row].Contains(name)) missing[row].Add(name);
        }

        internal IReadOnlyList<ModRow> Dependencies(ModRow row) => dependencies[row];
        internal IReadOnlyList<ModRow> RequiredBy(ModRow row) => requiredBy[row];
        internal IReadOnlyList<string> Missing(ModRow row) => missing[row];

        internal HashSet<ModRow> Closure(ModRow root, bool enabling)
        {
            var visited = new HashSet<ModRow>();
            var pending = new Stack<ModRow>();
            pending.Push(root);
            var edges = enabling ? dependencies : requiredBy;
            while (pending.Count > 0)
            {
                var row = pending.Pop();
                if (!visited.Add(row)) continue;
                foreach (var related in edges[row]) pending.Push(related);
            }
            return visited;
        }

        internal List<ModRow> DependentsInRemovalOrder(ModRow root)
        {
            var visited = new HashSet<ModRow>();
            var pending = new Stack<(ModRow Row, bool Expanded)>();
            var ordered = new List<ModRow>();
            pending.Push((root, false));
            while (pending.TryPop(out var next))
            {
                if (next.Expanded)
                {
                    if (next.Row != root) ordered.Add(next.Row);
                }
                else if (visited.Add(next.Row))
                {
                    pending.Push((next.Row, true));
                    foreach (var dependent in requiredBy[next.Row]) pending.Push((dependent, false));
                }
            }
            return ordered;
        }

        internal Dictionary<ModRow, bool> Plan(IReadOnlyDictionary<ModRow, bool> intent,
            Func<ModRow, bool> active, Func<ModRow, bool> canMove, Func<ModRow, bool> pendingRemoval)
        {
            var targets = new Dictionary<ModRow, bool>();
            foreach (var entry in intent)
                foreach (var row in Closure(entry.Key, entry.Value))
                {
                    if (targets.TryGetValue(row, out bool previous) && previous != entry.Value)
                        throw new IOException($"Conflicting pending changes for {row.Name}. Cancel the linked change first.");
                    if (pendingRemoval(row))
                    {
                        if (entry.Value) throw new IOException($"{row.Name} is pending uninstall.");
                        // Uninstall already takes this file out of service. Keep traversing dependents.
                        continue;
                    }
                    if (entry.Value && missing[row].Count > 0)
                        throw new IOException($"{row.Name} needs: {string.Join(", ", missing[row])}.");
                    if (entry.Value && row.State == ModState.FailedToLoad)
                        throw new IOException($"{row.Name} failed to load. Restore a working version first.");
                    if (active(row) != entry.Value && !canMove(row))
                        throw new IOException($"{row.Name} cannot be moved by Mod Manager.");
                    targets[row] = entry.Value;
                }
            return targets;
        }
    }
}
