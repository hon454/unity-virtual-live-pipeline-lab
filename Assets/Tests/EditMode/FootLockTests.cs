using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Retarget;
using Object = UnityEngine.Object;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace VirtualLive.Tests
{
    // 발 고정(#86). 아바타 없이 엉덩이와 두 다리만 있는 뼈대로 본다. 매 프레임 테스트가 자세를 다시 쓰고
    // (UniVRM이 실제 뼈를 덮어쓰는 것처럼) Apply를 부른다.
    public sealed class FootLockTests
    {
        const float Dt = 1f / 30f;
        const float HipsRestHeight = 0.9f;
        const float UpperLength = 0.42f;
        const float LowerLength = 0.4f;
        const float RestAnkle = HipsRestHeight - UpperLength - LowerLength; // 0.08

        GameObject _root;
        Transform _hips, _upperL, _lowerL, _footL, _upperR, _lowerR, _footR;
        FootLock _lock;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("FootLockRoot");
            _hips = Child(_root.transform, "Hips", new Vector3(0f, HipsRestHeight, 0f));
            _upperL = Child(_hips, "UpperL", new Vector3(0.1f, 0f, 0f));
            _lowerL = Child(_upperL, "LowerL", new Vector3(0f, -UpperLength, 0f));
            _footL = Child(_lowerL, "FootL", new Vector3(0f, -LowerLength, 0f));
            _upperR = Child(_hips, "UpperR", new Vector3(-0.1f, 0f, 0f));
            _lowerR = Child(_upperR, "LowerR", new Vector3(0f, -UpperLength, 0f));
            _footR = Child(_lowerR, "FootR", new Vector3(0f, -LowerLength, 0f));
            _lock = new FootLock(_root.transform, _hips,
                FootLock.CreateLeg(_upperL, _lowerL, _footL, RestAnkle),
                FootLock.CreateLeg(_upperR, _lowerR, _footR, RestAnkle));

            static Transform Child(Transform parent, string name, Vector3 local)
            {
                var t = new GameObject(name).transform;
                t.SetParent(parent, false);
                t.localPosition = local;
                return t;
            }
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_root);

        // 애니메이션이 쓰는 자세: 엉덩이 위치, 두 무릎을 knee도 굽히고(허벅지는 앞으로 knee/2), 왼발만 lift만큼 든다.
        void Pose(Vector3 hips, float knee = 20f, float liftLeft = 0f, float footYaw = 0f)
        {
            _hips.localPosition = hips;
            _hips.localRotation = Quaternion.identity;
            foreach (var (upper, lower, foot) in new[] { (_upperL, _lowerL, _footL), (_upperR, _lowerR, _footR) })
            {
                upper.localRotation = Quaternion.Euler(-knee * 0.5f, 0f, 0f);
                lower.localRotation = Quaternion.Euler(knee, 0f, 0f);
                foot.localRotation = Quaternion.Euler(0f, footYaw, 0f);
            }
            if (liftLeft > 0f) _upperL.localRotation = Quaternion.Euler(-liftLeft, 0f, 0f) * _upperL.localRotation;
        }

        // 무릎을 knee만큼 굽혔을 때 발목이 바닥(기준 높이)에 오는 엉덩이 높이.
        static float StandingHips(float knee) =>
            RestAnkle + UpperLength * Mathf.Cos(knee * 0.5f * Mathf.Deg2Rad) + LowerLength * Mathf.Cos(knee * 0.5f * Mathf.Deg2Rad);

        [Test]
        public void StandingStill_PlantsBothFeet_AndLeavesThePoseAlone()
        {
            var hips = new Vector3(0f, StandingHips(20f), 0f);
            for (var i = 0; i < 10; i++)
            {
                Pose(hips);
                var before = _footL.position;
                _lock.Apply(Dt);
                Assert.That((_footL.position - before).magnitude, Is.LessThan(1e-4f), $"frame {i}");
            }
            Assert.That(_lock.Left.Planted && _lock.Right.Planted, Is.True);
            Assert.That(_lock.Left.Weight, Is.EqualTo(1f));
        }

        [Test]
        public void HipsSlideSlowly_PlantedFootStaysOnItsLockPoint()
        {
            var y = StandingHips(30f);
            Vector3 locked = default;
            for (var i = 0; i < 30; i++)
            {
                // 엉덩이가 0.06 m/s로 옆으로 밀린다(루트가 움직여 발이 미끄러지는 경우). 0.1초 뒤 완전히 고정.
                Pose(new Vector3(0.002f * i, y, 0f), knee: 30f);
                var animated = _footL.position;
                _lock.Apply(Dt);
                if (i == 6) locked = _footL.position;
                if (i > 6)
                {
                    Assert.That((_footL.position - locked).magnitude, Is.LessThan(1e-3f), $"frame {i}: foot slid");
                    Assert.That((animated - locked).magnitude, Is.GreaterThan(0f));
                }
            }
            Assert.That(_lock.Left.Planted, Is.True);
        }

        [Test]
        public void RootDriftsTooFar_FootReleasesWithoutJumping()
        {
            var y = StandingHips(30f);
            var last = Vector3.zero;
            var maxStep = 0f;
            var released = false;
            for (var i = 0; i < 90; i++)
            {
                // 0.15 m/s: 고정하는 속도보다 느리지만 0.8초면 풀리는 거리(0.12 m)를 넘는다.
                Pose(new Vector3(0.005f * i, y, 0f), knee: 30f);
                _lock.Apply(Dt);
                if (i > 0) maxStep = Mathf.Max(maxStep, (_footL.position - last).magnitude);
                last = _footL.position;
                released |= i > 10 && !_lock.Left.Planted;
            }
            Assert.That(released, Is.True, "the lock should let go after the drift limit");
            // 0.12 m를 따라잡기 속도(0.5 m/s, 프레임당 1.7 cm)로 줄인다. 섞지 않으면 12 cm가 한 번에 튄다.
            Assert.That(maxStep, Is.LessThan(0.025f));
        }

        [Test]
        public void FootStartsMovingFast_StepsAreTheAnimatedStepsPlusAtMostTheCatchUp()
        {
            // 서 있다가(끊김 동안 메운 프레임처럼) 갑자기 틱마다 8 cm씩 움직인다(돌아오는 섞기, 빠른 발차기).
            var y = StandingHips(30f);
            var catchUp = FootLockSettings.DefaultCatchUpSpeed * Dt;
            var last = Vector3.zero;
            var lastAnimated = Vector3.zero;
            for (var i = 0; i < 30; i++)
            {
                var x = i < 15 ? 0f : 0.08f * (i - 14);
                Pose(new Vector3(x, y, 0f), knee: 30f);
                var animated = _footL.position;
                _lock.Apply(Dt);
                if (i > 0)
                {
                    var step = (_footL.position - last).magnitude;
                    var animatedStep = (animated - lastAnimated).magnitude;
                    Assert.That(step, Is.LessThanOrEqualTo(animatedStep + catchUp + 1e-3f), $"frame {i}");
                }
                last = _footL.position;
                lastAnimated = animated;
            }
            Assert.That(_lock.Left.Planted, Is.False);
            Assert.That((_footL.position - lastAnimated).magnitude, Is.LessThan(1e-3f), "caught up with the animation");
        }

        [Test]
        public void LiftedFoot_IsNotLocked()
        {
            var y = StandingHips(20f);
            for (var i = 0; i < 10; i++)
            {
                Pose(new Vector3(0f, y, 0f), liftLeft: 50f);
                var animated = _footL.position;
                _lock.Apply(Dt);
                Assert.That((_footL.position - animated).magnitude, Is.LessThan(1e-4f));
            }
            Assert.That(_lock.Left.Planted, Is.False);
            Assert.That(_lock.Right.Planted, Is.True);
        }

        [Test]
        public void FloatingStraightLegs_HipsComeDownUntilFeetTouchTheFloor()
        {
            // 다리를 다 폈는데 발목이 4 cm 떠 있다(무대 아바타의 중앙값과 같은 정도).
            for (var i = 0; i < 30; i++)
            {
                Pose(new Vector3(0f, HipsRestHeight + 0.04f, 0f), knee: 0f, footYaw: 15f);
                _lock.Apply(Dt);
            }
            Assert.That(_lock.HipsDrop, Is.EqualTo(0.04f).Within(2e-3f));
            Assert.That(_root.transform.InverseTransformPoint(_footL.position).y, Is.EqualTo(RestAnkle).Within(2e-3f));
            Assert.That(_root.transform.InverseTransformPoint(_footR.position).y, Is.EqualTo(RestAnkle).Within(2e-3f));
            // 발 방향은 애니메이션 그대로다.
            Assert.That(Quaternion.Angle(_footL.rotation, Quaternion.Euler(0f, 15f, 0f)), Is.LessThan(0.1f));
        }

        [Test]
        public void NonFiniteFrame_DoesNotLetTheLoweredHipsJumpBackUp()
        {
            // 엉덩이를 4 cm 내린 상태에서 유한하지 않은 프레임이 하나 끼어도, 그 다음 프레임에 엉덩이가
            // 한 번에 올라가지 않고 HipsDropSpeed 안에서 움직인다(#91).
            var floating = new Vector3(0f, HipsRestHeight + 0.04f, 0f);
            for (var i = 0; i < 30; i++)
            {
                Pose(floating, knee: 0f);
                _lock.Apply(Dt);
            }
            Assert.That(_lock.HipsDrop, Is.EqualTo(0.04f).Within(2e-3f));
            var before = _hips.position.y;

            // Transform은 NaN 위치를 받지 않는다. 넘침으로 발목의 월드 위치를 유한하지 않게 만든다.
            Pose(new Vector3(float.MaxValue, floating.y, 0f), knee: 0f);
            _root.transform.localScale = new Vector3(4f, 1f, 1f);
            var x = _footL.position.x;
            Assert.That(float.IsNaN(x) || float.IsInfinity(x), Is.True, "the ankle must be non-finite in this frame");
            Assert.DoesNotThrow(() => _lock.Apply(Dt));
            _root.transform.localScale = Vector3.one;

            var maxStep = FootLockSettings.Default.HipsDropSpeed * Dt + 1e-4f;
            for (var i = 0; i < 30; i++)
            {
                Pose(floating, knee: 0f);
                _lock.Apply(Dt);
                Assert.That(Mathf.Abs(_hips.position.y - before), Is.LessThanOrEqualTo(maxStep), $"frame {i} after the non-finite frame");
                before = _hips.position.y;
            }
        }

        // #91 검증 메모: 깨진(유한하지 않은) 프레임 바로 그 프레임에 엉덩이가 내리기 전 높이로 보이고 다음 프레임에
        // 돌아왔다. 엉덩이 위치가 유한하면 그 프레임에도 내린 채로 둔다(#93).
        [Test]
        public void NonFiniteAnkle_HipsStayLoweredInThatFrame()
        {
            var floating = new Vector3(0f, HipsRestHeight + 0.04f, 0f);
            for (var i = 0; i < 30; i++)
            {
                Pose(floating, knee: 0f);
                _lock.Apply(Dt);
            }
            var lowered = _hips.position.y;
            Assert.That(lowered, Is.EqualTo(floating.y - 0.04f).Within(2e-3f));

            // 왼 발목만 넘쳐 유한하지 않다. 엉덩이는 유한하다.
            Pose(floating, knee: 0f);
            _footL.localPosition = new Vector3(float.MaxValue, -LowerLength, 0f);
            _lowerL.localScale = new Vector3(4f, 1f, 1f);
            var x = _footL.position.x;
            Assert.That(float.IsNaN(x) || float.IsInfinity(x), Is.True, "the ankle must be non-finite in this frame");
            Assert.DoesNotThrow(() => _lock.Apply(Dt));
            Assert.That(_hips.position.y, Is.EqualTo(lowered).Within(1e-4f), "the hips jumped up in the broken frame");
            _footL.localPosition = new Vector3(0f, -LowerLength, 0f);
            _lowerL.localScale = Vector3.one;

            var before = _hips.position.y;
            var maxStep = FootLockSettings.Default.HipsDropSpeed * Dt + 1e-4f;
            for (var i = 0; i < 30; i++)
            {
                Pose(floating, knee: 0f);
                _lock.Apply(Dt);
                Assert.That(Mathf.Abs(_hips.position.y - before), Is.LessThanOrEqualTo(maxStep), $"frame {i} after the broken frame");
                before = _hips.position.y;
            }
        }

        // 엉덩이를 내린 채 발 고정을 끄면, 끄는 섞기(0.15초)가 끝난 뒤에도 남은 내림을 HipsDropSpeed로 풀어
        // 엉덩이가 한 번에 올라가지 않는다(#93).
        [Test]
        public void Disabled_WithHipsLowered_HipsComeBackUpAtTheDropSpeed()
        {
            var floating = new Vector3(0f, HipsRestHeight + 0.04f, 0f);
            for (var i = 0; i < 30; i++)
            {
                Pose(floating, knee: 0f);
                _lock.Apply(Dt);
            }
            Assert.That(_lock.HipsDrop, Is.EqualTo(0.04f).Within(2e-3f));
            _lock.Enabled = false;
            var before = _hips.position.y;
            var maxStep = FootLockSettings.Default.HipsDropSpeed * Dt + 1e-4f;
            for (var i = 0; i < 30; i++)
            {
                Pose(floating, knee: 0f);
                _lock.Apply(Dt);
                Assert.That(Mathf.Abs(_hips.position.y - before), Is.LessThanOrEqualTo(maxStep), $"frame {i} after switching off");
                before = _hips.position.y;
            }
            Assert.That(_lock.HipsDrop, Is.Zero);
            Assert.That(_hips.position.y, Is.EqualTo(floating.y).Within(1e-5f));
        }

        [Test]
        public void PenetratingFoot_IsPushedUpToTheFloor()
        {
            var y = StandingHips(30f) - 0.03f;
            for (var i = 0; i < 10; i++)
            {
                Pose(new Vector3(0f, y, 0f), knee: 30f);
                _lock.Apply(Dt);
            }
            Assert.That(_root.transform.InverseTransformPoint(_footL.position).y, Is.EqualTo(RestAnkle).Within(1e-3f));
        }

        [Test]
        public void Disabled_BlendsBackToTheAnimatedPose()
        {
            var y = StandingHips(30f);
            for (var i = 0; i < 10; i++)
            {
                Pose(new Vector3(0.002f * i, y, 0f), knee: 30f);
                _lock.Apply(Dt);
            }
            _lock.Enabled = false;
            var last = _footL.position;
            // 보정 전체가 SwitchSeconds(0.3초, 9프레임)에 걸쳐 빠진다(#93).
            for (var i = 10; i < 25; i++)
            {
                Pose(new Vector3(0.002f * i, y, 0f), knee: 30f);
                var animated = _footL.position;
                _lock.Apply(Dt);
                Assert.That((_footL.position - last).magnitude, Is.LessThan(0.02f), $"frame {i}: jumped");
                last = _footL.position;
                if (i >= 20) Assert.That((_footL.position - animated).magnitude, Is.LessThan(1e-4f));
            }
            Assert.That(_lock.Active, Is.Zero);
        }

        [Test]
        public void StartsInItsEnabledState_WithoutFading()
        {
            // 꺼진 채로 만든 보정은 첫 프레임부터 다리를 건드리지 않는다. 켜진 채로 만든 보정은 첫 프레임부터 다 들어온다.
            // 섞기는 Play 중에 바꿀 때만 돈다(#93 검증: 꺼진 무대가 첫 0.3초 동안 다리 IK를 돌았다).
            var y = StandingHips(30f);
            _lock.Enabled = false;
            for (var i = 0; i < 10; i++)
            {
                Pose(new Vector3(0.002f * i, y, 0f), knee: 30f);
                var animated = _footL.position;
                var hips = _hips.position;
                _lock.Apply(Dt);
                Assert.That(_lock.Active, Is.Zero, $"frame {i}");
                Assert.That(_footL.position, Is.EqualTo(animated), $"frame {i}: foot moved");
                Assert.That(_hips.position, Is.EqualTo(hips), $"frame {i}: hips moved");
            }

            var enabled = new FootLock(_root.transform, _hips, _lock.Left, _lock.Right);
            Pose(new Vector3(0f, y, 0f), knee: 30f);
            enabled.Apply(Dt);
            Assert.That(enabled.Active, Is.EqualTo(1f));
        }

        [Test]
        public void NonFiniteTimeOrRestHeight_DoesNotThrowOrBreakTheBones()
        {
            Pose(new Vector3(0f, StandingHips(20f), 0f));
            Assert.DoesNotThrow(() => _lock.Apply(float.NaN));
            Assert.DoesNotThrow(() => _lock.Apply(-1f));
            Assert.DoesNotThrow(() => _lock.Apply(0f));
            Assert.DoesNotThrow(() => _lock.Apply(Dt));

            // 기준 높이가 유한하지 않은 다리: 디디지 않고 뼈를 망가뜨리지 않는다.
            var broken = new FootLock(_root.transform, _hips,
                FootLock.CreateLeg(_upperL, _lowerL, _footL, float.NaN),
                FootLock.CreateLeg(_upperR, _lowerR, _footR, RestAnkle));
            for (var i = 0; i < 5; i++)
            {
                Pose(new Vector3(0f, StandingHips(20f), 0f));
                Assert.DoesNotThrow(() => broken.Apply(Dt));
                Assert.That(IsFinite(_footL.position) && IsFinite(_upperL.rotation.eulerAngles), Is.True);
            }
            Assert.That(broken.Left.Planted, Is.False);
            Assert.That(broken.Right.Planted, Is.True);

            static bool IsFinite(Vector3 v) => !float.IsNaN(v.x + v.y + v.z) && !float.IsInfinity(v.x + v.y + v.z);
        }

        sealed class FakeContact : IFootContact
        {
            public bool Known { get; set; } = true;
            public bool Left, Right;
            public bool IsPlanted(bool left) => Known && (left ? Left : Right);
        }

        // 원본 판정(#206): 바깥 판정이 있으면 이 아바타의 높이·속도 문턱이 아니라 그 판정대로 딛고 뗀다.
        [Test]
        public void ExternalContact_DecidesWhenFeetPlantAndLift()
        {
            var contact = new FakeContact();
            _lock.Contact = contact;
            var hips = new Vector3(0f, StandingHips(20f), 0f);
            for (var i = 0; i < 5; i++)
            {
                Pose(hips);
                _lock.Apply(Dt);
            }
            Assert.That(_lock.Left.Planted || _lock.Right.Planted, Is.False, "low and still, but the source says no");

            contact.Left = true;
            Pose(hips, liftLeft: 50f); // 이 아바타의 발은 들렸어도 원본이 디뎠다고 하면 딛는다
            _lock.Apply(Dt);
            Assert.That(_lock.Left.Planted, Is.True);
            Assert.That(_lock.Right.Planted, Is.False);

            contact.Right = true;
            for (var i = 0; i < 10; i++)
            {
                Pose(hips);
                _lock.Apply(Dt);
            }
            Assert.That(_lock.Left.Planted && _lock.Right.Planted, Is.True);

            contact.Left = false;
            Pose(hips);
            _lock.Apply(Dt);
            Assert.That(_lock.Left.Planted, Is.False, "lifted when the source lifts");
            Assert.That(_lock.Right.Planted, Is.True);

            contact.Known = false; // 다리 정보가 없는 입력: 고정을 쉰다
            Pose(hips);
            _lock.Apply(Dt);
            Assert.That(_lock.Left.Planted || _lock.Right.Planted, Is.False);
        }

        // 바깥 판정이 있으면 아바타 쪽 뗌 문턱(높이·속도·밀림)은 보지 않는다. 두 아바타가 같은 때 뗀다.
        [Test]
        public void ExternalContact_IgnoresThisAvatarsReleaseThresholds()
        {
            var contact = new FakeContact { Left = true, Right = true };
            _lock.Contact = contact;
            var y = StandingHips(20f);
            for (var i = 0; i < 5; i++)
            {
                Pose(new Vector3(0f, y, 0f));
                _lock.Apply(Dt);
            }
            Assert.That(_lock.Left.Planted, Is.True);
            for (var i = 0; i < 5; i++)
            {
                // 엉덩이가 프레임마다 3 cm(0.9 m/s) 밀려 이 아바타 혼자라면 속도로 뗄 자리다.
                Pose(new Vector3(0.03f * (i + 1), y, 0f));
                _lock.Apply(Dt);
            }
            Assert.That(_lock.Left.Planted && _lock.Right.Planted, Is.True);
        }

        [Test]
        public void Apply_DoesNotAllocate()
        {
            var y = StandingHips(30f);
            for (var i = 0; i < 5; i++)
            {
                Pose(new Vector3(0.002f * i, y, 0f), knee: 30f);
                _lock.Apply(Dt);
            }
            var hips = _hips;
            Assert.That(() =>
            {
                for (var i = 0; i < 200; i++)
                {
                    hips.localPosition = new Vector3(0.003f * (i % 50), y + 0.02f * Mathf.Sin(i * 0.3f), 0f);
                    _lock.Apply(Dt);
                }
            }, Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void Settings_UnusableValuesFallBackToDefaults()
        {
            var s = new FootLockSettings
            {
                ContactHeight = float.NaN, ContactSpeed = -1f, ReleaseHeight = float.PositiveInfinity, ReleaseSpeed = 0f,
                ReleaseDistance = float.NaN, BlendSeconds = 0f, CatchUpSpeed = -2f, MaxHipsDrop = -0.1f, HipsDropSpeed = float.NaN,
            }.Sanitized();
            var d = FootLockSettings.Default;
            Assert.That(s.ContactHeight, Is.EqualTo(d.ContactHeight));
            Assert.That(s.ContactSpeed, Is.EqualTo(d.ContactSpeed));
            Assert.That(s.ReleaseHeight, Is.EqualTo(d.ReleaseHeight));
            Assert.That(s.ReleaseSpeed, Is.EqualTo(d.ReleaseSpeed));
            Assert.That(s.ReleaseDistance, Is.EqualTo(d.ReleaseDistance));
            Assert.That(s.BlendSeconds, Is.EqualTo(d.BlendSeconds));
            Assert.That(s.CatchUpSpeed, Is.EqualTo(d.CatchUpSpeed));
            Assert.That(s.MaxHipsDrop, Is.EqualTo(d.MaxHipsDrop));
            Assert.That(s.HipsDropSpeed, Is.EqualTo(d.HipsDropSpeed));
        }
    }
}
