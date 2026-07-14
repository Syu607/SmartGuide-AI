using TMPro;
using UnityEngine;
using UnityEngine.UI;

public sealed class ARGuidanceRenderer : MonoBehaviour
{
    private ARManager _ar;
    private RiskManager _risk;
    private UIManager _ui;
    private SettingsManager _settings;

    private Image _screenTint;
    private Image[] _corridorZones;
    private TextMeshProUGUI _arrow;
    private TextMeshProUGUI _decisionText;

    private LineRenderer _pathLine;

    public void Wire(ARManager ar, RiskManager risk, UIManager ui, SettingsManager settings)
    {
        _ar = ar;
        _risk = risk;
        _ui = ui;
        _settings = settings;
    }

    private void OnEnable()
    {
        EnsureUi();
        EnsureWorldPath();
    }

    private void Update()
    {
        if (_risk == null || _ui == null)
            return;

        bool showOverlays = _settings == null || _settings.ShowGuidanceOverlays;
        bool showResearch = _settings == null || _settings.ShowResearchOverlays;

        if (!showOverlays)
        {
            if (_arrow != null) _arrow.gameObject.SetActive(false);
            if (_decisionText != null) _decisionText.gameObject.SetActive(false);
            SetCorridorZonesActive(false);
        }
        else
        {
            if (_arrow != null) _arrow.gameObject.SetActive(true);
            if (_decisionText != null) _decisionText.gameObject.SetActive(showResearch);
            SetCorridorZonesActive(showResearch);
            UpdateArrow();
        }

        // Presentation: keep subtle tint only on High/Critical; Research/Dev: full guidance.
        UpdateTint();
        if (showResearch)
        {
            UpdateCorridors();
            UpdateWorldPath();
        }
        else if (_pathLine != null)
        {
            _pathLine.enabled = false;
        }
    }

    private void EnsureUi()
    {
        if (_ui == null || _ui.HudRoot == null)
            return;

        if (_screenTint == null)
        {
            var tintGo = new GameObject("RiskTint", typeof(RectTransform), typeof(Image));
            tintGo.transform.SetParent(_ui.HudRoot, false);
            var rt = (RectTransform)tintGo.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            _screenTint = tintGo.GetComponent<Image>();
            _screenTint.color = new Color(0, 0, 0, 0);
            _screenTint.raycastTarget = false;
        }

        if (_arrow == null)
        {
            var arrowGo = new GameObject("GuidanceArrow", typeof(RectTransform), typeof(TextMeshProUGUI));
            arrowGo.transform.SetParent(_ui.HudRoot, false);
            _arrow = arrowGo.GetComponent<TextMeshProUGUI>();
            _arrow.text = "➤";
            _arrow.fontSize = 120;
            _arrow.color = new Color(0.2f, 1f, 0.4f, 1f);
            _arrow.alignment = TextAlignmentOptions.Center;
            _arrow.raycastTarget = false;

            var rt = _arrow.rectTransform;
            rt.anchorMin = new Vector2(0.5f, 0.14f);
            rt.anchorMax = new Vector2(0.5f, 0.14f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(240, 240);
            rt.anchoredPosition = Vector2.zero;
        }

        if (_decisionText == null)
        {
            var textGo = new GameObject("NavigationDecision", typeof(RectTransform), typeof(TextMeshProUGUI));
            textGo.transform.SetParent(_ui.HudRoot, false);
            _decisionText = textGo.GetComponent<TextMeshProUGUI>();
            _decisionText.fontSize = 34;
            _decisionText.fontStyle = FontStyles.Bold;
            _decisionText.color = Color.white;
            _decisionText.alignment = TextAlignmentOptions.Center;
            _decisionText.raycastTarget = false;

            var rt = _decisionText.rectTransform;
            rt.anchorMin = new Vector2(0.5f, 0.24f);
            rt.anchorMax = new Vector2(0.5f, 0.24f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(900, 90);
            rt.anchoredPosition = Vector2.zero;
        }

        if (_corridorZones == null)
        {
            _corridorZones = new Image[3];
            for (int i = 0; i < _corridorZones.Length; i++)
            {
                var zoneGo = new GameObject("CorridorZone" + i, typeof(RectTransform), typeof(Image));
                zoneGo.transform.SetParent(_ui.HudRoot, false);
                zoneGo.transform.SetAsFirstSibling();

                var rt = (RectTransform)zoneGo.transform;
                rt.anchorMin = new Vector2(i / 3f, 0.18f);
                rt.anchorMax = new Vector2((i + 1) / 3f, 0.82f);
                rt.offsetMin = new Vector2(4, 0);
                rt.offsetMax = new Vector2(-4, 0);

                _corridorZones[i] = zoneGo.GetComponent<Image>();
                _corridorZones[i].raycastTarget = false;
                _corridorZones[i].color = new Color(0.2f, 1f, 0.4f, 0.05f);
            }
        }
    }

    private void EnsureWorldPath()
    {
        if (_pathLine != null)
            return;

        var go = new GameObject("SafePathLine", typeof(LineRenderer));
        go.transform.SetParent(transform, false);
        _pathLine = go.GetComponent<LineRenderer>();
        _pathLine.positionCount = 2;
        _pathLine.startWidth = 0.02f;
        _pathLine.endWidth = 0.02f;
        _pathLine.useWorldSpace = true;
        _pathLine.numCapVertices = 4;
        _pathLine.numCornerVertices = 4;
        _pathLine.material = new Material(Shader.Find("Sprites/Default"));
        _pathLine.startColor = new Color(0.2f, 1f, 0.4f, 0.8f);
        _pathLine.endColor = new Color(0.2f, 1f, 0.4f, 0.0f);
    }

    private void UpdateTint()
    {
        if (_screenTint == null)
            return;

        Color target = _risk.CurrentRiskLevel switch
        {
            RiskLevel.High => new Color(1f, 0f, 0f, 0.18f),
            RiskLevel.Medium => new Color(1f, 0.85f, 0f, 0.12f),
            _ => new Color(0f, 0f, 0f, 0f)
        };

        _screenTint.color = Color.Lerp(_screenTint.color, target, 0.25f);
    }

    private void UpdateArrow()
    {
        if (_arrow == null)
            return;

        float rotZ = 0f;
        Color color = new Color(0.2f, 1f, 0.4f, 1f);
        string arrow = "➤";

        if (_risk.CurrentRiskLevel == RiskLevel.High)
            color = new Color(1f, 0.2f, 0.2f, 1f);
        else if (_risk.CurrentRiskLevel == RiskLevel.Medium)
            color = new Color(1f, 0.85f, 0.2f, 1f);

        NavigationDecision decision = _risk.CurrentDecision;
        if (decision != null)
        {
            if (decision.action == NavigationAction.GoLeft)
                rotZ = -35f;
            else if (decision.action == NavigationAction.GoRight)
                rotZ = 35f;
            else if (decision.action == NavigationAction.Stop)
            {
                rotZ = 90f;
                arrow = "■";
            }
        }

        _arrow.text = arrow;
        _arrow.color = Color.Lerp(_arrow.color, color, 0.25f);
        _arrow.rectTransform.localEulerAngles = new Vector3(0, 0, rotZ);

        if (_decisionText != null && decision != null)
        {
            _decisionText.text = decision.ActionLabel;
            _decisionText.color = Color.Lerp(_decisionText.color, color, 0.25f);
        }
    }

    private void UpdateCorridors()
    {
        if (_corridorZones == null || _risk == null)
            return;

        NavigationDecision decision = _risk.CurrentDecision;
        float left = decision != null ? decision.leftScore01 : 0f;
        float center = decision != null ? decision.centerScore01 : 0f;
        float right = decision != null ? decision.rightScore01 : 0f;

        SetCorridorColor(0, left, decision != null && decision.safeCorridor == CorridorZone.Left);
        SetCorridorColor(1, center, decision != null && decision.safeCorridor == CorridorZone.Center);
        SetCorridorColor(2, right, decision != null && decision.safeCorridor == CorridorZone.Right);
    }

    private void SetCorridorColor(int index, float score, bool safe)
    {
        if (index < 0 || _corridorZones == null || index >= _corridorZones.Length || _corridorZones[index] == null)
            return;

        Color target;
        if (score >= 0.65f)
            target = new Color(1f, 0.05f, 0.05f, 0.18f);
        else if (score >= 0.35f)
            target = new Color(1f, 0.85f, 0.05f, 0.14f);
        else
            target = new Color(0.2f, 1f, 0.4f, safe ? 0.18f : 0.07f);

        _corridorZones[index].color = Color.Lerp(_corridorZones[index].color, target, 0.25f);
    }

    private void SetCorridorZonesActive(bool active)
    {
        if (_corridorZones == null)
            return;

        for (int i = 0; i < _corridorZones.Length; i++)
        {
            if (_corridorZones[i] != null && _corridorZones[i].gameObject.activeSelf != active)
                _corridorZones[i].gameObject.SetActive(active);
        }
    }

    private void UpdateWorldPath()
    {
        if (_pathLine == null || _ar == null || _ar.ArCamera == null)
            return;

        Transform cam = _ar.ArCamera.transform;
        Vector3 start = cam.position + cam.forward * 0.25f;
        Vector3 end = cam.position + cam.forward * 2.0f;

        if (_risk != null && _risk.CurrentDecision != null)
        {
            float steer = 0f;
            if (_risk.CurrentDecision.action == NavigationAction.GoLeft || _risk.CurrentDecision.safeCorridor == CorridorZone.Left)
                steer = -0.45f;
            else if (_risk.CurrentDecision.action == NavigationAction.GoRight || _risk.CurrentDecision.safeCorridor == CorridorZone.Right)
                steer = 0.45f;
            else if (_risk.CurrentDecision.action == NavigationAction.Stop)
                end = cam.position + cam.forward * 0.75f;

            end += cam.right * steer;
        }

        _pathLine.SetPosition(0, start);
        _pathLine.SetPosition(1, end);
    }
}

