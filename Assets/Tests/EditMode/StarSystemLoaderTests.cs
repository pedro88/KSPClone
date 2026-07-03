#nullable enable annotations

using System;
using System.IO;
using NUnit.Framework;
using KSPClone.SimCore;

namespace KSPClone.SimCore.Tests
{
    /// <summary>
    /// Loads the real content file (content/config/star_system_v1.1.json)
    /// and asserts the machine block round-trips through the loader, the
    /// registry, and the Kepler propagator. Guards M0-T4's "body data
    /// structure persists an orbit" against content drift (ORBIT-1).
    /// </summary>
    public sealed class StarSystemLoaderTests
    {
        private static string FindContentFile()
        {
            // EditMode tests run with CWD at the Unity project root; the
            // dotnet harness runs from repo root too. Walk up as a fallback
            // so the test survives runner quirks.
            var rel = Path.Combine("content", "config", "star_system_v1.1.json");
            var dir = Directory.GetCurrentDirectory();
            for (int i = 0; i < 6 && dir != null; i++, dir = Path.GetDirectoryName(dir))
            {
                var candidate = Path.Combine(dir, rel);
                if (File.Exists(candidate)) return candidate;
            }
            throw new FileNotFoundException(rel);
        }

        private static StarSystemLoader.Result Load()
            => StarSystemLoader.LoadFromJson(File.ReadAllText(FindContentFile()));

        [Test]
        public void Loads_FourteenBodies_PlusRoot()
        {
            var r = Load();
            Assert.AreEqual(14, r.LoadedBodies.Count, "bodies");
            Assert.AreEqual(15, r.Registry.Bodies.Count, "bodies + root star");
            Assert.IsTrue(r.Registry.TryGet(CelestialBodyId.Root, out var star));
            Assert.AreEqual("Hélia", star.Name);
        }

        [Test]
        public void HomeBody_IsVerdane()
        {
            Assert.AreEqual(CelestialBodyId.Verdane, Load().HomeBody);
        }

        [Test]
        public void ParentChains_ResolveToRoot_ForEveryBody()
        {
            var r = Load();
            foreach (var id in r.LoadedBodies)
            {
                var hops = 0;
                var cursor = id;
                while (r.Registry.Get(cursor).ParentId is CelestialBodyId pid)
                {
                    cursor = pid;
                    Assert.Less(++hops, 5, $"{id}: parent chain too deep / cyclic");
                }
                Assert.AreEqual(CelestialBodyId.Root, cursor, $"{id}: chain must end at the star");
            }
        }

        [Test]
        public void Meline_Orbit_MatchesContent_InRadians()
        {
            var meline = Load().Registry.Get(CelestialBodyId.Meline);
            var o = meline.OrbitAroundParent!;
            Assert.AreEqual(CelestialBodyId.Verdane, o.ParentBody);
            Assert.AreEqual(1.15e7, o.SemiMajorAxis, 1.0);
            // 0.2° in the human block -> radians in the sim block
            Assert.AreEqual(0.2 * Math.PI / 180.0, o.Inclination, 1e-9);
        }

        [Test]
        public void Verdane_WorldPosition_AtEpoch_SitsOnItsSemiMajorAxis()
        {
            // e = 0 for Verdane, so |r| == a at any time.
            var r = Load();
            var pos = r.Registry.WorldPositionOf(CelestialBodyId.Verdane, gameTime: 0.0);
            Assert.AreEqual(1.36e10, pos.Length, 1.0);
        }

        [Test]
        public void Meline_Propagates_OnePeriod_BackToStart()
        {
            // Content -> loader -> registry -> KeplerPropagator round trip:
            // one full period returns the moon to its epoch position.
            var r = Load();
            var verdaneMu = r.Registry.Get(CelestialBodyId.Verdane).GravParameterMu;
            var orbit = r.Registry.Get(CelestialBodyId.Meline).OrbitAroundParent!;
            var period = 2.0 * Math.PI / orbit.MeanMotion(verdaneMu);

            var (p0, _) = KeplerPropagator.StateAt(orbit, 0.0, r.Registry);
            var (p1, _) = KeplerPropagator.StateAt(orbit, period, r.Registry);
            Assert.Less((p1 - p0).Length / p0.Length, 1e-9,
                "one period must close the orbit");
        }

        [Test]
        public void SecondHomeFlag_IsRejected()
        {
            var json = File.ReadAllText(FindContentFile())
                .Replace("\"id\": \"ocre\",", "\"id\": \"ocre\", \"home\": true,");
            Assert.Throws<FormatException>(() => StarSystemLoader.LoadFromJson(json));
        }

        [Test]
        public void UnknownBodyId_FailsLoud_WithA7Hint()
        {
            var json = File.ReadAllText(FindContentFile()).Replace("\"id\": \"frimas\"", "\"id\": \"nibiru\"");
            var ex = Assert.Throws<FormatException>(() => StarSystemLoader.LoadFromJson(json));
            StringAssert.Contains("nibiru", ex!.Message);
        }
    }
}
