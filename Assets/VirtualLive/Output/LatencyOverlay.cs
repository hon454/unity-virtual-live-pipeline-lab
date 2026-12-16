using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;

namespace VirtualLive.Output
{
    /// <summary>
    /// The latency box in the top-right corner of the screen. UI Toolkit; colors, spacing and the
    /// Noto Sans KR font come from the shared theme (Resources/VirtualLiveUI/Theme.tss, variables in
    /// Tokens.uss) that the operator console (M2) uses too. Shows only the average and maximum of
    /// t4 − t1 over the recent window; it adds no other function (ADR-0002).
    /// </summary>
    public sealed class LatencyOverlay : MonoBehaviour
    {
        public const string ThemeResource = "VirtualLiveUI/Theme";
        public const string NoValue = "—";
        public const float RefreshInterval = 0.25f;
        const int SortingOrder = 100;

        UIDocument _document;
        PanelSettings _panelSettings;
        VisualElement _box;
        Label _average;
        Label _max;
        Label _caption;
        float _nextRefresh;

        public string AverageText => _average?.text;
        public string MaxText => _max?.text;

        /// <summary>The box element (for tests).</summary>
        public VisualElement Box => _box;

        public PanelSettings PanelSettings => _panelSettings;

        public static LatencyOverlay Create(Transform parent)
        {
            var go = new GameObject("LatencyOverlay");
            go.SetActive(false);
            go.transform.SetParent(parent, false);

            var theme = Resources.Load<ThemeStyleSheet>(ThemeResource);
            if (theme == null) Debug.LogWarning($"[Output] UI theme Resources/{ThemeResource} not found; the overlay is unstyled.");
            var panel = ScriptableObject.CreateInstance<PanelSettings>();
            panel.name = "LatencyOverlayPanel";
            panel.hideFlags = HideFlags.DontSave;
            panel.themeStyleSheet = theme;
            panel.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            panel.referenceResolution = new Vector2Int(1920, 1080);
            panel.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            panel.match = 1f; // 높이 기준: 1080p에서 USS의 px 그대로
            panel.sortingOrder = SortingOrder;

            var overlay = go.AddComponent<LatencyOverlay>();
            overlay._panelSettings = panel;
            overlay._document = go.AddComponent<UIDocument>();
            overlay._document.panelSettings = panel;
            go.SetActive(true);
            overlay.EnsureTree();
            return overlay;
        }

        /// <summary>Updates the numbers at most every <see cref="RefreshInterval"/> seconds.</summary>
        public void Refresh(LatencyWindow latency, double now)
        {
            EnsureTree();
            if (_box == null || Time.unscaledTime < _nextRefresh) return;
            _nextRefresh = Time.unscaledTime + RefreshInterval;

            var has = latency.TryGetStats(now, out var average, out var max, out _);
            _average.text = has ? FormatMilliseconds(average) : NoValue;
            _max.text = has ? FormatMilliseconds(max) : NoValue;
            _box.EnableInClassList("vl-latency--idle", !has);
            _caption.text = $"최근 {latency.WindowSeconds.ToString("0.#", CultureInfo.InvariantCulture)}초 · 받은 프레임 기준";
        }

        public static string FormatMilliseconds(double seconds) =>
            (seconds * 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " ms";

        // UIDocument는 켜질 때 루트를 새로 만든다. 루트에 상자가 없으면 다시 붙인다.
        void EnsureTree()
        {
            if (_document == null) return;
            var root = _document.rootVisualElement;
            if (root == null) return;
            if (_box != null && _box.parent == root) return;

            root.pickingMode = PickingMode.Ignore;
            _box = new VisualElement { name = "latency", pickingMode = PickingMode.Ignore };
            _box.AddToClassList("vl-panel");
            _box.AddToClassList("vl-latency");

            var title = new Label("지연 t1→t4");
            title.AddToClassList("vl-title");
            _box.Add(title);
            _average = AddRow("평균");
            _max = AddRow("최대");
            _caption = new Label();
            _caption.AddToClassList("vl-caption");
            _box.Add(_caption);
            root.Add(_box);
            _nextRefresh = 0f;
        }

        Label AddRow(string key)
        {
            var row = new VisualElement();
            row.AddToClassList("vl-row");
            var keyLabel = new Label(key);
            keyLabel.AddToClassList("vl-key");
            var value = new Label(NoValue);
            value.AddToClassList("vl-value");
            row.Add(keyLabel);
            row.Add(value);
            _box.Add(row);
            return value;
        }

        void OnDestroy()
        {
            if (_panelSettings != null) Destroy(_panelSettings);
        }
    }
}
