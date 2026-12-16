using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Input.Wire;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    /// <summary>
    /// 결함 비교(measurement.md "결함 비교", #78). 같은 녹화 구간에 같은 시드의 결함을 넣은 녹화
    /// (<c>Tools/make_fault_recordings.py</c>)를 클린업 설정만 바꿔 재생하고, 무대의 두 아바타에서
    /// 떨림, 원본과의 자세 오차, 결함에서 돌아올 때의 최대 튐을 잰다.
    /// <para>
    /// 재생은 실시간이 아니다. 30 fps 틱마다 그 시퀀스의 프레임이 있으면(끊긴 시퀀스는 없다) 가짜 입력에
    /// 넣고, 클린업을 그 틱의 시각(틱 × 1/30초)으로 부른 뒤 결과를 리타기터에 입히고, 한 프레임 기다려
    /// (UniVRM이 LateUpdate에서 실제 뼈로 옮긴 뒤) 뼈 방향을 읽는다. 그래서 부하와 상관없이 매번 같은 값이
    /// 나온다. 시간 지표(지연)는 이 재생으로 재지 않는다.
    /// </para>
    /// </summary>
    public sealed class CleanupComparisonTests
    {
        public const string OutputDir = "Logs/cleanup-compare";
        const double TickSeconds = 1.0 / 30.0;
        const int ReturnTicks = 15; // 결함에서 돌아온 뒤 0.5초(복귀 섞기 0.3초를 덮는다)

        // 리타기팅 방향 오차(RetargetTests, README "잰 것")와 같은 주요 뼈 9개.
        static readonly (HumanBodyBones From, HumanBodyBones To)[] Segments =
        {
            (HumanBodyBones.Hips, HumanBodyBones.Neck),
            (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm),
            (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand),
            (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm),
            (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand),
            (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg),
            (HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot),
            (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg),
            (HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot),
        };

        public readonly struct CleanupSetting
        {
            public readonly string Label;
            public readonly bool Enabled;
            public readonly bool Smoothing;
            public readonly OneEuroSettings Filter;

            public CleanupSetting(string label, bool enabled, bool smoothing, float minCutoff = OneEuroSettings.DefaultMinCutoff,
                float beta = OneEuroSettings.DefaultBeta)
            {
                Label = label;
                Enabled = enabled;
                Smoothing = smoothing;
                Filter = new OneEuroSettings { MinCutoff = minCutoff, Beta = beta, DerivativeCutoff = OneEuroSettings.DefaultDerivativeCutoff };
            }

            public void ApplyTo(MotionCleanup cleanup)
            {
                cleanup.Enabled = Enabled;
                cleanup.Smoothing = Smoothing;
                cleanup.SmoothingSettings = Filter;
            }
        }

        // 끔, 메우기만(가림 유지·끊김 메우기·복귀 섞기), 메우기+필터의 One Euro 파라미터 세 벌.
        // 기본값(1 Hz, 0.01)과, 멈춘 관절을 더 누르는 것(MinCutoff 0.5 Hz), 빠른 동작을 덜 늦추는 것(Beta 0.05).
        public static readonly CleanupSetting[] Settings =
        {
            new CleanupSetting("끔", false, false),
            new CleanupSetting("메우기만", true, false),
            new CleanupSetting("메우기+필터(기본 1 Hz, β 0.01)", true, true),
            new CleanupSetting("메우기+필터(0.5 Hz, β 0.01)", true, true, minCutoff: 0.5f),
            new CleanupSetting("메우기+필터(1 Hz, β 0.05)", true, true, beta: 0.05f),
        };

        public static readonly string[] FaultKinds = { "none", "dropout", "occlusion", "jitter", "mixed" };

        static readonly Dictionary<string, string> FaultNames = new Dictionary<string, string>
        {
            ["none"] = "없음", ["dropout"] = "끊김", ["occlusion"] = "가림", ["jitter"] = "떨림", ["mixed"] = "섞음",
        };

        readonly List<GameObject> _objects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
        }

        // ---------- 입력 ----------

        /// <summary>틱마다 테스트가 넣어 둔 프레임 하나를 한 번만 돌려주는 입력.</summary>
        sealed class SteppedSource : IMotionSource
        {
            readonly MotionFrame _pending = new MotionFrame();
            bool _hasPending;

            public string SourceId => "fault-recording";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public void Push(MotionFrame frame)
            {
                _pending.CopyFrom(frame);
                _hasPending = true;
            }

            public bool TryReadLatest(MotionFrame destination)
            {
                if (!_hasPending) return false;
                destination.CopyFrom(_pending);
                _hasPending = false;
                return true;
            }

            public void Dispose() { }
        }

        sealed class Manifest
        {
            public string Clip;
            public int Seed;
            public uint Start;
            public int Count;
            public string Dropout, Occlusion, Jitter, Label;
        }

        [Serializable]
        sealed class ManifestJson
        {
            public string clip;
            public int seed;
            public int start;
            public int count;
            public string dropout;
            public string occlusion;
            public string jitter;
            public string label;
        }

        [Serializable]
        sealed class FaultJson
        {
            public string type;
            public string kind;
            public int first_sequence;
            public int last_sequence;
        }

        static Manifest LoadManifest(string dir)
        {
            var path = Path.Combine(dir, "manifest.json");
            if (!File.Exists(path))
                Assert.Ignore($"no {path}: run `python3 Tools/compare_cleanup.py` (or Tools/make_fault_recordings.py)");
            var json = JsonUtility.FromJson<ManifestJson>(File.ReadAllText(path));
            return new Manifest
            {
                Clip = json.clip, Seed = json.seed, Start = (uint)json.start, Count = json.count,
                Dropout = json.dropout, Occlusion = json.occlusion, Jitter = json.jitter,
                Label = string.IsNullOrEmpty(json.label) ? "(라벨 없음)" : json.label,
            };
        }

        // 시퀀스 → 표준 프레임. 끊긴 시퀀스는 없다.
        static Dictionary<uint, MotionFrame> LoadFrames(string path)
        {
            var packets = PlayModeTestSupport.ReadRecordingPackets(path);
            Assert.That(JointStreamCodec.TryReadSkeleton(packets[0], out var skeleton), Is.True, path);
            var converter = new BvhJointStreamConverter();
            Assert.That(converter.SetSkeleton(skeleton), Is.True);
            var joint = new JointStreamFrame();
            var frames = new Dictionary<uint, MotionFrame>();
            foreach (var packet in packets.Skip(1))
            {
                Assert.That(JointStreamCodec.TryReadFrame(packet, joint), Is.True);
                var frame = new MotionFrame();
                converter.Convert(joint, frame);
                frames[joint.Sequence] = frame;
            }
            return frames;
        }

        // 끊김과 가림이 끝난 뒤 첫 시퀀스(결함 로그의 last_sequence + 1).
        static List<uint> LoadReturns(string path)
        {
            var returns = new List<uint>();
            foreach (var line in File.ReadAllLines(path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var fault = JsonUtility.FromJson<FaultJson>(line);
                if (fault.type == "fault" && (fault.kind == "dropout" || fault.kind == "occlusion"))
                    returns.Add((uint)(fault.last_sequence + 1));
            }
            return returns;
        }

        // ---------- 비교 ----------

        public sealed class RunResult
        {
            public string Fault, Setting;
            public int RealFrames, FilledFrames;
            public CleanupMetrics.Summary PoseError;
            public float Jitter;
            public float ReturnStep = float.NaN, ReferenceReturnStep = float.NaN;
        }

        [UnityTest, Explicit("Measurement: run `python3 Tools/compare_cleanup.py`"), Category("Measurement")]
        public IEnumerator CleanupComparison_SeededFaults_WritesTable()
        {
            var manifest = LoadManifest(OutputDir);
            var host = new GameObject("CleanupComparison");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            var source = new SteppedSource();
            bootstrap.MotionSource = source; // 기본 UDP 입력을 열지 않게
            bootstrap.LockFeet = false; // 클린업만 비교한다. 발 고정은 다리 뼈 방향을 바꾼다(보정 비교는 FootLockComparisonTests)
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            var retargeter = bootstrap.Retargeter;
            retargeter.Source = null; // 리타기터의 Update는 쉬고, 테스트가 틱마다 직접 입힌다
            var avatars = bootstrap.Rig.Avatars.ToArray();
            var series = avatars.Length * Segments.Length;

            Vector3[][] reference = null;
            var results = new List<RunResult>();
            foreach (var kind in FaultKinds)
            {
                var frames = LoadFrames(Path.Combine(OutputDir, kind + ".bytes"));
                var returns = LoadReturns(Path.Combine(OutputDir, kind + ".faults.jsonl"));
                var returnTicks = new List<int>();
                foreach (var r in returns)
                    for (var t = 0; t < ReturnTicks; t++)
                    {
                        var tick = (int)(r - manifest.Start) + t;
                        if (tick > 0 && tick < manifest.Count) returnTicks.Add(tick);
                    }

                foreach (var setting in Settings)
                {
                    var cleanup = new MotionCleanup();
                    setting.ApplyTo(cleanup);
                    var output = new MotionFrame();
                    var directions = new Vector3[manifest.Count][];
                    var result = new RunResult { Fault = FaultNames[kind], Setting = setting.Label };
                    for (var tick = 0; tick < manifest.Count; tick++)
                    {
                        var now = tick * TickSeconds;
                        if (frames.TryGetValue(manifest.Start + (uint)tick, out var frame))
                        {
                            frame.ReceiveTime = now;
                            source.Push(frame);
                        }
                        if (cleanup.TryRead(source, now, output))
                        {
                            retargeter.Apply(output);
                            // 받은 프레임으로 읽는 지표는 메운 프레임을 빼고 센다(#78 댓글).
                            if (output.IsFilled) result.FilledFrames++;
                            else result.RealFrames++;
                        }
                        Assert.That(retargeter.HasPose, Is.True, $"{kind} {setting.Label}: no pose at tick {tick}");
                        yield return null; // UniVRM이 LateUpdate에서 컨트롤 리그를 실제 뼈로 옮긴 뒤
                        directions[tick] = ReadDirections(avatars, series);
                    }

                    if (reference == null)
                    {
                        Assert.That(kind, Is.EqualTo("none"));
                        Assert.That(setting.Enabled, Is.False, "the first run is the reference: no fault, cleanup off");
                        reference = directions;
                    }
                    result.PoseError = CleanupMetrics.PoseError(directions, reference);
                    result.Jitter = CleanupMetrics.JitterRms(directions, TickSeconds);
                    if (returnTicks.Count > 0)
                    {
                        result.ReturnStep = CleanupMetrics.MaxStep(directions, returnTicks);
                        result.ReferenceReturnStep = CleanupMetrics.MaxStep(reference, returnTicks);
                    }
                    Assert.That(result.RealFrames, Is.EqualTo(frames.Count), $"{kind} {setting.Label}: real frames");
                    if (!setting.Enabled) Assert.That(result.FilledFrames, Is.Zero);
                    results.Add(result);
                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "[CleanupComparison] {0} / {1}: pose error mean {2:0.00}° max {3:0.00}°, jitter {4:0.0}°/s², return step {5:0.00}°, real {6}, filled {7}",
                        result.Fault, result.Setting, result.PoseError.Mean, result.PoseError.Max, result.Jitter,
                        result.ReturnStep, result.RealFrames, result.FilledFrames));
                }
            }

            Assert.That(results[0].PoseError.Max, Is.Zero, "reference against itself");
            var dropoutOn = results.First(r => r.Fault == FaultNames["dropout"] && r.Setting == Settings[1].Label);
            Assert.That(dropoutOn.FilledFrames, Is.GreaterThan(0), "dropout with cleanup on fills frames");

            Directory.CreateDirectory(OutputDir);
            File.WriteAllText(Path.Combine(OutputDir, "results.md"), Markdown(manifest, avatars.Select(a => a.Spec.FileName), results));
            File.WriteAllText(Path.Combine(OutputDir, "results.csv"), Csv(results));
            Debug.Log("[CleanupComparison] wrote " + Path.Combine(OutputDir, "results.md"));
        }

        static Vector3[] ReadDirections(IReadOnlyList<StageAvatar> avatars, int series)
        {
            var result = new Vector3[series];
            var i = 0;
            foreach (var avatar in avatars)
            {
                var root = avatar.Instance.transform;
                var humanoid = avatar.Instance.Humanoid;
                foreach (var (from, to) in Segments)
                {
                    var a = humanoid.GetBoneTransform(from);
                    var b = humanoid.GetBoneTransform(to);
                    result[i++] = root.InverseTransformDirection(b.position - a.position).normalized;
                }
            }
            return result;
        }

        // ---------- 표 ----------

        static string F(float v, string format) =>
            float.IsNaN(v) ? "—" : v.ToString(format, CultureInfo.InvariantCulture);

        static string Markdown(Manifest manifest, IEnumerable<string> avatarFiles, IReadOnlyList<RunResult> results)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"실행 라벨: {manifest.Label}");
            sb.AppendLine();
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "조건: 클립 `{0}`, 송신기 출력 시퀀스 {1}~{2}({3}틱, 30 fps), 시드 {4}, 끊김 `{5}`, 가림 `{6}`, 떨림 `{7}`. " +
                "아바타 {8}의 주요 뼈 9개, 발 고정 끔. 프레임마다 자세를 확정한 뒤 잰 재생(실시간 아님)이라 지연은 이 표에 없다.",
                manifest.Clip, manifest.Start, manifest.Start + (uint)manifest.Count - 1, manifest.Count, manifest.Seed,
                manifest.Dropout, manifest.Occlusion, manifest.Jitter, string.Join(", ", avatarFiles)));
            sb.AppendLine();
            sb.AppendLine("| 결함 | 클린업 | 자세 오차 평균 (°) | 자세 오차 p95 (°) | 자세 오차 최대 (°) | 떨림 RMS (°/s²) | 복귀 최대 튐 (°/프레임, 원본) | 실제 / 메운 프레임 |");
            sb.AppendLine("| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |");
            foreach (var r in results)
            {
                var ret = float.IsNaN(r.ReturnStep) ? "—" : $"{F(r.ReturnStep, "0.0")} ({F(r.ReferenceReturnStep, "0.0")})";
                sb.AppendLine($"| {r.Fault} | {r.Setting} | {F(r.PoseError.Mean, "0.00")} | {F(r.PoseError.P95, "0.00")} | {F(r.PoseError.Max, "0.0")} | {F(r.Jitter, "0")} | {ret} | {r.RealFrames} / {r.FilledFrames} |");
            }
            return sb.ToString();
        }

        static string Csv(IEnumerable<RunResult> results)
        {
            var sb = new StringBuilder();
            sb.AppendLine("fault,setting,pose_error_mean_deg,pose_error_p95_deg,pose_error_max_deg,jitter_rms_deg_per_s2,return_step_max_deg,reference_return_step_max_deg,real_frames,filled_frames");
            foreach (var r in results)
                sb.AppendLine(string.Join(",", r.Fault, "\"" + r.Setting + "\"",
                    F(r.PoseError.Mean, "0.0000"), F(r.PoseError.P95, "0.0000"), F(r.PoseError.Max, "0.0000"),
                    F(r.Jitter, "0.00"), F(r.ReturnStep, "0.0000"), F(r.ReferenceReturnStep, "0.0000"),
                    r.RealFrames.ToString(CultureInfo.InvariantCulture), r.FilledFrames.ToString(CultureInfo.InvariantCulture)));
            return sb.ToString();
        }

        // ---------- 지표 자체의 검사(아바타 없이) ----------

        [Test]
        public void Metrics_PoseError_IsAngleToReference()
        {
            var reference = new[] { new[] { Vector3.up }, new[] { Vector3.up } };
            var run = new[] { new[] { Vector3.up }, new[] { Quaternion.AngleAxis(10f, Vector3.right) * Vector3.up } };
            var summary = CleanupMetrics.PoseError(run, reference);
            Assert.That(summary.Mean, Is.EqualTo(5f).Within(1e-3f));
            Assert.That(summary.Max, Is.EqualTo(10f).Within(1e-3f));
            Assert.That(summary.P95, Is.EqualTo(10f).Within(1e-3f));
        }

        [Test]
        public void Metrics_Jitter_IsZeroForSteadyRotation_AndCountsReversals()
        {
            const double dt = 1.0 / 30.0;
            Vector3[][] Sweep(Func<int, float> angle) =>
                Enumerable.Range(0, 10).Select(k => new[] { Quaternion.AngleAxis(angle(k), Vector3.forward) * Vector3.up }).ToArray();

            // 일정한 속도로 도는 뼈는 각속도가 바뀌지 않는다.
            Assert.That(CleanupMetrics.JitterRms(Sweep(k => 3f * k), dt), Is.EqualTo(0f).Within(1e-2f));
            // 프레임마다 +1°, -1°로 흔들리면 각속도가 매 프레임 2°/프레임씩 바뀐다: 2 / dt² °/s².
            var shaking = CleanupMetrics.JitterRms(Sweep(k => k % 2 == 0 ? 0f : 1f), dt);
            Assert.That(shaking, Is.EqualTo(2f * 30f * 30f).Within(5f));
        }

        [Test]
        public void Metrics_MaxStep_LooksOnlyAtGivenTicks()
        {
            var run = new[]
            {
                new[] { Vector3.up },
                new[] { Quaternion.AngleAxis(20f, Vector3.right) * Vector3.up }, // tick 1: 20° 튐
                new[] { Quaternion.AngleAxis(25f, Vector3.right) * Vector3.up }, // tick 2: 5°
            };
            Assert.That(CleanupMetrics.MaxStep(run, new[] { 2 }), Is.EqualTo(5f).Within(1e-3f));
            Assert.That(CleanupMetrics.MaxStep(run, new[] { 1, 2 }), Is.EqualTo(20f).Within(1e-3f));
        }
    }

    /// <summary>
    /// 결함 비교의 지표(measurement.md "결함 비교"). 입력은 틱마다 뼈 방향(단위 벡터)의 배열이다.
    /// 배열의 같은 칸은 같은 아바타의 같은 뼈다.
    /// </summary>
    public static class CleanupMetrics
    {
        public readonly struct Summary
        {
            public readonly float Mean, P95, Max;

            public Summary(float mean, float p95, float max)
            {
                Mean = mean;
                P95 = p95;
                Max = max;
            }
        }

        /// <summary>틱과 뼈마다 원본(<paramref name="reference"/>)과의 방향 차이(도)의 평균, 95번째 백분위, 최대.</summary>
        public static Summary PoseError(IReadOnlyList<Vector3[]> run, IReadOnlyList<Vector3[]> reference)
        {
            if (run.Count != reference.Count) throw new ArgumentException("tick counts differ");
            var angles = new List<float>();
            for (var t = 0; t < run.Count; t++)
                for (var s = 0; s < run[t].Length; s++)
                    angles.Add(Vector3.Angle(run[t][s], reference[t][s]));
            angles.Sort();
            var p95 = angles[Mathf.Clamp(Mathf.CeilToInt(0.95f * angles.Count) - 1, 0, angles.Count - 1)];
            return new Summary((float)angles.Average(a => (double)a), p95, angles[angles.Count - 1]);
        }

        /// <summary>
        /// 떨림: 뼈 방향의 각속도 벡터(이웃 틱 사이의 최소 회전, 축 × 각 / dt)가 틱마다 바뀐 크기의 RMS(°/s²).
        /// 같은 방향으로 고르게 도는 뼈는 0이고, 프레임마다 방향을 바꾸는 흔들림이 크게 잡힌다.
        /// </summary>
        public static float JitterRms(IReadOnlyList<Vector3[]> run, double dt)
        {
            double sum = 0;
            long n = 0;
            for (var t = 2; t < run.Count; t++)
                for (var s = 0; s < run[t].Length; s++)
                {
                    var w1 = AngularVelocity(run[t - 2][s], run[t - 1][s], dt);
                    var w2 = AngularVelocity(run[t - 1][s], run[t][s], dt);
                    var change = (w2 - w1).magnitude / dt;
                    sum += change * change;
                    n++;
                }
            return n == 0 ? 0f : (float)Math.Sqrt(sum / n);
        }

        /// <summary>주어진 틱마다 직전 틱에서 뼈 방향이 바뀐 각(도)의 최대. 틱 0은 건너뛴다.</summary>
        public static float MaxStep(IReadOnlyList<Vector3[]> run, IEnumerable<int> ticks)
        {
            var max = 0f;
            foreach (var t in ticks)
            {
                if (t <= 0 || t >= run.Count) continue;
                for (var s = 0; s < run[t].Length; s++)
                    max = Mathf.Max(max, Vector3.Angle(run[t - 1][s], run[t][s]));
            }
            return max;
        }

        // a에서 b로 가는 최소 회전의 회전 벡터(도) / dt.
        static Vector3 AngularVelocity(Vector3 a, Vector3 b, double dt)
        {
            var axis = Vector3.Cross(a, b);
            var sin = axis.magnitude;
            if (sin < 1e-7f) return Vector3.zero;
            var angle = Vector3.Angle(a, b);
            return axis / sin * (float)(angle / dt);
        }
    }
}
