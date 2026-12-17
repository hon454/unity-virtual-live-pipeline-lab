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
    /// </summary>
    public sealed class SourceSection : ConsoleSection
    {
        public const string NoSource = "없음";
        public const string NoValue = "—";

        // 상태마다 보이는 글과 색 클래스. 미리 만든 문자열만 쓴다(프레임마다 할당 없음).
        static readonly string[] StatusText = { "기다리는 중", "받는 중", "멈춤", "닫힘" };
        static readonly string[] StatusClass =
            { "vl-status--waiting", "vl-status--receiving", "vl-status--stalled", "vl-status--stopped" };

        Label _id;
        Label _port;
        Label _status;
        Label _hint;
        Button _reopen;

        MotionInputSelector _selector;
        IMotionSource _shownSource;
        bool _shownAny;
        int _shownStatus = -2; // -1 = 소스 없음
        int _shownPort = -1;
        bool _shownCanReopen;

        public override string Title => "입력";

        /// <summary>The state text shown now (for tests).</summary>
        public string StatusLabel => _status?.text;

        public Button ReopenButton => _reopen;

        public static string TextOf(MotionSourceStatus status) => StatusText[(int)status];

        protected override void Build(VisualElement body)
        {
            _id = AddRow(body, "소스", NoValue);
            _port = AddRow(body, "포트", NoValue);
            _status = AddRow(body, "상태", NoSource);
            var buttons = AddButtonRow(body);
            _reopen = AddButton(buttons, "다시 열기", Reopen);
            _reopen.name = "reopen";
            _reopen.SetEnabled(false);
            _hint = AddCaption(body, "");
            _hint.style.display = DisplayStyle.None;
            Refresh();
        }

        void Reopen()
        {
            var stage = Console != null ? Console.Stage : null;
            if (stage == null) return;
            stage.ReopenMotion();
            Refresh();
        }

        // 입력 고르기가 연 소스면 그 포트. 아니면 -1(무대 밖에서 넣은 다른 입력은 포트를 모른다).
        int SelectorPort(IMotionSource source)
        {
            if (source == null || Console == null) return -1;
            if (_selector == null && !Console.TryGetComponent(out _selector)) return -1;
            return _selector.OwnedSource == source ? _selector.ActivePort : -1;
        }

        public override void Refresh()
        {
            if (_status == null) return;
            var stage = Console != null ? Console.Stage : null;
            var source = stage != null ? stage.MotionSource : null;
            var status = source != null ? (int)source.Status : -1;
            var canReopen = stage != null && stage.CanReopenMotion;
            var port = canReopen ? stage.MotionPort : SelectorPort(source);

            if (!_shownAny || source != _shownSource)
            {
                _id.text = source != null ? source.SourceId : NoValue;
                _shownSource = source;
            }
            if (!_shownAny || port != _shownPort)
            {
                _port.text = port >= 0 ? "UDP " + port.ToString(CultureInfo.InvariantCulture) : NoValue;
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
                // 무대 밖에서 넣은 입력은 넣은 쪽이 연다. 콘솔은 상태만 보인다.
                var external = source != null && !canReopen;
                _hint.text = external ? "무대 밖에서 넣은 입력이라 여기서 다시 열 수 없다" : "";
                _hint.style.display = external ? DisplayStyle.Flex : DisplayStyle.None;
                _shownCanReopen = canReopen;
            }
            _shownAny = true;
        }
    }
}
