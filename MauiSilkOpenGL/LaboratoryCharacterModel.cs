using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using StbImageSharp;

namespace MauiSilkOpenGL;

internal sealed record LaboratoryCharacterPrimitive(
    string? Texture,
    bool Transparent,
    Vector4 ColorFactor,
    Vector3[] Positions,
    Vector3[] Normals,
    Vector2[] TextureCoordinates,
    uint[] Indices);

internal sealed record LaboratoryCharacterTexture(string Name, int Width, int Height, byte[] Pixels);

internal sealed record LaboratoryCharacterAsset(
    LaboratoryCharacterPrimitive[] Primitives,
    LaboratoryCharacterTexture[] Textures);

internal static class LaboratoryCharacterModel
{
    private const string CharactersDirectory = "Characters";
    private const string AssetPath = "Characters/lab_human_female.glb";
    private const int MaximumTextureSize = 512;
    private static readonly Vector3 KeyLightDirection = Vector3.Normalize(new Vector3(-0.35f, 0.8f, 0.5f));

    public static string[] DiscoverAssetPaths()
    {
#if ANDROID
        var files = global::Android.App.Application.Context.Assets?.List(CharactersDirectory);
        if (files == null)
            return [];

        return files
            .Where(name => name.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(name => $"{CharactersDirectory}/{name}")
            .ToArray();
#elif IOS || MACCATALYST
        var resourceRoot = Foundation.NSBundle.MainBundle.ResourcePath;
        var directory = string.IsNullOrEmpty(resourceRoot)
            ? Path.Combine(AppContext.BaseDirectory, CharactersDirectory)
            : Path.Combine(resourceRoot, CharactersDirectory);
        return DiscoverAssetPathsFromDirectory(directory);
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

        var directory = Path.Combine(packageRoot ?? AppContext.BaseDirectory, CharactersDirectory);
        if (!Directory.Exists(directory))
            directory = Path.Combine(AppContext.BaseDirectory, CharactersDirectory);
        return DiscoverAssetPathsFromDirectory(directory);
#else
        return DiscoverAssetPathsFromDirectory(Path.Combine(AppContext.BaseDirectory, CharactersDirectory));
#endif
    }

    public static LaboratoryCharacterAsset[] LoadAll(float targetHeight = 1.75f)
    {
        var assetPaths = DiscoverAssetPaths();
        var assets = new LaboratoryCharacterAsset[assetPaths.Length];
        for (var index = 0; index < assetPaths.Length; index++)
            assets[index] = Load(assetPaths[index], $"character_{index}", targetHeight);
        return assets;
    }

    public static LaboratoryCharacterAsset Load(string assetPath = AssetPath, string texturePrefix = "character", float targetHeight = 1.75f)
    {
        using var assetStream = FileSystem.OpenAppPackageFileAsync(assetPath).GetAwaiter().GetResult();
        try
        {
            return Load(assetStream, texturePrefix, targetHeight);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"Failed to load laboratory character '{assetPath}': {ex.Message}", ex);
        }
    }

    private static string[] DiscoverAssetPathsFromDirectory(string directory)
    {
        if (!Directory.Exists(directory))
            return [];

        return Directory.EnumerateFiles(directory)
            .Where(path => path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrEmpty(name))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(name => $"{CharactersDirectory}/{name}")
            .ToArray();
    }

    internal static LaboratoryCharacterAsset Load(Stream assetStream, string texturePrefix = "character", float targetHeight = 1.75f)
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
            var nodes = root.GetProperty("nodes").EnumerateArray().ToArray();
            var worldMatrices = BuildWorldMatrices(nodes);
            var skins = ReadSkins(root, accessors, views, binary, worldMatrices);
            var primitives = new List<LaboratoryCharacterPrimitive>();
            var minimumY = float.PositiveInfinity;
            var maximumY = float.NegativeInfinity;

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

                    if (skinIndex >= 0)
                    {
                        if (!attributes.TryGetProperty("JOINTS_0", out var jointsElement) ||
                            !attributes.TryGetProperty("WEIGHTS_0", out var weightsElement))
                            throw new InvalidDataException("The laboratory GLB character is missing skin weights.");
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
                        throw new InvalidDataException("The laboratory GLB character contains invalid triangle indices.");

                    foreach (var position in positions)
                    {
                        minimumY = MathF.Min(minimumY, position.Y);
                        maximumY = MathF.Max(maximumY, position.Y);
                    }
                    primitives.Add(new LaboratoryCharacterPrimitive(material.Texture, material.Transparent,
                        material.ColorFactor, positions, normals, texCoords, indices));
                }
            }

            if (primitives.Count == 0 || !float.IsFinite(minimumY) || !float.IsFinite(maximumY) || maximumY <= minimumY)
                throw new InvalidDataException("The laboratory GLB character contains no usable mesh.");

            var scale = targetHeight / (maximumY - minimumY);
            foreach (var primitive in primitives)
            for (var index = 0; index < primitive.Positions.Length; index++)
            {
                var position = primitive.Positions[index];
                primitive.Positions[index] = new Vector3(position.X * scale, (position.Y - minimumY) * scale, position.Z * scale);
            }

            return new LaboratoryCharacterAsset(primitives.ToArray(), textures.ToArray());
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
            var transparent = material.TryGetProperty("alphaMode", out var alphaMode) && alphaMode.GetString() == "BLEND";
            return new Material(textureName, factor, transparent);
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
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var sourceX = Math.Min(image.Width - 1, (int)(x * scale));
            // glTF 2.0 UV (0,0) is top-left, matching StbImageSharp row 0 uploaded to OpenGL v=0.
            var sourceY = Math.Min(image.Height - 1, (int)(y * scale));
            Buffer.BlockCopy(image.Data, (sourceY * image.Width + sourceX) * 4, pixels, (y * width + x) * 4, 4);
        }
        return new LaboratoryCharacterTexture(textureName, width, height, pixels);
    }

    private static Matrix4x4[] BuildWorldMatrices(JsonElement[] nodes)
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

        var world = new Matrix4x4[nodes.Length];
        var resolved = new bool[nodes.Length];
        Matrix4x4 Resolve(int index, int depth)
        {
            if (depth > nodes.Length)
                throw new InvalidDataException("The laboratory character GLB node hierarchy contains a cycle.");
            if (resolved[index])
                return world[index];
            var local = ReadNodeTransform(nodes[index]);
            world[index] = parents[index] < 0 ? local : local * Resolve(parents[index], depth + 1);
            resolved[index] = true;
            return world[index];
        }

        for (var index = 0; index < nodes.Length; index++)
            Resolve(index, 0);
        return world;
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

    internal static Vector3 GetLitColor(Vector3 normal, Vector4 factor)
    {
        var diffuse = 0.48f + 0.52f * MathF.Max(0f, Vector3.Dot(NormalizeOrDefault(normal), KeyLightDirection));
        return new Vector3(factor.X, factor.Y, factor.Z) * diffuse;
    }

    private sealed record Material(string? Texture, Vector4 ColorFactor, bool Transparent)
    {
        public static Material Default { get; } = new(null, Vector4.One, false);
    }

    private sealed record Skin(Matrix4x4[] Matrices);
    private readonly record struct Accessor(int BufferView, int ByteOffset, int Count, int ComponentType, string Type);
}
