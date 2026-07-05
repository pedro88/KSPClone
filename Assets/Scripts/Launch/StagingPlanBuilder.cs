#nullable enable annotations

using System;
using System.Collections.Generic;
using KSPClone.Construction;
using KSPClone.SimCore;

namespace KSPClone.Launch
{
    /// <summary>
    /// Derives a flight-time <see cref="StagingPlan"/> from a design's part tree
    /// (PHYS-8, BUILD-4). Runs only at the launch boundary, alongside
    /// <see cref="LaunchInstantiator"/> — the tree is design-time, the plan is
    /// flight-time (Constitution Art. 7).
    ///
    /// Stage model: a part's <i>stage number</i> is how many decouplers lie on the
    /// path from the root pod down to it (a decoupler counts itself, so it drops
    /// with the parts below it). Firing a stage jettisons every part at the
    /// current deepest live stage number; the sequence fires bottom-up, deepest
    /// first — the KSP convention where spent lower stages separate before upper
    /// ones. Parts at stage 0 (the pod and anything above every decoupler) never
    /// separate and form the final vessel.
    /// </summary>
    public static class StagingPlanBuilder
    {
        /// <summary>
        /// Build the plan. <paramref name="engineForNode"/> maps an engine part's
        /// node to the <see cref="EngineModule"/> instantiated for it, so each
        /// stage carries away exactly its own engines (with their live propellant).
        /// Returns <see cref="StagingPlan.Empty"/> for a craft with no decouplers.
        /// </summary>
        public static StagingPlan Build(PartTree tree, PartCatalog catalog, Func<NodeId, EngineModule?> engineForNode)
        {
            if (tree is null) throw new ArgumentNullException(nameof(tree));
            if (catalog is null) throw new ArgumentNullException(nameof(catalog));

            // Stage number per node via a DFS from the root that accumulates the
            // decoupler count along each path.
            var stageOf = new Dictionary<NodeId, int>();
            var stack = new Stack<(NodeId id, int decouplersAbove)>();
            stack.Push((tree.Root, 0));
            int maxStage = 0;
            while (stack.Count > 0)
            {
                var (id, above) = stack.Pop();
                int stage = above + (IsDecoupler(tree, catalog, id) ? 1 : 0);
                stageOf[id] = stage;
                if (stage > maxStage) maxStage = stage;
                foreach (var child in tree.Children(id))
                    stack.Push((child, stage));
            }

            if (maxStage == 0) return StagingPlan.Empty;

            // Fire order: deepest stage first, down to 1.
            var steps = new List<StageStep>(maxStage);
            for (int s = maxStage; s >= 1; s--)
            {
                double mass = 0.0;
                var engines = new List<EngineModule>();
                foreach (var kv in stageOf)
                {
                    if (kv.Value != s) continue;
                    if (tree.TryGet(kv.Key, out var node) && catalog.TryGet(node.PartType, out var type))
                        mass += type.DryMassKg + type.PropellantKg;
                    var em = engineForNode(kv.Key);
                    if (em != null) engines.Add(em);
                }
                steps.Add(new StageStep(mass, engines));
            }
            return new StagingPlan(steps);
        }

        private static bool IsDecoupler(PartTree tree, PartCatalog catalog, NodeId id)
            => tree.TryGet(id, out var node)
               && catalog.TryGet(node.PartType, out var type)
               && type.IsStageSeparator;
    }
}
