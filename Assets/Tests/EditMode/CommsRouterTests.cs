#nullable enable annotations

using System.Linq;
using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.SimCore.Comms;

namespace KSPClone.SimCore.Tests
{
    /// <summary>
    /// In-game comms routing (M4-T07, COMMS-2): linked endpoints exchange frames;
    /// a vessel in blackout neither sends nor receives; nothing is silently
    /// delivered to an unlinked endpoint.
    /// </summary>
    public sealed class CommsRouterTests
    {
        [Test]
        public void LinkedEndpoints_ExchangeFrames_BlackoutCut()
        {
            var links = new LinkStatusService();
            var router = new CommsRouter(new BlackoutGate(links));
            var a = VesselId.New();
            var b = VesselId.New();
            var c = VesselId.New();
            links.Observe(a, true, 0.0);
            links.Observe(b, true, 0.0);
            links.Observe(c, false, 0.0); // c in blackout

            var recipients = router.Recipients(a, new[] { a, b, c });

            Assert.Contains(b, recipients.ToArray(), "linked peer hears");
            Assert.IsFalse(recipients.Contains(c), "blackout peer does not hear");
            Assert.IsFalse(recipients.Contains(a), "sender is not a recipient");
            Assert.IsTrue(router.CanDeliver(a, b));
            Assert.IsFalse(router.CanDeliver(a, c));
        }

        [Test]
        public void SenderInBlackout_DeliversToNobody()
        {
            var links = new LinkStatusService();
            var router = new CommsRouter(new BlackoutGate(links));
            var a = VesselId.New();
            var b = VesselId.New();
            links.Observe(a, false, 0.0); // sender blacked out
            links.Observe(b, true, 0.0);

            Assert.IsEmpty(router.Recipients(a, new[] { a, b }));
            Assert.IsFalse(router.CanDeliver(a, b));
        }
    }
}
