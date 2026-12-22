using UnityEngine;

namespace TitanVT.Shared
{
    public static class ModShaders
    {
        public static Shader Load(string asset)
        {
            using (var stream = typeof(ModShaders).Assembly.GetManifestResourceStream("TitanVT.Shaders"))
            {
                if (stream == null) return null;
                var bundle = AssetBundle.LoadFromStream(stream);
                if (bundle == null) return null;
                try { return bundle.LoadAsset<Shader>(asset); }
                finally { bundle.Unload(false); } // Keep the loaded shader after closing the stream.
            }
        }
    }
}
