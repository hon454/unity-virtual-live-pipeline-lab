using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using VirtualLive.Input;
using VirtualLive.Network;

namespace VirtualLive.Tests
{
    // 흔들림 확인(#189)의 디렉터 로그: 창마다 한 줄, 버퍼 수는 그 창의 차이, 지연은 그 창의 표본.
    // 가짜 시계 위에서 오퍼레이터가 30 fps로 보내고(t1), 패킷이 t1 + 30 ms에 닿고, 무대가 30 fps로 읽는다.
    public sealed class NetCheckLogTests
    {
        const double Fps = 30.0;
        const double T0 = 100.0;
        const double Transit = 0.03;

        sealed class FakeClock
        {
            public double Now;
        }

        static byte[][] Packets(int count)
        {
            var packets = new byte[count][];
            var frame = new MotionFrame { SourceId = "bvh-recorded" };
            for (var i = 0; i < MotionFrame.BoneCount; i++) frame.SetBone((HumanBodyBones)i, Quaternion.identity, 1f);
            var buffer = new byte[PosePacketCodec.MaxPacketSize];
            for (var k = 0; k < count; k++)
            {
                frame.SourceTime = k / Fps;
                frame.ReceiveTime = T0 + k / Fps;
                Assert.That(PosePacketCodec.TryWrite(frame, (uint)k, MotionSourceStatus.Receiving, buffer, out var length), Is.True);
                packets[k] = buffer.AsSpan(0, length).ToArray();
            }
            return packets;
        }

        static Dictionary<string, string>[] Rows(string csv)
        {
            var lines = csv.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.That(lines[0], Is.EqualTo(NetCheckLog.Header));
            var names = lines[0].Split(',');
            var rows = new Dictionary<string, string>[lines.Length - 1];
            for (var i = 1; i < lines.Length; i++)
            {
                var cells = lines[i].Split(',');
                Assert.That(cells.Length, Is.EqualTo(names.Length), lines[i]);
                rows[i - 1] = new Dictionary<string, string>();
                for (var c = 0; c < names.Length; c++) rows[i - 1][names[c]] = cells[c];
            }
            return rows;
        }

        static double D(string text) => double.Parse(text, CultureInfo.InvariantCulture);
        static int I(string text) => int.Parse(text, CultureInfo.InvariantCulture);

        // 30 fps로 돈다. Skip인 패킷은 보내지 않는다. 읽은 프레임마다 지연 표본 하나(Latency(표본 번호))를 넘긴다.
        sealed class Rig : IDisposable
        {
            public readonly FakeClock Clock = new FakeClock();
            public readonly RemotePoseMotionSource Source;
            public readonly NetCheckLog Log;
            public Func<int, bool> Skip = _ => false;
            public Func<int, double> Latency = _ => 0.05;
            readonly byte[][] _packets;
            readonly MotionFrame _output = new MotionFrame();
            int _next, _samples;
            public double Now = T0 + 0.1;

            public Rig(int packets, TextWriter writer, double window, Func<double> wall)
            {
                _packets = Packets(packets);
                Source = new RemotePoseMotionSource(clock: () => Clock.Now);
                Log = new NetCheckLog(writer, window, wall);
            }

            public int Samples => _samples;

            public void Run(double seconds)
            {
                var frames = (int)Math.Round(seconds * Fps);
                for (var j = 0; j < frames; j++)
                {
                    while (_next < _packets.Length && T0 + _next / Fps + Transit <= Now)
                    {
                        if (!Skip(_next))
                        {
                            Clock.Now = T0 + _next / Fps + Transit;
                            Source.Push(_packets[_next], Clock.Now);
                        }
                        _next++;
                    }
                    Clock.Now = Now;
                    var latency = double.NaN;
                    if (Source.TryReadLatest(_output)) latency = Latency(_samples++);
                    Log.Frame(Now, Source, _samples, latency);
                    Now += 1.0 / Fps;
                }
            }

            public void Dispose()
            {
                Log.Dispose();
                Source.Dispose();
            }
        }

        [Test]
        public void Rows_HoldEachWindowsCountsAndLatency()
        {
            var writer = new StringWriter();
            var wall = 1_700_000_000.0;
            using var rig = new Rig(200, writer, 1.0, () => wall += 1.0);
            // 처음 표본 15개는 50 ms, 그 뒤는 80 ms. 패킷 40~42는 잃는다(시퀀스 3개를 건너뜀).
            rig.Skip = k => k >= 40 && k <= 42;
            rig.Latency = n => n < 15 ? 0.05 : 0.08;
            rig.Run(4.0);
            rig.Log.Flush(rig.Clock.Now, rig.Source);

            var rows = Rows(writer.ToString());
            Assert.That(rows.Length, Is.EqualTo(rig.Log.Rows));
            Assert.That(rows.Length, Is.InRange(4, 5));
            int received = 0, skipped = 0, frames = 0, samples = 0;
            foreach (var row in rows)
            {
                received += I(row["received"]);
                skipped += I(row["skipped"]);
                frames += I(row["frames"]);
                samples += I(row["latency_samples"]);
                Assert.That(D(row["window_s"]), Is.LessThanOrEqualTo(1.0 + 1.5 / Fps));
                Assert.That(I(row["late"]), Is.Zero);
                Assert.That(D(row["transit_floor_ms"]), Is.EqualTo(Transit * 1000.0).Within(0.01));
                Assert.That(D(row["playout_delay_ms"]), Is.EqualTo(2000.0 / Fps).Within(0.5));
                Assert.That(D(row["depth_mean"]), Is.GreaterThanOrEqualTo(0));
            }
            Assert.That(received, Is.EqualTo(rig.Source.Stats.Received), "per-window counts add up to the total");
            Assert.That(skipped, Is.EqualTo(3));
            Assert.That(frames, Is.EqualTo(120));
            Assert.That(samples, Is.EqualTo(rig.Samples), "every latency sample lands in one window");
            Assert.That(D(rows[1]["wall_time"]) - D(rows[0]["wall_time"]), Is.EqualTo(1.0).Within(1e-6));

            Assert.That(D(rows[0]["latency_mean_ms"]), Is.InRange(50.0, 80.0));
            Assert.That(D(rows[0]["latency_max_ms"]), Is.EqualTo(80.0).Within(0.01));
            Assert.That(D(rows[2]["latency_mean_ms"]), Is.EqualTo(80.0).Within(0.01));
            Assert.That(I(rows[2]["latency_samples"]), Is.InRange(25, 31));
            Assert.That(I(rows[2]["depth_max"]), Is.GreaterThanOrEqualTo(1), "the playout delay keeps packets waiting");
        }

        // 패킷이 끊기면 그 창의 stalled_frames가 늘고 표본이 없는 창은 지연 칸이 비고, 다시 오면 0으로 돌아간다.
        [Test]
        public void Outage_CountsStalledFrames_AndLeavesLatencyEmpty()
        {
            var writer = new StringWriter();
            using var rig = new Rig(200, writer, 1.0, () => 0.0);
            // t1 1.0~4.0초를 모두 잃는다. 다음 패킷이 오면 버퍼는 틈을 건너 보간하므로(설계) 그 창에는 표본이 있다.
            rig.Skip = k => k >= 30 && k < 120;
            rig.Latency = _ => 0.06;
            rig.Run(6.0);

            // 창: [0.1, 1.1), [1.1, 2.1), [2.1, 3.1), [3.1, 4.1), [4.1, 5.1) (T0 기준)
            var csv = writer.ToString();
            var rows = Rows(csv);
            Assert.That(rows.Length, Is.EqualTo(5), csv);
            Assert.That(I(rows[0]["stalled_frames"]), Is.Zero, csv);
            Assert.That(I(rows[1]["stalled_frames"]), Is.GreaterThan(20), "most of the second window has no packet\n" + csv);
            Assert.That(I(rows[2]["stalled_frames"]), Is.EqualTo(30), csv);
            Assert.That(rows[2]["latency_mean_ms"], Is.Empty, "no sample in the third window\n" + csv);
            Assert.That(rows[2]["latency_max_ms"], Is.Empty, csv);
            Assert.That(I(rows[2]["latency_samples"]), Is.Zero, csv);
            Assert.That(I(rows[2]["received"]), Is.Zero, csv);
            Assert.That(I(rows[3]["skipped"]), Is.EqualTo(90), "the sequences jumped over when packet 120 arrived\n" + csv);
            Assert.That(I(rows[4]["stalled_frames"]), Is.Zero, "recovered\n" + csv);
            Assert.That(D(rows[4]["latency_mean_ms"]), Is.EqualTo(60.0).Within(0.01), csv);
        }

        // 불변식 5: 프레임마다, 줄을 쓸 때도 할당하지 않는다.
        [Test]
        public void FramesAndRows_DoNotAllocate()
        {
            var writer = new CountingWriter();
            using var rig = new Rig(400, writer, 0.5, () => 1_700_000_000.123);
            rig.Skip = k => k % 17 == 0;
            rig.Latency = n => 0.05 + (n % 7) * 0.003;
            rig.Run(2.0);
            var rowsBefore = rig.Log.Rows;
            var before = GC.GetAllocatedBytesForCurrentThread();
            rig.Run(8.0);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(rig.Log.Rows - rowsBefore, Is.GreaterThanOrEqualTo(15));
            Assert.That(writer.Chars, Is.GreaterThan(1000));
            Assert.That(allocated, Is.Zero);
        }

        // 쓰기가 실패하면 한 번 알리고 멈춘다. 예외를 던지지 않는다.
        [Test]
        public void WriteFailure_IsLoggedOnce_AndNeverThrows()
        {
            var writer = new CountingWriter();
            using var rig = new Rig(120, writer, 0.5, () => 1.0);
            writer.Fail = true;
            LogAssert.Expect(LogType.Warning, new Regex(@"\[NetCheck\] cannot write the log"));
            Assert.DoesNotThrow(() => rig.Run(3.0));
            Assert.That(rig.Log.Failed, Is.True);
            Assert.That(rig.Log.Rows, Is.Zero);
            LogAssert.NoUnexpectedReceived();
        }

        // 버퍼의 깊이와 건너뛴 시퀀스(#189에서 더함).
        [Test]
        public void Stats_DepthAndSkippedSequences()
        {
            var clock = new FakeClock();
            var packets = Packets(10);
            using var source = new RemotePoseMotionSource(clock: () => clock.Now);
            source.PlayoutDelay = 0.1;
            clock.Now = T0 + 5 / Fps + Transit;
            source.Push(packets[0], clock.Now);
            source.Push(packets[1], clock.Now);
            source.Push(packets[4], clock.Now); // 2, 3을 건너뜀
            source.Push(packets[2], clock.Now); // 하나는 늦게 옴(순서 바뀜)
            source.Push(packets[5], clock.Now);
            var stats = source.Stats;
            Assert.That(stats.Skipped, Is.EqualTo(2));
            Assert.That(stats.Reordered, Is.EqualTo(1));
            Assert.That(stats.Skipped - stats.Reordered, Is.EqualTo(1), "one never arrived");

            Assert.That(stats.Depth, Is.Zero, "no read yet");
            clock.Now = T0 + 1 / Fps + Transit + 0.1; // 재생 시각 = 패킷 1의 t1
            source.TryReadLatest(new MotionFrame());
            Assert.That(source.Stats.Depth, Is.EqualTo(3), "packets 2, 4 and 5 wait ahead of the playout time");
            source.ResetStats();
            Assert.That(source.Stats.Depth, Is.EqualTo(3), "the last depth survives a reset");
            Assert.That(source.Stats.Skipped, Is.Zero);
        }

        sealed class CountingWriter : TextWriter
        {
            public bool Fail;
            public int Chars;
            public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

            public override void Write(char value)
            {
                if (Fail) throw new IOException("disk full");
                Chars++;
            }

            public override void Write(char[] buffer, int index, int count)
            {
                if (Fail) throw new IOException("disk full");
                Chars += count;
            }

            public override void Flush() { }
        }
    }
}
