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
    /// <see cref="StageBootstrap.MotionSource"/>. Every input, BVH included, is opened from
    /// <see cref="Inputs"/>; the stage code knows no input adapter (invariant 1).
    /// <para>
    /// The choice comes from the launcher's request file (<see cref="RequestFileName"/> under the
    /// project's Logs, editor only, written and removed by <c>Tools/run_demo.py</c>) or else from the
    /// inspector. The default input ("bvh") is handed to the stage as its own: its opener goes into
    /// <see cref="StageBootstrap.OpenDefaultMotion"/> and its port into
    /// <see cref="StageBootstrap.MotionPort"/>, so the stage opens it at Build and can reopen it. Any
    /// other input is opened, owned and disposed by this component.
    /// The request file may also name the sender's fault control port; Start then points the
    /// console's <see cref="FaultSection"/> at it, before the console's first request. A control
    /// port of 0 says the input has no fault control (the webcam tracker); the section then says so
    /// instead of asking. Leaving the field out keeps the section's default port.
    /// </para>
    /// <para>
    /// During Play <see cref="Switch"/> changes the input without stopping (issue #19 decision 7 "가",
    /// the console's input buttons): it opens the new input, puts it into the stage, then closes the
    /// old one, and points the fault section at the new input's control port. A port that cannot be
    /// opened keeps the old input with a warning (invariant 5). The request file may list every input
    /// the launcher started (<c>inputs</c>, <c>run_demo.py --inputs</c>) with its port and control
    /// port; a switch uses those, and an input the launcher did not start shows as Waiting.
    /// </para>
    /// <para>A new input adds one line to <see cref="Inputs"/>.</para>
    /// </summary>
    [DefaultExecutionOrder(-1100)] // StageBootstrap(-1000)보다 먼저
    public sealed class MotionInputSelector : MonoBehaviour
    {
        public const string DefaultInput = "bvh";
        public const string RequestFileName = "demo-input.json";

        /// <summary>
        /// One selectable input. <see cref="Open"/> opens its adapter on a UDP port. <see cref="FaultControl"/>
        /// false: the input is a live tracker with no sender fault control.
        /// </summary>
        public sealed class MotionInput
        {
            public readonly string Name;
            public readonly int DefaultPort;
            public readonly Func<int, IMotionSource> Open;
            public readonly bool FaultControl;

            public MotionInput(string name, int defaultPort, Func<int, IMotionSource> open, bool faultControl = true)
            {
                Name = name;
                DefaultPort = defaultPort;
                Open = open;
                FaultControl = faultControl;
            }
        }

        // 고를 수 있는 입력. 새 어댑터는 여기에 한 줄을 더한다. 이름은 run_demo.py의 INPUTS와 같다.
        public static readonly MotionInput[] Inputs =
        {
            new MotionInput("bvh", BvhUdpMotionSource.DefaultPort, port => new BvhUdpMotionSource(port)), // 무대의 기본 입력
            new MotionInput("mvn", MvnUdpMotionSource.DefaultPort, port => new MvnUdpMotionSource(port)),
            new MotionInput("vmc", VmcUdpMotionSource.DefaultPort, port => new VmcUdpMotionSource(port)),
            new MotionInput("webcam", WebcamUdpMotionSource.DefaultPort, port => new WebcamUdpMotionSource(port),
                faultControl: false),
        };

        [Serializable]
        sealed class Request
        {
            public string input = "";
            public int port;
            public int controlPort = NoControlPortGiven; // 없으면 결함 칸의 기본 포트를 그대로 둔다
            public Launched[] inputs = Array.Empty<Launched>(); // 실행기가 띄운 입력 모두(run_demo.py --inputs)
        }

        [Serializable]
        sealed class Launched
        {
            public string input = "";
            public int port;
            public int controlPort = NoControlPortGiven;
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
        bool _hasRequest;
        // Inputs와 같은 순서. 요청 파일이 띄웠다고 적은 입력의 포트와 결함 제어 포트(없으면 0, -1)
        readonly bool[] _launched = new bool[Inputs.Length];
        readonly int[] _launchedPort = new int[Inputs.Length];
        readonly int[] _launchedControlPort = new int[Inputs.Length];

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

        /// <summary>
        /// Name of the input applied at Awake or by the last <see cref="Switch"/>, or null before it or
        /// when nothing was applied. One of the <see cref="Inputs"/> names (the same string instance).
        /// </summary>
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

        /// <summary>
        /// The input the stage is fed from now: <see cref="ActiveInput"/> while the stage's source is
        /// the one this component applied, else null (a source set from outside, or none yet).
        /// </summary>
        public string CurrentInput
        {
            get
            {
                if (ActiveInput == null) return null;
                var target = Stage;
                if (target == null) return null;
                var source = target.MotionSource;
                if (_ownedSource != null) return source == _ownedSource ? ActiveInput : null;
                // bvh를 무대가 연 경우: Build 전(소스 없음)이나 무대 자신의 기본 입력일 때
                return source == null || target.CanReopenMotion ? ActiveInput : null;
            }
        }

        public static MotionInput Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var entry in Inputs)
                if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)) return entry;
            return null;
        }

        static int IndexOf(MotionInput entry) => Array.IndexOf(Inputs, entry);

        /// <summary>
        /// UDP port <see cref="Switch"/> opens <paramref name="name"/> on: the launcher's port for it,
        /// else its default. -1 for an unknown name.
        /// </summary>
        public int PortOf(string name)
        {
            var entry = Find(name);
            if (entry == null) return -1;
            var i = IndexOf(entry);
            return _launched[i] && _launchedPort[i] > 0 ? _launchedPort[i] : entry.DefaultPort;
        }

        /// <summary>
        /// Fault control port for <paramref name="name"/>: the launcher's value; else 0 for an input
        /// without fault control, or for a sender input the launcher did not start while it started
        /// others; else -1 (keep the fault section's port, as when Play started without the launcher).
        /// </summary>
        public int ControlPortOf(string name)
        {
            var entry = Find(name);
            if (entry == null) return NoControlPortGiven;
            var i = IndexOf(entry);
            if (_launched[i]) return _launchedControlPort[i];
            if (!entry.FaultControl) return 0;
            return _hasRequest ? 0 : NoControlPortGiven;
        }

        /// <summary>True when the request file says the launcher started <paramref name="name"/>.</summary>
        public bool WasLaunched(string name)
        {
            var entry = Find(name);
            return entry != null && _launched[IndexOf(entry)];
        }

        void Awake() => Apply();

        // 콘솔은 Awake에서 칸을 만들고 첫 Update에서 첫 요청을 보낸다. 그 사이(Start)에 결함 칸의 포트를 맞춘다.
        void Start()
        {
            if (_requestedControlPort < 0) return;
            PointFaultSection(_requestedControlPort, ActiveInput);
        }

        void PointFaultSection(int controlPort, string inputName)
        {
            if (!TryGetComponent(out OperatorConsole console)) return;
            var faults = console.GetSection<FaultSection>();
            if (faults == null) return;
            // 실행기가 띄우지 않은 송신기 입력은 제어할 송신기가 없다. 추적기와 다른 말로 보인다.
            var entry = Find(inputName);
            faults.NoControlHint = entry != null && entry.FaultControl && _hasRequest && !_launched[IndexOf(entry)]
                ? FaultSection.NotLaunchedText
                : FaultSection.NoFaultControlText;
            if (controlPort >= 0) faults.ControlPort = controlPort;
        }

        /// <summary>
        /// Changes the motion input during Play (the console's input buttons). Opens
        /// <paramref name="name"/> on <paramref name="port"/> (0: <see cref="PortOf"/>), puts it into
        /// <see cref="StageBootstrap.MotionSource"/> and then closes the previous input; the cleanup
        /// blends from the last pose (issue #181). Points the fault section at the new input's control
        /// port (<see cref="ControlPortOf"/>). Returns false and keeps the previous input, with a
        /// warning and without throwing, for an unknown name or a port that cannot be opened
        /// (invariant 5). Switching to the input already fed on the same port does nothing.
        /// </summary>
        public bool Switch(string name, int port = 0)
        {
            var target = Stage;
            var entry = Find(name);
            if (target == null || entry == null)
            {
                Debug.LogWarning(target == null
                    ? "[Input] no StageBootstrap to give the motion input to"
                    : $"[Input] unknown motion input '{name}'; keeping {ActiveInput ?? "the current input"}");
                return false;
            }

            var usePort = port > 0 ? port : PortOf(entry.Name);
            if (CurrentInput == entry.Name && ActivePort == usePort) return true;

            IMotionSource next;
            try
            {
                next = entry.Open(usePort);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Input] cannot open {entry.Name} on UDP {usePort}: {e.Message}; keeping {ActiveInput}");
                return false;
            }
            if (next == null || next.Status == MotionSourceStatus.Stopped)
            {
                Debug.LogWarning($"[Input] cannot open {entry.Name} on UDP {usePort} (port taken?); keeping {ActiveInput}");
                next?.Dispose();
                return false;
            }

            // 새 입력을 무대에 넣은 뒤 이전 입력을 닫는다. 무대가 연 기본 입력은 무대가 닫는다(MotionSource).
            var previous = _ownedSource;
            target.MotionSource = next;
            _ownedSource = next;
            if (previous != null && previous != next) previous.Dispose();

            var from = ActiveInput;
            ActiveInput = entry.Name;
            ActivePort = usePort;
            PointFaultSection(ControlPortOf(entry.Name), entry.Name);
            Debug.Log($"[Input] switched motion input {from ?? "none"} -> {entry.Name} on UDP {usePort}" +
                      (WasLaunched(entry.Name) || !_hasRequest ? "" : " (the launcher did not start it; waiting)"));
            return true;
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

            // 무대의 기본 입력은 이 목록의 기본 항목이다. 모르는 이름이어도 무대는 이것을 연다.
            var fallback = Find(DefaultInput);
            target.OpenDefaultMotion = fallback.Open;
            if (target.MotionPort <= 0) target.MotionPort = fallback.DefaultPort;

            var name = input;
            var requestedPort = port;
            var from = "inspector";
            _requestedControlPort = NoControlPortGiven;
            _hasRequest = false;
            Array.Clear(_launched, 0, _launched.Length);
            if (TryReadRequest(out var request))
            {
                name = request.input;
                requestedPort = request.port;
                _requestedControlPort = Math.Max(request.controlPort, NoControlPortGiven);
                from = RequestPath;
                _hasRequest = true;
                RememberLaunched(request.input, request.port, request.controlPort);
                if (request.inputs != null)
                    foreach (var launched in request.inputs)
                        if (launched != null) RememberLaunched(launched.input, launched.port, launched.controlPort);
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
            if (entry == fallback)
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

        void RememberLaunched(string name, int launchedPort, int controlPort)
        {
            var entry = Find(name);
            if (entry == null) return;
            var i = IndexOf(entry);
            _launched[i] = true;
            _launchedPort[i] = launchedPort;
            _launchedControlPort[i] = Math.Max(controlPort, NoControlPortGiven);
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
