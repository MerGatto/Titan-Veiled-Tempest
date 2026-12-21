using System.IO;
using UnityEditor;

public static class BuildSeaRefraction
{
    public static void Build()
    {
        Directory.CreateDirectory("Bundles");
        var bundle = new AssetBundleBuild
        {
            assetBundleName = "searefraction.bundle",
            assetNames = new[] { "Assets/SeaRefraction.shader", "Assets/Rain.shader" }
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
