using Orion.Assets;

namespace Orion.Editor;

public sealed partial class EditorApp
{
    // ================================================================== asset drag & drop
    public AssetEntry DragAsset { get; private set; }
    public bool DragActive { get; private set; }
    public bool DragDropped { get; private set; }
    AssetEntry _dragCandidate;
    Vector2 _dragStartPos;

    public void PrepareAssetDrag(AssetEntry entry, Vector2 mousePos)
    {
        _dragCandidate = entry;
        _dragStartPos = mousePos;
    }

    public void UpdateAssetDrag()
    {
        if (_dragCandidate == null) return;
        if (!Input.LeftDown && !Input.LeftReleased) { _dragCandidate = null; return; }
        if (!DragActive)
        {
            if (Input.LeftDown && Vector2.Distance(Input.MousePos, _dragStartPos) > 5f)
            {
                DragActive = true; DragAsset = _dragCandidate; DragDropped = false;
            }
            else if (Input.LeftReleased) _dragCandidate = null;
        }
    }

    public void EndAssetDragFrame()
    {
        if (DragActive && !Input.LeftDown)
        {
            DragActive = false; DragAsset = null; DragDropped = false; _dragCandidate = null;
        }
    }

    /// <summary>Drop target protocol: call with a rect; consumes the drop when the mouse is released inside it.</summary>
    public bool TryDrop(Rect r, out AssetEntry asset)
    {
        asset = DragAsset;
        if (!DragActive || DragDropped || asset == null) return false;
        if (!Input.LeftReleased || !r.Contains(Input.MousePos)) return false;
        DragDropped = true;
        return true;
    }

    /// <summary>Creates an undoable scene mutation while an asset is being dropped into the scene.</summary>
    public GameObject DropSpawnModel(AssetEntry asset, Vector3 position)
    {
        SetUndoLabel("Create " + asset.Name);
        var model = AssetDatabase.LoadModel(asset.Guid);
        if (model != null)
        {
            // imported glTF model: instantiate skinned mesh + bone hierarchy + animator with its default clip
            string clip = ModelInstance.PreferredClipGuid(asset.Guid, "Idle");
            float scale = ModelInstance.DefaultUniformScale(model);
            var instance = ModelInstance.Instantiate(Scene, asset.Guid, clip, position, Quaternion.Euler(0, 180, 0), scale, asset.Name);
            if (instance != null) { Scene.MarkChanged(); Select(instance); return instance; }
        }
        var go = Scene.CreateGameObject(asset.Name);
        go.AddComponent(new MeshFilter { MeshGuid = asset.Guid });
        go.AddComponent(new MeshRenderer());
        go.Transform.LocalPosition = position;
        Select(go);
        return go;
    }
}
