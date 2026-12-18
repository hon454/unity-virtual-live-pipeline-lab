using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using UniVRM10;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Input.Wire;
using VirtualLive.Retarget;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // Humanoid 리타기팅(#9). 녹화 클립(짧은 클립, 1초마다 64프레임)을 Python 송신기와 같은 패킷으로 묶은
    // 고정값을 재생하고, 프레임마다 아바타의 주요 뼈 방향을 BVH 원본 관절 위치로 계산한 방향과 비교한다.
    // 고정값: python3 Tools/make_retarget_recording.py. 무대 아바타는 python3 Tools/fetch_avatars.py로 받는다.
    public sealed class RetargetTests
    {
        // 주요 뼈 9개(몸통, 위·아래팔, 허벅지, 정강이) 방향의 허용 오차. 근거는 아래 테스트의 로그와
        // ARCHITECTURE.md "리타기팅"에 적는다: 근육 공간의 한계와 아바타마다 다른 기준 자세가 오차를 만든다.
        const float MaxAngleTolerance = 20f;
        const float MeanAngleTolerance = 5f;
        const float ReceiveTimeout = 2f;

        // 낮은 쪽 발목 높이가 T자세와 다른 정도의 중앙값 허용치(미터). 발 고정은 IK(M2)의 일이라 느슨하게 둔다.
        const float FootFloorTolerance = 0.05f;

        const string DirectionsFile = "retarget_short_clip_directions.txt";

        readonly List<IDisposable> _disposables = new List<IDisposable>();
        readonly List<GameObject> _objects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
            foreach (var d in _disposables) d.Dispose();
            _disposables.Clear();
        }

        // ---------- fixture ----------

        readonly struct Segment
        {
            public readonly HumanBodyBones From, To;
            public readonly Vector3 Direction;

            public Segment(HumanBodyBones from, HumanBodyBones to, Vector3 direction)
            {
                From = from;
                To = to;
                Direction = direction;
            }

            public string Name => $"{From}->{To}";
        }

        // BVH 원본 관절 위치로 계산한 뼈 방향(Unity 좌표). 프레임 번호 → 뼈 9개.
        static Dictionary<uint, List<Segment>> LoadDirections()
        {
            var result = new Dictionary<uint, List<Segment>>();
            foreach (var line in File.ReadAllLines(Path.Combine(PlayModeTestSupport.FixtureDir, DirectionsFile)))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var p = line.Split(' ');
                var frame = uint.Parse(p[0], CultureInfo.InvariantCulture);
                var dir = new Vector3(F(p[3]), F(p[4]), F(p[5]));
                if (!result.TryGetValue(frame, out var list)) result[frame] = list = new List<Segment>();
                list.Add(new Segment(Enum.Parse<HumanBodyBones>(p[1]), Enum.Parse<HumanBodyBones>(p[2]), dir));
            }
            return result;

            static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);
        }

        // ---------- error bookkeeping ----------

        sealed class AngleStats
        {
            readonly Dictionary<string, List<float>> _bySegment = new Dictionary<string, List<float>>();
            string _worst = "";
            float _worstAngle;

            public void Add(string target, uint frame, Segment segment, Vector3 actual)
            {
                var angle = Vector3.Angle(segment.Direction, actual);
                var key = $"{target} {segment.Name}";
                if (!_bySegment.TryGetValue(key, out var list)) _bySegment[key] = list = new List<float>();
                list.Add(angle);
                if (angle > _worstAngle)
                {
                    _worstAngle = angle;
                    _worst = $"{key} at frame {frame}";
                }
            }

            public float Max => _bySegment.Values.SelectMany(v => v).DefaultIfEmpty(0f).Max();
            public float Mean => _bySegment.Values.SelectMany(v => v).DefaultIfEmpty(0f).Average();
            public int Count => _bySegment.Values.Sum(v => v.Count);

            public string Report()
            {
                var sb = new StringBuilder();
                sb.AppendLine($"samples {Count}, mean {Mean:0.0}°, max {Max:0.0}° ({_worst})");
                foreach (var kv in _bySegment.OrderBy(kv => kv.Key))
                {
                    var sorted = kv.Value.OrderBy(v => v).ToList();
                    sb.AppendLine($"  {kv.Key,-44} mean {sorted.Average(),5:0.0}°  p90 {sorted[(int)(sorted.Count * 0.9f)],5:0.0}°  max {sorted.Last(),5:0.0}°");
                }
                return sb.ToString();
            }
        }

        static Vector3 SegmentDirection(Transform root, Func<HumanBodyBones, Transform> bone, Segment segment)
        {
            var a = bone(segment.From);
            var b = bone(segment.To);
            Assert.That(a, Is.Not.Null, segment.From.ToString());
            Assert.That(b, Is.Not.Null, segment.To.ToString());
            // 아바타 루트 공간. 루트 회전은 identity이고 균일 스케일은 방향을 바꾸지 않는다.
            return root.InverseTransformDirection(b.position - a.position).normalized;
        }

        // ---------- tests ----------

        // 아바타 파일 없이 도는 검사: 크기가 다른(0.85배) 기준 리그를 목표로 삼아도 방향이 원본을 따른다.
        [UnityTest]
        public IEnumerator Retarget_RecordedClip_ScaledRigTargetFollowsSourceBoneDirections()
        {
            var recording = PlayModeTestSupport.Recording.Load(PlayModeTestSupport.RetargetRecordingPath);
            var directions = LoadDirections();
            var retargeter = NewRetargeter();

            var host = NewObject("ScaledTarget");
            host.transform.position = new Vector3(2f, 0f, 0f);
            host.transform.localScale = Vector3.one * 0.85f;
            var target = new NormalizedHumanoidRig(host.transform, "TargetRig");
            _disposables.Add(target);
            Assert.That(retargeter.AddTarget(target.Avatar, target.Root), Is.True);

            Assert.That(JointStreamCodec.TryReadSkeleton(recording.Skeleton, out var skeleton), Is.True);
            var converter = new BvhJointStreamConverter();
            Assert.That(converter.SetSkeleton(skeleton), Is.True);
            var jointFrame = new JointStreamFrame();
            var frame = new MotionFrame();
            var stats = new AngleStats();
            foreach (var (sequence, packet) in recording.Frames)
            {
                Assert.That(JointStreamCodec.TryReadFrame(packet, jointFrame), Is.True);
                converter.Convert(jointFrame, frame);
                retargeter.Apply(frame);
                foreach (var segment in directions[sequence])
                    stats.Add("rig0.85", sequence, segment, SegmentDirection(target.Root, target.GetBone, segment));
            }
            yield return null;

            Debug.Log("[RetargetTest] scaled rig vs BVH original\n" + stats.Report());
            Assert.That(stats.Count, Is.EqualTo(recording.Frames.Count * 9));
            Assert.That(stats.Max, Is.LessThan(MaxAngleTolerance), stats.Report());
            Assert.That(stats.Mean, Is.LessThan(MeanAngleTolerance), stats.Report());
        }

        // 완료 기준: 녹화 클립을 루프백 UDP로 재생하고, 정해진 프레임(1초마다 64개)마다 두 아바타의 주요 뼈 방향이
        // BVH 원본과 허용 오차 안인지 본다. 두 아바타는 같은 Unity 프레임에 같은 시퀀스를 받는다.
        [UnityTest]
        public IEnumerator Retarget_RecordedClip_BothStageAvatarsFollowSourceBoneDirections()
        {
            var recording = PlayModeTestSupport.Recording.Load(PlayModeTestSupport.RetargetRecordingPath);
            var directions = LoadDirections();
            var source = NewSource();
            StageBootstrap bootstrap = null;
            yield return BuildStageOrIgnore(source, b => bootstrap = b);
            bootstrap.LockFeet = false; // 리타기팅만 잰다. 발 고정의 전후는 FootLockComparisonTests
            var retargeter = bootstrap.Retargeter;
            // 손 위치(#231)도 끄고 뼈 방향만 잰다. 손 위치는 손을 아바타 얼굴 옆으로 옮겨 팔 방향을 일부러 바꾼다. 켠 값은 아래 두 번째 재생.
            retargeter.PlaceHands = false;
            Assert.That(retargeter.TargetCount, Is.EqualTo(StageLayout.Avatars.Length));

            // 엉덩이 높이 정규화 확인: T자세(불러온 직후)의 발목 높이를 기준으로, 프레임마다 낮은 쪽 발목이
            // 얼마나 뜨거나 가라앉는지 본다. 엉덩이 이동은 리그 비율(0.92 m)을 기준으로 옮기므로
            // 연기자(서 있을 때 0.93 m)와 비율이 같으면 체형과 상관없이 발이 바닥 근처에 남는다.
            var restAnkle = bootstrap.Rig.Avatars.ToDictionary(a => a.Spec.Name, a => LowerAnkleHeight(a.Instance));
            var footOffsets = bootstrap.Rig.Avatars.ToDictionary(a => a.Spec.Name, _ => new List<float>());

            using var sender = new UdpClient(AddressFamily.InterNetwork);
            var stats = new AngleStats();
            var applied = 0;
            foreach (var (sequence, packet) in recording.Frames)
            {
                yield return PlayModeTestSupport.SendAndWaitApplied(sender, source, retargeter, recording, sequence, packet, ReceiveTimeout);
                yield return null; // UniVRM이 LateUpdate에서 컨트롤 리그를 실제 뼈로 옮긴 뒤
                applied++;

                var frame = retargeter.LastFrame;
                Assert.That(retargeter.LastRetargetTime, Is.GreaterThanOrEqualTo(frame.ReceiveTime), "t2 before t1");
                foreach (var avatar in bootstrap.Rig.Avatars)
                {
                    var humanoid = avatar.Instance.Humanoid;
                    foreach (var segment in directions[sequence])
                        stats.Add(avatar.Spec.Name, sequence, segment,
                            SegmentDirection(avatar.Instance.transform, humanoid.GetBoneTransform, segment));
                    footOffsets[avatar.Spec.Name].Add(LowerAnkleHeight(avatar.Instance) - restAnkle[avatar.Spec.Name]);
                }
            }

            Debug.Log("[RetargetTest] stage avatars vs BVH original\n" + stats.Report());
            foreach (var kv in footOffsets)
            {
                var sorted = kv.Value.OrderBy(v => v).ToList();
                var median = sorted[sorted.Count / 2];
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "[RetargetTest] {0} lower ankle vs T-pose: rest {1:0.000} m, min {2:+0.000;-0.000} m, median {3:+0.000;-0.000} m, max {4:+0.000;-0.000} m",
                    kv.Key, restAnkle[kv.Key], sorted.First(), median, sorted.Last()));
                Assert.That(Mathf.Abs(median), Is.LessThan(FootFloorTolerance), $"{kv.Key}: feet float or sink");
            }
            Assert.That(applied, Is.EqualTo(recording.Frames.Count));
            Assert.That(stats.Count, Is.EqualTo(recording.Frames.Count * 9 * StageLayout.Avatars.Length));
            Assert.That(stats.Max, Is.LessThan(MaxAngleTolerance), stats.Report());
            Assert.That(stats.Mean, Is.LessThan(MeanAngleTolerance), stats.Report());

            // 손 위치를 켠 무대 기본값으로 한 번 더: 원본 손이 얼굴 옆인데 아바타 손이 얼굴을 가린 프레임만 팔이 바뀐다.
            // 그 프레임의 차이는 의도라 최대는 보지 않고 평균만 본다(차이는 ARCHITECTURE.md "리타기팅"의 "오차").
            // 첫 프레임은 클린업이 앞 재생의 마지막 자세에서 섞어 오므로(다리까지 40° 다르다) 세지 않는다.
            retargeter.PlaceHands = true;
            var placed = new AngleStats();
            var first = true;
            foreach (var (sequence, packet) in recording.Frames)
            {
                yield return PlayModeTestSupport.SendAndWaitApplied(sender, source, retargeter, recording, sequence, packet, ReceiveTimeout);
                yield return null;
                if (first)
                {
                    first = false;
                    continue;
                }
                foreach (var avatar in bootstrap.Rig.Avatars)
                {
                    var humanoid = avatar.Instance.Humanoid;
                    foreach (var segment in directions[sequence])
                        placed.Add(avatar.Spec.Name, sequence, segment,
                            SegmentDirection(avatar.Instance.transform, humanoid.GetBoneTransform, segment));
                }
            }
            Debug.Log("[RetargetTest] stage avatars vs BVH original, hands placed\n" + placed.Report());
            Assert.That(placed.Mean, Is.LessThan(MeanAngleTolerance), placed.Report());
        }

        // 불변식 5: 입력이 끊기면(Stalled) 예외 없이 마지막 자세를 유지한다. 클린업을 켜든 끄든 같다.
        [UnityTest]
        public IEnumerator Retarget_InputStalls_HoldsLastPoseWithoutException()
        {
            var recording = PlayModeTestSupport.Recording.Load(PlayModeTestSupport.RetargetRecordingPath);
            var source = NewSource();
            var retargeter = NewRetargeter();
            retargeter.Source = source;
            var target = new NormalizedHumanoidRig(NewObject("Target").transform, "TargetRig");
            _disposables.Add(target);
            Assert.That(retargeter.AddTarget(target.Avatar, target.Root), Is.True);

            using var sender = new UdpClient(AddressFamily.InterNetwork);
            foreach (var (sequence, packet) in recording.Frames.Skip(20).Take(5))
                yield return PlayModeTestSupport.SendAndWaitApplied(sender, source, retargeter, recording, sequence, packet, ReceiveTimeout);
            Assert.That(retargeter.LastRetargetTime - retargeter.LastFrame.ReceiveTime, Is.InRange(0.0, 1.0), "t2 - t1");

            var deadline = Time.realtimeSinceStartup + 2f;
            while (source.Status != MotionSourceStatus.Stalled && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Stalled));
            var held = Snapshot(target);
            for (var i = 0; i < 10; i++) yield return null;

            // 클린업(기본 켜짐)은 끊긴 동안 마지막 자세를 되풀이하는 메운 프레임을 낸다.
            Assert.That(retargeter.HasPose, Is.True);
            Assert.That(retargeter.LastFrame.IsFilled, Is.True, "cleanup should fill the dropout");
            Assert.That(retargeter.LastAppliedUnityFrame, Is.EqualTo(Time.frameCount));
            var now = Snapshot(target);
            for (var i = 0; i < held.Length; i++)
                Assert.That(Quaternion.Angle(held[i], now[i]), Is.LessThan(0.01f), $"bone {i} moved while stalled");

            // 클린업을 끄면 전과 같다: 새 프레임이 없으면 아무것도 입히지 않는다.
            retargeter.Cleanup.Enabled = false;
            var appliedCount = retargeter.AppliedFrameCount;
            var lastT2 = retargeter.LastRetargetTime;
            for (var i = 0; i < 10; i++) yield return null;
            Assert.That(retargeter.AppliedFrameCount, Is.EqualTo(appliedCount));
            Assert.That(retargeter.LastRetargetTime, Is.EqualTo(lastT2));
            now = Snapshot(target);
            for (var i = 0; i < held.Length; i++)
                Assert.That(Quaternion.Angle(held[i], now[i]), Is.LessThan(0.01f), $"bone {i} moved while stalled");
            Assert.That(Quaternion.Angle(held[(int)HumanBodyBones.LeftUpperArm], Quaternion.identity), Is.GreaterThan(5f),
                "target still in T-pose: the held pose was never applied");

            // 끊긴 소스를 버려도(Stopped) 같다.
            source.Dispose();
            Assert.That(source.Status, Is.EqualTo(MotionSourceStatus.Stopped));
            for (var i = 0; i < 3; i++) yield return null;
            now = Snapshot(target);
            for (var i = 0; i < held.Length; i++)
                Assert.That(Quaternion.Angle(held[i], now[i]), Is.LessThan(0.01f), $"bone {i} moved after stop");
        }

        // 나쁜 값(NaN 회전, 무한대 엉덩이 위치, 신뢰도 0)은 그 뼈의 이전 값을 유지하고 예외를 던지지 않는다.
        [UnityTest]
        public IEnumerator Retarget_BadValues_KeepPreviousBoneAndHipsWithoutException()
        {
            var retargeter = NewRetargeter();
            var rig = retargeter.SourceRig;
            var frame = new MotionFrame();
            var bend = Quaternion.Euler(0f, 0f, 40f);
            frame.SetBone(HumanBodyBones.Hips, Quaternion.identity, 1f);
            frame.SetBone(HumanBodyBones.LeftUpperArm, bend, 1f);
            frame.SetBone(HumanBodyBones.RightUpperArm, bend, 1f);
            frame.HipsPosition = new Vector3(0.1f, 0.9f, 0.2f);
            retargeter.Apply(frame);

            frame.SetBone(HumanBodyBones.LeftUpperArm, new Quaternion(float.NaN, 0f, 0f, 1f), 1f);
            frame.SetBone(HumanBodyBones.RightUpperArm, Quaternion.identity, 0f);
            frame.HipsPosition = new Vector3(float.PositiveInfinity, 0f, 0f);
            retargeter.Apply(frame);
            yield return null;

            Assert.That(Quaternion.Angle(rig.GetBone(HumanBodyBones.LeftUpperArm).localRotation, bend), Is.LessThan(0.01f));
            Assert.That(Quaternion.Angle(rig.GetBone(HumanBodyBones.RightUpperArm).localRotation, bend), Is.LessThan(0.01f));
            Assert.That(rig.GetBone(HumanBodyBones.Hips).localPosition, Is.EqualTo(new Vector3(0.1f, 0.9f, 0.2f)));
            Assert.That(retargeter.AppliedFrameCount, Is.EqualTo(2));
        }

        // 처리 순서(불변식 3): 무대 준비(-1000) < 리타기팅(Update) < UniVRM의 컨트롤 리그 적용(LateUpdate, 11000).
        [Test]
        public void Retarget_ExecutionOrder_IsFixedBetweenStageAndVrmRuntime()
        {
            int Order(Type t) => t.GetCustomAttribute<DefaultExecutionOrder>()?.order
                                 ?? throw new AssertionException($"{t.Name} has no DefaultExecutionOrder");
            Assert.That(Order(typeof(HumanoidRetargeter)), Is.EqualTo(HumanoidRetargeter.ExecutionOrder));
            Assert.That(Order(typeof(StageBootstrap)), Is.LessThan(HumanoidRetargeter.ExecutionOrder));
            Assert.That(Order(typeof(Vrm10Instance)), Is.GreaterThan(HumanoidRetargeter.ExecutionOrder));
        }

        // ---------- helpers ----------

        GameObject NewObject(string name)
        {
            var go = new GameObject(name);
            _objects.Add(go);
            return go;
        }

        HumanoidRetargeter NewRetargeter() => NewObject("Retargeter").AddComponent<HumanoidRetargeter>();

        BvhUdpMotionSource NewSource()
        {
            var source = new BvhUdpMotionSource(port: 0);
            _disposables.Add(source);
            Assert.That(source.Port, Is.GreaterThan(0));
            return source;
        }

        IEnumerator BuildStageOrIgnore(IMotionSource source, Action<StageBootstrap> done)
        {
            var host = NewObject("StageBootstrapTest");
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            bootstrap.MotionSource = source;
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            Assert.That(bootstrap.MotionSource, Is.SameAs(source));
            done(bootstrap);
        }

        // 아바타 루트 기준 두 발목 중 낮은 쪽의 높이.
        static float LowerAnkleHeight(Vrm10Instance instance)
        {
            var root = instance.transform;
            float Height(HumanBodyBones bone) =>
                root.InverseTransformPoint(instance.Humanoid.GetBoneTransform(bone).position).y * root.lossyScale.y;
            return Mathf.Min(Height(HumanBodyBones.LeftFoot), Height(HumanBodyBones.RightFoot));
        }

        static Quaternion[] Snapshot(NormalizedHumanoidRig rig)
        {
            var bones = NormalizedHumanoidRig.Bones.ToArray();
            var result = new Quaternion[(int)HumanBodyBones.LastBone];
            for (var i = 0; i < result.Length; i++) result[i] = Quaternion.identity;
            foreach (var b in bones) result[(int)b] = rig.GetBone(b).localRotation;
            return result;
        }
    }
}
