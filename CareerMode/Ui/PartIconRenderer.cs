using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SFS;
using SFS.Parts;
using SFS.Parts.Modules;
using UnityEngine;
using UnityEngine.UI;

namespace CareerMode.Ui
{
    /// <summary>
    /// Renders transparent PNG-style preview thumbnails of SFS VariantRefs using an isolated
    /// off-screen orthographic camera on a dedicated unused Unity layer after allowing 1 frame
    /// for procedural SFS meshes (PipeMesh, PolygonMesh, skins, colors) to generate.
    /// </summary>
    public static class PartIconRenderer
    {
        private const int IconSize = 160;
        private static readonly Vector3 IsolatedPos = new Vector3(0f, 50000f, 0f);
        private const BindingFlags AnyFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private static readonly Dictionary<string, Texture2D> Cache = new Dictionary<string, Texture2D>();
        private static readonly HashSet<string> FailedKeys = new HashSet<string>();
        private static readonly Dictionary<string, List<PendingTarget>> PendingRequests = new Dictionary<string, List<PendingTarget>>();

        private static MethodInfo createPartMethod;
        private static bool createMethodResolved;
        private static RenderRunner runner;

        private struct PendingTarget
        {
            public RawImage Image;
            public GameObject FallbackLabel;
        }

        public static Texture2D TryGetCached(VariantRef variant)
        {
            if (variant == null) return null;
            string key = GetKey(variant);
            if (string.IsNullOrEmpty(key)) return null;
            Texture2D cached;
            if (Cache.TryGetValue(key, out cached) && cached != null)
                return cached;
            return null;
        }

        public static void RequestRender(VariantRef variant, RawImage targetImage, GameObject fallbackLabel)
        {
            if (variant == null || targetImage == null) return;

            string key = GetKey(variant);
            if (string.IsNullOrEmpty(key)) return;

            Texture2D cached;
            if (Cache.TryGetValue(key, out cached) && cached != null)
            {
                ApplyTextureToTarget(cached, targetImage, fallbackLabel);
                return;
            }

            if (FailedKeys.Contains(key))
                return;

            List<PendingTarget> list;
            bool alreadyQueued = PendingRequests.TryGetValue(key, out list);
            if (!alreadyQueued)
            {
                list = new List<PendingTarget>();
                PendingRequests[key] = list;
            }
            list.Add(new PendingTarget { Image = targetImage, FallbackLabel = fallbackLabel });

            if (!alreadyQueued)
            {
                EnsureRunner();
                if (runner != null)
                    runner.StartCoroutine(RenderVariantCoroutine(variant, key));
            }
        }

        private static string GetKey(VariantRef variant)
        {
            try { return variant.GetNameID(); }
            catch { return null; }
        }

        private static void EnsureRunner()
        {
            if (runner != null) return;
            GameObject go = new GameObject("CareerMode_IconRenderRunner");
            go.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(go);
            runner = go.AddComponent<RenderRunner>();
        }

        private static void ApplyTextureToTarget(Texture2D tex, RawImage img, GameObject fallback)
        {
            if (img == null || tex == null) return;
            img.texture = tex;
            img.color = Color.white;
            img.enabled = true;
            if (fallback != null)
                fallback.SetActive(false);
        }

        private static Part SpawnPartSafe(VariantRef variant)
        {
            if (Base.partsLoader == null || variant == null) return null;

            if (!createMethodResolved)
            {
                createMethodResolved = true;
                createPartMethod = AccessTools.Method(
                    typeof(PartsLoader),
                    nameof(PartsLoader.CreatePart),
                    new[] { typeof(VariantRef), typeof(bool) });
            }

            if (createPartMethod != null)
            {
                object target = createPartMethod.IsStatic ? null : Base.partsLoader;
                Part p = createPartMethod.Invoke(target, new object[] { variant, true }) as Part;
                if (p == null)
                    p = createPartMethod.Invoke(target, new object[] { variant, false }) as Part;
                return p;
            }

            return null;
        }

        private static int PickIsolatedLayer()
        {
            var used = new HashSet<int>();
            foreach (Renderer r in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (r != null && r.gameObject != null)
                    used.Add(r.gameObject.layer);
            }

            for (int layer = 31; layer >= 24; layer--)
            {
                if (!used.Contains(layer))
                    return layer;
            }
            return 31;
        }

        private static void SetLayerRecursive(GameObject root, int layer)
        {
            if (root == null) return;
            root.layer = layer;
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child != null && child.gameObject != null)
                    child.gameObject.layer = layer;
            }
        }

        private static void PreparePartForSnapshot(Part part, int renderLayer)
        {
            if (part == null) return;

            part.gameObject.SetActive(true);
            part.transform.position = IsolatedPos;
            part.transform.rotation = Quaternion.identity;
            SetLayerRecursive(part.gameObject, renderLayer);

            foreach (Canvas c in part.GetComponentsInChildren<Canvas>(true))
                if (c != null) c.enabled = false;

            foreach (Component comp in part.GetComponentsInChildren<Component>(true))
            {
                if (comp == null) continue;
                string typeName = comp.GetType().Name;

                if (typeName.IndexOf("Audio", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    typeName.IndexOf("Collider", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    typeName.IndexOf("Particle", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (comp is Behaviour b) b.enabled = false;
                    else if (comp is Renderer pr) pr.enabled = false;
                }
                else if (typeName.IndexOf("Rigidbody", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    try
                    {
                        PropertyInfo sim = comp.GetType().GetProperty("simulated", AnyFlags);
                        if (sim != null && sim.CanWrite) sim.SetValue(comp, false, null);
                        PropertyInfo kin = comp.GetType().GetProperty("isKinematic", AnyFlags);
                        if (kin != null && kin.CanWrite) kin.SetValue(comp, true, null);
                    }
                    catch { }
                }
            }

            InvokeOptionalMethod(part, "Initialize_Part");
            foreach (Component comp in part.GetComponentsInChildren<Component>(true))
            {
                if (comp == null) continue;
                InvokeOptionalMethod(comp, "GenerateMesh");
            }
        }

        private static void InvokeOptionalMethod(object target, string methodName)
        {
            if (target == null) return;
            try
            {
                MethodInfo m = target.GetType().GetMethod(methodName, AnyFlags, null, Type.EmptyTypes, null);
                if (m != null) m.Invoke(target, null);
            }
            catch { }
        }

        private static IEnumerator RenderVariantCoroutine(VariantRef variant, string key)
        {
            Part part = null;
            int renderLayer = PickIsolatedLayer();

            try
            {
                part = SpawnPartSafe(variant);
                if (part != null)
                    PreparePartForSnapshot(part, renderLayer);
            }
            catch (Exception e)
            {
                Core.CareerLog.Warn("PartIconRenderer spawn failed for '" + key + "': " + e.Message);
            }

            if (part == null)
            {
                FinishRequest(key, null);
                yield break;
            }

            // Wait 1 frame so Unity executes Awake/OnEnable/Start on procedural BaseMesh/Skin/Color modules
            yield return null;

            GameObject camGo = null;
            RenderTexture rt = null;
            RenderTexture prevActive = RenderTexture.active;
            Texture2D resultTex = null;

            try
            {
                if (part == null || part.gameObject == null)
                {
                    FinishRequest(key, null);
                    yield break;
                }

                part.transform.position = IsolatedPos;
                part.transform.rotation = Quaternion.identity;
                SetLayerRecursive(part.gameObject, renderLayer);

                // Re-run mesh generation once after Start() for parts that depend on Start-initialized variables
                foreach (Component comp in part.GetComponentsInChildren<Component>(true))
                {
                    if (comp == null) continue;
                    InvokeOptionalMethod(comp, "GenerateMesh");
                }
                SetLayerRecursive(part.gameObject, renderLayer);

                Bounds bounds;
                if (!TryComputePartBounds(part, out bounds))
                {
                    FinishRequest(key, null);
                    yield break;
                }

                camGo = new GameObject("CareerMode_IconCam");
                camGo.hideFlags = HideFlags.HideAndDontSave;
                Camera cam = camGo.AddComponent<Camera>();
                cam.enabled = false;
                cam.orthographic = true;
                cam.orthographicSize = Mathf.Max(bounds.extents.x, bounds.extents.y, 0.25f) * 1.18f;
                cam.aspect = 1f;
                cam.nearClipPlane = 0.5f;
                cam.farClipPlane = 200f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                cam.cullingMask = 1 << renderLayer;
                cam.allowHDR = false;
                cam.allowMSAA = false;

                camGo.transform.position = new Vector3(bounds.center.x, bounds.center.y, bounds.center.z - 50f);
                camGo.transform.rotation = Quaternion.identity;

                rt = RenderTexture.GetTemporary(IconSize, IconSize, 16, RenderTextureFormat.ARGB32);
                cam.targetTexture = rt;
                RenderTexture.active = rt;
                GL.Clear(true, true, new Color(0f, 0f, 0f, 0f));
                cam.Render();

                Texture2D tex = new Texture2D(IconSize, IconSize, TextureFormat.RGBA32, false);
                tex.name = "PartIcon_" + key;
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                tex.ReadPixels(new Rect(0, 0, IconSize, IconSize), 0, 0);
                tex.Apply(false, true);
                resultTex = tex;
            }
            catch (Exception e)
            {
                Core.CareerLog.Warn("PartIconRenderer failed for '" + key + "': " + e.Message);
                resultTex = null;
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (camGo != null)
                {
                    Camera cam = camGo.GetComponent<Camera>();
                    if (cam != null) cam.targetTexture = null;
                    UnityEngine.Object.DestroyImmediate(camGo);
                }
                if (rt != null)
                    RenderTexture.ReleaseTemporary(rt);
                if (part != null && part.gameObject != null)
                    UnityEngine.Object.DestroyImmediate(part.gameObject);
            }

            FinishRequest(key, resultTex);
        }

        private static void FinishRequest(string key, Texture2D tex)
        {
            if (tex != null)
                Cache[key] = tex;
            else
                FailedKeys.Add(key);

            List<PendingTarget> list;
            if (PendingRequests.TryGetValue(key, out list))
            {
                PendingRequests.Remove(key);
                if (tex != null)
                {
                    foreach (PendingTarget pt in list)
                        ApplyTextureToTarget(tex, pt.Image, pt.FallbackLabel);
                }
            }
        }

        private static bool TryComputePartBounds(Part part, out Bounds bounds)
        {
            bounds = default(Bounds);
            bool hasBounds = TryAccumulateBounds(part, includeInactive: false, out bounds);
            if (!hasBounds)
                hasBounds = TryAccumulateBounds(part, includeInactive: true, out bounds);
            return hasBounds;
        }

        private static bool TryAccumulateBounds(Part part, bool includeInactive, out Bounds bounds)
        {
            bounds = default(Bounds);
            bool hasBounds = false;

            foreach (Renderer r in part.GetComponentsInChildren<Renderer>(includeInactive))
            {
                if (r == null) continue;
                if (!includeInactive && !r.enabled) continue;
                if (!(r is MeshRenderer || r is SpriteRenderer)) continue;

                Bounds rb = default(Bounds);
                bool got = false;

                MeshFilter mf = r.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null && mf.sharedMesh.bounds.size.sqrMagnitude > 0.0001f)
                {
                    Bounds lb = mf.sharedMesh.bounds;
                    Vector3 min = lb.min;
                    Vector3 max = lb.max;
                    Matrix4x4 m = r.transform.localToWorldMatrix;
                    rb = new Bounds(m.MultiplyPoint3x4(lb.center), Vector3.zero);
                    for (int xi = 0; xi < 2; xi++)
                        for (int yi = 0; yi < 2; yi++)
                            for (int zi = 0; zi < 2; zi++)
                            {
                                Vector3 corner = new Vector3(xi == 0 ? min.x : max.x, yi == 0 ? min.y : max.y, zi == 0 ? min.z : max.z);
                                rb.Encapsulate(m.MultiplyPoint3x4(corner));
                            }
                    got = rb.size.sqrMagnitude > 0.0001f;
                }

                if (!got)
                {
                    rb = r.bounds;
                    got = rb.size.sqrMagnitude > 0.0001f;
                }

                if (!got) continue;

                if (!hasBounds)
                {
                    bounds = rb;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(rb);
                }
            }

            return hasBounds;
        }

        private class RenderRunner : MonoBehaviour { }
    }
}
