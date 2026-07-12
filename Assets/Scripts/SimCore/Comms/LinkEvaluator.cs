#nullable enable annotations

using System;
using System.Collections.Generic;

namespace KSPClone.SimCore.Comms
{
    /// <summary>Result of evaluating one endpoint's link to the CommNet (M4-T02).</summary>
    public readonly struct LinkResult
    {
        public bool Linked { get; }
        /// <summary>Node ids from the endpoint to the reached ground station (inclusive), or empty.</summary>
        public IReadOnlyList<string> Path { get; }
        /// <summary>Weakest edge margin along the path (≥0 when linked); 0 otherwise.</summary>
        public double Margin { get; }

        public LinkResult(bool linked, IReadOnlyList<string> path, double margin)
        {
            Linked = linked; Path = path; Margin = margin;
        }

        public static readonly LinkResult NotLinked = new(false, System.Array.Empty<string>(), 0.0);
    }

    /// <summary>
    /// Decides whether an endpoint vessel has a *link* to a ground station over
    /// the CommNet (M4-T02, COMMS-1). An edge is usable when it passes the range
    /// check AND is not occluded by a body. Only relay-capable nodes (relays and
    /// ground stations) may forward; endpoint vessels can only originate. A
    /// breadth-first search from the endpoint to any ground station gives the
    /// shortest-hop path; the result carries the weakest edge margin on it.
    /// </summary>
    public static class LinkEvaluator
    {
        public static LinkResult Evaluate(CommNetGraph graph, string fromNodeId, BodyRegistry bodies, double gameTime)
        {
            if (!graph.Nodes.TryGetValue(fromNodeId, out var start)) return LinkResult.NotLinked;

            var parent = new Dictionary<string, string>();
            var marginTo = new Dictionary<string, double> { [fromNodeId] = double.PositiveInfinity };
            var visited = new HashSet<string> { fromNodeId };
            var queue = new Queue<string>();
            queue.Enqueue(fromNodeId);

            while (queue.Count > 0)
            {
                var curId = queue.Dequeue();
                var cur = graph.Nodes[curId];
                // Only the origin and relay-capable nodes can forward onward.
                if (curId != fromNodeId && !cur.IsRelay) continue;

                foreach (var other in graph.Nodes.Values)
                {
                    if (other.Id == curId) continue;
                    if (!TryEdge(cur, other, bodies, gameTime, out var margin)) continue;

                    if (other.Kind == CommNodeKind.GroundStation)
                    {
                        var path = Reconstruct(parent, fromNodeId, curId);
                        path.Add(other.Id);
                        return new LinkResult(true, path, Math.Min(marginTo[curId], margin));
                    }

                    // Only relays are worth hopping through toward a station.
                    if (other.IsRelay && !visited.Contains(other.Id))
                    {
                        visited.Add(other.Id);
                        parent[other.Id] = curId;
                        marginTo[other.Id] = Math.Min(marginTo[curId], margin);
                        queue.Enqueue(other.Id);
                    }
                }
            }
            return LinkResult.NotLinked;
        }

        /// <summary>Edge usable ⇔ in range AND line-of-sight clear; margin = 1 − dist/maxLink.</summary>
        private static bool TryEdge(CommNode a, CommNode b, BodyRegistry bodies, double gameTime, out double margin)
        {
            margin = 0.0;
            double effA = a.Antenna.MaxRangeMeters * a.Antenna.PowerRating;
            double effB = b.Antenna.MaxRangeMeters * b.Antenna.PowerRating;
            double maxLink = Math.Sqrt(effA * effB);
            if (maxLink <= 0.0) return false;

            double dist = (b.WorldPosition - a.WorldPosition).Length;
            margin = 1.0 - dist / maxLink;
            if (margin < 0.0) return false; // out of range

            return OcclusionTest.SegmentClear(a.WorldPosition, b.WorldPosition, bodies, gameTime);
        }

        private static List<string> Reconstruct(Dictionary<string, string> parent, string start, string end)
        {
            var chain = new List<string>();
            var cur = end;
            while (true)
            {
                chain.Add(cur);
                if (cur == start) break;
                cur = parent[cur];
            }
            chain.Reverse();
            return chain;
        }
    }
}
