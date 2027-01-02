using System.Diagnostics;
using System.Numerics;

namespace MauiSilkOpenGL;

public sealed class LaboratoryModel
{
    private const float WalkSpeed = 2.4f;
    private const float PlayerRadius = 0.32f;
    private const float RoomHalfSize = 12f;
    private const float DoorHalfWidth = 2f;
    private const float BossOfficeMinX = 12.12f;
    private const float BossOfficeMaxX = 20.0f;
    private const float BossOfficeMinZ = 1.5f;
    private const float BossOfficeMaxZ = 8.5f;
    private const float BossDoorMinZ = 4.0f;
    private const float BossDoorMaxZ = 6.0f;
    private const float ServerRoomMinX = -20.5f;
    private const float ServerRoomMaxX = -12.12f;
    private const float ServerRoomMinZ = 1.0f;
    private const float ServerRoomMaxZ = 9.0f;
    private const float ServerDoorMinZ = 4.0f;
    private const float ServerDoorMaxZ = 6.0f;
    private static readonly (Vector2 Center, Vector2 HalfSize)[] Obstacles =
    [
        (new Vector2(-7f, -10.6f), new Vector2(1.75f, 0.9f)),
        (new Vector2(0f, -10.6f), new Vector2(1.75f, 0.9f)),
        (new Vector2(7f, -10.6f), new Vector2(1.75f, 0.9f)),
        (new Vector2(-9.1f, 1.5f), new Vector2(1f, 2f)),
        (new Vector2(9.1f, 1.5f), new Vector2(1f, 2f)),
        (new Vector2(-9.1f, -1.1f), new Vector2(0.85f, 0.55f)),
        (new Vector2(9.1f, -1.1f), new Vector2(0.85f, 0.55f)),
        (new Vector2(-5.2f, -2.90f), new Vector2(0.95f, 0.72f)),
        (new Vector2(0f, -2.90f), new Vector2(0.95f, 0.72f)),
        (new Vector2(5.2f, -2.90f), new Vector2(0.95f, 0.72f)),
        (new Vector2(-9.4f, -7.2f), new Vector2(0.90f, 0.90f)),
        (new Vector2(9.4f, -7.2f), new Vector2(0.90f, 0.90f)),
        (new Vector2(-11.2f, -5.2f), new Vector2(0.65f, 0.70f)),
        (new Vector2(11.2f, -5.2f), new Vector2(0.65f, 0.70f)),
        (new Vector2(-9.6f, 7.6f), new Vector2(0.75f, 0.75f)),
        (new Vector2(9.6f, 7.6f), new Vector2(0.75f, 0.75f)),
        // Boss's Office furnishings (executive desk + boss chair, visitor chair, cabinets)
        (new Vector2(16.48f, 4.65f), new Vector2(1.02f, 1.02f)),
        (new Vector2(15.65f, 2.75f), new Vector2(0.38f, 0.38f)),
        (new Vector2(19.15f, 2.55f), new Vector2(0.55f, 0.85f)),
        (new Vector2(19.15f, 7.25f), new Vector2(0.55f, 0.85f)),
        // Server Room rack banks (4 longitudinal rows + far west wall bank)
        (new Vector2(-16.66f, 1.55f), new Vector2(2.80f, 0.44f)),
        (new Vector2(-16.66f, 3.45f), new Vector2(2.80f, 0.44f)),
        (new Vector2(-16.66f, 6.55f), new Vector2(2.80f, 0.44f)),
        (new Vector2(-16.66f, 8.45f), new Vector2(2.80f, 0.44f)),
        (new Vector2(-20.02f, 5.00f), new Vector2(0.44f, 3.40f))
    ];
    private readonly object _sync = new();
    private readonly Stopwatch _movementClock = Stopwatch.StartNew();
    private Vector2 _position;
    private float _yaw;
    private float _pitch;
    private float _walkDistance;
    private double _lastMoveSeconds = -10.0;
    private bool _isCrouching;
    private float _crouchBlend;
    private float _zoomTarget;
    private float _zoomBlend;
    private double _lastPoseSampleSeconds;

    private const float ZoomStep = 0.20f;

    public LaboratoryModel() => Reset();

    public bool IsCrouching
    {
        get
        {
            lock (_sync)
                return _isCrouching;
        }
    }

    public bool IsMoving
    {
        get
        {
            lock (_sync)
                return IsMovingLocked();
        }
    }

    public float ZoomLevel
    {
        get
        {
            lock (_sync)
                return _zoomTarget;
        }
    }

    public bool CanZoomIn
    {
        get
        {
            lock (_sync)
                return !IsMovingLocked() && _zoomTarget < 1f - 1e-4f;
        }
    }

    public bool CanZoomOut
    {
        get
        {
            lock (_sync)
                return !IsMovingLocked() && _zoomTarget > 1e-4f;
        }
    }

    public bool ToggleCrouch()
    {
        lock (_sync)
        {
            UpdatePoseBlendsLocked();
            _isCrouching = !_isCrouching;
            return _isCrouching;
        }
    }

    public bool ZoomIn()
    {
        lock (_sync)
        {
            UpdatePoseBlendsLocked();
            if (IsMovingLocked())
                return false;

            var next = MathF.Min(1f, MathF.Round((_zoomTarget + ZoomStep) * 100f) / 100f);
            if (next <= _zoomTarget + 1e-4f)
                return false;

            _zoomTarget = next;
            return true;
        }
    }

    public bool ZoomOut()
    {
        lock (_sync)
        {
            UpdatePoseBlendsLocked();
            if (IsMovingLocked())
                return false;

            var next = MathF.Max(0f, MathF.Round((_zoomTarget - ZoomStep) * 100f) / 100f);
            if (next >= _zoomTarget - 1e-4f)
                return false;

            _zoomTarget = next;
            return true;
        }
    }

    public LaboratorySnapshot CreateSnapshot()
    {
        lock (_sync)
        {
            UpdatePoseBlendsLocked();
            var isMoving = IsMovingLocked();
            return new LaboratorySnapshot(
                _position,
                _yaw,
                _pitch,
                _walkDistance,
                isMoving,
                _crouchBlend,
                _isCrouching,
                _zoomBlend,
                _zoomTarget);
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _position = new Vector2(0f, 4.5f);
            _yaw = 180f;
            _pitch = 0f;
            _walkDistance = 0f;
            _lastMoveSeconds = -10.0;
            _isCrouching = false;
            _crouchBlend = 0f;
            _zoomTarget = 0f;
            _zoomBlend = 0f;
            _lastPoseSampleSeconds = _movementClock.Elapsed.TotalSeconds;
        }
    }

    public void MoveForward(float amount)
    {
        lock (_sync)
        {
            UpdatePoseBlendsLocked();
            var speed = WalkSpeed * (1f - 0.44f * _crouchBlend);
            var yaw = _yaw * (MathF.PI / 180f);
            TryMove(new Vector2(MathF.Sin(yaw), MathF.Cos(yaw)) * amount * speed);
        }
    }

    public void MoveSideways(float amount)
    {
        lock (_sync)
        {
            UpdatePoseBlendsLocked();
            var speed = WalkSpeed * (1f - 0.44f * _crouchBlend);
            var yaw = _yaw * (MathF.PI / 180f);
            TryMove(new Vector2(MathF.Cos(yaw), -MathF.Sin(yaw)) * amount * speed);
        }
    }

    private bool IsMovingLocked() =>
        _movementClock.Elapsed.TotalSeconds - _lastMoveSeconds < 0.18;

    private void UpdatePoseBlendsLocked()
    {
        var now = _movementClock.Elapsed.TotalSeconds;
        var dt = (float)Math.Clamp(now - _lastPoseSampleSeconds, 0.0, 0.1);
        _lastPoseSampleSeconds = now;

        var crouchTarget = _isCrouching ? 1f : 0f;
        const float crouchTransitionSpeed = 5.2f; // ~0.19s smooth crouch/stand transition
        if (_crouchBlend < crouchTarget)
            _crouchBlend = MathF.Min(crouchTarget, _crouchBlend + dt * crouchTransitionSpeed);
        else if (_crouchBlend > crouchTarget)
            _crouchBlend = MathF.Max(crouchTarget, _crouchBlend - dt * crouchTransitionSpeed);

        const float zoomTransitionSpeed = 4.2f; // smooth inspect lean & camera zoom
        if (_zoomBlend < _zoomTarget)
            _zoomBlend = MathF.Min(_zoomTarget, _zoomBlend + dt * zoomTransitionSpeed);
        else if (_zoomBlend > _zoomTarget)
            _zoomBlend = MathF.Max(_zoomTarget, _zoomBlend - dt * zoomTransitionSpeed);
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
        var start = _position;
        var candidateX = new Vector2(_position.X + delta.X, _position.Y);
        if (CanOccupy(candidateX))
            _position = candidateX;

        var candidateZ = new Vector2(_position.X, _position.Y + delta.Y);
        if (CanOccupy(candidateZ))
            _position = candidateZ;

        var moved = Vector2.Distance(start, _position);
        if (moved > 1e-4f)
        {
            _walkDistance += moved * (1f + 0.35f * _crouchBlend);
            _lastMoveSeconds = _movementClock.Elapsed.TotalSeconds;
            _zoomTarget = 0f;
        }
    }

    private static bool CanOccupy(Vector2 position)
    {
        var inLab = position.X - PlayerRadius >= -RoomHalfSize + 0.08f &&
                    position.X + PlayerRadius <= RoomHalfSize - 0.08f &&
                    position.Y - PlayerRadius >= -RoomHalfSize + 0.08f &&
                    (position.Y + PlayerRadius <= RoomHalfSize - 0.08f ||
                     MathF.Abs(position.X) + PlayerRadius <= DoorHalfWidth);

        var inBossOffice = position.X - PlayerRadius >= BossOfficeMinX + 0.08f &&
                           position.X + PlayerRadius <= BossOfficeMaxX - 0.08f &&
                           position.Y - PlayerRadius >= BossOfficeMinZ + 0.08f &&
                           position.Y + PlayerRadius <= BossOfficeMaxZ - 0.08f;

        var inBossDoorway = position.X >= RoomHalfSize - 0.08f - PlayerRadius &&
                            position.X <= BossOfficeMinX + 0.08f + PlayerRadius &&
                            position.Y - PlayerRadius >= BossDoorMinZ + 0.06f &&
                            position.Y + PlayerRadius <= BossDoorMaxZ - 0.06f;

        var inServerRoom = position.X - PlayerRadius >= ServerRoomMinX + 0.08f &&
                           position.X + PlayerRadius <= ServerRoomMaxX - 0.08f &&
                           position.Y - PlayerRadius >= ServerRoomMinZ + 0.08f &&
                           position.Y + PlayerRadius <= ServerRoomMaxZ - 0.08f;

        var inServerDoorway = position.X >= ServerRoomMaxX - 0.08f - PlayerRadius &&
                              position.X <= -RoomHalfSize + 0.08f + PlayerRadius &&
                              position.Y - PlayerRadius >= ServerDoorMinZ + 0.06f &&
                              position.Y + PlayerRadius <= ServerDoorMaxZ - 0.06f;

        if (!inLab && !inBossOffice && !inBossDoorway && !inServerRoom && !inServerDoorway)
            return false;

        return !Obstacles.Any(obstacle =>
            MathF.Abs(position.X - obstacle.Center.X) < obstacle.HalfSize.X + PlayerRadius &&
            MathF.Abs(position.Y - obstacle.Center.Y) < obstacle.HalfSize.Y + PlayerRadius);
    }
}

public readonly record struct LaboratorySnapshot(
    Vector2 Position,
    float Yaw,
    float Pitch = 0f,
    float WalkDistance = 0f,
    bool IsMoving = false,
    float CrouchBlend = 0f,
    bool IsCrouching = false,
    float ZoomBlend = 0f,
    float ZoomTarget = 0f);

internal readonly record struct LaboratoryMeshBatch(string? Texture, int FirstVertex, int VertexCount, bool Transparent = false);

internal readonly record struct LaboratoryMesh(
    float[] Vertices,
    LaboratoryMeshBatch[] Batches,
    LaboratoryCharacterTexture[] CharacterTextures);

internal sealed record LaboratorySceneData(
    float[] RoomVertices,
    LaboratoryMeshBatch[] RoomBatches,
    LaboratoryPropInstance[] Props,
    LaboratoryCharacterInstance[] Characters,
    LaboratoryCharacterTexture[] AssetTextures,
    bool HasPlayerCharacter,
    LaboratoryCharacterTexture[]? RoomTextures = null);

internal static class LaboratoryScene
{
    // Scene dimensions, movement distances, and character geometry are in meters.
    private const float RoomHalfSize = 12f;
    private const float RoomHeight = 4.8f;
    private const float BossOfficeWallThickness = 0.12f;
    private const float BossOfficeMinX = RoomHalfSize + BossOfficeWallThickness;
    private const float BossOfficeMaxX = 20.0f;
    private const float BossOfficeMinZ = 1.5f;
    private const float BossOfficeMaxZ = 8.5f;
    private const float BossDoorMinZ = 4.0f;
    private const float BossDoorMaxZ = 6.0f;
    private const float BossDoorHeight = 2.5f;
    private const float BossWindowMinZ = 6.35f;
    private const float BossWindowMaxZ = 8.05f;
    private const float BossWindowMinY = 1.15f;
    private const float BossWindowMaxY = 2.35f;
    private const float ServerRoomMinX = -20.5f;
    private const float ServerRoomMaxX = -RoomHalfSize - BossOfficeWallThickness;
    private const float ServerRoomMinZ = 1.0f;
    private const float ServerRoomMaxZ = 9.0f;
    private const float ServerDoorMinZ = 4.0f;
    private const float ServerDoorMaxZ = 6.0f;
    private const float ServerDoorHeight = 2.5f;
    private const float ServerWindowMinZ = 6.35f;
    private const float ServerWindowMaxZ = 8.05f;
    private const float ServerWindowMinY = 1.15f;
    private const float ServerWindowMaxY = 2.35f;
    internal const float PlayerEyeHeight = 1.62f;
    private const float PlayerCrouchEyeHeight = 1.16f;
    private const float ThirdPersonPivotHeight = 1.70f;
    private const float ThirdPersonCrouchPivotHeight = 1.24f;
    private const float ThirdPersonCameraDistance = 1.90f;
    private const float ThirdPersonCameraHeightAboveHead = 0.52f;
    private const float ThirdPersonCrouchHeightAboveHead = 0.44f;
    private const float DefaultFieldOfViewDegrees = 45f;
    private const float InspectMidFieldOfViewDegrees = 34f;
    private const float InspectMaxFieldOfViewDegrees = 18f;
    private const float InspectStandHeadForwardOffset = 0.24f;
    private const float InspectCrouchHeadForwardOffset = 0.18f;
    private const float InspectStandHeadVerticalOffset = -0.06f;
    private const float InspectCrouchHeadVerticalOffset = -0.08f;
    private const float InspectHeadPassThreshold = 0.55f;
    private const float InspectHidePlayerThreshold = 0.44f;
    private const float ThirdPersonInspectEyeHeightOffset = -0.06f;
    private const float ThirdPersonInspectForwardBeyondHead = 0.24f;
    private const int FloatsPerVertex = 8;
    private const int DefaultCharactersPerRow = 5;
    private const float DefaultCharacterSpacing = 2.7f;
    private const float MaxCharacterRowSpan = 13.0f;
    private static readonly float[] CharacterRowZ = [0f, -1.7f, -5.0f, -6.8f, -8.6f, 2.0f, 7.0f, 8.8f];

    internal static bool ShouldHidePlayerCharacter(LaboratorySnapshot snapshot) =>
        snapshot.ZoomBlend >= InspectHidePlayerThreshold;

    internal static float ComputeFieldOfViewDegrees(LaboratorySnapshot snapshot)
    {
        var zoomT = Math.Clamp(snapshot.ZoomBlend, 0f, 1f);
        if (zoomT <= InspectHeadPassThreshold)
        {
            var u = zoomT / InspectHeadPassThreshold;
            return Lerp(DefaultFieldOfViewDegrees, InspectMidFieldOfViewDegrees, u);
        }

        var v = (zoomT - InspectHeadPassThreshold) / (1f - InspectHeadPassThreshold);
        return Lerp(InspectMidFieldOfViewDegrees, InspectMaxFieldOfViewDegrees, v);
    }

    internal static void ComputeCamera(
        LaboratorySnapshot snapshot,
        bool thirdPerson,
        out Vector3 camera,
        out Vector3 target)
    {
        const float degToRad = MathF.PI / 180f;
        var yaw = snapshot.Yaw * degToRad;
        var pitch = snapshot.Pitch * degToRad;
        var cosPitch = MathF.Cos(pitch);
        var flatForward = new Vector3(MathF.Sin(yaw), 0f, MathF.Cos(yaw));
        var forward = new Vector3(flatForward.X * cosPitch, MathF.Sin(pitch), flatForward.Z * cosPitch);

        var crouchT = Math.Clamp(snapshot.CrouchBlend, 0f, 1f);
        crouchT = crouchT * crouchT * (3f - 2f * crouchT);

        var zoomT = Math.Clamp(snapshot.ZoomBlend, 0f, 1f);

        var headForwardOffset = Lerp(InspectStandHeadForwardOffset, InspectCrouchHeadForwardOffset, crouchT) * zoomT;
        var headVerticalOffset = Lerp(InspectStandHeadVerticalOffset, InspectCrouchHeadVerticalOffset, crouchT) * zoomT;

        if (!thirdPerson)
        {
            var eyeHeight = Lerp(PlayerEyeHeight, PlayerCrouchEyeHeight, crouchT) + headVerticalOffset;
            var originFp = new Vector3(snapshot.Position.X, eyeHeight, snapshot.Position.Y);
            var desiredFp = originFp + flatForward * (headForwardOffset + ThirdPersonInspectForwardBeyondHead * zoomT);
            camera = ClampCameraRayToRoom(originFp, desiredFp, wallMargin: 0.14f, minT: 0f);
            target = camera + forward;
            return;
        }

        // Third-person camera starts above and behind the player's head, then smoothly advances with the
        // player's leaning head and moves right past eye position for an unobstructed close-up inspect view.
        var pivotHeight = Lerp(ThirdPersonPivotHeight, ThirdPersonCrouchPivotHeight, crouchT) + headVerticalOffset;
        var baseHeightAboveHead = Lerp(ThirdPersonCameraHeightAboveHead, ThirdPersonCrouchHeightAboveHead, crouchT);

        float cameraDistance;
        float heightAboveHead;
        if (zoomT <= InspectHeadPassThreshold)
        {
            var u = zoomT / InspectHeadPassThreshold;
            cameraDistance = Lerp(ThirdPersonCameraDistance, 0f, u);
            heightAboveHead = Lerp(baseHeightAboveHead, ThirdPersonInspectEyeHeightOffset, u);
        }
        else
        {
            var v = (zoomT - InspectHeadPassThreshold) / (1f - InspectHeadPassThreshold);
            cameraDistance = Lerp(0f, -ThirdPersonInspectForwardBeyondHead, v);
            heightAboveHead = ThirdPersonInspectEyeHeightOffset;
        }

        var origin = new Vector3(snapshot.Position.X, pivotHeight, snapshot.Position.Y);
        var pivot = origin + flatForward * headForwardOffset;
        var orbitPitch = Lerp(pitch, Math.Clamp(pitch, -65f * degToRad, 22f * degToRad), zoomT);
        var cosOrbitPitch = MathF.Cos(orbitPitch);
        var orbitForward = new Vector3(flatForward.X * cosOrbitPitch, MathF.Sin(orbitPitch), flatForward.Z * cosOrbitPitch);
        var desiredCamera = pivot - orbitForward * cameraDistance + new Vector3(0f, heightAboveHead, 0f);

        var wallMargin = Lerp(0.35f, 0.14f, zoomT);
        var minT = cameraDistance > 0.25f ? 0.22f : 0f;
        camera = ClampCameraRayToRoom(origin, desiredCamera, wallMargin, minT);

        var aimOrigin = Vector3.Lerp(pivot, camera, zoomT);
        target = aimOrigin + forward * 7.0f;
    }

    private static Vector3 ClampCameraRayToRoom(Vector3 origin, Vector3 desiredCamera, float wallMargin, float minT)
    {
        var ray = desiredCamera - origin;
        var maxT = 1.0f;
        const float minY = 0.35f;
        const float maxY = RoomHeight - 0.28f;

        var inBossOffice = origin.X >= RoomHalfSize + BossOfficeWallThickness * 0.5f;
        var inServerRoom = origin.X <= -RoomHalfSize - BossOfficeWallThickness * 0.5f;
        var minX = inBossOffice
            ? BossOfficeMinX + wallMargin
            : inServerRoom
                ? ServerRoomMinX + wallMargin
                : -RoomHalfSize + wallMargin;
        var maxX = inBossOffice
            ? BossOfficeMaxX - wallMargin
            : inServerRoom
                ? ServerRoomMaxX - wallMargin
                : RoomHalfSize - wallMargin;
        var minZ = inBossOffice
            ? BossOfficeMinZ + wallMargin
            : inServerRoom
                ? ServerRoomMinZ + wallMargin
                : -RoomHalfSize + wallMargin;
        var maxZ = inBossOffice
            ? BossOfficeMaxZ - wallMargin
            : inServerRoom
                ? ServerRoomMaxZ - wallMargin
                : RoomHalfSize - wallMargin;

        // Allow the camera ray to pass cleanly through the Boss's Office and Server Room doorways without snagging.
        if (MathF.Abs(ray.X) > 1e-4f)
        {
            var tBossDoor = (RoomHalfSize + BossOfficeWallThickness * 0.5f - origin.X) / ray.X;
            if (tBossDoor > 0f && tBossDoor < 1f)
            {
                var doorCross = origin + ray * tBossDoor;
                if (doorCross.Z >= BossDoorMinZ + 0.22f &&
                    doorCross.Z <= BossDoorMaxZ - 0.22f &&
                    doorCross.Y <= BossDoorHeight - 0.15f)
                {
                    if (inBossOffice)
                        minX = -RoomHalfSize + wallMargin;
                    else
                        maxX = BossOfficeMaxX - wallMargin;
                }
            }

            var tServerDoor = (-RoomHalfSize - BossOfficeWallThickness * 0.5f - origin.X) / ray.X;
            if (tServerDoor > 0f && tServerDoor < 1f)
            {
                var doorCross = origin + ray * tServerDoor;
                if (doorCross.Z >= ServerDoorMinZ + 0.22f &&
                    doorCross.Z <= ServerDoorMaxZ - 0.22f &&
                    doorCross.Y <= ServerDoorHeight - 0.15f)
                {
                    if (inServerRoom)
                        maxX = RoomHalfSize - wallMargin;
                    else
                        minX = ServerRoomMinX + wallMargin;
                }
            }
        }

        if (MathF.Abs(ray.X) > 1e-4f)
        {
            var limitX = ray.X > 0f ? maxX : minX;
            maxT = MathF.Min(maxT, (limitX - origin.X) / ray.X);
        }
        if (MathF.Abs(ray.Z) > 1e-4f)
        {
            var limitZ = ray.Z > 0f ? maxZ : minZ;
            maxT = MathF.Min(maxT, (limitZ - origin.Z) / ray.Z);
        }
        if (MathF.Abs(ray.Y) > 1e-4f)
        {
            var limitY = ray.Y > 0f ? maxY : minY;
            maxT = MathF.Min(maxT, (limitY - origin.Y) / ray.Y);
        }

        var t = Math.Clamp(maxT, minT, 1.0f);
        return origin + ray * t;
    }

    public static LaboratorySceneData CreateScene(
        Action<float, string>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        onProgress?.Invoke(0.02f, "Building laboratory rooms...");

        var vertices = new List<float>(4_000);
        var batches = new List<LaboratoryMeshBatch>();

        AddRoomShell(vertices, batches);
        onProgress?.Invoke(0.06f, "Loading laboratory equipment...");

        var (props, propTextures) = LaboratoryProps.LoadAll(
            onProgress: (done, total, name) =>
            {
                var frac = total > 0 ? (float)done / total : 1f;
                onProgress?.Invoke(0.06f + frac * 0.28f, $"Loading equipment ({Math.Min(done + 1, total)}/{total})...");
            },
            cancellationToken: cancellationToken);

        onProgress?.Invoke(0.35f, "Loading weapons...");
        var weaponModels = LaboratoryWeapon.LoadAllSkinned(
            onProgress: (done, total, name) =>
            {
                var frac = total > 0 ? (float)done / total : 1f;
                onProgress?.Invoke(0.35f + frac * 0.07f, $"Loading weapons ({Math.Min(done + 1, total)}/{total})...");
            },
            cancellationToken: cancellationToken);

        onProgress?.Invoke(0.42f, "Loading characters...");
        var characterModels = LaboratoryCharacterModel.LoadAllSkinned(
            staticBoneRotationsForAsset: assetPath =>
            {
                var role = LaboratoryCharacterAnimator.GetRole(assetPath);
                if (role == LaboratoryCharacterRole.Soldier && weaponModels.Length > 0)
                    return LaboratoryWeapon.RightHandFingerPose;
                if (role == LaboratoryCharacterRole.OfficeWorker)
                    return LaboratoryCharacterAnimator.OfficeTypingFingerPose;
                return null;
            },
            keepTypingFingersForAsset: assetPath =>
                LaboratoryCharacterAnimator.GetRole(assetPath) == LaboratoryCharacterRole.OfficeWorker,
            onProgress: (done, total, name) =>
            {
                var frac = total > 0 ? (float)done / total : 1f;
                onProgress?.Invoke(0.42f + frac * 0.40f, $"Loading characters ({Math.Min(done + 1, total)}/{total})...");
            },
            cancellationToken: cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        onProgress?.Invoke(0.83f, "Generating room textures...");
        var roomTextureNames = new[] { "floor", "wall", "ceiling" };
        var roomTextures = new LaboratoryCharacterTexture[roomTextureNames.Length];
        for (var i = 0; i < roomTextureNames.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = roomTextureNames[i];
            var pixels = CreateTexture(name, 512, out var texWidth, out var texHeight);
            roomTextures[i] = new LaboratoryCharacterTexture(name, texWidth, texHeight, pixels);
            onProgress?.Invoke(0.83f + ((i + 1f) / roomTextureNames.Length) * 0.07f, "Generating room textures...");
        }

        var assetTextures = characterModels.SelectMany(model => model.Textures)
            .Concat(weaponModels.SelectMany(model => model.Textures))
            .Concat(propTextures)
            .ToArray();

        var roles = characterModels.Select(model => LaboratoryCharacterAnimator.GetRole(model.AssetPath)).ToArray();
        var hasPlayerCharacter = roles.Contains(LaboratoryCharacterRole.Player);

        // Standing/patrolling NPCs (soldiers and generic static characters) share the open floor grid.
        var floorNpcIndices = new List<int>();
        var officeWorkerIndices = new List<int>();
        for (var index = 0; index < characterModels.Length; index++)
        {
            if (roles[index] == LaboratoryCharacterRole.OfficeWorker)
                officeWorkerIndices.Add(index);
            else if (roles[index] != LaboratoryCharacterRole.Player && roles[index] != LaboratoryCharacterRole.Boss)
                floorNpcIndices.Add(index);
        }

        var floorPositions = GetCharacterPositions(floorNpcIndices.Count);
        var patrolHalfDistance = floorNpcIndices.Count <= DefaultCharactersPerRow ? 1.25f : 0.55f;
        var characters = new LaboratoryCharacterInstance[characterModels.Length];
        var usedDeskSeats = new bool[LaboratoryProps.PcDeskSeats.Length];
        var armedIndex = 0;
        var floorCursor = 0;

        for (var index = 0; index < characterModels.Length; index++)
        {
            var model = characterModels[index];
            var role = roles[index];

            if (role == LaboratoryCharacterRole.Player)
            {
                characters[index] = new LaboratoryCharacterInstance(
                    model,
                    WeaponModel: null,
                    BasePosition: new Vector3(0f, 0f, 4.5f),
                    BaseYawDegrees: 180f,
                    PatrolHalfDistance: 0f,
                    PhaseOffset: 0f,
                    Role: LaboratoryCharacterRole.Player);
                continue;
            }

            if (role == LaboratoryCharacterRole.Boss)
            {
                var bossSeat = LaboratoryProps.BossSeat;
                characters[index] = new LaboratoryCharacterInstance(
                    model,
                    WeaponModel: null,
                    BasePosition: bossSeat.SeatPosition,
                    BaseYawDegrees: bossSeat.FacingYawDegrees,
                    PatrolHalfDistance: 0f,
                    PhaseOffset: index * 1.3f,
                    Role: LaboratoryCharacterRole.Boss);
                continue;
            }

            if (role == LaboratoryCharacterRole.OfficeWorker)
            {
                // Find the nearest empty PC desk seat relative to the center of the lab (0, 0, 0).
                var bestSeat = -1;
                var bestDistSq = float.PositiveInfinity;
                var reference = Vector3.Zero;
                for (var s = 0; s < LaboratoryProps.PcDeskSeats.Length; s++)
                {
                    if (usedDeskSeats[s])
                        continue;
                    var distSq = Vector3.DistanceSquared(reference, LaboratoryProps.PcDeskSeats[s].SeatPosition);
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        bestSeat = s;
                    }
                }

                if (bestSeat >= 0)
                {
                    usedDeskSeats[bestSeat] = true;
                    var seat = LaboratoryProps.PcDeskSeats[bestSeat];
                    characters[index] = new LaboratoryCharacterInstance(
                        model,
                        WeaponModel: null,
                        BasePosition: seat.SeatPosition,
                        BaseYawDegrees: seat.FacingYawDegrees,
                        PatrolHalfDistance: 0f,
                        PhaseOffset: index * 1.9f,
                        Role: LaboratoryCharacterRole.OfficeWorker);
                }
                else
                {
                    // More office_female characters than empty PC tables: fall back to a standing spot.
                    var fallbackPos = new Vector3(-4.5f + index * 1.8f, 0f, -5.2f);
                    characters[index] = new LaboratoryCharacterInstance(
                        model,
                        WeaponModel: null,
                        BasePosition: fallbackPos,
                        BaseYawDegrees: 0f,
                        PatrolHalfDistance: 0f,
                        PhaseOffset: index * 1.9f,
                        Role: LaboratoryCharacterRole.Static);
                }
                continue;
            }

            var position = floorPositions[floorCursor++];
            LaboratorySkinnedModel? weapon = null;
            if (role == LaboratoryCharacterRole.Soldier &&
                weaponModels.Length > 0 &&
                model.RightHandBoneIndex >= 0 &&
                model.RightHandWeaponLocal.HasValue)
            {
                weapon = weaponModels[armedIndex++ % weaponModels.Length];
            }

            characters[index] = new LaboratoryCharacterInstance(
                model,
                weapon,
                position,
                BaseYawDegrees: 0f,
                PatrolHalfDistance: role == LaboratoryCharacterRole.Soldier ? patrolHalfDistance : 0f,
                PhaseOffset: index * 2.85f,
                Role: role);
        }

        return new LaboratorySceneData(vertices.ToArray(), batches.ToArray(), props, characters, assetTextures, hasPlayerCharacter, roomTextures);
    }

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

        AddRoomGeometry(vertices, batches);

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

    private static void AddRoomGeometry(List<float> vertices, List<LaboratoryMeshBatch> batches)
    {
        AddRoomShell(vertices, batches);
        AddLaboratoryFurnishings(vertices, batches);
    }

    private static void AddRoomShell(List<float> vertices, List<LaboratoryMeshBatch> batches)
    {
        // Subdivided floor with soft corner ambient occlusion and central overhead light falloff.
        const int floorGrid = 6;
        var step = (RoomHalfSize * 2f) / floorGrid;
        var floorStart = vertices.Count / FloatsPerVertex;
        for (var gz = 0; gz < floorGrid; gz++)
        for (var gx = 0; gx < floorGrid; gx++)
        {
            var x0 = -RoomHalfSize + gx * step;
            var x1 = x0 + step;
            var z0 = -RoomHalfSize + gz * step;
            var z1 = z0 + step;
            var a = new Vector3(x0, 0f, z0);
            var b = new Vector3(x1, 0f, z0);
            var c = new Vector3(x1, 0f, z1);
            var d = new Vector3(x0, 0f, z1);
            AddShadedTexturedQuad(vertices,
                a, new Vector2((x0 + RoomHalfSize) / 4f, (z0 + RoomHalfSize) / 4f), FloorVertexColor(x0, z0),
                b, new Vector2((x1 + RoomHalfSize) / 4f, (z0 + RoomHalfSize) / 4f), FloorVertexColor(x1, z0),
                c, new Vector2((x1 + RoomHalfSize) / 4f, (z1 + RoomHalfSize) / 4f), FloorVertexColor(x1, z1),
                d, new Vector2((x0 + RoomHalfSize) / 4f, (z1 + RoomHalfSize) / 4f), FloorVertexColor(x0, z1));
        }
        AddBatch(batches, "floor", floorStart, vertices.Count / FloatsPerVertex);

        // Walls mapped vertically v = y / RoomHeight so baseboards, dado stripe, and cornices align continuously.
        AddLeftWallWithServerDoor(vertices, batches);
        AddRightWallWithBossDoor(vertices, batches);
        AddWallQuad(vertices, batches,
            new Vector3(-RoomHalfSize, 0f, -RoomHalfSize),
            new Vector3(RoomHalfSize, 0f, -RoomHalfSize),
            0f, RoomHeight, new Vector3(0.94f, 0.95f, 0.96f));
        AddFrontWall(vertices, batches);

        // Suspended acoustic ceiling grid with recessed overhead fluorescent troffers.
        var ceilingStart = vertices.Count / FloatsPerVertex;
        for (var gz = 0; gz < floorGrid; gz++)
        for (var gx = 0; gx < floorGrid; gx++)
        {
            var x0 = -RoomHalfSize + gx * step;
            var x1 = x0 + step;
            var z0 = -RoomHalfSize + gz * step;
            var z1 = z0 + step;
            var a = new Vector3(x0, RoomHeight, z0);
            var b = new Vector3(x1, RoomHeight, z0);
            var c = new Vector3(x1, RoomHeight, z1);
            var d = new Vector3(x0, RoomHeight, z1);
            AddShadedTexturedQuad(vertices,
                a, new Vector2((x0 + RoomHalfSize) / 4f, (z0 + RoomHalfSize) / 4f), CeilingVertexColor(x0, z0),
                b, new Vector2((x1 + RoomHalfSize) / 4f, (z0 + RoomHalfSize) / 4f), CeilingVertexColor(x1, z0),
                c, new Vector2((x1 + RoomHalfSize) / 4f, (z1 + RoomHalfSize) / 4f), CeilingVertexColor(x1, z1),
                d, new Vector2((x0 + RoomHalfSize) / 4f, (z1 + RoomHalfSize) / 4f), CeilingVertexColor(x0, z1));
        }
        AddBatch(batches, "ceiling", ceilingStart, vertices.Count / FloatsPerVertex);

        AddBossOfficeRoom(vertices, batches);
        AddServerRoom(vertices, batches);
    }

    private static void AddLeftWallWithServerDoor(List<float> vertices, List<LaboratoryMeshBatch> batches)
    {
        var x = -RoomHalfSize;
        var labLeftTint = new Vector3(0.88f, 0.90f, 0.92f);

        // North of doorway (Z = -12 .. 4.0)
        AddWallQuad(vertices, batches,
            new Vector3(x, 0f, -RoomHalfSize), new Vector3(x, 0f, ServerDoorMinZ),
            0f, RoomHeight, labLeftTint, uStart: 0f);
        // Header above Server Room doorway (Z = 4.0 .. 6.0)
        AddWallQuad(vertices, batches,
            new Vector3(x, 0f, ServerDoorMinZ), new Vector3(x, 0f, ServerDoorMaxZ),
            ServerDoorHeight, RoomHeight, labLeftTint, uStart: (ServerDoorMinZ + RoomHalfSize) / 4f);
        // Pillar between doorway and viewing window (Z = 6.0 .. 6.35)
        AddWallQuad(vertices, batches,
            new Vector3(x, 0f, ServerDoorMaxZ), new Vector3(x, 0f, ServerWindowMinZ),
            0f, RoomHeight, labLeftTint, uStart: (ServerDoorMaxZ + RoomHalfSize) / 4f);
        // Below and above viewing window (Z = 6.35 .. 8.05)
        AddWallQuad(vertices, batches,
            new Vector3(x, 0f, ServerWindowMinZ), new Vector3(x, 0f, ServerWindowMaxZ),
            0f, ServerWindowMinY, labLeftTint, uStart: (ServerWindowMinZ + RoomHalfSize) / 4f);
        AddWallQuad(vertices, batches,
            new Vector3(x, 0f, ServerWindowMinZ), new Vector3(x, 0f, ServerWindowMaxZ),
            ServerWindowMaxY, RoomHeight, labLeftTint, uStart: (ServerWindowMinZ + RoomHalfSize) / 4f);
        // South of viewing window (Z = 8.05 .. 12)
        AddWallQuad(vertices, batches,
            new Vector3(x, 0f, ServerWindowMaxZ), new Vector3(x, 0f, RoomHalfSize),
            0f, RoomHeight, labLeftTint, uStart: (ServerWindowMaxZ + RoomHalfSize) / 4f);

        // Industrial brushed-steel security doorframe with retracted sliding doors and glowing cyan status bar.
        var doorCenterX = -RoomHalfSize - BossOfficeWallThickness * 0.5f;
        var steelFrame = new Vector4(0.18f, 0.21f, 0.25f, 1f);
        var slidingDoor = new Vector4(0.24f, 0.28f, 0.32f, 1f);
        var cyanBeacon = new Vector4(0.18f, 0.88f, 0.98f, 1f);
        var hazardYellow = new Vector4(0.84f, 0.66f, 0.16f, 1f);

        // Jambs, heavy header & overhead sliding track
        AddLitBox(vertices, batches, new Vector3(doorCenterX, ServerDoorHeight * 0.5f, ServerDoorMinZ - 0.06f), new Vector3(0.26f, ServerDoorHeight, 0.14f), steelFrame);
        AddLitBox(vertices, batches, new Vector3(doorCenterX, ServerDoorHeight * 0.5f, ServerDoorMaxZ + 0.06f), new Vector3(0.26f, ServerDoorHeight, 0.14f), steelFrame);
        AddLitBox(vertices, batches, new Vector3(doorCenterX, ServerDoorHeight + 0.09f, (ServerDoorMinZ + ServerDoorMaxZ) * 0.5f), new Vector3(0.30f, 0.20f, (ServerDoorMaxZ - ServerDoorMinZ) + 0.34f), steelFrame);

        // Glowing cyan Server Room status beacon strip on the lab side above the door
        AddLitBox(vertices, batches, new Vector3(-RoomHalfSize + 0.04f, ServerDoorHeight + 0.30f, (ServerDoorMinZ + ServerDoorMaxZ) * 0.5f), new Vector3(0.04f, 0.14f, 0.82f), steelFrame);
        AddLitBox(vertices, batches, new Vector3(-RoomHalfSize + 0.065f, ServerDoorHeight + 0.30f, (ServerDoorMinZ + ServerDoorMaxZ) * 0.5f), new Vector3(0.02f, 0.06f, 0.66f), cyanBeacon);

        // Retracted double sliding security door panels sitting cleanly in their open side pockets (inside the server room wall)
        AddLitBox(vertices, batches, new Vector3(ServerRoomMaxX - 0.06f, (ServerDoorHeight - 0.04f) * 0.5f, ServerDoorMinZ - 0.44f), new Vector3(0.08f, ServerDoorHeight - 0.04f, 0.86f), slidingDoor);
        AddLitBox(vertices, batches, new Vector3(ServerRoomMaxX - 0.06f, (ServerDoorHeight - 0.04f) * 0.5f, ServerDoorMaxZ + 0.44f), new Vector3(0.08f, ServerDoorHeight - 0.04f, 0.86f), slidingDoor);
        // Subtle hazard threshold strip on the doorway floor
        AddLitBox(vertices, batches, new Vector3(doorCenterX, 0.008f, (ServerDoorMinZ + ServerDoorMaxZ) * 0.5f), new Vector3(0.24f, 0.016f, ServerDoorMaxZ - ServerDoorMinZ), hazardYellow);

        // Framed server-room observation window beside the door with steel mullions
        var winCenterZ = (ServerWindowMinZ + ServerWindowMaxZ) * 0.5f;
        var winWidth = ServerWindowMaxZ - ServerWindowMinZ;
        var winHeight = ServerWindowMaxY - ServerWindowMinY;
        AddLitBox(vertices, batches, new Vector3(doorCenterX, ServerWindowMinY - 0.04f, winCenterZ), new Vector3(0.24f, 0.09f, winWidth + 0.12f), steelFrame);
        AddLitBox(vertices, batches, new Vector3(doorCenterX, ServerWindowMaxY + 0.04f, winCenterZ), new Vector3(0.24f, 0.09f, winWidth + 0.12f), steelFrame);
        AddLitBox(vertices, batches, new Vector3(doorCenterX, (ServerWindowMinY + ServerWindowMaxY) * 0.5f, ServerWindowMinZ - 0.03f), new Vector3(0.24f, winHeight, 0.08f), steelFrame);
        AddLitBox(vertices, batches, new Vector3(doorCenterX, (ServerWindowMinY + ServerWindowMaxY) * 0.5f, ServerWindowMaxZ + 0.03f), new Vector3(0.24f, winHeight, 0.08f), steelFrame);
        AddLitBox(vertices, batches, new Vector3(doorCenterX, (ServerWindowMinY + ServerWindowMaxY) * 0.5f, winCenterZ), new Vector3(0.08f, winHeight, 0.05f), steelFrame);
    }

    private static void AddServerRoom(List<float> vertices, List<LaboratoryMeshBatch> batches)
    {
        // Cool anti-static raised data-center floor (subdivided 3x3 for soft ambient occlusion) + threshold strip.
        var floorStart = vertices.Count / FloatsPerVertex;
        const int gxCount = 3;
        const int gzCount = 3;
        var dx = (ServerRoomMaxX - ServerRoomMinX) / gxCount;
        var dz = (ServerRoomMaxZ - ServerRoomMinZ) / gzCount;
        var serverFloorTint = new Vector3(0.58f, 0.68f, 0.80f);

        Vector3 ServerFloorColor(float x, float z)
        {
            var wallDist = MathF.Min(
                MathF.Min(x - ServerRoomMinX, ServerRoomMaxX - x),
                MathF.Min(z - ServerRoomMinZ, ServerRoomMaxZ - z));
            var ao = Math.Clamp(0.70f + wallDist * 0.10f, 0.70f, 1.0f);
            return serverFloorTint * ao;
        }

        for (var gz = 0; gz < gzCount; gz++)
        for (var gx = 0; gx < gxCount; gx++)
        {
            var x0 = ServerRoomMinX + gx * dx;
            var x1 = x0 + dx;
            var z0 = ServerRoomMinZ + gz * dz;
            var z1 = z0 + dz;
            AddShadedTexturedQuad(vertices,
                new Vector3(x0, 0f, z0), new Vector2(x0 / 4f, z0 / 4f), ServerFloorColor(x0, z0),
                new Vector3(x1, 0f, z0), new Vector2(x1 / 4f, z0 / 4f), ServerFloorColor(x1, z0),
                new Vector3(x1, 0f, z1), new Vector2(x1 / 4f, z1 / 4f), ServerFloorColor(x1, z1),
                new Vector3(x0, 0f, z1), new Vector2(x0 / 4f, z1 / 4f), ServerFloorColor(x0, z1));
        }

        AddShadedTexturedQuad(vertices,
            new Vector3(ServerRoomMaxX, 0f, ServerDoorMinZ), new Vector2(ServerRoomMaxX / 4f, ServerDoorMinZ / 4f), serverFloorTint * 0.85f,
            new Vector3(-RoomHalfSize, 0f, ServerDoorMinZ), new Vector2(-RoomHalfSize / 4f, ServerDoorMinZ / 4f), serverFloorTint * 0.85f,
            new Vector3(-RoomHalfSize, 0f, ServerDoorMaxZ), new Vector2(-RoomHalfSize / 4f, ServerDoorMaxZ / 4f), serverFloorTint * 0.85f,
            new Vector3(ServerRoomMaxX, 0f, ServerDoorMaxZ), new Vector2(ServerRoomMaxX / 4f, ServerDoorMaxZ / 4f), serverFloorTint * 0.85f);
        AddBatch(batches, "floor", floorStart, vertices.Count / FloatsPerVertex);

        // Perforated dark cold-aisle floor grating runner down the main aisle + overhead cable trays above each rack row.
        var grateColor = new Vector4(0.18f, 0.24f, 0.30f, 1f);
        var trayColor = new Vector4(0.24f, 0.28f, 0.34f, 1f);
        var ductAccent = new Vector4(0.16f, 0.62f, 0.78f, 1f);
        AddLitBox(vertices, batches, new Vector3(-16.20f, 0.008f, 5.00f), new Vector3(6.40f, 0.016f, 1.30f), grateColor);
        foreach (var rowZ in new[] { 1.55f, 3.45f, 6.55f, 8.45f })
        {
            AddLitBox(vertices, batches, new Vector3(-16.66f, 2.74f, rowZ), new Vector3(5.80f, 0.10f, 0.42f), trayColor);
            AddLitBox(vertices, batches, new Vector3(-16.66f, 2.81f, rowZ), new Vector3(5.80f, 0.04f, 0.18f), ductAccent);
        }
        // Cross-aisle overhead main cable trunk connecting all 4 rows
        AddLitBox(vertices, batches, new Vector3(-13.45f, 2.76f, 5.00f), new Vector3(0.45f, 0.12f, 7.20f), trayColor);

        // Cool steel-blue data-center interior walls.
        var serverWallTint = new Vector3(0.68f, 0.76f, 0.85f);
        var serverSideTint = new Vector3(0.62f, 0.70f, 0.79f);
        // Far west wall (X = ServerRoomMinX)
        AddWallQuad(vertices, batches,
            new Vector3(ServerRoomMinX, 0f, ServerRoomMinZ),
            new Vector3(ServerRoomMinX, 0f, ServerRoomMaxZ),
            0f, RoomHeight, serverWallTint);
        // North wall (Z = ServerRoomMinZ)
        AddWallQuad(vertices, batches,
            new Vector3(ServerRoomMinX, 0f, ServerRoomMinZ),
            new Vector3(ServerRoomMaxX, 0f, ServerRoomMinZ),
            0f, RoomHeight, serverSideTint);
        // South wall (Z = ServerRoomMaxZ)
        AddWallQuad(vertices, batches,
            new Vector3(ServerRoomMaxX, 0f, ServerRoomMaxZ),
            new Vector3(ServerRoomMinX, 0f, ServerRoomMaxZ),
            0f, RoomHeight, serverSideTint);

        // East interior wall (X = ServerRoomMaxX, facing into the server room) with matching door & viewing window openings.
        AddWallQuad(vertices, batches,
            new Vector3(ServerRoomMaxX, 0f, ServerRoomMaxZ), new Vector3(ServerRoomMaxX, 0f, ServerWindowMaxZ),
            0f, RoomHeight, serverWallTint, uStart: 0f);
        AddWallQuad(vertices, batches,
            new Vector3(ServerRoomMaxX, 0f, ServerWindowMaxZ), new Vector3(ServerRoomMaxX, 0f, ServerWindowMinZ),
            0f, ServerWindowMinY, serverWallTint, uStart: (ServerRoomMaxZ - ServerWindowMaxZ) / 4f);
        AddWallQuad(vertices, batches,
            new Vector3(ServerRoomMaxX, 0f, ServerWindowMaxZ), new Vector3(ServerRoomMaxX, 0f, ServerWindowMinZ),
            ServerWindowMaxY, RoomHeight, serverWallTint, uStart: (ServerRoomMaxZ - ServerWindowMaxZ) / 4f);
        AddWallQuad(vertices, batches,
            new Vector3(ServerRoomMaxX, 0f, ServerWindowMinZ), new Vector3(ServerRoomMaxX, 0f, ServerDoorMaxZ),
            0f, RoomHeight, serverWallTint, uStart: (ServerRoomMaxZ - ServerWindowMinZ) / 4f);
        AddWallQuad(vertices, batches,
            new Vector3(ServerRoomMaxX, 0f, ServerDoorMaxZ), new Vector3(ServerRoomMaxX, 0f, ServerDoorMinZ),
            ServerDoorHeight, RoomHeight, serverWallTint, uStart: (ServerRoomMaxZ - ServerDoorMaxZ) / 4f);
        AddWallQuad(vertices, batches,
            new Vector3(ServerRoomMaxX, 0f, ServerDoorMinZ), new Vector3(ServerRoomMaxX, 0f, ServerRoomMinZ),
            0f, RoomHeight, serverWallTint, uStart: (ServerRoomMaxZ - ServerDoorMinZ) / 4f);

        // Cool data-center ceiling
        var ceilingStart = vertices.Count / FloatsPerVertex;
        var serverCeilingTint = new Vector3(0.76f, 0.84f, 0.92f);
        for (var gz = 0; gz < gzCount; gz++)
        for (var gx = 0; gx < gxCount; gx++)
        {
            var x0 = ServerRoomMinX + gx * dx;
            var x1 = x0 + dx;
            var z0 = ServerRoomMinZ + gz * dz;
            var z1 = z0 + dz;
            AddShadedTexturedQuad(vertices,
                new Vector3(x0, RoomHeight, z0), new Vector2(x0 / 4f, z0 / 4f), serverCeilingTint * 0.90f,
                new Vector3(x1, RoomHeight, z0), new Vector2(x1 / 4f, z0 / 4f), serverCeilingTint * 0.90f,
                new Vector3(x1, RoomHeight, z1), new Vector2(x1 / 4f, z1 / 4f), serverCeilingTint * 0.90f,
                new Vector3(x0, RoomHeight, z1), new Vector2(x0 / 4f, z1 / 4f), serverCeilingTint * 0.90f);
        }
        AddBatch(batches, "ceiling", ceilingStart, vertices.Count / FloatsPerVertex);
    }

    private static void AddRightWallWithBossDoor(List<float> vertices, List<LaboratoryMeshBatch> batches)
    {
        var x = RoomHalfSize;
        var labRightTint = new Vector3(0.96f, 0.97f, 0.98f);

        // South of sidelight window (Z = 12 .. 8.05)
        AddWallQuad(vertices, batches,
            new Vector3(x, 0f, RoomHalfSize), new Vector3(x, 0f, BossWindowMaxZ),
            0f, RoomHeight, labRightTint, uStart: 0f);
        // Below and above sidelight window (Z = 8.05 .. 6.35)
        AddWallQuad(vertices, batches,
            new Vector3(x, 0f, BossWindowMaxZ), new Vector3(x, 0f, BossWindowMinZ),
            0f, BossWindowMinY, labRightTint, uStart: (RoomHalfSize - BossWindowMaxZ) / 4f);
        AddWallQuad(vertices, batches,
            new Vector3(x, 0f, BossWindowMaxZ), new Vector3(x, 0f, BossWindowMinZ),
            BossWindowMaxY, RoomHeight, labRightTint, uStart: (RoomHalfSize - BossWindowMaxZ) / 4f);
        // Pillar between sidelight window and doorway (Z = 6.35 .. 6.0)
        AddWallQuad(vertices, batches,
            new Vector3(x, 0f, BossWindowMinZ), new Vector3(x, 0f, BossDoorMaxZ),
            0f, RoomHeight, labRightTint, uStart: (RoomHalfSize - BossWindowMinZ) / 4f);
        // Header above Boss's Office doorway (Z = 6.0 .. 4.0)
        AddWallQuad(vertices, batches,
            new Vector3(x, 0f, BossDoorMaxZ), new Vector3(x, 0f, BossDoorMinZ),
            BossDoorHeight, RoomHeight, labRightTint, uStart: (RoomHalfSize - BossDoorMaxZ) / 4f);
        // North of doorway (Z = 4.0 .. -12)
        AddWallQuad(vertices, batches,
            new Vector3(x, 0f, BossDoorMinZ), new Vector3(x, 0f, -RoomHalfSize),
            0f, RoomHeight, labRightTint, uStart: (RoomHalfSize - BossDoorMinZ) / 4f);

        // Executive dark-walnut / brushed-bronze doorframe and open hinged door into the Boss's Office.
        var doorCenterX = RoomHalfSize + BossOfficeWallThickness * 0.5f;
        var frameColor = new Vector4(0.24f, 0.17f, 0.13f, 1f);
        var brassColor = new Vector4(0.76f, 0.64f, 0.36f, 1f);
        var doorPanelColor = new Vector4(0.34f, 0.22f, 0.15f, 1f);

        // Door jambs & header
        AddLitBox(vertices, batches, new Vector3(doorCenterX, BossDoorHeight * 0.5f, BossDoorMinZ - 0.06f), new Vector3(0.26f, BossDoorHeight, 0.14f), frameColor);
        AddLitBox(vertices, batches, new Vector3(doorCenterX, BossDoorHeight * 0.5f, BossDoorMaxZ + 0.06f), new Vector3(0.26f, BossDoorHeight, 0.14f), frameColor);
        AddLitBox(vertices, batches, new Vector3(doorCenterX, BossDoorHeight + 0.08f, (BossDoorMinZ + BossDoorMaxZ) * 0.5f), new Vector3(0.28f, 0.18f, (BossDoorMaxZ - BossDoorMinZ) + 0.26f), frameColor);
        // Sleek brass executive nameplate plaque centered above the doorway on the lab side
        AddLitBox(vertices, batches, new Vector3(RoomHalfSize - 0.04f, BossDoorHeight + 0.30f, (BossDoorMinZ + BossDoorMaxZ) * 0.5f), new Vector3(0.04f, 0.14f, 0.72f), frameColor);
        AddLitBox(vertices, batches, new Vector3(RoomHalfSize - 0.065f, BossDoorHeight + 0.30f, (BossDoorMinZ + BossDoorMaxZ) * 0.5f), new Vector3(0.02f, 0.08f, 0.58f), brassColor);

        // Open executive door panel swung cleanly into the Boss's Office (hinged at Z = BossDoorMinZ)
        AddLitBox(vertices, batches, new Vector3(BossOfficeMinX + 0.70f, (BossDoorHeight - 0.04f) * 0.5f, BossDoorMinZ + 0.07f), new Vector3(1.36f, BossDoorHeight - 0.04f, 0.09f), doorPanelColor);
        AddLitBox(vertices, batches, new Vector3(BossOfficeMinX + 1.24f, 1.06f, BossDoorMinZ + 0.14f), new Vector3(0.16f, 0.04f, 0.06f), brassColor);
        AddLitBox(vertices, batches, new Vector3(BossOfficeMinX + 1.24f, 1.06f, BossDoorMinZ), new Vector3(0.16f, 0.04f, 0.06f), brassColor);

        // Framed observation sidelight window beside the door with thin vertical mullion
        var winCenterZ = (BossWindowMinZ + BossWindowMaxZ) * 0.5f;
        var winWidth = BossWindowMaxZ - BossWindowMinZ;
        var winHeight = BossWindowMaxY - BossWindowMinY;
        AddLitBox(vertices, batches, new Vector3(doorCenterX, BossWindowMinY - 0.04f, winCenterZ), new Vector3(0.24f, 0.09f, winWidth + 0.12f), frameColor);
        AddLitBox(vertices, batches, new Vector3(doorCenterX, BossWindowMaxY + 0.04f, winCenterZ), new Vector3(0.24f, 0.09f, winWidth + 0.12f), frameColor);
        AddLitBox(vertices, batches, new Vector3(doorCenterX, (BossWindowMinY + BossWindowMaxY) * 0.5f, BossWindowMinZ - 0.03f), new Vector3(0.24f, winHeight, 0.08f), frameColor);
        AddLitBox(vertices, batches, new Vector3(doorCenterX, (BossWindowMinY + BossWindowMaxY) * 0.5f, BossWindowMaxZ + 0.03f), new Vector3(0.24f, winHeight, 0.08f), frameColor);
        AddLitBox(vertices, batches, new Vector3(doorCenterX, (BossWindowMinY + BossWindowMaxY) * 0.5f, winCenterZ), new Vector3(0.08f, winHeight, 0.05f), frameColor);
    }

    private static void AddBossOfficeRoom(List<float> vertices, List<LaboratoryMeshBatch> batches)
    {
        // Warm executive floor (subdivided 3x3 for soft wall ambient occlusion) + doorway threshold floor strip.
        var floorStart = vertices.Count / FloatsPerVertex;
        const int gxCount = 3;
        const int gzCount = 3;
        var dx = (BossOfficeMaxX - BossOfficeMinX) / gxCount;
        var dz = (BossOfficeMaxZ - BossOfficeMinZ) / gzCount;
        var officeFloorTint = new Vector3(0.95f, 0.80f, 0.66f);

        Vector3 OfficeFloorColor(float x, float z)
        {
            var wallDist = MathF.Min(
                MathF.Min(x - BossOfficeMinX, BossOfficeMaxX - x),
                MathF.Min(z - BossOfficeMinZ, BossOfficeMaxZ - z));
            var ao = Math.Clamp(0.74f + wallDist * 0.10f, 0.74f, 1.0f);
            return officeFloorTint * ao;
        }

        for (var gz = 0; gz < gzCount; gz++)
        for (var gx = 0; gx < gxCount; gx++)
        {
            var x0 = BossOfficeMinX + gx * dx;
            var x1 = x0 + dx;
            var z0 = BossOfficeMinZ + gz * dz;
            var z1 = z0 + dz;
            AddShadedTexturedQuad(vertices,
                new Vector3(x0, 0f, z0), new Vector2(x0 / 4f, z0 / 4f), OfficeFloorColor(x0, z0),
                new Vector3(x1, 0f, z0), new Vector2(x1 / 4f, z0 / 4f), OfficeFloorColor(x1, z0),
                new Vector3(x1, 0f, z1), new Vector2(x1 / 4f, z1 / 4f), OfficeFloorColor(x1, z1),
                new Vector3(x0, 0f, z1), new Vector2(x0 / 4f, z1 / 4f), OfficeFloorColor(x0, z1));
        }

        // Threshold strip connecting Lab (X = 12.0) to Boss's Office (X = 12.12) inside doorway
        AddShadedTexturedQuad(vertices,
            new Vector3(RoomHalfSize, 0f, BossDoorMinZ), new Vector2(RoomHalfSize / 4f, BossDoorMinZ / 4f), officeFloorTint * 0.86f,
            new Vector3(BossOfficeMinX, 0f, BossDoorMinZ), new Vector2(BossOfficeMinX / 4f, BossDoorMinZ / 4f), officeFloorTint * 0.86f,
            new Vector3(BossOfficeMinX, 0f, BossDoorMaxZ), new Vector2(BossOfficeMinX / 4f, BossDoorMaxZ / 4f), officeFloorTint * 0.86f,
            new Vector3(RoomHalfSize, 0f, BossDoorMaxZ), new Vector2(RoomHalfSize / 4f, BossDoorMaxZ / 4f), officeFloorTint * 0.86f);
        AddBatch(batches, "floor", floorStart, vertices.Count / FloatsPerVertex);

        // Rich executive carpet rug centered beneath the Boss's desk and chairs.
        AddLitBox(vertices, batches, new Vector3(16.35f, 0.008f, 4.55f), new Vector3(4.80f, 0.016f, 4.40f), new Vector4(0.36f, 0.28f, 0.20f, 1f));
        AddLitBox(vertices, batches, new Vector3(16.35f, 0.012f, 4.55f), new Vector3(4.46f, 0.014f, 4.06f), new Vector4(0.28f, 0.13f, 0.15f, 1f));

        // Warm executive interior walls around the Boss's Office.
        var officeWallTint = new Vector3(0.98f, 0.91f, 0.81f);
        var officeSideTint = new Vector3(0.92f, 0.85f, 0.76f);
        // Far east wall (X = BossOfficeMaxX)
        AddWallQuad(vertices, batches,
            new Vector3(BossOfficeMaxX, 0f, BossOfficeMaxZ),
            new Vector3(BossOfficeMaxX, 0f, BossOfficeMinZ),
            0f, RoomHeight, officeWallTint);
        // North wall (Z = BossOfficeMinZ)
        AddWallQuad(vertices, batches,
            new Vector3(BossOfficeMinX, 0f, BossOfficeMinZ),
            new Vector3(BossOfficeMaxX, 0f, BossOfficeMinZ),
            0f, RoomHeight, officeSideTint);
        // South wall (Z = BossOfficeMaxZ)
        AddWallQuad(vertices, batches,
            new Vector3(BossOfficeMaxX, 0f, BossOfficeMaxZ),
            new Vector3(BossOfficeMinX, 0f, BossOfficeMaxZ),
            0f, RoomHeight, officeSideTint);

        // West interior wall (X = BossOfficeMinX, facing into the office) with matching door & sidelight openings.
        AddWallQuad(vertices, batches,
            new Vector3(BossOfficeMinX, 0f, BossOfficeMinZ), new Vector3(BossOfficeMinX, 0f, BossDoorMinZ),
            0f, RoomHeight, officeWallTint, uStart: 0f);
        AddWallQuad(vertices, batches,
            new Vector3(BossOfficeMinX, 0f, BossDoorMinZ), new Vector3(BossOfficeMinX, 0f, BossDoorMaxZ),
            BossDoorHeight, RoomHeight, officeWallTint, uStart: (BossDoorMinZ - BossOfficeMinZ) / 4f);
        AddWallQuad(vertices, batches,
            new Vector3(BossOfficeMinX, 0f, BossDoorMaxZ), new Vector3(BossOfficeMinX, 0f, BossWindowMinZ),
            0f, RoomHeight, officeWallTint, uStart: (BossDoorMaxZ - BossOfficeMinZ) / 4f);
        AddWallQuad(vertices, batches,
            new Vector3(BossOfficeMinX, 0f, BossWindowMinZ), new Vector3(BossOfficeMinX, 0f, BossWindowMaxZ),
            0f, BossWindowMinY, officeWallTint, uStart: (BossWindowMinZ - BossOfficeMinZ) / 4f);
        AddWallQuad(vertices, batches,
            new Vector3(BossOfficeMinX, 0f, BossWindowMinZ), new Vector3(BossOfficeMinX, 0f, BossWindowMaxZ),
            BossWindowMaxY, RoomHeight, officeWallTint, uStart: (BossWindowMinZ - BossOfficeMinZ) / 4f);
        AddWallQuad(vertices, batches,
            new Vector3(BossOfficeMinX, 0f, BossWindowMaxZ), new Vector3(BossOfficeMinX, 0f, BossOfficeMaxZ),
            0f, RoomHeight, officeWallTint, uStart: (BossWindowMaxZ - BossOfficeMinZ) / 4f);

        // Warm executive ceiling
        var ceilingStart = vertices.Count / FloatsPerVertex;
        var officeCeilingTint = new Vector3(0.98f, 0.94f, 0.88f);
        for (var gz = 0; gz < gzCount; gz++)
        for (var gx = 0; gx < gxCount; gx++)
        {
            var x0 = BossOfficeMinX + gx * dx;
            var x1 = x0 + dx;
            var z0 = BossOfficeMinZ + gz * dz;
            var z1 = z0 + dz;
            AddShadedTexturedQuad(vertices,
                new Vector3(x0, RoomHeight, z0), new Vector2(x0 / 4f, z0 / 4f), officeCeilingTint * 0.92f,
                new Vector3(x1, RoomHeight, z0), new Vector2(x1 / 4f, z0 / 4f), officeCeilingTint * 0.92f,
                new Vector3(x1, RoomHeight, z1), new Vector2(x1 / 4f, z1 / 4f), officeCeilingTint * 0.92f,
                new Vector3(x0, RoomHeight, z1), new Vector2(x0 / 4f, z1 / 4f), officeCeilingTint * 0.92f);
        }
        AddBatch(batches, "ceiling", ceilingStart, vertices.Count / FloatsPerVertex);
    }

    private static Vector3 FloorVertexColor(float x, float z)
    {
        var wallDist = MathF.Min(RoomHalfSize - MathF.Abs(x), RoomHalfSize - MathF.Abs(z));
        var edgeAo = Math.Clamp(0.70f + wallDist * 0.085f, 0.70f, 1.0f);
        var centerBoost = 1.0f - Math.Clamp((x * x + z * z) / (RoomHalfSize * RoomHalfSize * 2.2f), 0f, 0.14f);
        var shade = edgeAo * centerBoost;
        return new Vector3(shade, shade * 1.01f, shade * 1.02f);
    }

    private static Vector3 CeilingVertexColor(float x, float z)
    {
        var wallDist = MathF.Min(RoomHalfSize - MathF.Abs(x), RoomHalfSize - MathF.Abs(z));
        var edgeAo = Math.Clamp(0.84f + wallDist * 0.05f, 0.84f, 1.0f);
        return new Vector3(edgeAo, edgeAo, edgeAo);
    }

    private static void AddWallQuad(
        List<float> vertices,
        List<LaboratoryMeshBatch> batches,
        Vector3 bottomLeft,
        Vector3 bottomRight,
        float y0,
        float y1,
        Vector3 wallTint,
        float uStart = 0f)
    {
        var start = vertices.Count / FloatsPerVertex;
        var span = Vector3.Distance(bottomLeft, bottomRight);
        var u0 = uStart;
        var u1 = uStart + span / 4f;
        var v0 = y0 / RoomHeight;
        var v1 = y1 / RoomHeight;

        var a = new Vector3(bottomLeft.X, y0, bottomLeft.Z);
        var b = new Vector3(bottomRight.X, y0, bottomRight.Z);
        var c = new Vector3(bottomRight.X, y1, bottomRight.Z);
        var d = new Vector3(bottomLeft.X, y1, bottomLeft.Z);

        var bottomShade = y0 <= 0.01f ? 0.78f : 0.94f;
        var topShade = y1 >= RoomHeight - 0.01f ? 0.84f : 0.96f;
        var cBottom = wallTint * bottomShade;
        var cTop = wallTint * topShade;

        AddShadedTexturedQuad(vertices,
            a, new Vector2(u0, v0), cBottom,
            b, new Vector2(u1, v0), cBottom,
            c, new Vector2(u1, v1), cTop,
            d, new Vector2(u0, v1), cTop);
        AddBatch(batches, "wall", start, vertices.Count / FloatsPerVertex);
    }

    private static void AddShadedTexturedQuad(
        List<float> vertices,
        Vector3 a, Vector2 uvA, Vector3 colA,
        Vector3 b, Vector2 uvB, Vector3 colB,
        Vector3 c, Vector2 uvC, Vector3 colC,
        Vector3 d, Vector2 uvD, Vector3 colD)
    {
        AddVertex(vertices, a, uvA, colA);
        AddVertex(vertices, b, uvB, colB);
        AddVertex(vertices, c, uvC, colC);
        AddVertex(vertices, a, uvA, colA);
        AddVertex(vertices, c, uvC, colC);
        AddVertex(vertices, d, uvD, colD);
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
        var frontTint = new Vector3(0.86f, 0.88f, 0.90f);

        AddWallQuad(vertices, batches,
            new Vector3(-RoomHalfSize, 0f, z), new Vector3(-doorHalfWidth, 0f, z),
            0f, doorHeight, frontTint, uStart: 0f);
        AddWallQuad(vertices, batches,
            new Vector3(doorHalfWidth, 0f, z), new Vector3(RoomHalfSize, 0f, z),
            0f, doorHeight, frontTint, uStart: (RoomHalfSize + doorHalfWidth) / 4f);
        AddWallQuad(vertices, batches,
            new Vector3(-RoomHalfSize, 0f, z), new Vector3(RoomHalfSize, 0f, z),
            doorHeight, RoomHeight, frontTint, uStart: 0f);

        // Industrial steel doorway frame and heavy open double doors with directional shading.
        var frame = new Vector4(0.24f, 0.27f, 0.28f, 1f);
        AddLitBox(vertices, batches, new Vector3(-doorHalfWidth, doorHeight / 2f, z - 0.12f), new Vector3(0.22f, doorHeight, 0.26f), frame);
        AddLitBox(vertices, batches, new Vector3(doorHalfWidth, doorHeight / 2f, z - 0.12f), new Vector3(0.22f, doorHeight, 0.26f), frame);
        AddLitBox(vertices, batches, new Vector3(0f, doorHeight + 0.08f, z - 0.12f), new Vector3(doorHalfWidth * 2f + 0.28f, 0.22f, 0.28f), frame);

        var door = new Vector4(0.22f, 0.24f, 0.26f, 1f);
        var handle = new Vector4(0.68f, 0.72f, 0.75f, 1f);
        foreach (var side in new[] { -1f, 1f })
        {
            AddLitBox(vertices, batches, new Vector3(side * (doorHalfWidth - 0.12f), doorHeight / 2f, z - 0.76f), new Vector3(0.11f, doorHeight - 0.06f, 1.38f), door);
            AddLitBox(vertices, batches, new Vector3(side * (doorHalfWidth - 0.20f), 1.15f, z - 0.24f), new Vector3(0.05f, 0.26f, 0.06f), handle);
        }
    }

    public static byte[] CreateTexture(string name, int size, out int width, out int height)
    {
        width = size;
        height = size;
        var pixels = new byte[size * size * 4];
        if (name == "floor")
            GenerateFloorTexture(pixels, size);
        else if (name == "ceiling")
            GenerateCeilingTexture(pixels, size);
        else
            GenerateWallTexture(pixels, size);
        return pixels;
    }

    private static void GenerateFloorTexture(byte[] pixels, int size)
    {
        const int tiles = 4;
        var tileSize = size / (float)tiles;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var u = x / (float)size;
            var v = y / (float)size;
            var tileX = (int)(x / tileSize);
            var tileY = (int)(y / tileSize);
            var localX = x - tileX * tileSize;
            var localY = y - tileY * tileSize;
            var edgeDist = MathF.Min(MathF.Min(localX, tileSize - 1f - localX), MathF.Min(localY, tileSize - 1f - localY));

            var broad = ValueNoise(u * 3f, v * 3f, 17, 3);
            var medium = ValueNoise(u * 11f, v * 11f, 41, 11);
            var fine = ValueNoise(u * 37f, v * 37f, 83, 37);
            var micro = ValueNoise(u * 97f, v * 97f, 131, 97);

            var tileTone = 0.91f + 0.16f * HashNoise(tileX, tileY, 211, tiles);
            var scuff = Math.Clamp((0.46f - broad) * 0.55f + (0.45f - medium) * 0.25f, 0f, 0.28f);
            var aggregate = (fine - 0.5f) * 0.10f + (micro - 0.5f) * 0.08f;

            var shade = tileTone * (0.90f + (broad - 0.5f) * 0.16f + aggregate - scuff);
            if (edgeDist < 2.2f)
                shade *= 0.36f;
            else if (edgeDist < 4.0f)
                shade *= (localX < 4.0f || localY < 4.0f) ? 1.07f : 0.86f;

            var r = (106f + (broad - 0.5f) * 14f) * shade;
            var g = (110f + (medium - 0.5f) * 10f) * shade;
            var b = (108f - scuff * 24f) * shade;

            WritePixel(pixels, (y * size + x) * 4, r, g, b);
        }
    }

    private static void GenerateWallTexture(byte[] pixels, int size)
    {
        const int panels = 4;
        var panelWidth = size / (float)panels;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var u = x / (float)size;
            var v = y / (float)size;
            var panelX = (int)(x / panelWidth);
            var localX = x - panelX * panelWidth;
            var panelEdge = MathF.Min(localX, panelWidth - 1f - localX);

            var broad = ValueNoise(u * 4f, v * 4f, 29, 4);
            var medium = ValueNoise(u * 14f, v * 14f, 67, 14);
            var fine = ValueNoise(u * 48f, v * 48f, 109, 48);
            var streak = ValueNoise(u * 24f, v * 4f, 173, 24);
            var panelTone = 0.94f + 0.10f * HashNoise(panelX, 0, 307, panels);

            Vector3 baseColor;
            if (v < 0.055f)
            {
                baseColor = new Vector3(44f, 48f, 50f) * (0.90f + 0.15f * fine);
            }
            else if (v < 0.295f)
            {
                var grime = Math.Clamp((0.14f - v) * 1.4f, 0f, 0.20f);
                baseColor = new Vector3(76f, 84f, 86f) * panelTone * (0.94f - grime + (medium - 0.5f) * 0.12f + (fine - 0.5f) * 0.07f);
            }
            else if (v < 0.328f)
            {
                var centerDist = MathF.Abs(v - 0.311f);
                baseColor = centerDist < 0.008f
                    ? new Vector3(62f, 118f, 124f) * (0.86f + 0.20f * medium)
                    : new Vector3(52f, 57f, 60f);
            }
            else if (v > 0.955f)
            {
                baseColor = new Vector3(62f, 66f, 68f) * (0.88f + 0.12f * fine);
            }
            else
            {
                var waterStain = Math.Clamp((0.52f - streak) * 0.45f * Math.Clamp((v - 0.55f) * 2.2f, 0f, 1f), 0f, 0.24f);
                var shade = panelTone * (0.94f + (broad - 0.5f) * 0.14f + (medium - 0.5f) * 0.09f + (fine - 0.5f) * 0.07f - waterStain);
                baseColor = new Vector3(132f, 136f, 130f) * shade;

                var hSeam = MathF.Abs(v - 0.65f) * size;
                if (hSeam < 1.8f)
                    baseColor *= 0.48f;
                else if (hSeam < 3.4f)
                    baseColor *= v > 0.65f ? 1.06f : 0.88f;
            }

            if (v >= 0.055f && v <= 0.955f)
            {
                if (panelEdge < 2.0f)
                    baseColor *= 0.46f;
                else if (panelEdge < 3.8f)
                    baseColor *= localX < 4.0f ? 1.05f : 0.88f;

                if (panelEdge > 6.5f && panelEdge < 11.5f)
                {
                    var rivetY1 = MathF.Abs(v - 0.365f) * size;
                    var rivetY2 = MathF.Abs(v - 0.915f) * size;
                    var rivetDist = MathF.Min(rivetY1, rivetY2);
                    var dx = panelEdge - 9.0f;
                    if (dx * dx + rivetDist * rivetDist < 4.5f)
                        baseColor *= 0.55f;
                }
            }

            WritePixel(pixels, (y * size + x) * 4, baseColor.X, baseColor.Y, baseColor.Z);
        }
    }

    private static void GenerateCeilingTexture(byte[] pixels, int size)
    {
        const int tiles = 4;
        var tileSize = size / (float)tiles;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var u = x / (float)size;
            var v = y / (float)size;
            var tileX = (int)(x / tileSize);
            var tileY = (int)(y / tileSize);
            var localX = x - tileX * tileSize;
            var localY = y - tileY * tileSize;
            var edgeDist = MathF.Min(MathF.Min(localX, tileSize - 1f - localX), MathF.Min(localY, tileSize - 1f - localY));

            var isLightTile = (tileX == 1 && tileY == 1) || (tileX == 3 && tileY == 3);
            Vector3 color;
            if (edgeDist < 3.2f)
            {
                color = new Vector3(72f, 77f, 80f);
            }
            else if (isLightTile)
            {
                if (edgeDist < 8.5f)
                {
                    color = new Vector3(96f, 104f, 108f);
                }
                else
                {
                    var louver = ((int)(localX / 10f) % 2 == 0) ? 0.96f : 1.0f;
                    var centerGlow = 1.0f - 0.10f * MathF.Abs((localY / tileSize) - 0.5f);
                    color = new Vector3(212f, 234f, 240f) * louver * centerGlow;
                }
            }
            else
            {
                var stain = ValueNoise(u * 5f, v * 5f, 53, 5);
                var grain = ValueNoise(u * 64f, v * 64f, 139, 64);
                var pin = HashNoise(x / 3, y / 3, 277, size / 3) < 0.08f ? 0.72f : 1.0f;
                var tileTone = 0.92f + 0.10f * HashNoise(tileX, tileY, 193, tiles);
                var shade = tileTone * pin * (0.86f + (stain - 0.5f) * 0.18f + (grain - 0.5f) * 0.08f);
                color = new Vector3(118f, 121f, 115f) * shade;
            }

            WritePixel(pixels, (y * size + x) * 4, color.X, color.Y, color.Z);
        }
    }

    private static void WritePixel(byte[] pixels, int offset, float r, float g, float b)
    {
        pixels[offset] = (byte)Math.Clamp(r, 0f, 255f);
        pixels[offset + 1] = (byte)Math.Clamp(g, 0f, 255f);
        pixels[offset + 2] = (byte)Math.Clamp(b, 0f, 255f);
        pixels[offset + 3] = 255;
    }

    private static void AddLitBox(List<float> vertices, List<LaboratoryMeshBatch> batches, Vector3 center, Vector3 size, Vector4 colorFactor)
    {
        var half = size * 0.5f;
        var p000 = center + new Vector3(-half.X, -half.Y, -half.Z);
        var p001 = center + new Vector3(-half.X, -half.Y, half.Z);
        var p010 = center + new Vector3(-half.X, half.Y, -half.Z);
        var p011 = center + new Vector3(-half.X, half.Y, half.Z);
        var p100 = center + new Vector3(half.X, -half.Y, -half.Z);
        var p101 = center + new Vector3(half.X, -half.Y, half.Z);
        var p110 = center + new Vector3(half.X, half.Y, -half.Z);
        var p111 = center + new Vector3(half.X, half.Y, half.Z);
        AddQuad(vertices, batches, p000, p100, p110, p010, LaboratoryCharacterModel.GetLitColor(-Vector3.UnitZ, colorFactor));
        AddQuad(vertices, batches, p101, p001, p011, p111, LaboratoryCharacterModel.GetLitColor(Vector3.UnitZ, colorFactor));
        AddQuad(vertices, batches, p001, p000, p010, p011, LaboratoryCharacterModel.GetLitColor(-Vector3.UnitX, colorFactor));
        AddQuad(vertices, batches, p100, p101, p111, p110, LaboratoryCharacterModel.GetLitColor(Vector3.UnitX, colorFactor));
        AddQuad(vertices, batches, p010, p110, p111, p011, LaboratoryCharacterModel.GetLitColor(Vector3.UnitY, colorFactor));
        AddQuad(vertices, batches, p001, p101, p100, p000, LaboratoryCharacterModel.GetLitColor(-Vector3.UnitY, colorFactor));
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
