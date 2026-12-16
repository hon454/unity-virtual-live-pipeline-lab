using NUnit.Framework;
using UnityEngine;
using VirtualLive.Input;

namespace VirtualLive.Tests
{
    public class MotionFrameTests
    {
        [Test]
        public void NewFrame_HasNoData()
        {
            var frame = new MotionFrame();
            Assert.That(frame.BoneRotations.Length, Is.EqualTo((int)HumanBodyBones.LastBone));
            for (var i = 0; i < MotionFrame.BoneCount; i++)
            {
                Assert.That(frame.BoneRotations[i], Is.EqualTo(Quaternion.identity));
                Assert.That(frame.BoneConfidence[i], Is.Zero);
            }
            Assert.That(frame.Face.HasData, Is.False);
            Assert.That(frame.Face.BlendShapes.Length, Is.EqualTo(52));
        }

        [Test]
        public void SetBone_ClampsConfidence()
        {
            var frame = new MotionFrame();
            frame.SetBone(HumanBodyBones.LeftHand, Quaternion.Euler(0f, 90f, 0f), 1.5f);
            frame.SetBone(HumanBodyBones.RightHand, Quaternion.identity, -0.5f);
            Assert.That(frame.GetConfidence(HumanBodyBones.LeftHand), Is.EqualTo(1f));
            Assert.That(frame.GetConfidence(HumanBodyBones.RightHand), Is.EqualTo(0f));
            Assert.That(frame.GetRotation(HumanBodyBones.LeftHand), Is.EqualTo(Quaternion.Euler(0f, 90f, 0f)));
        }

        [Test]
        public void CopyFrom_CopiesEveryFieldWithoutSharingArrays()
        {
            var source = new MotionFrame
            {
                SourceId = "bvh-recorded",
                Sequence = 42,
                SourceTime = 1.25,
                ReceiveTime = 3.5,
                HipsPosition = new Vector3(0.1f, 0.9f, -0.2f),
            };
            source.SetBone(HumanBodyBones.Spine, Quaternion.Euler(10f, 0f, 0f), 0.75f);
            source.Face.HasData = true;
            source.Face.BlendShapes[3] = 0.5f;
            source.Face.HeadRotation = Quaternion.Euler(0f, 20f, 0f);
            source.Face.Gaze = Vector3.left;

            var copy = new MotionFrame();
            copy.CopyFrom(source);
            source.SetBone(HumanBodyBones.Spine, Quaternion.identity, 0f);
            source.Face.BlendShapes[3] = 0f;

            Assert.That(copy.SourceId, Is.EqualTo("bvh-recorded"));
            Assert.That(copy.Sequence, Is.EqualTo(42));
            Assert.That(copy.SourceTime, Is.EqualTo(1.25));
            Assert.That(copy.ReceiveTime, Is.EqualTo(3.5));
            Assert.That(copy.HipsPosition, Is.EqualTo(new Vector3(0.1f, 0.9f, -0.2f)));
            Assert.That(copy.GetRotation(HumanBodyBones.Spine), Is.EqualTo(Quaternion.Euler(10f, 0f, 0f)));
            Assert.That(copy.GetConfidence(HumanBodyBones.Spine), Is.EqualTo(0.75f));
            Assert.That(copy.Face.HasData, Is.True);
            Assert.That(copy.Face.BlendShapes[3], Is.EqualTo(0.5f));
            Assert.That(copy.Face.HeadRotation, Is.EqualTo(Quaternion.Euler(0f, 20f, 0f)));
            Assert.That(copy.Face.Gaze, Is.EqualTo(Vector3.left));
        }

        [Test]
        public void Clear_ResetsToNoData()
        {
            var frame = new MotionFrame { SourceId = "x", Sequence = 9 };
            frame.SetBone(HumanBodyBones.Head, Quaternion.Euler(0f, 0f, 30f), 1f);
            frame.Face.HasData = true;
            frame.Clear();
            Assert.That(frame.SourceId, Is.Empty);
            Assert.That(frame.Sequence, Is.Zero);
            Assert.That(frame.GetConfidence(HumanBodyBones.Head), Is.Zero);
            Assert.That(frame.GetRotation(HumanBodyBones.Head), Is.EqualTo(Quaternion.identity));
            Assert.That(frame.Face.HasData, Is.False);
        }
    }
}
