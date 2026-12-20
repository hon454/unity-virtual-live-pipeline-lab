using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;
using VirtualLive.Console;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Input.Wire;
using VirtualLive.Retarget;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // Play 모드 테스트가 함께 쓰는 도우미: 고정값 녹화 읽기와 보내기, 받는 아바타 파일 확인, 셰이더 컴파일 대기, PNG 저장,
    // batch 모드의 UI 패널 그리기, 비어 있는 포트. 전후 비교 촬영(M2)이 같은 방식으로 찍히도록 한곳에 둔다.
    static class PlayModeTestSupport
    {
        // ---------- 고정값 ----------

        public static readonly string FixtureDir = Path.Combine(Application.dataPath, "Tests", "PlayMode", "Fixtures");

        /// <summary>리타기팅 고정값 녹화(뼈대 패킷 하나 + 프레임 패킷들). Tools/make_retarget_recording.py가 만든다.</summary>
        public static string RetargetRecordingPath => Path.Combine(FixtureDir, "retarget_short_clip.bytes");

        /// <summary>
        /// 녹화 파일을 패킷으로 나눈다. 파일은 [길이 u16 LE][패킷]의 반복이고, 첫 패킷이 뼈대다.
        /// </summary>
        public static List<byte[]> ReadRecordingPackets(string path)
        {
            var data = File.ReadAllBytes(path);
            var packets = new List<byte[]>();
            for (var offset = 0; offset < data.Length;)
            {
                int length = data[offset] | (data[offset + 1] << 8);
                var packet = new byte[length];
                Buffer.BlockCopy(data, offset + 2, packet, 0, length);
                offset += 2 + length;
                packets.Add(packet);
            }
            Assert.That(packets.Count, Is.GreaterThan(1), $"{path}: no frames");
            return packets;
        }

        /// <summary>녹화 파일의 뼈대 패킷과, 시퀀스가 붙은 프레임 패킷들. 루프백 UDP로 보내는 테스트가 쓴다.</summary>
        public sealed class Recording
        {
            public byte[] Skeleton;
            public readonly List<(uint Sequence, byte[] Packet)> Frames = new List<(uint, byte[])>();

            public static Recording Load(string path)
            {
                var packets = ReadRecordingPackets(path);
                var recording = new Recording { Skeleton = packets[0] };
                var frame = new JointStreamFrame();
                foreach (var packet in packets.Skip(1))
                {
                    Assert.That(JointStreamCodec.TryReadFrame(packet, frame), Is.True);
                    recording.Frames.Add((frame.Sequence, packet));
                }
                return recording;
            }
        }

        /// <summary>
        /// 뼈대를 보내고(UDP가 잃을 수 있어 매번) 프레임 하나를 보낸 뒤, 리타기터가 그 시퀀스를 입힐 때까지 기다린다.
        /// <paramref name="timeout"/>초 안에 입히지 않으면 실패한다.
        /// </summary>
        public static IEnumerator SendAndWaitApplied(UdpClient sender, BvhUdpMotionSource source, HumanoidRetargeter retargeter,
            Recording recording, uint sequence, byte[] packet, float timeout = 2f)
        {
            var endpoint = new IPEndPoint(IPAddress.Loopback, source.Port);
            var deadline = Time.realtimeSinceStartup + timeout;
            var before = retargeter.AppliedFrameCount;
            while (Time.realtimeSinceStartup < deadline)
            {
                sender.Send(recording.Skeleton, recording.Skeleton.Length, endpoint);
                sender.Send(packet, packet.Length, endpoint);
                for (var i = 0; i < 3; i++)
                {
                    yield return null;
                    if (retargeter.AppliedFrameCount > before && retargeter.LastFrame.Sequence == sequence) yield break;
                }
            }
            Assert.Fail($"frame {sequence} not applied within {timeout} s (status {source.Status})");
        }

        // ---------- 받는 아바타 ----------

        /// <summary>받는 스크립트가 아바타를 두는 곳(프로젝트 루트 기준).</summary>
        public static string DownloadedAvatarDir => Path.GetFullPath(Path.Combine("Assets", StageLayout.DefaultAvatarDirectory));

        /// <summary>받아 둔 <c>.vrm</c> 파일들, 이름 순. 폴더가 없으면 빈 배열.</summary>
        public static string[] DownloadedAvatars()
        {
            var dir = DownloadedAvatarDir;
            return Directory.Exists(dir)
                ? Directory.GetFiles(dir, "*.vrm").OrderBy(f => f, StringComparer.Ordinal).ToArray()
                : Array.Empty<string>();
        }

        /// <summary>받아 둔 아바타 하나의 전체 경로. 없으면 테스트를 건너뛴다.</summary>
        public static string DownloadedAvatarOrIgnore(string fileName)
        {
            var path = Path.Combine(DownloadedAvatarDir, fileName);
            if (!File.Exists(path)) Assert.Ignore($"{fileName} not downloaded: run `{StageLayout.FetchCommand}`");
            return path;
        }

        /// <summary>무대의 두 아바타 파일이 <paramref name="bootstrap"/>의 폴더에 없으면 테스트를 건너뛴다.</summary>
        public static void IgnoreIfStageAvatarsMissing(StageBootstrap bootstrap)
        {
            if (StageLayout.Avatars.Any(a => !File.Exists(Path.Combine(bootstrap.AvatarDirectory, a.FileName))))
                Assert.Ignore($"stage avatars missing: run `{StageLayout.FetchCommand}`");
        }

        /// <summary>무대에 올린 아바타의 휴머노이드 뼈.</summary>
        public static Transform Bone(StageAvatar avatar, HumanBodyBones bone) => avatar.Instance.Humanoid.GetBoneTransform(bone);

        // ---------- 셰이더 ----------

        const float ShaderCompileTimeout = 60f;
        const int FramesAfterCompile = 5;

        /// <summary>
        /// 에디터는 셰이더를 비동기로 컴파일하고 그동안 하늘색 대체 셰이더로 그린다. <paramref name="render"/>로
        /// 컴파일을 일으키고, 끝날 때까지 매 프레임 다시 그리며 기다린다. 60초 안에 끝나지 않으면 실패한다.
        /// </summary>
        public static IEnumerator WaitForShaders(Action render)
        {
            yield return null;
            render();
#if UNITY_EDITOR
            var deadline = Time.realtimeSinceStartup + ShaderCompileTimeout;
            while (UnityEditor.ShaderUtil.anythingCompiling && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                render();
            }
            Assert.That(UnityEditor.ShaderUtil.anythingCompiling, Is.False,
                $"shaders still compiling after {ShaderCompileTimeout} s");
#endif
            for (var i = 0; i < FramesAfterCompile; i++)
            {
                yield return null;
                render();
            }
        }

        /// <summary>카메라를 작은 임시 RenderTexture에 한 번 그린다(셰이더 컴파일을 일으키는 용도).</summary>
        public static void RenderScratch(Camera camera)
        {
            var rt = RenderTexture.GetTemporary(64, 36, 24, RenderTextureFormat.ARGB32);
            var previousTarget = camera.targetTexture;
            camera.targetTexture = rt;
            camera.Render();
            camera.targetTexture = previousTarget;
            RenderTexture.ReleaseTemporary(rt);
        }

        // ---------- PNG ----------

        /// <summary>
        /// 카메라를 <paramref name="width"/>×<paramref name="height"/>로 그려 읽는다. 호출한 쪽이 텍스처를 지운다.
        /// URP는 카메라가 텍스처에 그릴 때 중간 버퍼 형식을 그 텍스처에서 가져온다. 8비트 텍스처에 바로 그리면
        /// 1을 넘는 밝기가 블룸 전에 잘리므로, 실제 화면처럼 HDR(<c>ARGBHalf</c>)에 그린 뒤 8비트로 옮긴다.
        /// </summary>
        public static Texture2D ReadCamera(Camera camera, int width, int height)
        {
            var hdr = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var previousTarget = camera.targetTexture;
            camera.targetTexture = hdr;
            camera.Render();
            camera.targetTexture = previousTarget;
            var tex = ReadTexture(hdr);
            RenderTexture.ReleaseTemporary(hdr);
            return tex;
        }

        /// <summary>텍스처(RenderTexture 포함)를 같은 크기로 읽는다. 호출한 쪽이 텍스처를 지운다.</summary>
        public static Texture2D ReadTexture(Texture source)
        {
            var rt = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(source, rt);
            var tex = ReadRenderTexture(rt);
            RenderTexture.ReleaseTemporary(rt);
            return tex;
        }

        public static void SavePng(Texture2D tex, string path)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(path, tex.EncodeToPNG());
        }

        /// <summary>카메라를 그려 PNG로 저장한다.</summary>
        public static void SaveCameraPng(Camera camera, string path, int width, int height)
        {
            var tex = ReadCamera(camera, width, height);
            SavePng(tex, path);
            Object.Destroy(tex);
        }

        /// <summary>연속 프레임을 담을 폴더를 비우고 다시 만든다. 지난 실행의 프레임이 섞이지 않게 한다.</summary>
        public static string FreshFrameDir(string dir)
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>연속 프레임 한 장을 <c>f_000.png</c> 꼴 이름으로 저장한다(ffmpeg의 <c>f_%03d.png</c>).</summary>
        public static void SaveFramePng(Camera camera, string dir, int index, int width, int height) =>
            SaveCameraPng(camera, Path.Combine(dir, $"f_{index:000}.png"), width, height);

        /// <summary>사각형 영역의 평균 밝기(Rec. 709 luma, 0~1). 화면이 비었는지 볼 때 쓴다.</summary>
        public static float Luma(Texture2D tex, int x, int y, int width, int height)
        {
            var px = tex.GetPixels(x, y, width, height);
            return px.Average(c => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b);
        }

        // ---------- UI 패널과 송신 ----------

        // batch 모드는 UI Toolkit 패널을 그리지 않는다. 기록 이미지를 위해 내부 함수로 RenderTexture 패널을 그린다.
        public static bool RenderOffscreenPanels()
        {
            var type = typeof(PanelSettings).Assembly.GetType("UnityEngine.UIElements.UIElementsRuntimeUtility");
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var repaint = type?.GetMethod("RepaintPanels", flags, null, new[] { typeof(bool) }, null);
            var render = type?.GetMethod("RenderOffscreenPanels", flags, null, Type.EmptyTypes, null);
            if (repaint == null || render == null) return false;
            repaint.Invoke(null, new object[] { false });
            render.Invoke(null, null);
            return true;
        }

        // 고정값 녹화(뼈대 패킷 하나 + 프레임 패킷들)를 백그라운드 스레드에서 30 fps로 반복해 보낸다.
        public sealed class RecordingSender : IDisposable
        {
            readonly Thread _thread;
            volatile bool _running = true;
            int _sent;

            public int Sent => Volatile.Read(ref _sent);

            public RecordingSender(string path, int port)
            {
                var packets = PlayModeTestSupport.ReadRecordingPackets(path);
                var skeleton = packets[0];
                var frames = packets.Skip(1).ToArray();
                var endpoint = new IPEndPoint(IPAddress.Loopback, port);
                _thread = new Thread(() =>
                {
                    using var udp = new UdpClient(AddressFamily.InterNetwork);
                    for (var i = 0; _running; i++)
                    {
                        if (i % 30 == 0) udp.Send(skeleton, skeleton.Length, endpoint);
                        var frame = frames[i % frames.Length];
                        udp.Send(frame, frame.Length, endpoint);
                        Interlocked.Increment(ref _sent);
                        Thread.Sleep(33);
                    }
                }) { IsBackground = true, Name = "RecordingSender" };
                _thread.Start();
            }

            public void Dispose()
            {
                _running = false;
                _thread.Join(1000);
            }
        }

        // ---------- 포트 ----------

        /// <summary>
        /// 지금 비어 있는 루프백 UDP 포트. 송신기의 기본 포트(입력 39600, 제어 39601)는 사람이 띄운 송신기와 에디터가
        /// 쓰므로, 무대의 기본 입력과 콘솔의 결함 칸을 여는 테스트는 그 대신 이 포트를 쓴다. 잡았다 놓은 번호라 드물게
        /// 다른 프로그램이 먼저 잡을 수 있다.
        /// </summary>
        public static int FreeUdpPort()
        {
            using var blocker = new PortBlocker();
            return blocker.Port;
        }

        /// <summary>다른 소켓이 먼저 잡아 무대가 열 수 없는 포트. Dispose하면 풀린다.</summary>
        public sealed class PortBlocker : IDisposable
        {
            readonly Socket _socket;
            public int Port { get; }

            public PortBlocker()
            {
                _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                Port = ((IPEndPoint)_socket.LocalEndPoint).Port;
            }

            public void Dispose() => _socket.Close();
        }

        /// <summary>
        /// <paramref name="host"/>에 운영자 콘솔을 붙이고, 결함 칸이 송신기의 기본 제어 포트(39601) 대신
        /// <paramref name="controlPort"/>(0이면 비어 있는 포트)에 묻게 한다. 결함 칸은 첫 Update부터 묻는다.
        /// </summary>
        public static OperatorConsole AddConsole(GameObject host, int controlPort = 0)
        {
            var console = host.AddComponent<OperatorConsole>();
            var section = console.GetSection<FaultSection>();
            Assert.That(section, Is.Not.Null, "the console should have the fault section");
            section.ControlPort = controlPort > 0 ? controlPort : FreeUdpPort();
            return console;
        }

        // ---------- 프레임 단위 재생 ----------

        /// <summary>
        /// 녹화 파일의 프레임을 시퀀스별 표준 모션 프레임으로 읽는다(BVH 어댑터의 변환 그대로). 틱마다 직접 넣어
        /// 재생하는 비교·기록 테스트가 쓴다.
        /// </summary>
        public static Dictionary<uint, MotionFrame> LoadRecordingFrames(string path)
        {
            var packets = ReadRecordingPackets(path);
            Assert.That(JointStreamCodec.TryReadSkeleton(packets[0], out var skeleton), Is.True, path);
            var converter = new BvhJointStreamConverter();
            Assert.That(converter.SetSkeleton(skeleton), Is.True);
            var joint = new JointStreamFrame();
            var frames = new Dictionary<uint, MotionFrame>();
            foreach (var packet in packets.Skip(1))
            {
                // 뼈대 패킷은 송신기처럼 1초마다, 그리고 클립이 바뀔 때(뼈대가 다를 때) 다시 들어올 수 있다(#205).
                if (JointStreamCodec.TryReadSkeleton(packet, out var next))
                {
                    Assert.That(converter.SetSkeleton(next), Is.True);
                    continue;
                }
                Assert.That(JointStreamCodec.TryReadFrame(packet, joint), Is.True);
                var frame = new MotionFrame();
                converter.Convert(joint, frame);
                frames[joint.Sequence] = frame;
            }
            return frames;
        }

        /// <summary>테스트가 틱마다 <see cref="Push"/>한 프레임을 다음 읽기에 한 번 내는 입력.</summary>
        public sealed class SteppedSource : IMotionSource
        {
            readonly MotionFrame _pending = new MotionFrame();
            bool _hasPending;

            public SteppedSource(string sourceId) => SourceId = sourceId;

            public string SourceId { get; }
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

        static Texture2D ReadRenderTexture(RenderTexture rt)
        {
            var previous = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            RenderTexture.active = previous;
            return tex;
        }
    }
}
