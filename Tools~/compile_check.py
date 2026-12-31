#!/usr/bin/env python3
"""Compile the package's C# without a Unity licence.

Unity itself compiles the package only on the self-hosted runners of the test
workflow, which are slower and never run a fork's code, and a hosted runner cannot
activate a Personal licence since Unity ended manual activation in 2024. This script
builds Editor/ and Tests/ with the .NET SDK against the UnityEngine/UnityEditor
reference assemblies that the Unity3D.SDK NuGet package ships (2021.1.14.1, the newest
published), once without and once with LIGHTMAP_UV_TOOL_FBX_EXPORTER (a stub stands in
for the FBX Exporter package), so both halves of every #if on that symbol build.
Anything the compiler rejects fails the check with the repo-relative file and line.

Not built here: the code behind MESHLAB_AI_MODULE, MESHLAB_BURST, MESHLAB_COLLECTIONS
and UNITY_x_y_OR_NEWER. None of them is defined, so of such an #if only the #else is
checked.

Each project lives in its own folder under Projects/ so the restores never
share an obj/ (one project.assets.json for both made the Tests build lose NUnit
whenever Editor restored last). An asmdef in a folder under Editor/ (Core, Probes,
Visibility; not Burst, whose files are #if'd out here) is a project of its own, its
folder left out of Editor's and its asmdef references followed, so a file that
reaches across an assembly boundary fails here as it does in Unity. The shims go
into the first of them, the one every other references. Editor/UnityCli, the one
that references Editor, is built after it with MESHLAB_UNITY_CLI defined and a stub
of what it uses of com.unity.pipeline: whether the package itself still has these
types only Unity tells.

The 2021.1 references predate several APIs the code uses; each is bridged by a
line-preserving text substitution on the COPIED sources (never the repo), listed
in SHIMS with the reason. Keep that list short: every entry is an API the real
Unity build sees and this check cannot.

The Unity Test Framework is a separate package, absent from Unity3D.SDK. Its
test markers, play-mode transitions and LogAssert surface (Expect, ignoreFailingMessages) are stubbed only in the generated
compile-check sources; coroutine execution and log assertions are verified by the
real Unity Test Runner.

Mesh.GetVertexBufferStride/GetVertexAttributeStream/GetVertexAttributeOffset are
also absent from the reference Mesh type. Generated extension signatures bridge
only that API gap; raw vertex layout and byte preservation require real Unity tests.

Usage:
  python3 Tools~/compile_check.py                 # build both define variants
  python3 Tools~/compile_check.py --prepare-only  # only write .compile-check/ (SonarQube)
  python3 Tools~/compile_check.py --out DIR       # another build directory
  python3 Tools~/compile_check.py --root DIR      # another checkout's Editor/ and Tests/
                                                  # (the SonarQube workflow scans a PR's
                                                  # commit with this script from its own ref)
"""
import argparse
import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent  # the package this script ships in; --root overrides
UNITY_SDK_VERSION = "2021.1.14.1"
NUNIT_VERSION = "3.13.3"
FBX_DEFINE = "LIGHTMAP_UV_TOOL_FBX_EXPORTER"

# A project's own define, never a versionDefine: with it Uv2AssetPostprocessor is a postprocessor. Set in the variant
# with the FBX Exporter, so both halves of its #if build.
SIDECAR_DEFINE = "MESHLAB_SIDECAR_IMPORT"

CLI_DEFINE = "MESHLAB_UNITY_CLI"
CLI_FOLDER = "UnityCli"

# (file glob, regex, replacement, why) — applied to the copied sources only.
SHIMS = [
    ("**/TexturePackingLoad.cs", r"UnityWebRequestTexture\.GetTexture", "TextureRequestShim.GetTexture",
     "DownloadedTextureParams is a Unity 6 API; a copied-source shim checks its call shape against 2021 refs."),
    ("**/*.cs", r"AssetDatabase\.AssetEditingScope", "AssetEditingScopeShim",
     "AssetDatabase.AssetEditingScope is a 2022.1 nested type; the shim struct below stands in."),
    ("**/*.cs", r"Object\.FindObjectsByType<([A-Za-z0-9_.]+)>\(FindObjectsSortMode\.None\)",
     r"Object.FindObjectsOfType<\1>()",
     "Object.FindObjectsByType is 2022.2+; FindObjectsOfType is the 2021.1 equivalent."),
    ("**/*.cs", r"Object\.FindObjectsByType<([A-Za-z0-9_.]+)>\(FindObjectsInactive\.Include, FindObjectsSortMode\.None\)",
     r"Object.FindObjectsOfType<\1>(true)",
     "FindObjectsByType with inactive objects is 2022.2+; the 2021.1 bool overload includes them."),
    ("**/*.cs", r"^using UnityEditor\.SceneManagement;$",
     "using UnityEditor.SceneManagement; using UnityEditor.Experimental.SceneManagement;",
     "PrefabStage / PrefabStageUtility moved out of Experimental in 2021.2."),
    ("**/*.cs", r"PrefabStageUtility\.OpenPrefab\(([^()]*)\)", r"((PrefabStage)null)",
     "PrefabStageUtility.OpenPrefab is 2021.2+; the check only needs the call to type."),
    ("**/FbxSceneSaveGuardTests.cs", r"EditorSceneManager\.OpenPreviewScene", "PreviewSceneShim.OpenPreviewScene",
     "The 2021.1 references lack the public preview-scene loader used in the real Unity save/reopen test."),
    ("**/*.cs", r"PrefabUtility\.ReplacePrefabAssetOfPrefabInstance\(", "PrefabReplaceShim.ReplacePrefabAssetOfPrefabInstance(",
     "PrefabUtility.ReplacePrefabAssetOfPrefabInstance and PrefabReplacingSettings are 2022.2+; the shim below stands in."),
    ("**/FbxNestedPrefabDropTests.cs", r"PrefabUtility\.RemoveUnusedOverrides\(", "PrefabUnusedOverridesShim.RemoveUnusedOverrides(",
     "PrefabUtility.RemoveUnusedOverrides is absent from the 2021.1 references; the Unity 6000.2.6f2 public signature is checked in copied tests only."),
    ("**/*.cs", r"EditorSettings\.refreshImportMode", "EditorSettingsShim.refreshImportMode",
     "EditorSettings.refreshImportMode (Parallel Import) is 2021.2+; the shim below stands in."),
    ("**/*.cs", r"AssetDatabase\.RefreshImportMode\b", "RefreshImportModeShim",
     "AssetDatabase.RefreshImportMode is 2021.2+; the shim enum below stands in."),
    ("**/*.cs", r"AssetDatabase\.SaveAssetIfDirty\(", "SaveOneAssetShim.SaveAssetIfDirty(",
     "AssetDatabase.SaveAssetIfDirty is absent from the 2021.1 references; SaveAssets is the 2021.1 equivalent, for every asset."),
    ("**/PostprocessorDefineManager.cs", r"PlayerSettings\.(Get|Set)ScriptingDefineSymbols\(", r"NamedBuildTarget.\1ScriptingDefineSymbols(",
     "NamedBuildTarget and the define lists by it are 2021.2+; the shim struct below stands in for both."),
    ("**/*.cs", r"AssetDatabase\.ActiveRefreshImportMode\b", "EditorSettingsShim.refreshImportMode",
     "AssetDatabase.ActiveRefreshImportMode is 2021.2+; the same shim stands in for the session's mode."),
    ("**/*.cs", r"RenderSettings\.customReflectionTexture\b", "RenderSettings.customReflection",
     "RenderSettings.customReflectionTexture is 2022.1+; the 2021.1 property of a cubemap alone types the same."),
    ("**/RemeshNormalPreviewPacking.cs", r"UnityEditor\.Build\.NamedBuildTarget\.FromBuildTargetGroup\(([^()]*)\)", r"\1",
     "NamedBuildTarget is 2021.2+; the 2021.1 GetNormalMapEncoding overload takes BuildTargetGroup."),
]

SHIM_SOURCE = """// Generated by Tools~/compile_check.py — stands in for APIs the 2021.1 reference
// assemblies predate. Never part of the package.
namespace SashaRX.MeshLab
{
    internal struct AssetEditingScopeShim : System.IDisposable { public void Dispose() { } }
}
namespace UnityEngine
{
    public static class MeshLayoutApiShim
    {
        public static int GetVertexBufferStride(this Mesh mesh, int stream) => throw new System.NotSupportedException();
        public static int GetVertexAttributeStream(this Mesh mesh, UnityEngine.Rendering.VertexAttribute attribute) => throw new System.NotSupportedException();
        public static int GetVertexAttributeOffset(this Mesh mesh, UnityEngine.Rendering.VertexAttribute attribute) => throw new System.NotSupportedException();
    }
}
namespace UnityEngine.Networking
{
    internal struct DownloadedTextureParams
    {
        public bool readable;
        public bool mipmapChain;
        public bool linearColorSpace;
        public static DownloadedTextureParams Default => new DownloadedTextureParams();
    }
    internal static class TextureRequestShim
    {
        public static UnityWebRequest GetTexture(string uri, DownloadedTextureParams parameters) =>
            UnityWebRequestTexture.GetTexture(uri, !parameters.readable);
    }
}
namespace UnityEditor.Build
{
    internal readonly struct NamedBuildTarget
    {
        public static readonly NamedBuildTarget Server = default;
        public static NamedBuildTarget FromBuildTargetGroup(UnityEditor.BuildTargetGroup group) => throw new System.NotSupportedException();
        public static void GetScriptingDefineSymbols(NamedBuildTarget target, out string[] defines) => throw new System.NotSupportedException();
        public static void SetScriptingDefineSymbols(NamedBuildTarget target, string[] defines) => throw new System.NotSupportedException();
    }
}
namespace UnityEditor
{
    public class PrefabReplacingSettings
    {
        public bool logInfo { get; set; }
        public bool changeRootNameToAssetName { get; set; }
    }
    public static class EditorSettingsShim
    {
        public static RefreshImportModeShim refreshImportMode { get; set; }
    }
    public enum RefreshImportModeShim { InProcess, OutOfProcessPerQueue }
    public static class SaveOneAssetShim
    {
        public static void SaveAssetIfDirty(UnityEngine.Object obj) => AssetDatabase.SaveAssets();
    }
    public static class PrefabReplaceShim
    {
        public static void ReplacePrefabAssetOfPrefabInstance(UnityEngine.GameObject prefabInstanceRoot, UnityEngine.GameObject prefabAssetRoot,
            PrefabReplacingSettings settings, InteractionMode mode) => throw new System.NotSupportedException();
    }
    public static class PrefabUnusedOverridesShim
    {
        public static void RemoveUnusedOverrides(UnityEngine.GameObject[] prefabInstances, InteractionMode action) =>
            throw new System.NotSupportedException();
    }
}
namespace UnityEditor.SceneManagement
{
    public static class PreviewSceneShim
    {
        public static UnityEngine.SceneManagement.Scene OpenPreviewScene(string scenePath) =>
            throw new System.NotSupportedException();
    }
}
namespace UnityEngine.TestTools
{
    [System.AttributeUsage(System.AttributeTargets.Method)]
    public sealed class UnityTestAttribute : System.Attribute { }
    [System.AttributeUsage(System.AttributeTargets.Method)]
    public sealed class UnityTearDownAttribute : System.Attribute { }
    public sealed class EnterPlayMode { }
    public sealed class ExitPlayMode { }
    public sealed class WaitForDomainReload { }
    public static class LogAssert
    {
        public static void Expect(UnityEngine.LogType type, string message) { }
        public static void Expect(UnityEngine.LogType type, System.Text.RegularExpressions.Regex message) { }
        public static bool ignoreFailingMessages { get; set; }
    }
}
"""

PIPELINE_STUB_SOURCE = """// Generated by Tools~/compile_check.py — the surface of Unity's package com.unity.pipeline (assembly
// Unity.Pipeline.Attributes) that Editor/UnityCli uses, as its manual (1.2) describes it.
namespace Unity.Pipeline.Commands
{
    public enum CommandEffect { Unspecified, ReadOnly, Idempotent, Additive, Destructive }
    public enum ExitCode { Success, Failed, InvalidUsage, NotFound, TimedOut, Cancelled }

    [System.AttributeUsage(System.AttributeTargets.Method)]
    public sealed class CliGroupCommandAttribute : System.Attribute
    {
        public CliGroupCommandAttribute(string group, string description) { Group = group; Description = description; }
        public string Group { get; }
        public string Description { get; }
        public string Name { get; set; }
        public CommandEffect Effect { get; set; }
    }

    [System.AttributeUsage(System.AttributeTargets.Parameter)]
    public sealed class CliArgAttribute : System.Attribute
    {
        public CliArgAttribute(string name, string description) { Name = name; Description = description; }
        public string Name { get; }
        public string Description { get; }
        public bool Required { get; set; }
    }

    public sealed class CommandResult { public object Written { get; private set; } public void Write(object value) { Written = value; } }
    public sealed class CommandLog { public string Said { get; private set; } public void Error(string message) { Said = message; } }

    public sealed class CommandContext
    {
        public CommandResult Result { get; } = new CommandResult();
        public CommandLog Log { get; } = new CommandLog();
        public System.Threading.CancellationToken CancellationToken { get; set; }
    }
}
"""

FBX_STUB_SOURCE = """// Generated by Tools~/compile_check.py — the FBX Exporter package's surface this
// package calls, so the LIGHTMAP_UV_TOOL_FBX_EXPORTER half of every #if compiles.
namespace UnityEditor.Formats.Fbx.Exporter
{
    public enum ExportFormat { ASCII, Binary }
    public class ExportModelOptions { public ExportFormat ExportFormat; public bool EmbedTextures; }
    public static class ModelExporter
    {
        public static string ExportObjects(string path, UnityEngine.Object[] objects, ExportModelOptions options = null) => path;
    }
}

// Autodesk's SDK surface: normalized static FBX output, the in-place channel edit
// (FbxDocumentEdit / FbxChannelWrite) and the node edit (FbxStructureEdit). Signatures mirror com.autodesk.fbx 5.1.
namespace Autodesk.Fbx
{
    public class FbxManager : System.IDisposable {
        public static FbxManager Create() => new FbxManager();
        public void SetIOSettings(FbxIOSettings io) { }
        public FbxIOSettings GetIOSettings() => new FbxIOSettings();
        public FbxIOPluginRegistry GetIOPluginRegistry() => new FbxIOPluginRegistry();
        public void Destroy() { }
        public void Dispose() { }
    }
    public class FbxIOPluginRegistry { public int FindWriterIDByDescription(string desc) => 0; }
    public class FbxIOSettings : System.IDisposable {
        public void Dispose() { }
        public static FbxIOSettings Create(FbxManager manager, string name) => new FbxIOSettings();
        public void SetBoolProp(string name, bool value) { }
    }
    public static class Globals { public const string IOSROOT = ""; public const string EXP_FBX_EMBEDDED = ""; }
    public class FbxObject {
        public bool DisconnectSrcObject(FbxObject source) => true;
        public bool ConnectDstProperty(FbxProperty property) => true;
        public FbxProperty FindProperty(string name) => new FbxProperty();
        public string GetName() => "";
        public void SetName(string name) { }
        public FbxScene GetScene() => null;
        public virtual void Destroy() { }
    }
    public class FbxScene : FbxObject, System.IDisposable {
        public void Dispose() { }
        public static FbxScene Create(FbxManager manager, string name) => new FbxScene();
        public int GetMaterialCount() => 0;
        public FbxSurfaceMaterial GetMaterial(string name) => null;
        public FbxSurfaceMaterial GetMaterial(int index) => null;
        public FbxGlobalSettings GetGlobalSettings() => new FbxGlobalSettings();
        public FbxNode GetRootNode() => new FbxNode();
        public void SetCurrentAnimationStack(FbxAnimStack stack) { }
    }
    public class FbxGlobalSettings {
        public FbxSystemUnit GetSystemUnit() => new FbxSystemUnit();
        public void SetSystemUnit(FbxSystemUnit unit) { }
        public FbxAxisSystem GetAxisSystem() => new FbxAxisSystem();
    }
    public class FbxSystemUnit { public static FbxSystemUnit m => new FbxSystemUnit(); public double GetScaleFactor() => 100; }
    public class FbxAxisSystem { public static FbxAxisSystem Max => new FbxAxisSystem(); public void DeepConvertScene(FbxScene scene) { } }
    public struct FbxDouble3 {
        public double X, Y, Z;
        public FbxDouble3(double x, double y, double z) { X = x; Y = y; Z = z; }
        public double this[int i] { get => 0; set { } }
    }
    public struct FbxVector4 {
        public double X, Y, Z, W;
        public FbxVector4(double x, double y, double z, double w = 1) { X = x; Y = y; Z = z; W = w; }
        public double this[int i] { get => 0; set { } }
        public static bool operator ==(FbxVector4 a, FbxVector4 b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z && a.W == b.W;
        public static bool operator !=(FbxVector4 a, FbxVector4 b) => !(a == b);
        public override bool Equals(object obj) => obj is FbxVector4 v && v == this;
        public override int GetHashCode() => X.GetHashCode();
    }
    public class FbxProperty {
        public bool IsValid() => false;
        public FbxDouble3 GetFbxDouble3() => new FbxDouble3();
        public string GetString() => "";
        public int GetSrcObjectCount() => 0;
        public FbxObject GetSrcObject(int index) => null;
    }
    public class FbxPropertyString : FbxProperty {
        public FbxPropertyString Set(string value) => this;
        public string Get() => "";
    }
    public class FbxTexture : FbxObject {
        public FbxPropertyString UVSet => new FbxPropertyString();
        public enum ETextureUse { eStandard, eShadowMap, eLightMap, eSphericalReflectionMap, eSphereReflectionMap, eBumpNormalMap }
        public enum EMappingType { eNull, ePlanar, eSpherical, eCylindrical, eBox, eFace, eUV, eEnvironment }
        public void SetTextureUse(ETextureUse use) { }
        public void SetMappingType(EMappingType type) { }
    }
    public class FbxFileTexture : FbxTexture {
        public static FbxFileTexture Create(FbxObject container, string name) => new FbxFileTexture();
        public bool SetFileName(string name) => true;
        public bool SetRelativeFileName(string name) => true;
        public string GetFileName() => "";
        public string GetRelativeFileName() => "";
    }
    public class FbxPropertyDouble3 : FbxProperty {
        public FbxDouble3 Get() => new FbxDouble3();
        public FbxPropertyDouble3 Set(FbxDouble3 value) => this;
        public FbxAnimCurveNode GetCurveNode() => null;
        public FbxAnimCurveNode GetCurveNode(FbxAnimLayer layer, bool create) => null;
        public FbxAnimCurve GetCurve(FbxAnimLayer layer, string channel, bool create) => null;
    }
    public class FbxAnimCurveNode : FbxObject {
        public uint GetChannelsCount() => 0;
        public int GetCurveCount(uint channel) => 0;
        public FbxAnimCurve GetCurve(uint channel, uint index) => null;
    }
    public struct FbxTime { public static FbxTime FromSecondDouble(double seconds) => new FbxTime(); }
    public class FbxAnimCurve : FbxObject {
        public int KeyGetCount() => 0;
        public float KeyGetValue(int key) => 0;
        public void KeyModifyBegin() { }
        public void KeyModifyEnd() { }
        public int KeyAdd(FbxTime time) => 0;
        public void KeySet(int key, FbxTime time, float value) { }
    }
    public class FbxAnimLayer : FbxObject { public static FbxAnimLayer Create(FbxObject container, string name) => new FbxAnimLayer(); }
    public class FbxAnimStack : FbxObject {
        public static FbxAnimStack Create(FbxObject container, string name) => new FbxAnimStack();
        public bool AddMember(FbxObject member) => true;
    }
    public class FbxTransform { public enum EInheritType { eInheritRrSs, eInheritRSrs, eInheritRrs } }
    public class FbxPropertyEInheritType {
        public FbxTransform.EInheritType Get() => FbxTransform.EInheritType.eInheritRSrs;
        public FbxPropertyEInheritType Set(FbxTransform.EInheritType value) => this;
    }
    public class FbxEuler { public enum EOrder { eOrderXYZ, eOrderXZY, eOrderYZX, eOrderYXZ, eOrderZXY, eOrderZYX, eOrderSphericXYZ } }
    public class FbxAMatrix {
        public FbxAMatrix() { }
        public FbxAMatrix(FbxVector4 t, FbxVector4 r, FbxVector4 s) { }
        public double Get(int row, int column) => 0;
        public FbxVector4 MultT(FbxVector4 v) => v;
    }
    public class FbxSurfaceMaterial : FbxObject {
        public static string sDiffuse => "DiffuseColor";
        public static string sShininess => "ShininessExponent";
    }
    public class FbxSurfaceLambert : FbxSurfaceMaterial { public FbxPropertyDouble3 Diffuse => new FbxPropertyDouble3(); }
    public class FbxSurfacePhong : FbxSurfaceLambert {
        public static FbxSurfacePhong Create(FbxObject container, string name) => new FbxSurfacePhong();
    }
    public class FbxNode : FbxObject {
        public enum EPivotSet { eSourcePivot, eDestinationPivot }
        public enum EShadingMode { eHardShading, eWireFrame, eFlatShading, eLightShading, eTextureShading, eFullShading }
        public void SetShadingMode(EShadingMode mode) { }
        public EShadingMode GetShadingMode() => EShadingMode.eHardShading;
        public FbxPropertyEInheritType InheritType => new FbxPropertyEInheritType();
        public FbxNode GetParent() => null;
        public FbxNode RemoveChild(FbxNode node) => node;
        public FbxNodeAttribute GetNodeAttribute() => null;
        public void SetRotationOrder(EPivotSet pivot, FbxEuler.EOrder order) { }
        public void GetRotationOrder(EPivotSet pivot, out int order) { order = 0; }
        public void SetRotationActive(bool value) { }
        public bool GetRotationActive() => false;
        public void SetRotationOffset(EPivotSet pivot, FbxVector4 v) { }
        public FbxVector4 GetRotationOffset(EPivotSet pivot) => new FbxVector4();
        public void SetRotationPivot(EPivotSet pivot, FbxVector4 v) { }
        public FbxVector4 GetRotationPivot(EPivotSet pivot) => new FbxVector4();
        public void SetPreRotation(EPivotSet pivot, FbxVector4 v) { }
        public void SetPostRotation(EPivotSet pivot, FbxVector4 v) { }
        public void SetScalingOffset(EPivotSet pivot, FbxVector4 v) { }
        public FbxVector4 GetScalingOffset(EPivotSet pivot) => new FbxVector4();
        public void SetScalingPivot(EPivotSet pivot, FbxVector4 v) { }
        public FbxVector4 GetScalingPivot(EPivotSet pivot) => new FbxVector4();
        public void SetGeometricTranslation(EPivotSet pivot, FbxVector4 v) { }
        public FbxVector4 GetGeometricTranslation(EPivotSet pivot) => new FbxVector4();
        public void SetGeometricRotation(EPivotSet pivot, FbxVector4 v) { }
        public FbxVector4 GetGeometricRotation(EPivotSet pivot) => new FbxVector4();
        public void SetGeometricScaling(EPivotSet pivot, FbxVector4 v) { }
        public FbxVector4 GetGeometricScaling(EPivotSet pivot) => new FbxVector4();
        public FbxAMatrix EvaluateGlobalTransform() => new FbxAMatrix();
        public int AddMaterial(FbxSurfaceMaterial material) => 0;
        public int GetMaterialCount() => 0;
        public FbxSurfaceMaterial GetMaterial(int index) => null;
        public FbxPropertyDouble3 LclTranslation => new FbxPropertyDouble3();
        public FbxPropertyDouble3 LclRotation => new FbxPropertyDouble3();
        public FbxPropertyDouble3 LclScaling => new FbxPropertyDouble3();
        public FbxVector4 GetPreRotation(EPivotSet pivot) => new FbxVector4();
        public FbxVector4 GetPostRotation(EPivotSet pivot) => new FbxVector4();
        public FbxMesh GetMesh() => null;
        public int GetChildCount() => 0;
        public FbxNode GetChild(int i) => null;
        public static FbxNode Create(FbxObject container, string name) => new FbxNode();
        public FbxNodeAttribute SetNodeAttribute(FbxNodeAttribute attribute) => attribute;
        public bool AddChild(FbxNode node) => true;
        public void SetVisibility(bool visible) { }
    }
    public class FbxCamera : FbxNodeAttribute { public static FbxCamera Create(FbxObject container, string name) => new FbxCamera(); }
    public class FbxLight : FbxNodeAttribute { public static FbxLight Create(FbxObject container, string name) => new FbxLight(); }
    public class FbxNull : FbxNodeAttribute { public static FbxNull Create(FbxObject container, string name) => new FbxNull(); }
    public class FbxNodeAttribute : FbxObject {
        public int GetNodeCount() => 0;
        public FbxNode GetNode(int index) => null;
    }
    public class FbxLayerContainer : FbxNodeAttribute {
        public int CreateLayer() => 0;
        public int GetLayerCount() => 0;
        public FbxLayer GetLayer(int index) => null;
    }
    public class FbxMesh : FbxLayerContainer {
        public static FbxMesh Create(FbxObject container, string name) => new FbxMesh();
        public void InitControlPoints(int count) { }
        public void BeginPolygon(int material = -1, int texture = -1, int group = -1, bool legacy = true) { }
        public void AddPolygon(int index, int textureUvIndex = -1) { }
        public void EndPolygon() { }
        public int GetControlPointsCount() => 0;
        public FbxVector4 GetControlPointAt(int i) => new FbxVector4();
        public void SetControlPointAt(FbxVector4 v, int i) { }
        public int GetPolygonCount() => 0;
        public int GetPolygonSize(int polygon) => 0;
        public int GetPolygonVertex(int polygon, int position) => 0;
        public int GetDeformerCount() => 0;
        public int AddDeformer(FbxDeformer deformer) => 0;
    }
    public class FbxSkeleton : FbxNodeAttribute {
        public enum EType { eRoot, eLimb, eLimbNode, eEffector }
        public static FbxSkeleton Create(FbxObject container, string name) => new FbxSkeleton();
        public void SetSkeletonType(EType type) { }
    }
    public class FbxDeformer : FbxObject { }
    public class FbxSkin : FbxDeformer {
        public static FbxSkin Create(FbxObject container, string name) => new FbxSkin();
        public bool AddCluster(FbxCluster cluster) => true;
    }
    public class FbxCluster : FbxObject {
        public enum ELinkMode { eNormalize, eAdditive, eTotalOne }
        public static FbxCluster Create(FbxObject container, string name) => new FbxCluster();
        public void SetLink(FbxNode node) { }
        public void SetLinkMode(ELinkMode mode) { }
        public void SetTransformMatrix(FbxAMatrix matrix) { }
        public void SetTransformLinkMatrix(FbxAMatrix matrix) { }
        public void AddControlPointIndex(int index, double weight) { }
    }
    public class FbxShape : FbxLayerContainer {
        public static FbxShape Create(FbxObject container, string name) => new FbxShape();
        public void InitControlPoints(int count) { }
        public void SetControlPointAt(FbxVector4 value, int index) { }
    }
    public class FbxBlendShape : FbxDeformer {
        public static FbxBlendShape Create(FbxObject container, string name) => new FbxBlendShape();
        public bool AddBlendShapeChannel(FbxBlendShapeChannel channel) => true;
    }
    public class FbxBlendShapeChannel : FbxObject {
        public static FbxBlendShapeChannel Create(FbxObject container, string name) => new FbxBlendShapeChannel();
        public bool AddTargetShape(FbxShape shape) => true;
    }
    public struct FbxVector2 { public double X, Y; public FbxVector2(double x, double y) { X = x; Y = y; } }
    public struct FbxColor {
        public double mRed, mGreen, mBlue, mAlpha;
        public FbxColor(double red, double green, double blue, double alpha = 1) { mRed = red; mGreen = green; mBlue = blue; mAlpha = alpha; }
    }
    public class FbxLayerElementArray {
        public int GetCount() => 0;
        public bool SetCount(int count) => true;
        public int Add(int item) => 0;
        public int Add(FbxColor item) => 0;
        public int Add(FbxVector2 item) => 0;
        public int Add(FbxVector4 item) => 0;
        public void SetAt(int index, int item) { }
        public void SetAt(int index, FbxColor item) { }
        public void SetAt(int index, FbxVector2 item) { }
        public void SetAt(int index, FbxVector4 item) { }
    }
    public class FbxLayerElementArrayTemplateInt : FbxLayerElementArray { public int GetAt(int index) => 0; }
    public class FbxLayerElementArrayTemplateFbxVector2 : FbxLayerElementArray { public FbxVector2 GetAt(int index) => new FbxVector2(); }
    public class FbxLayerElementArrayTemplateFbxColor : FbxLayerElementArray { public FbxColor GetAt(int index) => new FbxColor(); }
    public class FbxLayerElement {
        public enum EType { eUnknown, eNormal, eBiNormal, eTangent, eMaterial, ePolygonGroup, eUV, eVertexColor, eSmoothing,
            eVertexCrease, eEdgeCrease, eHole, eUserData, eVisibility, eTextureDiffuse, eTextureDiffuseFactor, eTextureEmissive,
            eTextureEmissiveFactor, eTextureAmbient, eTextureAmbientFactor, eTextureSpecular, eTextureSpecularFactor,
            eTextureShininess, eTextureNormalMap, eTextureBump, eTextureTransparency, eTextureTransparencyFactor,
            eTextureReflection, eTextureReflectionFactor, eTextureDisplacement, eTextureDisplacementVector, eTypeCount }
        public enum EMappingMode { eNone, eByControlPoint, eByPolygonVertex, eByPolygon, eByEdge, eAllSame }
        public enum EReferenceMode { eDirect, eIndex, eIndexToDirect }
        public void SetMappingMode(EMappingMode mode) { }
        public void SetReferenceMode(EReferenceMode mode) { }
        public EMappingMode GetMappingMode() => EMappingMode.eNone;
        public EReferenceMode GetReferenceMode() => EReferenceMode.eDirect;
    }
    public class FbxLayerElementTemplateFbxVector2 : FbxLayerElement {
        public FbxLayerElementArrayTemplateFbxVector2 GetDirectArray() => new FbxLayerElementArrayTemplateFbxVector2();
        public FbxLayerElementArrayTemplateInt GetIndexArray() => new FbxLayerElementArrayTemplateInt();
    }
    public class FbxLayerElementTemplateFbxColor : FbxLayerElement {
        public FbxLayerElementArrayTemplateFbxColor GetDirectArray() => new FbxLayerElementArrayTemplateFbxColor();
        public FbxLayerElementArrayTemplateInt GetIndexArray() => new FbxLayerElementArrayTemplateInt();
    }
    public class FbxLayerElementArrayTemplateFbxVector4 : FbxLayerElementArray { public FbxVector4 GetAt(int index) => new FbxVector4(); }
    public class FbxLayerElementTemplateFbxVector4 : FbxLayerElement {
        public FbxLayerElementArrayTemplateFbxVector4 GetDirectArray() => new FbxLayerElementArrayTemplateFbxVector4();
        public FbxLayerElementArrayTemplateInt GetIndexArray() => new FbxLayerElementArrayTemplateInt();
    }
    public class FbxLayerElementNormal : FbxLayerElementTemplateFbxVector4 {
        public static FbxLayerElementNormal Create(FbxLayerContainer owner, string name) => new FbxLayerElementNormal();
    }
    public class FbxLayerElementTangent : FbxLayerElementTemplateFbxVector4 {
        public static FbxLayerElementTangent Create(FbxLayerContainer owner, string name) => new FbxLayerElementTangent();
    }
    public class FbxLayerElementBinormal : FbxLayerElementTemplateFbxVector4 {
        public static FbxLayerElementBinormal Create(FbxLayerContainer owner, string name) => new FbxLayerElementBinormal();
    }
    public class FbxLayerElementTemplateFbxSurfaceMaterial : FbxLayerElement {
        public FbxLayerElementArrayTemplateInt GetIndexArray() => new FbxLayerElementArrayTemplateInt();
    }
    public class FbxLayerElementMaterial : FbxLayerElementTemplateFbxSurfaceMaterial {
        public static FbxLayerElementMaterial Create(FbxLayerContainer owner, string name) => new FbxLayerElementMaterial();
    }
    public class FbxLayerElementUV : FbxLayerElementTemplateFbxVector2 {
        public static FbxLayerElementUV Create(FbxLayerContainer owner, string name) => new FbxLayerElementUV();
    }
    public class FbxLayerElementVertexColor : FbxLayerElementTemplateFbxColor {
        public static FbxLayerElementVertexColor Create(FbxLayerContainer owner, string name) => new FbxLayerElementVertexColor();
    }
    public class FbxLayer {
        public FbxLayerElementUV GetUVs(FbxLayerElement.EType type) => null;
        public FbxLayerElementVertexColor GetVertexColors() => null;
        public void SetUVs(FbxLayerElementUV uvs, FbxLayerElement.EType type) { }
        public void SetVertexColors(FbxLayerElementVertexColor colors) { }
        public FbxLayerElementNormal GetNormals() => null;
        public void SetNormals(FbxLayerElementNormal normals) { }
        public FbxLayerElementTangent GetTangents() => null;
        public void SetTangents(FbxLayerElementTangent tangents) { }
        public FbxLayerElementBinormal GetBinormals() => null;
        public void SetBinormals(FbxLayerElementBinormal binormals) { }
        public FbxLayerElementMaterial GetMaterials() => null;
        public void SetMaterials(FbxLayerElementMaterial materials) { }
    }
    public class FbxImporter : System.IDisposable {
        public static FbxImporter Create(FbxManager manager, string name) => new FbxImporter();
        public bool Initialize(string path, int format, FbxIOSettings io) => true;
        public void GetFileVersion(out int major, out int minor, out int revision) { major = 7; minor = 4; revision = 0; }
        public bool Import(FbxScene scene) => true;
        public void Dispose() { }
    }
    public class FbxExporter : System.IDisposable {
        public static FbxExporter Create(FbxManager manager, string name) => new FbxExporter();
        public bool Initialize(string path, int format, FbxIOSettings io) => true;
        public bool SetFileExportVersion(string version) => true;
        public bool Export(FbxScene scene) => true;
        public void Dispose() { }
    }
}
"""

NOWARN = "CS0649;CS0169;CS0414;CS0162;CS0219;CS0168;CS0618;CS0067;CS1998;CS8632;CS0105;NU1701"

EDITOR_CSPROJ = f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.1</TargetFramework>
    <LangVersion>9.0</LangVersion>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <Nullable>disable</Nullable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <AssemblyName>{{assembly}}</AssemblyName>
    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
    <NoWarn>$(NoWarn);{NOWARN}</NoWarn>
    <DefineConstants>$(DefineConstants);UNITY_EDITOR</DefineConstants>
    <DefineConstants Condition="'$(MeshLabFbx)' == 'true'">$(DefineConstants);{FBX_DEFINE};{SIDECAR_DEFINE}</DefineConstants>
  </PropertyGroup>
  <ItemGroup>
{{compile}}
    <PackageReference Include="Unity3D.SDK" Version="{UNITY_SDK_VERSION}" NoWarn="NU1701" />
  </ItemGroup>
</Project>
"""

TESTS_CSPROJ = f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.1</TargetFramework>
    <LangVersion>9.0</LangVersion>
    <Nullable>disable</Nullable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <AssemblyName>SashaRX.UnityMeshLab.Tests.Editor</AssemblyName>
    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
    <NoWarn>$(NoWarn);{NOWARN}</NoWarn>
    <DefineConstants>$(DefineConstants);UNITY_EDITOR;UNITY_INCLUDE_TESTS</DefineConstants>
    <DefineConstants Condition="'$(MeshLabFbx)' == 'true'">$(DefineConstants);{FBX_DEFINE};{SIDECAR_DEFINE}</DefineConstants>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="../../Tests/**/*.cs" LinkBase="Tests" />
{{references}}
    <PackageReference Include="Unity3D.SDK" Version="{UNITY_SDK_VERSION}" NoWarn="NU1701" />
    <PackageReference Include="NUnit" Version="{NUNIT_VERSION}" />
  </ItemGroup>
</Project>
"""

def solution(names):
    """A solution of the generated projects, one GUID each."""
    lines = ["Microsoft Visual Studio Solution File, Format Version 12.00", "# Visual Studio Version 17"]
    guids = [f"{{6B3C1A4E-0D4B-4D4F-9C3B-1F1C9B6D1E{i + 1:02X}}}" for i in range(len(names))]
    for name, guid in zip(names, guids):
        lines += [f'Project("{{9A19103F-16F7-4668-BE54-9A1E7A4F7556}}") = "{name}", "Projects\\{name}\\{name}.csproj", "{guid}"', "EndProject"]
    lines += ["Global", "\tGlobalSection(SolutionConfigurationPlatforms) = preSolution", "\t\tDebug|Any CPU = Debug|Any CPU",
              "\tEndGlobalSection", "\tGlobalSection(ProjectConfigurationPlatforms) = postSolution"]
    for guid in guids:
        lines += [f"\t\t{guid}.Debug|Any CPU.ActiveCfg = Debug|Any CPU", f"\t\t{guid}.Debug|Any CPU.Build.0 = Debug|Any CPU"]
    lines += ["\tEndGlobalSection", "EndGlobal", ""]
    return "\n".join(lines)


EDITOR_ASSEMBLY = "SashaRX.UnityMeshLab.Editor"
CLI_ASSEMBLY = "SashaRX.UnityMeshLab.UnityCli.Editor"


def editor_assemblies(root):
    """The asmdefs in folders under Editor/ that Editor references, so not Burst and UnityCli: [(project, assembly,
    folder, references)], every one after those it references. Their folders are not Editor's."""
    found = {}
    for path in sorted((root / "Editor").glob("*/*.asmdef")):
        if path.parent.name in ("Burst", CLI_FOLDER):
            continue
        data = json.loads(path.read_text(encoding="utf-8"))
        found[data["name"]] = (path.parent.name, data["name"], path.parent.name, list(data.get("references", [])))
    ordered, done = [], set()
    def visit(name, trail=()):
        if name in done or name not in found:
            return
        if name in trail:
            raise SystemExit("error: the asmdefs under Editor/ reference each other in a circle: " + " -> ".join(trail + (name,)))
        for ref in found[name][3]:
            visit(ref, trail + (name,))
        done.add(name)
        ordered.append(found[name])
    for name in found:
        visit(name)
    return [(p, a, f, [r for r in refs if r in found]) for p, a, f, refs in ordered]


def project_references(names):
    return "\n".join(f'    <ProjectReference Include="../{n}/{n}.csproj" />' for n in names)


def editor_projects(root):
    """(project name, csproj text) for every assembly built from Editor/, then Tests."""
    subs = editor_assemblies(root)
    by_assembly = {a: p for p, a, _f, _r in subs}
    shims = ('    <Compile Include="../../Shims/UnityApiShims.cs" />')
    projects = []
    for i, (project, assembly, folder, refs) in enumerate(subs):
        compile_items = f'    <Compile Include="../../Editor/{folder}/**/*.cs" LinkBase="Editor/{folder}" />'
        if i == 0:
            compile_items += "\n" + shims
        if refs:
            compile_items += "\n" + project_references(by_assembly[r] for r in refs)
        projects.append((project, EDITOR_CSPROJ.replace("{assembly}", assembly).replace("{compile}", compile_items)))
    apart = [f for _p, _a, f, _r in subs] + [CLI_FOLDER]
    removes = "".join(f'\n    <Compile Remove="../../Editor/{f}/**/*.cs" />' for f in apart)
    editor_items = ('    <Compile Include="../../Editor/**/*.cs" LinkBase="Editor" />' + removes
                    + ("" if subs else "\n" + shims)
                    + '\n    <Compile Include="../../Shims/FbxExporterStub.cs" Condition="\'$(MeshLabFbx)\' == \'true\'" />')
    if subs:
        editor_items += "\n" + project_references(p for p, _a, _f, _r in subs)
    projects.append(("Editor", EDITOR_CSPROJ.replace("{assembly}", EDITOR_ASSEMBLY).replace("{compile}", editor_items)))
    everything = ["Editor"] + [p for p, _a, _f, _r in subs]
    if (root / "Editor" / CLI_FOLDER).is_dir():
        cli_items = (f'    <Compile Include="../../Editor/{CLI_FOLDER}/**/*.cs" LinkBase="Editor/{CLI_FOLDER}" />'
                     '\n    <Compile Include="../../Shims/PipelineStub.cs" />\n' + project_references(everything))
        projects.append((CLI_FOLDER, EDITOR_CSPROJ.replace("{assembly}", CLI_ASSEMBLY).replace("{compile}", cli_items)
                         .replace("UNITY_EDITOR</DefineConstants>", f"UNITY_EDITOR;{CLI_DEFINE}</DefineConstants>", 1)))
    tests_refs = project_references(everything)
    projects.append(("Tests", TESTS_CSPROJ.replace("{references}", tests_refs)))
    return projects


def copy_sources(out: Path) -> None:
    for folder in ("Editor", "Tests"):
        dst = out / folder
        if dst.exists():
            shutil.rmtree(dst)
        shutil.copytree(ROOT / folder, dst, ignore=shutil.ignore_patterns("*.meta", "*.asmdef", "*.asmdef.meta"))


def apply_shims(out: Path) -> int:
    hits = 0
    for folder in ("Editor", "Tests"):
        for pattern, regex, repl, _why in SHIMS:
            rx = re.compile(regex, re.MULTILINE)
            for path in (out / folder).glob(pattern):
                text = path.read_text(encoding="utf-8")
                new, n = rx.subn(repl, text)
                if n:
                    path.write_text(new, encoding="utf-8")
                    hits += n
    return hits


def prepare(out: Path) -> None:
    out.mkdir(parents=True, exist_ok=True)
    copy_sources(out)
    shims = apply_shims(out)
    (out / "Shims").mkdir(exist_ok=True)
    (out / "Shims" / "UnityApiShims.cs").write_text(SHIM_SOURCE, encoding="utf-8")
    (out / "Shims" / "FbxExporterStub.cs").write_text(FBX_STUB_SOURCE, encoding="utf-8")
    (out / "Shims" / "PipelineStub.cs").write_text(PIPELINE_STUB_SOURCE, encoding="utf-8")
    projects = editor_projects(ROOT)
    if (out / "Projects").exists():
        shutil.rmtree(out / "Projects")
    for name, csproj in projects:
        (out / "Projects" / name).mkdir(parents=True, exist_ok=True)
        (out / "Projects" / name / f"{name}.csproj").write_text(csproj, encoding="utf-8")
    (out / "MeshLab.sln").write_text(solution([name for name, _ in projects]), encoding="utf-8")
    print(f"prepared {out} ({shims} reference-gap substitution(s) applied to the copies)")


ERROR_RX = re.compile(r"^(?P<file>.+?)\((?P<line>\d+),(?P<col>\d+)\): error (?P<code>[A-Z]+\d+): (?P<msg>.*?)(?: \[.*\])?$")


def build(out: Path, fbx: bool) -> int:
    variant = "with" if fbx else "without"
    print(f"\n== dotnet build {variant} {FBX_DEFINE}")
    cmd = ["dotnet", "build", str(out / "MeshLab.sln"), "-nologo", "-v", "q", "--no-incremental",
           f"-p:MeshLabFbx={'true' if fbx else 'false'}", "-o", str(out / ("bin-fbx" if fbx else "bin"))]
    proc = subprocess.run(cmd, capture_output=True, text=True)
    errors = []
    seen = set()
    for line in (proc.stdout + proc.stderr).splitlines():
        m = ERROR_RX.match(line.strip())
        if not m:
            continue
        rel = os.path.relpath(m.group("file"), out).replace(os.sep, "/")
        key = (rel, m.group("line"), m.group("code"))
        if key in seen:
            continue
        seen.add(key)
        errors.append((rel, int(m.group("line")), int(m.group("col")), m.group("code"), m.group("msg")))
    for rel, line, col, code, msg in errors:
        print(f"{rel}({line},{col}): error {code}: {msg}")
        if os.environ.get("GITHUB_ACTIONS"):
            print(f"::error file={rel},line={line},col={col},title={code}::{msg} ({variant} {FBX_DEFINE})")
    if proc.returncode != 0 and not errors:
        print(proc.stdout[-4000:])
        print(proc.stderr[-4000:])
    print(f"{'FAILED' if proc.returncode else 'ok'}: {len(errors)} error(s)")
    return proc.returncode


def main() -> int:
    global ROOT
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--out", default=str(ROOT / ".compile-check"), help="build directory (default .compile-check/)")
    ap.add_argument("--prepare-only", action="store_true", help="write the build directory and stop")
    ap.add_argument("--root", default=str(ROOT), help="the package checkout whose Editor/ and Tests/ to build (default: this script's)")
    args = ap.parse_args()
    ROOT = Path(args.root).resolve()
    if not (ROOT / "Editor").is_dir() or not (ROOT / "Tests").is_dir():
        print(f"error: --root {ROOT} has no Editor/ and Tests/ folders.", file=sys.stderr)
        return 2
    out = Path(args.out).resolve()
    if out == ROOT or (out / "Editor").resolve() == (ROOT / "Editor").resolve():
        print(f"error: --out must not be the package root ({ROOT}); the build directory's Editor/ and Tests/ "
              "are deleted and rewritten on every run.", file=sys.stderr)
        return 2
    prepare(out)
    if args.prepare_only:
        return 0
    rc = 0
    for fbx in (False, True):
        rc |= build(out, fbx)
    return 1 if rc else 0


if __name__ == "__main__":
    sys.exit(main())
