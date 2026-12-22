using UnityEngine;
using UnityEngine.Rendering;

namespace TitanVT.Shared
{
    public static class ModShaders
    {
        private const string ResourceName = "TitanVT.Shaders";
        public const string SourceBlend = "_SrcBlend";
        public const string AlphaBlendKeyword = "_ALPHABLEND_ON";

        public static void SetTransparentBlend(Material material, float mode)
        {
            material.SetFloat("_Mode", mode);
            material.SetOverrideTag("RenderType", "Transparent");
            material.SetInt(SourceBlend, (int)BlendMode.SrcAlpha);
            material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            material.SetInt("_ZWrite", 0);
        }

        public static Shader Load(string asset)
        {
            using (var stream = typeof(ModShaders).Assembly.GetManifestResourceStream(ResourceName))
            {
                if (stream == null) return null;
                var bundle = AssetBundle.LoadFromStream(stream);
                if (bundle == null) return null;
                try { return bundle.LoadAsset<Shader>(asset); }
                // Keep the loaded shader after closing the stream.
                finally { bundle.Unload(false); }
            }
        }
    }
}
