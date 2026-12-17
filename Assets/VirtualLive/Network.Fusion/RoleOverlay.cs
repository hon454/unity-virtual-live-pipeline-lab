using System;
using UnityEngine;
using UnityEngine.UIElements;
using VirtualLive.Console;
using VirtualLive.Input;
using VirtualLive.Output;

namespace VirtualLive.Network.Roles
{
    /// <summary>
    /// The role session's box in the bottom-right corner of the screen (#187): which role this client
    /// plays, the session's state and how many other clients are in it, who cuts the camera, and the
    /// latency across the session. The director sees the remote latency (operator t1 → its own t4,
    /// the stage's <see cref="StageOutput.Latency"/>, the same numbers as the latency box above it,
    /// ARCHITECTURE.md "원격 포즈"); the operator sees the cut latency (director <c>Cut</c> → its own
    /// t4, <see cref="RoleSession.CutLatency"/>). Screen UI with the shared theme like the latency box
    /// and the console, so it is on the Unity window and not in the Syphon feed. Its own box, not a
    /// console section: the console already fills the height of a 1080p screen.
    /// <see cref="Refresh"/> does not allocate: every text is made in advance.
    /// </summary>
    public sealed class RoleOverlay : MonoBehaviour
    {
        public const string BoxClass = "vl-role-session";
        public const string OperatorText = "오퍼레이터";
        public const string DirectorText = "디렉터";
        public const string CutsByDirector = "디렉터가 컷한다";
        public const string CutsByOperator = "이 화면이 컷한다";
        public const string CutsHere = "이 화면(디렉터)이 컷한다";
        public const float RefreshInterval = LatencyOverlay.RefreshInterval;
        const int SortingOrder = 100;
        const int MaxCountShown = 9;

        static readonly string[] StateTexts = BuildStateTexts();
        static readonly string[] CountTexts = BuildCountTexts();

        RoleSession _session;
        UIDocument _document;
        PanelSettings _panelSettings;
        VisualElement _box;
        Label _role, _state, _others, _cuts, _average, _max;
        int _shownState = -1, _shownOthers = -1, _shownCuts = -1;
        string _shownAverage, _shownMax;
        float _nextLatency;
        StageOutput _output;

        public RoleSession Session => _session;
        public PanelSettings PanelSettings => _panelSettings;

        /// <summary>The box element (for tests).</summary>
        public VisualElement Box => _box;

        /// <summary>Shown texts, for tests.</summary>
        public string RoleText => _role?.text;
        public string StateText => _state?.text;
        public string OthersText => _others?.text;
        public string CutsText => _cuts?.text;
        public string AverageText => _average?.text;
        public string MaxText => _max?.text;

        /// <summary>The text shown for a session state.</summary>
        public static string TextOf(RoleSessionState state) => StateTexts[(int)state];

        /// <summary>The text shown for a count of other clients.</summary>
        public static string CountText(int others) => CountTexts[Math.Max(0, Math.Min(others, MaxCountShown + 1))];

        public static RoleOverlay Create(Transform parent, RoleSession session)
        {
            CleanupSection.PrepareTexts();
            var go = new GameObject("RoleSessionOverlay");
            go.SetActive(false);
            go.transform.SetParent(parent, false);

            var theme = Resources.Load<ThemeStyleSheet>(LatencyOverlay.ThemeResource);
            if (theme == null) Debug.LogWarning($"[RoleSession] UI theme Resources/{LatencyOverlay.ThemeResource} not found; the box is unstyled.");
            var panel = ScriptableObject.CreateInstance<PanelSettings>();
            panel.name = "RoleSessionOverlayPanel";
            panel.hideFlags = HideFlags.DontSave;
            panel.themeStyleSheet = theme;
            panel.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            panel.referenceResolution = new Vector2Int(1920, 1080);
            panel.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            panel.match = 1f; // 높이 기준: 1080p에서 USS의 px 그대로(지연 표시와 같다)
            panel.sortingOrder = SortingOrder;

            var overlay = go.AddComponent<RoleOverlay>();
            overlay._session = session;
            overlay._panelSettings = panel;
            overlay._document = go.AddComponent<UIDocument>();
            overlay._document.panelSettings = panel;
            go.SetActive(true);
            overlay.EnsureTree();
            return overlay;
        }

        static string[] BuildStateTexts()
        {
            var values = (RoleSessionState[])Enum.GetValues(typeof(RoleSessionState));
            var texts = new string[values.Length];
            foreach (var state in values)
            {
                texts[(int)state] = state switch
                {
                    RoleSessionState.Idle => "시작 전",
                    RoleSessionState.Starting => "연결 중",
                    RoleSessionState.Running => "연결됨",
                    RoleSessionState.Failed => "연결 못 함 · 세션 없이 돈다",
                    RoleSessionState.Ended => "끊김 · 세션 없이 돈다",
                    _ => state.ToString(),
                };
            }
            return texts;
        }

        static string[] BuildCountTexts()
        {
            var texts = new string[MaxCountShown + 2];
            for (var i = 0; i <= MaxCountShown; i++) texts[i] = i + "명";
            texts[MaxCountShown + 1] = MaxCountShown + "명 넘음";
            return texts;
        }

        bool IsDirector => _session != null && _session.Role == SessionRole.Director;

        void LateUpdate()
        {
            EnsureTree();
            Refresh();
        }

        // UIDocument는 켜질 때 루트를 새로 만든다. 루트에 상자가 없으면 다시 붙인다.
        void EnsureTree()
        {
            if (_document == null) return;
            var root = _document.rootVisualElement;
            if (root == null) return;
            if (_box != null && _box.parent == root) return;

            root.pickingMode = PickingMode.Ignore;
            _box = new VisualElement { name = "role-session", pickingMode = PickingMode.Ignore };
            _box.AddToClassList("vl-panel");
            _box.AddToClassList(BoxClass);
            var title = new Label("역할 세션");
            title.AddToClassList("vl-title");
            _box.Add(title);

            var director = IsDirector;
            _role = AddRow("역할", director ? DirectorText : OperatorText);
            _state = AddRow("세션", TextOf(RoleSessionState.Idle));
            _others = AddRow("상대", CountTexts[0]);
            _cuts = AddRow("카메라 컷", director ? CutsHere : CutsByOperator);
            _average = AddRow(director ? "원격 지연 평균" : "컷 지연 평균", CleanupSection.NoValue);
            _max = AddRow(director ? "원격 지연 최대" : "컷 지연 최대", CleanupSection.NoValue);
            var caption = new Label(director
                ? "오퍼레이터 수신(t1) → 이 화면 렌더(t4) · 지연 표시와 같은 값"
                : "디렉터 컷 → 이 화면 송출 카메라 렌더(t4)");
            caption.AddToClassList("vl-caption");
            _box.Add(caption);
            root.Add(_box);
            _shownState = _shownOthers = _shownCuts = -1;
            _shownAverage = _shownMax = null;
            _nextLatency = 0f;
        }

        Label AddRow(string key, string value)
        {
            var row = new VisualElement();
            row.AddToClassList("vl-row");
            var keyLabel = new Label(key);
            keyLabel.AddToClassList("vl-key");
            var valueLabel = new Label(value);
            valueLabel.AddToClassList("vl-value");
            row.Add(keyLabel);
            row.Add(valueLabel);
            _box.Add(row);
            return valueLabel;
        }

        /// <summary>Brings the shown values up to date; latency at most every <see cref="RefreshInterval"/>. No allocation.</summary>
        public void Refresh()
        {
            if (_box == null || _session == null) return;

            var state = (int)_session.State;
            if (state != _shownState)
            {
                _state.text = StateTexts[state];
                _shownState = state;
            }
            var others = Math.Min(_session.OtherPlayers, MaxCountShown + 1);
            if (others != _shownOthers)
            {
                _others.text = CountTexts[others];
                _shownOthers = others;
            }
            if (!IsDirector)
            {
                var cuts = _session.CutLock.Locked ? 1 : 0;
                if (cuts != _shownCuts)
                {
                    _cuts.text = cuts == 1 ? CutsByDirector : CutsByOperator;
                    _shownCuts = cuts;
                }
            }

            if (Time.unscaledTime < _nextLatency && _shownAverage != null) return;
            _nextLatency = Time.unscaledTime + RefreshInterval;
            string average = CleanupSection.NoValue, max = CleanupSection.NoValue;
            if (IsDirector)
            {
                var stage = _session.Stage;
                if (_output == null && stage != null) stage.TryGetComponent(out _output);
                if (_output != null && _output.Latency.TryGetStats(MotionClock.Seconds, out var a, out var m, out _))
                {
                    average = CleanupSection.TextOf(a);
                    max = CleanupSection.TextOf(m);
                }
            }
            else if (_session.CutLatencyCount > 0)
            {
                average = CleanupSection.TextOf(_session.CutLatencyMean);
                max = CleanupSection.TextOf(_session.CutLatencyMax);
            }
            // 미리 만든 글만 쓴다. 같은 글이면 다시 넣지 않는다.
            if (!ReferenceEquals(average, _shownAverage))
            {
                _average.text = average;
                _shownAverage = average;
            }
            if (!ReferenceEquals(max, _shownMax))
            {
                _max.text = max;
                _shownMax = max;
            }
        }

        void OnDestroy()
        {
            if (_panelSettings != null) Destroy(_panelSettings);
        }
    }
}
