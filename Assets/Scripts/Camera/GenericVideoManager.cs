using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

public sealed class GenericVideoManager : MonoBehaviour
{
    private readonly Dictionary<string, GenericVideoView> windows = new Dictionary<string, GenericVideoView>();
    private readonly Dictionary<string, Button> modeButtons = new Dictionary<string, Button>();
    private string host, mode = "head";
    private int port = 13579;
    private bool requested, applyingMode;
    private GameObject controls;
    private Material overlayMaterial;
    public bool Requested => requested;
    public event Action<bool> RequestedChanged;

    public void Connect(string address, int videoPort = 13579)
    {
        if (string.IsNullOrWhiteSpace(address) || videoPort < 1 || videoPort > 65535)
            throw new ArgumentException("A video host and valid port are required");
        bool endpointChanged = host != address.Trim() || port != videoPort;
        host = address.Trim(); port = videoPort;
        EnsureWindows();
        EnsureControls();
        if (endpointChanged)
        {
            applyingMode = true;
            foreach (var window in windows.Values) if (window.Requested) window.StopVideo();
            applyingMode = false;
        }
        requested = true;
        ApplyMode();
        RequestedChanged?.Invoke(true);
    }

    public void StopVideo()
    {
        requested = false;
        applyingMode = true;
        foreach (var window in windows.Values) if (window.Requested) window.StopVideo();
        applyingMode = false;
        if (controls != null) controls.SetActive(false);
        RequestedChanged?.Invoke(false);
    }

    public void SetMode(string selected)
    {
        if (selected != "all" && selected != "head")
            throw new ArgumentException("Unknown camera view mode");
        mode = selected;
        if (requested) ApplyMode();
    }

    private void EnsureWindows()
    {
        if (windows.Count != 0) return;
        foreach (string camera in new[] { "head", "left", "right" })
        {
            var child = new GameObject("Video " + camera);
            child.transform.SetParent(transform, false);
            var view = child.AddComponent<GenericVideoView>();
            string id = camera == "head" ? "head_rgb" : camera + "_wrist_rgb";
            string label = camera == "head" ? "头部" : camera == "left" ? "左腕" : "右腕";
            view.Configure(id, label, camera == "head" ? 30 : 15);
            view.RequestedChanged += OnWindowRequestedChanged;
            windows.Add(camera, view);
        }
    }

    private void ApplyMode()
    {
        applyingMode = true;
        try
        {
            foreach (var entry in windows)
            {
                bool visible = mode == "all" || entry.Key == mode;
                var view = entry.Value;
                if (!visible)
                {
                    if (view.Requested) view.StopVideo();
                    continue;
                }
                Vector2 offset = mode != "all" ? Vector2.zero : entry.Key == "head"
                    ? new Vector2(0, .15f) : new Vector2(entry.Key == "left" ? -.32f : .32f, -.42f);
                float scale = mode != "all" ? 1.15f : entry.Key == "head" ? .85f : .5f;
                view.SetLayoutProfile(mode == "all" ? "all" : "single", offset, scale);
                if (!view.Requested) view.Connect(host, port);
            }
        }
        finally { applyingMode = false; }
        controls.SetActive(true);
        RefreshButtons();
        Debug.Log($"GENERIC_VIDEO_MODE mode={mode} host={host}:{port}");
    }

    private void OnWindowRequestedChanged(bool enabled)
    {
        if (applyingMode) return;
        bool any = false;
        foreach (var view in windows.Values) any |= view.Requested;
        requested = any;
        if (controls != null) controls.SetActive(any);
        RefreshButtons();
        RequestedChanged?.Invoke(any);
    }

    private void RefreshButtons()
    {
        int active = 0;
        foreach (var view in windows.Values) if (view.Requested) active++;
        foreach (var entry in modeButtons)
        {
            bool selected = entry.Key == "all" ? active == 3 : active == 1 && windows[entry.Key].Requested;
            entry.Value.image.color = selected ? new Color(.12f, .34f, .45f, 1) : new Color(.12f, .15f, .19f, 1);
        }
    }

    private void EnsureControls()
    {
        if (controls != null) return;
        controls = new GameObject("Camera view modes", typeof(RectTransform), typeof(Canvas), typeof(Image));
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
        controls.GetComponent<RectTransform>().sizeDelta = new Vector2(348, 72);
        controls.transform.localScale = Vector3.one * .001f;
        string[] modes = { "all", "head" };
        string[] labels = { "三路同看", "仅头部" };
        for (int index = 0; index < modes.Length; index++)
        {
            string selectedMode = modes[index];
            var control = new GameObject(labels[index], typeof(RectTransform), typeof(Image), typeof(Button));
            control.transform.SetParent(controls.transform, false);
            var rect = control.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(156, 56);
            rect.anchoredPosition = new Vector2((index - .5f) * 166, 0);
            var image = control.GetComponent<Image>(); image.material = overlayMaterial;
            var button = control.GetComponent<Button>(); button.targetGraphic = image;
            button.onClick.AddListener(() => SetMode(selectedMode));
            modeButtons.Add(selectedMode, button);
            var caption = new GameObject("Label", typeof(RectTransform), typeof(Text));
            caption.transform.SetParent(control.transform, false);
            var text = caption.GetComponent<Text>(); text.text = labels[index];
            text.font = GenericVideoView.ChineseFont; text.fontSize = 25;
            text.alignment = TextAnchor.MiddleCenter; text.color = Color.white;
            text.material = overlayMaterial; text.raycastTarget = false;
            text.rectTransform.anchorMin = Vector2.zero; text.rectTransform.anchorMax = Vector2.one;
            text.rectTransform.sizeDelta = Vector2.zero;
        }
        int uiLayer = LayerMask.NameToLayer("UI");
        foreach (Transform child in controls.GetComponentsInChildren<Transform>(true)) child.gameObject.layer = uiLayer;
    }

    private void LateUpdate()
    {
        if (controls == null || !controls.activeSelf || Camera.main == null) return;
        Transform head = Camera.main.transform;
        controls.transform.SetPositionAndRotation(head.position + head.forward * 1.28f
            + head.up * (mode == "all" ? -.20f : -.48f), head.rotation);
    }

    private void OnDestroy()
    {
        foreach (var view in windows.Values) view.RequestedChanged -= OnWindowRequestedChanged;
        if (controls != null) Destroy(controls);
        if (overlayMaterial != null) Destroy(overlayMaterial);
    }
}
