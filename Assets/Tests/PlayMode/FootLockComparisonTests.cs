using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;
using VirtualLive.Cleanup;
using VirtualLive.Input;
using VirtualLive.Retarget;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    /// <summary>
    /// 발 고정 전후 비교(measurement.md "보정 비교", #86). 같은 녹화(<c>Tools/make_fault_recordings.py</c>)를
    /// 발 고정을 끄고 한 번, 켜고 한 번 재생하고, 두 아바타의 발목을 틱마다 읽어 발이 땅에 닿은 구간의
    /// 미끄러짐과 바닥 관통·뜸, 틱 사이 발목의 최대 이동을 잰다. 결함 없음과 섞음(끊김·가림·떨림) 두 녹화를 돈다.
    /// <para>
    /// 재생은 클린업 비교(<see cref="CleanupComparisonTests"/>)와 같다. 30 fps 틱마다 그 시퀀스의 프레임을 넣고
    /// 클린업(기본 설정)을 그 틱의 시각으로 불러 입힌 뒤 한 프레임 기다린다. <c>Time.captureFramerate</c>를 30으로
    /// 둬서 보정의 deltaTime도 1/30초다. 그래서 부하와 상관없이 같은 값이 나온다.
    /// </para>
    /// </summary>
    public sealed class FootLockComparisonTests
    {
        public const string OutputDir = "Logs/foot-lock";
        const double TickSeconds = 1.0 / 30.0;
        const int ReturnTicks = 15;
        const int BoundaryTicks = 60; // 바퀴 경계 뒤 섞기(#75, 약 1초)를 덮는 2초
        const uint ClipFrames = 1901; // 짧은 클립의 프레임 수. 송신기의 바퀴 경계는 이 배수다
        const int MinContactTicks = 3;


        // 렌더 구간(결함 없음 녹화의 틱 640~759, 시퀀스 4340~4459). 고정 끔일 때 땅에 닿은 발이 가장 많이 미끄러지는 4초다.
        public const int RenderFirstTick = 640;
        public const int RenderTickCount = 120;
        // 발이 보이는 낮은 정면 카메라. 이 구간의 발목은 세계 x −1.4~0.9 m, z −1.1~−0.6 m에 있다.
        static readonly Vector3 FootCameraPosition = new Vector3(-0.3f, 0.35f, 2.2f);
        static readonly Vector3 FootCameraLookAt = new Vector3(-0.3f, 0.32f, -0.8f);
        const float FootCameraFov = 32f;

        static readonly string[] Kinds = { "none", "mixed" };
        static readonly Dictionary<string, string> KindNames = new Dictionary<string, string> { ["none"] = "없음", ["mixed"] = "섞음" };

        readonly List<GameObject> _objects = new List<GameObject>();
        int _captureFramerate;

        [SetUp]
        public void SetUp() => _captureFramerate = Time.captureFramerate;

        [TearDown]
        public void TearDown()
        {
            Time.captureFramerate = _captureFramerate;
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
        }

        [Serializable]
        sealed class ManifestJson
        {
            public string clip;
            public int seed;
            public int start;
            public int count;
            public string dropout, occlusion, jitter, label;
        }

        [Serializable]
        sealed class FaultJson
        {
            public string type, kind;
            public int first_sequence, last_sequence;
        }

        static ManifestJson LoadManifest()
        {
            var path = Path.Combine(OutputDir, "manifest.json");
            if (!File.Exists(path))
                Assert.Ignore($"no {path}: run `python3 Tools/make_fault_recordings.py --seed 12 --start 3700 --count 800 " +
                              $"--kinds none mixed --out-dir {OutputDir} --label <라벨>`");
            var m = JsonUtility.FromJson<ManifestJson>(File.ReadAllText(path));
            Assert.That(m.clip, Is.EqualTo("dataset-1_dance-short_normal_001.bvh"), "the loop boundary is computed for the short clip");
            return m;
        }

        // 결함에서 돌아오는 틱(끊김·가림이 끝난 뒤 0.5초)과, includeBoundary면 바퀴 경계 뒤 2초.
        static HashSet<int> EventTicks(string kind, ManifestJson m, bool includeBoundary)
        {
            var ticks = new HashSet<int>();
            var path = Path.Combine(OutputDir, kind + ".faults.jsonl");
            if (File.Exists(path))
                foreach (var line in File.ReadAllLines(path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var f = JsonUtility.FromJson<FaultJson>(line);
                    if (f.type != "fault" || (f.kind != "dropout" && f.kind != "occlusion")) continue;
                    for (var t = 0; t < ReturnTicks; t++) ticks.Add(f.last_sequence + 1 - m.start + t);
                }
            if (includeBoundary)
                for (var b = (m.start / ClipFrames + 1) * ClipFrames; b < m.start + m.count; b += ClipFrames)
                    for (var t = 0; t < BoundaryTicks; t++)
                        ticks.Add((int)(b - m.start) + t);
            ticks.RemoveWhere(t => t <= 0 || t >= m.count);
            return ticks;
        }

        // ---------- 재생 ----------

        /// <summary>한 번의 재생에서 틱마다 읽은 값. 칸은 [아바타 × 2 + 발(왼 0, 오른 1)].</summary>
        public sealed class Run
        {
            public string Kind;
            public bool Locked;
            public Vector3[][] Ankles; // 루트 공간, 미터
            public bool[][] Planted;
            public float[][] Weight;
            public float[][] HipsDrop;
            public bool[] Filled;
            public bool[][] SourcePlanted; // [틱][발(왼 0, 오른 1)]: 원본 판정(#206)
            public float[][] SourceHeight, SourceSpeed; // 원본 다리 길이 단위
        }

        IEnumerator Play(StageBootstrap bootstrap, PlayModeTestSupport.SteppedSource source, Dictionary<uint, MotionFrame> frames, ManifestJson m,
            string kind, bool locked, Run run, Action<int> afterTick = null)
        {
            var avatars = bootstrap.Rig.Avatars;
            var cleanup = new MotionCleanup(); // 기본 설정(메우기, 필터 기본값)
            var output = new MotionFrame();
            bootstrap.LockFeet = locked;
            bootstrap.FootLock.ResetState();
            run.Kind = kind;
            run.Locked = locked;
            run.Ankles = new Vector3[m.count][];
            run.Planted = new bool[m.count][];
            run.Weight = new float[m.count][];
            run.HipsDrop = new float[m.count][];
            run.Filled = new bool[m.count];
            run.SourcePlanted = new bool[m.count][];
            run.SourceHeight = new float[m.count][];
            run.SourceSpeed = new float[m.count][];
            var contact = bootstrap.Retargeter.FootContact;
            contact.ResetState();
            contact.ResetFloor(); // 재생마다 같은 바닥에서 시작한다
            for (var tick = 0; tick < m.count; tick++)
            {
                var now = tick * TickSeconds;
                if (frames.TryGetValue((uint)(m.start + tick), out var frame))
                {
                    frame.ReceiveTime = now;
                    source.Push(frame);
                }
                if (cleanup.TryRead(source, now, output))
                {
                    bootstrap.Retargeter.Apply(output);
                    run.Filled[tick] = output.IsFilled;
                }
                yield return null; // UniVRM이 실제 뼈를 쓰고 발 고정이 고친 뒤
                run.Ankles[tick] = new Vector3[avatars.Count * 2];
                run.Planted[tick] = new bool[avatars.Count * 2];
                run.Weight[tick] = new float[avatars.Count * 2];
                run.HipsDrop[tick] = new float[avatars.Count];
                run.SourcePlanted[tick] = new[] { contact.IsPlanted(true), contact.IsPlanted(false) };
                run.SourceHeight[tick] = new[] { contact.Height(true), contact.Height(false) };
                run.SourceSpeed[tick] = new[] { contact.Speed(true), contact.Speed(false) };
                for (var a = 0; a < avatars.Count; a++)
                {
                    var root = avatars[a].Instance.transform;
                    var humanoid = avatars[a].Instance.Humanoid;
                    run.Ankles[tick][a * 2] = root.InverseTransformPoint(humanoid.GetBoneTransform(HumanBodyBones.LeftFoot).position);
                    run.Ankles[tick][a * 2 + 1] = root.InverseTransformPoint(humanoid.GetBoneTransform(HumanBodyBones.RightFoot).position);
                    if (bootstrap.FootLock.TryGetLock(avatars[a], out var footLock))
                    {
                        run.Planted[tick][a * 2] = footLock.Left.Planted;
                        run.Planted[tick][a * 2 + 1] = footLock.Right.Planted;
                        run.Weight[tick][a * 2] = footLock.Left.Weight;
                        run.Weight[tick][a * 2 + 1] = footLock.Right.Weight;
                        run.HipsDrop[tick][a] = footLock.HipsDrop;
                    }
                }
                afterTick?.Invoke(tick);
            }
        }

        IEnumerator BuildStage(Action<StageBootstrap, PlayModeTestSupport.SteppedSource> done)
        {
            Time.captureFramerate = 30;
            var host = new GameObject("FootLockComparison");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            var source = new PlayModeTestSupport.SteppedSource("foot-lock-recording");
            bootstrap.MotionSource = source; // 기본 UDP 입력을 열지 않게
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            bootstrap.Retargeter.Source = null; // 테스트가 틱마다 직접 입힌다
            done(bootstrap, source);
        }

        // ---------- 비교 ----------

        [UnityTest, Explicit("Measurement: see measurement.md \"보정 비교\""), Category("Measurement")]
        public IEnumerator FootLockComparison_SameRecording_WritesTable()
        {
            var m = LoadManifest();
            StageBootstrap bootstrap = null;
            PlayModeTestSupport.SteppedSource source = null;
            yield return BuildStage((b, s) => { bootstrap = b; source = s; });
            var avatars = bootstrap.Rig.Avatars;
            var rest = new float[avatars.Count * 2];
            var names = new string[avatars.Count * 2];

            var runs = new List<Run>();
            foreach (var kind in Kinds)
            {
                var frames = PlayModeTestSupport.LoadRecordingFrames(Path.Combine(OutputDir, kind + ".bytes"));
                foreach (var locked in new[] { false, true })
                {
                    var run = new Run();
                    yield return Play(bootstrap, source, frames, m, kind, locked, run);
                    runs.Add(run);
                    WriteTicks(run, avatars);
                }
            }
            for (var a = 0; a < avatars.Count; a++)
            {
                Assert.That(bootstrap.FootLock.TryGetLock(avatars[a], out var footLock), Is.True);
                rest[a * 2] = footLock.Left.RestAnkleHeight;
                rest[a * 2 + 1] = footLock.Right.RestAnkleHeight;
                names[a * 2] = avatars[a].Spec.Name + " 왼발";
                names[a * 2 + 1] = avatars[a].Spec.Name + " 오른발";
            }

            // 땅에 닿은 틱은 같은 입력을 고정 끔으로 재생한 값에서 정한다. 메운 틱과 결함에서 돌아오는 틱은 뺀다:
            // 그동안 발이 움직이는 것은 입력이 따라잡는 것이지 미끄러짐이 아니다.
            var contacts = new Dictionary<string, FootLockMetrics.Contact>();
            foreach (var kind in Kinds)
            {
                var off = runs.First(r => r.Kind == kind && !r.Locked);
                var excluded = EventTicks(kind, m, includeBoundary: false);
                foreach (var t in Enumerable.Range(0, m.count).Where(t => off.Filled[t])) excluded.Add(t);
                contacts[kind] = FootLockMetrics.SourceContactSegments(off.SourcePlanted, avatars.Count, MinContactTicks, excluded);
            }
            var rows = new List<FootLockMetrics.Row>();
            var maxDrop = bootstrap.FootLockSettings.MaxHipsDrop;
            // 바퀴 경계의 엉덩이 점프 틱은 튐에서 뺀다. 무대가 그 틱에 카메라를 컷한다(#205).
            var jumps = new HashSet<int>();
            for (var b = (m.start / ClipFrames + 1) * ClipFrames; b < m.start + m.count; b += ClipFrames) jumps.Add((int)(b - m.start));
            foreach (var run in runs)
            {
                var contact = contacts[run.Kind];
                var events = EventTicks(run.Kind, m, includeBoundary: true);
                foreach (var t in Enumerable.Range(0, m.count).Where(t => run.Filled[t])) events.Add(t);
                for (var a = 0; a < avatars.Count; a++)
                {
                    var row = FootLockMetrics.Measure(run.Ankles, contact, rest, a, (float)TickSeconds, events, skipSteps: jumps);
                    row.Avatar = avatars[a].Spec.Name;
                    row.Fault = KindNames[run.Kind];
                    row.Locked = run.Locked;
                    row.MaxHipsDrop = run.HipsDrop.Max(d => d[a]);
                    row.PlantedShare = run.Planted.Average(p => (p[a * 2] ? 0.5f : 0f) + (p[a * 2 + 1] ? 0.5f : 0f));
                    row.LockedMax = LockedMax(run, rest, a);
                    row.HipsCapShare = run.HipsDrop.Average(d => d[a] >= maxDrop - 1e-4f ? 1f : 0f);
                    row.FilledTicks = run.Filled.Count(f => f);
                    row.EventTicks = events.Count;
                    rows.Add(row);
                    Debug.Log("[FootLockComparison] " + row);
                }
            }

            var sourceShares = runs.Where(r => r.Locked).ToDictionary(r => r.Kind,
                r => r.SourcePlanted.Average(p => (p[0] ? 0.5f : 0f) + (p[1] ? 0.5f : 0f)));
            File.WriteAllText(Path.Combine(OutputDir, "results.md"), Markdown(m, avatars, contacts, rows, sourceShares));
            File.WriteAllText(Path.Combine(OutputDir, "results.csv"), Csv(rows));
            Debug.Log("[FootLockComparison] wrote " + Path.Combine(OutputDir, "results.md"));

            // 켜면 미끄러짐과 뜸이 줄고, 결함·경계에서 끈 것보다 크게 튀지 않는다.
            foreach (var on in rows.Where(r => r.Locked))
            {
                var off = rows.First(r => !r.Locked && r.Avatar == on.Avatar && r.Fault == on.Fault);
                Assert.That(on.SlideSpeed, Is.LessThan(off.SlideSpeed * (on.Fault == KindNames["none"] ? 0.5f : 1f)), $"{on.Avatar} {on.Fault}: slide");
                Assert.That(Mathf.Abs(on.HeightMedian), Is.LessThan(Mathf.Abs(off.HeightMedian)), $"{on.Avatar} {on.Fault}: height");
                Assert.That(on.EventMaxStep, Is.LessThan(off.EventMaxStep + 0.02f), $"{on.Avatar} {on.Fault}: step at faults and boundary");
                Assert.That(on.MaxStep, Is.LessThan(off.MaxStep + 0.02f), $"{on.Avatar} {on.Fault}: step");
            }
        }

        // 고정이 다 들어간(가중치 1) 틱에서 발목 높이 − 기준 높이의 최대. 메운 틱은 뺀다.
        static float LockedMax(Run run, float[] rest, int avatar)
        {
            var max = float.NaN;
            for (var t = 0; t < run.Ankles.Length; t++)
            {
                if (run.Filled[t]) continue;
                for (var f = avatar * 2; f < avatar * 2 + 2; f++)
                {
                    if (!run.Planted[t][f] || run.Weight[t][f] < 1f) continue;
                    var h = run.Ankles[t][f].y - rest[f];
                    if (float.IsNaN(max) || h > max) max = h;
                }
            }
            return max;
        }

        // Evidence: 결함 없음 녹화의 같은 틱을 끔/켬으로 발이 보이는 낮은 카메라에서 그린다.
        [UnityTest, Explicit("Evidence capture"), Category("Evidence")]
        public IEnumerator Evidence_FootLock_RendersOffAndOnFrames()
        {
            var m = LoadManifest();
            StageBootstrap bootstrap = null;
            PlayModeTestSupport.SteppedSource source = null;
            yield return BuildStage((b, s) => { bootstrap = b; source = s; });
            var camera = FootCamera();
            yield return PlayModeTestSupport.WaitForShaders(() => PlayModeTestSupport.RenderScratch(camera));
            var frames = PlayModeTestSupport.LoadRecordingFrames(Path.Combine(OutputDir, "none.bytes"));
            foreach (var locked in new[] { false, true })
            {
                var dir = PlayModeTestSupport.FreshFrameDir(Path.Combine(OutputDir, locked ? "frames-on" : "frames-off"));
                var run = new Run();
                yield return Play(bootstrap, source, frames, m, "none", locked, run, tick =>
                {
                    if (tick < RenderFirstTick || tick >= RenderFirstTick + RenderTickCount) return;
                    PlayModeTestSupport.SaveFramePng(camera, dir, tick - RenderFirstTick, 960, 540);
                });
            }
            Debug.Log($"[FootLockComparison] evidence: ticks {RenderFirstTick}..{RenderFirstTick + RenderTickCount - 1} in {OutputDir}/frames-off, frames-on");
        }

        Camera FootCamera()
        {
            var go = new GameObject("FootCamera");
            _objects.Add(go);
            go.transform.position = FootCameraPosition;
            go.transform.LookAt(FootCameraLookAt);
            var camera = go.AddComponent<Camera>();
            camera.fieldOfView = FootCameraFov;
            camera.nearClipPlane = 0.05f;
            camera.enabled = false; // 테스트가 직접 그린다
            camera.GetUniversalAdditionalCameraData().renderPostProcessing = true;
            return camera;
        }

        // ---------- 기록 ----------

        static void WriteTicks(Run run, IReadOnlyList<StageAvatar> avatars)
        {
            var sb = new StringBuilder();
            sb.Append("tick,filled,src_l_planted,src_l_height,src_l_speed,src_r_planted,src_r_height,src_r_speed");
            foreach (var a in avatars)
            {
                foreach (var f in new[] { "l", "r" })
                    sb.Append($",{a.Spec.Name}_{f}_x,{a.Spec.Name}_{f}_y,{a.Spec.Name}_{f}_z,{a.Spec.Name}_{f}_planted");
                sb.Append($",{a.Spec.Name}_hips_drop");
            }
            sb.AppendLine();
            for (var t = 0; t < run.Ankles.Length; t++)
            {
                sb.Append(t.ToString(CultureInfo.InvariantCulture)).Append(',').Append(run.Filled[t] ? 1 : 0);
                for (var f = 0; f < 2; f++)
                    sb.Append(string.Format(CultureInfo.InvariantCulture, ",{0},{1:0.00000},{2:0.00000}", run.SourcePlanted[t][f] ? 1 : 0,
                        run.SourceHeight[t][f], run.SourceSpeed[t][f]));
                for (var a = 0; a < avatars.Count; a++)
                {
                    for (var f = 0; f < 2; f++)
                    {
                        var p = run.Ankles[t][a * 2 + f];
                        sb.Append(string.Format(CultureInfo.InvariantCulture, ",{0:0.00000},{1:0.00000},{2:0.00000},{3}", p.x, p.y, p.z,
                            run.Planted[t][a * 2 + f] ? 1 : 0));
                    }
                    sb.Append(string.Format(CultureInfo.InvariantCulture, ",{0:0.00000}", run.HipsDrop[t][a]));
                }
                sb.AppendLine();
            }
            File.WriteAllText(Path.Combine(OutputDir, $"ticks-{run.Kind}-{(run.Locked ? "on" : "off")}.csv"), sb.ToString());
        }

        static string Cm(float meters, string format = "0.0") =>
            float.IsNaN(meters) ? "—" : (meters * 100f).ToString(format, CultureInfo.InvariantCulture);

        static string Markdown(ManifestJson m, IReadOnlyList<StageAvatar> avatars, Dictionary<string, FootLockMetrics.Contact> contacts,
            IReadOnlyList<FootLockMetrics.Row> rows, Dictionary<string, float> sourceShares)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"실행 라벨: {(string.IsNullOrEmpty(m.label) ? "(라벨 없음)" : m.label)}");
            sb.AppendLine();
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "조건: 클립 `{0}`, 송신기 출력 시퀀스 {1}~{2}({3}틱, 30 fps, 바퀴 경계 포함), 시드 {4}, 섞음 = 끊김 `{5}` + 가림 `{6}` + 떨림 `{7}`. " +
                "아바타 {8}. 클린업 기본 설정. 프레임마다 자세를 확정한 뒤 잰 재생(실시간 아님).",
                m.clip, m.start, m.start + m.count - 1, m.count, m.seed, m.dropout, m.occlusion, m.jitter,
                string.Join(", ", avatars.Select(a => a.Spec.FileName))));
            sb.AppendLine();
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "땅에 닿은 틱: 같은 입력을 고정 끔으로 재생했을 때 원본 판정(`SourceFootContact`, #206)이 디딘 틱이 " +
                "{0}틱 이상 이어진 구간. 두 아바타에 같은 틱을 쓴다. 메운 틱과 끊김·가림에서 돌아온 뒤 {1}틱은 뺀다. 끔과 켬을 같은 틱에서 잰다. " +
                "튐(틱 최대 이동)에서 바퀴 경계의 엉덩이 점프 틱은 뺀다(무대가 그 틱에 컷한다, #205). " +
                "결함·경계 뒤 최대 이동은 메운 틱, 돌아온 뒤 {1}틱, 바퀴 경계(시퀀스 {2}의 배수) 뒤 {3}틱에서 잰다.",
                MinContactTicks, ReturnTicks, ClipFrames, BoundaryTicks));
            sb.AppendLine();
            foreach (var kv in contacts)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "- {0}: 발 4개 합쳐 {1}구간, {2}틱(발마다 평균 {3:0}%)",
                    KindNames[kv.Key], kv.Value.SegmentCount, kv.Value.TickCount, 100f * kv.Value.TickCount / (kv.Value.Feet * m.count)));
            sb.AppendLine();
            sb.AppendLine("고정 비율은 발 고정이 디딘 틱의 몫(발 둘의 평균)이다. 원본 디딤 비율: " + string.Join(", ",
                sourceShares.Select(kv => $"{KindNames[kv.Key]} {kv.Value * 100f:0}%")) + ". 고정 중 최고는 고정이 다 들어간(가중치 1) 틱의 " +
                "발목 높이 − 기준 높이 최대, 상한 도달은 엉덩이 내림이 상한(5 cm)인 틱의 몫이다.");
            sb.AppendLine();
            sb.AppendLine("| 결함 | 아바타 | 발 고정 | 미끄러짐 (cm/s) | 구간 최대 미끄러짐 (cm) | 발목 높이 중앙값 (cm) | 최저 (cm) | 최고 (cm) | 틱 최대 이동 (cm) | 결함·경계 뒤 최대 이동 (cm) | 엉덩이 최대 내림 (cm) | 고정 비율 | 고정 중 최고 (cm) | 상한 도달 |");
            sb.AppendLine("| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
            foreach (var r in rows)
                sb.AppendLine($"| {r.Fault} | {r.Avatar} | {(r.Locked ? "켬" : "끔")} | {Cm(r.SlideSpeed)} | {Cm(r.MaxSegmentSlide)} | {Cm(r.HeightMedian, "+0.0;-0.0")} | {Cm(r.HeightMin, "+0.0;-0.0")} | {Cm(r.HeightMax, "+0.0;-0.0")} | {Cm(r.MaxStep)} | {Cm(r.EventMaxStep)} | {Cm(r.MaxHipsDrop)} | {Pct(r.Locked, r.PlantedShare)} | {(r.Locked ? Cm(r.LockedMax, "+0.0;-0.0") : "—")} | {Pct(r.Locked, r.HipsCapShare)} |");
            return sb.ToString();
        }

        static string Pct(bool on, float share) => on ? (share * 100f).ToString("0", CultureInfo.InvariantCulture) + "%" : "—";

        static string Csv(IEnumerable<FootLockMetrics.Row> rows)
        {
            var sb = new StringBuilder();
            sb.AppendLine("fault,avatar,locked,slide_m_per_s,max_segment_slide_m,height_median_m,height_min_m,height_max_m,max_step_m,event_max_step_m,max_hips_drop_m,planted_share,locked_max_m,hips_cap_share,filled_ticks,event_ticks");
            foreach (var r in rows)
                sb.AppendLine(string.Join(",", r.Fault, r.Avatar, r.Locked ? "on" : "off",
                    F(r.SlideSpeed), F(r.MaxSegmentSlide), F(r.HeightMedian), F(r.HeightMin), F(r.HeightMax), F(r.MaxStep),
                    F(r.EventMaxStep), F(r.MaxHipsDrop), F(r.PlantedShare), F(r.LockedMax), F(r.HipsCapShare), r.FilledTicks.ToString(CultureInfo.InvariantCulture),
                    r.EventTicks.ToString(CultureInfo.InvariantCulture)));
            return sb.ToString();

            static string F(float v) => v.ToString("0.00000", CultureInfo.InvariantCulture);
        }

        // ---------- 지표 자체의 검사(아바타 없이) ----------

        [Test]
        public void Metrics_SlideAndHeight_OnContactTicksOnly()
        {
            const float dt = 1f / 30f;
            // 발 하나: 틱 0~9는 바닥에 서서 틱마다 1 cm씩 밀리고(0.3 m/s 아래), 틱 10~14는 들려 있다.
            var ankles = new Vector3[15][];
            for (var t = 0; t < 15; t++)
                ankles[t] = new[] { t < 10 ? new Vector3(0.01f * t, 0.12f, 0f) : new Vector3(0.1f, 0.4f, 0f) };
            var rest = new[] { 0.1f };
            var contact = FootLockMetrics.ContactSegments(ankles, rest, dt, 0.07f, 0.4f, 3);
            Assert.That(contact.SegmentCount, Is.EqualTo(1));
            Assert.That(contact.TickCount, Is.EqualTo(10));
            var row = FootLockMetrics.Measure(ankles, contact, rest, 0, dt, new HashSet<int> { 10 }, feetPerAvatar: 1);
            Assert.That(row.SlideSpeed, Is.EqualTo(0.09f / (10 * dt)).Within(1e-4f)); // 9 cm / 10틱
            Assert.That(row.MaxSegmentSlide, Is.EqualTo(0.09f).Within(1e-5f));
            Assert.That(row.HeightMedian, Is.EqualTo(0.02f).Within(1e-5f));
            Assert.That(row.EventMaxStep, Is.EqualTo(new Vector3(0.01f, 0.28f, 0f).magnitude).Within(1e-5f));
        }
    }

    /// <summary>발 고정 비교의 지표(measurement.md "보정 비교"). 발목은 아바타 루트 공간의 미터다.</summary>
    public static class FootLockMetrics
    {
        public sealed class Contact
        {
            public List<(int Foot, int First, int Last)> Segments = new List<(int, int, int)>();
            public int Feet;
            public int SegmentCount => Segments.Count;
            public int TickCount => Segments.Sum(s => s.Last - s.First + 1);
        }

        public sealed class Row
        {
            public string Fault, Avatar;
            public bool Locked;
            public float SlideSpeed, MaxSegmentSlide, HeightMedian, HeightMin, HeightMax, MaxStep, EventMaxStep, MaxHipsDrop, PlantedShare;
            public float LockedMax = float.NaN, HipsCapShare;
            public int FilledTicks, EventTicks;

            public override string ToString() => string.Format(CultureInfo.InvariantCulture,
                "{0} {1} {2}: slide {3:0.00} cm/s (segment max {4:0.0} cm), height median {5:+0.0;-0.0} cm [{6:+0.0;-0.0}, {7:+0.0;-0.0}], " +
                "max step {8:0.0} cm, at faults/boundary {9:0.0} cm, hips drop {10:0.0} cm, planted {11:0}%",
                Fault, Avatar, Locked ? "on" : "off", SlideSpeed * 100f, MaxSegmentSlide * 100f, HeightMedian * 100f, HeightMin * 100f,
                HeightMax * 100f, MaxStep * 100f, EventMaxStep * 100f, MaxHipsDrop * 100f, PlantedShare * 100f);
        }

        /// <summary>
        /// 원본 판정(#206)으로 땅에 닿은 구간: 원본 발이 디딘 틱이 <paramref name="minTicks"/> 이상 이어진 곳. 두 아바타에 같은
        /// 틱을 쓴다(칸 a × 2 + f는 원본 발 f). <paramref name="excluded"/> 틱은 닿지 않은 것으로 본다.
        /// </summary>
        public static Contact SourceContactSegments(IReadOnlyList<bool[]> planted, int avatars, int minTicks, ICollection<int> excluded = null)
        {
            var contact = new Contact { Feet = avatars * 2 };
            for (var f = 0; f < contact.Feet; f++)
            {
                var first = -1;
                for (var t = 0; t <= planted.Count; t++)
                {
                    var on = t < planted.Count && planted[t][f % 2] && (excluded == null || !excluded.Contains(t));
                    if (on && first < 0) first = t;
                    if (!on && first >= 0)
                    {
                        if (t - first >= minTicks) contact.Segments.Add((f, first, t - 1));
                        first = -1;
                    }
                }
            }
            return contact;
        }

        /// <summary>
        /// 발마다 땅에 닿은 구간: 발목이 기준 높이 + <paramref name="height"/> 아래이고 수평 속도(이웃 틱의 중앙 차분)가
        /// <paramref name="speed"/> 아래인 틱이 <paramref name="minTicks"/> 이상 이어진 곳. <paramref name="excluded"/> 틱은 닿지 않은 것으로 본다.
        /// </summary>
        public static Contact ContactSegments(IReadOnlyList<Vector3[]> ankles, float[] rest, float dt, float height, float speed, int minTicks,
            ICollection<int> excluded = null)
        {
            var contact = new Contact { Feet = rest.Length };
            for (var f = 0; f < rest.Length; f++)
            {
                var first = -1;
                for (var t = 0; t <= ankles.Count; t++)
                {
                    var on = t < ankles.Count && IsContact(t);
                    if (on && first < 0) first = t;
                    if (!on && first >= 0)
                    {
                        if (t - first >= minTicks) contact.Segments.Add((f, first, t - 1));
                        first = -1;
                    }
                }

                bool IsContact(int t)
                {
                    if (excluded != null && excluded.Contains(t)) return false;
                    var p = ankles[t][f];
                    if (p.y - rest[f] >= height) return false;
                    var a = ankles[Mathf.Max(0, t - 1)][f];
                    var b = ankles[Mathf.Min(ankles.Count - 1, t + 1)][f];
                    var span = Mathf.Min(ankles.Count - 1, t + 1) - Mathf.Max(0, t - 1);
                    return span == 0 || Horizontal(b - a) / (span * dt) < speed;
                }
            }
            return contact;
        }

        /// <summary>
        /// 아바타 <paramref name="avatar"/>의 발들(칸 avatar × feetPerAvatar + f)에서: 땅에 닿은 구간의 수평 이동 합 / 닿은 시간,
        /// 구간 첫 틱에서 가장 멀어진 수평 거리의 최대, 닿은 틱의 발목 높이 − 기준 높이(중앙값, 최저, 최고),
        /// 이웃 틱 사이 발목 이동의 최대(전체, <paramref name="events"/> 틱만).
        /// </summary>
        public static Row Measure(IReadOnlyList<Vector3[]> ankles, Contact contact, float[] rest, int avatar, float dt,
            ICollection<int> events, int feetPerAvatar = 2, ICollection<int> skipSteps = null)
        {
            var row = new Row();
            var path = 0f;
            var ticks = 0;
            var heights = new List<float>();
            for (var f = avatar * feetPerAvatar; f < (avatar + 1) * feetPerAvatar; f++)
            {
                foreach (var (foot, first, last) in contact.Segments)
                {
                    if (foot != f) continue;
                    ticks += last - first + 1;
                    var origin = ankles[first][f];
                    for (var t = first; t <= last; t++)
                    {
                        if (t > first) path += Horizontal(ankles[t][f] - ankles[t - 1][f]);
                        row.MaxSegmentSlide = Mathf.Max(row.MaxSegmentSlide, Horizontal(ankles[t][f] - origin));
                        heights.Add(ankles[t][f].y - rest[f]);
                    }
                }
                for (var t = 1; t < ankles.Count; t++)
                {
                    if (skipSteps != null && skipSteps.Contains(t)) continue;
                    var step = (ankles[t][f] - ankles[t - 1][f]).magnitude;
                    row.MaxStep = Mathf.Max(row.MaxStep, step);
                    if (events.Contains(t)) row.EventMaxStep = Mathf.Max(row.EventMaxStep, step);
                }
            }
            row.SlideSpeed = ticks > 0 ? path / (ticks * dt) : float.NaN;
            heights.Sort();
            row.HeightMedian = heights.Count > 0 ? heights[heights.Count / 2] : float.NaN;
            row.HeightMin = heights.Count > 0 ? heights[0] : float.NaN;
            row.HeightMax = heights.Count > 0 ? heights[heights.Count - 1] : float.NaN;
            return row;
        }

        static float Horizontal(Vector3 v) => Mathf.Sqrt(v.x * v.x + v.z * v.z);
    }
}
