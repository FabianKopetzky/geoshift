using LowPolyWorldbuilder.Core;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// T-01 demo: shows the four core noise functions side by side as slices through 3D noise, computed in a Burst job.
    /// Change the seed, scale and slice depth, or enable animation to scroll through the third dimension.
    /// The same seed always produces the same pictures (determinism).
    /// </summary>
    public sealed class T01NoisePreview : MonoBehaviour
    {
        private const int Size = 256;

        [SerializeField] private uint _seed = 1337;
        [SerializeField] private float _scale = 0.03f;
        [SerializeField] private float _slice;
        [SerializeField] private bool _animate = true;

        private Texture2D _texture;
        private NativeArray<Color32> _pixels;
        private string _timing = "";

        [BurstCompile]
        private struct PreviewJob : IJobParallelFor
        {
            public NativeArray<Color32> Pixels;
            public uint Seed;
            public float Scale;
            public float Slice;

            public void Execute(int index)
            {
                int px = index % (Size * 2);
                int py = index / (Size * 2);
                int panel = (px / Size) + 2 * (py / Size);
                float3 p = new float3(px % Size, py % Size, Slice) * Scale;

                float v;
                switch (panel)
                {
                    case 0:
                        v = Noise.Fbm(p, Seed, 5) * 0.5f + 0.5f;
                        break;
                    case 1:
                        v = Noise.Ridged(p, Seed, 5);
                        break;
                    case 2:
                        v = math.saturate(Noise.Voronoi(p * 2f, Seed).F1);
                        break;
                    default:
                        v = Noise.Fbm(Noise.Warp(p, Seed, 2f, 0.5f), Seed + 1u, 5) * 0.5f + 0.5f;
                        break;
                }

                byte b = (byte)(math.saturate(v) * 255f);
                Pixels[index] = new Color32(b, b, b, 255);
            }
        }

        private void OnEnable()
        {
            _texture = new Texture2D(Size * 2, Size * 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            _pixels = new NativeArray<Color32>(Size * Size * 4, Allocator.Persistent);
        }

        private void OnDisable()
        {
            if (_pixels.IsCreated)
            {
                _pixels.Dispose();
            }

            Destroy(_texture);
        }

        private void Update()
        {
            if (_animate)
            {
                _slice += Time.deltaTime * 20f;
            }

            float start = Time.realtimeSinceStartup;
            new PreviewJob { Pixels = _pixels, Seed = _seed, Scale = _scale, Slice = _slice }.Schedule(_pixels.Length, 256).Complete();
            _texture.SetPixelData(_pixels, 0);
            _texture.Apply(false);
            _timing = ((Time.realtimeSinceStartup - start) * 1000f).ToString("F2") + " ms for " + _pixels.Length + " samples";
        }

        private void OnGUI()
        {
            const int side = 512;
            GUI.DrawTexture(new Rect(10, 10, side, side), _texture);
            GUI.Label(new Rect(14, 12, 200, 20), "Fbm (5 octaves)");
            GUI.Label(new Rect(14 + side / 2, 12, 200, 20), "Ridged");
            GUI.Label(new Rect(14, 12 + side / 2, 200, 20), "Voronoi F1");
            GUI.Label(new Rect(14 + side / 2, 12 + side / 2, 200, 20), "Domain-warped Fbm");

            GUILayout.BeginArea(new Rect(side + 20, 10, 300, 220), GUI.skin.box);
            GUILayout.Label("T-01 Core primitives: noise");
            GUILayout.Label("Seed: " + _seed);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Seed -1"))
            {
                _seed--;
            }

            if (GUILayout.Button("Seed +1"))
            {
                _seed++;
            }

            GUILayout.EndHorizontal();
            GUILayout.Label("Scale: " + _scale.ToString("F3"));
            _scale = GUILayout.HorizontalSlider(_scale, 0.005f, 0.1f);
            _animate = GUILayout.Toggle(_animate, "Animate slice (Z)");
            GUILayout.Label(_timing);
            GUILayout.EndArea();
        }
    }
}
