// Golden-hour look from the BluWorld references (art-direction-lakeshore-premium-v1): low warm sun from the south-west,
// cool sky fill so shadows read blue-violet, warm horizon haze, gradient sky. No bloom: contrast comes from warm light vs cool shade.
// Built-in render pipeline. Add to the scene once; it finds the main directional light or makes one.
using UnityEngine;

namespace BluWorld.World
{
    [ExecuteAlways]
    public class BwGoldenHour : MonoBehaviour
    {
        [Header("Sun")]
        public Light sun;
        [Range(5, 60)] public float elevation = 24f;          // degrees above the horizon
        [Range(0, 360)] public float bearing = 235f;          // degrees from north, clockwise (235 = south-west)
        public Color sunColor = new Color(1.0f, 0.79f, 0.54f); // ~#FFC98A
        public float sunIntensity = 1.05f;   // with wall paints capped (BwGpuPack.MaxWallChannel) this keeps light walls off pure white
        [Range(0, 1)] public float shadowStrength = 0.72f;    // leaves room for the cool fill to show in shade
        [Header("Fill (ambient trilight)")]
        public Color skyFill = new Color(0.47f, 0.56f, 0.78f);      // cool blue from above
        public Color horizonFill = new Color(0.62f, 0.55f, 0.58f);  // violet-pink at eye level
        public Color groundFill = new Color(0.36f, 0.32f, 0.29f);   // warm bounce from below
        [Header("Haze")]
        public bool fog = true;
        public Color fogColor = new Color(0.84f, 0.74f, 0.76f);     // ~#D6B7CC horizon
        public float fogStart = 350f, fogEnd = 3200f;
        [Header("Sky")]
        public Material skyMaterial;   // BluWorld/SkyGradient; made at runtime when empty

        void OnEnable() { Apply(); }
        void OnValidate() { Apply(); }

        public void Apply()
        {
            if (sun == null) sun = RenderSettings.sun;
            if (sun == null) { var go = new GameObject("BwSun"); sun = go.AddComponent<Light>(); sun.type = LightType.Directional; }
            sun.transform.rotation = Quaternion.Euler(elevation, bearing - 180f, 0f);   // light travels away from the bearing
            sun.color = sunColor; sun.intensity = sunIntensity; sun.shadows = LightShadows.Soft; sun.shadowStrength = shadowStrength;
            RenderSettings.sun = sun;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = skyFill; RenderSettings.ambientEquatorColor = horizonFill; RenderSettings.ambientGroundColor = groundFill;
            RenderSettings.fog = fog; RenderSettings.fogMode = FogMode.Linear; RenderSettings.fogColor = fogColor;
            RenderSettings.fogStartDistance = fogStart; RenderSettings.fogEndDistance = fogEnd;
            if (skyMaterial == null) { var sh = Shader.Find("BluWorld/SkyGradient"); if (sh != null) skyMaterial = new Material(sh); }
            if (skyMaterial != null) { skyMaterial.SetVector("_SunDir", -sun.transform.forward); RenderSettings.skybox = skyMaterial; }
        }
    }
}
