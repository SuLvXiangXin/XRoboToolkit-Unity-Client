using System;
using System.Collections.Generic;
using UnityEngine.EventSystems;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// Fixed preview slots share a receiver for each visible camera. Never touches tracking.
public sealed class GenericVideoManager : MonoBehaviour
{
    [Serializable]
    private sealed class Catalog
    {
        public string[] available_cameras, topics;
        public string default_camera, camera_id, codec;
        public int protocol;
    }

    private const float WindowDistance = 1.3f;
    private float windowScale;
    private Vector2 windowOffset;
    public float WindowScale => windowScale;
    public Vector2 WindowOffset => windowOffset;
    private const string PreferencePrefix = "Preview.Panel.";
    public void SetWindowLayout(Vector2 offset, float scale)
    {
        windowScale = Mathf.Clamp(scale, .5f, 1.45f);
        // Bound movement so the controls remain within a comfortable field of view.
        windowOffset = new Vector2(Mathf.Clamp(offset.x, -.55f, .55f), Mathf.Clamp(offset.y, -.36f, .36f));
        if (panel != null) panel.transform.localScale = Vector3.one * (.001f * windowScale);
    }

    public void SaveWindowLayout()
    {
        PlayerPrefs.SetFloat(PreferencePrefix + "WindowScale", windowScale);
        PlayerPrefs.SetFloat(PreferencePrefix + "WindowX", windowOffset.x);
        PlayerPrefs.SetFloat(PreferencePrefix + "WindowY", windowOffset.y);
        PlayerPrefs.Save();
        Debug.Log($"GENERIC_VIDEO_WINDOW layout={layout} scale={windowScale:F2} x={windowOffset.x:F3} y={windowOffset.y:F3}");
    }

    // The move and resize handles share a single pointer capture.
    internal GenericVideoWindowHandle ActiveHandle { get; set; }

    public bool TryGetPointerPosition(PointerEventData data, out Vector2 position)
    {
        if (data is TrackedDeviceEventData tracked)
            return TryProjectRay(tracked.rayPoints, out position);
        position = default;
        if (Camera.main == null) return false;
        Transform head = Camera.main.transform;
        var plane = new Plane(head.forward, head.position + head.forward * WindowDistance);
        var ray = Camera.main.ScreenPointToRay(data.position);
        if (!plane.Raycast(ray, out float distance)) return false;
        var hit = ray.GetPoint(distance) - head.position;
        position = new Vector2(Vector3.Dot(hit, head.right), Vector3.Dot(hit, head.up));
        return true;
    }

    // Use the entire head-relative plane, including points outside the canvas.
    internal bool TryProjectRay(List<Vector3> points, out Vector2 position)
    {
        position = default;
        if (Camera.main == null || points == null) return false;
        Transform head = Camera.main.transform;
        var plane = new Plane(head.forward, head.position + head.forward * WindowDistance);
        for (int i = 1; i < points.Count; i++)
        {
            Vector3 from = points[i - 1];
            Vector3 delta = points[i] - from;
            if (delta.sqrMagnitude < .000001f) continue;
            var ray = new Ray(from, delta.normalized);
            if (!plane.Raycast(ray, out float distance) || distance > delta.magnitude) continue;
            var hit = ray.GetPoint(distance) - head.position;
            position = new Vector2(Vector3.Dot(hit, head.right), Vector3.Dot(hit, head.up));
            return true;
        }
        return false;
    }

    private sealed class Slot
    {
        public RectTransform frame;
        public RawImage image;
        public Button source, promote;
        public Text status, number;
        public GenericVideoView stream;
        public Vector2 bounds;
        public string id;
    }

    private static readonly string[] Names = { "Single", "Picture in picture", "Double picture in picture",
        "Split", "One plus two", "Grid" };
    private static readonly int[] Counts = { 1, 2, 3, 2, 3, 4 };
    private static readonly Color Ink = new Color(.196f, .196f, .196f, 1);
    private static readonly Color Card = new Color(.285f, .285f, .285f, 1);
    private static readonly Color Background = new Color(.16f, .16f, .16f, 1);
    private static readonly Color Active = new Color(.20f, .83f, .28f, 1);
    private readonly Image[] markers = new Image[Names.Length];
    private Font font;
    private Sprite controlSprite;
    private ColorBlock controlColors;

    // Reuse Remote Vision's skin while keeping the preview on its own world canvas.
    public void SetStyle(Font labelFont, Sprite buttonSprite, ColorBlock colors)
    {
        font = labelFont;
        controlSprite = buttonSprite;
        controlColors = colors;
    }

    private const int PageSize = 5;
    // Outside the camera ID alphabet. An empty preference means first use.
    private const string Cleared = "!";
    private readonly Dictionary<string, GenericVideoView> streams = new Dictionary<string, GenericVideoView>();
    private readonly List<string> ids = new List<string>();
    private readonly List<string> topics = new List<string>();
    private readonly Slot[] slots = { new Slot(), new Slot(), new Slot(), new Slot() };
    private readonly Button[] layouts = new Button[Names.Length], choices = new Button[PageSize];
    private string host;
    private int port, layout, page, editing = -1;
    private bool requested, paused;
    private GameObject panel, picker;
    private Material overlayMaterial, pictureMaterial;
    private Button previous, next, refresh;
    private Text heading, footer;
    private AndroidJavaObject discovery;
    private float nextPoll, retryAt;
    private string Key => $"Preview.{host}.{port}.";
    public bool Requested => requested;
    public event Action<bool> RequestedChanged;

    public void Connect(string address, int videoPort = 13579)
    {
        if (string.IsNullOrWhiteSpace(address) || videoPort < 1 || videoPort > 65535)
            throw new ArgumentException("A video host and valid port are required");
        if (requested) StopVideo();
        host = address.Trim();
        port = videoPort;
        EnsurePanel();
        panel.SetActive(true);
        SetWindowLayout(new Vector2(PlayerPrefs.GetFloat(PreferencePrefix + "WindowX", 0),
            PlayerPrefs.GetFloat(PreferencePrefix + "WindowY", 0)),
            PlayerPrefs.GetFloat(PreferencePrefix + "WindowScale", 1));
        layout = Mathf.Clamp(PlayerPrefs.GetInt(Key + "Layout", 0), 0, Names.Length - 1);
        for (int i = 0; i < slots.Length; i++)
            slots[i].id = PlayerPrefs.GetString(Key + i, "");
        ids.Clear();
        topics.Clear();
        requested = true;
        Arrange();
        RequestedChanged?.Invoke(true);
        Discover();
    }

    public void StopVideo()
    {
        requested = false;
        CancelDiscovery();
        ClosePicker();
        if (panel != null) panel.SetActive(false);
        foreach (var view in streams.Values) StartCoroutine(view.Retire());
        streams.Clear();
        foreach (var slot in slots) slot.stream = null;
        RequestedChanged?.Invoke(false);
    }

    private void CancelDiscovery()
    {
        if (discovery == null) return;
        discovery.Call("cancel");
        discovery.Dispose();
        discovery = null;
    }

    private void Discover()
    {
        if (!requested || paused || discovery != null) return;
#if UNITY_ANDROID && !UNITY_EDITOR
        discovery = new AndroidJavaObject("com.xrobotoolkit.video.GenericVideoReceiver$Discovery", host, port);
#endif
        nextPoll = 0;
        retryAt = float.PositiveInfinity;
        RefreshToolbar();
    }

    private void Update()
    {
        if (!requested || paused) return;
        float now = Time.realtimeSinceStartup;
        if (discovery == null)
        {
            if (now >= retryAt) Discover();
            return;
        }
        if (now < nextPoll) return;
        nextPoll = now + .12f;
        string payload = discovery.Call<string>("poll");
        if (payload == null) return;
        CancelDiscovery();
        bool success = false;
        try { success = ApplyCatalog(JsonUtility.FromJson<Catalog>(payload)); }
        catch (ArgumentException) { }
        retryAt = now + (success ? 10f : 3f);
        RefreshToolbar();
    }

    private bool ApplyCatalog(Catalog catalog)
    {
        if (catalog == null || catalog.protocol != 2 || catalog.codec != "jpeg" ||
            catalog.available_cameras == null || catalog.available_cameras.Length == 0) return false;
        var list = new List<string>();
        foreach (string id in catalog.available_cameras)
        {
            if (string.IsNullOrEmpty(id) || list.Contains(id)) return false;
            foreach (char c in id)
                if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9'
                      || c == '-' || c == '_' || c == '.')) return false;
            list.Add(id);
        }
        ids.Clear();
        ids.AddRange(list);
        topics.Clear();
        for (int i = 0; i < ids.Count; i++)
            topics.Add(catalog.topics != null && i < catalog.topics.Length &&
                !string.IsNullOrEmpty(catalog.topics[i]) ? catalog.topics[i] : ids[i]);
        string first = catalog.default_camera ?? catalog.camera_id;
        if (slots[0].id == "") slots[0].id = ids.Contains(first) ? first : ids[0];
        Arrange();
        if (editing >= 0) RefreshPicker();
        return true;
    }

    private void ChangeLayout(int index)
    {
        layout = index;
        PlayerPrefs.SetInt(Key + "Layout", layout);
        PlayerPrefs.Save();
        Arrange();
    }

    private void Choose(string id)
    {
        slots[editing].id = id;
        PlayerPrefs.SetString(Key + editing, id);
        PlayerPrefs.Save();
        ClosePicker();
        Arrange();
    }

    private void Promote(int index)
    {
        string old = slots[0].id;
        if (string.IsNullOrEmpty(slots[index].id) || slots[index].id == Cleared) return;
        slots[0].id = slots[index].id;
        slots[index].id = old;
        PlayerPrefs.SetString(Key + "0", slots[0].id);
        PlayerPrefs.SetString(Key + index, old);
        PlayerPrefs.Save();
        Arrange();
    }

    // Reconcile once for the whole panel so swapping two slots never drops a stream.
    private void Arrange()
    {
        int count = Counts[layout];
        var unused = new List<string>(streams.Keys);
        for (int i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            slot.frame.gameObject.SetActive(i < count);
            slot.stream = null;
            slot.image.texture = null;
            slot.image.enabled = false;
            if (i >= count) continue;
            Position(i, slot);
            string id = slot.id;
            int index = ids.IndexOf(id);
            bool empty = string.IsNullOrEmpty(id) || id == Cleared;
            slot.promote.gameObject.SetActive(i > 0 && !empty);
            string label = empty ? "Select topic" : index < 0 ? id : topics[index];
            // The menu always shows the full path, including for narrow insets.
            if (!empty && index >= 0 && slot.bounds.x < 850 && label.Length > 20)
            {
                const string suffix = "/image_raw/compressed";
                if (label.EndsWith(suffix)) label = label.Substring(0, label.Length - suffix.Length);
                if (label.StartsWith("/camera/")) label = label.Substring(8);
                if (label.Length > 23) label = "..." + label.Substring(label.Length - 20);
            }
            SetLabel(slot.source, label);
            slot.number.text = count == 1 ? "Topic" : (i + 1).ToString();
            if (index < 0)
            {
                slot.status.text = empty ? "Select a camera topic" : "Topic unavailable";
                continue;
            }
            unused.Remove(id);
            if (!streams.TryGetValue(id, out var view))
            {
                var child = new GameObject("Video " + id);
                child.transform.SetParent(transform, false);
                view = child.AddComponent<GenericVideoView>();
                streams.Add(id, view);
                view.Connect(id, host, port);
            }
            slot.stream = view;
        }
        foreach (string id in unused)
        {
            StartCoroutine(streams[id].Retire());
            streams.Remove(id);
        }
        RefreshToolbar();
    }

    private void Position(int i, Slot slot)
    {
        float x = 0, y = 0, w = 1452, h = 792;
        if ((layout == 1 || layout == 2) && i > 0)
        {
            w = 462; h = 314;
            x = layout == 2 && i == 1 ? -477 : 477;
            y = -221;
        }
        else if (layout == 3 || layout == 5)
        {
            w = 720;
            x = i % 2 == 0 ? -366 : 366;
            if (layout == 5) { h = 390; y = i < 2 ? 201 : -201; }
        }
        else if (layout == 4)
        {
            w = i == 0 ? 948 : 492;
            x = i == 0 ? -252 : 480;
            if (i != 0) { h = 390; y = i == 1 ? 201 : -201; }
        }
        Place(slot.frame, x, y - 14, w, h);
        float left = Counts[layout] == 1 ? 108 : 58;
        float reserved = i == 0 ? 0 : 136;
        float width = Mathf.Min(820, w - left - reserved - 20);
        Place(slot.number.rectTransform, -w / 2 + left / 2, h / 2 - 34, left - 6, 50);
        Place(slot.source.image.rectTransform, -w / 2 + left + width / 2, h / 2 - 34, width, 48);
        Place(slot.promote.image.rectTransform, w / 2 - 76, h / 2 - 34, 126, 48);
        slot.bounds = new Vector2(w - 12, h - 70);
        Place(slot.status.rectTransform, 0, -29, w - 20, 62);
    }

    private void RefreshToolbar()
    {
        for (int i = 0; i < layouts.Length; i++)
        {
            markers[i].enabled = i == layout;
            layouts[i].image.color = i == layout ? new Color(.79f, 1, .81f, 1) : Color.white;
        }
        SetLabel(refresh, discovery != null ? "Scanning" : ids.Count == 0 ? "Retry" : "Refresh");
        string cameras = ids.Count == 1 ? "1 camera" : $"{ids.Count} cameras";
        footer.text = $"{host}:{port}       " + (ids.Count > 0 ? cameras :
            discovery != null ? "Finding cameras..." : "No cameras found");
    }

    private void OpenPicker(int slot)
    {
        editing = slot;
        page = Mathf.Max(0, ids.IndexOf(slots[slot].id)) / PageSize;
        picker.SetActive(true);
        RefreshPicker();
        Discover();
    }

    private void ClosePicker()
    {
        editing = -1;
        if (picker != null) picker.SetActive(false);
    }

    private void RefreshPicker()
    {
        int pages = Mathf.Max(1, (ids.Count + PageSize - 1) / PageSize);
        page = Mathf.Clamp(page, 0, pages - 1);
        previous.interactable = page > 0;
        next.interactable = page + 1 < pages;
        heading.text = $"Camera {editing + 1}    /    Select topic" + (pages > 1 ? $"       {page + 1} / {pages}" : "");
        previous.gameObject.SetActive(pages > 1);
        next.gameObject.SetActive(pages > 1);
        for (int i = 0; i < choices.Length; i++)
        {
            int index = page * PageSize + i;
            choices[i].gameObject.SetActive(index < ids.Count);
            if (index >= ids.Count) continue;
            string id = ids[index];
            SetLabel(choices[i], topics[index] == id || id.StartsWith("ros.") ?
                topics[index] : id + "     " + topics[index]);
            choices[i].image.color = slots[editing].id == id ? new Color(.79f, 1, .81f, 1) : Color.white;
        }
    }

    private static void Place(RectTransform rect, float x, float y, float w, float h)
    {
        rect.sizeDelta = new Vector2(w, h);
        rect.anchoredPosition = new Vector2(x, y);
    }

    private Image Box(Transform parent, string name, Color color, float x, float y, float w, float h)
    {
        var obj = new GameObject(name, typeof(RectTransform), typeof(Image));
        obj.transform.SetParent(parent, false);
        var image = obj.GetComponent<Image>();
        image.sprite = controlSprite;
        image.type = Image.Type.Sliced;
        image.material = overlayMaterial;
        image.color = color;
        Place(image.rectTransform, x, y, w, h);
        return image;
    }

    private Text Label(Transform parent, string caption, int size)
    {
        var obj = new GameObject("Label", typeof(RectTransform), typeof(Text));
        obj.transform.SetParent(parent, false);
        var text = obj.GetComponent<Text>();
        text.text = caption;
        text.font = font;
        text.fontSize = size;
        text.resizeTextForBestFit = true;
        text.resizeTextMinSize = 12;
        text.resizeTextMaxSize = size;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.material = overlayMaterial;
        text.raycastTarget = false;
        text.rectTransform.anchorMin = Vector2.zero;
        text.rectTransform.anchorMax = Vector2.one;
        text.rectTransform.sizeDelta = new Vector2(-12, -4);
        return text;
    }

    private static void SetLabel(Button button, string caption)
    {
        button.GetComponentInChildren<Text>(true).text = caption;
    }

    private Button MakeButton(Transform parent, string caption, float x, float y, float w, float h,
                              UnityEngine.Events.UnityAction click)
    {
        var image = Box(parent, caption, Color.white, x, y, w, h);
        var button = image.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        button.colors = controlColors;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.onClick.AddListener(click);
        if (caption.Length > 0) Label(image.transform, caption, 25).color = Ink;
        return button;
    }

    // Non-interactive geometry keeps the whole parent button available to controller rays.
    private Image Mark(Transform parent, float x, float y, float w, float h, Color color, float angle = 0)
    {
        var mark = Box(parent, "Mark", color, x, y, w, h);
        mark.sprite = null;
        mark.type = Image.Type.Simple;
        mark.raycastTarget = false;
        if (angle != 0) mark.rectTransform.localRotation = Quaternion.Euler(0, 0, angle);
        return mark;
    }

    private void LayoutButton(Transform parent, int index)
    {
        float x = (index - 2.5f) * 99 - 18;
        var button = MakeButton(parent, "", x, 431, 86, 60, () => ChangeLayout(index));
        button.gameObject.name = Names[index];
        layouts[index] = button;
        var icon = button.transform;
        // The same left/right positions and proportions as the preview slots.
        if (index <= 2)
        {
            Mark(icon, 0, 0, 50, 34, Ink);
            for (int inset = 0; inset < index; inset++)
            {
                int side = inset == 0 ? 13 : -13;
                Mark(icon, side, -8, 19, 14, Color.white);
                Mark(icon, side, -8, 13, 8, Ink);
            }
        }
        else if (index == 3)
        {
            Mark(icon, -14, 0, 22, 34, Ink);
            Mark(icon, 14, 0, 22, 34, Ink);
        }
        else if (index == 4)
        {
            Mark(icon, -10, 0, 30, 34, Ink);
            Mark(icon, 18, 10, 14, 14, Ink);
            Mark(icon, 18, -10, 14, 14, Ink);
        }
        else
        {
            for (int i = 0; i < 4; i++) Mark(icon, i % 2 == 0 ? -14 : 14, i < 2 ? 10 : -10, 22, 14, Ink);
        }
        markers[index] = Mark(parent, x, 394, 76, 5, Active);
    }

    private void Handle(bool resize)
    {
        var bar = resize ? Box(panel.transform, "Resize", Background, 680, -445, 94, 60)
                         : Box(panel.transform, "Move", Background, -538, 431, 358, 64);
        if (resize)
        {
            for (int i = 0; i < 3; i++) Mark(bar.transform, 27 - i * 9, -13 + i * 9, 14 + i * 14, 4, Color.white, 45);
        }
        else
        {
            for (int i = 0; i < 6; i++) Mark(bar.transform, -162 + i % 2 * 12, 13 - i / 2 * 13, 5, 5, Color.white);
            var title = Label(bar.transform, "Camera Preview", 37);
            title.rectTransform.offsetMin = new Vector2(42, 0);
        }
        var drag = bar.gameObject.AddComponent<GenericVideoWindowHandle>();
        drag.View = this;
        drag.Resize = resize;
    }

    private void EnsurePanel()
    {
        if (panel != null) return;
        panel = new GameObject("Camera Preview", typeof(RectTransform), typeof(Canvas), typeof(Image));
        var canvas = panel.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 2000;
        canvas.worldCamera = Camera.main;
        var raycaster = panel.AddComponent<TrackedDeviceGraphicRaycaster>();
        raycaster.checkFor2DOcclusion = false;
        raycaster.checkFor3DOcclusion = false;
        overlayMaterial = new Material(Resources.Load<Shader>("GenericVideoOverlay"));
        pictureMaterial = new Material(overlayMaterial);
        pictureMaterial.SetFloat("_ForceOpaque", 1);
        panel.GetComponent<Image>().material = overlayMaterial;
        panel.GetComponent<Image>().color = Background;
        panel.GetComponent<RectTransform>().sizeDelta = new Vector2(1480, 960);
        Transform root = panel.transform;
        var frame = panel.GetComponent<Image>();
        frame.sprite = controlSprite;
        frame.type = Image.Type.Sliced;
        Handle(false);
        for (int i = 0; i < layouts.Length; i++) LayoutButton(root, i);
        refresh = MakeButton(root, "Refresh", 410, 431, 142, 56, Discover);
        MakeButton(root, "Reset", 554, 431, 122, 56, () => {
            SetWindowLayout(Vector2.zero, 1);
            SaveWindowLayout();
        });
        MakeButton(root, "X", 673, 431, 86, 56, StopVideo);
        Handle(true);
        footer = Label(Box(root, "Endpoint", Background, -55, -445, 1300, 50).transform, "", 23);
        footer.alignment = TextAnchor.MiddleLeft;

        for (int i = 0; i < slots.Length; i++)
        {
            int index = i;
            var slot = slots[i];
            slot.frame = Box(root, "Window " + (i + 1), Card, 0, 0, 1, 1).rectTransform;
            slot.number = Label(slot.frame, "", 26);
            slot.number.rectTransform.anchorMin = slot.number.rectTransform.anchorMax = new Vector2(.5f, .5f);
            slot.source = MakeButton(slot.frame, "Topic", 0, 0, 1, 1, () => OpenPicker(index));
            var caption = slot.source.GetComponentInChildren<Text>(true);
            caption.alignment = TextAnchor.MiddleLeft;
            caption.rectTransform.offsetMin = new Vector2(18, 2);
            caption.rectTransform.offsetMax = new Vector2(-55, -2);
            for (int j = 0; j < 2; j++)
            {
                var line = Mark(slot.source.transform, -34 + 11 * j, 0, 18, 4, Ink, j == 0 ? -45 : 45);
                line.rectTransform.anchorMin = line.rectTransform.anchorMax = new Vector2(1, .5f);
            }
            slot.promote = MakeButton(slot.frame, "Set Main", 0, 0, 1, 1, () => Promote(index));
            slot.status = Label(slot.frame, "", 24);
            slot.status.rectTransform.anchorMin = slot.status.rectTransform.anchorMax = new Vector2(.5f, .5f);
            var picture = new GameObject("Picture", typeof(RectTransform), typeof(RawImage));
            picture.transform.SetParent(slot.frame, false);
            slot.image = picture.GetComponent<RawImage>();
            slot.image.material = pictureMaterial;
            slot.image.enabled = false;
        }

        // One full-size topic menu keeps long ROS paths readable even in a small inset.
        picker = Box(root, "Topic picker", new Color(0, 0, 0, .66f), 0, 0, 1480, 960).gameObject;
        var menu = Box(picker.transform, "Sources", Card, 0, 0, 1120, 600).transform;
        heading = Label(Box(menu, "Heading", Card, 0, 248, 1050, 58).transform, "", 29);
        for (int i = 0; i < choices.Length; i++)
        {
            int row = i;
            choices[i] = MakeButton(menu, "Topic", 0, 166 - i * 80, 1050, 70, () => {
                int index = page * PageSize + row;
                if (index < ids.Count && editing >= 0) Choose(ids[index]);
            });
        }
        previous = MakeButton(menu, "Previous", -435, -244, 180, 64, () => { page--; RefreshPicker(); });
        next = MakeButton(menu, "Next", -240, -244, 180, 64, () => { page++; RefreshPicker(); });
        MakeButton(menu, "Clear", 210, -244, 200, 64, () => Choose(Cleared));
        MakeButton(menu, "Cancel", 425, -244, 200, 64, ClosePicker);
        ClosePicker();
        foreach (Transform child in panel.GetComponentsInChildren<Transform>(true))
            child.gameObject.layer = LayerMask.NameToLayer("UI");
    }

    private void LateUpdate()
    {
        if (!requested || Camera.main == null) return;
        if (ActiveHandle != null) ActiveHandle.UpdateCapture();
        Transform head = Camera.main.transform;
        panel.transform.SetPositionAndRotation(head.position + head.forward * WindowDistance
            + head.right * windowOffset.x + head.up * windowOffset.y, head.rotation);
        foreach (var slot in slots)
        {
            if (slot.stream == null) continue;
            var texture = slot.stream.Picture;
            if (texture == null)
            {
                slot.image.enabled = false;
                slot.status.text = slot.stream.Status;
                continue;
            }
            if (slot.image.texture != texture)
            {
                float scale = Mathf.Min(slot.bounds.x / texture.width, slot.bounds.y / texture.height);
                Place(slot.image.rectTransform, 0, -29, texture.width * scale, texture.height * scale);
                slot.image.texture = texture;
            }
            slot.status.text = "";
            slot.image.enabled = true;
        }
    }

    private void OnApplicationPause(bool value)
    {
        paused = value;
        if (paused) CancelDiscovery();
        else if (requested) Discover();
    }

    private void OnDestroy()
    {
        CancelDiscovery();
        if (panel != null) Destroy(panel);
        if (overlayMaterial != null) Destroy(overlayMaterial);
        if (pictureMaterial != null) Destroy(pictureMaterial);
    }
}
