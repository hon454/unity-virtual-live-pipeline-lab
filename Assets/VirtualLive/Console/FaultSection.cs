using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;

namespace VirtualLive.Console
{
    /// <summary>
    /// Sender faults: one toggle per kind (끊김, 가림, 떨림) that turns the fault on or off in the running
    /// sender through its control port (<see cref="SenderFaultControl"/>, Tools/sender_control.py). The
    /// faults stay in the sender; the console only asks. Buttons show the state the sender last reported
    /// (highlighted = on) and are disabled while the sender does not respond, which the section says.
    /// <para>
    /// <see cref="ControlPort"/> 0 means the input has no fault control at all (a live tracker, not a
    /// sender): the section opens no socket, disables the buttons and says
    /// <see cref="NoFaultControlText"/> (or <see cref="NoControlHint"/>) instead of "응답 없음" and
    /// the sender hint.
    /// </para>
    /// <para>
    /// <see cref="MotionInputSelector.Switch"/> moves the section to the new input's control port.
    /// The texts for a port are made when the port changes, not in <see cref="Refresh"/>, so the tick
    /// after a switch does not allocate.
    /// </para>
    /// </summary>
    public sealed class FaultSection : ConsoleSection
    {
        public const int DefaultControlPort = SenderFaultControl.DefaultPort;
        public const string LiveClass = CameraSection.LiveClass;

        /// <summary>Kinds in button order.</summary>
        public static readonly SenderFault[] Faults = { SenderFault.Dropout, SenderFault.Occlusion, SenderFault.Jitter };

        static readonly string[] FaultText = { "끊김", "가림", "떨림" };

        // 송신기 상태: 기다리는 중(아직 응답이 없고 제한 시간 전), 응답함, 응답 없음, 소켓을 못 엶
        public const string WaitingText = "기다리는 중";
        public const string RespondingText = "응답함";
        public const string NotRespondingText = "응답 없음";
        public const string NoSocketText = "제어 소켓 없음";
        public const string NoControlText = "없음";
        public const string NoFaultControlText = "이 입력에는 결함 제어가 없다";
        public const string NotLaunchedText = "실행기가 이 입력의 송신기를 띄우지 않았다";
        static readonly string[] StatusText = { WaitingText, RespondingText, NotRespondingText, NoSocketText };
        static readonly string[] StatusClass =
            { "vl-status--waiting", "vl-status--receiving", "vl-status--stalled", "vl-status--stopped" };
        const int Waiting = 0, Responding = 1, NotResponding = 2, NoSocket = 3;

        readonly Button[] _buttons = new Button[Faults.Length];
        readonly bool[] _shownEnabled = new bool[Faults.Length];
        readonly bool[] _shownLive = new bool[Faults.Length];
        Label _status;
        Label _port;
        Label _hint;
        SenderFaultControl _control;
        int _controlPort = DefaultControlPort;
        double _pollInterval = SenderFaultControl.DefaultPollInterval;
        double _timeout = SenderFaultControl.DefaultTimeout;
        string _noControlHint = NoFaultControlText;
        string _portText;
        string _senderHint;

        int _shownStatus = -1;
        int _shownReplies = -1;
        int _shownPort = -1;
        bool _shownRemote;

        public override string Title => "결함 (송신기)";

        /// <summary>
        /// The sender's control port on 127.0.0.1. Changing it reconnects. 0 (or less) means the input
        /// has no fault control: no socket, buttons off, <see cref="NoFaultControlText"/> shown.
        /// </summary>
        public int ControlPort
        {
            get => _controlPort;
            set
            {
                if (value == _controlPort) return;
                _controlPort = value;
                Reconnect();
            }
        }

        /// <summary>
        /// The caption shown while <see cref="ControlPort"/> is 0. <see cref="NoFaultControlText"/> by
        /// default; the input selector says <see cref="NotLaunchedText"/> for a sender input the
        /// launcher did not start.
        /// </summary>
        public string NoControlHint
        {
            get => _noControlHint;
            set
            {
                _noControlHint = string.IsNullOrEmpty(value) ? NoFaultControlText : value;
                if (_status != null && !HasFaultControl) _hint.text = _noControlHint;
            }
        }

        /// <summary>Seconds between state requests (for tests).</summary>
        public double PollInterval
        {
            get => _pollInterval;
            set { _pollInterval = value; if (_control != null) _control.PollInterval = value; }
        }

        /// <summary>Seconds without a reply before the sender counts as not responding (for tests).</summary>
        public double Timeout
        {
            get => _timeout;
            set { _timeout = value; if (_control != null) _control.Timeout = value; }
        }

        /// <summary>The control client, or null before the section is built.</summary>
        public SenderFaultControl Control => _control;

        /// <summary>The sender state text shown now (for tests).</summary>
        public string StatusLabel => _status?.text;

        /// <summary>The caption under the buttons, or null when it is hidden (for tests).</summary>
        public string HintLabel => _hint != null && _hint.style.display != DisplayStyle.None ? _hint.text : null;

        /// <summary>False when <see cref="ControlPort"/> is 0: this input has no fault control.</summary>
        public bool HasFaultControl => _controlPort > 0;

        /// <summary>
        /// False while the section is hidden because the stage's motion is remote
        /// (<see cref="StageBootstrap.MotionIsRemote"/>, a camera director, #188): no socket, no polling.
        /// </summary>
        public bool Shown => !_shownRemote;

        /// <summary>The button of <paramref name="fault"/>.</summary>
        public Button ButtonOf(SenderFault fault) => _buttons[(int)fault];

        static double Now => Time.realtimeSinceStartupAsDouble;

        protected override void Build(VisualElement body)
        {
            _status = AddRow(body, "송신기", WaitingText);
            _port = AddRow(body, "제어 포트", "");
            var row = AddButtonRow(body);
            for (var i = 0; i < Faults.Length; i++)
            {
                var fault = Faults[i];
                var button = AddButton(row, FaultText[i], () => Toggle(fault));
                button.name = "fault-" + fault;
                button.SetEnabled(false);
                _buttons[i] = button;
            }
            _hint = AddCaption(body, "");
            _hint.style.whiteSpace = WhiteSpace.Normal; // 콘솔 폭에서 줄을 바꾼다
            // 소켓만 연다. 첫 요청은 첫 Refresh(콘솔의 Update)가 보낸다. 그 전에 ControlPort를 바꾸면
            // 처음 포트에는 아무것도 보내지 않는다(테스트가 송신기의 기본 포트를 건드리지 않게).
            Reconnect(refresh: false);
        }

        void Reconnect(bool refresh = true)
        {
            _control?.Dispose();
            _control = null;
            if (_status == null) return; // 아직 만들지 않았다. Build에서 연다
            if (!HasFaultControl)
            {
                ShowNoFaultControl();
                return;
            }
            // 포트의 글은 여기서 만든다(Refresh는 할당하지 않는다)
            var port = _controlPort.ToString(CultureInfo.InvariantCulture);
            _portText = "UDP " + port;
            _senderHint = $"송신기를 --control-port {port}로 띄우면 켜고 끌 수 있다. run_demo.py는 기본으로 연다";
            _control = new SenderFaultControl(_controlPort) { PollInterval = _pollInterval, Timeout = _timeout };
            if (!_control.IsOpen) Debug.LogWarning($"[Console] cannot open the fault control socket: {_control.OpenError}");
            _shownReplies = -1; // 버튼을 새 연결의 상태로 다시 맞춘다. 상태 글은 바뀌면 Refresh가 클래스까지 바꾼다
            if (refresh) Refresh();
        }

        /// <summary>
        /// Asks the sender to flip <paramref name="fault"/> from its last reported state. False (no
        /// exception) when the sender is not responding or has no such fault.
        /// </summary>
        public bool Toggle(SenderFault fault)
        {
            var control = _control;
            var now = Now;
            if (control == null || !control.IsResponding(now) || !control.IsAvailable(fault)) return false;
            return control.Set(fault, !control.IsEnabled(fault), now);
        }

        // 결함 제어가 없는 입력(추적기): 소켓을 열지 않고, 버튼을 끄고, 그렇다고 적는다.
        void ShowNoFaultControl()
        {
            if (_shownStatus >= 0) _status.RemoveFromClassList(StatusClass[_shownStatus]);
            _status.text = NoControlText;
            _port.text = NoControlText;
            _hint.text = _noControlHint;
            _hint.style.display = DisplayStyle.Flex;
            for (var i = 0; i < Faults.Length; i++)
            {
                _buttons[i].SetEnabled(false);
                _buttons[i].EnableInClassList(LiveClass, false);
                _shownEnabled[i] = false;
                _shownLive[i] = false;
            }
            // 나중에 포트를 다시 주면 Refresh가 상태, 포트, 버튼을 처음부터 다시 맞춘다
            _shownStatus = -1;
            _shownPort = -1;
            _shownReplies = -1;
        }

        public override void Refresh()
        {
            if (_status == null) return;
            // 원격 입력(디렉터, #188 결정): 결함을 걸 송신기가 없다. 칸을 숨기고 소켓을 닫아 묻지도 않는다.
            // 같은 맥의 오퍼레이터 송신기가 기본 제어 포트에 있으니, 열어 두면 디렉터가 오퍼레이터의 결함을 건드린다.
            var stage = Console != null ? Console.Stage : null;
            var remote = stage != null && stage.MotionIsRemote;
            if (remote != _shownRemote)
            {
                Root.style.display = remote ? DisplayStyle.None : DisplayStyle.Flex;
                _shownRemote = remote;
                if (remote)
                {
                    _control?.Dispose();
                    _control = null;
                }
                else
                {
                    Reconnect(refresh: false);
                }
            }
            if (remote || _control == null) return;
            var now = Now;
            _control.Update(now);

            var status = !_control.IsOpen ? NoSocket
                : _control.IsResponding(now) ? Responding
                : _control.IsWaiting(now) ? Waiting
                : NotResponding;
            if (status != _shownStatus)
            {
                if (_shownStatus >= 0) _status.RemoveFromClassList(StatusClass[_shownStatus]);
                _status.text = StatusText[status];
                _status.AddToClassList(StatusClass[status]);
                // 응답하지 않으면 어떻게 띄우는지 적는다(포트가 바뀔 때만 문자열을 만든다)
                var showHint = status != Responding;
                _hint.style.display = showHint ? DisplayStyle.Flex : DisplayStyle.None;
                _shownStatus = status;
                _shownReplies = -1; // 버튼을 다시 맞춘다
            }
            if (_controlPort != _shownPort)
            {
                _port.text = _portText;
                _hint.text = _senderHint;
                _shownPort = _controlPort;
            }
            if (_control.ReplyCount == _shownReplies) return;
            var responding = status == Responding;
            for (var i = 0; i < Faults.Length; i++)
            {
                var fault = Faults[i];
                var enabled = responding && _control.IsAvailable(fault);
                var live = responding && _control.IsEnabled(fault);
                if (enabled != _shownEnabled[i] || _shownReplies < 0) _buttons[i].SetEnabled(enabled);
                if (live != _shownLive[i] || _shownReplies < 0) _buttons[i].EnableInClassList(LiveClass, live);
                _shownEnabled[i] = enabled;
                _shownLive[i] = live;
            }
            _shownReplies = _control.ReplyCount;
        }

        protected override void OnClose()
        {
            _control?.Dispose();
            _control = null;
        }
    }
}
