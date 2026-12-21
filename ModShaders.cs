using UnityEngine;

namespace TitanVT
{
    internal static class ModShaders
    {
        internal static Shader Load(string asset)
        {
            using (var stream = typeof(ModShaders).Assembly.GetManifestResourceStream("TitanVT.SeaRefraction"))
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
