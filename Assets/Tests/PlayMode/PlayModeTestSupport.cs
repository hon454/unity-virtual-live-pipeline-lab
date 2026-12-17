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
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Input.Wire;
using VirtualLive.Stage;
using Object = UnityEngine.Object;

namespace VirtualLive.Tests
{
    // Play 모드 테스트가 함께 쓰는 도우미: 고정값 녹화 읽기와 보내기, 받는 아바타 파일 확인, 셰이더 컴파일 대기, PNG 저장, batch 모드의 UI 패널 그리기.
    // 전후 비교 촬영(M2)이 같은 방식으로 찍히도록 한곳에 둔다.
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
