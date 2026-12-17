using System;
using System.IO;
using UnityEngine;
using VirtualLive.Input;
using VirtualLive.Input.Bvh;
using VirtualLive.Input.Mvn;
using VirtualLive.Input.Vmc;
using VirtualLive.Input.Webcam;
using VirtualLive.Stage;

namespace VirtualLive.Console
{
    /// <summary>
    /// Picks the stage's motion input from outside the stage (ARCHITECTURE.md "입력 고르기", issue #20
    /// decision 2 "가"). Sits on the stage GameObject next to <see cref="StageBootstrap"/> and, in
    /// Awake (before the stage's Start builds), puts the chosen source into
    /// <see cref="StageBootstrap.MotionSource"/>. The stage code does not know any adapter but its
    /// default BVH one (invariant 1).
    /// <para>
    /// The choice comes from the launcher's request file (<see cref="RequestFileName"/> under the
    /// project's Logs, editor only, written and removed by <c>Tools/run_demo.py</c>) or else from the
    /// inspector. "bvh" leaves the stage's own default input (only its port changes), so the
    /// stage can still reopen it. Any other input is opened, owned and disposed by this component.
    /// The request file may also name the sender's fault control port; Start then points the
    /// console's <see cref="FaultSection"/> at it, before the console's first request. A control
    /// port of 0 says the input has no fault control (the webcam tracker); the section then says so
    /// instead of asking. Leaving the field out keeps the section's default port.
    /// </para>
    /// <para>A new input adds one line to <see cref="Inputs"/>.</para>
    /// </summary>
    [DefaultExecutionOrder(-1100)] // StageBootstrap(-1000)보다 먼저
    public sealed class MotionInputSelector : MonoBehaviour
    {
        public const string DefaultInput = "bvh";
        public const string RequestFileName = "demo-input.json";

        /// <summary>One selectable input. <see cref="Open"/> null means the stage's own default input.</summary>
        public sealed class MotionInput
        {
            public readonly string Name;
            public readonly int DefaultPort;
            public readonly Func<int, IMotionSource> Open;

            public MotionInput(string name, int defaultPort, Func<int, IMotionSource> open)
            {
                Name = name;
                DefaultPort = defaultPort;
                Open = open;
            }
        }

        // 고를 수 있는 입력. 새 어댑터는 여기에 한 줄을 더한다. 이름은 run_demo.py의 INPUTS와 같다.
        public static readonly MotionInput[] Inputs =
        {
            new MotionInput("bvh", BvhUdpMotionSource.DefaultPort, null), // 무대가 직접 연다
            new MotionInput("mvn", MvnUdpMotionSource.DefaultPort, port => new MvnUdpMotionSource(port)),
            new MotionInput("vmc", VmcUdpMotionSource.DefaultPort, port => new VmcUdpMotionSource(port)),
            new MotionInput("webcam", WebcamUdpMotionSource.DefaultPort, port => new WebcamUdpMotionSource(port)),
        };

        [Serializable]
        sealed class Request
        {
            public string input = "";
            public int port;
            public int controlPort = NoControlPortGiven; // 없으면 결함 칸의 기본 포트를 그대로 둔다
        }

        const int NoControlPortGiven = -1;

        [Tooltip("bvh, mvn, vmc 또는 webcam. 실행기의 요청 파일(Logs/demo-input.json)이 있으면 그 값을 쓴다")]
        [SerializeField] string input = DefaultInput;
        [Tooltip("0이면 그 입력의 기본 포트")]
        [SerializeField] int port;
        [Tooltip("비우면 같은 GameObject의 StageBootstrap")]
        [SerializeField] StageBootstrap stage;

        IMotionSource _ownedSource;
        string _requestPath;
        int _requestedControlPort = NoControlPortGiven;

        /// <summary>The input name to use at Awake (from the inspector unless a request file overrides it).</summary>
        public string Input
        {
            get => input;
            set => input = value;
        }

        /// <summary>UDP port of the input; 0 uses its default.</summary>
        public int Port
        {
            get => port;
            set => port = value;
        }

        public StageBootstrap Stage
        {
            get
            {
                if (stage == null) TryGetComponent(out stage);
                return stage;
            }
            set => stage = value;
        }

        /// <summary>
        /// The launcher's request file. Defaults to Logs/<see cref="RequestFileName"/> of the project in
        /// the editor and to none in a player. Set before Awake (on an inactive GameObject) to change it.
        /// </summary>
        public string RequestPath
        {
            get => _requestPath ??= Application.isEditor
                ? Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs", RequestFileName)
                : "";
            set => _requestPath = value;
        }

        /// <summary>Name of the input applied at Awake, or null before it or when nothing was applied.</summary>
        public string ActiveInput { get; private set; }

        /// <summary>UDP port the applied input was asked to listen on, or -1.</summary>
        public int ActivePort { get; private set; } = -1;

        /// <summary>
        /// The fault control port named by the request file: 0 when the input has no fault control,
        /// -1 when the file named none (or there is no file).
        /// </summary>
        public int RequestedControlPort => _requestedControlPort;

        /// <summary>The source this component opened and owns, or null (bvh is owned by the stage).</summary>
        public IMotionSource OwnedSource => _ownedSource;

        public static MotionInput Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var entry in Inputs)
                if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)) return entry;
            return null;
        }

        void Awake() => Apply();

        // 콘솔은 Awake에서 칸을 만들고 첫 Update에서 첫 요청을 보낸다. 그 사이(Start)에 결함 칸의 포트를 맞춘다.
        void Start()
        {
            if (_requestedControlPort < 0 || !TryGetComponent(out OperatorConsole console)) return;
            var faults = console.GetSection<FaultSection>();
            if (faults != null) faults.ControlPort = _requestedControlPort;
        }

        /// <summary>
        /// Reads the request file (if any) and puts the chosen input into the stage. Called in Awake;
        /// public for tests. An unknown name or an unreadable request file keeps the stage's default
        /// with a warning and never throws (invariant 5).
        /// </summary>
        public void Apply()
        {
            var target = Stage;
            if (target == null)
            {
                Debug.LogWarning("[Input] no StageBootstrap to give the motion input to");
                return;
            }

            var name = input;
            var requestedPort = port;
            var from = "inspector";
            _requestedControlPort = NoControlPortGiven;
            if (TryReadRequest(out var request))
            {
                name = request.input;
                requestedPort = request.port;
                _requestedControlPort = Math.Max(request.controlPort, NoControlPortGiven);
                from = RequestPath;
            }

            var entry = Find(name);
            if (entry == null)
            {
                Debug.LogWarning($"[Input] unknown motion input '{name}' (from {from}); keeping the stage's default. " +
                                 $"Known: {string.Join(", ", Array.ConvertAll(Inputs, i => i.Name))}");
                return;
            }

            var usePort = requestedPort > 0 ? requestedPort : entry.DefaultPort;
            ReleaseOwned(target);
            if (entry.Open == null)
            {
                target.MotionPort = usePort;
            }
            else
            {
                _ownedSource = entry.Open(usePort);
                target.MotionSource = _ownedSource;
            }
            ActiveInput = entry.Name;
            ActivePort = usePort;
            Debug.Log($"[Input] motion input {entry.Name} on UDP {usePort} (from {from})");
        }

        bool TryReadRequest(out Request request)
        {
            request = null;
            var path = RequestPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            try
            {
                request = JsonUtility.FromJson<Request>(File.ReadAllText(path));
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Input] cannot read {path}: {e.Message}; using the inspector value");
                return false;
            }
            if (request == null || string.IsNullOrEmpty(request.input))
            {
                Debug.LogWarning($"[Input] {path} names no input; using the inspector value");
                return false;
            }
            return true;
        }

        void ReleaseOwned(StageBootstrap target)
        {
            if (_ownedSource == null) return;
            if (target != null && target.MotionSource == _ownedSource) target.MotionSource = null;
            _ownedSource.Dispose();
            _ownedSource = null;
        }

        void OnDestroy()
        {
            ReleaseOwned(stage);
            ActiveInput = null;
            ActivePort = -1;
        }
    }
}
