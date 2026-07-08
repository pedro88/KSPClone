#nullable enable annotations

using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.SimCore.Comms;

namespace KSPClone.SimCore.Tests
{
    /// <summary>
    /// Link-status hysteresis (M4-T03, COMMS-1): a flapping raw signal must not
    /// chatter the committed state; a sustained change past the dwell commits.
    /// </summary>
    public sealed class LinkStatusServiceTests
    {
        [Test]
        public void FirstObservation_SeedsImmediately()
        {
            var s = new LinkStatusService(dwellSeconds: 2.0);
            var v = VesselId.New();
            s.Observe(v, rawLinked: true, nowGameTime: 0.0);
            Assert.IsTrue(s.IsLinked(v));
            Assert.AreEqual(0.0, s.StateOf(v).SinceGameTime, 1e-9);
        }

        [Test]
        public void FlappingRaw_DoesNotChatter_WithinDwell()
        {
            var s = new LinkStatusService(dwellSeconds: 2.0);
            var v = VesselId.New();
            s.Observe(v, true, 0.0); // committed Linked @0

            // Brief drops that each recover before the 2 s dwell elapses.
            s.Observe(v, false, 1.0);
            s.Observe(v, true, 1.4);
            s.Observe(v, false, 2.0);
            s.Observe(v, true, 2.3);

            Assert.IsTrue(s.IsLinked(v), "sub-dwell flapping never flips the committed state");
            Assert.AreEqual(0.0, s.StateOf(v).SinceGameTime, 1e-9, "still the original link, never re-stamped");
        }

        [Test]
        public void SustainedChange_CommitsAfterDwell()
        {
            var s = new LinkStatusService(dwellSeconds: 2.0);
            var v = VesselId.New();
            s.Observe(v, true, 0.0);

            s.Observe(v, false, 5.0);   // start pending Blackout
            Assert.IsTrue(s.IsLinked(v), "not yet — dwell not elapsed");
            s.Observe(v, false, 6.0);   // 1 s < dwell
            Assert.IsTrue(s.IsLinked(v));
            s.Observe(v, false, 7.5);   // 2.5 s >= dwell -> commit Blackout
            Assert.IsFalse(s.IsLinked(v));
            Assert.AreEqual(7.5, s.StateOf(v).SinceGameTime, 1e-9);
        }
    }
}
