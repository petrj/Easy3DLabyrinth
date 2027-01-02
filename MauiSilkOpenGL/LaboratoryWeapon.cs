using System.Numerics;

namespace MauiSilkOpenGL;

internal static class LaboratoryWeapon
{
    private const string WeaponsDirectory = "Weapons";
    private const float DegreesToRadians = MathF.PI / 180f;
    private const int FloatsPerVertex = 8;

    public static IReadOnlyDictionary<string, Quaternion> RightHandArmPose { get; } = CreateRightHandArmPose();
    public static IReadOnlyDictionary<string, Quaternion> RightHandFingerPose { get; } = CreateRightHandFingerPose();
    public static IReadOnlyDictionary<string, Quaternion> RightHandPose { get; } = CreateRightHandPose();

    public static bool ShouldAttachWeapon(string assetPath) =>
        Path.GetFileNameWithoutExtension(assetPath).StartsWith("soldier", StringComparison.OrdinalIgnoreCase);

    public static string[] DiscoverAssetPaths() => LaboratoryCharacterModel.DiscoverGlbAssetPaths(WeaponsDirectory);

    public static LaboratoryCharacterAsset[] LoadAll()
    {
        var assetPaths = DiscoverAssetPaths();
        var assets = new LaboratoryCharacterAsset[assetPaths.Length];
        for (var index = 0; index < assetPaths.Length; index++)
            assets[index] = LaboratoryCharacterModel.LoadProp(assetPaths[index], $"weapon_{index}");
        return assets;
    }

    public static LaboratorySkinnedModel[] LoadAllSkinned(
        Action<int, int, string>? onProgress = null,
        CancellationToken cancellationToken = default,
        GraphicsQualitySettings? quality = null)
    {
        var assetPaths = DiscoverAssetPaths();
        var models = new LaboratorySkinnedModel[assetPaths.Length];
        for (var index = 0; index < assetPaths.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(assetPaths[index]);
            onProgress?.Invoke(index, assetPaths.Length, name);
            models[index] = LaboratoryCharacterModel.LoadSkinnedProp(assetPaths[index], $"weapon_{index}", quality: quality);
            onProgress?.Invoke(index + 1, assetPaths.Length, name);
        }
        return models;
    }

    private static IReadOnlyDictionary<string, Quaternion> CreateRightHandArmPose() =>
        new Dictionary<string, Quaternion>(StringComparer.Ordinal)
        {
            // Bring right upper arm slightly inward and forward from A-pose.
            ["upperarm_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 26f * DegreesToRadians)
                           * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -14f * DegreesToRadians),
            // Bend right elbow into a natural forward ready stance.
            ["lowerarm_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -24f * DegreesToRadians)
                           * Quaternion.CreateFromAxisAngle(Vector3.UnitY, 14f * DegreesToRadians)
                           * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 14f * DegreesToRadians),
            // Level the wrist so the palm faces inward (+X) and knuckles point forward (+Z).
            ["hand_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 4f * DegreesToRadians)
                       * Quaternion.CreateFromAxisAngle(Vector3.UnitY, -4f * DegreesToRadians)
                       * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 10f * DegreesToRadians)
        };

    private static IReadOnlyDictionary<string, Quaternion> CreateRightHandFingerPose() =>
        new Dictionary<string, Quaternion>(StringComparer.Ordinal)
        {
            // Index finger lightly curved along the trigger / guard.
            ["index_01_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 28f * DegreesToRadians),
            ["index_02_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 34f * DegreesToRadians),
            ["index_03_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 22f * DegreesToRadians),

            // Middle, ring, and pinky curled firmly around the pistol grip.
            ["middle_01_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 62f * DegreesToRadians),
            ["middle_02_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 68f * DegreesToRadians),
            ["middle_03_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 45f * DegreesToRadians),

            ["ring_01_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 66f * DegreesToRadians),
            ["ring_02_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 70f * DegreesToRadians),
            ["ring_03_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 45f * DegreesToRadians),

            ["pinky_01_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 68f * DegreesToRadians),
            ["pinky_02_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 68f * DegreesToRadians),
            ["pinky_03_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 42f * DegreesToRadians),

            // Thumb wrapped over the upper side of the grip.
            ["thumb_01_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 18f * DegreesToRadians)
                           * Quaternion.CreateFromAxisAngle(Vector3.UnitY, 22f * DegreesToRadians),
            ["thumb_02_r"] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 14f * DegreesToRadians)
                           * Quaternion.CreateFromAxisAngle(Vector3.UnitY, 28f * DegreesToRadians),

            // Equivalent right-hand finger curls for MakeHuman Default 163-bone rigs (finger1=thumb .. finger5=pinky).
            ["finger2-1.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 28f * DegreesToRadians),
            ["finger2-2.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 34f * DegreesToRadians),
            ["finger2-3.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 22f * DegreesToRadians),

            ["finger3-1.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 62f * DegreesToRadians),
            ["finger3-2.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 68f * DegreesToRadians),
            ["finger3-3.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 45f * DegreesToRadians),

            ["finger4-1.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 66f * DegreesToRadians),
            ["finger4-2.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 70f * DegreesToRadians),
            ["finger4-3.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 45f * DegreesToRadians),

            ["finger5-1.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 68f * DegreesToRadians),
            ["finger5-2.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 68f * DegreesToRadians),
            ["finger5-3.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 42f * DegreesToRadians),

            ["finger1-1.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 18f * DegreesToRadians)
                            * Quaternion.CreateFromAxisAngle(Vector3.UnitY, 22f * DegreesToRadians),
            ["finger1-2.R"] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 14f * DegreesToRadians)
                            * Quaternion.CreateFromAxisAngle(Vector3.UnitY, 28f * DegreesToRadians)
        };

    private static IReadOnlyDictionary<string, Quaternion> CreateRightHandPose()
    {
        var pose = new Dictionary<string, Quaternion>(RightHandArmPose, StringComparer.Ordinal);
        foreach (var entry in RightHandFingerPose)
            pose[entry.Key] = entry.Value;
        return pose;
    }

    public static bool TryGetRightHandAttachmentTransform(LaboratoryCharacterAsset asset, out Matrix4x4 transform) =>
        TryGetRightHandAttachmentTransform(asset.Bones, out transform);

    public static bool TryGetRightHandAttachmentTransform(
        IReadOnlyDictionary<string, Matrix4x4> bones,
        out Matrix4x4 transform)
    {
        // Support both HumanGen game_engine ("hand_r", "middle_01_r", "thumb_01_r")
        // and MakeHuman Default 163-bone rigs ("wrist.R", "finger3-1.R", "finger1-1.R").
        if (!TryGetBone(bones, "hand_r", "wrist.R", out var handMatrix))
        {
            transform = Matrix4x4.Identity;
            return false;
        }

        if (TryGetBone(bones, "middle_01_r", "finger3-1.R", out var middleMatrix) &&
            TryGetBone(bones, "thumb_01_r", "finger1-1.R", out var thumbMatrix))
        {
            var handPos = handMatrix.Translation;
            var middlePos = middleMatrix.Translation;
            var thumbPos = thumbMatrix.Translation;

            var forward = NormalizeOrFallback(middlePos - handPos, Vector3.UnitZ);
            var rawUp = NormalizeOrFallback(thumbPos - middlePos, Vector3.UnitY);
            var palmIn = NormalizeOrFallback(Vector3.Cross(rawUp, forward), Vector3.UnitX);
            var up = NormalizeOrFallback(Vector3.Cross(forward, palmIn), Vector3.UnitY);

            // Seat the weapon grip inside the palm between wrist and curled knuckles.
            var gripOrigin = Vector3.Lerp(handPos, middlePos, 0.56f) + palmIn * 0.020f - up * 0.008f;

            // Pitch the barrel up slightly (~8 degrees) relative to the metacarpal line for a natural pistol grip angle.
            var pitch = Matrix4x4.CreateFromAxisAngle(palmIn, -8f * DegreesToRadians);
            var barrelForward = Vector3.Normalize(Vector3.TransformNormal(forward, pitch));
            var weaponUp = Vector3.Normalize(Vector3.TransformNormal(up, pitch));
            var weaponRight = Vector3.Normalize(Vector3.Cross(weaponUp, barrelForward));

            transform = new Matrix4x4(
                weaponRight.X, weaponRight.Y, weaponRight.Z, 0f,
                weaponUp.X, weaponUp.Y, weaponUp.Z, 0f,
                barrelForward.X, barrelForward.Y, barrelForward.Z, 0f,
                gripOrigin.X, gripOrigin.Y, gripOrigin.Z, 1f);
            return true;
        }

        // Fallback for auto-rigged unskinned characters: standard A-pose right palm socket.
        var fallbackForward = Vector3.Normalize(new Vector3(-0.35f, -0.45f, 0.82f));
        var fallbackPalmIn = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, fallbackForward));
        var fallbackUp = Vector3.Normalize(Vector3.Cross(fallbackForward, fallbackPalmIn));
        var fallbackOrigin = handMatrix.Translation + fallbackForward * 0.055f + fallbackPalmIn * 0.020f;
        transform = new Matrix4x4(
            fallbackPalmIn.X, fallbackPalmIn.Y, fallbackPalmIn.Z, 0f,
            fallbackUp.X, fallbackUp.Y, fallbackUp.Z, 0f,
            fallbackForward.X, fallbackForward.Y, fallbackForward.Z, 0f,
            fallbackOrigin.X, fallbackOrigin.Y, fallbackOrigin.Z, 1f);
        return true;
    }

    private static bool TryGetBone(
        IReadOnlyDictionary<string, Matrix4x4> bones,
        string primaryName,
        string alternateName,
        out Matrix4x4 matrix) =>
        bones.TryGetValue(primaryName, out matrix) || bones.TryGetValue(alternateName, out matrix);

    public static void AddWeapon(
        List<float> vertices,
        List<LaboratoryMeshBatch> batches,
        LaboratoryCharacterAsset weapon,
        Matrix4x4 worldTransform)
    {
        foreach (var primitive in weapon.Primitives)
        {
            var start = vertices.Count / FloatsPerVertex;
            for (var index = 0; index < primitive.Indices.Length; index += 3)
            for (var corner = 0; corner < 3; corner++)
            {
                var vertexIndex = (int)primitive.Indices[index + corner];
                var worldPosition = Vector3.Transform(primitive.Positions[vertexIndex], worldTransform);
                var worldNormal = Vector3.TransformNormal(primitive.Normals[vertexIndex], worldTransform);
                var color = LaboratoryCharacterModel.GetLitColor(worldNormal, primitive.ColorFactor, primitive.EmissiveFactor);
                var uv = primitive.TextureCoordinates[vertexIndex];
                vertices.Add(worldPosition.X);
                vertices.Add(worldPosition.Y);
                vertices.Add(worldPosition.Z);
                vertices.Add(uv.X);
                vertices.Add(uv.Y);
                vertices.Add(color.X);
                vertices.Add(color.Y);
                vertices.Add(color.Z);
            }
            LaboratoryScene.AddBatch(batches, primitive.Texture, start, vertices.Count / FloatsPerVertex, primitive.Transparent);
        }
    }

    private static Vector3 NormalizeOrFallback(Vector3 value, Vector3 fallback) =>
        value.LengthSquared() > 1e-12f ? Vector3.Normalize(value) : fallback;
}
