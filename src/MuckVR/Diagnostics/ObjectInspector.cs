using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using TMPro;

namespace MuckVR.Diagnostics
{
    /// <summary>
    /// Reusable inspection utilities. Everything here returns strings — the caller decides
    /// whether it goes into a Block, a dump, or a one-liner. These are the tools the dump
    /// commands and the visibility diagnostics are built from.
    /// </summary>
    public static class ObjectInspector
    {
        // ------------------------------------------------------------------ GameObject

        public static string Describe(GameObject go, bool includeChildren = false)
        {
            if (go == null) return "(null GameObject)";
            var sb = new StringBuilder();
            var t = go.transform;

            sb.AppendLine($"Object: {go.name}  (id={go.GetInstanceID()})");
            sb.AppendLine($"Path: {VRDiag.Path(t)}");
            sb.AppendLine($"ActiveSelf: {go.activeSelf}   ActiveInHierarchy: {go.activeInHierarchy}");
            sb.AppendLine($"Layer: {go.layer} ({LayerMask.LayerToName(go.layer)})   Tag: {SafeTag(go)}");
            sb.AppendLine($"World Pos: {VRDiag.V3(t.position)}   Rot: {VRDiag.Euler(t.rotation)}   LossyScale: {VRDiag.V3(t.lossyScale)}");
            sb.AppendLine($"Local Pos: {VRDiag.V3(t.localPosition)}   Rot: {VRDiag.Euler(t.localRotation)}   Scale: {VRDiag.V3(t.localScale)}");
            sb.AppendLine($"Parent: {(t.parent == null ? "(scene root)" : VRDiag.Path(t.parent))}");
            sb.AppendLine($"Children: {t.childCount}   Scene: {go.scene.name}");

            sb.AppendLine("Components:");
            foreach (var c in go.GetComponents<Component>())
            {
                if (c == null) { sb.AppendLine("  - <MISSING SCRIPT (null component)>"); continue; }
                string extra = c is Behaviour b ? (b.enabled ? "" : " [disabled]")
                             : c is Renderer r ? (r.enabled ? "" : " [disabled]") : "";
                sb.AppendLine($"  - {c.GetType().Name}{extra}");
            }

            if (includeChildren && t.childCount > 0)
            {
                sb.AppendLine("Hierarchy:");
                sb.AppendLine(VRDiag.Tree(t));
            }
            return sb.ToString().TrimEnd();
        }

        private static string SafeTag(GameObject go)
        {
            try { return go.tag; } catch { return "(untagged)"; }
        }

        // ------------------------------------------------------------------ Canvas

        public static string DescribeCanvas(Canvas c)
        {
            if (c == null) return "(null canvas)";
            var sb = new StringBuilder();
            var raycaster = c.GetComponent<GraphicRaycaster>();
            var group = c.GetComponentInParent<CanvasGroup>();

            sb.AppendLine($"Canvas: {c.name}  (id={c.GetInstanceID()})");
            sb.AppendLine($"Hierarchy: {VRDiag.Path(c.transform)}");
            sb.AppendLine($"Active: {c.gameObject.activeInHierarchy}   Enabled: {c.enabled}");
            sb.AppendLine($"Mode: {c.renderMode}   SortingLayer: {c.sortingLayerName} ({c.sortingOrder})");
            sb.AppendLine($"Event Camera: {(c.worldCamera == null ? "NULL  <-- world-space raycasts will fail without one" : c.worldCamera.name)}");
            sb.AppendLine($"GraphicRaycaster: {(raycaster == null ? "MISSING  <-- canvas is not clickable" : raycaster.enabled ? "Present" : "Present [disabled]")}");
            if (group != null)
                sb.AppendLine($"CanvasGroup: alpha={group.alpha:0.##}  interactable={group.interactable}  blocksRaycasts={group.blocksRaycasts}");
            else
                sb.AppendLine("CanvasGroup: none");
            sb.AppendLine($"Layer: {c.gameObject.layer} ({LayerMask.LayerToName(c.gameObject.layer)})");
            sb.AppendLine($"Position: {VRDiag.V3(c.transform.position)}   Rotation: {VRDiag.Euler(c.transform.rotation)}   Scale: {VRDiag.V3(c.transform.lossyScale)}");
            sb.AppendLine($"Graphics registered: {UnityEngine.UI.GraphicRegistry.GetGraphicsForCanvas(c)?.Count ?? 0}");
            return sb.ToString().TrimEnd();
        }

        // ------------------------------------------------------------------ Camera

        public static string DescribeCamera(Camera cam)
        {
            if (cam == null) return "(null camera)";
            var sb = new StringBuilder();
            sb.AppendLine($"Camera: {cam.name}  (id={cam.GetInstanceID()})  Enabled: {cam.enabled}");
            sb.AppendLine($"Path: {VRDiag.Path(cam.transform)}");
            sb.AppendLine($"Projection: {(cam.orthographic ? "Orthographic" : "Perspective")}   FOV: {cam.fieldOfView:0.#}   Clip: {cam.nearClipPlane:0.###} - {cam.farClipPlane:0.#}");
            sb.AppendLine($"Depth: {cam.depth}   ClearFlags: {cam.clearFlags}   CullingMask: 0x{cam.cullingMask:X8} [{MaskNames(cam.cullingMask)}]");
            sb.AppendLine($"TargetTexture: {(cam.targetTexture == null ? "none (backbuffer)" : $"{cam.targetTexture.name} {cam.targetTexture.width}x{cam.targetTexture.height}")}");
            sb.AppendLine($"StereoTargetEye: {cam.stereoTargetEye}   AudioListener: {(cam.GetComponent<AudioListener>() != null ? "yes" : "no")}");
            sb.AppendLine($"Position: {VRDiag.V3(cam.transform.position)}   Rotation: {VRDiag.Euler(cam.transform.rotation)}");
            sb.AppendLine($"IsMain: {cam == Camera.main}");
            return sb.ToString().TrimEnd();
        }

        /// <summary>Human-readable layer names for a culling mask (first few, for log brevity).</summary>
        public static string MaskNames(int mask)
        {
            if (mask == ~0) return "Everything";
            if (mask == 0) return "Nothing";
            var names = new List<string>();
            for (int i = 0; i < 32 && names.Count < 8; i++)
            {
                if ((mask & (1 << i)) == 0) continue;
                string n = LayerMask.LayerToName(i);
                names.Add(string.IsNullOrEmpty(n) ? i.ToString() : n);
            }
            return string.Join(", ", names.ToArray()) + (CountBits(mask) > 8 ? ", ..." : "");
        }

        private static int CountBits(int v) { int c = 0; while (v != 0) { c += v & 1; v = (int)((uint)v >> 1); } return c; }

        // ------------------------------------------------------------------ Rigidbody / physics

        public static string DescribeRigidbody(Rigidbody rb)
        {
            if (rb == null) return "(null rigidbody)";
            return $"Rigidbody: {rb.name} (id={rb.GetInstanceID()}) path='{VRDiag.Path(rb.transform)}'\n" +
                   $"  kinematic={rb.isKinematic} gravity={rb.useGravity} sleeping={rb.IsSleeping()} constraints={rb.constraints}\n" +
                   $"  mass={rb.mass:0.##} vel={VRDiag.V3(rb.velocity)} angVel={VRDiag.V3(rb.angularVelocity)}\n" +
                   $"  layer={rb.gameObject.layer} ({LayerMask.LayerToName(rb.gameObject.layer)})";
        }

        public static string DescribeCollider(Collider col)
        {
            if (col == null) return "(null collider)";
            return $"{col.GetType().Name}: {col.name} enabled={col.enabled} trigger={col.isTrigger} " +
                   $"layer={LayerMask.LayerToName(col.gameObject.layer)} path='{VRDiag.Path(col.transform)}'";
        }

        // ------------------------------------------------------------------ Visibility: WHY is this invisible?

        /// <summary>
        /// Walks the entire render-eligibility chain for a renderer and reports every check.
        /// The report ends with either "SHOULD BE VISIBLE" (all checks pass) or the list of
        /// failing reasons — the answer to "why can't I see this?"
        /// </summary>
        public static string ExplainVisibility(Renderer r, IList<Camera> cameras = null)
        {
            if (r == null) return "(null renderer)";
            var sb = new StringBuilder();
            var fails = new List<string>();
            var go = r.gameObject;

            sb.AppendLine($"Visibility analysis: {go.name} ({r.GetType().Name}, id={go.GetInstanceID()})");
            sb.AppendLine($"Path: {VRDiag.Path(go.transform)}");

            Check(sb, fails, "Renderer.enabled", r.enabled, "renderer component is disabled");
            Check(sb, fails, "GameObject.activeSelf", go.activeSelf, "GameObject itself is inactive");

            // Which ancestor deactivates it?
            if (!go.activeInHierarchy && go.activeSelf)
            {
                for (var p = go.transform.parent; p != null; p = p.parent)
                    if (!p.gameObject.activeSelf)
                    { fails.Add($"ancestor '{VRDiag.Path(p)}' is inactive"); sb.AppendLine($"  Inactive ancestor: {VRDiag.Path(p)}"); break; }
            }
            Check(sb, fails, "ActiveInHierarchy", go.activeInHierarchy, "deactivated via parent chain");

            // Scale collapse
            Vector3 s = go.transform.lossyScale;
            bool scaleOk = Mathf.Abs(s.x) > 1e-5f && Mathf.Abs(s.y) > 1e-5f && Mathf.Abs(s.z) > 1e-5f;
            Check(sb, fails, $"LossyScale {VRDiag.V3(s)}", scaleOk, "scale is ~zero on at least one axis (collapsed)");

            // Mesh / material
            if (r is MeshRenderer)
            {
                var mf = go.GetComponent<MeshFilter>();
                Check(sb, fails, "Mesh assigned", mf != null && mf.sharedMesh != null, "MeshFilter missing or sharedMesh is null");
            }
            else if (r is SkinnedMeshRenderer smr)
            {
                Check(sb, fails, "SkinnedMesh assigned", smr.sharedMesh != null, "sharedMesh is null");
                Check(sb, fails, "Root bone", smr.rootBone != null, "rootBone is null (skinned mesh may not pose/cull correctly)");
            }
            var mat = r.sharedMaterial;
            Check(sb, fails, "Material assigned", mat != null, "sharedMaterial is null (renders magenta or nothing)");
            if (mat != null && mat.HasProperty("_Color"))
            {
                Color c = mat.color;
                sb.AppendLine($"  Material: {mat.name} shader='{mat.shader?.name}' color a={c.a:0.##}");
                if (c.a < 0.01f) fails.Add("material alpha ~0 (fully transparent)");
            }

            // CanvasGroup alpha chain (for UI graphics under groups)
            foreach (var g in go.GetComponentsInParent<CanvasGroup>(true))
                if (g.alpha < 0.01f)
                { fails.Add($"CanvasGroup '{g.name}' alpha={g.alpha:0.##}"); sb.AppendLine($"  CanvasGroup alpha 0 at: {VRDiag.Path(g.transform)}"); }

            // Camera culling: does ANY enabled camera (or a VR eye render via the main camera)
            // include this layer, and is it in front of that camera within clip range?
            var cams = cameras ?? ActiveCameras();
            int layerBit = 1 << go.layer;
            bool anyCamSees = false;
            foreach (var cam in cams)
            {
                if (cam == null) continue;
                bool layerOk = (cam.cullingMask & layerBit) != 0;
                bool frustumOk = true;
                float dist = Vector3.Distance(cam.transform.position, r.bounds.center);
                if (layerOk)
                {
                    var planes = GeometryUtility.CalculateFrustumPlanes(cam);
                    frustumOk = GeometryUtility.TestPlanesAABB(planes, r.bounds);
                }
                sb.AppendLine($"  Camera '{cam.name}': layerInMask={layerOk} inFrustum={frustumOk} dist={dist:0.#} clip=[{cam.nearClipPlane:0.##},{cam.farClipPlane:0.#}]");
                if (layerOk && frustumOk && dist <= cam.farClipPlane) anyCamSees = true;
            }
            if (!anyCamSees)
                fails.Add($"no active camera culls-in layer {go.layer} ({LayerMask.LayerToName(go.layer)}) with the object in frustum/range");

            sb.AppendLine(fails.Count == 0
                ? "VERDICT: SHOULD BE VISIBLE (all checks pass — if it still isn't, suspect shader/render-queue or the manual VR eye render path)"
                : "VERDICT: NOT VISIBLE because: " + string.Join("; ", fails.ToArray()));
            return sb.ToString().TrimEnd();
        }

        private static void Check(StringBuilder sb, List<string> fails, string label, bool ok, string failReason)
        {
            sb.AppendLine($"  {label}: {(ok ? "OK" : "FAIL")}");
            if (!ok) fails.Add(failReason);
        }

        public static List<Camera> ActiveCameras()
        {
            var list = new List<Camera>();
            foreach (var cam in Object.FindObjectsOfType<Camera>())
                if (cam.enabled || cam == Camera.main) list.Add(cam);
            // The manual VR render borrows the main camera even when its automatic render is
            // neutered (cullingMask 0) - use the game culling mask semantics by including it always.
            if (Camera.main != null && !list.Contains(Camera.main)) list.Add(Camera.main);
            return list;
        }

        // ------------------------------------------------------------------ Bones / animator

        public static string DescribeAnimator(Animator a)
        {
            if (a == null) return "(null animator)";
            var sb = new StringBuilder();
            sb.AppendLine($"Animator: {a.name} enabled={a.enabled} human={a.isHuman} " +
                          $"controller={(a.runtimeAnimatorController != null ? a.runtimeAnimatorController.name : "NULL")} " +
                          $"speed={a.speed} culling={a.cullingMode}");
            try
            {
                for (int i = 0; i < a.layerCount; i++)
                {
                    var st = a.GetCurrentAnimatorStateInfo(i);
                    sb.AppendLine($"  Layer {i} '{a.GetLayerName(i)}': stateHash={st.fullPathHash} normTime={st.normalizedTime:0.##} speed={st.speed}");
                }
            }
            catch { sb.AppendLine("  (state info unavailable)"); }
            return sb.ToString().TrimEnd();
        }

        public static string BoneReport(Transform bone, string label)
        {
            if (bone == null) return $"{label}: MISSING";
            return $"{label}: '{bone.name}' pos={VRDiag.V3(bone.position)} rot={VRDiag.Euler(bone.rotation)} " +
                   $"localScale={VRDiag.V3(bone.localScale)} active={bone.gameObject.activeInHierarchy}";
        }

        // ------------------------------------------------------------------ Scene-wide finders (used by dumps)

        public static string DumpAll<T>(string title, System.Func<T, string> describe, bool includeInactive = false) where T : Object
        {
            var items = Object.FindObjectsOfType<T>();
            var sb = new StringBuilder();
            sb.AppendLine($"{title}: {items.Length} found");
            sb.AppendLine(new string('-', 60));
            foreach (var i in items)
            {
                sb.AppendLine(describe(i));
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }

        public static string DumpSceneHierarchy()
        {
            var sb = new StringBuilder();
            var scene = SceneManager.GetActiveScene();
            sb.AppendLine($"Scene '{scene.name}' root objects:");
            foreach (var root in scene.GetRootGameObjects())
                sb.AppendLine(VRDiag.Tree(root.transform, maxDepth: 6));

            sb.AppendLine();
            sb.AppendLine("DontDestroyOnLoad objects:");
            foreach (var root in GetDontDestroyOnLoadRoots())
                sb.AppendLine(VRDiag.Tree(root.transform, maxDepth: 4));
            return sb.ToString().TrimEnd();
        }

        public static List<GameObject> GetDontDestroyOnLoadRoots()
        {
            // The DDOL scene can't be queried directly; a throwaway probe object tells us
            // which scene it is, then we enumerate that scene's roots.
            var probe = new GameObject("DDOL_Probe");
            Object.DontDestroyOnLoad(probe);
            var roots = new List<GameObject>();
            foreach (var go in probe.scene.GetRootGameObjects())
                if (go != probe) roots.Add(go);
            Object.Destroy(probe);
            return roots;
        }

        public static string DescribeEventSystems()
        {
            var systems = Object.FindObjectsOfType<EventSystem>();
            var sb = new StringBuilder();
            sb.AppendLine($"EventSystems: {systems.Length} found{(systems.Length == 0 ? "  <-- NO EVENTSYSTEM: no UI events can fire at all" : "")}{(systems.Length > 1 ? "  <-- MULTIPLE: only one processes input" : "")}");
            foreach (var es in systems)
            {
                sb.AppendLine($"  EventSystem '{es.name}' current={(EventSystem.current == es)} path='{VRDiag.Path(es.transform)}'");
                foreach (var module in es.GetComponents<BaseInputModule>())
                    sb.AppendLine($"    InputModule: {module.GetType().Name} enabled={module.enabled}" +
                                  (module is VRPointerInputModule ? "  <-- VR pointer" : ""));
                sb.AppendLine($"    currentSelected: {(es.currentSelectedGameObject != null ? VRDiag.Path(es.currentSelectedGameObject.transform) : "none")}");
            }
            return sb.ToString().TrimEnd();
        }
    }
}
