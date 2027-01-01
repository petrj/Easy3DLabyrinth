using System.Numerics;

namespace MauiSilkOpenGL;

internal sealed record LaboratoryCharacterInstance(
    LaboratorySkinnedModel CharacterModel,
    LaboratorySkinnedModel? WeaponModel,
    Vector3 BasePosition,
    float PatrolHalfDistance,
    float PhaseOffset,
    bool ShouldWalk);

internal sealed class LaboratoryCharacterAnimator
{
    private const float DegreesToRadians = MathF.PI / 180f;
    private const float WalkSpeedMetersPerSecond = 0.92f;
    private const float TurnDurationSeconds = 1.05f;
    private const float StrideFrequencyHz = 0.85f;

    private readonly Matrix4x4[] _animatedWorld = new Matrix4x4[LaboratoryCharacterModel.MaxSkinBones];

    public void Evaluate(
        LaboratoryCharacterInstance instance,
        float elapsedSeconds,
        Matrix4x4[] skinMatrices,
        out Matrix4x4 characterWorldTransform,
        out Matrix4x4? weaponWorldTransform)
    {
        var model = instance.CharacterModel;
        var bones = model.Bones;
        var hasWeapon = instance.WeaponModel != null && model.RightHandBoneIndex >= 0 && model.RightHandWeaponLocal.HasValue;

        if (!instance.ShouldWalk)
        {
            characterWorldTransform = Matrix4x4.CreateTranslation(instance.BasePosition);
            for (var i = 0; i < skinMatrices.Length; i++)
                skinMatrices[i] = Matrix4x4.Identity;
            weaponWorldTransform = null;
            return;
        }

        EvaluatePatrol(instance, elapsedSeconds, out var zOffset, out var yawRadians, out var strideWeight);
        characterWorldTransform = Matrix4x4.CreateRotationY(yawRadians)
            * Matrix4x4.CreateTranslation(instance.BasePosition.X, instance.BasePosition.Y, instance.BasePosition.Z + zOffset);

        var phase = (elapsedSeconds + instance.PhaseOffset) * MathF.Tau * StrideFrequencyHz;
        var sinP = MathF.Sin(phase);
        var cosP = MathF.Cos(phase);
        var cos2P = MathF.Cos(2f * phase);
        var glance = MathF.Sin(elapsedSeconds * 0.65f + instance.PhaseOffset * 1.7f);
        var breathe = MathF.Sin(elapsedSeconds * 1.8f + instance.PhaseOffset);

        for (var i = 0; i < bones.Length; i++)
        {
            var bone = bones[i];
            var local = bone.RestLocal;
            var rotation = GetBoneRotation(bone.Name, sinP, cosP, strideWeight, glance, breathe, hasWeapon);
            if (rotation != Quaternion.Identity)
                local = Matrix4x4.CreateFromQuaternion(rotation) * local;

            if (string.Equals(bone.Name, "pelvis", StringComparison.Ordinal))
                local.M42 += 0.022f * cos2P * strideWeight;

            var world = bone.ParentIndex < 0 ? local : local * _animatedWorld[bone.ParentIndex];
            _animatedWorld[i] = world;
            skinMatrices[i] = bone.InverseBind * world;
        }

        for (var i = bones.Length; i < skinMatrices.Length; i++)
            skinMatrices[i] = Matrix4x4.Identity;

        if (hasWeapon)
            weaponWorldTransform = model.RightHandWeaponLocal!.Value * _animatedWorld[model.RightHandBoneIndex] * characterWorldTransform;
        else
            weaponWorldTransform = null;
    }

    private static void EvaluatePatrol(
        LaboratoryCharacterInstance instance,
        float elapsedSeconds,
        out float zOffset,
        out float yawRadians,
        out float strideWeight)
    {
        var halfDist = instance.PatrolHalfDistance;
        if (halfDist <= 0.01f)
        {
            zOffset = 0f;
            yawRadians = 0f;
            strideWeight = 1f;
            return;
        }

        var walkDuration = (2f * halfDist) / WalkSpeedMetersPerSecond;
        var cycleDuration = 2f * (walkDuration + TurnDurationSeconds);
        var t = (elapsedSeconds + instance.PhaseOffset) % cycleDuration;
        if (t < 0f)
            t += cycleDuration;

        if (t < walkDuration)
        {
            var u = t / walkDuration;
            zOffset = Lerp(-halfDist, halfDist, u);
            yawRadians = 0f;
            strideWeight = SmoothEdge(u);
        }
        else if (t < walkDuration + TurnDurationSeconds)
        {
            var u = SmoothStep((t - walkDuration) / TurnDurationSeconds);
            zOffset = halfDist;
            yawRadians = u * MathF.PI;
            strideWeight = 0.35f;
        }
        else if (t < 2f * walkDuration + TurnDurationSeconds)
        {
            var u = (t - walkDuration - TurnDurationSeconds) / walkDuration;
            zOffset = Lerp(halfDist, -halfDist, u);
            yawRadians = MathF.PI;
            strideWeight = SmoothEdge(u);
        }
        else
        {
            var u = SmoothStep((t - 2f * walkDuration - TurnDurationSeconds) / TurnDurationSeconds);
            zOffset = -halfDist;
            yawRadians = MathF.PI + u * MathF.PI;
            strideWeight = 0.35f;
        }
    }

    private static Quaternion GetBoneRotation(
        string boneName,
        float sinP,
        float cosP,
        float stride,
        float glance,
        float breathe,
        bool hasWeapon)
    {
        switch (boneName)
        {
            case "pelvis":
                return RotY(-6f * sinP * stride) * RotZ(2.2f * sinP * stride);

            case "thigh_l":
                return RotX(-26f * sinP * stride) * RotZ(-3.5f);

            case "thigh_r":
                return RotX(26f * sinP * stride) * RotZ(3.5f);

            case "calf_l":
                return RotX(KneeBendDegrees(sinP, cosP) * stride);

            case "calf_r":
                return RotX(KneeBendDegrees(-sinP, -cosP) * stride);

            case "foot_l":
                return RotX(FootPitchDegrees(sinP) * stride);

            case "foot_r":
                return RotX(FootPitchDegrees(-sinP) * stride);

            case "spine_01":
                return RotY(2.5f * sinP * stride) * RotX(-2.5f - 0.8f * breathe);

            case "spine_02":
                return RotY(2.5f * sinP * stride) * RotX(-0.6f * breathe);

            case "spine_03":
                return RotY(2.0f * sinP * stride);

            case "neck_01":
                return RotY(-2.0f * sinP * stride + 3.5f * glance);

            case "head":
                return RotY(-3.0f * sinP * stride + 5.5f * glance) * RotX(1.5f * breathe);

            case "upperarm_l":
                return RotZ(-34f) * RotX(19f * sinP * stride);

            case "lowerarm_l":
                return RotX((-16f - 10f * MathF.Max(0f, -sinP)) * stride - 10f * (1f - stride))
                     * RotY(-12f)
                     * RotZ(-10f);

            case "hand_l":
                return RotZ(-6f);

            case "upperarm_r":
                if (hasWeapon)
                {
                    return LaboratoryWeapon.RightHandArmPose["upperarm_r"]
                         * RotX(2.6f * sinP * stride)
                         * RotY(-1.8f * sinP * stride);
                }
                return RotZ(34f) * RotX(-19f * sinP * stride);

            case "lowerarm_r":
                if (hasWeapon)
                {
                    return LaboratoryWeapon.RightHandArmPose["lowerarm_r"]
                         * RotX(2.2f * cosP * stride);
                }
                return RotX((-16f - 10f * MathF.Max(0f, sinP)) * stride - 10f * (1f - stride))
                     * RotY(12f)
                     * RotZ(10f);

            case "hand_r":
                return hasWeapon
                    ? LaboratoryWeapon.RightHandArmPose["hand_r"]
                    : RotZ(6f);

            default:
                return Quaternion.Identity;
        }
    }

    private static float KneeBendDegrees(float s, float c)
    {
        var swing = MathF.Max(0f, c);
        var pushOff = MathF.Max(0f, -s) * 0.45f;
        return 6f + 42f * swing * swing + 18f * pushOff;
    }

    private static float FootPitchDegrees(float s) =>
        -9f * s + 10f * MathF.Max(0f, -s);

    private static float SmoothEdge(float u)
    {
        // Ease stride amplitude smoothly near the start/end of a walk segment into the turn.
        var edge = MathF.Min(u, 1f - u);
        return edge < 0.12f ? Lerp(0.45f, 1f, SmoothStep(edge / 0.12f)) : 1f;
    }

    private static float SmoothStep(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        return x * x * (3f - 2f * x);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static Quaternion RotX(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitX, degrees * DegreesToRadians);
    private static Quaternion RotY(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * DegreesToRadians);
    private static Quaternion RotZ(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, degrees * DegreesToRadians);
}
