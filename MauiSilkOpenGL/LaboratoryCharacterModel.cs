using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using StbImageSharp;

namespace MauiSilkOpenGL;

internal sealed record LaboratoryCharacterPrimitive(
    string? Texture,
    bool Transparent,
    Vector4 ColorFactor,
    Vector3 EmissiveFactor,
    Vector3[] Positions,
    Vector3[] Normals,
    Vector2[] TextureCoordinates,
    uint[] Indices);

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
    int IndexCount);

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
    internal const int MaxSkinBones = 24;
    internal const int SkinnedFloatsPerVertex = 16;
    private const string CharactersDirectory = "Characters";
    private const string AssetPath = "Characters/lab_human_female.glb";
    private const int MaximumTextureSize = 512;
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
        Func<string, IReadOnlyDictionary<string, Quaternion>?>? staticBoneRotationsForAsset = null)
    {
        var assetPaths = DiscoverAssetPaths();
        var models = new LaboratorySkinnedModel[assetPaths.Length];
        for (var index = 0; index < assetPaths.Length; index++)
        {
            var assetPath = assetPaths[index];
            models[index] = LoadSkinnedCharacter(
                assetPath,
                $"character_{index}",
                targetHeight,
                staticBoneRotationsForAsset?.Invoke(assetPath));
        }
        return models;
    }

    public static LaboratorySkinnedModel LoadSkinnedCharacter(
        string assetPath = AssetPath,
        string texturePrefix = "character",
        float targetHeight = 1.75f,
        IReadOnlyDictionary<string, Quaternion>? staticBoneRotations = null)
    {
        using var assetStream = FileSystem.OpenAppPackageFileAsync(assetPath).GetAwaiter().GetResult();
        try
        {
            return LoadSkinnedCharacter(assetStream, assetPath, texturePrefix, targetHeight, staticBoneRotations);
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
        float maxRealisticExtent = 1.60f)
    {
        var prop = LoadProp(assetPath, texturePrefix, fallbackExtent, minRealisticExtent, maxRealisticExtent);
        var chunks = BuildStaticChunks(prop.Primitives);
        var rootBone = new LaboratoryBoneNode("Root", -1, Matrix4x4.Identity, Matrix4x4.Identity, Matrix4x4.Identity);
        return new LaboratorySkinnedModel(assetPath, chunks, prop.Textures, [rootBone], -1, null);
    }

    public static LaboratoryCharacterAsset LoadProp(
        string assetPath,
        string texturePrefix,
        float fallbackExtent = 0.45f,
        float minRealisticExtent = 0.08f,
        float maxRealisticExtent = 1.60f)
    {
        using var assetStream = FileSystem.OpenAppPackageFileAsync(assetPath).GetAwaiter().GetResult();
        try
        {
            return LoadProp(assetStream, texturePrefix, fallbackExtent, minRealisticExtent, maxRealisticExtent) with { AssetPath = assetPath };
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
        float maxRealisticExtent = 1.60f) =>
        LoadCore(assetStream, texturePrefix, normalizeCharacterHeight: false, targetSize: fallbackExtent, minRealisticExtent, maxRealisticExtent, boneRotations: null);

    internal static LaboratorySkinnedModel LoadSkinnedCharacter(
        Stream assetStream,
        string assetPath,
        string texturePrefix,
        float targetHeight = 1.75f,
        IReadOnlyDictionary<string, Quaternion>? staticBoneRotations = null)
    {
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
            var materials = ReadMaterials(root, texturePrefix);
            var textures = ReadTextures(root, views, binary, texturePrefix);
            var transparentTextures = textures
                .Where(t => t.HasTransparency)
                .Select(t => t.Name)
                .ToHashSet(StringComparer.Ordinal);
            var nodes = root.GetProperty("nodes").EnumerateArray().ToArray();
            var parents = BuildParentIndices(nodes);
            var worldMatrices = BuildWorldMatrices(nodes, parents, staticBoneRotations);
            var skins = ReadSkins(root, accessors, views, binary, worldMatrices);

            // Collect all joint node indices used by skins and collapse finger joints into hand_l / hand_r
            // so the animated skeleton fits comfortably within Android OpenGL ES 2.0 uniform limits (<= 24 bones).
            var (compactBonesRaw, nodeToCompactBone) = BuildCompactSkeleton(root, nodes, parents, worldMatrices);
            var rawPrimitives = new List<SkinnedPrimitiveRaw>();
            var minBounds = new Vector3(float.PositiveInfinity);
            var maxBounds = new Vector3(float.NegativeInfinity);

            for (var nodeIndex = 0; nodeIndex < nodes.Length; nodeIndex++)
            {
                var node = nodes[nodeIndex];
                if (!node.TryGetProperty("mesh", out var meshIndexElement))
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
                        indices));
                }
            }

            if (rawPrimitives.Count == 0 || !float.IsFinite(minBounds.Y) || !float.IsFinite(maxBounds.Y) || maxBounds.Y <= minBounds.Y)
                throw new InvalidDataException("The laboratory GLB character contains no usable mesh.");

            var scale = targetHeight / (maxBounds.Y - minBounds.Y);
            var offset = new Vector3(0f, minBounds.Y * scale, 0f);

            foreach (var primitive in rawPrimitives)
            for (var index = 0; index < primitive.Positions.Length; index++)
                primitive.Positions[index] = primitive.Positions[index] * scale - offset;

            var normalizedBones = NormalizeCompactBones(compactBonesRaw, scale, offset);
            var allNormalizedBones = CollectNormalizedBones(root, nodes, worldMatrices, scale, offset);

            var rightHandBoneIndex = Array.FindIndex(normalizedBones, b => string.Equals(b.Name, "hand_r", StringComparison.Ordinal));
            Matrix4x4? rightHandWeaponLocal = null;
            if (rightHandBoneIndex >= 0 &&
                LaboratoryWeapon.TryGetRightHandAttachmentTransform(allNormalizedBones, out var restSocket))
            {
                rightHandWeaponLocal = restSocket * normalizedBones[rightHandBoneIndex].InverseBind;
            }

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
        IReadOnlyDictionary<string, Quaternion>? boneRotations)
    {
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
            var materials = ReadMaterials(root, texturePrefix);
            var textures = ReadTextures(root, views, binary, texturePrefix);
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
                    primitives.Add(new LaboratoryCharacterPrimitive(material.Texture, effectiveTransparent,
                        material.ColorFactor, material.EmissiveFactor, positions, normals, texCoords, indices));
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

    private static Material[] ReadMaterials(JsonElement root, string texturePrefix)
    {
        if (!root.TryGetProperty("materials", out var materialsElement))
            return [Material.Default];

        var textures = root.TryGetProperty("textures", out var texturesElement) ? texturesElement.EnumerateArray().ToArray() : [];
        return materialsElement.EnumerateArray().Select(material =>
        {
            var factor = Vector4.One;
            string? textureName = null;
            if (material.TryGetProperty("pbrMetallicRoughness", out var pbr))
            {
                if (pbr.TryGetProperty("baseColorFactor", out var factorElement))
                    factor = ReadVector4(factorElement);
                if (pbr.TryGetProperty("baseColorTexture", out var textureElement))
                {
                    var textureIndex = textureElement.GetProperty("index").GetInt32();
                    var imageIndex = textures[textureIndex].GetProperty("source").GetInt32();
                    textureName = $"{texturePrefix}:{imageIndex}";
                }
            }
            var emissive = material.TryGetProperty("emissiveFactor", out var emissiveElement)
                ? ReadVector3(emissiveElement)
                : Vector3.Zero;
            var transparent = material.TryGetProperty("alphaMode", out var alphaMode) && alphaMode.GetString() == "BLEND";
            return new Material(textureName, factor, emissive, transparent);
        }).ToArray();
    }

    private static LaboratoryCharacterTexture[] ReadTextures(JsonElement root, JsonElement[] views, ReadOnlyMemory<byte> binary, string texturePrefix)
    {
        if (!root.TryGetProperty("images", out var imagesElement))
            return [];
        var usedImages = new HashSet<int>();
        foreach (var material in root.TryGetProperty("materials", out var materials) ? materials.EnumerateArray() : [])
        {
            if (!material.TryGetProperty("pbrMetallicRoughness", out var pbr) ||
                !pbr.TryGetProperty("baseColorTexture", out var baseColorTexture))
                continue;
            var textureIndex = baseColorTexture.GetProperty("index").GetInt32();
            usedImages.Add(root.GetProperty("textures")[textureIndex].GetProperty("source").GetInt32());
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
            result.Add(Resize($"{texturePrefix}:{imageIndex}", decoded));
        }
        return result.ToArray();
    }

    private static LaboratoryCharacterTexture Resize(string textureName, ImageResult image)
    {
        var scale = Math.Max(1f, Math.Max(image.Width, image.Height) / (float)MaximumTextureSize);
        var width = Math.Max(1, (int)MathF.Ceiling(image.Width / scale));
        var height = Math.Max(1, (int)MathF.Ceiling(image.Height / scale));
        var pixels = new byte[width * height * 4];
        var hasTransparency = false;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var sourceX = Math.Min(image.Width - 1, (int)(x * scale));
            // glTF 2.0 UV (0,0) is top-left, matching StbImageSharp row 0 uploaded to OpenGL v=0.
            var sourceY = Math.Min(image.Height - 1, (int)(y * scale));
            var srcOffset = (sourceY * image.Width + sourceX) * 4;
            var dstOffset = (y * width + x) * 4;
            Buffer.BlockCopy(image.Data, srcOffset, pixels, dstOffset, 4);
            if (pixels[dstOffset + 3] < 250)
                hasTransparency = true;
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

    private static (List<RawCompactBone> Bones, Dictionary<int, int> NodeToBone) BuildCompactSkeleton(
        JsonElement root,
        JsonElement[] nodes,
        int[] parents,
        Matrix4x4[] worldMatrices)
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
            return (single, new Dictionary<int, int>());
        }

        string GetNodeName(int idx) =>
            nodes[idx].TryGetProperty("name", out var ne) && ne.GetString() is { Length: > 0 } name
                ? name
                : $"bone_{idx}";

        // Identify hand_l / hand_r joints so any descendant finger joints collapse onto their parent hand.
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
            if (FindHandAncestor(joint) >= 0)
                continue;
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
            bones.Add(new RawCompactBone(GetNodeName(nodeIndex), parentBone, worldMatrices[nodeIndex]));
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

        return (bones, nodeToBone);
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
                    primitive.Indices.Length));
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
                                firstIndex, indices.Count - firstIndex));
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
                        firstIndex, indices.Count - firstIndex));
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
                primitive.Indices));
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

    private sealed record Material(string? Texture, Vector4 ColorFactor, Vector3 EmissiveFactor, bool Transparent)
    {
        public static Material Default { get; } = new(null, Vector4.One, Vector3.Zero, false);
    }

    private sealed record Skin(Matrix4x4[] Matrices);
    private readonly record struct Accessor(int BufferView, int ByteOffset, int Count, int ComponentType, string Type);
    private readonly record struct RawCompactBone(string Name, int ParentIndex, Matrix4x4 RestWorld);
    private sealed record SkinnedPrimitiveRaw(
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
        uint[] Indices);
}
