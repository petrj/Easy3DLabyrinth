using System.Numerics;

namespace MauiSilkOpenGL;

internal enum LaboratoryCharacterRole
{
    Static = 0,
    Soldier = 1,
    OfficeWorker = 2,
    Player = 3,
    Boss = 4,
    Fighter = 5
}

internal sealed record LaboratoryCharacterInstance(
    LaboratorySkinnedModel CharacterModel,
    LaboratorySkinnedModel? WeaponModel,
    Vector3 BasePosition,
    float BaseYawDegrees,
    float PatrolHalfDistance,
    float PhaseOffset,
    LaboratoryCharacterRole Role);

internal sealed class LaboratoryCharacterAnimator
{
    private const float DegreesToRadians = MathF.PI / 180f;
    private const float WalkSpeedMetersPerSecond = 0.92f;
    private const float TurnDurationSeconds = 1.05f;
    private const float StrideFrequencyHz = 0.85f;

    // Exact palm-down typing wrist rotations and finger-curl axes computed from HumanGen's game_engine hand rest basis.
    private static readonly Quaternion RightTypingHandRotation = Quaternion.Normalize(new Quaternion(0.47236f, 0.20110f, -0.38341f, 0.76774f));
    private static readonly Quaternion LeftTypingHandRotation = Quaternion.Normalize(new Quaternion(0.47236f, -0.20110f, 0.38341f, 0.76774f));
    private static readonly Vector3 RightFingerTapAxis = Vector3.Normalize(new Vector3(0.6005f, 0.4308f, 0.6736f));
    private static readonly Vector3 LeftFingerTapAxis = Vector3.Normalize(new Vector3(0.6005f, -0.4308f, -0.6736f));

    // Gently arched middle/tip finger segments baked at load time for seated typing hands.
    public static IReadOnlyDictionary<string, Quaternion> OfficeTypingFingerPose { get; } = CreateOfficeTypingFingerPose();

    private static IReadOnlyDictionary<string, Quaternion> CreateOfficeTypingFingerPose()
    {
        var r2 = Quaternion.CreateFromAxisAngle(RightFingerTapAxis, 26f * DegreesToRadians);
        var r3 = Quaternion.CreateFromAxisAngle(RightFingerTapAxis, 20f * DegreesToRadians);
        var l2 = Quaternion.CreateFromAxisAngle(LeftFingerTapAxis, 26f * DegreesToRadians);
        var l3 = Quaternion.CreateFromAxisAngle(LeftFingerTapAxis, 20f * DegreesToRadians);
        return new Dictionary<string, Quaternion>(StringComparer.Ordinal)
        {
            ["index_02_r"] = r2, ["index_03_r"] = r3,
            ["middle_02_r"] = r2, ["middle_03_r"] = r3,
            ["ring_02_r"] = r2, ["ring_03_r"] = r3,
            ["pinky_02_r"] = r2, ["pinky_03_r"] = r3,
            ["index_02_l"] = l2, ["index_03_l"] = l3,
            ["middle_02_l"] = l2, ["middle_03_l"] = l3,
            ["ring_02_l"] = l2, ["ring_03_l"] = l3,
            ["pinky_02_l"] = l2, ["pinky_03_l"] = l3
        };
    }

    private readonly Matrix4x4[] _animatedWorld = new Matrix4x4[LaboratoryCharacterModel.MaxSkinBones];
    private float _playerStrideBlend;
    private float _lastPlayerEvalTime = -1f;

    public static LaboratoryCharacterRole GetRole(string assetPath)
    {
        var name = Path.GetFileNameWithoutExtension(assetPath);
        if (name.Equals("player", StringComparison.OrdinalIgnoreCase))
            return LaboratoryCharacterRole.Player;
        if (name.StartsWith("soldier", StringComparison.OrdinalIgnoreCase))
            return LaboratoryCharacterRole.Soldier;
        if (name.StartsWith("office_female", StringComparison.OrdinalIgnoreCase))
            return LaboratoryCharacterRole.OfficeWorker;
        if (name.StartsWith("woman_boss", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("boss", StringComparison.OrdinalIgnoreCase))
            return LaboratoryCharacterRole.Boss;
        if (name.StartsWith("fighter", StringComparison.OrdinalIgnoreCase))
            return LaboratoryCharacterRole.Fighter;
        return LaboratoryCharacterRole.Static;
    }

    public void Evaluate(
        LaboratoryCharacterInstance instance,
        float elapsedSeconds,
        LaboratorySnapshot playerSnapshot,
        Matrix4x4[] skinMatrices,
        out Matrix4x4 characterWorldTransform,
        out Matrix4x4? weaponWorldTransform)
    {
        var model = instance.CharacterModel;
        var bones = model.Bones;
        var hasWeapon = instance.WeaponModel != null && model.RightHandBoneIndex >= 0 && model.RightHandWeaponLocal.HasValue;

        switch (instance.Role)
        {
            case LaboratoryCharacterRole.Static:
                characterWorldTransform = Matrix4x4.CreateRotationY(instance.BaseYawDegrees * DegreesToRadians)
                    * Matrix4x4.CreateTranslation(instance.BasePosition);
                FillIdentity(skinMatrices);
                weaponWorldTransform = null;
                return;

            case LaboratoryCharacterRole.OfficeWorker:
                EvaluateSeatedOfficeWorker(instance, elapsedSeconds, skinMatrices, out characterWorldTransform);
                weaponWorldTransform = null;
                return;

            case LaboratoryCharacterRole.Boss:
                EvaluateBossLegsOnDesk(instance, elapsedSeconds, skinMatrices, out characterWorldTransform);
                weaponWorldTransform = null;
                return;

            case LaboratoryCharacterRole.Fighter:
                EvaluateFighter(instance, elapsedSeconds, skinMatrices, out characterWorldTransform);
                weaponWorldTransform = null;
                return;

            case LaboratoryCharacterRole.Player:
                EvaluatePlayer(instance, elapsedSeconds, playerSnapshot, skinMatrices, out characterWorldTransform);
                weaponWorldTransform = null;
                return;

            default:
                EvaluateSoldierPatrol(instance, elapsedSeconds, hasWeapon, skinMatrices, out characterWorldTransform, out weaponWorldTransform);
                return;
        }
    }

    private void EvaluateSoldierPatrol(
        LaboratoryCharacterInstance instance,
        float elapsedSeconds,
        bool hasWeapon,
        Matrix4x4[] skinMatrices,
        out Matrix4x4 characterWorldTransform,
        out Matrix4x4? weaponWorldTransform)
    {
        var model = instance.CharacterModel;
        var bones = model.Bones;

        EvaluatePatrol(instance, elapsedSeconds, out var zOffset, out var yawRadians, out var strideWeight);
        characterWorldTransform = Matrix4x4.CreateRotationY(yawRadians)
            * Matrix4x4.CreateTranslation(instance.BasePosition.X, instance.BasePosition.Y, instance.BasePosition.Z + zOffset);

        var phase = (elapsedSeconds + instance.PhaseOffset) * MathF.Tau * StrideFrequencyHz;
        EvaluateWalkingBones(bones, phase, strideWeight, elapsedSeconds, instance.PhaseOffset, hasWeapon, skinMatrices);

        if (hasWeapon)
            weaponWorldTransform = model.RightHandWeaponLocal!.Value * _animatedWorld[model.RightHandBoneIndex] * characterWorldTransform;
        else
            weaponWorldTransform = null;
    }

    private void EvaluateSeatedOfficeWorker(
        LaboratoryCharacterInstance instance,
        float elapsedSeconds,
        Matrix4x4[] skinMatrices,
        out Matrix4x4 characterWorldTransform)
    {
        var bones = instance.CharacterModel.Bones;
        characterWorldTransform = Matrix4x4.CreateRotationY(instance.BaseYawDegrees * DegreesToRadians)
            * Matrix4x4.CreateTranslation(instance.BasePosition);

        if (bones.Length <= 1)
        {
            FillIdentity(skinMatrices);
            return;
        }

        var t = elapsedSeconds + instance.PhaseOffset;
        var breathe = MathF.Sin(t * 1.45f);

        // Typing bursts: ~3.8s typing followed by ~1.4s reading pause, with smooth ramp.
        var burstCycle = t % 5.2f;
        var typingActivity = burstCycle < 3.8f
            ? SmoothStep(MathF.Min(burstCycle, 3.8f - burstCycle) / 0.25f)
            : 0f;

        // Occasional head glance: stays focused on monitor most of the time, glances aside every ~7.5s.
        const float glancePeriod = 7.5f;
        var glanceIndex = (int)MathF.Floor(t / glancePeriod);
        var glanceLocal = t - glanceIndex * glancePeriod;
        var glanceDir = (glanceIndex % 2 == 0) ? 1f : -1f;
        float headGlanceYaw = 0f;
        float headGlancePitch = 0f;
        if (glanceLocal > 5.0f && glanceLocal < 7.2f)
        {
            var g = (glanceLocal - 5.0f) / 2.2f; // 0..1
            var envelope = g < 0.28f
                ? SmoothStep(g / 0.28f)
                : g > 0.72f
                    ? SmoothStep((1f - g) / 0.28f)
                    : 1f;
            headGlanceYaw = glanceDir * 24f * envelope;
            headGlancePitch = -5f * envelope;
        }

        for (var i = 0; i < bones.Length; i++)
        {
            var bone = bones[i];
            var local = bone.RestLocal;
            var rotation = GetSeatedBoneRotation(bone.Name, t, breathe, typingActivity, headGlanceYaw, headGlancePitch);
            if (rotation != Quaternion.Identity)
                local = Matrix4x4.CreateFromQuaternion(rotation) * local;

            // Lower pelvis onto chair cushion so thighs rest on the seat and feet rest on the floor.
            if (string.Equals(bone.Name, "pelvis", StringComparison.Ordinal))
                local.M42 -= 0.32f;

            var world = bone.ParentIndex < 0 ? local : local * _animatedWorld[bone.ParentIndex];
            _animatedWorld[i] = world;
            skinMatrices[i] = bone.InverseBind * world;
        }

        for (var i = bones.Length; i < skinMatrices.Length; i++)
            skinMatrices[i] = Matrix4x4.Identity;
    }

    private void EvaluateBossLegsOnDesk(
        LaboratoryCharacterInstance instance,
        float elapsedSeconds,
        Matrix4x4[] skinMatrices,
        out Matrix4x4 characterWorldTransform)
    {
        var bones = instance.CharacterModel.Bones;
        characterWorldTransform = Matrix4x4.CreateRotationY(instance.BaseYawDegrees * DegreesToRadians)
            * Matrix4x4.CreateTranslation(instance.BasePosition);

        if (bones.Length <= 1)
        {
            FillIdentity(skinMatrices);
            return;
        }

        var t = elapsedSeconds + instance.PhaseOffset;
        var breathe = MathF.Sin(t * 1.15f);
        var footBob = MathF.Sin(t * 2.1f) * 3.5f;

        // Mostly focused on the PC monitor to her right (-19 deg yaw); occasionally glances left (+52 deg) toward the office door.
        const float glancePeriod = 9.0f;
        var glanceLocal = t % glancePeriod;
        float headYaw = -19f + 2.5f * MathF.Sin(t * 0.45f);
        float headPitch = 10f + 1.2f * MathF.Sin(t * 0.7f);
        if (glanceLocal > 6.2f && glanceLocal < 8.5f)
        {
            var g = (glanceLocal - 6.2f) / 2.3f;
            var env = g < 0.28f
                ? SmoothStep(g / 0.28f)
                : g > 0.72f
                    ? SmoothStep((1f - g) / 0.28f)
                    : 1f;
            headYaw = Lerp(headYaw, 52f, env);
            headPitch = Lerp(headPitch, 4f, env);
        }

        for (var i = 0; i < bones.Length; i++)
        {
            var bone = bones[i];
            var local = bone.RestLocal;
            var rotation = GetBossBoneRotation(bone.Name, breathe, footBob, headYaw, headPitch);
            if (rotation != Quaternion.Identity)
                local = Matrix4x4.CreateFromQuaternion(rotation) * local;

            // Lower pelvis onto the chair cushion so her reclined back rests on the backrest and heels rest on the tabletop.
            if (string.Equals(bone.Name, "pelvis", StringComparison.Ordinal))
                local.M42 -= 0.35f;

            var world = bone.ParentIndex < 0 ? local : local * _animatedWorld[bone.ParentIndex];
            _animatedWorld[i] = world;
            skinMatrices[i] = bone.InverseBind * world;
        }

        for (var i = bones.Length; i < skinMatrices.Length; i++)
            skinMatrices[i] = Matrix4x4.Identity;
    }

    private static Quaternion GetBossBoneRotation(
        string boneName,
        float breathe,
        float footBob,
        float headYaw,
        float headPitch)
    {
        switch (boneName)
        {
            // Reclined comfortably back in the swivel chair, hips angled slightly left toward the door-side edge of the desk.
            case "pelvis":
                return RotY(8f) * RotX(-18f);

            // Left leg stretched forward onto the door-side edge of the desk (X ~ 15.74, Y ~ 0.80, clear of keyboard & mug).
            case "thigh_l":
                return RotY(-4f) * RotX(-95.5f);

            case "calf_l":
                return RotX(13f);

            case "foot_l":
                return RotX(10f + footBob * 0.25f) * RotZ(-16f);

            // Right leg casually crossed over her left ankle on the door-side edge of the desk, with a relaxed toe bob.
            case "thigh_r":
                return RotY(22f) * RotX(-103f);

            case "calf_r":
                return RotX(14f);

            case "foot_r":
                return RotX(8f + footBob) * RotZ(18f);

            // Counter-rotate lower spine so her torso & arms stay squarely aligned with the chair backrest & armrests.
            case "spine_01":
                return RotY(-8f) * RotX(-4f - 0.5f * breathe);

            case "spine_02":
                return RotX(-3f - 0.4f * breathe);

            case "spine_03":
                return RotX(5f);

            case "neck_01":
                return RotX(8f + headPitch * 0.35f) * RotY(headYaw * 0.35f);

            case "head":
                return RotX(4f + headPitch * 0.65f + 0.6f * breathe) * RotY(headYaw * 0.65f);

            // Relaxed executive arms resting naturally along both chair armrests.
            case "upperarm_l":
                return RotX(10f) * RotZ(-26f);

            case "lowerarm_l":
                return RotX(-12f) * RotY(-20f);

            case "upperarm_r":
                return RotX(10f) * RotZ(26f);

            case "lowerarm_r":
                return RotX(-12f) * RotY(20f);

            default:
                return Quaternion.Identity;
        }
    }

    private void EvaluateFighter(
        LaboratoryCharacterInstance instance,
        float elapsedSeconds,
        Matrix4x4[] skinMatrices,
        out Matrix4x4 characterWorldTransform)
    {
        var bones = instance.CharacterModel.Bones;
        characterWorldTransform = Matrix4x4.CreateRotationY(instance.BaseYawDegrees * DegreesToRadians)
            * Matrix4x4.CreateTranslation(instance.BasePosition);

        if (bones.Length <= 1)
        {
            FillIdentity(skinMatrices);
            return;
        }

        // 6.4-second martial arts kata loop:
        // [0.0..1.4] focused karate guard -> [1.4..2.4] left straight punch (oi-zuki)
        // -> [2.4..3.5] right reverse punch (gyaku-zuki) -> [3.5..4.6] guard settle
        // -> [4.6..5.8] rising forearm block (age-uke) -> [5.8..6.4] return to guard.
        var t = elapsedSeconds + instance.PhaseOffset;
        const float cycle = 6.4f;
        var localT = t % cycle;
        if (localT < 0f)
            localT += cycle;

        static float Pulse(float x, float start, float peakStart, float peakEnd, float end)
        {
            if (x <= start || x >= end)
                return 0f;
            if (x < peakStart)
                return SmoothStep((x - start) / (peakStart - start));
            if (x > peakEnd)
                return SmoothStep((end - x) / (end - peakEnd));
            return 1f;
        }

        var leftPunch = Pulse(localT, 1.35f, 1.62f, 1.98f, 2.38f);
        var rightPunch = Pulse(localT, 2.45f, 2.72f, 3.08f, 3.48f);
        var highBlock = Pulse(localT, 4.55f, 4.90f, 5.38f, 5.85f);
        var breathe = MathF.Sin(t * 2.1f);
        var stanceBounce = MathF.Sin(t * 4.2f) * (1f - MathF.Max(leftPunch, MathF.Max(rightPunch, highBlock)) * 0.65f);

        for (var i = 0; i < bones.Length; i++)
        {
            var bone = bones[i];
            var local = bone.RestLocal;
            var rotation = GetFighterBoneRotation(bone.Name, breathe, stanceBounce, leftPunch, rightPunch, highBlock);
            if (rotation != Quaternion.Identity)
                local = Matrix4x4.CreateFromQuaternion(rotation) * local;

            // Grounded karate stance: lower pelvis smoothly to match slightly bent knees so bare feet stay planted on Y = 0.
            if (string.Equals(bone.Name, "pelvis", StringComparison.Ordinal))
            {
                var strikeDrop = (leftPunch + rightPunch) * 0.015f + highBlock * 0.010f;
                local.M42 -= 0.022f + strikeDrop + 0.004f * stanceBounce;
            }

            var world = bone.ParentIndex < 0 ? local : local * _animatedWorld[bone.ParentIndex];
            _animatedWorld[i] = world;
            skinMatrices[i] = bone.InverseBind * world;
        }

        for (var i = bones.Length; i < skinMatrices.Length; i++)
            skinMatrices[i] = Matrix4x4.Identity;
    }

    private static Quaternion GetFighterBoneRotation(
        string boneName,
        float breathe,
        float stanceBounce,
        float leftPunch,
        float rightPunch,
        float highBlock)
    {
        var torsoTwist = -18f * leftPunch + 20f * rightPunch + 10f * highBlock;
        var kneeFlex = 14f + 4f * (leftPunch + rightPunch) + 3f * highBlock + 1.2f * stanceBounce;

        switch (boneName)
        {
            case "pelvis":
                return RotY(-10f + torsoTwist * 0.30f) * RotX(3f);

            // Grounded martial-arts stance (shizen-tai / fighting stance): wide base, slightly bent knees, bare feet flat on floor.
            case "thigh_l":
                return RotX(-11f - kneeFlex * 0.50f) * RotZ(3f) * RotY(4f);

            case "calf_l":
                return RotX(kneeFlex * 1.05f);

            case "foot_l":
                return RotX(-kneeFlex * 0.55f + 8f);

            case "thigh_r":
                return RotX(5f - kneeFlex * 0.45f) * RotZ(-3f) * RotY(-6f);

            case "calf_r":
                return RotX(kneeFlex * 0.95f);

            case "foot_r":
                return RotX(-kneeFlex * 0.50f - 4f);

            case "spine_01":
                return RotY(torsoTwist * 0.35f) * RotX(2.5f - 0.5f * breathe);

            case "spine_02":
                return RotY(torsoTwist * 0.35f) * RotX(2.0f - 0.4f * breathe);

            case "spine_03":
                return RotY(torsoTwist * 0.30f);

            case "neck_01":
                return RotY(-torsoTwist * 0.40f + 4f);

            case "head":
                return RotY(-torsoTwist * 0.55f + 6f) * RotX(-1.5f + 0.7f * breathe);

            // Remember System.Numerics quaternion composition applies the RIGHTMOST rotation first!
            // Always tuck the A-pose upper arm down to the ribs via RotZ(-36..40) FIRST, then pitch forward (-X) or back (+X).
            case "upperarm_l":
            {
                var pitch = -16f + 1.5f * breathe;
                pitch = Lerp(pitch, -80f, leftPunch);
                pitch = Lerp(pitch, 20f, rightPunch);
                pitch = Lerp(pitch, -64f, highBlock);
                var roll = Lerp(-36f, -42f, leftPunch);
                roll = Lerp(roll, -38f, rightPunch);
                roll = Lerp(roll, -30f, highBlock);
                return RotX(pitch) * RotZ(roll);
            }

            case "lowerarm_l":
            {
                var pitch = Lerp(-48f, -6f, leftPunch);
                pitch = Lerp(pitch, -72f, rightPunch);
                pitch = Lerp(pitch, -54f, highBlock);
                var yaw = Lerp(-28f, -4f, leftPunch);
                yaw = Lerp(yaw, -18f, rightPunch);
                yaw = Lerp(yaw, -44f, highBlock);
                return RotZ(-10f) * RotY(yaw) * RotX(pitch);
            }

            case "hand_l":
                return RotZ(-6f);

            // Right arm: classic karate guard -> chambered hikite during left punch -> reverse punch (gyaku-zuki) -> chambered during block.
            case "upperarm_r":
            {
                var pitch = -10f + 1.5f * breathe;
                pitch = Lerp(pitch, 22f, leftPunch);
                pitch = Lerp(pitch, -82f, rightPunch);
                pitch = Lerp(pitch, 16f, highBlock);
                var roll = Lerp(38f, 40f, leftPunch);
                roll = Lerp(roll, 42f, rightPunch);
                return RotX(pitch) * RotZ(roll);
            }

            case "lowerarm_r":
            {
                var pitch = Lerp(-56f, -74f, leftPunch);
                pitch = Lerp(pitch, -6f, rightPunch);
                pitch = Lerp(pitch, -68f, highBlock);
                var yaw = Lerp(34f, 18f, leftPunch);
                yaw = Lerp(yaw, 4f, rightPunch);
                return RotZ(10f) * RotY(yaw) * RotX(pitch);
            }

            case "hand_r":
                return RotZ(6f);

            default:
                return Quaternion.Identity;
        }
    }

    private void EvaluatePlayer(
        LaboratoryCharacterInstance instance,
        float elapsedSeconds,
        LaboratorySnapshot playerSnapshot,
        Matrix4x4[] skinMatrices,
        out Matrix4x4 characterWorldTransform)
    {
        var bones = instance.CharacterModel.Bones;
        var yawRadians = playerSnapshot.Yaw * DegreesToRadians;

        var dt = _lastPlayerEvalTime >= 0f ? Math.Clamp(elapsedSeconds - _lastPlayerEvalTime, 0f, 0.1f) : 0.016f;
        _lastPlayerEvalTime = elapsedSeconds;
        var targetStride = playerSnapshot.IsMoving ? 1f : 0f;
        var blendRate = playerSnapshot.IsMoving ? 10f : 7f;
        _playerStrideBlend += (targetStride - _playerStrideBlend) * Math.Clamp(dt * blendRate, 0f, 1f);

        // Match the soldier's natural stride cadence (~1.55 m per full 2-step cycle).
        var phase = playerSnapshot.WalkDistance * (MathF.Tau / 1.55f);
        var crouchWeight = SmoothStep(playerSnapshot.CrouchBlend);
        var runWeight = SmoothStep(playerSnapshot.RunBlend) * (1f - crouchWeight);
        var zoomWeight = SmoothStep(playerSnapshot.ZoomBlend);

        characterWorldTransform = Matrix4x4.CreateRotationY(yawRadians)
            * Matrix4x4.CreateTranslation(playerSnapshot.Position.X, 0f, playerSnapshot.Position.Y);

        if (bones.Length > 1)
        {
            EvaluatePlayerBones(
                bones,
                phase,
                _playerStrideBlend,
                crouchWeight,
                runWeight,
                zoomWeight,
                playerSnapshot.Pitch,
                elapsedSeconds,
                instance.PhaseOffset,
                skinMatrices);
        }
        else
        {
            FillIdentity(skinMatrices);
        }
    }

    private void EvaluatePlayerBones(
        LaboratoryBoneNode[] bones,
        float phase,
        float strideWeight,
        float crouchWeight,
        float runWeight,
        float zoomWeight,
        float pitchDegrees,
        float elapsedSeconds,
        float phaseOffset,
        Matrix4x4[] skinMatrices)
    {
        var sinP = MathF.Sin(phase);
        var cosP = MathF.Cos(phase);
        var cos2P = MathF.Cos(2f * phase);
        var glance = MathF.Sin(elapsedSeconds * 0.65f + phaseOffset * 1.7f) * (1f - zoomWeight) * (1f - runWeight * strideWeight);
        var breathe = MathF.Sin(elapsedSeconds * 1.8f + phaseOffset);
        var activeRunWeight = runWeight * strideWeight;

        for (var i = 0; i < bones.Length; i++)
        {
            var bone = bones[i];
            var local = bone.RestLocal;
            var standRot = GetWalkBoneRotation(bone.Name, sinP, cosP, strideWeight, glance, breathe, hasWeapon: false);
            if (activeRunWeight > 1e-4f)
            {
                var runRot = GetRunBoneRotation(bone.Name, sinP, cosP, strideWeight, breathe);
                standRot = Quaternion.Slerp(standRot, runRot, activeRunWeight);
            }

            var rotation = crouchWeight > 1e-4f
                ? Quaternion.Slerp(standRot, GetCrouchBoneRotation(bone.Name, sinP, cosP, strideWeight, breathe), crouchWeight)
                : standRot;
            if (zoomWeight > 1e-4f)
            {
                var inspectRot = GetInspectZoomBoneRotation(bone.Name, zoomWeight, crouchWeight, pitchDegrees);
                if (inspectRot != Quaternion.Identity)
                    rotation = inspectRot * rotation;
            }
            if (rotation != Quaternion.Identity)
                local = Matrix4x4.CreateFromQuaternion(rotation) * local;

            if (string.Equals(bone.Name, "pelvis", StringComparison.Ordinal))
            {
                var standBob = Lerp(0.022f, 0.044f, activeRunWeight);
                var bob = Lerp(standBob, 0.014f, crouchWeight) * cos2P * strideWeight;
                local.M42 += bob - 0.382f * crouchWeight - 0.035f * activeRunWeight;
            }

            var world = bone.ParentIndex < 0 ? local : local * _animatedWorld[bone.ParentIndex];
            _animatedWorld[i] = world;
            skinMatrices[i] = bone.InverseBind * world;
        }

        for (var i = bones.Length; i < skinMatrices.Length; i++)
            skinMatrices[i] = Matrix4x4.Identity;
    }

    private static Quaternion GetRunBoneRotation(
        string boneName,
        float sinP,
        float cosP,
        float stride,
        float breathe)
    {
        return boneName switch
        {
            "pelvis" => RotY(-10f * sinP * stride) * RotZ(3.5f * sinP * stride),
            "thigh_l" => RotX(-46f * sinP * stride - 6f) * RotZ(-3f),
            "thigh_r" => RotX(46f * sinP * stride - 6f) * RotZ(3f),
            "calf_l" => RotX((14f + 68f * MathF.Max(0f, cosP) + 26f * MathF.Max(0f, -sinP)) * stride),
            "calf_r" => RotX((14f + 68f * MathF.Max(0f, -cosP) + 26f * MathF.Max(0f, sinP)) * stride),
            "foot_l" => RotX((-16f * sinP + 16f * MathF.Max(0f, -sinP)) * stride),
            "foot_r" => RotX((16f * sinP + 16f * MathF.Max(0f, sinP)) * stride),
            "spine_01" => RotY(4f * sinP * stride) * RotX(6f - 0.6f * breathe),
            "spine_02" => RotY(3f * sinP * stride) * RotX(5f - 0.4f * breathe),
            "spine_03" => RotY(2f * sinP * stride) * RotX(3f),
            "neck_01" => RotX(-6f),
            "head" => RotX(-8f + 0.8f * breathe),
            // Keep elbows tucked close to the ribs (apply Z-tuck before sagittal X-swing) and angle forearms cleanly inward.
            "upperarm_l" => RotX(26f * sinP * stride + 12f) * RotZ(-38f),
            "lowerarm_l" => RotZ(-14f) * RotY(-36f) * RotX((-46f - 6f * MathF.Max(0f, -sinP)) * stride),
            "hand_l" => RotZ(-4f),
            "upperarm_r" => RotX(-26f * sinP * stride + 12f) * RotZ(38f),
            "lowerarm_r" => RotZ(14f) * RotY(36f) * RotX((-46f - 6f * MathF.Max(0f, sinP)) * stride),
            "hand_r" => RotZ(4f),
            _ => Quaternion.Identity
        };
    }

    private static Quaternion GetInspectZoomBoneRotation(
        string boneName,
        float zoomWeight,
        float crouchWeight,
        float pitchDegrees)
    {
        var spineScale = Lerp(1f, 0.45f, crouchWeight);
        var spine1 = 8f * spineScale * zoomWeight;
        var spine2 = 10f * spineScale * zoomWeight;
        var spine3 = 10f * spineScale * zoomWeight;
        var neckForward = Lerp(14f, 16f, crouchWeight) * zoomWeight;
        var totalForwardLean = spine1 + spine2 + spine3 + neckForward;
        var headLookPitch = Math.Clamp(pitchDegrees, -45f, 45f) * 0.4f * zoomWeight;

        return boneName switch
        {
            "spine_01" => RotX(spine1),
            "spine_02" => RotX(spine2),
            "spine_03" => RotX(spine3),
            "neck_01" => RotX(neckForward),
            // Keep the head level and aimed toward look pitch while the upper body and neck lean forward.
            "head" => RotX(-totalForwardLean - headLookPitch),
            // Counter-rotate relaxed standing arms slightly so they hang naturally while leaning in.
            "upperarm_l" or "upperarm_r" => RotX(-14f * zoomWeight * (1f - crouchWeight)),
            _ => Quaternion.Identity
        };
    }

    private static Quaternion GetCrouchBoneRotation(
        string boneName,
        float sinP,
        float cosP,
        float stride,
        float breathe)
    {
        switch (boneName)
        {
            case "pelvis":
                return RotY(-7f * sinP * stride) * RotZ(3.0f * sinP * stride);

            case "thigh_l":
                return RotX(-62f - 20f * sinP * stride) * RotZ(-4f);

            case "thigh_r":
                return RotX(-62f + 20f * sinP * stride) * RotZ(4f);

            case "calf_l":
                return RotX(114f + 16f * (-cosP) * stride);

            case "calf_r":
                return RotX(114f + 16f * cosP * stride);

            case "foot_l":
                return RotX(-52f + 15f * sinP * stride);

            case "foot_r":
                return RotX(-52f - 15f * sinP * stride);

            case "spine_01":
                return RotY(4f * sinP * stride) * RotX(16f - 0.8f * breathe);

            case "spine_02":
                return RotY(3f * sinP * stride) * RotX(13f - 0.5f * breathe);

            case "spine_03":
                return RotY(2f * sinP * stride) * RotX(8f);

            case "neck_01":
                return RotX(-16f);

            case "head":
                return RotX(-21f + 0.8f * breathe);

            // Tucked arms reaching smoothly down so both hands touch/rest on the knees while crouched.
            case "upperarm_l":
                return RotX(-38f - 10f * sinP * stride) * RotZ(-44f);

            case "lowerarm_l":
                return RotX(18f + 6f * MathF.Max(0f, sinP) * stride) * RotY(6f);

            case "hand_l":
                return RotX(-14f) * RotZ(-10f);

            case "upperarm_r":
                return RotX(-38f + 10f * sinP * stride) * RotZ(44f);

            case "lowerarm_r":
                return RotX(18f + 6f * MathF.Max(0f, -sinP) * stride) * RotY(-6f);

            case "hand_r":
                return RotX(-14f) * RotZ(10f);

            default:
                return Quaternion.Identity;
        }
    }

    private void EvaluateWalkingBones(
        LaboratoryBoneNode[] bones,
        float phase,
        float strideWeight,
        float elapsedSeconds,
        float phaseOffset,
        bool hasWeapon,
        Matrix4x4[] skinMatrices)
    {
        var sinP = MathF.Sin(phase);
        var cosP = MathF.Cos(phase);
        var cos2P = MathF.Cos(2f * phase);
        var glance = MathF.Sin(elapsedSeconds * 0.65f + phaseOffset * 1.7f);
        var breathe = MathF.Sin(elapsedSeconds * 1.8f + phaseOffset);

        for (var i = 0; i < bones.Length; i++)
        {
            var bone = bones[i];
            var local = bone.RestLocal;
            var rotation = GetWalkBoneRotation(bone.Name, sinP, cosP, strideWeight, glance, breathe, hasWeapon);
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
    }

    private static Quaternion GetSeatedBoneRotation(
        string boneName,
        float t,
        float breathe,
        float typingActivity,
        float headGlanceYaw,
        float headGlancePitch)
    {
        switch (boneName)
        {
            case "thigh_l":
                return RotX(-76f) * RotZ(-3f);

            case "thigh_r":
                return RotX(-76f) * RotZ(3f);

            case "calf_l":
                return RotX(76f);

            case "calf_r":
                return RotX(76f);

            case "foot_l":
            case "foot_r":
                return RotX(-4f);

            case "spine_01":
                return RotX(-5f - 0.6f * breathe);

            case "spine_02":
                return RotX(-3f - 0.4f * breathe);

            case "spine_03":
                return RotX(-2f);

            case "neck_01":
                return RotX(5f + headGlancePitch * 0.35f) * RotY(headGlanceYaw * 0.35f);

            case "head":
                return RotX(7f + headGlancePitch * 0.65f + 0.8f * breathe) * RotY(headGlanceYaw * 0.65f);

            // Steady relaxed arms with palms rotated flat DOWN over the keyboard (no arm shaking!).
            case "upperarm_l":
                return RotX(-26f) * RotZ(-30f);

            case "lowerarm_l":
                return RotZ(-14f) * RotY(-38f) * RotX(-18f);

            case "hand_l":
                return LeftTypingHandRotation;

            case "upperarm_r":
                return RotX(-26f) * RotZ(30f);

            case "lowerarm_r":
                return RotZ(14f) * RotY(38f) * RotX(-18f);

            case "hand_r":
                return RightTypingHandRotation;

            // Individual finger key-tap impulses (fast press down onto keys, lift back up).
            case "index_01_l":
                return FingerTap(LeftFingerTapAxis, t, 7.1f, 0.0f, typingActivity);
            case "middle_01_l":
                return FingerTap(LeftFingerTapAxis, t, 6.3f, 1.7f, typingActivity);
            case "ring_01_l":
                return FingerTap(LeftFingerTapAxis, t, 5.4f, 3.1f, typingActivity);
            case "pinky_01_l":
                return FingerTap(LeftFingerTapAxis, t, 4.7f, 4.4f, typingActivity);

            case "index_01_r":
                return FingerTap(RightFingerTapAxis, t, 7.6f, 0.9f, typingActivity);
            case "middle_01_r":
                return FingerTap(RightFingerTapAxis, t, 6.7f, 2.3f, typingActivity);
            case "ring_01_r":
                return FingerTap(RightFingerTapAxis, t, 5.8f, 3.8f, typingActivity);
            case "pinky_01_r":
                return FingerTap(RightFingerTapAxis, t, 4.9f, 5.2f, typingActivity);

            default:
                return Quaternion.Identity;
        }
    }

    private static Quaternion FingerTap(Vector3 axis, float t, float freq, float offset, float activity)
    {
        var wave = MathF.Max(0f, MathF.Sin(t * freq + offset));
        var press = wave * wave * wave * wave; // Crisp keystroke impulse
        var degrees = 8f + 26f * press * activity;
        return Quaternion.CreateFromAxisAngle(axis, degrees * DegreesToRadians);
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
            yawRadians = instance.BaseYawDegrees * DegreesToRadians;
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

    private static Quaternion GetWalkBoneRotation(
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
                return RotY(2.5f * sinP * stride) * RotX(-2.5f * stride - 0.8f * breathe);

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

    private static void FillIdentity(Matrix4x4[] matrices)
    {
        for (var i = 0; i < matrices.Length; i++)
            matrices[i] = Matrix4x4.Identity;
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
