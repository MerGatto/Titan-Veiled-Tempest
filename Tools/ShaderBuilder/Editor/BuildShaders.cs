using System.IO;
using TitanVT.Shared;
using UnityEditor;

namespace TitanVT.Tools.ShaderBuilder.Editor
{
    public static class BuildShaders
    {
        public static void Build()
        {
            Directory.CreateDirectory("Bundles");
            var bundle = new AssetBundleBuild
            {
                assetBundleName = ShaderAssets.BundleName,
                assetNames = new[] { ShaderAssets.SeaRefraction, ShaderAssets.Rain }
            };
            var result = BuildPipeline.BuildAssetBundles("Bundles", new[] { bundle },
                BuildAssetBundleOptions.StrictMode | BuildAssetBundleOptions.ChunkBasedCompression |
                BuildAssetBundleOptions.ForceRebuildAssetBundle,
                BuildTarget.StandaloneWindows64);
            // Even in strict mode Unity can return a manifest for a shader that failed to compile.
            if (result == null)
                throw new System.Exception("Could not build the shader bundle");
            foreach (var asset in bundle.assetNames)
            {
                var shader = AssetDatabase.LoadAssetAtPath<UnityEngine.Shader>(asset);
                if (shader == null || ShaderUtil.ShaderHasError(shader))
                    throw new System.Exception("Could not build " + asset);
            }
        }
    }
}
