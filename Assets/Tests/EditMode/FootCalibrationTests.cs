using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using VirtualLive.Input;
using VirtualLive.Retarget;
using Object = UnityEngine.Object;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace VirtualLive.Tests
{
    // 캐릭터별 보정과 원본 기준 디딤 판정(#206). 아바타 없이 정규화 리그로 본다.
    public sealed class FootCalibrationTests
    {
        const double Dt = 1.0 / 30.0;
        static readonly float Leg = AvatarCalibration.Source.LegLength; // 0.84

        readonly List<Object> _objects = new List<Object>();
        GameObject _host;
        NormalizedHumanoidRig _rig;
        SourceFootContact _contact;
        MotionFrame _frame;
        double _time;

        [SetUp]
        public void SetUp()
        {
            _host = Track(new GameObject("FootCalibrationTest"));
            _rig = new NormalizedHumanoidRig(_host.transform, "SourceRig");
            _objects.Add(_rig.Avatar);
            _contact = new SourceFootContact();
            _frame = new MotionFrame();
            _time = 10.0;
        }

        // 편집 모드에서는 Object.Destroy를 부를 수 없어 리그의 Dispose 대신 직접 지운다.
        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.DestroyImmediate(o);
            _objects.Clear();
        }

        T Track<T>(T o) where T : Object
        {
            _objects.Add(o);
            return o;
        }

        // ---------- 캐릭터별 보정 ----------

        [Test]
        public void Calibration_SourceIsTheNormalizedRig_ReadFromItsTPose()
        {
            var source = AvatarCalibration.Source;
            Assert.That(source.HipsHeight, Is.EqualTo(0.92f));
            Assert.That(source.AnkleHeight, Is.EqualTo(0.08f));
            Assert.That(source.LegLength, Is.EqualTo(0.84f).Within(1e-6f));

            var read = AvatarCalibration.FromRestPose(_rig.Root, _rig.GetBone(HumanBodyBones.Hips),
                _rig.GetBone(HumanBodyBones.LeftFoot), _rig.GetBone(HumanBodyBones.RightFoot));
            Assert.That(read.IsValid, Is.True);
            Assert.That(read.HipsHeight, Is.EqualTo(source.HipsHeight).Within(1e-5f));
            Assert.That(read.AnkleHeight, Is.EqualTo(source.AnkleHeight).Within(1e-5f));

            // 루트의 균일 스케일은 루트 공간 값을 바꾸지 않는다(리타기터가 루트 공간에서 옮긴다).
            _rig.Root.localScale = Vector3.one * 0.85f;
            read = AvatarCalibration.FromRestPose(_rig.Root, _rig.GetBone(HumanBodyBones.Hips),
                _rig.GetBone(HumanBodyBones.LeftFoot), _rig.GetBone(HumanBodyBones.RightFoot));
            Assert.That(read.HipsHeight, Is.EqualTo(source.HipsHeight).Within(1e-5f));
        }

        [Test]
        public void Calibration_HipsScaleWithTheLegAboveTheAvatarsOwnAnkle()
        {
            // 무대의 남자 아바타와 비슷한 다리: 엉덩이 1.027 m, 밑창 포함 발목 0.130 m.
            var c = new AvatarCalibration(1.027f, 0.130f);
            var k = c.ScaleFrom(AvatarCalibration.Source);
            Assert.That(k, Is.EqualTo(0.897f / 0.84f).Within(1e-5f));

            // 원본이 T자세로 서면 아바타도 제 T자세 엉덩이 높이에 선다(발목이 제 T자세 높이).
            var standing = c.HipsFrom(new Vector3(0f, 0.92f, 0f), AvatarCalibration.Source);
            Assert.That(standing.y, Is.EqualTo(1.027f).Within(1e-5f));

            // 높이는 원본 발목 위 몫을, 수평 이동은 그대로 다리 비율로 옮긴다.
            var moved = c.HipsFrom(new Vector3(0.3f, 0.70f, -1.2f), AvatarCalibration.Source);
            Assert.That(moved.x, Is.EqualTo(0.3f * k).Within(1e-5f));
            Assert.That(moved.y, Is.EqualTo(0.130f + 0.62f * k).Within(1e-5f));
            Assert.That(moved.z, Is.EqualTo(-1.2f * k).Within(1e-5f));
        }

        [Test]
        public void Calibration_Invalid_WithoutBonesOrLeg()
        {
            Assert.That(default(AvatarCalibration).IsValid, Is.False);
            Assert.That(new AvatarCalibration(0.1f, 0.08f).IsValid, Is.False);
            Assert.That(new AvatarCalibration(float.NaN, 0.08f).IsValid, Is.False);
            Assert.That(AvatarCalibration.FromRestPose(_rig.Root, null, null, null).IsValid, Is.False);
            Assert.That(AvatarCalibration.FromRestPose((Animator)null).IsValid, Is.False);
        }

        // 리타기터는 보정한 목표의 엉덩이를 근육 공간의 몸 위치 대신 다리 비율로 둔다.
        [Test]
        public void Retargeter_CalibratedTarget_HipsPlacedByLegRatio()
        {
            var retargeterHost = Track(new GameObject("Retargeter"));
            var retargeter = retargeterHost.AddComponent<HumanoidRetargeter>();
            _objects.Add(retargeter.SourceRig.Avatar);
            var targetHost = Track(new GameObject("TargetHost"));
            targetHost.transform.position = new Vector3(0.85f, 0f, 0f);
            var target = new NormalizedHumanoidRig(targetHost.transform, "Target");
            _objects.Add(target.Avatar);
            var calibration = new AvatarCalibration(1.0f, 0.1f); // 다리 0.9 m
            Assert.That(retargeter.AddTarget(target.Avatar, target.Root, target.GetBone(HumanBodyBones.Hips), calibration), Is.True);
            Assert.That(retargeter.TryGetCalibration(target.Root, out var stored), Is.True);
            Assert.That(stored.HipsHeight, Is.EqualTo(1.0f));

            var frame = new MotionFrame();
            frame.HipsPosition = new Vector3(0.2f, 0.80f, -0.4f);
            frame.SetBone(HumanBodyBones.Hips, Quaternion.identity, 1f);
            retargeter.Apply(frame);

            var k = 0.9f / 0.84f;
            var expected = target.Root.TransformPoint(new Vector3(0.2f * k, 0.1f + 0.72f * k, -0.4f * k));
            Assert.That((target.GetBone(HumanBodyBones.Hips).position - expected).magnitude, Is.LessThan(1e-4f));
            Assert.That(retargeter.FootContact.FloorOffset, Is.EqualTo(0f), "no legs in the frame: the floor stays");
        }

        // ---------- 원본 기준 디딤 판정 ----------

        // 원본 자세를 리그에 쓰고 판정한다(리타기터가 하는 것과 같다). knee는 두 무릎, liftLeft는 왼 허벅지를 앞으로 든 각.
        void Step(Vector3 hips, float knee = 0f, float liftLeft = 0f, bool legs = true, bool filled = false, double dt = Dt)
        {
            _time += dt;
            _frame.SourceTime = _time;
            _frame.IsFilled = filled;
            _frame.HipsPosition = hips;
            var c = legs ? 1f : 0f;
            _frame.SetBone(HumanBodyBones.Hips, Quaternion.identity, 1f);
            _frame.SetBone(HumanBodyBones.LeftUpperLeg, Quaternion.Euler(-knee * 0.5f - liftLeft, 0f, 0f), c);
            _frame.SetBone(HumanBodyBones.RightUpperLeg, Quaternion.Euler(-knee * 0.5f, 0f, 0f), c);
            _frame.SetBone(HumanBodyBones.LeftLowerLeg, Quaternion.Euler(knee, 0f, 0f), c);
            _frame.SetBone(HumanBodyBones.RightLowerLeg, Quaternion.Euler(knee, 0f, 0f), c);
            _frame.SetBone(HumanBodyBones.LeftFoot, Quaternion.identity, c);
            _frame.SetBone(HumanBodyBones.RightFoot, Quaternion.identity, c);
            if (legs)
                for (var i = 0; i < NormalizedHumanoidRig.Bones.Count; i++)
                {
                    var bone = NormalizedHumanoidRig.Bones[i];
                    if (_frame.GetConfidence(bone) > 0f) _rig.SetLocalRotation(bone, _frame.GetRotation(bone));
                }
            if (!float.IsNaN(hips.x + hips.y + hips.z)) _rig.SetHipsPosition(hips); // 리타기터도 유한하지 않은 엉덩이는 쓰지 않는다
            _contact.Update(_rig, _frame);
        }

        static Vector3 Standing(float y = 0.92f) => new Vector3(0f, y, 0f);

        [Test]
        public void Contact_StandingStill_PlantsBothFeet()
        {
            Step(Standing());
            Assert.That(_contact.Known, Is.True);
            Assert.That(_contact.IsPlanted(true), Is.False, "the first frame has no speed yet");
            Step(Standing());
            Assert.That(_contact.IsPlanted(true) && _contact.IsPlanted(false), Is.True);
            Assert.That(_contact.Height(true), Is.EqualTo(0f).Within(1e-4f));
        }

        // 연기자의 다리가 리그보다 길면 리그의 발목이 T자세보다 떠서 선다. 원본 바닥이 그만큼 따라가 디딤을 잡는다.
        [Test]
        public void Contact_PerformerStandsHigherThanTheRig_FloorFollowsAndFeetPlant()
        {
            var hips = Standing(0.92f + 0.027f); // 기본 클립의 +2.7 cm
            for (var i = 0; i < 2; i++) Step(hips);
            Assert.That(_contact.IsPlanted(true), Is.False, "2.7 cm above the rig's floor is above the contact height");
            for (var i = 0; i < 300; i++) Step(hips); // 10초
            Assert.That(_contact.FloorOffset, Is.EqualTo(0.027f).Within(0.002f));
            Assert.That(_contact.IsPlanted(true) && _contact.IsPlanted(false), Is.True);
        }

        // 발끝으로 선 발(바닥 위 5 cm)과 든 발은 고정하지 않는다. 다른 발이 바닥에 있으면 바닥도 오르지 않는다.
        [Test]
        public void Contact_LiftedFoot_IsNotPlanted_AndDoesNotRaiseTheFloor()
        {
            for (var i = 0; i < 60; i++) Step(Standing(), liftLeft: 30f);
            Assert.That(_contact.IsPlanted(true), Is.False);
            Assert.That(_contact.IsPlanted(false), Is.True);
            Assert.That(_contact.Height(true) * Leg, Is.GreaterThan(0.05f));
            Assert.That(_contact.FloorOffset, Is.EqualTo(0f).Within(1e-4f));
        }

        // 뛰어오른 두 발은 디딘 발을 뗀다. 높이 떠 있으면 바닥도 따라 오르지 않는다(엉덩이가 프레임마다 1.2 cm 오른다).
        [Test]
        public void Contact_Jump_LiftsBothFeet_AndKeepsTheFloor()
        {
            for (var i = 0; i < 5; i++) Step(Standing());
            Assert.That(_contact.IsPlanted(true), Is.True);
            for (var i = 0; i < 10; i++) Step(Standing(0.92f + 0.012f * (i + 1)));
            Assert.That(_contact.IsPlanted(true) || _contact.IsPlanted(false), Is.False);
            for (var i = 0; i < 30; i++) Step(Standing(0.92f + 0.12f));
            Assert.That(_contact.IsPlanted(true) || _contact.IsPlanted(false), Is.False, "hanging still in the air");
            // 오르는 처음 몇 프레임(바닥 위 FloorWindow 안)만 바닥이 따라가므로 조금만 오른다.
            Assert.That(_contact.FloorOffset, Is.LessThan(0.005f));
        }

        [Test]
        public void Contact_MovingFeet_AreNotPlanted()
        {
            for (var i = 0; i < 30; i++) Step(new Vector3(0.04f * i, 0.92f, 0f)); // 1.2 m/s
            Assert.That(_contact.IsPlanted(true) || _contact.IsPlanted(false), Is.False);
            Assert.That(_contact.Speed(true) * Leg, Is.EqualTo(1.2f).Within(0.05f));
        }

        // 다리가 없는 입력(웹캠 상체): 고정을 쉰다.
        [Test]
        public void Contact_NoLegs_IsUnknown_AndNothingPlants()
        {
            for (var i = 0; i < 5; i++) Step(Standing());
            Assert.That(_contact.IsPlanted(true), Is.True);
            Step(Standing(), legs: false);
            Assert.That(_contact.Known, Is.False);
            Assert.That(_contact.IsPlanted(true) || _contact.IsPlanted(false), Is.False);
        }

        // 메운 프레임(끊김)은 판정을 그대로 둔다.
        [Test]
        public void Contact_FilledFrames_KeepTheLastJudgement()
        {
            for (var i = 0; i < 5; i++) Step(Standing());
            for (var i = 0; i < 10; i++) Step(Standing(1.2f), filled: true);
            Assert.That(_contact.IsPlanted(true) && _contact.IsPlanted(false), Is.True);
        }

        // 클립 경계의 엉덩이 점프(#205)와 긴 틈은 두 발을 떼고 처음부터 본다. 그다음 프레임에 다시 딛는다.
        [Test]
        public void Contact_HipsJumpOrGap_LiftsAndJudgesAfresh()
        {
            for (var i = 0; i < 5; i++) Step(Standing());
            Step(new Vector3(0f, 0.92f, -2.7f));
            Assert.That(_contact.IsPlanted(true) || _contact.IsPlanted(false), Is.False, "jump");
            Step(new Vector3(0f, 0.92f, -2.7f));
            Assert.That(_contact.IsPlanted(true) && _contact.IsPlanted(false), Is.True);

            Step(new Vector3(0f, 0.92f, -2.7f), dt: 1.0);
            Assert.That(_contact.IsPlanted(true) || _contact.IsPlanted(false), Is.False, "gap");
        }

        [Test]
        public void Contact_NonFinitePose_ResetsWithoutThrowing()
        {
            for (var i = 0; i < 5; i++) Step(Standing());
            Assert.DoesNotThrow(() => Step(new Vector3(float.NaN, 0.92f, 0f)));
            Assert.That(_contact.Known, Is.False);
            Assert.DoesNotThrow(() => _contact.Update(null, _frame));
            Assert.DoesNotThrow(() => _contact.Update(_rig, null));
        }

        [Test]
        public void Contact_Settings_UnusableValuesFallBackToDefaults()
        {
            _contact.Settings = new FootContactSettings { ContactHeight = float.NaN, ContactSpeed = -1f, FloorSeconds = 0f };
            var s = _contact.Settings;
            Assert.That(s.ContactHeight, Is.EqualTo(FootContactSettings.DefaultContactHeight));
            Assert.That(s.ContactSpeed, Is.EqualTo(FootContactSettings.DefaultContactSpeed));
            Assert.That(s.ReleaseHeight, Is.EqualTo(FootContactSettings.DefaultReleaseHeight));
            Assert.That(s.FloorSeconds, Is.EqualTo(FootContactSettings.DefaultFloorSeconds));
        }

        [Test]
        public void Contact_Update_DoesNotAllocate()
        {
            for (var i = 0; i < 5; i++) Step(Standing());
            Assert.That(() =>
            {
                for (var i = 0; i < 200; i++)
                {
                    _time += Dt;
                    _frame.SourceTime = _time;
                    _frame.HipsPosition = new Vector3(0.003f * (i % 50), 0.92f + 0.02f * Mathf.Sin(i * 0.3f), 0f);
                    _rig.SetHipsPosition(_frame.HipsPosition);
                    _contact.Update(_rig, _frame);
                }
            }, Is.Not.AllocatingGCMemory());
        }
    }
}
