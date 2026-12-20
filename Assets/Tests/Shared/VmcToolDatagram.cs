using System.Collections.Generic;
using UnityEngine;
using VirtualLive.Input.Vmc;

namespace VirtualLive.Tests
{
    /// <summary>
    /// 다리를 추적하지 않는 외부 VMC 도구가 보내는 한 프레임(#272). 도구는 허벅지·정강이·발·발가락을 정확히 identity로,
    /// Hips를 (0.011, 0.508, 2.1) m처럼 보낸다. EditMode(<c>VmcUntrackedLegsTests</c>)와 PlayMode
    /// (<c>VmcToolStageTests</c>)가 함께 쓴다.
    /// </summary>
    public static class VmcToolDatagram
    {
        /// <summary>도구가 보내는 엉덩이 위치(미터).</summary>
        public static readonly Vector3 ToolHips = new Vector3(0.011f, 0.508f, 2.1f);

        /// <summary>척추에서 머리까지.</summary>
        public static readonly HumanBodyBones[] Torso =
        {
            HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head,
        };

        /// <summary>척추에서 머리까지와 위팔 둘.</summary>
        public static readonly HumanBodyBones[] TorsoAndUpperArms =
        {
            HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Neck, HumanBodyBones.Head,
            HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
        };

        /// <summary>
        /// root(원점), Hips(<paramref name="hips"/>), <paramref name="upperBones"/>(회전 <paramref name="upper"/>),
        /// <paramref name="sendLegs"/>이면 <see cref="VmcFrameConverter.LegBones"/>(회전 <paramref name="leg"/>)를 이 순서로
        /// 담은 번들. Hips 말고는 위치가 0이다.
        /// </summary>
        public static byte[] Build(Vector3 hips, IEnumerable<HumanBodyBones> upperBones, Quaternion upper, Quaternion leg,
                                   bool sendLegs = true)
        {
            var w = new OscWriter(4096);
            w.BeginBundle();
            Pose(w, VmcNames.RootAddress, "root", Vector3.zero, Quaternion.identity);
            Pose(w, VmcNames.BoneAddress, "Hips", hips, Quaternion.identity);
            foreach (var bone in upperBones) Pose(w, VmcNames.BoneAddress, bone.ToString(), Vector3.zero, upper);
            if (sendLegs)
                foreach (var bone in VmcFrameConverter.LegBones) Pose(w, VmcNames.BoneAddress, bone.ToString(), Vector3.zero, leg);
            w.EndBundle();
            return w.ToArray();
        }

        static void Pose(OscWriter w, string address, string name, Vector3 p, Quaternion q)
        {
            w.BeginMessage(address, "sfffffff");
            w.String(name);
            w.Float(p.x);
            w.Float(p.y);
            w.Float(p.z);
            w.Float(q.x);
            w.Float(q.y);
            w.Float(q.z);
            w.Float(q.w);
            w.EndMessage();
        }
    }
}
