using System;
using System.IO;
using UnityEngine;
using UnityEditor;

public static class BuildCrystalShader
{
    public static void Build()
    {
#pragma warning disable 618
        PlayerSettings.virtualRealitySupported=true;
        PlayerSettings.stereoRenderingPath=StereoRenderingPath.Instancing;
#pragma warning restore 618
        // These materials are constructed at runtime. Unity otherwise strips
        // the instanced variants because this isolated project has no scenes.
        var graphics = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset")[0]);
        var mode = graphics.FindProperty("m_InstancingStripping");
        mode.intValue = 2; // Keep All
        graphics.ApplyModifiedPropertiesWithoutUndo();
        AssetDatabase.SaveAssets();
        const string asset = "Assets/HollowCrystal.shader", details = "Assets/HollowArt.shader";
        const string pond = "Assets/HollowPond.shader";
        const string cascade = "Assets/HollowCascade.shader";
        var stream = AssetDatabase.LoadAssetAtPath<Shader>(cascade);
        if(!stream || ShaderUtil.ShaderHasError(stream)) throw new Exception("Invalid cascade shader");
        var water = AssetDatabase.LoadAssetAtPath<Shader>(pond);
        if (!water || ShaderUtil.ShaderHasError(water)) throw new Exception("Invalid pond shader");
        var art = AssetDatabase.LoadAssetAtPath<Shader>(details);
        if (!art || ShaderUtil.ShaderHasError(art)) throw new Exception("Invalid Hollow detail shader");
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(asset);
        if (!shader || ShaderUtil.ShaderHasError(shader)) throw new Exception("Invalid Hollow crystal shader");
        Directory.CreateDirectory("Build");
        var job = new AssetBundleBuild { assetBundleName = "hollow-light", assetNames = new[] { asset, details, pond, cascade } };
        var result = BuildPipeline.BuildAssetBundles("Build", new[] {job}, BuildAssetBundleOptions.ChunkBasedCompression |
            BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.StrictMode, BuildTarget.StandaloneWindows64);
        if (!result || ShaderUtil.ShaderHasError(stream) || ShaderUtil.ShaderHasError(shader) || ShaderUtil.ShaderHasError(art)) throw new Exception("Hollow light bundle failed");
        Debug.Log("HOLLOW_LIGHT_BUILT " + shader.name);
    }
}
