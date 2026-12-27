using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR.Interaction.Toolkit.UI;

/// <summary>Controller-ray dragging in the head's view plane; never samples pose SDK data.</summary>
public sealed class GenericVideoWindowHandle : MonoBehaviour,
    IPointerDownHandler, IPointerUpHandler, IInitializePotentialDragHandler, IDragHandler, IEndDragHandler
{
    public GenericVideoManager View;
    public bool Resize;
    private IUIInteractor controller;
    private XRUIInputModule module;
    private int pointerId;
    private Vector2 initialPointer, initialOffset;
    private float initialScale;

    public void OnInitializePotentialDrag(PointerEventData data) { data.useDragThreshold = false; }

    public void OnPointerDown(PointerEventData data)
    {
        if (View.ActiveHandle != null || data.button != PointerEventData.InputButton.Left ||
            !View.TryGetPointerPosition(data, out initialPointer)) return;
        if (data is TrackedDeviceEventData tracked)
        {
            module = tracked.currentInputModule as XRUIInputModule;
            controller = tracked.interactor;
            if (module == null || controller == null) return;
        }
        View.ActiveHandle = this;
        pointerId = data.pointerId;
        initialOffset = View.WindowOffset;
        initialScale = View.WindowScale;
    }

    public void OnDrag(PointerEventData data)
    {
        // Mouse drags still use the normal EventSystem path.
        if (View.ActiveHandle == this && controller == null && data.pointerId == pointerId &&
            View.TryGetPointerPosition(data, out Vector2 point)) Apply(point);
    }

    // Called after XRUIInputModule updates all controllers. With no UI hit, XRI
    // reports zero pointer delta and skips OnDrag, but the model still has a ray.
    internal void UpdateCapture()
    {
        if (controller == null) return;
        if (module == null || !module.isActiveAndEnabled ||
            !module.GetTrackedDeviceModel(controller, out var model) ||
            model.pointerId != pointerId || !model.select ||
            model.raycastPoints == null || model.raycastPoints.Count < 2)
        {
            Release();
            return;
        }
        if (View.TryProjectRay(model.raycastPoints, out var point)) Apply(point);
    }

    private void Apply(Vector2 point)
    {
        if (Resize)
        {
            Vector2 diagonal = initialPointer - initialOffset;
            if (diagonal.sqrMagnitude < .000001f) return;
            float factor = Vector2.Dot(point - initialOffset, diagonal) / diagonal.sqrMagnitude;
            View.SetWindowLayout(initialOffset, initialScale * factor);
        }
        else View.SetWindowLayout(initialOffset + point - initialPointer, initialScale);
    }

    public void OnPointerUp(PointerEventData data) { if (data.pointerId == pointerId) Release(); }
    public void OnEndDrag(PointerEventData data) { if (data.pointerId == pointerId) Release(); }
    private void OnApplicationPause(bool paused) { if (paused) Release(); }
    private void OnApplicationFocus(bool focused) { if (!focused) Release(); }
    private void OnDisable() { Release(); }

    private void Release()
    {
        if (View == null || View.ActiveHandle != this) return;
        View.ActiveHandle = null;
        module = null;
        controller = null;
        View.SaveWindowLayout();
    }
}
