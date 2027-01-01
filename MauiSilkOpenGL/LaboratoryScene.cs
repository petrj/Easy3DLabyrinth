using System.Numerics;

namespace MauiSilkOpenGL;

public sealed class LaboratoryModel
{
    private const float WalkSpeed = 2.4f;
    private const float PlayerRadius = 0.32f;
    private const float RoomHalfSize = 12f;
    private const float DoorHalfWidth = 2f;
    private static readonly (Vector2 Center, Vector2 HalfSize)[] Obstacles =
    [
        (new Vector2(-7f, -10.6f), new Vector2(1.7f, 0.9f)),
        (new Vector2(0f, -10.6f), new Vector2(1.7f, 0.9f)),
        (new Vector2(7f, -10.6f), new Vector2(1.7f, 0.9f)),
        (new Vector2(-9.1f, 1.5f), new Vector2(1f, 2f)),
        (new Vector2(9.1f, 1.5f), new Vector2(1f, 2f)),
        (new Vector2(-9.1f, -1.1f), new Vector2(0.85f, 0.55f)),
        (new Vector2(9.1f, -1.1f), new Vector2(0.85f, 0.55f)),
        (new Vector2(-5.2f, -3.2f), new Vector2(0.9f, 0.42f)),
        (new Vector2(0f, -3.2f), new Vector2(0.9f, 0.42f)),
        (new Vector2(5.2f, -3.2f), new Vector2(0.9f, 0.42f))
    ];
    private readonly object _sync = new();
    private Vector2 _position;
    private float _yaw;
    private float _pitch;

    public LaboratoryModel() => Reset();

    public LaboratorySnapshot CreateSnapshot()
    {
        lock (_sync)
            return new LaboratorySnapshot(_position, _yaw, _pitch);
    }

    public void Reset()
    {
        lock (_sync)
        {
            _position = new Vector2(0f, 4.5f);
            _yaw = 180f;
            _pitch = 0f;
        }
    }

    public void MoveForward(float amount)
    {
        lock (_sync)
        {
            var yaw = _yaw * (MathF.PI / 180f);
            TryMove(new Vector2(MathF.Sin(yaw), MathF.Cos(yaw)) * amount * WalkSpeed);
        }
    }

    public void MoveSideways(float amount)
    {
        lock (_sync)
        {
            var yaw = _yaw * (MathF.PI / 180f);
            TryMove(new Vector2(MathF.Cos(yaw), -MathF.Sin(yaw)) * amount * WalkSpeed);
        }
    }

    public void Rotate(float degrees)
    {
        lock (_sync)
            _yaw = (_yaw + degrees) % 360f;
    }

    public void LookVertical(float degrees)
    {
        lock (_sync)
            _pitch = Math.Clamp(_pitch + degrees, -85f, 85f);
    }

    private void TryMove(Vector2 delta)
    {
        var candidateX = new Vector2(_position.X + delta.X, _position.Y);
        if (CanOccupy(candidateX))
            _position = candidateX;

        var candidateZ = new Vector2(_position.X, _position.Y + delta.Y);
        if (CanOccupy(candidateZ))
            _position = candidateZ;
    }

    private static bool CanOccupy(Vector2 position)
    {
        if (MathF.Abs(position.X) + PlayerRadius > RoomHalfSize - 0.08f ||
            position.Y - PlayerRadius < -RoomHalfSize + 0.08f)
            return false;

        if (position.Y + PlayerRadius > RoomHalfSize - 0.08f &&
            MathF.Abs(position.X) + PlayerRadius > DoorHalfWidth)
            return false;

        return !Obstacles.Any(obstacle =>
            MathF.Abs(position.X - obstacle.Center.X) < obstacle.HalfSize.X + PlayerRadius &&
            MathF.Abs(position.Y - obstacle.Center.Y) < obstacle.HalfSize.Y + PlayerRadius);
    }
}

public readonly record struct LaboratorySnapshot(Vector2 Position, float Yaw, float Pitch = 0f);

internal readonly record struct LaboratoryMeshBatch(string? Texture, int FirstVertex, int VertexCount, bool Transparent = false);

internal readonly record struct LaboratoryMesh(
    float[] Vertices,
    LaboratoryMeshBatch[] Batches,
    LaboratoryCharacterTexture[] CharacterTextures);

internal static class LaboratoryScene
{
    // Scene dimensions, movement distances, and character geometry are in meters.
    private const float RoomHalfSize = 12f;
    private const float RoomHeight = 4.8f;
    internal const float PlayerEyeHeight = 1.62f;
    private const int FloatsPerVertex = 8;
    private const int DefaultCharactersPerRow = 5;
    private const float DefaultCharacterSpacing = 2.7f;
    private const float MaxCharacterRowSpan = 13.0f;
    private static readonly float[] CharacterRowZ = [0f, -1.7f, -5.0f, -6.8f, -8.6f, 2.0f, 7.0f, 8.8f];

    public static LaboratoryMesh CreateMesh()
    {
        var vertices = new List<float>(100_000);
        var batches = new List<LaboratoryMeshBatch>();
        var weaponAssets = LaboratoryWeapon.LoadAll();
        var characterAssets = LaboratoryCharacterModel.LoadAll(
            boneRotationsForAsset: assetPath =>
                weaponAssets.Length > 0 && LaboratoryWeapon.ShouldAttachWeapon(assetPath)
                    ? LaboratoryWeapon.RightHandPose
                    : null);
        var characterTextures = characterAssets.SelectMany(asset => asset.Textures)
            .Concat(weaponAssets.SelectMany(asset => asset.Textures))
            .ToArray();

        AddQuad(vertices, batches,
            new Vector3(-RoomHalfSize, 0, -RoomHalfSize),
            new Vector3(RoomHalfSize, 0, -RoomHalfSize),
            new Vector3(RoomHalfSize, 0, RoomHalfSize),
            new Vector3(-RoomHalfSize, 0, RoomHalfSize),
            Vector3.One, "floor");
        AddQuad(vertices, batches,
            new Vector3(-RoomHalfSize, 0, -RoomHalfSize),
            new Vector3(-RoomHalfSize, 0, RoomHalfSize),
            new Vector3(-RoomHalfSize, RoomHeight, RoomHalfSize),
            new Vector3(-RoomHalfSize, RoomHeight, -RoomHalfSize),
            Vector3.One, "wall");
        AddQuad(vertices, batches,
            new Vector3(RoomHalfSize, 0, RoomHalfSize),
            new Vector3(RoomHalfSize, 0, -RoomHalfSize),
            new Vector3(RoomHalfSize, RoomHeight, -RoomHalfSize),
            new Vector3(RoomHalfSize, RoomHeight, RoomHalfSize),
            Vector3.One, "wall");
        AddQuad(vertices, batches,
            new Vector3(-RoomHalfSize, 0, -RoomHalfSize),
            new Vector3(RoomHalfSize, 0, -RoomHalfSize),
            new Vector3(RoomHalfSize, RoomHeight, -RoomHalfSize),
            new Vector3(-RoomHalfSize, RoomHeight, -RoomHalfSize),
            Vector3.One, "wall");
        AddFrontWall(vertices, batches);
        AddQuad(vertices, batches,
            new Vector3(-RoomHalfSize, RoomHeight, -RoomHalfSize),
            new Vector3(RoomHalfSize, RoomHeight, -RoomHalfSize),
            new Vector3(RoomHalfSize, RoomHeight, RoomHalfSize),
            new Vector3(-RoomHalfSize, RoomHeight, RoomHalfSize),
            Vector3.One, "wall");

        AddLaboratoryFurnishings(vertices, batches);

        var armedIndex = 0;
        var characterPositions = GetCharacterPositions(characterAssets.Length);
        for (var index = 0; index < characterAssets.Length; index++)
        {
            var asset = characterAssets[index];
            var position = characterPositions[index];
            AddHumanoid(vertices, batches, asset, position);
            if (weaponAssets.Length > 0 &&
                LaboratoryWeapon.ShouldAttachWeapon(asset.AssetPath) &&
                LaboratoryWeapon.TryGetRightHandAttachmentTransform(asset, out var weaponTransform))
            {
                var weapon = weaponAssets[armedIndex++ % weaponAssets.Length];
                LaboratoryWeapon.AddWeapon(vertices, batches, weapon, weaponTransform * Matrix4x4.CreateTranslation(position));
            }
        }

        return new LaboratoryMesh(vertices.ToArray(), batches.ToArray(), characterTextures);
    }

    internal static Vector3[] GetCharacterPositions(int count)
    {
        if (count <= 0)
            return [];

        var columns = count <= DefaultCharactersPerRow * CharacterRowZ.Length
            ? DefaultCharactersPerRow
            : (int)MathF.Ceiling((float)count / CharacterRowZ.Length);

        var positions = new Vector3[count];
        for (var index = 0; index < count; index++)
        {
            var row = index / columns;
            var column = index % columns;
            var rowStart = row * columns;
            var rowCount = Math.Min(columns, count - rowStart);
            var spacing = rowCount <= 1
                ? 0f
                : MathF.Min(DefaultCharacterSpacing, MaxCharacterRowSpan / (rowCount - 1));
            var x = (column - (rowCount - 1) * 0.5f) * spacing;
            var z = row < CharacterRowZ.Length
                ? CharacterRowZ[row]
                : CharacterRowZ[^1] + (row - CharacterRowZ.Length + 1) * 1.5f;
            positions[index] = new Vector3(x, 0f, z);
        }
        return positions;
    }

    private static void AddFrontWall(List<float> vertices, List<LaboratoryMeshBatch> batches)
    {
        const float doorHalfWidth = 2f;
        const float doorHeight = 2.5f;
        var z = RoomHalfSize;
        AddQuad(vertices, batches,
            new Vector3(-RoomHalfSize, 0, z), new Vector3(-doorHalfWidth, 0, z),
            new Vector3(-doorHalfWidth, doorHeight, z), new Vector3(-RoomHalfSize, doorHeight, z),
            Vector3.One, "wall");
        AddQuad(vertices, batches,
            new Vector3(doorHalfWidth, 0, z), new Vector3(RoomHalfSize, 0, z),
            new Vector3(RoomHalfSize, doorHeight, z), new Vector3(doorHalfWidth, doorHeight, z),
            Vector3.One, "wall");
        AddQuad(vertices, batches,
            new Vector3(-RoomHalfSize, doorHeight, z), new Vector3(RoomHalfSize, doorHeight, z),
            new Vector3(RoomHalfSize, RoomHeight, z), new Vector3(-RoomHalfSize, RoomHeight, z),
            Vector3.One, "wall");

        var frame = new Vector3(0.23f, 0.24f, 0.21f);
        AddBox(vertices, batches, new Vector3(-doorHalfWidth, doorHeight / 2f, z - 0.12f), new Vector3(0.2f, doorHeight, 0.24f), frame);
        AddBox(vertices, batches, new Vector3(doorHalfWidth, doorHeight / 2f, z - 0.12f), new Vector3(0.2f, doorHeight, 0.24f), frame);
        AddBox(vertices, batches, new Vector3(0, doorHeight, z - 0.12f), new Vector3(doorHalfWidth * 2f + 0.2f, 0.2f, 0.24f), frame);

        var door = new Vector3(0.19f, 0.16f, 0.13f);
        foreach (var side in new[] { -1f, 1f })
        {
            AddBox(vertices, batches, new Vector3(side * (doorHalfWidth - 0.12f), doorHeight / 2f, z - 0.72f), new Vector3(0.12f, doorHeight - 0.08f, 1.35f), door);
            AddBox(vertices, batches, new Vector3(side * (doorHalfWidth - 0.2f), 1.2f, z - 0.12f), new Vector3(0.06f, 0.12f, 0.1f), new Vector3(0.45f, 0.39f, 0.25f));
        }
    }

    public static byte[] CreateTexture(string name, int size, out int width, out int height)
    {
        width = size;
        height = size;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var broadStain = ValueNoise(x * 3f / size, y * 3f / size, 17, 3);
            var fineStain = ValueNoise(x * 13f / size, y * 13f / size, 41, 13);
            var grain = ValueNoise(x * 37f / size, y * 37f / size, 83, 37) - 0.5f;
            var staining = Math.Clamp((0.58f - broadStain) * 0.8f + (0.48f - fineStain) * 0.32f, 0f, 0.45f);
            var shade = Math.Clamp(0.82f + (broadStain - 0.5f) * 0.45f + grain * 0.16f - staining * 0.55f, 0.35f, 1.05f);
            var baseColor = name == "floor"
                ? new Vector3(86f, 83f, 73f)
                : new Vector3(102f, 103f, 91f);
            var color = baseColor * shade;
            if (name == "wall")
                color *= 1f - Math.Clamp((y / (float)size - 0.72f) * 0.12f, 0f, 0.1f);

            var offset = (y * size + x) * 4;
            pixels[offset] = (byte)Math.Clamp(color.X, 0f, 255f);
            pixels[offset + 1] = (byte)Math.Clamp(color.Y, 0f, 255f);
            pixels[offset + 2] = (byte)Math.Clamp(color.Z, 0f, 255f);
            pixels[offset + 3] = 255;
        }
        return pixels;
    }

    private static void AddLaboratoryFurnishings(List<float> vertices, List<LaboratoryMeshBatch> batches)
    {
        var cabinet = new Vector3(0.25f, 0.27f, 0.25f);
        var metal = new Vector3(0.34f, 0.35f, 0.32f);
        var fadedIvory = new Vector3(0.52f, 0.51f, 0.43f);

        foreach (var x in new[] { -7f, 0f, 7f })
        {
            AddBox(vertices, batches, new Vector3(x, 0.78f, -10.6f), new Vector3(3.2f, 1.45f, 1.5f), cabinet);
            AddBox(vertices, batches, new Vector3(x, 1.55f, -10.45f), new Vector3(3.45f, 0.14f, 1.7f), metal);
            AddBox(vertices, batches, new Vector3(x, 2.13f, -11.2f), new Vector3(1.35f, 0.82f, 0.18f), new Vector3(0.08f, 0.1f, 0.09f));
            AddBox(vertices, batches, new Vector3(x, 2.13f, -11.08f), new Vector3(1.18f, 0.66f, 0.035f), new Vector3(0.17f, 0.22f, 0.18f));
            AddBox(vertices, batches, new Vector3(x, 1.68f, -11.16f), new Vector3(0.12f, 0.12f, 0.12f), metal);
            AddBox(vertices, batches, new Vector3(x - 0.9f, 1.87f, -10.8f), new Vector3(0.32f, 0.46f, 0.38f), new Vector3(0.31f, 0.29f, 0.23f));
            AddCylinder(vertices, batches, new Vector3(x + 0.85f, 1.64f, -10.7f), new Vector3(x + 0.85f, 1.82f, -10.7f), 0.055f, 0.055f, fadedIvory, 8);
        }

        foreach (var x in new[] { -9.1f, 9.1f })
        {
            AddBox(vertices, batches, new Vector3(x, 0.92f, 1.5f), new Vector3(1.8f, 0.32f, 3.8f), fadedIvory);
            AddBox(vertices, batches, new Vector3(x, 0.69f, 1.5f), new Vector3(1.58f, 0.12f, 3.55f), new Vector3(0.38f, 0.37f, 0.31f));
            foreach (var dx in new[] { -0.68f, 0.68f })
            foreach (var z in new[] { 0.1f, 2.9f })
                AddCylinder(vertices, batches, new Vector3(x + dx, 0.08f, z), new Vector3(x + dx, 0.68f, z), 0.045f, 0.045f, metal, 8);
            AddBox(vertices, batches, new Vector3(x, 0.75f, -1.1f), new Vector3(1.45f, 1.5f, 0.8f), cabinet);
            AddBox(vertices, batches, new Vector3(x, 0.85f, -0.67f), new Vector3(0.06f, 0.08f, 0.04f), fadedIvory);
        }

        foreach (var x in new[] { -5.2f, 0f, 5.2f })
        {
            var desk = new Vector3(0.29f, 0.3f, 0.27f);
            var computer = new Vector3(0.08f, 0.1f, 0.09f);
            AddBox(vertices, batches, new Vector3(x, 0.76f, -3.2f), new Vector3(1.7f, 0.08f, 0.78f), desk);
            foreach (var dx in new[] { -0.72f, 0.72f })
            foreach (var dz in new[] { -0.3f, 0.3f })
                AddBox(vertices, batches, new Vector3(x + dx, 0.38f, -3.2f + dz), new Vector3(0.07f, 0.72f, 0.07f), desk);
            AddBox(vertices, batches, new Vector3(x, 1.08f, -3.48f), new Vector3(0.62f, 0.42f, 0.1f), computer);
            AddBox(vertices, batches, new Vector3(x, 1.08f, -3.421f), new Vector3(0.54f, 0.33f, 0.018f), new Vector3(0.17f, 0.22f, 0.18f));
            AddBox(vertices, batches, new Vector3(x, 0.82f, -2.96f), new Vector3(0.42f, 0.025f, 0.16f), computer);
        }

        AddBox(vertices, batches, new Vector3(-11.82f, 3.4f, -5.8f), new Vector3(0.18f, 2.1f, 2.1f), cabinet);
        AddBox(vertices, batches, new Vector3(-11.7f, 3.4f, -5.8f), new Vector3(0.06f, 1.72f, 1.72f), new Vector3(0.21f, 0.24f, 0.21f));
        AddBox(vertices, batches, new Vector3(11.82f, 3.4f, -5.8f), new Vector3(0.18f, 2.1f, 2.1f), cabinet);
        AddBox(vertices, batches, new Vector3(11.7f, 3.4f, -5.8f), new Vector3(0.06f, 1.72f, 1.72f), new Vector3(0.21f, 0.24f, 0.21f));
    }

    private static float ValueNoise(float x, float y, int seed, int period)
    {
        var x0 = (int)MathF.Floor(x);
        var y0 = (int)MathF.Floor(y);
        var tx = x - x0;
        var ty = y - y0;
        tx = tx * tx * (3f - 2f * tx);
        ty = ty * ty * (3f - 2f * ty);
        var top = Lerp(HashNoise(x0, y0, seed, period), HashNoise(x0 + 1, y0, seed, period), tx);
        var bottom = Lerp(HashNoise(x0, y0 + 1, seed, period), HashNoise(x0 + 1, y0 + 1, seed, period), tx);
        return Lerp(top, bottom, ty);
    }

    private static float HashNoise(int x, int y, int seed, int period)
    {
        x = (x % period + period) % period;
        y = (y % period + period) % period;
        var hash = unchecked((uint)(x * 374761393 + y * 668265263 + seed * 1442695041));
        hash = (hash ^ (hash >> 13)) * 1274126177;
        hash ^= hash >> 16;
        return (hash & 0x00FFFFFF) / 16777215f;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static void AddHumanoid(List<float> vertices, List<LaboratoryMeshBatch> batches, LaboratoryCharacterAsset asset, Vector3 position)
    {
        foreach (var primitive in asset.Primitives)
        {
            var start = vertices.Count / FloatsPerVertex;
            for (var index = 0; index < primitive.Indices.Length; index += 3)
            for (var corner = 0; corner < 3; corner++)
            {
                var vertexIndex = (int)primitive.Indices[index + corner];
                var normal = primitive.Normals[vertexIndex];
                var color = LaboratoryCharacterModel.GetLitColor(normal, primitive.ColorFactor, primitive.EmissiveFactor);
                AddVertex(vertices, position + primitive.Positions[vertexIndex], primitive.TextureCoordinates[vertexIndex], color);
            }
            AddBatch(batches, primitive.Texture, start, vertices.Count / FloatsPerVertex, primitive.Transparent);
        }
    }

    private static void AddCylinder(List<float> vertices, List<LaboratoryMeshBatch> batches, Vector3 bottom, Vector3 top, float bottomRadius, float topRadius, Vector3 color, int sides = 10)
    {
        var axis = Vector3.Normalize(top - bottom);
        var reference = MathF.Abs(Vector3.Dot(axis, Vector3.UnitY)) > 0.95f ? Vector3.UnitX : Vector3.UnitY;
        var u = Vector3.Normalize(Vector3.Cross(axis, reference));
        var v = Vector3.Normalize(Vector3.Cross(axis, u));
        var start = vertices.Count / FloatsPerVertex;
        for (var side = 0; side < sides; side++)
        {
            var a0 = side * MathF.Tau / sides;
            var a1 = (side + 1) * MathF.Tau / sides;
            var radial0 = u * MathF.Cos(a0) + v * MathF.Sin(a0);
            var radial1 = u * MathF.Cos(a1) + v * MathF.Sin(a1);
            var b0 = bottom + radial0 * bottomRadius;
            var b1 = bottom + radial1 * bottomRadius;
            var t0 = top + radial0 * topRadius;
            var t1 = top + radial1 * topRadius;
            AddTriangle(vertices, b0, radial0, b1, radial1, t1, radial1, color);
            AddTriangle(vertices, b0, radial0, t1, radial1, t0, radial0, color);
        }
        AddBatch(batches, null, start, vertices.Count / FloatsPerVertex);
    }

    private static void AddBox(List<float> vertices, List<LaboratoryMeshBatch> batches, Vector3 center, Vector3 size, Vector3 color)
    {
        var half = size / 2f;
        var p000 = center + new Vector3(-half.X, -half.Y, -half.Z);
        var p001 = center + new Vector3(-half.X, -half.Y, half.Z);
        var p010 = center + new Vector3(-half.X, half.Y, -half.Z);
        var p011 = center + new Vector3(-half.X, half.Y, half.Z);
        var p100 = center + new Vector3(half.X, -half.Y, -half.Z);
        var p101 = center + new Vector3(half.X, -half.Y, half.Z);
        var p110 = center + new Vector3(half.X, half.Y, -half.Z);
        var p111 = center + new Vector3(half.X, half.Y, half.Z);
        AddQuad(vertices, batches, p000, p100, p110, p010, color);
        AddQuad(vertices, batches, p101, p001, p011, p111, color);
        AddQuad(vertices, batches, p001, p000, p010, p011, color);
        AddQuad(vertices, batches, p100, p101, p111, p110, color);
        AddQuad(vertices, batches, p010, p110, p111, p011, color);
        AddQuad(vertices, batches, p001, p101, p100, p000, color);
    }

    private static void AddQuad(List<float> vertices, List<LaboratoryMeshBatch> batches, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 color, string? texture = null)
    {
        var start = vertices.Count / FloatsPerVertex;
        var uvA = Vector2.Zero;
        var uvB = new Vector2(Vector3.Distance(a, b) / 4f, 0f);
        var uvC = new Vector2(uvB.X, Vector3.Distance(a, d) / 4f);
        var uvD = new Vector2(0f, uvC.Y);
        AddTexturedTriangle(vertices, a, uvA, b, uvB, c, uvC, color);
        AddTexturedTriangle(vertices, a, uvA, c, uvC, d, uvD, color);
        AddBatch(batches, texture, start, vertices.Count / FloatsPerVertex);
    }

    private static void AddTriangle(List<float> vertices, Vector3 a, Vector3 b, Vector3 c, Vector3 color) =>
        AddTexturedTriangle(vertices, a, Vector2.Zero, b, Vector2.Zero, c, Vector2.Zero, color);

    private static void AddTriangle(List<float> vertices, Vector3 a, Vector3 uvA, Vector3 b, Vector3 uvB, Vector3 c, Vector3 uvC, Vector3 color) =>
        AddTriangle(vertices, a, new Vector2(uvA.X, uvA.Y), b, new Vector2(uvB.X, uvB.Y), c, new Vector2(uvC.X, uvC.Y), color);

    private static void AddTriangle(List<float> vertices, Vector3 a, Vector2 uvA, Vector3 b, Vector2 uvB, Vector3 c, Vector2 uvC, Vector3 color) =>
        AddTexturedTriangle(vertices, a, uvA, b, uvB, c, uvC, color);

    private static void AddTexturedTriangle(List<float> vertices, Vector3 a, Vector2 uvA, Vector3 b, Vector2 uvB, Vector3 c, Vector2 uvC, Vector3 color)
    {
        AddVertex(vertices, a, uvA, color);
        AddVertex(vertices, b, uvB, color);
        AddVertex(vertices, c, uvC, color);
    }

    private static void AddVertex(List<float> vertices, Vector3 position, Vector2 uv, Vector3 color)
    {
        vertices.Add(position.X);
        vertices.Add(position.Y);
        vertices.Add(position.Z);
        vertices.Add(uv.X);
        vertices.Add(uv.Y);
        vertices.Add(color.X);
        vertices.Add(color.Y);
        vertices.Add(color.Z);
    }

    internal static void AddBatch(List<LaboratoryMeshBatch> batches, string? texture, int start, int end, bool transparent = false)
    {
        var count = end - start;
        if (count == 0)
            return;
        if (batches.Count > 0 && batches[^1].Texture == texture && batches[^1].Transparent == transparent &&
            batches[^1].FirstVertex + batches[^1].VertexCount == start)
        {
            var previous = batches[^1];
            batches[^1] = previous with { VertexCount = previous.VertexCount + count };
            return;
        }
        batches.Add(new LaboratoryMeshBatch(texture, start, count, transparent));
    }
}
