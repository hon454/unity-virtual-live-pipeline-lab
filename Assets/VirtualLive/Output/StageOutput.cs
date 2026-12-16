using Klak.Syphon;
using UnityEngine;
using UnityEngine.Rendering;
using VirtualLive.Input;
using VirtualLive.Retarget;
using VirtualLive.Stage;

namespace VirtualLive.Output
{
    /// <summary>
    /// Sends the stage camera to OBS over Syphon and shows the t1→t4 latency in a corner of the
    /// screen (ARCHITECTURE.md "송출"). Lives next to <see cref="StageBootstrap"/> and its
    /// <see cref="HumanoidRetargeter"/>; the stage code does not know about it.
    /// <para>
    /// t4 is stamped when the sent camera finishes rendering
    /// (<see cref="RenderPipelineManager.endCameraRendering"/>, first time in a Unity frame): its
    /// render commands, including KlakSyphon's copy into the shared texture, have been submitted.
    /// When the retargeter applied a new frame in this Unity frame, t4 − t1 of that frame is one
    /// sample. A frame cleanup filled in during a dropout is not a sample: it repeats the last pose
    /// and the t1 of the last real frame. GPU execution, the Syphon publish at the end of the frame, OBS and the display are
    /// not in the sample (measurement.md).
    /// </para>
    /// <para>
    /// The Syphon feed is the stage camera only (clean program). The latency overlay is screen UI
    /// on top of the camera, so it is on the Unity window and not in the feed.
    /// </para>
    /// </summary>
    [DefaultExecutionOrder(ExecutionOrder)]
    public sealed class StageOutput : MonoBehaviour
    {
        /// <summary>
        /// After UniVRM copies the control rig to the real bones (11000) and the stage corrects the
        /// avatars and moves the cameras (<see cref="StageLateUpdate.ExecutionOrder"/>).
        /// </summary>
        public const int ExecutionOrder = 12000;

        public const string DefaultServerName = "VirtualLive Stage";
        public const string SyphonBlitShader = "Hidden/Klak/Syphon/Blit";

        [Tooltip("OBS의 Syphon Client 소스에서 고를 이름")]
        [SerializeField] string serverName = DefaultServerName;
        [Tooltip("비우면 셰이더 이름으로 찾는다(에디터). 빌드에는 패키지의 SyphonResources를 넣는다")]
        [SerializeField] SyphonResources syphonResources;
        [SerializeField] bool showLatency = true;
        [Tooltip("비우면 무대의 출력 카메라(StageCameraDirector.OutputCamera)")]
        [SerializeField] Camera sourceCamera;

        readonly LatencyWindow _latency = new LatencyWindow();
        StageBootstrap _stage;
        HumanoidRetargeter _retargeter;
        SyphonServer _server;
        SyphonResources _createdResources;
        LatencyOverlay _overlay;
        Camera _sendingCamera;
        int _lastStampFrame = -1;
        bool _warnedPlatform;
        bool _warnedResources;

        public string ServerName
        {
            get => serverName;
            set
            {
                serverName = value;
                if (_server != null) _server.ServerName = value;
            }
        }

        public SyphonResources SyphonResources
        {
            get => syphonResources;
            set => syphonResources = value;
        }

        public bool ShowLatency
        {
            get => showLatency;
            set => showLatency = value;
        }

        /// <summary>The Syphon server while a stage camera is being sent, otherwise null.</summary>
        public SyphonServer Server => _server;

        /// <summary>
        /// The camera to send and to stamp t4 on. Null (default) means the stage's output camera
        /// once the stage is ready.
        /// </summary>
        public Camera SourceCamera
        {
            get => sourceCamera;
            set => sourceCamera = value;
        }

        /// <summary>The camera being sent and timed now, or null.</summary>
        public Camera SendingCamera => _sendingCamera;

        /// <summary>t4 − t1 samples (seconds) of the last <see cref="LatencyWindow.WindowSeconds"/>.</summary>
        public LatencyWindow Latency => _latency;

        /// <summary>t4 of the last Unity frame, on <see cref="MotionClock"/>.</summary>
        public double LastRenderTime { get; private set; } = double.NaN;

        /// <summary>t4 − t1 (seconds) of the last Unity frame that applied a new, not filled, motion frame.</summary>
        public double LastLatency { get; private set; } = double.NaN;

        /// <summary>Latency samples taken since this component started.</summary>
        public int SampleCount { get; private set; }

        public LatencyOverlay Overlay => _overlay;

        static bool SyphonAvailable =>
            Application.platform == RuntimePlatform.OSXEditor || Application.platform == RuntimePlatform.OSXPlayer;

        void OnEnable()
        {
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;
        }

        void OnDisable()
        {
            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
        }

        void LateUpdate()
        {
            BindCamera();
            if (showLatency && _overlay == null) _overlay = LatencyOverlay.Create(transform);
            if (_overlay != null)
            {
                _overlay.gameObject.SetActive(showLatency);
                if (showLatency) _overlay.Refresh(_latency, MotionClock.Seconds);
            }
        }

        void OnEndCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (camera == null || camera != _sendingCamera) return;
            var frame = Time.frameCount;
            if (frame == _lastStampFrame) return; // 한 프레임에 여러 번 그려도 첫 렌더만 잰다
            _lastStampFrame = frame;
            Stamp(MotionClock.Seconds, frame);
        }

        void Stamp(double t4, int unityFrame)
        {
            LastRenderTime = t4;
            if (_retargeter == null && !TryGetComponent(out _retargeter)) return;
            if (_retargeter.LastAppliedUnityFrame != unityFrame) return; // no new pose this frame
            if (_retargeter.LastFrame.IsFilled) return; // cleanup filled a dropout: no new input
            var latency = t4 - _retargeter.LastFrame.ReceiveTime;
            LastLatency = latency;
            _latency.Add(t4, latency);
            SampleCount++;
        }

        // 무대가 준비되면 출력 카메라를 보내고, 무대를 다시 만들어 카메라가 바뀌면 서버를 새로 만든다.
        void BindCamera()
        {
            var camera = sourceCamera;
            if (camera == null)
            {
                if (_stage == null) TryGetComponent(out _stage);
                camera = _stage != null && _stage.Status == StageStatus.Ready ? _stage.Director?.OutputCamera : null;
            }
            if (camera == _sendingCamera && camera != null && (_server != null || !SyphonAvailable)) return;

            DestroyServer();
            _sendingCamera = camera;
            if (camera == null) return;
            if (!SyphonAvailable)
            {
                if (!_warnedPlatform) Debug.LogWarning("[Output] Syphon runs only on macOS; the stage is not sent.");
                _warnedPlatform = true;
                return;
            }
            var resources = ResolveResources();
            if (resources == null) return;

            var go = new GameObject("SyphonServer");
            go.SetActive(false);
            go.transform.SetParent(transform, false);
            _server = go.AddComponent<SyphonServer>();
            _server.Resources = resources;
            _server.ServerName = serverName;
            _server.CaptureMethod = CaptureMethod.Camera;
            _server.SourceCamera = camera;
            go.SetActive(true);
            Debug.Log($"[Output] sending {camera.name} ({camera.pixelWidth}x{camera.pixelHeight}) as Syphon server \"{serverName}\"");
        }

        SyphonResources ResolveResources()
        {
            if (syphonResources != null) return syphonResources;
            if (_createdResources != null) return _createdResources;
            var shader = Shader.Find(SyphonBlitShader);
            if (shader == null)
            {
                if (!_warnedResources)
                    Debug.LogWarning($"[Output] shader {SyphonBlitShader} not found; assign the package's SyphonResources " +
                                     "(menu VirtualLive/Stage/Create Stage Scene does). The stage is not sent.");
                _warnedResources = true;
                return null;
            }
            _createdResources = ScriptableObject.CreateInstance<SyphonResources>();
            _createdResources.hideFlags = HideFlags.DontSave;
            _createdResources.blitShader = shader;
            return _createdResources;
        }

        void DestroyServer()
        {
            if (_server == null) return;
            Destroy(_server.gameObject);
            _server = null;
        }

        void OnDestroy()
        {
            DestroyServer();
            if (_overlay != null) Destroy(_overlay.gameObject);
            if (_createdResources != null) Destroy(_createdResources);
        }
    }
}
