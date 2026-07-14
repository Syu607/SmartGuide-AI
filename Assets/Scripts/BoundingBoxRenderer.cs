using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// Manages a pool of UI bounding boxes to visualize detections.
/// </summary>
public class BoundingBoxRenderer : MonoBehaviour
{
    [Header("UI References")]
    [Tooltip("The parent RectTransform where boxes will be drawn. Should be full-screen.")]
    public RectTransform detectionPanel;

    [Header("Style Settings")]
    [Tooltip("Color of the bounding box borders.")]
    public Color borderColor = Color.green;
    [Tooltip("Background color for the label text.")]
    public Color labelBgColor = new Color(0, 0, 0, 0.5f);
    [Tooltip("Color of the label text.")]
    public Color labelTextColor = Color.white;
    [Tooltip("Thickness of the box borders.")]
    public float borderThickness = 3f;

    [Header("Pooling")]
    [Tooltip("Initial number of boxes to create in the pool.")]
    public int poolSize = 20;

    private List<BoxElement> _boxPool = new List<BoxElement>();

    private class BoxElement
    {
        public GameObject root;
        public RectTransform rectTransform;
        public Image[] borders; // Top, Bottom, Left, Right
        public Image labelBg;
        public TextMeshProUGUI labelText;

        public void SetActive(bool active) => root.SetActive(active);
    }

    private void Awake()
    {
        if (detectionPanel == null)
            detectionPanel = GetComponent<RectTransform>();

        InitializePool();
    }

    private void InitializePool()
    {
        for (int i = 0; i < poolSize; i++)
        {
            _boxPool.Add(CreateBoxElement());
        }
    }

    private BoxElement CreateBoxElement()
    {
        GameObject boxObj = new GameObject("Box", typeof(RectTransform));
        boxObj.transform.SetParent(detectionPanel, false);
        RectTransform rt = boxObj.GetComponent<RectTransform>();
        
        // Anchor to bottom-left for easier positioning via pixel coords
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.zero;
        rt.pivot = new Vector2(0, 1); // Top-left pivot for the box itself

        // Create borders
        Image[] borders = new Image[4];
        borders[0] = CreateBorder(boxObj.transform, "Top", new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -borderThickness));
        borders[1] = CreateBorder(boxObj.transform, "Bottom", new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, borderThickness));
        borders[2] = CreateBorder(boxObj.transform, "Left", new Vector2(0, 0), new Vector2(0, 1), new Vector2(borderThickness, 0));
        borders[3] = CreateBorder(boxObj.transform, "Right", new Vector2(1, 0), new Vector2(1, 1), new Vector2(-borderThickness, 0));

        // Create Label Background
        GameObject labelBgObj = new GameObject("LabelBg", typeof(RectTransform), typeof(Image));
        labelBgObj.transform.SetParent(boxObj.transform, false);
        RectTransform labelBgRT = labelBgObj.GetComponent<RectTransform>();
        labelBgRT.anchorMin = new Vector2(0, 1);
        labelBgRT.anchorMax = new Vector2(0, 1);
        labelBgRT.pivot = new Vector2(0, 0);
        labelBgRT.anchoredPosition = Vector2.zero;
        labelBgRT.sizeDelta = new Vector2(100, 25);
        Image labelBgImg = labelBgObj.GetComponent<Image>();
        labelBgImg.color = labelBgColor;

        // Create Label Text
        GameObject labelTextObj = new GameObject("LabelText", typeof(RectTransform), typeof(TextMeshProUGUI));
        labelTextObj.transform.SetParent(labelBgObj.transform, false);
        RectTransform labelTextRT = labelTextObj.GetComponent<RectTransform>();
        labelTextRT.anchorMin = Vector2.zero;
        labelTextRT.anchorMax = Vector2.one;
        labelTextRT.sizeDelta = Vector2.zero;
        TextMeshProUGUI tmp = labelTextObj.GetComponent<TextMeshProUGUI>();
        tmp.fontSize = 14;
        tmp.color = labelTextColor;
        tmp.alignment = TextAlignmentOptions.Center;

        BoxElement element = new BoxElement
        {
            root = boxObj,
            rectTransform = rt,
            borders = borders,
            labelBg = labelBgImg,
            labelText = tmp
        };
        element.SetActive(false);
        return element;
    }

    private Image CreateBorder(Transform parent, string name, Vector2 anchorMin, Vector2 anchorMax, Vector2 sizeDelta)
    {
        GameObject borderObj = new GameObject(name, typeof(RectTransform), typeof(Image));
        borderObj.transform.SetParent(parent, false);
        RectTransform rt = borderObj.GetComponent<RectTransform>();
        rt.anchorMin = anchorMin;
        rt.anchorMax = anchorMax;
        rt.sizeDelta = sizeDelta;
        
        // If it's a horizontal border (Top/Bottom), use X stretching
        if (anchorMin.x != anchorMax.x) rt.anchoredPosition = new Vector2(0, sizeDelta.y / 2);
        // If it's a vertical border (Left/Right), use Y stretching
        else rt.anchoredPosition = new Vector2(sizeDelta.x / 2, 0);

        Image img = borderObj.GetComponent<Image>();
        img.color = borderColor;
        return img;
    }

    [Header("Focus Mode")]
    [Range(0.05f, 1f)]
    public float faintBoxAlpha = 0.28f;

    public void Render(List<Detection> detections) => RenderFocused(detections, 1);

    public void Clear()
    {
        for (int i = 0; i < _boxPool.Count; i++)
            _boxPool[i].SetActive(false);
    }

    /// <summary>
    /// Renders detections with the first <paramref name="focusedCount"/> at full opacity; others faint.
    /// </summary>
    public void RenderFocused(List<Detection> detections, int focusedCount)
    {
        if (detections == null)
        {
            Clear();
            return;
        }

        float panelWidth = detectionPanel.rect.width;
        float panelHeight = detectionPanel.rect.height;
        focusedCount = Mathf.Max(0, focusedCount);

        for (int i = 0; i < _boxPool.Count; i++)
        {
            if (i < detections.Count)
            {
                var d = detections[i];
                var box = _boxPool[i];
                bool focused = i < focusedCount;

                box.SetActive(true);
                ApplyBoxStyle(box, focused);

                float xMin = Mathf.Min(d.x1, d.x2);
                float xMax = Mathf.Max(d.x1, d.x2);
                float yMin = Mathf.Min(d.y1, d.y2);
                float yMax = Mathf.Max(d.y1, d.y2);

                float width = (xMax - xMin) * panelWidth;
                float height = (yMax - yMin) * panelHeight;

                float x = xMin * panelWidth;
                float yA = (1f - yMin) * panelHeight;
                float yB = yMax * panelHeight;
                float bottomA = yA - height;
                float bottomB = yB - height;

                float y = (bottomA >= -8f && yA <= panelHeight + 8f) ? yA : yB;

                box.rectTransform.anchoredPosition = new Vector2(x, y);
                box.rectTransform.sizeDelta = new Vector2(width, height);

                string id = d.trackId > 0 ? $" #{d.trackId}" : string.Empty;
                string friendly = ObjectLabelHelper.FriendlyName(d.label);
                box.labelText.text = focused
                    ? $"{friendly}{id} {(d.confidence * 100):0}%"
                    : friendly;
                box.labelBg.rectTransform.sizeDelta = new Vector2(box.labelText.preferredWidth + 10, 25);
            }
            else
            {
                _boxPool[i].SetActive(false);
            }
        }
    }

    private void ApplyBoxStyle(BoxElement box, bool focused)
    {
        float alpha = focused ? 1f : faintBoxAlpha;
        Color border = borderColor;
        border.a *= alpha;
        for (int b = 0; b < box.borders.Length; b++)
            box.borders[b].color = border;

        Color bg = labelBgColor;
        bg.a *= focused ? labelBgColor.a : faintBoxAlpha * 0.6f;
        box.labelBg.color = bg;

        Color text = labelTextColor;
        text.a *= alpha;
        box.labelText.color = text;
    }
}
