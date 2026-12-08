using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// T-08 demo: field picking without colliders. Every frame a grid of rays from the camera and a fan of rays from
    /// inside the tunnel cave are cast against the world's field; a marker sits on each hit, coloured by its normal
    /// (green faces up, red faces down such as the overhang's underside, yellow walls). The HUD shows the raycast cost.
    /// In Edit Mode select the <i>LPW Test Brush</i> tool (sample editor tool) to see the brush cursor follow the
    /// surface, including inside the cave and under the overhang.
    /// </summary>
    public sealed class T08PickingDemo : MonoBehaviour
    {
        private const int GridX = 12;
        private const int GridY = 7;
        private const int CaveRays = 24;
        private const int MarkerCount = GridX * GridY + CaveRays;

        [SerializeField] private WorldAuthoring _world;
        [SerializeField] private Vector3 _caveCenter = new Vector3(20f, 6f, 0f);

        private NativeScope _scope;
        private FieldRaycaster _raycaster;
        private Transform[] _markers;
        private MaterialPropertyBlock _block;
        private Renderer[] _renderers;
        private double _lastMs;
        private int _lastHits;

        /// <summary>World whose field is picked.</summary>
        public WorldAuthoring World { get => _world; set => _world = value; }

        private void Start()
        {
            _scope = new NativeScope("T08PickingDemo");
            _raycaster = new FieldRaycaster(_scope);
            _block = new MaterialPropertyBlock();
            _markers = new Transform[MarkerCount];
            _renderers = new Renderer[MarkerCount];
            for (int i = 0; i < MarkerCount; i++)
            {
                GameObject marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Destroy(marker.GetComponent<Collider>());
                marker.name = "Hit " + i;
                marker.transform.SetParent(transform, false);
                marker.transform.localScale = Vector3.one * 0.9f;
                marker.SetActive(false);
                _markers[i] = marker.transform;
                _renderers[i] = marker.GetComponent<Renderer>();
            }
        }

        private void Update()
        {
            AuthoringContext context = _world != null ? _world.Context : null;
            Camera cam = Camera.main;
            if (context == null || cam == null)
            {
                return;
            }

            var sw = Stopwatch.StartNew();
            int hits = 0;
            int index = 0;
            float sweep = Mathf.Sin(Time.time * 0.5f) * 0.02f;
            for (int y = 0; y < GridY; y++)
            {
                for (int x = 0; x < GridX; x++)
                {
                    var viewport = new Vector3((x + 0.5f) / GridX + sweep, (y + 0.5f) / GridY, 0f);
                    Ray ray = cam.ViewportPointToRay(viewport);
                    hits += Place(index++, context, ray.origin, ray.direction) ? 1 : 0;
                }
            }

            for (int i = 0; i < CaveRays; i++)
            {
                float a = (i + 0.5f) * (2f * math.PI / CaveRays) + Time.time * 0.2f;
                var dir = new float3(math.cos(a) * 0.3f, math.sin(a), math.cos(a) * 0.95f);
                hits += Place(index++, context, _caveCenter, dir) ? 1 : 0;
            }

            _lastMs = sw.Elapsed.TotalMilliseconds / MarkerCount;
            _lastHits = hits;
        }

        private bool Place(int index, AuthoringContext context, float3 origin, float3 direction)
        {
            bool hit = _raycaster.Raycast(context.Field, origin, direction, 2000f, context.Extent, out FieldHit result);
            Transform marker = _markers[index];
            marker.gameObject.SetActive(hit);
            if (hit)
            {
                marker.position = result.Position;
                Color color = result.Normal.y > 0.5f ? new Color(0.2f, 0.9f, 0.3f) : result.Normal.y < -0.5f ? new Color(1f, 0.2f, 0.2f) : new Color(1f, 0.85f, 0.1f);
                _block.SetColor("_BaseColor", color);
                _block.SetColor("_Color", color);
                _renderers[index].SetPropertyBlock(_block);
            }

            return hit;
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, 420, 70), GUI.skin.box);
            GUILayout.Label(_world == null || _world.Context == null
                ? "T-08 picking: waiting for the world to load..."
                : $"T-08 field picking: {_lastHits}/{MarkerCount} hits, {_lastMs:F3} ms per ray (no colliders)");
            GUILayout.Label("Green: faces up · Red: faces down (overhang) · Yellow: walls and cave");
            GUILayout.EndArea();
        }

        private void OnDestroy()
        {
            _raycaster?.Dispose();
            _scope?.Dispose();
        }
    }
}
