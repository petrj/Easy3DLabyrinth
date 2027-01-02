using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using StbImageSharp;

namespace MauiSilkOpenGL;

internal enum LaboratorySurfaceKind
{
    Default = 0,
    Skin = 1,
    Eye = 2
}

internal sealed record LaboratoryCharacterPrimitive(
    string? Texture,
    bool Transparent,
    Vector4 ColorFactor,
    Vector3 EmissiveFactor,
    Vector3[] Positions,
    Vector3[] Normals,
    Vector2[] TextureCoordinates,
    uint[] Indices,
    string? NormalTexture = null,
    float RoughnessFactor = 0.72f,
    float NormalScale = 1.0f,
    string? MetallicRoughnessTexture = null,
    float MetallicFactor = 0.0f,
    string? OcclusionTexture = null,
    float OcclusionStrength = 1.0f,
    LaboratorySurfaceKind SurfaceKind = LaboratorySurfaceKind.Default);

internal sealed record LaboratoryCharacterTexture(
    string Name,
    int Width,
    int Height,
    byte[] Pixels,
    bool HasTransparency = false);

internal sealed record LaboratoryCharacterAsset(
    LaboratoryCharacterPrimitive[] Primitives,
    LaboratoryCharacterTexture[] Textures,
    IReadOnlyDictionary<string, Matrix4x4> Bones,
    string AssetPath = "");

internal readonly record struct LaboratoryBoneNode(
    string Name,
    int ParentIndex,
    Matrix4x4 RestLocal,
    Matrix4x4 RestWorld,
    Matrix4x4 InverseBind);

internal readonly record struct LaboratorySkinnedBatch(
    string? Texture,
    bool Transparent,
    Vector3 ColorFactor,
    float AlphaFactor,
    Vector3 EmissiveFactor,
    int FirstIndex,
    int IndexCount,
    string? NormalTexture = null,
    float RoughnessFactor = 0.72f,
    float NormalScale = 1.0f,
    string? MetallicRoughnessTexture = null,
    float MetallicFactor = 0.0f,
    string? OcclusionTexture = null,
    float OcclusionStrength = 1.0f,
    LaboratorySurfaceKind SurfaceKind = LaboratorySurfaceKind.Default);

internal sealed record LaboratorySkinnedChunk(
    float[] Vertices,
    ushort[] Indices,
    LaboratorySkinnedBatch[] Batches);

internal sealed record LaboratorySkinnedModel(
    string AssetPath,
    LaboratorySkinnedChunk[] Chunks,
    LaboratoryCharacterTexture[] Textures,
    LaboratoryBoneNode[] Bones,
    int RightHandBoneIndex,
    Matrix4x4? RightHandWeaponLocal);

internal static class LaboratoryCharacterModel
{
    internal const int MaxSkinBones = 28;
    internal const int SkinnedFloatsPerVertex = 16;
    private const string CharactersDirectory = "Characters";
    private const string AssetPath = "Characters/lab_human_female.glb";
    private static readonly Vector3 KeyLightDirection = Vector3.Normalize(new Vector3(-0.35f, 0.8f, 0.5f));

    public static string[] DiscoverAssetPaths() => DiscoverGlbAssetPaths(CharactersDirectory);

    public static string[] DiscoverGlbAssetPaths(string packageDirectory)
    {
#if ANDROID
        var files = global::Android.App.Application.Context.Assets?.List(packageDirectory);
        if (files == null)
            return [];

        return files
            .Where(name => name.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(name => $"{packageDirectory}/{name}")
            .ToArray();
#elif IOS || MACCATALYST
        var resourceRoot = Foundation.NSBundle.MainBundle.ResourcePath;
        var directory = string.IsNullOrEmpty(resourceRoot)
            ? Path.Combine(AppContext.BaseDirectory, packageDirectory)
            : Path.Combine(resourceRoot, packageDirectory);
        return DiscoverAssetPathsFromDirectory(directory, packageDirectory);
#elif WINDOWS
        string? packageRoot = null;
        try
        {
            packageRoot = global::Windows.ApplicationModel.Package.Current.InstalledLocation.Path;
        }
        catch
        {
            // Unpackaged desktop builds do not have a Windows package identity.
        }

        var directory = Path.Combine(packageRoot ?? AppContext.BaseDirectory, packageDirectory);
        if (!Directory.Exists(directory))
            directory = Path.Combine(AppContext.BaseDirectory, packageDirectory);
        return DiscoverAssetPathsFromDirectory(directory, packageDirectory);
#else
        return DiscoverAssetPathsFromDirectory(Path.Combine(AppContext.BaseDirectory, packageDirectory), packageDirectory);
#endif
    }

    public static LaboratoryCharacterAsset[] LoadAll(
        float targetHeight = 1.75f,
        Func<string, IReadOnlyDictionary<string, Quaternion>?>? boneRotationsForAsset = null)
    {
        var assetPaths = DiscoverAssetPaths();
        var assets = new LaboratoryCharacterAsset[assetPaths.Length];
        for (var index = 0; index < assetPaths.Length; index++)
        {
            var assetPath = assetPaths[index];
            assets[index] = Load(assetPath, $"character_{index}", targetHeight, boneRotationsForAsset?.Invoke(assetPath));
        }
        return assets;
    }

    public static LaboratoryCharacterAsset Load(
        string assetPath = AssetPath,
        string texturePrefix = "character",
        float targetHeight = 1.75f,
        IReadOnlyDictionary<string, Quaternion>? boneRotations = null)
    {
        using var assetStream = FileSystem.OpenAppPackageFileAsync(assetPath).GetAwaiter().GetResult();
        try
        {
            return Load(assetStream, texturePrefix, targetHeight, boneRotations) with { AssetPath = assetPath };
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"Failed to load laboratory character '{assetPath}': {ex.Message}", ex);
        }
    }

    public static LaboratorySkinnedModel[] LoadAllSkinned(
        float targetHeight = 1.75f,
        Func<string, IReadOnlyDictionary<string, Quaternion>?>? staticBoneRotationsForAsset = null,
        Func<string, bool>? keepTypingFingersForAsset = null,
        Action<int, int, string>? onProgress = null,
        CancellationToken cancellationToken = default,
        GraphicsQualitySettings? quality = null)
    {
        var q = quality ?? GraphicsQualitySettings.For(GraphicsQualitySettings.DefaultQuality);
        var assetPaths = DiscoverAssetPaths();
        var models = new LaboratorySkinnedModel[assetPaths.Length];
        for (var index = 0; index < assetPaths.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var assetPath = assetPaths[index];
            var name = Path.GetFileName(assetPath);
            onProgress?.Invoke(index, assetPaths.Length, name);
            models[index] = LoadSkinnedCharacter(
                assetPath,
                $"character_{index}",
                targetHeight,
                staticBoneRotationsForAsset?.Invoke(assetPath),
                keepTypingFingersForAsset?.Invoke(assetPath) ?? false,
                q);
            onProgress?.Invoke(index + 1, assetPaths.Length, name);
        }
        return models;
    }

    public static LaboratorySkinnedModel LoadSkinnedCharacter(
        string assetPath = AssetPath,
        string texturePrefix = "character",
        float targetHeight = 1.75f,
        IReadOnlyDictionary<string, Quaternion>? staticBoneRotations = null,
        bool keepTypingFingers = false,
        GraphicsQualitySettings? quality = null)
    {
        using var assetStream = FileSystem.OpenAppPackageFileAsync(assetPath).GetAwaiter().GetResult();
        try
        {
            return LoadSkinnedCharacter(assetStream, assetPath, texturePrefix, targetHeight, staticBoneRotations, keepTypingFingers, quality);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"Failed to load laboratory character '{assetPath}': {ex.Message}", ex);
        }
    }

    public static LaboratorySkinnedModel LoadSkinnedProp(
        string assetPath,
        string texturePrefix,
        float fallbackExtent = 0.45f,
        float minRealisticExtent = 0.08f,
        float maxRealisticExtent = 1.60f,
        GraphicsQualitySettings? quality = null)
    {
        var prop = LoadProp(assetPath, texturePrefix, fallbackExtent, minRealisticExtent, maxRealisticExtent, quality);
        var chunks = BuildStaticChunks(prop.Primitives);
        var rootBone = new LaboratoryBoneNode("Root", -1, Matrix4x4.Identity, Matrix4x4.Identity, Matrix4x4.Identity);
        return new LaboratorySkinnedModel(assetPath, chunks, prop.Textures, [rootBone], -1, null);
    }

    public static LaboratoryCharacterAsset LoadProp(
        string assetPath,
        string texturePrefix,
        float fallbackExtent = 0.45f,
        float minRealisticExtent = 0.08f,
        float maxRealisticExtent = 1.60f,
        GraphicsQualitySettings? quality = null)
    {
        using var assetStream = FileSystem.OpenAppPackageFileAsync(assetPath).GetAwaiter().GetResult();
        try
        {
            return LoadProp(assetStream, texturePrefix, fallbackExtent, minRealisticExtent, maxRealisticExtent, quality) with { AssetPath = assetPath };
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"Failed to load laboratory prop '{assetPath}': {ex.Message}", ex);
        }
    }

    private static string[] DiscoverAssetPathsFromDirectory(string directory, string packageDirectory)
    {
        if (!Directory.Exists(directory))
            return [];

        return Directory.EnumerateFiles(directory)
            .Where(path => path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrEmpty(name))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(name => $"{packageDirectory}/{name}")
            .ToArray();
    }

    internal static LaboratoryCharacterAsset Load(
        Stream assetStream,
        string texturePrefix = "character",
        float targetHeight = 1.75f,
        IReadOnlyDictionary<string, Quaternion>? boneRotations = null) =>
        LoadCore(assetStream, texturePrefix, normalizeCharacterHeight: true, targetSize: targetHeight, minRealisticExtent: 0.08f, maxRealisticExtent: 1.60f, boneRotations);

    internal static LaboratoryCharacterAsset LoadProp(
        Stream assetStream,
        string texturePrefix = "prop",
        float fallbackExtent = 0.45f,
        float minRealisticExtent = 0.08f,
        float maxRealisticExtent = 1.60f,
        GraphicsQualitySettings? quality = null) =>
        LoadCore(assetStream, texturePrefix, normalizeCharacterHeight: false, targetSize: fallbackExtent, minRealisticExtent, maxRealisticExtent, boneRotations: null, quality);

    internal static LaboratorySkinnedModel LoadSkinnedCharacter(
        Stream assetStream,
        string assetPath,
        string texturePrefix,
        float targetHeight = 1.75f,
        IReadOnlyDictionary<string, Quaternion>? staticBoneRotations = null,
        bool keepTypingFingers = false,
        GraphicsQualitySettings? quality = null)
    {
        var q = quality ?? GraphicsQualitySettings.For(GraphicsQualitySettings.DefaultQuality);
        using var memory = new MemoryStream();
        assetStream.CopyTo(memory);
        var data = memory.ToArray();
        var (document, binaryOffset, binaryLength) = ReadGlb(data);
        using (document)
        {
            var root = document.RootElement;
            var binary = data.AsMemory(binaryOffset, binaryLength);
            var views = root.GetProperty("bufferViews").EnumerateArray().ToArray();
            var accessors = root.GetProperty("accessors").EnumerateArray().ToArray();
            var materials = ReadMaterials(root, texturePrefix, q.UseNormalMaps, q.UsePbrMaps);
            var textures = ReadTextures(root, views, binary, texturePrefix, q.MaxCharacterTextureSize, q.UseAreaDownsample, q.UseNormalMaps, q.UsePbrMaps);
            var transparentTextures = textures
                .Where(t => t.HasTransparency)
                .Select(t => t.Name)
                .ToHashSet(StringComparer.Ordinal);
            var nodes = root.GetProperty("nodes").EnumerateArray().ToArray();
            var parents = BuildParentIndices(nodes);
            var worldMatrices = BuildWorldMatrices(nodes, parents, staticBoneRotations);
            var skins = ReadSkins(root, accessors, views, binary, worldMatrices);

            var hasEmbeddedSkins = skins.Length > 0;
            var (compactBonesRaw, nodeToCompactBone, restWorldMatrices) = BuildCompactSkeleton(root, nodes, parents, worldMatrices, skins, keepTypingFingers);
            var rawPrimitives = new List<SkinnedPrimitiveRaw>();
            var minBounds = new Vector3(float.PositiveInfinity);
            var maxBounds = new Vector3(float.NegativeInfinity);
            var dressInKimono = LaboratoryKimonoGenerator.ShouldDressInKimono(assetPath);
            var meshOrdinal = 0;

            for (var nodeIndex = 0; nodeIndex < nodes.Length; nodeIndex++)
            {
                var node = nodes[nodeIndex];
                if (!node.TryGetProperty("mesh", out var meshIndexElement))
                    continue;
                var currentMeshOrdinal = meshOrdinal++;
                var nodeName = node.TryGetProperty("name", out var nodeNameEl) ? nodeNameEl.GetString() ?? string.Empty : string.Empty;
                if (dressInKimono && LaboratoryKimonoGenerator.IsOriginalOutfitNode(nodeName, currentMeshOrdinal))
                    continue;
                var meshIndex = meshIndexElement.GetInt32();
                var skinIndex = node.TryGetProperty("skin", out var skinElement) ? skinElement.GetInt32() : -1;
                int[]? skinJoints = null;
                if (skinIndex >= 0)
                {
                    skinJoints = root.GetProperty("skins")[skinIndex].GetProperty("joints")
                        .EnumerateArray().Select(j => j.GetInt32()).ToArray();
                }

                foreach (var primitive in root.GetProperty("meshes")[meshIndex].GetProperty("primitives").EnumerateArray())
                {
                    var mode = primitive.TryGetProperty("mode", out var modeElement) ? modeElement.GetInt32() : 4;
                    if (mode != 4)
                        throw new InvalidDataException("The laboratory GLB character uses an unsupported primitive mode.");

                    var attributes = primitive.GetProperty("attributes");
                    var positions = ReadVector3(accessors, views, binary, attributes.GetProperty("POSITION").GetInt32());
                    var normals = attributes.TryGetProperty("NORMAL", out var normalElement)
                        ? ReadVector3(accessors, views, binary, normalElement.GetInt32())
                        : CreateDefaultNormals(positions.Length);
                    var texCoords = attributes.TryGetProperty("TEXCOORD_0", out var texCoordElement)
                        ? ReadVector2(accessors, views, binary, texCoordElement.GetInt32())
                        : new Vector2[positions.Length];
                    if (normals.Length != positions.Length || texCoords.Length != positions.Length)
                        throw new InvalidDataException("The laboratory GLB character vertex attributes have inconsistent lengths.");

                    var remappedJoints = new Vector4[positions.Length];
                    var remappedWeights = new Vector4[positions.Length];

                    if (skinIndex >= 0 && skinJoints != null)
                    {
                        if (!attributes.TryGetProperty("JOINTS_0", out var jointsElement) ||
                            !attributes.TryGetProperty("WEIGHTS_0", out var weightsElement))
                            throw new InvalidDataException("The laboratory GLB character is missing skin weights.");

                        var rawJoints = ReadVector4Unsigned(accessors, views, binary, jointsElement.GetInt32());
                        var rawWeights = ReadVector4(accessors, views, binary, weightsElement.GetInt32());

                        // Bake rest pose (plus any static finger grip curl) into model space first.
                        SkinVertices(positions, normals, rawJoints, rawWeights, skins[skinIndex]);

                        for (var v = 0; v < positions.Length; v++)
                            RemapVertexSkin(rawJoints[v], rawWeights[v], skinJoints, nodeToCompactBone, out remappedJoints[v], out remappedWeights[v]);
                    }
                    else
                    {
                        TransformVertices(positions, normals, worldMatrices[nodeIndex]);
                        var fallbackBone = nodeToCompactBone.TryGetValue(nodeIndex, out var mapped) ? mapped : 0;
                        var jVec = new Vector4(fallbackBone, 0f, 0f, 0f);
                        var wVec = new Vector4(1f, 0f, 0f, 0f);
                        for (var v = 0; v < positions.Length; v++)
                        {
                            remappedJoints[v] = jVec;
                            remappedWeights[v] = wVec;
                        }
                    }

                    var materialIndex = primitive.TryGetProperty("material", out var materialElement)
                        ? materialElement.GetInt32()
                        : -1;
                    var material = materialIndex >= 0 ? materials[materialIndex] : Material.Default;
                    var indices = primitive.TryGetProperty("indices", out var indicesElement)
                        ? ReadIndices(accessors, views, binary, indicesElement.GetInt32())
                        : Enumerable.Range(0, positions.Length).Select(index => (uint)index).ToArray();
                    if (indices.Length % 3 != 0 || indices.Any(index => index >= positions.Length))
                        throw new InvalidDataException("The laboratory GLB character contains invalid triangle indices.");

                    foreach (var position in positions)
                    {
                        minBounds = Vector3.Min(minBounds, position);
                        maxBounds = Vector3.Max(maxBounds, position);
                    }

                    var effectiveTransparent = IsEffectivelyTransparent(material, transparentTextures);
                    var surfaceKind = ClassifySurfaceKind(isCharacter: true, nodeIndex, currentMeshOrdinal, nodeName, material, effectiveTransparent);
                    rawPrimitives.Add(new SkinnedPrimitiveRaw(
                        material.Texture,
                        effectiveTransparent,
                        new Vector3(material.ColorFactor.X, material.ColorFactor.Y, material.ColorFactor.Z),
                        material.ColorFactor.W,
                        material.EmissiveFactor,
                        positions,
                        normals,
                        texCoords,
                        remappedJoints,
                        remappedWeights,
                        indices,
                        material.NormalTexture,
                        material.RoughnessFactor,
                        material.NormalScale,
                        material.MetallicRoughnessTexture,
                        material.MetallicFactor,
                        material.OcclusionTexture,
                        material.OcclusionStrength,
                        surfaceKind));
                }
            }

            if (rawPrimitives.Count == 0 || !float.IsFinite(minBounds.Y) || !float.IsFinite(maxBounds.Y) || maxBounds.Y <= minBounds.Y)
                throw new InvalidDataException("The laboratory GLB character contains no usable mesh.");

            var scale = targetHeight / (maxBounds.Y - minBounds.Y);
            var offset = new Vector3(0f, minBounds.Y * scale, 0f);

            foreach (var primitive in rawPrimitives)
            for (var index = 0; index < primitive.Positions.Length; index++)
                primitive.Positions[index] = primitive.Positions[index] * scale - offset;

            var kimonoPrimitiveStart = rawPrimitives.Count;
            if (dressInKimono)
            {
                var bodyPrimitive = rawPrimitives[0];
                var (kimonoPrimitives, kimonoTextures) = LaboratoryKimonoGenerator.Generate(
                    bodyPrimitive.Positions,
                    bodyPrimitive.Joints,
                    bodyPrimitive.Weights,
                    hasEmbeddedSkins,
                    texturePrefix,
                    targetHeight,
                    q);
                rawPrimitives.AddRange(kimonoPrimitives);
                if (kimonoTextures.Length > 0)
                    textures = textures.Concat(kimonoTextures).ToArray();
            }

            LaboratoryBoneNode[] normalizedBones;
            int rightHandBoneIndex;
            Matrix4x4? rightHandWeaponLocal = null;

            if (hasEmbeddedSkins)
            {
                normalizedBones = NormalizeCompactBones(compactBonesRaw, scale, offset);
                var allNormalizedBones = CollectNormalizedBones(root, nodes, restWorldMatrices, scale, offset);
                rightHandBoneIndex = Array.FindIndex(normalizedBones, b => string.Equals(b.Name, "hand_r", StringComparison.Ordinal));
                if (rightHandBoneIndex >= 0 &&
                    LaboratoryWeapon.TryGetRightHandAttachmentTransform(allNormalizedBones, out var restSocket))
                {
                    rightHandWeaponLocal = restSocket * normalizedBones[rightHandBoneIndex].InverseBind;
                }
            }
            else
            {
                // Auto-rig unskinned humanoid meshes (such as an unrigged HumanGen Web export)
                // with a standard humanoid skeleton and smooth capsule skin weights so they walk cleanly.
                normalizedBones = CreateAutoHumanoidSkeleton(targetHeight);
                AssignAutoHumanoidWeights(rawPrimitives, normalizedBones, targetHeight);
                if (dressInKimono && kimonoPrimitiveStart < rawPrimitives.Count)
                    RefineAutoKimonoWeights(rawPrimitives, kimonoPrimitiveStart, targetHeight);
                rightHandBoneIndex = Array.FindIndex(normalizedBones, b => string.Equals(b.Name, "hand_r", StringComparison.Ordinal));
                if (rightHandBoneIndex >= 0)
                {
                    var autoBoneMap = normalizedBones.ToDictionary(b => b.Name, b => b.RestWorld, StringComparer.Ordinal);
                    if (LaboratoryWeapon.TryGetRightHandAttachmentTransform(autoBoneMap, out var restSocket))
                        rightHandWeaponLocal = restSocket * normalizedBones[rightHandBoneIndex].InverseBind;
                }
            }

            LaboratoryPhotorealSkin.TryApply(assetPath, texturePrefix, scale, rawPrimitives, ref textures, q);

            var chunks = BuildSkinnedChunks(rawPrimitives);
            return new LaboratorySkinnedModel(assetPath, chunks, textures, normalizedBones, rightHandBoneIndex, rightHandWeaponLocal);
        }
    }

    private static LaboratoryCharacterAsset LoadCore(
        Stream assetStream,
        string texturePrefix,
        bool normalizeCharacterHeight,
        float targetSize,
        float minRealisticExtent,
        float maxRealisticExtent,
        IReadOnlyDictionary<string, Quaternion>? boneRotations,
        GraphicsQualitySettings? quality = null)
    {
        var q = quality ?? GraphicsQualitySettings.For(GraphicsQualitySettings.DefaultQuality);
        var maxTex = normalizeCharacterHeight ? q.MaxCharacterTextureSize : q.MaxPropTextureSize;
        using var memory = new MemoryStream();
        assetStream.CopyTo(memory);
        var data = memory.ToArray();
        var (document, binaryOffset, binaryLength) = ReadGlb(data);
        using (document)
        {
            var root = document.RootElement;
            var binary = data.AsMemory(binaryOffset, binaryLength);
            var views = root.GetProperty("bufferViews").EnumerateArray().ToArray();
            var accessors = root.GetProperty("accessors").EnumerateArray().ToArray();
            var materials = ReadMaterials(root, texturePrefix, q.UseNormalMaps, q.UsePbrMaps);
            var textures = ReadTextures(root, views, binary, texturePrefix, maxTex, q.UseAreaDownsample, q.UseNormalMaps, q.UsePbrMaps);
            var transparentTextures = textures
                .Where(t => t.HasTransparency)
                .Select(t => t.Name)
                .ToHashSet(StringComparer.Ordinal);
            var nodes = root.GetProperty("nodes").EnumerateArray().ToArray();
            var worldMatrices = BuildWorldMatrices(nodes, boneRotations);
            var skins = ReadSkins(root, accessors, views, binary, worldMatrices);
            var primitives = new List<LaboratoryCharacterPrimitive>();
            var minBounds = new Vector3(float.PositiveInfinity);
            var maxBounds = new Vector3(float.NegativeInfinity);

            for (var nodeIndex = 0; nodeIndex < nodes.Length; nodeIndex++)
            {
                var node = nodes[nodeIndex];
                if (!node.TryGetProperty("mesh", out var meshIndexElement))
                    continue;
                var meshIndex = meshIndexElement.GetInt32();
                var skinIndex = node.TryGetProperty("skin", out var skinElement) ? skinElement.GetInt32() : -1;
                foreach (var primitive in root.GetProperty("meshes")[meshIndex].GetProperty("primitives").EnumerateArray())
                {
                    var mode = primitive.TryGetProperty("mode", out var modeElement) ? modeElement.GetInt32() : 4;
                    if (mode != 4)
                        throw new InvalidDataException("The laboratory GLB model uses an unsupported primitive mode.");

                    var attributes = primitive.GetProperty("attributes");
                    var positions = ReadVector3(accessors, views, binary, attributes.GetProperty("POSITION").GetInt32());
                    var normals = attributes.TryGetProperty("NORMAL", out var normalElement)
                        ? ReadVector3(accessors, views, binary, normalElement.GetInt32())
                        : CreateDefaultNormals(positions.Length);
                    var texCoords = attributes.TryGetProperty("TEXCOORD_0", out var texCoordElement)
                        ? ReadVector2(accessors, views, binary, texCoordElement.GetInt32())
                        : new Vector2[positions.Length];
                    if (normals.Length != positions.Length || texCoords.Length != positions.Length)
                        throw new InvalidDataException("The laboratory GLB model vertex attributes have inconsistent lengths.");

                    if (skinIndex >= 0)
                    {
                        if (!attributes.TryGetProperty("JOINTS_0", out var jointsElement) ||
                            !attributes.TryGetProperty("WEIGHTS_0", out var weightsElement))
                            throw new InvalidDataException("The laboratory GLB model is missing skin weights.");
                        SkinVertices(positions, normals,
                            ReadVector4Unsigned(accessors, views, binary, jointsElement.GetInt32()),
                            ReadVector4(accessors, views, binary, weightsElement.GetInt32()),
                            skins[skinIndex]);
                    }
                    else
                    {
                        TransformVertices(positions, normals, worldMatrices[nodeIndex]);
                    }

                    var materialIndex = primitive.TryGetProperty("material", out var materialElement)
                        ? materialElement.GetInt32()
                        : -1;
                    var material = materialIndex >= 0 ? materials[materialIndex] : Material.Default;
                    var indices = primitive.TryGetProperty("indices", out var indicesElement)
                        ? ReadIndices(accessors, views, binary, indicesElement.GetInt32())
                        : Enumerable.Range(0, positions.Length).Select(index => (uint)index).ToArray();
                    if (indices.Length % 3 != 0 || indices.Any(index => index >= positions.Length))
                        throw new InvalidDataException("The laboratory GLB model contains invalid triangle indices.");

                    foreach (var position in positions)
                    {
                        minBounds = Vector3.Min(minBounds, position);
                        maxBounds = Vector3.Max(maxBounds, position);
                    }
                    var effectiveTransparent = IsEffectivelyTransparent(material, transparentTextures);
                    var nodeName = node.TryGetProperty("name", out var nodeNameEl) ? nodeNameEl.GetString() ?? string.Empty : string.Empty;
                    var surfaceKind = ClassifySurfaceKind(normalizeCharacterHeight, nodeIndex, primitives.Count, nodeName, material, effectiveTransparent);
                    primitives.Add(new LaboratoryCharacterPrimitive(material.Texture, effectiveTransparent,
                        material.ColorFactor, material.EmissiveFactor, positions, normals, texCoords, indices,
                        material.NormalTexture, material.RoughnessFactor, material.NormalScale,
                        material.MetallicRoughnessTexture, material.MetallicFactor,
                        material.OcclusionTexture, material.OcclusionStrength, surfaceKind));
                }
            }

            if (primitives.Count == 0 ||
                !float.IsFinite(minBounds.X) || !float.IsFinite(minBounds.Y) || !float.IsFinite(minBounds.Z) ||
                !float.IsFinite(maxBounds.X) || !float.IsFinite(maxBounds.Y) || !float.IsFinite(maxBounds.Z))
                throw new InvalidDataException("The laboratory GLB model contains no usable mesh.");

            if (normalizeCharacterHeight)
            {
                if (maxBounds.Y <= minBounds.Y)
                    throw new InvalidDataException("The laboratory GLB character contains no usable height.");

                var scale = targetSize / (maxBounds.Y - minBounds.Y);
                foreach (var primitive in primitives)
                for (var index = 0; index < primitive.Positions.Length; index++)
                {
                    var position = primitive.Positions[index];
                    primitive.Positions[index] = new Vector3(position.X * scale, (position.Y - minBounds.Y) * scale, position.Z * scale);
                }

                var bones = CollectNormalizedBones(root, nodes, worldMatrices, scale, new Vector3(0f, minBounds.Y * scale, 0f));
                return new LaboratoryCharacterAsset(primitives.ToArray(), textures.ToArray(), bones);
            }
            else
            {
                var extent = maxBounds - minBounds;
                var maxExtent = MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z));
                if (maxExtent <= 1e-6f)
                    throw new InvalidDataException("The laboratory GLB prop has degenerate bounds.");

                // Preserve authored meter scale when within realistic range; auto-scale cm/mm exports.
                var scale = maxExtent < minRealisticExtent || maxExtent > maxRealisticExtent ? targetSize / maxExtent : 1f;
                var scaledMin = minBounds * scale;
                var scaledMax = maxBounds * scale;

                // Keep the authored pivot if origin (0,0,0) is near the prop; recenter if far off-origin.
                const float pivotMargin = 0.20f;
                var originNearBounds =
                    scaledMin.X - pivotMargin <= 0f && scaledMax.X + pivotMargin >= 0f &&
                    scaledMin.Y - pivotMargin <= 0f && scaledMax.Y + pivotMargin >= 0f &&
                    scaledMin.Z - pivotMargin <= 0f && scaledMax.Z + pivotMargin >= 0f;
                var offset = originNearBounds
                    ? Vector3.Zero
                    : new Vector3((scaledMin.X + scaledMax.X) * 0.5f, scaledMin.Y, (scaledMin.Z + scaledMax.Z) * 0.5f);

                if (scale != 1f || offset != Vector3.Zero)
                {
                    foreach (var primitive in primitives)
                    for (var index = 0; index < primitive.Positions.Length; index++)
                        primitive.Positions[index] = primitive.Positions[index] * scale - offset;
                }

                var bones = CollectNormalizedBones(root, nodes, worldMatrices, scale, offset);
                return new LaboratoryCharacterAsset(primitives.ToArray(), textures.ToArray(), bones);
            }
        }
    }

    private static (JsonDocument Document, int BinaryOffset, int BinaryLength) ReadGlb(byte[] data)
    {
        if (data.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 0x46546C67 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)) != 2 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8)) != data.Length)
            throw new InvalidDataException("The laboratory character is not a valid glTF 2.0 binary file.");

        JsonDocument? document = null;
        var binaryOffset = -1;
        var binaryLength = 0;
        var offset = 12;
        while (offset + 8 <= data.Length)
        {
            var chunkLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset)));
            var chunkType = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4));
            var chunkStart = offset + 8;
            if (chunkLength < 0 || chunkStart + chunkLength > data.Length)
                throw new InvalidDataException("The laboratory character GLB contains an invalid chunk length.");
            if (chunkType == 0x4E4F534A)
                document = JsonDocument.Parse(data.AsMemory(chunkStart, chunkLength));
            else if (chunkType == 0x004E4942)
            {
                binaryOffset = chunkStart;
                binaryLength = chunkLength;
            }
            offset = chunkStart + chunkLength;
        }

        if (document == null || binaryOffset < 0)
        {
            document?.Dispose();
            throw new InvalidDataException("The laboratory character GLB is missing its JSON or binary chunk.");
        }
        return (document, binaryOffset, binaryLength);
    }

    private static Material[] ReadMaterials(JsonElement root, string texturePrefix, bool loadNormalMaps, bool loadPbrMaps)
    {
        if (!root.TryGetProperty("materials", out var materialsElement))
            return [Material.Default];

        var textures = root.TryGetProperty("textures", out var texturesElement) ? texturesElement.EnumerateArray().ToArray() : [];
        return materialsElement.EnumerateArray().Select(material =>
        {
            var materialName = material.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? string.Empty : string.Empty;
            var factor = Vector4.One;
            string? textureName = null;
            string? normalTextureName = null;
            var normalScale = 1.0f;
            string? metallicRoughnessTextureName = null;
            var roughness = 0.72f;
            var metallic = 0.0f;
            string? occlusionTextureName = null;
            var occlusionStrength = 1.0f;
            if (material.TryGetProperty("pbrMetallicRoughness", out var pbr))
            {
                if (pbr.TryGetProperty("baseColorFactor", out var factorElement))
                    factor = ReadVector4(factorElement);
                var hasMrTex = pbr.TryGetProperty("metallicRoughnessTexture", out var mrElement);
                if (hasMrTex)
                {
                    roughness = 1.0f;
                    metallic = 1.0f;
                    if (loadPbrMaps)
                    {
                        var textureIndex = mrElement.GetProperty("index").GetInt32();
                        var imageIndex = textures[textureIndex].GetProperty("source").GetInt32();
                        metallicRoughnessTextureName = $"{texturePrefix}:{imageIndex}";
                    }
                }
                if (pbr.TryGetProperty("roughnessFactor", out var roughnessElement))
                    roughness = Math.Clamp(roughnessElement.GetSingle(), 0.04f, 1.0f);
                if (pbr.TryGetProperty("metallicFactor", out var metallicElement))
                    metallic = Math.Clamp(metallicElement.GetSingle(), 0.0f, 1.0f);
                if (pbr.TryGetProperty("baseColorTexture", out var textureElement))
                {
                    var textureIndex = textureElement.GetProperty("index").GetInt32();
                    var imageIndex = textures[textureIndex].GetProperty("source").GetInt32();
                    textureName = $"{texturePrefix}:{imageIndex}";
                }
            }
            if (loadNormalMaps && material.TryGetProperty("normalTexture", out var normalElement))
            {
                var textureIndex = normalElement.GetProperty("index").GetInt32();
                var imageIndex = textures[textureIndex].GetProperty("source").GetInt32();
                normalTextureName = $"{texturePrefix}:{imageIndex}";
                if (normalElement.TryGetProperty("scale", out var scaleElement))
                    normalScale = Math.Clamp(scaleElement.GetSingle(), 0.0f, 2.0f);
            }
            if (loadPbrMaps && material.TryGetProperty("occlusionTexture", out var occElement))
            {
                var textureIndex = occElement.GetProperty("index").GetInt32();
                var imageIndex = textures[textureIndex].GetProperty("source").GetInt32();
                occlusionTextureName = $"{texturePrefix}:{imageIndex}";
                if (occElement.TryGetProperty("strength", out var strengthElement))
                    occlusionStrength = Math.Clamp(strengthElement.GetSingle(), 0.0f, 1.0f);
            }
            var emissive = material.TryGetProperty("emissiveFactor", out var emissiveElement)
                ? ReadVector3(emissiveElement)
                : Vector3.Zero;
            var transparent = material.TryGetProperty("alphaMode", out var alphaMode) && alphaMode.GetString() == "BLEND";
            return new Material(
                materialName,
                textureName,
                normalTextureName,
                normalScale,
                metallicRoughnessTextureName,
                metallic,
                occlusionTextureName,
                occlusionStrength,
                factor,
                roughness,
                emissive,
                transparent);
        }).ToArray();
    }

    private static LaboratorySurfaceKind ClassifySurfaceKind(
        bool isCharacter,
        int nodeIndex,
        int meshOrdinal,
        string nodeName,
        Material material,
        bool transparent)
    {
        if (!isCharacter)
            return LaboratorySurfaceKind.Default;

        var label = $"{nodeName} {material.Name}";
        if (label.Contains("eyelash", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("eyebrow", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("lash", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("brow", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("hair", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("teeth", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("tongue", StringComparison.OrdinalIgnoreCase))
            return LaboratorySurfaceKind.Default;

        if (label.Contains("eye", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("cornea", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("iris", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("sclera", StringComparison.OrdinalIgnoreCase))
            return LaboratorySurfaceKind.Eye;

        if (label.Contains("skin", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("body", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("head", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("face", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("hand", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("foot", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("feet", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("limb", StringComparison.OrdinalIgnoreCase))
            return LaboratorySurfaceKind.Skin;

        // MakeHuman / HumanGen Web exports leave the primary opaque body mesh unnamed (meshOrdinal == 0),
        // though its nodeIndex may be non-zero when skeleton joints precede mesh nodes (e.g. office_female.glb).
        if ((nodeIndex == 0 || meshOrdinal == 0) && !transparent && material.MetallicFactor < 0.1f && material.RoughnessFactor is >= 0.35f and <= 0.75f)
            return LaboratorySurfaceKind.Skin;

        return LaboratorySurfaceKind.Default;
    }

    private static LaboratoryCharacterTexture[] ReadTextures(
        JsonElement root,
        JsonElement[] views,
        ReadOnlyMemory<byte> binary,
        string texturePrefix,
        int maxTextureSize,
        bool useAreaDownsample,
        bool loadNormalMaps,
        bool loadPbrMaps)
    {
        if (!root.TryGetProperty("images", out var imagesElement))
            return [];
        var usedImages = new HashSet<int>();
        var texturesArray = root.TryGetProperty("textures", out var texturesElement) ? texturesElement.EnumerateArray().ToArray() : [];
        foreach (var material in root.TryGetProperty("materials", out var materials) ? materials.EnumerateArray() : [])
        {
            if (material.TryGetProperty("pbrMetallicRoughness", out var pbr))
            {
                if (pbr.TryGetProperty("baseColorTexture", out var baseColorTexture))
                {
                    var textureIndex = baseColorTexture.GetProperty("index").GetInt32();
                    usedImages.Add(texturesArray[textureIndex].GetProperty("source").GetInt32());
                }
                if (loadPbrMaps && pbr.TryGetProperty("metallicRoughnessTexture", out var mrTexture))
                {
                    var textureIndex = mrTexture.GetProperty("index").GetInt32();
                    usedImages.Add(texturesArray[textureIndex].GetProperty("source").GetInt32());
                }
            }
            if (loadNormalMaps && material.TryGetProperty("normalTexture", out var normalTexture))
            {
                var textureIndex = normalTexture.GetProperty("index").GetInt32();
                usedImages.Add(texturesArray[textureIndex].GetProperty("source").GetInt32());
            }
            if (loadPbrMaps && material.TryGetProperty("occlusionTexture", out var occTexture))
            {
                var textureIndex = occTexture.GetProperty("index").GetInt32();
                usedImages.Add(texturesArray[textureIndex].GetProperty("source").GetInt32());
            }
        }

        var result = new List<LaboratoryCharacterTexture>();
        var imageList = imagesElement.EnumerateArray().ToArray();
        foreach (var imageIndex in usedImages.Order())
        {
            var image = imageList[imageIndex];
            if (!image.TryGetProperty("bufferView", out var viewIndexElement))
                throw new InvalidDataException("The laboratory character GLB has an external texture; embedded textures are required.");
            var view = views[viewIndexElement.GetInt32()];
            var offset = view.TryGetProperty("byteOffset", out var viewOffset) ? viewOffset.GetInt32() : 0;
            var length = view.GetProperty("byteLength").GetInt32();
            var encoded = binary.Slice(offset, length).ToArray();
            using var stream = new MemoryStream(encoded, writable: false);
            var decoded = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
            result.Add(Resize($"{texturePrefix}:{imageIndex}", decoded, maxTextureSize, useAreaDownsample));
        }
        return result.ToArray();
    }

    private static LaboratoryCharacterTexture Resize(string textureName, ImageResult image, int maxTextureSize, bool useAreaDownsample)
    {
        var maxDim = Math.Max(image.Width, image.Height);
        if (maxDim <= maxTextureSize)
        {
            var exactPixels = new byte[image.Width * image.Height * 4];
            Buffer.BlockCopy(image.Data, 0, exactPixels, 0, exactPixels.Length);
            var hasAlpha = false;
            for (var i = 3; i < exactPixels.Length; i += 4)
            {
                if (exactPixels[i] < 250)
                {
                    hasAlpha = true;
                    break;
                }
            }
            return new LaboratoryCharacterTexture(textureName, image.Width, image.Height, exactPixels, hasAlpha);
        }

        var scale = maxDim / (float)maxTextureSize;
        var width = Math.Max(1, (int)MathF.Round(image.Width / scale));
        var height = Math.Max(1, (int)MathF.Round(image.Height / scale));
        var pixels = new byte[width * height * 4];
        var hasTransparency = false;

        if (!useAreaDownsample)
        {
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var sourceX = Math.Min(image.Width - 1, (int)(x * scale));
                var sourceY = Math.Min(image.Height - 1, (int)(y * scale));
                var srcOffset = (sourceY * image.Width + sourceX) * 4;
                var dstOffset = (y * width + x) * 4;
                Buffer.BlockCopy(image.Data, srcOffset, pixels, dstOffset, 4);
                if (pixels[dstOffset + 3] < 250)
                    hasTransparency = true;
            }
            return new LaboratoryCharacterTexture(textureName, width, height, pixels, hasTransparency);
        }

        // Box/area averaging downsampler for crisp, alias-free facial details (eyes, eyelashes, lips).
        var srcData = image.Data;
        var srcW = image.Width;
        var srcH = image.Height;
        var stepX = (float)srcW / width;
        var stepY = (float)srcH / height;

        for (var y = 0; y < height; y++)
        {
            var sy0 = Math.Clamp((int)MathF.Floor(y * stepY), 0, srcH - 1);
            var sy1 = Math.Clamp((int)MathF.Ceiling((y + 1) * stepY), sy0 + 1, srcH);
            for (var x = 0; x < width; x++)
            {
                var sx0 = Math.Clamp((int)MathF.Floor(x * stepX), 0, srcW - 1);
                var sx1 = Math.Clamp((int)MathF.Ceiling((x + 1) * stepX), sx0 + 1, srcW);

                int r = 0, g = 0, b = 0, a = 0, count = 0;
                for (var sy = sy0; sy < sy1; sy++)
                {
                    var rowBase = sy * srcW * 4;
                    for (var sx = sx0; sx < sx1; sx++)
                    {
                        var o = rowBase + sx * 4;
                        r += srcData[o];
                        g += srcData[o + 1];
                        b += srcData[o + 2];
                        a += srcData[o + 3];
                        count++;
                    }
                }

                var dstOffset = (y * width + x) * 4;
                pixels[dstOffset] = (byte)(r / count);
                pixels[dstOffset + 1] = (byte)(g / count);
                pixels[dstOffset + 2] = (byte)(b / count);
                var alpha = (byte)(a / count);
                pixels[dstOffset + 3] = alpha;
                if (alpha < 250)
                    hasTransparency = true;
            }
        }
        return new LaboratoryCharacterTexture(textureName, width, height, pixels, hasTransparency);
    }

    private static bool IsEffectivelyTransparent(Material material, HashSet<string> transparentTextures) =>
        material.Transparent &&
        (material.ColorFactor.W < 0.99f || (material.Texture != null && transparentTextures.Contains(material.Texture)));

    private static int[] BuildParentIndices(JsonElement[] nodes)
    {
        var parents = Enumerable.Repeat(-1, nodes.Length).ToArray();
        for (var parent = 0; parent < nodes.Length; parent++)
        {
            if (!nodes[parent].TryGetProperty("children", out var children))
                continue;
            foreach (var child in children.EnumerateArray())
            {
                var index = child.GetInt32();
                if ((uint)index >= (uint)nodes.Length || parents[index] != -1)
                    throw new InvalidDataException("The laboratory character GLB has an invalid node hierarchy.");
                parents[index] = parent;
            }
        }
        return parents;
    }

    private static Matrix4x4[] BuildWorldMatrices(JsonElement[] nodes, IReadOnlyDictionary<string, Quaternion>? boneRotations) =>
        BuildWorldMatrices(nodes, BuildParentIndices(nodes), boneRotations);

    private static Matrix4x4[] BuildWorldMatrices(JsonElement[] nodes, int[] parents, IReadOnlyDictionary<string, Quaternion>? boneRotations)
    {
        var world = new Matrix4x4[nodes.Length];
        var resolved = new bool[nodes.Length];
        Matrix4x4 Resolve(int index, int depth)
        {
            if (depth > nodes.Length)
                throw new InvalidDataException("The laboratory character GLB node hierarchy contains a cycle.");
            if (resolved[index])
                return world[index];
            var local = ReadNodeTransform(nodes[index]);
            if (boneRotations != null &&
                nodes[index].TryGetProperty("name", out var nameElement) &&
                nameElement.GetString() is { Length: > 0 } nodeName &&
                boneRotations.TryGetValue(nodeName, out var extraRotation))
            {
                local = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(extraRotation)) * local;
            }
            world[index] = parents[index] < 0 ? local : local * Resolve(parents[index], depth + 1);
            resolved[index] = true;
            return world[index];
        }

        for (var index = 0; index < nodes.Length; index++)
            Resolve(index, 0);
        return world;
    }

    private static Matrix4x4[] BuildTranslationOnlyWorldMatrices(JsonElement[] nodes, int[] parents)
    {
        var world = new Matrix4x4[nodes.Length];
        var resolved = new bool[nodes.Length];
        Matrix4x4 Resolve(int index, int depth)
        {
            if (depth > nodes.Length)
                throw new InvalidDataException("The laboratory character GLB node hierarchy contains a cycle.");
            if (resolved[index])
                return world[index];
            var local = ReadNodeTransform(nodes[index]);
            var translated = Matrix4x4.CreateTranslation(local.Translation);
            world[index] = parents[index] < 0 ? translated : translated * Resolve(parents[index], depth + 1);
            resolved[index] = true;
            return world[index];
        }

        for (var index = 0; index < nodes.Length; index++)
            Resolve(index, 0);
        return world;
    }

    private static bool AreSkinsNearIdentity(Skin[] skins)
    {
        if (skins.Length == 0)
            return false;
        foreach (var skin in skins)
        foreach (var m in skin.Matrices)
        {
            var err = MathF.Abs(m.M11 - 1f) + MathF.Abs(m.M22 - 1f) + MathF.Abs(m.M33 - 1f) + MathF.Abs(m.M44 - 1f)
                    + MathF.Abs(m.M12) + MathF.Abs(m.M13) + MathF.Abs(m.M14)
                    + MathF.Abs(m.M21) + MathF.Abs(m.M23) + MathF.Abs(m.M24)
                    + MathF.Abs(m.M31) + MathF.Abs(m.M32) + MathF.Abs(m.M34)
                    + MathF.Abs(m.M41) + MathF.Abs(m.M42) + MathF.Abs(m.M43);
            if (err > 1e-2f)
                return false;
        }
        return true;
    }

    private static readonly Dictionary<string, string> MakeHumanDefaultCanonicalNames = new(StringComparer.Ordinal)
    {
        ["root"]         = "pelvis",
        ["spine05"]      = "spine_01",
        ["spine03"]      = "spine_02",
        ["spine01"]      = "spine_03",
        ["neck01"]       = "neck_01",
        ["head"]         = "head",
        ["clavicle.L"]   = "clavicle_l",
        ["upperarm01.L"] = "upperarm_l",
        ["lowerarm01.L"] = "lowerarm_l",
        ["wrist.L"]      = "hand_l",
        ["clavicle.R"]   = "clavicle_r",
        ["upperarm01.R"] = "upperarm_r",
        ["lowerarm01.R"] = "lowerarm_r",
        ["wrist.R"]      = "hand_r",
        ["upperleg01.L"] = "thigh_l",
        ["lowerleg01.L"] = "calf_l",
        ["foot.L"]       = "foot_l",
        ["upperleg01.R"] = "thigh_r",
        ["lowerleg01.R"] = "calf_r",
        ["foot.R"]       = "foot_r"
    };

    private static readonly HashSet<string> TypingFingerRootBones = new(StringComparer.Ordinal)
    {
        "index_01_l", "middle_01_l", "ring_01_l", "pinky_01_l",
        "index_01_r", "middle_01_r", "ring_01_r", "pinky_01_r"
    };

    private static readonly HashSet<string> CollapsibleAuxiliaryBones = new(StringComparer.Ordinal)
    {
        "ball_l", "ball_r", "clavicle_l", "clavicle_r"
    };

    private static (List<RawCompactBone> Bones, Dictionary<int, int> NodeToBone, Matrix4x4[] RestWorldMatrices) BuildCompactSkeleton(
        JsonElement root,
        JsonElement[] nodes,
        int[] parents,
        Matrix4x4[] worldMatrices,
        Skin[] skins,
        bool keepTypingFingers)
    {
        var allJoints = new List<int>();
        var jointSet = new HashSet<int>();
        if (root.TryGetProperty("skins", out var skinsElement))
        {
            foreach (var skin in skinsElement.EnumerateArray())
            foreach (var joint in skin.GetProperty("joints").EnumerateArray())
            {
                var idx = joint.GetInt32();
                if ((uint)idx < (uint)nodes.Length && jointSet.Add(idx))
                    allJoints.Add(idx);
            }
        }

        if (allJoints.Count == 0)
        {
            var single = new List<RawCompactBone> { new("Root", -1, Matrix4x4.Identity) };
            return (single, new Dictionary<int, int>(), worldMatrices);
        }

        string GetNodeName(int idx) =>
            nodes[idx].TryGetProperty("name", out var ne) && ne.GetString() is { Length: > 0 } name
                ? name
                : $"bone_{idx}";

        // Detect MakeHuman Default 163-bone rig (root, spine05..01, upperleg01.L/R, lowerleg01.L/R, etc.)
        // and collapse it cleanly onto our 20 canonical humanoid bones.
        var allJointNames = new HashSet<string>(allJoints.Select(GetNodeName), StringComparer.Ordinal);
        var isMakeHumanDefaultRig = allJointNames.Contains("upperleg01.L")
                                 && allJointNames.Contains("lowerleg01.L")
                                 && allJointNames.Contains("spine05");

        // When HumanGen Web exports a MakeHuman Default rig while a preview pose is active, the raw mesh vertices
        // remain in standing A-pose and IBM*world == Identity, while node rotations carry the preview pose.
        // Using translation-only rest worlds keeps every joint pivot aligned with the standing A-pose mesh.
        var effectiveRestWorlds = isMakeHumanDefaultRig && AreSkinsNearIdentity(skins)
            ? BuildTranslationOnlyWorldMatrices(nodes, parents)
            : worldMatrices;

        // Identify hand_l / hand_r joints so any descendant finger joints collapse onto their parent hand
        // (except the 8 typing finger root bones when keepTypingFingers is enabled).
        var handNodes = new HashSet<int>();
        foreach (var joint in allJoints)
        {
            var name = GetNodeName(joint);
            if (name is "hand_l" or "hand_r")
                handNodes.Add(joint);
        }

        int FindHandAncestor(int nodeIndex)
        {
            var current = parents[nodeIndex];
            while (current >= 0)
            {
                if (handNodes.Contains(current))
                    return current;
                current = parents[current];
            }
            return -1;
        }

        var keptJoints = new List<int>();
        var keptSet = new HashSet<int>();
        foreach (var joint in allJoints)
        {
            var name = GetNodeName(joint);
            if (isMakeHumanDefaultRig)
            {
                if (!MakeHumanDefaultCanonicalNames.ContainsKey(name))
                    continue;
            }
            else
            {
                if (keepTypingFingers && CollapsibleAuxiliaryBones.Contains(name))
                    continue;
                if (FindHandAncestor(joint) >= 0)
                {
                    if (!keepTypingFingers || !TypingFingerRootBones.Contains(name))
                        continue;
                }
            }
            if (keptJoints.Count < MaxSkinBones)
            {
                keptJoints.Add(joint);
                keptSet.Add(joint);
            }
        }

        // Topologically sort kept joints so every parent appears before its children.
        var orderedJoints = new List<int>(keptJoints.Count);
        var visited = new HashSet<int>();
        void Visit(int nodeIndex)
        {
            if (!visited.Add(nodeIndex))
                return;
            var p = parents[nodeIndex];
            while (p >= 0 && !keptSet.Contains(p))
                p = parents[p];
            if (p >= 0)
                Visit(p);
            orderedJoints.Add(nodeIndex);
        }
        foreach (var joint in keptJoints)
            Visit(joint);

        var nodeToBone = new Dictionary<int, int>();
        var bones = new List<RawCompactBone>(orderedJoints.Count);
        for (var i = 0; i < orderedJoints.Count; i++)
            nodeToBone[orderedJoints[i]] = i;

        for (var i = 0; i < orderedJoints.Count; i++)
        {
            var nodeIndex = orderedJoints[i];
            var p = parents[nodeIndex];
            while (p >= 0 && !nodeToBone.ContainsKey(p))
                p = parents[p];
            var parentBone = p >= 0 ? nodeToBone[p] : -1;
            var rawName = GetNodeName(nodeIndex);
            var canonicalName = isMakeHumanDefaultRig && MakeHumanDefaultCanonicalNames.TryGetValue(rawName, out var mapped)
                ? mapped
                : rawName;
            bones.Add(new RawCompactBone(canonicalName, parentBone, effectiveRestWorlds[nodeIndex]));
        }

        // Map all collapsed joints (e.g., fingers) to their nearest kept ancestor bone.
        foreach (var joint in allJoints)
        {
            if (nodeToBone.ContainsKey(joint))
                continue;
            var p = parents[joint];
            while (p >= 0 && !nodeToBone.ContainsKey(p))
                p = parents[p];
            nodeToBone[joint] = p >= 0 ? nodeToBone[p] : 0;
        }

        return (bones, nodeToBone, effectiveRestWorlds);
    }

    private static LaboratoryBoneNode[] NormalizeCompactBones(
        List<RawCompactBone> rawBones,
        float scale,
        Vector3 offset)
    {
        var restWorlds = new Matrix4x4[rawBones.Count];
        var inverseBinds = new Matrix4x4[rawBones.Count];
        for (var i = 0; i < rawBones.Count; i++)
        {
            var m = rawBones[i].RestWorld;
            var xAxis = NormalizeOrDefault(new Vector3(m.M11, m.M12, m.M13));
            var yAxis = NormalizeOrDefault(new Vector3(m.M21, m.M22, m.M23));
            var zAxis = NormalizeOrDefault(Vector3.Cross(xAxis, yAxis));
            yAxis = NormalizeOrDefault(Vector3.Cross(zAxis, xAxis));
            var pos = m.Translation * scale - offset;

            var restWorld = new Matrix4x4(
                xAxis.X, xAxis.Y, xAxis.Z, 0f,
                yAxis.X, yAxis.Y, yAxis.Z, 0f,
                zAxis.X, zAxis.Y, zAxis.Z, 0f,
                pos.X, pos.Y, pos.Z, 1f);
            restWorlds[i] = restWorld;
            if (!Matrix4x4.Invert(restWorld, out inverseBinds[i]))
                inverseBinds[i] = Matrix4x4.Identity;
        }

        var result = new LaboratoryBoneNode[rawBones.Count];
        for (var i = 0; i < rawBones.Count; i++)
        {
            var parentIndex = rawBones[i].ParentIndex;
            var restLocal = parentIndex < 0
                ? restWorlds[i]
                : restWorlds[i] * inverseBinds[parentIndex];
            result[i] = new LaboratoryBoneNode(
                rawBones[i].Name,
                parentIndex,
                restLocal,
                restWorlds[i],
                inverseBinds[i]);
        }
        return result;
    }

    private static LaboratoryBoneNode[] CreateAutoHumanoidSkeleton(float targetHeight)
    {
        var s = targetHeight / 1.75f;
        // Standard HumanGen Web A-pose joint layout (world-aligned axes: +X left, +Y up, +Z forward).
        (string Name, int Parent, Vector3 Pos)[] specs =
        [
            ("Root",        -1, new Vector3( 0.000f, 0.000f, 0.000f) * s), // 0
            ("pelvis",       0, new Vector3( 0.000f, 0.900f, 0.020f) * s), // 1
            ("thigh_l",      1, new Vector3( 0.105f, 0.885f, 0.015f) * s), // 2
            ("calf_l",       2, new Vector3( 0.148f, 0.490f, 0.030f) * s), // 3
            ("foot_l",       3, new Vector3( 0.180f, 0.090f, 0.020f) * s), // 4
            ("thigh_r",      1, new Vector3(-0.105f, 0.885f, 0.015f) * s), // 5
            ("calf_r",       5, new Vector3(-0.148f, 0.490f, 0.030f) * s), // 6
            ("foot_r",       6, new Vector3(-0.180f, 0.090f, 0.020f) * s), // 7
            ("spine_01",     1, new Vector3( 0.000f, 0.990f, 0.000f) * s), // 8
            ("spine_02",     8, new Vector3( 0.000f, 1.100f, 0.005f) * s), // 9
            ("spine_03",     9, new Vector3( 0.000f, 1.240f, 0.010f) * s), // 10
            ("upperarm_l",  10, new Vector3( 0.180f, 1.400f, 0.015f) * s), // 11
            ("lowerarm_l",  11, new Vector3( 0.345f, 1.215f, 0.035f) * s), // 12
            ("hand_l",      12, new Vector3( 0.465f, 1.080f, 0.175f) * s), // 13
            ("upperarm_r",  10, new Vector3(-0.180f, 1.400f, 0.015f) * s), // 14
            ("lowerarm_r",  14, new Vector3(-0.345f, 1.215f, 0.035f) * s), // 15
            ("hand_r",      15, new Vector3(-0.465f, 1.080f, 0.175f) * s), // 16
            ("neck_01",     10, new Vector3( 0.000f, 1.490f, 0.010f) * s), // 17
            ("head",        17, new Vector3( 0.000f, 1.565f, 0.035f) * s)  // 18
        ];

        var result = new LaboratoryBoneNode[specs.Length];
        for (var i = 0; i < specs.Length; i++)
        {
            var restWorld = Matrix4x4.CreateTranslation(specs[i].Pos);
            var invBind = Matrix4x4.CreateTranslation(-specs[i].Pos);
            var parent = specs[i].Parent;
            var restLocal = parent < 0 ? restWorld : restWorld * result[parent].InverseBind;
            result[i] = new LaboratoryBoneNode(specs[i].Name, parent, restLocal, restWorld, invBind);
        }
        return result;
    }

    private static void AssignAutoHumanoidWeights(
        List<SkinnedPrimitiveRaw> primitives,
        LaboratoryBoneNode[] bones,
        float targetHeight)
    {
        var invS = 1.75f / targetHeight;

        const int Pelvis = 1, ThighL = 2, CalfL = 3, FootL = 4, ThighR = 5, CalfR = 6, FootR = 7;
        const int Spine1 = 8, Spine2 = 9, Spine3 = 10;
        const int UpperArmL = 11, LowerArmL = 12, HandL = 13;
        const int UpperArmR = 14, LowerArmR = 15, HandR = 16;
        const int Neck = 17, Head = 18;

        var shL = bones[UpperArmL].RestWorld.Translation * invS;
        var elL = bones[LowerArmL].RestWorld.Translation * invS;
        var wrL = bones[HandL].RestWorld.Translation * invS;
        var shR = bones[UpperArmR].RestWorld.Translation * invS;
        var elR = bones[LowerArmR].RestWorld.Translation * invS;
        var wrR = bones[HandR].RestWorld.Translation * invS;

        static float Smooth(float edge0, float edge1, float x)
        {
            var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        static float SegmentT(Vector3 p, Vector3 a, Vector3 b)
        {
            var ab = b - a;
            var lenSq = ab.LengthSquared();
            return lenSq > 1e-6f ? Math.Clamp(Vector3.Dot(p - a, ab) / lenSq, 0f, 1f) : 0f;
        }

        static void SetWeights(out Vector4 j, out Vector4 w, int b0, float w0, int b1 = 0, float w1 = 0f, int b2 = 0, float w2 = 0f)
        {
            var sum = w0 + w1 + w2;
            var inv = sum > 1e-6f ? 1f / sum : 1f;
            j = new Vector4(b0, b1, b2, 0f);
            w = new Vector4(w0 * inv, w1 * inv, w2 * inv, 0f);
        }

        foreach (var primitive in primitives)
        {
            for (var v = 0; v < primitive.Positions.Length; v++)
            {
                var p = primitive.Positions[v] * invS;
                var ax = MathF.Abs(p.X);
                var y = p.Y;

                // 1. Arms (in A-pose, shoulders start around |X| > 0.175 above Y=1.26 and forearms/hands sit outside |X| > 0.225).
                if (y > 0.92f && y < 1.50f && (ax > 0.225f || (y > 1.26f && ax > 0.175f)))
                {
                    var isLeft = p.X >= 0f;
                    var sh = isLeft ? shL : shR;
                    var el = isLeft ? elL : elR;
                    var wr = isLeft ? wrL : wrR;
                    var bUpper = isLeft ? UpperArmL : UpperArmR;
                    var bLower = isLeft ? LowerArmL : LowerArmR;
                    var bHand = isLeft ? HandL : HandR;

                    var shoulderBlend = Smooth(0.175f, 0.255f, ax);
                    var tUpper = SegmentT(p, sh, el);
                    var tLower = SegmentT(p, el, wr);
                    var dUpper = Vector3.Distance(p, Vector3.Lerp(sh, el, tUpper));
                    var dLower = Vector3.Distance(p, Vector3.Lerp(el, wr, tLower));
                    var dHand = Vector3.Distance(p, wr);

                    if (dHand < 0.12f || (tLower > 0.82f && dLower <= dUpper + 0.03f))
                    {
                        var handW = Smooth(0.75f, 0.98f, tLower);
                        SetWeights(out primitive.Joints[v], out primitive.Weights[v], bHand, handW, bLower, 1f - handW);
                    }
                    else if (dLower < dUpper)
                    {
                        var lowerW = Smooth(0.0f, 0.28f, tLower);
                        SetWeights(out primitive.Joints[v], out primitive.Weights[v], bLower, lowerW, bUpper, 1f - lowerW);
                    }
                    else
                    {
                        var elbowW = Smooth(0.78f, 1.0f, tUpper) * 0.45f;
                        var upperW = (1f - elbowW) * shoulderBlend;
                        var torsoW = (1f - elbowW) * (1f - shoulderBlend);
                        SetWeights(out primitive.Joints[v], out primitive.Weights[v], bUpper, upperW, Spine3, torsoW, bLower, elbowW);
                    }
                    continue;
                }

                // 2. Legs & pelvis transition (below Y = 0.92m).
                if (y < 0.92f)
                {
                    var isLeft = p.X >= 0f;
                    var bThigh = isLeft ? ThighL : ThighR;
                    var bCalf = isLeft ? CalfL : CalfR;
                    var bFoot = isLeft ? FootL : FootR;

                    if (y < 0.13f)
                    {
                        var calfW = Smooth(0.06f, 0.13f, y);
                        SetWeights(out primitive.Joints[v], out primitive.Weights[v], bFoot, 1f - calfW, bCalf, calfW);
                    }
                    else if (y < 0.54f)
                    {
                        var thighW = Smooth(0.44f, 0.54f, y);
                        SetWeights(out primitive.Joints[v], out primitive.Weights[v], bCalf, 1f - thighW, bThigh, thighW);
                    }
                    else
                    {
                        var pelvisW = Smooth(0.80f, 0.92f, y);
                        // Blend smoothly across inner pelvis center near crotch to avoid tearing suit trousers.
                        var centerPelvis = (1f - Smooth(0.01f, 0.06f, ax)) * Smooth(0.72f, 0.84f, y);
                        var totalPelvis = MathF.Max(pelvisW, centerPelvis);
                        SetWeights(out primitive.Joints[v], out primitive.Weights[v], bThigh, 1f - totalPelvis, Pelvis, totalPelvis);
                    }
                    continue;
                }

                // 3. Torso, neck, and head.
                if (y < 1.04f)
                {
                    var w1 = Smooth(0.92f, 1.04f, y);
                    SetWeights(out primitive.Joints[v], out primitive.Weights[v], Pelvis, 1f - w1, Spine1, w1);
                }
                else if (y < 1.18f)
                {
                    var w2 = Smooth(1.04f, 1.18f, y);
                    SetWeights(out primitive.Joints[v], out primitive.Weights[v], Spine1, 1f - w2, Spine2, w2);
                }
                else if (y < 1.44f)
                {
                    var w3 = Smooth(1.18f, 1.32f, y);
                    SetWeights(out primitive.Joints[v], out primitive.Weights[v], Spine2, 1f - w3, Spine3, w3);
                }
                else if (y < 1.54f)
                {
                    var wn = Smooth(1.44f, 1.52f, y);
                    SetWeights(out primitive.Joints[v], out primitive.Weights[v], Spine3, 1f - wn, Neck, wn);
                }
                else
                {
                    var wh = Smooth(1.52f, 1.58f, y);
                    SetWeights(out primitive.Joints[v], out primitive.Weights[v], Neck, 1f - wh, Head, wh);
                }
            }
        }
    }

    private static void RefineAutoKimonoWeights(
        List<SkinnedPrimitiveRaw> primitives,
        int kimonoStartIndex,
        float targetHeight)
    {
        var invS = 1.75f / targetHeight;
        const int Pelvis = 1, ThighL = 2, ThighR = 5, Spine1 = 8, Spine2 = 9, Spine3 = 10;
        const int UpperArmL = 11, LowerArmL = 12, UpperArmR = 14, LowerArmR = 15;

        static float Smooth(float edge0, float edge1, float x)
        {
            var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        // Kimono primitive order from LaboratoryKimonoGenerator.Generate:
        // [0] jacket torso & skirt, [1] left sleeve, [2] right sleeve, [3] lapel, [4] undershirt, [5] trousers, [6] black belt & tails.
        var jacketPrimitive = primitives[kimonoStartIndex];
        for (var v = 0; v < jacketPrimitive.Positions.Length; v++)
        {
            var p = jacketPrimitive.Positions[v] * invS;
            if (p.Y < 0.92f)
            {
                // Smoothly cross-blend the jacket skirt across the midline while tracking each thigh closely near the bottom hem
                // so bent-knee martial arts stances never poke the trousers through the jacket skirt.
                var sideT = Smooth(-0.09f, 0.09f, p.X);
                var centerExtra = (1f - Smooth(0.02f, 0.10f, MathF.Abs(p.X))) * 0.22f;
                var pelvisW = Math.Clamp(Smooth(0.76f, 0.92f, p.Y) * 0.85f + centerExtra, 0f, 0.95f);
                var rem = 1f - pelvisW;
                jacketPrimitive.Joints[v] = new Vector4(Pelvis, ThighL, ThighR, 0f);
                jacketPrimitive.Weights[v] = new Vector4(pelvisW, rem * sideT, rem * (1f - sideT), 0f);
            }
            else if (p.Y >= 1.04f && p.Y <= 1.46f)
            {
                // Keep torso jacket firmly attached to spine (with only a very soft deltoid follow at outer shoulder cap |X| > 0.20)
                // so raising the arms never rips the ribcage sides.
                var ax = MathF.Abs(p.X);
                if (ax > 0.19f && p.Y > 1.28f)
                {
                    var armW = Smooth(0.19f, 0.25f, ax) * Smooth(1.28f, 1.38f, p.Y) * 0.45f;
                    var upperArm = p.X >= 0f ? UpperArmL : UpperArmR;
                    jacketPrimitive.Joints[v] = new Vector4(Spine3, upperArm, 0f, 0f);
                    jacketPrimitive.Weights[v] = new Vector4(1f - armW, armW, 0f, 0f);
                }
                else if (p.Y < 1.18f)
                {
                    var w2 = Smooth(1.04f, 1.18f, p.Y);
                    jacketPrimitive.Joints[v] = new Vector4(Spine1, Spine2, 0f, 0f);
                    jacketPrimitive.Weights[v] = new Vector4(1f - w2, w2, 0f, 0f);
                }
                else
                {
                    var w3 = Smooth(1.18f, 1.32f, p.Y);
                    jacketPrimitive.Joints[v] = new Vector4(Spine2, Spine3, 0f, 0f);
                    jacketPrimitive.Weights[v] = new Vector4(1f - w3, w3, 0f, 0f);
                }
            }
        }

        // Smooth, continuous arm-axis skinning for left & right kimono sleeves (no hard ax > 0.225 cutoff!).
        if (kimonoStartIndex + 2 < primitives.Count)
        {
            SkinKimonoSleeve(primitives[kimonoStartIndex + 1], isLeft: true);
            SkinKimonoSleeve(primitives[kimonoStartIndex + 2], isLeft: false);
        }

        void SkinKimonoSleeve(SkinnedPrimitiveRaw sleeve, bool isLeft)
        {
            var upperArm = isLeft ? UpperArmL : UpperArmR;
            var lowerArm = isLeft ? LowerArmL : LowerArmR;
            for (var v = 0; v < sleeve.Positions.Length; v++)
            {
                var p = sleeve.Positions[v] * invS;
                var ax = MathF.Abs(p.X);
                // Smoothly blend Spine3 -> UpperArm across the shoulder seam (|X| in 0.165..0.245)
                // and UpperArm -> LowerArm across the elbow (|X| in 0.305..0.375).
                var shoulderBlend = Smooth(0.160f, 0.245f, ax);
                var elbowBlend = Smooth(0.305f, 0.375f, ax) * 0.72f;
                var wSpine = (1f - shoulderBlend) * (1f - elbowBlend);
                var wUpper = shoulderBlend * (1f - elbowBlend);
                var wLower = elbowBlend;
                var sum = wSpine + wUpper + wLower;
                var inv = sum > 1e-6f ? 1f / sum : 1f;
                sleeve.Joints[v] = new Vector4(Spine3, upperArm, lowerArm, 0f);
                sleeve.Weights[v] = new Vector4(wSpine * inv, wUpper * inv, wLower * inv, 0f);
            }
        }

        var beltPrimitive = primitives[^1];
        for (var v = 0; v < beltPrimitive.Positions.Length; v++)
        {
            var p = beltPrimitive.Positions[v] * invS;
            if (p.Y >= 0.94f)
            {
                // Waistband and front knot follow pelvis + lower spine smoothly without distortion.
                var spineW = Smooth(0.96f, 1.03f, p.Y) * 0.45f;
                beltPrimitive.Joints[v] = new Vector4(Pelvis, Spine1, 0f, 0f);
                beltPrimitive.Weights[v] = new Vector4(1f - spineW, spineW, 0f, 0f);
            }
            else
            {
                // Hanging belt tails follow pelvis primarily with gentle thigh drape.
                var thighBone = p.X >= 0f ? ThighL : ThighR;
                var thighW = (1f - Smooth(0.64f, 0.94f, p.Y)) * 0.30f;
                beltPrimitive.Joints[v] = new Vector4(Pelvis, thighBone, 0f, 0f);
                beltPrimitive.Weights[v] = new Vector4(1f - thighW, thighW, 0f, 0f);
            }
        }
    }

    private static void RemapVertexSkin(
        Vector4 rawJoints,
        Vector4 rawWeights,
        int[] skinJoints,
        Dictionary<int, int> nodeToCompactBone,
        out Vector4 outJoints,
        out Vector4 outWeights)
    {
        Span<int> mergedBones = stackalloc int[4];
        Span<float> mergedWeights = stackalloc float[4];
        var count = 0;

        for (var i = 0; i < 4; i++)
        {
            var weight = GetComponent(rawWeights, i);
            if (weight <= 0f)
                continue;
            var skinJointIndex = (int)GetComponent(rawJoints, i);
            var mappedBone = (uint)skinJointIndex < (uint)skinJoints.Length &&
                             nodeToCompactBone.TryGetValue(skinJoints[skinJointIndex], out var compact)
                ? compact
                : 0;

            var existing = -1;
            for (var k = 0; k < count; k++)
            {
                if (mergedBones[k] == mappedBone)
                {
                    existing = k;
                    break;
                }
            }

            if (existing >= 0)
            {
                mergedWeights[existing] += weight;
            }
            else if (count < 4)
            {
                mergedBones[count] = mappedBone;
                mergedWeights[count] = weight;
                count++;
            }
        }

        if (count == 0)
        {
            outJoints = Vector4.Zero;
            outWeights = new Vector4(1f, 0f, 0f, 0f);
            return;
        }

        var totalWeight = 0f;
        for (var k = 0; k < count; k++)
            totalWeight += mergedWeights[k];
        var invTotal = totalWeight > 1e-6f ? 1f / totalWeight : 1f;

        outJoints = new Vector4(
            count > 0 ? mergedBones[0] : 0,
            count > 1 ? mergedBones[1] : 0,
            count > 2 ? mergedBones[2] : 0,
            count > 3 ? mergedBones[3] : 0);
        outWeights = new Vector4(
            count > 0 ? mergedWeights[0] * invTotal : 0f,
            count > 1 ? mergedWeights[1] * invTotal : 0f,
            count > 2 ? mergedWeights[2] * invTotal : 0f,
            count > 3 ? mergedWeights[3] * invTotal : 0f);
    }

    private static LaboratorySkinnedChunk[] BuildSkinnedChunks(List<SkinnedPrimitiveRaw> primitives)
    {
        var chunks = new List<LaboratorySkinnedChunk>();
        var vertices = new List<float>();
        var indices = new List<ushort>();
        var batches = new List<LaboratorySkinnedBatch>();
        var vertexCount = 0;

        void FlushChunk()
        {
            if (indices.Count == 0)
                return;
            chunks.Add(new LaboratorySkinnedChunk(vertices.ToArray(), indices.ToArray(), batches.ToArray()));
            vertices.Clear();
            indices.Clear();
            batches.Clear();
            vertexCount = 0;
        }

        foreach (var primitive in primitives)
        {
            if (primitive.Positions.Length <= ushort.MaxValue)
            {
                if (vertexCount + primitive.Positions.Length > ushort.MaxValue)
                    FlushChunk();

                var baseVertex = vertexCount;
                for (var v = 0; v < primitive.Positions.Length; v++)
                    AppendSkinnedVertex(vertices, primitive.Positions[v], primitive.Normals[v], primitive.TextureCoordinates[v], primitive.Joints[v], primitive.Weights[v]);
                vertexCount += primitive.Positions.Length;

                var firstIndex = indices.Count;
                for (var i = 0; i < primitive.Indices.Length; i++)
                    indices.Add((ushort)(baseVertex + primitive.Indices[i]));

                batches.Add(new LaboratorySkinnedBatch(
                    primitive.Texture,
                    primitive.Transparent,
                    primitive.ColorFactor,
                    primitive.AlphaFactor,
                    primitive.EmissiveFactor,
                    firstIndex,
                    primitive.Indices.Length,
                    primitive.NormalTexture,
                    primitive.RoughnessFactor,
                    primitive.NormalScale,
                    primitive.MetallicRoughnessTexture,
                    primitive.MetallicFactor,
                    primitive.OcclusionTexture,
                    primitive.OcclusionStrength,
                    primitive.SurfaceKind));
            }
            else
            {
                // Fallback for exceptionally dense single primitives (> 65535 vertices): emit triangle chunks.
                FlushChunk();
                var firstIndex = 0;
                for (var i = 0; i < primitive.Indices.Length; i += 3)
                {
                    if (vertexCount + 3 > ushort.MaxValue)
                    {
                        if (indices.Count > firstIndex)
                        {
                            batches.Add(new LaboratorySkinnedBatch(
                                primitive.Texture, primitive.Transparent,
                                primitive.ColorFactor, primitive.AlphaFactor, primitive.EmissiveFactor,
                                firstIndex, indices.Count - firstIndex,
                                primitive.NormalTexture, primitive.RoughnessFactor, primitive.NormalScale,
                                primitive.MetallicRoughnessTexture, primitive.MetallicFactor,
                                primitive.OcclusionTexture, primitive.OcclusionStrength, primitive.SurfaceKind));
                        }
                        FlushChunk();
                        firstIndex = 0;
                    }
                    for (var c = 0; c < 3; c++)
                    {
                        var vi = (int)primitive.Indices[i + c];
                        AppendSkinnedVertex(vertices, primitive.Positions[vi], primitive.Normals[vi], primitive.TextureCoordinates[vi], primitive.Joints[vi], primitive.Weights[vi]);
                        indices.Add((ushort)vertexCount++);
                    }
                }
                if (indices.Count > firstIndex)
                {
                    batches.Add(new LaboratorySkinnedBatch(
                        primitive.Texture, primitive.Transparent,
                        primitive.ColorFactor, primitive.AlphaFactor, primitive.EmissiveFactor,
                        firstIndex, indices.Count - firstIndex,
                        primitive.NormalTexture, primitive.RoughnessFactor, primitive.NormalScale,
                        primitive.MetallicRoughnessTexture, primitive.MetallicFactor,
                        primitive.OcclusionTexture, primitive.OcclusionStrength, primitive.SurfaceKind));
                }
            }
        }

        FlushChunk();
        return chunks.ToArray();
    }

    private static LaboratorySkinnedChunk[] BuildStaticChunks(LaboratoryCharacterPrimitive[] primitives)
    {
        var raw = new List<SkinnedPrimitiveRaw>(primitives.Length);
        var jVec = Vector4.Zero;
        var wVec = new Vector4(1f, 0f, 0f, 0f);
        foreach (var primitive in primitives)
        {
            var joints = new Vector4[primitive.Positions.Length];
            var weights = new Vector4[primitive.Positions.Length];
            Array.Fill(joints, jVec);
            Array.Fill(weights, wVec);
            raw.Add(new SkinnedPrimitiveRaw(
                primitive.Texture,
                primitive.Transparent,
                new Vector3(primitive.ColorFactor.X, primitive.ColorFactor.Y, primitive.ColorFactor.Z),
                primitive.ColorFactor.W,
                primitive.EmissiveFactor,
                primitive.Positions,
                primitive.Normals,
                primitive.TextureCoordinates,
                joints,
                weights,
                primitive.Indices,
                primitive.NormalTexture,
                primitive.RoughnessFactor,
                primitive.NormalScale,
                primitive.MetallicRoughnessTexture,
                primitive.MetallicFactor,
                primitive.OcclusionTexture,
                primitive.OcclusionStrength,
                primitive.SurfaceKind));
        }
        return BuildSkinnedChunks(raw);
    }

    private static void AppendSkinnedVertex(
        List<float> vertices,
        Vector3 position,
        Vector3 normal,
        Vector2 uv,
        Vector4 joints,
        Vector4 weights)
    {
        vertices.Add(position.X);
        vertices.Add(position.Y);
        vertices.Add(position.Z);
        vertices.Add(normal.X);
        vertices.Add(normal.Y);
        vertices.Add(normal.Z);
        vertices.Add(uv.X);
        vertices.Add(uv.Y);
        vertices.Add(joints.X);
        vertices.Add(joints.Y);
        vertices.Add(joints.Z);
        vertices.Add(joints.W);
        vertices.Add(weights.X);
        vertices.Add(weights.Y);
        vertices.Add(weights.Z);
        vertices.Add(weights.W);
    }

    private static IReadOnlyDictionary<string, Matrix4x4> CollectNormalizedBones(
        JsonElement root,
        JsonElement[] nodes,
        Matrix4x4[] worldMatrices,
        float scale,
        Vector3 offset)
    {
        var result = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        var preferredNodes = new HashSet<int>();
        if (root.TryGetProperty("skins", out var skinsElement))
        {
            foreach (var skin in skinsElement.EnumerateArray())
            foreach (var joint in skin.GetProperty("joints").EnumerateArray())
                preferredNodes.Add(joint.GetInt32());
        }

        IEnumerable<int> indices = preferredNodes.Count > 0
            ? preferredNodes
            : Enumerable.Range(0, nodes.Length);

        foreach (var nodeIndex in indices)
        {
            if ((uint)nodeIndex >= (uint)nodes.Length)
                continue;
            if (!nodes[nodeIndex].TryGetProperty("name", out var nameElement) ||
                nameElement.GetString() is not { Length: > 0 } name ||
                result.ContainsKey(name))
                continue;

            var m = worldMatrices[nodeIndex];
            var xAxis = NormalizeOrDefault(new Vector3(m.M11, m.M12, m.M13));
            var yAxis = NormalizeOrDefault(new Vector3(m.M21, m.M22, m.M23));
            var zAxis = NormalizeOrDefault(Vector3.Cross(xAxis, yAxis));
            yAxis = NormalizeOrDefault(Vector3.Cross(zAxis, xAxis));
            var normalizedPos = m.Translation * scale - offset;

            result[name] = new Matrix4x4(
                xAxis.X, xAxis.Y, xAxis.Z, 0f,
                yAxis.X, yAxis.Y, yAxis.Z, 0f,
                zAxis.X, zAxis.Y, zAxis.Z, 0f,
                normalizedPos.X, normalizedPos.Y, normalizedPos.Z, 1f);
        }

        return result;
    }

    private static Matrix4x4 ReadNodeTransform(JsonElement node)
    {
        if (node.TryGetProperty("matrix", out var matrix))
        {
            var values = matrix.EnumerateArray().Select(value => value.GetSingle()).ToArray();
            if (values.Length != 16)
                throw new InvalidDataException("The laboratory character GLB contains an invalid node matrix.");
            return MatrixFromGltf(values);
        }

        var translation = node.TryGetProperty("translation", out var translationElement) ? ReadVector3(translationElement) : Vector3.Zero;
        var scale = node.TryGetProperty("scale", out var scaleElement) ? ReadVector3(scaleElement) : Vector3.One;
        var rotation = Quaternion.Identity;
        if (node.TryGetProperty("rotation", out var rotationElement))
        {
            var values = rotationElement.EnumerateArray().Select(value => value.GetSingle()).ToArray();
            if (values.Length != 4)
                throw new InvalidDataException("The laboratory character GLB contains an invalid node rotation.");
            rotation = Quaternion.Normalize(new Quaternion(values[0], values[1], values[2], values[3]));
        }
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
    }

    private static Skin[] ReadSkins(JsonElement root, JsonElement[] accessors, JsonElement[] views,
        ReadOnlyMemory<byte> binary, Matrix4x4[] worldMatrices)
    {
        if (!root.TryGetProperty("skins", out var skinsElement))
            return [];
        return skinsElement.EnumerateArray().Select(skin =>
        {
            var joints = skin.GetProperty("joints").EnumerateArray().Select(joint => joint.GetInt32()).ToArray();
            var inverseBind = skin.TryGetProperty("inverseBindMatrices", out var accessor)
                ? ReadMatrix4(accessors, views, binary, accessor.GetInt32())
                : Enumerable.Repeat(Matrix4x4.Identity, joints.Length).ToArray();
            if (inverseBind.Length != joints.Length || joints.Any(joint => (uint)joint >= (uint)worldMatrices.Length))
                throw new InvalidDataException("The laboratory character GLB contains an invalid skin definition.");
            var matrices = new Matrix4x4[joints.Length];
            for (var index = 0; index < joints.Length; index++)
                matrices[index] = inverseBind[index] * worldMatrices[joints[index]];
            return new Skin(matrices);
        }).ToArray();
    }

    private static void SkinVertices(Vector3[] positions, Vector3[] normals, Vector4[] joints, Vector4[] weights, Skin skin)
    {
        if (joints.Length != positions.Length || weights.Length != positions.Length)
            throw new InvalidDataException("The laboratory character GLB skin attributes have inconsistent lengths.");
        for (var index = 0; index < positions.Length; index++)
        {
            var sourcePosition = positions[index];
            var sourceNormal = normals[index];
            var position = Vector3.Zero;
            var normal = Vector3.Zero;
            var totalWeight = 0f;
            for (var influence = 0; influence < 4; influence++)
            {
                var weight = GetComponent(weights[index], influence);
                if (weight <= 0f)
                    continue;
                var joint = (int)GetComponent(joints[index], influence);
                if ((uint)joint >= (uint)skin.Matrices.Length)
                    throw new InvalidDataException("The laboratory character GLB refers to a missing skin joint.");
                position += Vector3.Transform(sourcePosition, skin.Matrices[joint]) * weight;
                normal += Vector3.TransformNormal(sourceNormal, skin.Matrices[joint]) * weight;
                totalWeight += weight;
            }
            if (totalWeight > 0f)
            {
                positions[index] = position / totalWeight;
                normals[index] = NormalizeOrDefault(normal / totalWeight);
            }
        }
    }

    private static void TransformVertices(Vector3[] positions, Vector3[] normals, Matrix4x4 transform)
    {
        if (!Matrix4x4.Invert(transform, out var inverse))
            throw new InvalidDataException("The laboratory character GLB contains a singular node transform.");
        var normalTransform = Matrix4x4.Transpose(inverse);
        for (var index = 0; index < positions.Length; index++)
        {
            positions[index] = Vector3.Transform(positions[index], transform);
            normals[index] = NormalizeOrDefault(Vector3.TransformNormal(normals[index], normalTransform));
        }
    }

    private static Vector3[] ReadVector3(JsonElement[] accessors, JsonElement[] views, ReadOnlyMemory<byte> binary, int accessorIndex)
    {
        var accessor = GetAccessor(accessors, accessorIndex, "VEC3");
        var result = new Vector3[accessor.Count];
        for (var index = 0; index < result.Length; index++)
            result[index] = new Vector3(ReadFloat(accessor, views, binary, index, 0), ReadFloat(accessor, views, binary, index, 1), ReadFloat(accessor, views, binary, index, 2));
        return result;
    }

    private static Vector2[] ReadVector2(JsonElement[] accessors, JsonElement[] views, ReadOnlyMemory<byte> binary, int accessorIndex)
    {
        var accessor = GetAccessor(accessors, accessorIndex, "VEC2");
        var result = new Vector2[accessor.Count];
        for (var index = 0; index < result.Length; index++)
            result[index] = new Vector2(ReadFloat(accessor, views, binary, index, 0), ReadFloat(accessor, views, binary, index, 1));
        return result;
    }

    private static Vector4[] ReadVector4(JsonElement[] accessors, JsonElement[] views, ReadOnlyMemory<byte> binary, int accessorIndex)
    {
        var accessor = GetAccessor(accessors, accessorIndex, "VEC4");
        var result = new Vector4[accessor.Count];
        for (var index = 0; index < result.Length; index++)
            result[index] = new Vector4(ReadFloat(accessor, views, binary, index, 0), ReadFloat(accessor, views, binary, index, 1), ReadFloat(accessor, views, binary, index, 2), ReadFloat(accessor, views, binary, index, 3));
        return result;
    }

    private static Vector4[] ReadVector4Unsigned(JsonElement[] accessors, JsonElement[] views, ReadOnlyMemory<byte> binary, int accessorIndex)
    {
        var accessor = GetAccessor(accessors, accessorIndex, "VEC4");
        if (accessor.ComponentType is not (5121 or 5123))
            throw new InvalidDataException("The laboratory character GLB uses an unsupported joint index format.");
        var result = new Vector4[accessor.Count];
        for (var index = 0; index < result.Length; index++)
            result[index] = new Vector4(ReadInteger(accessor, views, binary, index, 0), ReadInteger(accessor, views, binary, index, 1), ReadInteger(accessor, views, binary, index, 2), ReadInteger(accessor, views, binary, index, 3));
        return result;
    }

    private static uint[] ReadIndices(JsonElement[] accessors, JsonElement[] views, ReadOnlyMemory<byte> binary, int accessorIndex)
    {
        var accessor = GetAccessor(accessors, accessorIndex, "SCALAR");
        if (accessor.ComponentType is not (5121 or 5123 or 5125))
            throw new InvalidDataException("The laboratory character GLB uses an unsupported index format.");
        var result = new uint[accessor.Count];
        for (var index = 0; index < result.Length; index++)
            result[index] = (uint)ReadInteger(accessor, views, binary, index, 0);
        return result;
    }

    private static Matrix4x4[] ReadMatrix4(JsonElement[] accessors, JsonElement[] views, ReadOnlyMemory<byte> binary, int accessorIndex)
    {
        var accessor = GetAccessor(accessors, accessorIndex, "MAT4");
        var result = new Matrix4x4[accessor.Count];
        for (var index = 0; index < result.Length; index++)
        {
            var values = new float[16];
            for (var component = 0; component < values.Length; component++)
                values[component] = ReadFloat(accessor, views, binary, index, component);
            result[index] = MatrixFromGltf(values);
        }
        return result;
    }

    private static Accessor GetAccessor(JsonElement[] accessors, int index, string expectedType)
    {
        var element = accessors[index];
        var type = element.GetProperty("type").GetString();
        if (type != expectedType)
            throw new InvalidDataException($"The laboratory character GLB expected {expectedType} data but found {type}.");
        var view = element.GetProperty("bufferView").GetInt32();
        var viewOffset = element.TryGetProperty("byteOffset", out var accessorOffset) ? accessorOffset.GetInt32() : 0;
        var componentType = element.GetProperty("componentType").GetInt32();
        var count = element.GetProperty("count").GetInt32();
        return new Accessor(view, viewOffset, count, componentType, type!);
    }

    private static float ReadFloat(Accessor accessor, JsonElement[] views, ReadOnlyMemory<byte> binary, int index, int component)
    {
        if (accessor.ComponentType != 5126)
            throw new InvalidDataException("The laboratory character GLB contains a non-float vertex attribute.");
        var offset = GetElementOffset(accessor, views, index, component, 4);
        return BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(binary.Span.Slice(offset, 4)));
    }

    private static int ReadInteger(Accessor accessor, JsonElement[] views, ReadOnlyMemory<byte> binary, int index, int component)
    {
        var size = accessor.ComponentType switch
        {
            5121 => 1,
            5123 => 2,
            5125 => 4,
            _ => throw new InvalidDataException("The laboratory character GLB contains an unsupported integer attribute.")
        };
        var offset = GetElementOffset(accessor, views, index, component, size);
        return size switch
        {
            1 => binary.Span[offset],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(binary.Span.Slice(offset, 2)),
            _ => checked((int)BinaryPrimitives.ReadUInt32LittleEndian(binary.Span.Slice(offset, 4)))
        };
    }

    private static int GetElementOffset(Accessor accessor, JsonElement[] views, int index, int component, int componentSize)
    {
        var view = views[accessor.BufferView];
        var start = view.TryGetProperty("byteOffset", out var offsetElement) ? offsetElement.GetInt32() : 0;
        var stride = view.TryGetProperty("byteStride", out var strideElement) ? strideElement.GetInt32() : ComponentCount(accessor.Type) * componentSize;
        return checked(start + accessor.ByteOffset + index * stride + component * componentSize);
    }

    private static int ComponentCount(string type) => type switch
    {
        "SCALAR" => 1,
        "VEC2" => 2,
        "VEC3" => 3,
        "VEC4" or "MAT2" => 4,
        "MAT3" => 9,
        "MAT4" => 16,
        _ => throw new InvalidDataException("The laboratory character GLB contains an unsupported accessor type.")
    };

    private static Matrix4x4 MatrixFromGltf(float[] values) => new(
        values[0], values[1], values[2], values[3],
        values[4], values[5], values[6], values[7],
        values[8], values[9], values[10], values[11],
        values[12], values[13], values[14], values[15]);

    private static Vector3 ReadVector3(JsonElement value)
    {
        var values = value.EnumerateArray().Select(item => item.GetSingle()).ToArray();
        return values.Length == 3 ? new Vector3(values[0], values[1], values[2]) : throw new InvalidDataException("The laboratory character GLB contains an invalid VEC3 value.");
    }

    private static Vector4 ReadVector4(JsonElement value)
    {
        var values = value.EnumerateArray().Select(item => item.GetSingle()).ToArray();
        return values.Length == 4 ? new Vector4(values[0], values[1], values[2], values[3]) : throw new InvalidDataException("The laboratory character GLB contains an invalid VEC4 value.");
    }

    private static Vector3[] CreateDefaultNormals(int count) => Enumerable.Repeat(Vector3.UnitY, count).ToArray();
    private static Vector3 NormalizeOrDefault(Vector3 value) => value.LengthSquared() > 1e-12f ? Vector3.Normalize(value) : Vector3.UnitY;
    private static float GetComponent(Vector4 value, int component) => component switch { 0 => value.X, 1 => value.Y, 2 => value.Z, _ => value.W };

    internal static Vector3 GetLitColor(Vector3 normal, Vector4 factor, Vector3 emissive = default)
    {
        var diffuse = 0.48f + 0.52f * MathF.Max(0f, Vector3.Dot(NormalizeOrDefault(normal), KeyLightDirection));
        var lit = new Vector3(factor.X, factor.Y, factor.Z) * diffuse;
        return Vector3.Clamp(Vector3.Max(lit, emissive), Vector3.Zero, Vector3.One);
    }

    private sealed record Material(
        string Name,
        string? Texture,
        string? NormalTexture,
        float NormalScale,
        string? MetallicRoughnessTexture,
        float MetallicFactor,
        string? OcclusionTexture,
        float OcclusionStrength,
        Vector4 ColorFactor,
        float RoughnessFactor,
        Vector3 EmissiveFactor,
        bool Transparent)
    {
        public static Material Default { get; } = new(
            string.Empty, null, null, 1.0f, null, 0.0f, null, 1.0f, Vector4.One, 0.72f, Vector3.Zero, false);
    }

    private sealed record Skin(Matrix4x4[] Matrices);
    private readonly record struct Accessor(int BufferView, int ByteOffset, int Count, int ComponentType, string Type);
    private readonly record struct RawCompactBone(string Name, int ParentIndex, Matrix4x4 RestWorld);
    internal sealed record SkinnedPrimitiveRaw(
        string? Texture,
        bool Transparent,
        Vector3 ColorFactor,
        float AlphaFactor,
        Vector3 EmissiveFactor,
        Vector3[] Positions,
        Vector3[] Normals,
        Vector2[] TextureCoordinates,
        Vector4[] Joints,
        Vector4[] Weights,
        uint[] Indices,
        string? NormalTexture = null,
        float RoughnessFactor = 0.72f,
        float NormalScale = 1.0f,
        string? MetallicRoughnessTexture = null,
        float MetallicFactor = 0.0f,
        string? OcclusionTexture = null,
        float OcclusionStrength = 1.0f,
        LaboratorySurfaceKind SurfaceKind = LaboratorySurfaceKind.Default);
}
