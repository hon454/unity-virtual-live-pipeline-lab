using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using VirtualLive.Network;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Is = NUnit.Framework.Is;

namespace VirtualLive.Tests
{
    // 디렉터 컷(#187) 중 Fusion 없이 도는 부분: 디렉터의 알림(DirectorCutBeacon)과 오퍼레이터의 잠금(RemoteCutLock).
    // 실제 세션 둘로 컷을 주고받는 것은 Tests.PlayMode.Fusion의 DirectorCutTests에 있다.
    public sealed class DirectorCutsTests
    {
        // ---- 디렉터 ----

        [Test]
        public void Beacon_AnnouncesACutAtOnce_ThenRepeatsTheLiveShot()
        {
            var beacon = new DirectorCutBeacon();
            Assert.That(beacon.ShouldAnnounce(0.0), Is.False, "nothing to announce before the first shot");

            beacon.Cut(1, 10.0);
            Assert.That(beacon.Shot, Is.EqualTo(1));
            Assert.That(beacon.Sequence, Is.EqualTo(1u));
            Assert.That(beacon.CutTime, Is.EqualTo(10.0));
            Assert.That(beacon.ShouldAnnounce(10.0), Is.True, "a cut goes out at once");
            Assert.That(beacon.ShouldAnnounce(10.1), Is.False);
            Assert.That(beacon.ShouldAnnounce(10.0 + DirectorCutBeacon.AnnounceInterval), Is.True, "the live shot again");

            beacon.Cut(2, 10.6);
            Assert.That(beacon.ShouldAnnounce(10.6), Is.True, "a new cut does not wait for the interval");
            Assert.That(beacon.Sequence, Is.EqualTo(2u));

            beacon.Cut(2, 10.7);
            Assert.That(beacon.Sequence, Is.EqualTo(2u), "the shot that is live already is not a new cut");
            Assert.That(beacon.CutTime, Is.EqualTo(10.6));
            Assert.That(beacon.ShouldAnnounce(10.7), Is.False);

            beacon.AnnounceSoon();
            Assert.That(beacon.ShouldAnnounce(10.71), Is.True, "another client joined: tell it the live shot");
        }

        [Test]
        public void Beacon_IgnoresNegativeShots_AndDoesNotAllocate()
        {
            var beacon = new DirectorCutBeacon();
            beacon.Cut(-1, 1.0);
            Assert.That(beacon.Sequence, Is.Zero);
            beacon.Cut(0, 1.0);
            var t = 2.0;
            Assert.That(() =>
            {
                beacon.Cut((int)(t * 10) % 3, t);
                beacon.ShouldAnnounce(t);
                t += 0.1;
            }, AllocIs.Not.AllocatingGCMemory());
        }

        // ---- 오퍼레이터 ----

        [Test]
        public void Lock_HeldWhileTheDirectorTalks_ReleasedWhenItLeaves()
        {
            var cuts = new RemoteCutLock();
            Assert.That(cuts.Locked, Is.False, "no director yet: the operator cuts");
            Assert.That(cuts.Update(0, 0.0), Is.False);

            // 인원을 세기 전에 명령이 먼저 와도 잠근다.
            Assert.That(cuts.Receive(2, 1u, 0.9, 1.0), Is.True, "a new cut");
            Assert.That(cuts.Locked, Is.True);
            cuts.Update(0, 1.0);
            Assert.That(cuts.Locked, Is.True, "the player count has not caught up yet");
            cuts.Update(1, 1.4);
            Assert.That(cuts.Locked, Is.True);
            Assert.That((cuts.Shot, cuts.Sequence, cuts.CutTime), Is.EqualTo((2, 1u, 0.9)));

            Assert.That(cuts.Receive(2, 1u, 0.9, 1.5), Is.False, "a repeated announcement is not a new cut");
            Assert.That(cuts.Receive(0, 2u, 1.55, 1.6), Is.True);

            // 디렉터가 나간다: 인원이 줄면 바로 푼다.
            Assert.That(cuts.Update(0, 2.0), Is.True);
            Assert.That(cuts.Locked, Is.False, "the operator cuts again");
            Assert.That(cuts.Shot, Is.EqualTo(0), "the last shot stays");

            // 다시 들어오면 다음 알림이 잠근다.
            cuts.Update(1, 3.0);
            Assert.That(cuts.Locked, Is.False);
            cuts.Receive(1, 1u, 3.1, 3.2);
            Assert.That(cuts.Locked, Is.True);
        }

        [Test]
        public void Lock_ReleasedWhenTheDirectorFallsSilent()
        {
            var cuts = new RemoteCutLock();
            cuts.Receive(1, 1u, 0.0, 0.0);
            cuts.Update(1, 0.0);
            cuts.Update(1, RemoteCutLock.DirectorTimeout - 0.01);
            Assert.That(cuts.Locked, Is.True, "a few late announcements do not release it");
            Assert.That(cuts.Update(1, RemoteCutLock.DirectorTimeout + 0.01), Is.True);
            Assert.That(cuts.Locked, Is.False, "a director that vanished without leaving");
        }

        [Test]
        public void Lock_OtherClientLeaving_ReleasesUntilTheDirectorsNextAnnouncement()
        {
            var cuts = new RemoteCutLock();
            cuts.Update(2, 0.0);
            cuts.Receive(1, 1u, 0.0, 0.1);
            cuts.Update(1, 0.2);
            Assert.That(cuts.Locked, Is.False, "someone left; it may have been the director");
            cuts.Receive(1, 1u, 0.0, 0.5);
            cuts.Update(1, 0.6);
            Assert.That(cuts.Locked, Is.True, "the director is still there");
        }

        [Test]
        public void Lock_ReleaseAndUpdate_DoNotAllocate()
        {
            var cuts = new RemoteCutLock();
            var t = 0.0;
            Assert.That(() =>
            {
                cuts.Receive(1, 1u, t, t);
                cuts.Update(1, t);
                cuts.Release();
                t += 0.1;
            }, AllocIs.Not.AllocatingGCMemory());
            Assert.That(cuts.Locked, Is.False);
        }
    }
}
