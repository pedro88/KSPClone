#nullable enable annotations

using System;
using System.Collections.Generic;
using NUnit.Framework;
using KSPClone.Construction;

namespace KSPClone.Construction.Tests
{
    /// <summary>
    /// Persistence write-through (M3-T05, BUILD-1/2): the coordinator saves the
    /// Design on every accepted edit op and never on a rejected one, so a restart
    /// restores the same tree instead of an empty registry.
    /// </summary>
    public sealed class DesignPersistenceWiringTests
    {
        private static readonly PartTypeId Pod = new("pod");
        private static readonly PartTypeId Tank = new("tank");

        [Test]
        public void AcceptedOp_WritesThrough_RejectedDoesNot()
        {
            var reg = new DesignRegistry();
            var d = reg.Create("rocket", Pod);
            var locks = new SubtreeLockManager();
            var svc = new DesignEditService(reg) { PreApplyGate = locks.CheckOp };
            var sessions = new DesignEditorSessions();
            var store = new FakePersistence();
            var coord = new DesignEditCoordinator(svc, reg, sessions, new NullSink(), store);

            var A = Guid.NewGuid();
            var B = Guid.NewGuid();
            coord.Join(d.Id, A);

            // Accepted add → one write-through carrying the mutated design.
            var r = coord.Submit(d.Id, A, 1, new AddPartOp(default, Tank, d.RootNodeId, "s", PartPose.Identity));
            Assert.IsTrue(r.IsApplied);
            Assert.AreEqual(1, store.SaveCount);
            Assert.AreEqual(d.Id, store.LastSaved!.Id);
            Assert.AreEqual(2, store.LastSaved!.Tree.Count, "saved tree reflects the accepted op");

            // A rejected op (targets a subtree B locked) must not persist anything.
            var added = r.AssignedNodeId;
            locks.Claim(d.Id, d.Tree, added, B);
            var rejected = coord.Submit(d.Id, A, 2, new RemovePartOp(added));
            Assert.IsFalse(rejected.IsApplied);
            Assert.AreEqual(1, store.SaveCount, "rejected op is not persisted");
        }

        private sealed class FakePersistence : IDesignPersistence
        {
            public int SaveCount { get; private set; }
            public Design? LastSaved { get; private set; }
            public void Save(Design design) { SaveCount++; LastSaved = design; }
            public IReadOnlyList<Design> LoadAll() => Array.Empty<Design>();
        }

        private sealed class NullSink : IEditOpSink
        {
            public void Ack(Guid player, DesignId designId, long clientTempId, SubmitResult result) { }
            public void Broadcast(IReadOnlyCollection<Guid> members, DesignId designId, SequencedEditOp op) { }
            public void Snapshot(Guid player, Design design) { }
        }
    }
}
