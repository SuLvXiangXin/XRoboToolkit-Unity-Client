using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// One toolbar, one independent receiver per selected camera. Never touches tracking.
public sealed class GenericVideoManager : MonoBehaviour
{
    [Serializable]
    private sealed class Catalog
    {
        public string[] available_cameras;
        public string default_camera, camera_id, codec;
        public int protocol;
    }

    private const int PageSize = 4;
    private readonly Dictionary<string, GenericVideoView> windows = new Dictionary<string, GenericVideoView>();
    private readonly List<string> ids = new List<string>();
    private readonly Button[] choices = new Button[PageSize];
    private string host;
    private int port, page;
    private bool requested, updating, initialized, paused;
    private GameObject controls;
    private Material overlayMaterial;
    private Button previous, next, refresh;
    private AndroidJavaObject discovery;
    private float nextPoll, retryAt;
    public bool Requested => requested;
    public event Action<bool> RequestedChanged;

    public void Connect(string address, int videoPort = 13579)
    {
        if (string.IsNullOrWhiteSpace(address) || videoPort < 1 || videoPort > 65535)
            throw new ArgumentException("A video host and valid port are required");
        if (requested) StopVideo();
        host = address.Trim();
        port = videoPort;
        EnsureControls();
        controls.SetActive(true);
        requested = true;
        initialized = false;
        page = 0;
        ids.Clear();
        RequestedChanged?.Invoke(true);
        Discover();
    }

    public void StopVideo()
    {
        requested = false;
        CancelDiscovery();
        updating = true;
        foreach (var view in windows.Values) if (view.Requested) view.StopVideo();
        updating = false;
        if (controls != null) controls.SetActive(false);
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
        RefreshButtons();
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
        retryAt = now + (success ? 15f : 3f);
        RefreshButtons();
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
        string first = catalog.default_camera ?? catalog.camera_id;
        if (!list.Contains(first)) first = list[0];
        var removed = new List<string>();
        foreach (string id in windows.Keys) if (!list.Contains(id)) removed.Add(id);
        foreach (string id in removed)
        {
            var view = windows[id];
            windows.Remove(id);
            view.RequestedChanged -= WindowChanged;
            StartCoroutine(view.Retire());
        }
        ids.Clear();
        ids.AddRange(list);
        if (!initialized)
        {
            initialized = true;
            page = ids.IndexOf(first) / PageSize;
            Toggle(first);
        }
        else Arrange();
        return true;
    }

    private void Toggle(string id)
    {
        if (!requested || !ids.Contains(id)) return;
        if (!windows.TryGetValue(id, out var view))
        {
            var child = new GameObject("Video " + id);
            child.transform.SetParent(transform, false);
            view = child.AddComponent<GenericVideoView>();
            view.Configure(id, id, 60); // The sender caps each camera individually.
            view.RequestedChanged += WindowChanged;
            windows.Add(id, view);
        }
        if (view.Requested) view.StopVideo();
        else view.Connect(host, port);
    }

    private void WindowChanged(bool enabled)
    {
        if (!updating && requested) Arrange();
    }

    private void Arrange()
    {
        var selected = new List<GenericVideoView>();
        foreach (string id in ids)
            if (windows.TryGetValue(id, out var view) && view.Requested) selected.Add(view);
        int count = selected.Count;
        if (count > 0)
        {
            int cols = Mathf.CeilToInt(Mathf.Sqrt(count));
            int rows = (count + cols - 1) / cols;
            float cellWidth = 1.66f / cols, cellHeight = 1.05f / rows;
            float scale = Mathf.Min(1.15f, Mathf.Min(cellWidth * .94f, cellHeight / .8f));
            for (int index = 0; index < count; index++)
            {
                int row = index / cols;
                int inRow = Mathf.Min(cols, count - row * cols);
                var offset = new Vector2((index % cols - (inRow - 1) * .5f) * cellWidth,
                    ((rows - 1) * .5f - row) * cellHeight);
                selected[index].SetLayoutProfile("grid-" + count + "-" + index, offset, scale);
            }
        }
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        int pages = Mathf.Max(1, (ids.Count + PageSize - 1) / PageSize);
        page = Mathf.Clamp(page, 0, pages - 1);
        previous.gameObject.SetActive(pages > 1);
        next.gameObject.SetActive(pages > 1);
        previous.interactable = page > 0;
        next.interactable = page + 1 < pages;
        SetLabel(refresh, discovery != null ? "查询中" : ids.Count == 0 ? "重试" : "刷新");
        for (int slot = 0; slot < PageSize; slot++)
        {
            int index = page * PageSize + slot;
            var button = choices[slot];
            button.gameObject.SetActive(index < ids.Count);
            if (index >= ids.Count) continue;
            string id = ids[index];
            bool active = windows.TryGetValue(id, out var view) && view.Requested;
            SetLabel(button, id);
            button.image.color = active ? new Color(.04f, .43f, .48f, 1) : new Color(.14f, .18f, .23f, 1);
        }
    }

    private static void SetLabel(Button button, string text)
    {
        button.GetComponentInChildren<Text>().text = text;
    }

    private Button MakeButton(string label, float x, float width, UnityEngine.Events.UnityAction click)
    {
        var control = new GameObject(label, typeof(RectTransform), typeof(Image), typeof(Button));
        control.transform.SetParent(controls.transform, false);
        var rect = control.GetComponent<RectTransform>();
        rect.sizeDelta = new Vector2(width, 58);
        rect.anchoredPosition = new Vector2(x, 0);
        var image = control.GetComponent<Image>();
        image.material = overlayMaterial;
        image.color = new Color(.17f, .22f, .29f, 1);
        var button = control.GetComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(click);
        var caption = new GameObject("Label", typeof(RectTransform), typeof(Text));
        caption.transform.SetParent(control.transform, false);
        var text = caption.GetComponent<Text>();
        text.text = label;
        text.font = GenericVideoView.ChineseFont;
        text.fontSize = 24;
        text.resizeTextForBestFit = true;
        text.resizeTextMinSize = 10;
        text.resizeTextMaxSize = 24;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.material = overlayMaterial;
        text.raycastTarget = false;
        text.rectTransform.anchorMin = Vector2.zero;
        text.rectTransform.anchorMax = Vector2.one;
        text.rectTransform.sizeDelta = new Vector2(-10, -4);
        return button;
    }

    private void EnsureControls()
    {
        if (controls != null) return;
        controls = new GameObject("Video channels", typeof(RectTransform), typeof(Canvas), typeof(Image));
        var canvas = controls.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 2000;
        canvas.worldCamera = Camera.main;
        var raycaster = controls.AddComponent<TrackedDeviceGraphicRaycaster>();
        raycaster.checkFor2DOcclusion = false;
        raycaster.checkFor3DOcclusion = false;
        overlayMaterial = new Material(Resources.Load<Shader>("GenericVideoOverlay"));
        controls.GetComponent<Image>().material = overlayMaterial;
        controls.GetComponent<Image>().color = new Color(.065f, .085f, .115f, .98f);
        controls.GetComponent<RectTransform>().sizeDelta = new Vector2(1160, 76);
        controls.transform.localScale = Vector3.one * .001f;
        previous = MakeButton("<", -538, 60, () => { page--; RefreshButtons(); });
        next = MakeButton(">", 418, 60, () => { page++; RefreshButtons(); });
        refresh = MakeButton("刷新", 514, 110, Discover);
        for (int slot = 0; slot < PageSize; slot++)
        {
            int captured = slot;
            choices[slot] = MakeButton("Channel", -393 + 222 * slot, 214, () => {
                int index = page * PageSize + captured;
                if (index < ids.Count) Toggle(ids[index]);
            });
        }
        foreach (Transform child in controls.GetComponentsInChildren<Transform>(true))
            child.gameObject.layer = LayerMask.NameToLayer("UI");
    }

    private void LateUpdate()
    {
        if (controls == null || !controls.activeSelf || Camera.main == null) return;
        Transform head = Camera.main.transform;
        controls.transform.SetPositionAndRotation(head.position + head.forward * 1.28f
            - head.up * .60f, head.rotation);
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
        foreach (var view in windows.Values) view.RequestedChanged -= WindowChanged;
        if (controls != null) Destroy(controls);
        if (overlayMaterial != null) Destroy(overlayMaterial);
    }
}
