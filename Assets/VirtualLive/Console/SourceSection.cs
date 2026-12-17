using System.Globalization;
using UnityEngine.UIElements;
using VirtualLive.Input;
using VirtualLive.Stage;

namespace VirtualLive.Console
{
    /// <summary>
    /// The motion input: its ID, port and state, and "다시 열기" for the stage's own input when it
    /// stayed <see cref="MotionSourceStatus.Stopped"/> (the port could not be opened). Reads only
    /// <see cref="IMotionSource"/>, <see cref="StageBootstrap"/> and the port that
    /// <see cref="MotionInputSelector"/> opened its source on, so a new input adapter needs no change
    /// here (invariant 1).
    /// <para>
    /// One button per <see cref="MotionInputSelector.Inputs"/> entry switches the input during Play
    /// (<see cref="MotionInputSelector.Switch"/>); the input fed now is highlighted. The ID, port and
    /// state rows follow the new source. Port texts are made in advance, so the tick after a switch
    /// does not allocate.
    /// </para>
    /// </summary>
    public sealed class SourceSection : ConsoleSection
    {
        public const string NoSource = "없음";
        public const string NoValue = "—";
        public const string LiveClass = CameraSection.LiveClass;
        public const string SwitchFailedText = "포트를 열지 못해 이전 입력을 그대로 둔다";
        /// <summary>The hint for an input the stage did not open and the console did not choose.</summary>
        public const string ExternalHintText = "무대 밖에서 넣은 입력이라 여기서 다시 열 수 없다";
        /// <summary>The hint for an input chosen with the input buttons above (#182): those buttons open it.</summary>
        public const string SelectedHintText = "위 입력 버튼으로 고른 입력이다 · 다시 열려면 다른 입력으로 바꿨다가 돌아온다";

        // 상태마다 보이는 글과 색 클래스. 미리 만든 문자열만 쓴다(프레임마다 할당 없음).
        static readonly string[] StatusText = { "기다리는 중", "받는 중", "멈춤", "닫힘" };
        static readonly string[] StatusClass =
            { "vl-status--waiting", "vl-status--receiving", "vl-status--stalled", "vl-status--stopped" };

        Label _id;
        Label _port;
        Label _status;
        Label _hint;
        Button _reopen;
        VisualElement _reopenRow;
        Label _switchHint;
        readonly Button[] _inputButtons = new Button[MotionInputSelector.Inputs.Length];
        readonly bool[] _shownLive = new bool[MotionInputSelector.Inputs.Length];

        // 포트 글 캐시. 입력마다의 포트를 미리 만들어 두고, 처음 보는 포트만 그 자리에서 만든다.
        readonly int[] _portKeys = new int[MotionInputSelector.Inputs.Length + 4];
        readonly string[] _portTexts = new string[MotionInputSelector.Inputs.Length + 4];
        int _portCount;

        MotionInputSelector _selector;
        IMotionSource _shownSource;
        string _shownId;
        bool _shownAny;
        int _shownStatus = -2; // -1 = 소스 없음
        int _shownPort = -1;
        bool _shownCanReopen;
        int _shownHint = -1; // 0 = 없음, 1 = 밖에서 넣음, 2 = 콘솔에서 고름
        bool _shownRemote;

        public override string Title => "입력";

        /// <summary>The state text shown now (for tests).</summary>
        public string StatusLabel => _status?.text;

        public Button ReopenButton => _reopen;

        /// <summary>
        /// False while the reopen button is hidden because the stage's motion is remote
        /// (<see cref="StageBootstrap.MotionIsRemote"/>, a camera director, #188).
        /// </summary>
        public bool ReopenShown => _reopenRow != null && _reopenRow.style.display != DisplayStyle.None;

        /// <summary>The button that switches to <paramref name="input"/>, or null for an unknown name.</summary>
        public Button InputButtonOf(string input)
        {
            var entry = MotionInputSelector.Find(input);
            return entry != null ? _inputButtons[System.Array.IndexOf(MotionInputSelector.Inputs, entry)] : null;
        }

        /// <summary>The caption shown after a switch failed, or null when it is hidden (for tests).</summary>
        public string SwitchHintLabel =>
            _switchHint != null && _switchHint.style.display != DisplayStyle.None ? _switchHint.text : null;

        /// <summary>The caption under "다시 열기" when the input cannot be reopened here, or null when hidden (for tests).</summary>
        public string ReopenHintLabel =>
            _hint != null && _hint.style.display != DisplayStyle.None ? _hint.text : null;

        public static string TextOf(MotionSourceStatus status) => StatusText[(int)status];

        protected override void Build(VisualElement body)
        {
            var inputs = AddButtonRow(body);
            for (var i = 0; i < _inputButtons.Length; i++)
            {
                var name = MotionInputSelector.Inputs[i].Name;
                var button = AddButton(inputs, name, () => SwitchTo(name));
                button.name = "input-" + name;
                button.SetEnabled(false);
                _inputButtons[i] = button;
            }
            _id = AddRow(body, "소스", NoValue);
            _port = AddRow(body, "포트", NoValue);
            _status = AddRow(body, "상태", NoSource);
            WarmPortTexts();
            var buttons = AddButtonRow(body);
            _reopenRow = buttons;
            _reopen = AddButton(buttons, "다시 열기", Reopen);
            _reopen.name = "reopen";
            _reopen.SetEnabled(false);
            _hint = AddCaption(body, "");
            _hint.style.display = DisplayStyle.None;
            _switchHint = AddCaption(body, SwitchFailedText);
            _switchHint.name = "switch-failed";
            _switchHint.style.whiteSpace = WhiteSpace.Normal;
            _switchHint.style.display = DisplayStyle.None;
            Refresh();
        }

        void Reopen()
        {
            var stage = Console != null ? Console.Stage : null;
            if (stage == null) return;
            stage.ReopenMotion();
            Refresh();
        }

        // 버튼: Play 중에 입력을 바꾼다. 실패하면 이전 입력을 그대로 두고 그렇다고 적는다.
        void SwitchTo(string name)
        {
            var selector = Selector;
            if (selector == null) return;
            var switched = selector.Switch(name);
            _switchHint.style.display = switched ? DisplayStyle.None : DisplayStyle.Flex;
            Refresh();
        }

        MotionInputSelector Selector
        {
            get
            {
                if (_selector == null && Console != null && Console.TryGetComponent(out _selector)) WarmPortTexts();
                return _selector;
            }
        }

        // 바꿀 수 있는 입력의 포트와 무대 기본 입력의 포트 글을 미리 만든다(바꾼 뒤 틱이 할당하지 않게).
        void WarmPortTexts()
        {
            var stage = Console != null ? Console.Stage : null;
            if (stage != null) PortText(stage.MotionPort);
            var selector = _selector;
            if (selector == null) return;
            foreach (var input in MotionInputSelector.Inputs) PortText(selector.PortOf(input.Name));
            if (selector.ActivePort > 0) PortText(selector.ActivePort);
        }

        string PortText(int port)
        {
            for (var i = 0; i < _portCount; i++)
                if (_portKeys[i] == port) return _portTexts[i];
            var text = "UDP " + port.ToString(CultureInfo.InvariantCulture);
            var slot = _portCount < _portKeys.Length ? _portCount++ : _portKeys.Length - 1; // 가득 차면 마지막 자리를 바꾼다
            _portKeys[slot] = port;
            _portTexts[slot] = text;
            return text;
        }

        // 입력 고르기가 연 소스면 그 포트. 아니면 -1(무대 밖에서 넣은 다른 입력은 포트를 모른다).
        int SelectorPort(IMotionSource source)
        {
            if (source == null) return -1;
            var selector = Selector;
            if (selector == null) return -1;
            return selector.OwnedSource == source ? selector.ActivePort : -1;
        }

        public override void Refresh()
        {
            if (_status == null) return;
            var stage = Console != null ? Console.Stage : null;
            var source = stage != null ? stage.MotionSource : null;
            var status = source != null ? (int)source.Status : -1;
            var canReopen = stage != null && stage.CanReopenMotion;
            var port = canReopen ? stage.MotionPort : SelectorPort(source);

            // ID가 바뀌는 입력도 있다(원격 입력의 remote:<오퍼레이터 소스 ID>). 같은 문자열이면 다시 쓰지 않는다.
            var id = source != null ? source.SourceId : NoValue;
            if (!_shownAny || source != _shownSource || !ReferenceEquals(id, _shownId))
            {
                _id.text = id;
                _shownSource = source;
                _shownId = id;
            }
            if (!_shownAny || port != _shownPort)
            {
                _port.text = port >= 0 ? PortText(port) : NoValue;
                _shownPort = port;
            }
            if (!_shownAny || status != _shownStatus)
            {
                if (_shownStatus >= 0) _status.RemoveFromClassList(StatusClass[_shownStatus]);
                _status.text = status >= 0 ? StatusText[status] : NoSource;
                if (status >= 0) _status.AddToClassList(StatusClass[status]);
                _shownStatus = status;
            }
            var stopped = status == (int)MotionSourceStatus.Stopped;
            if (!_shownAny || canReopen != _shownCanReopen || _reopen.enabledSelf != (stopped && canReopen))
            {
                _reopen.SetEnabled(stopped && canReopen);
                _shownCanReopen = canReopen;
            }
            // 다시 열기는 무대가 연 기본 입력만 한다. 입력 버튼으로 고른 입력은 입력 버튼이 열고(#182),
            // 무대 밖에서 넣은 입력은 넣은 쪽이 연다. 콘솔은 그 둘의 상태만 보인다.
            // 원격 입력(디렉터, #188 결정)은 다시 열 입력이 없다. 버튼과 안내를 숨긴다.
            var remote = stage != null && stage.MotionIsRemote;
            if (!_shownAny || remote != _shownRemote)
            {
                _reopenRow.style.display = remote ? DisplayStyle.None : DisplayStyle.Flex;
                _shownRemote = remote;
            }
            var selector = Selector;
            var hint = remote || source == null || canReopen ? 0 : selector != null && selector.OwnedSource == source ? 2 : 1;
            if (!_shownAny || hint != _shownHint)
            {
                _hint.text = hint == 2 ? SelectedHintText : hint == 1 ? ExternalHintText : "";
                _hint.style.display = hint != 0 ? DisplayStyle.Flex : DisplayStyle.None;
                _shownHint = hint;
            }
            RefreshInputButtons();
            _shownAny = true;
        }

        // 지금 입력을 강조한다. 입력 고르기가 없으면 버튼을 끈다. 이름은 같은 문자열 인스턴스라 참조로 비교한다.
        void RefreshInputButtons()
        {
            var selector = Selector;
            var current = selector != null ? selector.CurrentInput : null;
            var enabled = selector != null;
            for (var i = 0; i < _inputButtons.Length; i++)
            {
                var button = _inputButtons[i];
                var live = current != null && ReferenceEquals(current, MotionInputSelector.Inputs[i].Name);
                if (!_shownAny || live != _shownLive[i]) button.EnableInClassList(LiveClass, live);
                if (button.enabledSelf != enabled) button.SetEnabled(enabled);
                _shownLive[i] = live;
            }
        }
    }
}
