using System;
using System.Collections;
using UnityEngine;

/// One decoded texture per camera, shared by all windows showing that topic.
public sealed class GenericVideoView : MonoBehaviour
{
    [Serializable] private class Format { public int width, height, fps; }
    private AndroidJavaObject receiver;
    private Texture2D texture;
    public Texture2D Picture { get; private set; }
    public string Status { get; private set; }
    private string cameraId, host;
    private int port;
    private int formatGeneration;
    private int videoFps = 30;
    private float nextPoll, nextStatus, rateStart;
    private int updates;
    private double maxFrameMs;
    private Coroutine transition;
    private bool requested, paused;

    public void Connect(string id, string address, int videoPort)
    {
        cameraId = id;
        host = address;
        port = videoPort;
        requested = true;
        BeginTransition();
    }

    public IEnumerator Retire()
    {
        requested = false;
        BeginTransition();
        while (transition != null) yield return null;
        Destroy(gameObject);
    }

    private void BeginTransition()
    {
        Picture = null;
        Status = "Connecting...";
        if (receiver != null) receiver.Call("requestStop");
        if (transition == null) transition = StartCoroutine(ChangeSession());
    }

    private IEnumerator ChangeSession()
    {
        // Yield first so StartCoroutine's returned handle cannot overwrite a completed transition.
        yield return null;
        if (receiver != null)
        {
            while (!receiver.Call<bool>("isStopped")) yield return null;
            receiver.Call("releaseTexture");
            receiver.Dispose(); receiver = null;
        }
        if (texture != null) { Destroy(texture); texture = null; }
        if (!paused && requested)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            receiver = new AndroidJavaObject("com.xrobotoolkit.video.GenericVideoReceiver");
            formatGeneration = 0;
            receiver.Call("startCamera", host, port, cameraId, 60);
#endif
        }
        transition = null;
    }

    private void Update()
    {
        if (!requested) return;
        float now = Time.realtimeSinceStartup;
        updates++;
        maxFrameMs = Math.Max(maxFrameMs, Time.unscaledDeltaTime * 1000.0);
        float elapsed = now - rateStart;
        if (elapsed >= 5)
        {
            string state = receiver == null ? "off" : receiver.Call<string>("getState");
            long displayed = receiver == null ? 0 : receiver.Call<long>("getDisplayedFrames");
            if (receiver != null) receiver.Call("reportUnity", updates / elapsed, maxFrameMs);
            Debug.Log($"GENERIC_VIDEO camera={cameraId} state={state} displayed={displayed} unity_hz={updates / elapsed:F1} max_frame_ms={maxFrameMs:F2}");
            updates = 0; maxFrameMs = 0; rateStart = now;
        }
        if (paused || receiver == null || transition != null) return;
        if (now >= nextPoll)
        {
            nextPoll = Mathf.Max(nextPoll + 1f / Mathf.Clamp(videoFps, 1, 60), now);
            int generation = receiver.Call<int>("getFormatGeneration");
            if (generation != formatGeneration)
            {
                Format format = JsonUtility.FromJson<Format>(receiver.Call<string>("getFormat"));
                if (format.width < 16 || format.height < 16 || format.width > 4096 || format.height > 4096)
                { BeginTransition(); return; }
                receiver.Call("releaseTexture");
                if (texture != null) Destroy(texture);
                texture = new Texture2D(format.width, format.height, TextureFormat.RGB24, false, false);
                Picture = null;
                nextStatus = 0;
                receiver.Call("prepareTexture", (int)texture.GetNativeTexturePtr(), format.width, format.height, generation);
                formatGeneration = generation;
                videoFps = format.fps;
            }
        }
        // Poll the cheap coalesced flag each Unity frame. Polling at exactly the
        // source rate aliases with network jitter and unnecessarily drops frames.
        // A GL blit happens only for a new decoded frame, at most once per Update.
        if (texture != null && receiver.Call<bool>("updateTexture"))
        {
            GL.InvalidateState();
            Picture = texture;
        }
        if (now >= nextStatus)
        {
            nextStatus = now + .2f;
            long age = receiver.Call<long>("getDisplayAgeMs");
            string state = receiver.Call<string>("getState");
            if (state != "playing" || age < 0 || age >= 500) Picture = null;
            Status = state == "connecting" ? "Connecting..." : state == "configuring" ? "Preparing video..." : "Waiting for video...";
        }
    }

    private void OnApplicationPause(bool value)
    {
        paused = value;
        if (requested) BeginTransition();
    }

    private void OnDestroy()
    {
        if (receiver != null) receiver.Call("requestStop");
        if (texture != null) Destroy(texture);
    }
}
