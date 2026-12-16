using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Retarget;
using VirtualLive.Stage;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Debug = UnityEngine.Debug;
using Is = NUnit.Framework.Is;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    /// <summary>
    /// 받은 프레임의 t1 → t2 표본을 미리 잡아 둔 배열에 모은다(measurement.md "결함 비교"의 지연, #97).
    /// 매 프레임 리타기터의 Update 뒤에 <see cref="Sample"/>을 부른다. 그 Unity
    /// 프레임에 입힌 프레임이 있고, 메운 프레임이 아니고, 시퀀스가 구간 안이면 표본 하나다. 할당하지 않는다
    /// (불변식 5). 배열이 차면 더 넣지 않고 <see cref="Overflow"/>를 센다.
    /// </summary>
    public sealed class RetargetLatencySampler
    {
        readonly uint[] _sequences;
        readonly double[] _t1;
        readonly double[] _t2;
        uint _first;
        uint _count;
        int _lastUnityFrame = -1;
        bool _ended;

        public RetargetLatencySampler(int capacity)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            _sequences = new uint[capacity];
            _t1 = new double[capacity];
            _t2 = new double[capacity];
        }

        public int Count { get; private set; }

        /// <summary>
        /// 구간 안에서 클린업이 메운 프레임(표본이 아님). 구간의 마지막 시퀀스를 입힌 뒤의 메우기(송신기가 끝나서
        /// 생긴 것)는 세지 않는다.
        /// </summary>
        public int FilledFrames { get; private set; }

        /// <summary>구간 밖의 프레임(앞의 데우기, 구간이 끝난 뒤의 메우기, 표본이 아님).</summary>
        public int OutsideFrames { get; private set; }

        public int Overflow { get; private set; }

        /// <summary>표본을 비우고 구간(시퀀스 first부터 count개)을 정한다.</summary>
        public void Begin(uint first, int count)
        {
            _first = first;
            _count = (uint)Math.Max(0, count);
            Count = FilledFrames = OutsideFrames = Overflow = 0;
            _lastUnityFrame = -1;
            _ended = false;
        }

        /// <summary>이 Unity 프레임의 표본을 넣는다. 표본을 넣었으면 true.</summary>
        public bool Sample(HumanoidRetargeter retargeter)
        {
            var unityFrame = retargeter.LastAppliedUnityFrame;
            if (unityFrame != Time.frameCount || unityFrame == _lastUnityFrame) return false;
            _lastUnityFrame = unityFrame;
            var frame = retargeter.LastFrame;
            if (frame.IsFilled)
            {
                // 메운 프레임은 마지막 받은 프레임의 t1을 되풀이한다. 넣으면 끊긴 시간이 지연으로 잡힌다.
                if (!_ended && frame.Sequence - _first < _count) FilledFrames++;
                else OutsideFrames++;
                return false;
            }
            if (frame.Sequence - _first == _count - 1) _ended = true;
            if (frame.Sequence - _first >= _count)
            {
                OutsideFrames++;
                return false;
            }
            if (Count == _sequences.Length)
            {
                Overflow++;
                return false;
            }
            _sequences[Count] = frame.Sequence;
            _t1[Count] = frame.ReceiveTime;
            _t2[Count] = retargeter.LastRetargetTime;
            Count++;
            return true;
        }

        public uint Sequence(int i) => _sequences[i];
        public double T1(int i) => _t1[i];
        public double T2(int i) => _t2[i];
        public double LatencyMs(int i) => (_t2[i] - _t1[i]) * 1000.0;

        /// <summary>표본 CSV(sequence,t1,t2,latency_ms). 측정이 끝난 뒤에 부른다.</summary>
        public string ToCsv()
        {
            var sb = new StringBuilder("sequence,t1,t2,latency_ms\n");
            for (var i = 0; i < Count; i++)
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0},{1:R},{2:R},{3:0.######}\n",
                    _sequences[i], _t1[i], _t2[i], LatencyMs(i));
            return sb.ToString();
        }
    }

    /// <summary>
    /// 클린업 지연(t1 → t2)을 실시간 송신기로 잰다(measurement.md "결함 비교"의 지연, #97).
    /// 측정 테스트는 <c>Tools/measure_cleanup_latency.py</c>가 쓴 plan.json대로 결함 × 클린업 설정마다 송신기를
    /// 띄우고 표본을 파일로 남긴다. 표(평균, p95, 최대)는 그 도구가 만든다. 나머지 테스트는 표본 규칙을 본다.
    /// </summary>
    public sealed class CleanupLatencyTests
    {
        public const string OutputDir = "Logs/cleanup-latency";

        readonly List<GameObject> _objects = new List<GameObject>();
        int _targetFrameRate;

        [SetUp]
        public void SetUp() => _targetFrameRate = Application.targetFrameRate;

        [TearDown]
        public void TearDown()
        {
            Application.targetFrameRate = _targetFrameRate;
            foreach (var o in _objects) if (o != null) Object.Destroy(o);
            _objects.Clear();
        }

        // ---------- 표본 규칙 ----------

        /// <summary>테스트가 넣은 프레임을 한 번만 돌려주는 입력.</summary>
        sealed class PushSource : IMotionSource
        {
            readonly MotionFrame _pending = new MotionFrame();
            bool _hasPending;

            public string SourceId => "latency-test";
            public MotionSourceStatus Status => MotionSourceStatus.Receiving;

            public void Push(uint sequence)
            {
                _pending.Clear();
                _pending.Sequence = sequence;
                _pending.SourceTime = sequence / 30.0;
                _pending.ReceiveTime = MotionClock.Seconds;
                _pending.SetBone(HumanBodyBones.Hips, Quaternion.identity, 1f);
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

        [UnityTest]
        public IEnumerator Sampler_CountsReceivedFramesInRange_SkipsFilledAndOutside()
        {
            var host = new GameObject("LatencySampler");
            _objects.Add(host);
            var retargeter = host.AddComponent<HumanoidRetargeter>();
            var source = new PushSource();
            retargeter.Source = source;
            var sampler = new RetargetLatencySampler(8);
            sampler.Begin(10, 5); // 시퀀스 10~14

            // 구간 앞(9)과 구간 안(10, 11)
            foreach (var seq in new uint[] { 9, 10, 11 })
            {
                source.Push(seq);
                yield return null;
                sampler.Sample(retargeter);
            }
            Assert.That(sampler.Count, Is.EqualTo(2));
            Assert.That(sampler.OutsideFrames, Is.EqualTo(1));

            // 끊김: 클린업이 메운 프레임은 표본이 아니다
            var gapEnd = MotionClock.Seconds + retargeter.Cleanup.GapSeconds * 3;
            while (MotionClock.Seconds < gapEnd)
            {
                yield return null;
                sampler.Sample(retargeter);
            }
            Assert.That(retargeter.Cleanup.FilledFrameCount, Is.GreaterThan(0), "cleanup filled the gap");
            Assert.That(sampler.FilledFrames, Is.GreaterThan(0));
            Assert.That(sampler.Count, Is.EqualTo(2), "filled frames are not samples");

            // 끊김에서 돌아온 첫 프레임부터는 표본이다. 같은 Unity 프레임을 두 번 세지 않는다
            source.Push(12);
            yield return null;
            Assert.That(sampler.Sample(retargeter), Is.True);
            Assert.That(sampler.Sample(retargeter), Is.False, "one sample per Unity frame");
            // 새 프레임이 없는 Unity 프레임은 표본이 없다(메우기 전)
            yield return null;
            Assert.That(sampler.Sample(retargeter), Is.False);

            Assert.That(sampler.Count, Is.EqualTo(3));
            for (var i = 0; i < sampler.Count; i++)
            {
                Assert.That(sampler.T2(i), Is.GreaterThanOrEqualTo(sampler.T1(i)));
                Assert.That(sampler.LatencyMs(i), Is.GreaterThanOrEqualTo(0).And.LessThan(5000));
            }
            Assert.That(new[] { sampler.Sequence(0), sampler.Sequence(1), sampler.Sequence(2) },
                Is.EqualTo(new uint[] { 10, 11, 12 }));
            StringAssert.StartsWith("sequence,t1,t2,latency_ms\n10,", sampler.ToCsv());

            // 구간의 마지막 시퀀스(14) 뒤에 송신이 끝나 생긴 메우기는 구간의 메운 프레임이 아니다
            var filled = sampler.FilledFrames;
            source.Push(14);
            yield return null;
            Assert.That(sampler.Sample(retargeter), Is.True);
            gapEnd = MotionClock.Seconds + retargeter.Cleanup.GapSeconds * 3;
            var outside = sampler.OutsideFrames;
            while (MotionClock.Seconds < gapEnd)
            {
                yield return null;
                sampler.Sample(retargeter);
            }
            Assert.That(sampler.FilledFrames, Is.EqualTo(filled));
            Assert.That(sampler.OutsideFrames, Is.GreaterThan(outside));
        }

        [UnityTest]
        public IEnumerator Sampler_FullBuffer_CountsOverflowWithoutAllocating()
        {
            var host = new GameObject("LatencySamplerAlloc");
            _objects.Add(host);
            var retargeter = host.AddComponent<HumanoidRetargeter>();
            var source = new PushSource();
            retargeter.Source = source;
            var sampler = new RetargetLatencySampler(4);
            sampler.Begin(0, 100);

            // 할당을 재는 방법(GC.Alloc 프로파일러 기록)이 이 런타임에서 도는지 먼저 본다
            var probe = new byte[0];
            Assert.That(() => { probe = new byte[1024]; }, AllocIs.AllocatingGCMemory(), "GC.Alloc recorder works");
            Assert.That(probe.Length, Is.EqualTo(1024));

            var sampled = false;
            TestDelegate sample = () => { sampled = sampler.Sample(retargeter); };
            var stored = 0;
            for (uint seq = 0; seq < 10; seq++)
            {
                source.Push(seq);
                yield return null;
                // 넣을 때(앞 4개)와 배열이 찬 뒤 모두 할당하지 않는다(불변식 5)
                Assert.That(sample, AllocIs.Not.AllocatingGCMemory(), $"sequence {seq}");
                if (sampled) stored++;
            }
            Assert.That(stored, Is.EqualTo(4));
            Assert.That(sampler.Count, Is.EqualTo(4));
            Assert.That(sampler.Overflow, Is.EqualTo(6));
        }

        // ---------- 측정 ----------

        [Serializable]
        sealed class PlanRun
        {
            public string fault;
            public string setting;
            public bool cleanup;
            public bool smoothing;
            public string executable;
            public string arguments;
            public string samples;
            public string senderLog;
        }

        [Serializable]
        sealed class Plan
        {
            public string label;
            public int port;
            public int start;
            public int count;
            public int warmupFrames;
            public int targetFrameRate;
            public float runTimeoutSeconds;
            public PlanRun[] runs;
        }

        const double PollSeconds = 0.25;
        const int DrainFrames = 10; // 송신기가 끝난 뒤 마지막 패킷을 입힐 때까지

        [UnityTest, Explicit("Measurement: run `python3 Tools/measure_cleanup_latency.py`"), Category("Measurement")]
        [Timeout(int.MaxValue)]
        public IEnumerator CleanupLatency_LiveSender_RecordsSamples()
        {
            var planPath = Path.Combine(OutputDir, "plan.json");
            if (!File.Exists(planPath)) Assert.Ignore($"no {planPath}: run `python3 Tools/measure_cleanup_latency.py`");
            var plan = JsonUtility.FromJson<Plan>(File.ReadAllText(planPath));
            Assert.That(plan.runs, Is.Not.Null.And.Not.Empty);
            Assert.That(plan.port, Is.InRange(1, 65535));

            var host = new GameObject("CleanupLatency");
            _objects.Add(host);
            var bootstrap = host.AddComponent<StageBootstrap>();
            bootstrap.BuildOnStart = false;
            bootstrap.ReceiveMotion = false; // 기본 입력(39600)을 열지 않는다. 조합마다 plan의 포트를 연다
            PlayModeTestSupport.IgnoreIfStageAvatarsMissing(bootstrap);
            yield return bootstrap.Build();
            Assert.That(bootstrap.Status, Is.EqualTo(StageStatus.Ready));
            var retargeter = bootstrap.Retargeter;
            Application.targetFrameRate = plan.targetFrameRate > 0 ? plan.targetFrameRate : -1;

            var sampler = new RetargetLatencySampler(plan.warmupFrames + plan.count + 64);
            var summary = new StringBuilder("fault,setting,samples,filled_frames,outside_frames,overflow,unity_frames,seconds,unity_fps,sender_exit\n");
            foreach (var run in plan.runs)
            {
                var source = new BvhUdpMotionSource(plan.port);
                Assert.That(source.Status, Is.Not.EqualTo(MotionSourceStatus.Stopped), $"cannot listen on UDP {plan.port}");
                bootstrap.MotionSource = source; // 새 입력이라 클린업도 처음부터 시작한다
                bootstrap.CleanMotion = run.cleanup;
                bootstrap.SmoothMotion = run.smoothing;
                bootstrap.Smoothing = VirtualLive.Cleanup.OneEuroSettings.Default;
                sampler.Begin((uint)plan.start, plan.count);

                var log = new StringBuilder();
                var sender = StartSender(run, log);
                var began = MotionClock.Seconds;
                var nextPoll = began + PollSeconds;
                var frames = 0;
                var drain = -1;
                while (drain != 0)
                {
                    yield return null;
                    frames++;
                    sampler.Sample(retargeter);
                    if (drain > 0)
                    {
                        drain--;
                        continue;
                    }
                    var now = MotionClock.Seconds;
                    if (now < nextPoll) continue;
                    nextPoll = now + PollSeconds;
                    if (sender.HasExited)
                    {
                        drain = DrainFrames;
                    }
                    else if (now - began > plan.runTimeoutSeconds)
                    {
                        sender.Kill();
                        Assert.Fail($"{run.fault}/{run.setting}: sender did not finish in {plan.runTimeoutSeconds:0} s");
                    }
                }
                var seconds = MotionClock.Seconds - began;
                sender.WaitForExit();
                var exit = sender.ExitCode;
                sender.Dispose();
                bootstrap.MotionSource = null;
                source.Dispose();

                File.WriteAllText(Path.Combine(OutputDir, run.samples), sampler.ToCsv());
                lock (log) File.WriteAllText(Path.Combine(OutputDir, run.senderLog), log.ToString());
                summary.AppendFormat(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4},{5},{6},{7:0.###},{8:0.##},{9}\n",
                    run.fault, run.setting, sampler.Count, sampler.FilledFrames, sampler.OutsideFrames, sampler.Overflow,
                    frames, seconds, frames / seconds, exit);
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "[CleanupLatency] {0}/{1}: {2} samples, {3} filled, {4} Unity frames in {5:0.0} s, sender exit {6}",
                    run.fault, run.setting, sampler.Count, sampler.FilledFrames, frames, seconds, exit));

                Assert.That(exit, Is.Zero, $"{run.fault}/{run.setting}: sender failed, see {run.senderLog}");
                Assert.That(sampler.Count, Is.GreaterThan(0), $"{run.fault}/{run.setting}: no samples");
                Assert.That(sampler.Overflow, Is.Zero);
                if (!run.cleanup) Assert.That(sampler.FilledFrames, Is.Zero);
            }
            File.WriteAllText(Path.Combine(OutputDir, "runs.csv"), summary.ToString());
        }

        static Process StartSender(PlanRun run, StringBuilder log)
        {
            var info = new ProcessStartInfo(run.executable, run.arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetFullPath("."),
            };
            var process = new Process { StartInfo = info };
            DataReceivedEventHandler append = (_, e) =>
            {
                if (e.Data == null) return;
                lock (log) log.AppendLine(e.Data);
            };
            process.OutputDataReceived += append;
            process.ErrorDataReceived += append;
            Assert.That(process.Start(), Is.True, $"cannot start {run.executable}");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return process;
        }
    }
}
