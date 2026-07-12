#nullable enable annotations

using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.SimCore.Comms;

namespace KSPClone.SimCore.Tests
{
    /// <summary>
    /// Dead-stick rule (M4-T05, COMMS-4): a vessel with no onboard crew AND no
    /// link is uncommandable — its automation fallback is inert; crew OR a link
    /// makes it commandable again.
    /// </summary>
    public sealed class CommandabilityGateTests
    {
        private sealed class Counting : IStationAutomation
        {
            public int Count;
            public void Drive(Vessel vessel, double dtSeconds) => Count++;
        }

        [Test]
        public void IsCommandable_CrewOrLink()
        {
            var links = new LinkStatusService();
            var controls = new ControlRegistry();
            var gate = new CommandabilityGate(controls, links);
            var v = VesselId.New();

            Assert.IsFalse(gate.IsCommandable(v), "no crew, no link -> dead-stick");

            controls.Occupy(PlayerId.New(), v, Station.Pilot);
            Assert.IsTrue(gate.IsCommandable(v), "onboard crew -> commandable");

            var v2 = VesselId.New();
            links.Observe(v2, true, 0.0);
            Assert.IsTrue(gate.IsCommandable(v2), "linked (crewless probe) -> commandable");
        }

        [Test]
        public void DeadStickVessel_GetsNoAutomation()
        {
            var spy = new Counting();
            var driver = new StationDriver(pilot: spy);
            var controls = new ControlRegistry();
            var vessel = new Vessel(VesselId.New(), new Orbit(7e6, 0, 0, 0, 0, 0, 0, CelestialBodyId.Planet))
            {
                State = VesselState.ActivePhysics,
            };
            var vessels = new[] { vessel };

            driver.Tick(vessels, controls, 0.02, _ => false); // uncommandable
            Assert.AreEqual(0, spy.Count, "dead-stick: no automation");

            driver.Tick(vessels, controls, 0.02, _ => true); // commandable
            Assert.Greater(spy.Count, 0, "commandable: automation drives the empty station");
        }
    }
}
