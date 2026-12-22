using UnityEngine;

namespace TitanVT.Sea.Rendering
{
    internal static class SeaShaderIds
    {
        // Standard surface
        internal static readonly int Color = Shader.PropertyToID("_Color");
        internal static readonly int Glossiness = Shader.PropertyToID("_Glossiness");
        internal static readonly int Metallic = Shader.PropertyToID("_Metallic");
        internal static readonly int MainTex = Shader.PropertyToID("_MainTex");
        internal static readonly int BumpMap = Shader.PropertyToID("_BumpMap");
        internal static readonly int BumpScale = Shader.PropertyToID("_BumpScale");
        internal static readonly int DetailAlbedoMap = Shader.PropertyToID("_DetailAlbedoMap");
        internal static readonly int DetailNormalMap = Shader.PropertyToID("_DetailNormalMap");
        internal static readonly int DetailNormalMapScale = Shader.PropertyToID(
            "_DetailNormalMapScale");
        internal static readonly int UVSec = Shader.PropertyToID("_UVSec");

        // Sea refraction
        internal static readonly int Murk = Shader.PropertyToID("_Murk");
        internal static readonly int Broad = Shader.PropertyToID("_Broad");
        internal static readonly int Fine = Shader.PropertyToID("_Fine");
        internal static readonly int SwellUV = Shader.PropertyToID("_SwellUV");
        internal static readonly int Strength = Shader.PropertyToID("_Strength");
        internal static readonly int WaveA = Shader.PropertyToID("_WaveA");
        internal static readonly int WaveB = Shader.PropertyToID("_WaveB");

        // Stationeers world curvature
        internal static readonly int GlobalSphereStart = Shader.PropertyToID("_GlobalSphereStart");
        internal static readonly int GlobalSphereAmount = Shader.PropertyToID(
            "_GlobalSphereAmount");
        internal static readonly int GlobalSphereFoldStart = Shader.PropertyToID(
            "_GlobalSphereFoldStart");
        internal static readonly int GlobalSphereFold = Shader.PropertyToID("_GlobalSphereFold");
        internal static readonly int GlobalSphereLift = Shader.PropertyToID("_GlobalSphereLift");
    }
}
