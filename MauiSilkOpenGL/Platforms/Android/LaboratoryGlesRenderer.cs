#if ANDROID
using System.Diagnostics;
using System.Numerics;
using Android.Opengl;
using Java.Nio;
using KhronosEglConfig = Javax.Microedition.Khronos.Egl.EGLConfig;
using KhronosGL10 = Javax.Microedition.Khronos.Opengles.IGL10;

namespace MauiSilkOpenGL.Platforms.Android;

internal sealed class LaboratoryGlesRenderer : Java.Lang.Object, GLSurfaceView.IRenderer
{
    private const int CullFaceCapability = 0x0B44;
    private const int TextureMaxAnisotropyExt = 0x84FE;
    private const int MaxTextureMaxAnisotropyExt = 0x84FF;

    private readonly LaboratoryModel _laboratory;
    private readonly GraphicsQualitySettings _quality;
    private float _anisotropy = 1f;
    private readonly Action<float, string>? _onLoadingProgress;
    private readonly Action? _onSceneReady;
    private readonly object _sceneLock = new();
    private readonly float[] _projection = new float[16];
    private float _viewportAspect = 1f;
    private readonly float[] _view = new float[16];
    private readonly float[] _viewProjection = new float[16];
    private readonly float[] _modelMatrixFloats = new float[16];
    private readonly float[] _boneMatrixFloats = new float[LaboratoryCharacterModel.MaxSkinBones * 16];
    private readonly float[] _identityBoneFloats = CreateIdentityMatrixFloats();

    private LaboratorySceneData? _sceneData;
    private bool _sceneUploaded;
    private bool _readyNotified;
    private bool _hidePlayerCharacter;
    private FloatBuffer? _roomVertices;
    private LaboratoryMeshBatch[] _roomBatches = [];
    private LaboratoryPropInstance[] _props = [];
    private LaboratoryCharacterInstance[] _characters = [];
    private LaboratoryCharacterTexture[] _assetTextures = [];
    private LaboratoryCharacterTexture[]? _roomTextures;
    private LaboratorySkinnedModel? _officeDoorNorthLeaf;
    private LaboratorySkinnedModel? _officeDoorSouthLeaf;
    private LaboratorySkinnedModel? _officeKeypadLedLocked;
    private LaboratorySkinnedModel? _officeKeypadLedUnlocked;
    private bool _thirdPersonCamera;
    private readonly LaboratoryCharacterAnimator _animator = new();
    private readonly Stopwatch _animationClock = Stopwatch.StartNew();
    private Matrix4x4[][] _frameCharacterBones = [];
    private Matrix4x4[] _frameCharacterWorlds = [];
    private Matrix4x4?[] _frameWeaponWorlds = [];

    private readonly Dictionary<string, int> _textures = new(StringComparer.Ordinal);
    private readonly Dictionary<LaboratorySkinnedModel, GpuSkinnedModel> _gpuModels = new(ReferenceEqualityComparer.Instance);

    private int _roomProgram;
    private int _roomPositionLocation;
    private int _roomTexCoordLocation;
    private int _roomColorLocation;
    private int _roomViewProjectionLocation;
    private int _roomTextureLocation;
    private int _roomUseTextureLocation;
    private int _roomTransparentLocation;

    private int _skinProgram;
    private int _skinPositionLocation;
    private int _skinNormalLocation;
    private int _skinTexCoordLocation;
    private int _skinJointsLocation;
    private int _skinWeightsLocation;
    private int _skinViewProjectionLocation;
    private int _skinModelLocation;
    private int _skinBonesLocation;
    private int _skinColorFactorLocation;
    private int _skinAlphaFactorLocation;
    private int _skinEmissiveFactorLocation;
    private int _skinRoughnessLocation;
    private int _skinMetallicLocation;
    private int _skinNormalScaleLocation;
    private int _skinOcclusionStrengthLocation;
    private int _skinSurfaceKindLocation;
    private int _skinCameraPosLocation;
    private int _skinShaderQualityLocation;
    private int _skinTextureLocation;
    private int _skinNormalTextureLocation;
    private int _skinMetallicRoughnessTextureLocation;
    private int _skinOcclusionTextureLocation;
    private int _skinUseTextureLocation;
    private int _skinUseNormalMapLocation;
    private int _skinUseMetallicRoughnessMapLocation;
    private int _skinUseOcclusionMapLocation;
    private int _skinAlphaModeLocation;

    public LaboratoryGlesRenderer(
        LaboratoryModel laboratory,
        Action<float, string>? onLoadingProgress = null,
        Action? onSceneReady = null,
        GraphicsQuality? graphicsQuality = null)
    {
        _laboratory = laboratory;
        _quality = GraphicsQualitySettings.For(graphicsQuality ?? GraphicsQualitySettings.DefaultQuality);
        _onLoadingProgress = onLoadingProgress;
        _onSceneReady = onSceneReady;
    }

    public void SetScene(LaboratorySceneData scene)
    {
        lock (_sceneLock)
        {
            _sceneData = scene;
            _sceneUploaded = false;
        }
    }

    public void OnSurfaceCreated(KhronosGL10? gl, KhronosEglConfig? config)
    {
        GLES20.GlEnable(GLES20.GlDepthTest);
        GLES20.GlDisable(CullFaceCapability);
        GLES20.GlClearColor(0.018f, 0.028f, 0.045f, 1f);
        _anisotropy = MathF.Min(_quality.MaxAnisotropy, QueryMaxAnisotropy());

        _roomProgram = CreateProgram(@"
attribute vec3 aPosition;
attribute vec2 aTexCoord;
attribute vec3 aColor;
uniform mat4 uViewProjection;
varying vec2 vTexCoord;
varying vec3 vColor;
void main() {
    gl_Position = uViewProjection * vec4(aPosition, 1.0);
    vTexCoord = aTexCoord;
    vColor = aColor;
}", FragmentShaderSource, "Laboratory OpenGL ES");

        _roomPositionLocation = GLES20.GlGetAttribLocation(_roomProgram, "aPosition");
        _roomTexCoordLocation = GLES20.GlGetAttribLocation(_roomProgram, "aTexCoord");
        _roomColorLocation = GLES20.GlGetAttribLocation(_roomProgram, "aColor");
        _roomViewProjectionLocation = GLES20.GlGetUniformLocation(_roomProgram, "uViewProjection");
        _roomTextureLocation = GLES20.GlGetUniformLocation(_roomProgram, "uTexture");
        _roomUseTextureLocation = GLES20.GlGetUniformLocation(_roomProgram, "uUseTexture");
        _roomTransparentLocation = GLES20.GlGetUniformLocation(_roomProgram, "uTransparent");

        _skinProgram = CreateProgram(@"
attribute vec3 aPosition;
attribute vec3 aNormal;
attribute vec2 aTexCoord;
attribute vec4 aJoints;
attribute vec4 aWeights;
uniform mat4 uViewProjection;
uniform mat4 uModel;
uniform mat4 uBones[28];
varying vec2 vTexCoord;
varying vec3 vWorldPos;
varying vec3 vWorldNormal;
void main() {
    mat4 skin = aWeights.x * uBones[int(aJoints.x + 0.5)]
              + aWeights.y * uBones[int(aJoints.y + 0.5)]
              + aWeights.z * uBones[int(aJoints.z + 0.5)]
              + aWeights.w * uBones[int(aJoints.w + 0.5)];
    vec4 worldPos = uModel * (skin * vec4(aPosition, 1.0));
    vWorldPos = worldPos.xyz;
    vWorldNormal = normalize((uModel * (skin * vec4(aNormal, 0.0))).xyz);
    vTexCoord = aTexCoord;
    gl_Position = uViewProjection * worldPos;
}", SkinnedFragmentShaderSource, "Laboratory OpenGL ES skinned");

        _skinPositionLocation = GLES20.GlGetAttribLocation(_skinProgram, "aPosition");
        _skinNormalLocation = GLES20.GlGetAttribLocation(_skinProgram, "aNormal");
        _skinTexCoordLocation = GLES20.GlGetAttribLocation(_skinProgram, "aTexCoord");
        _skinJointsLocation = GLES20.GlGetAttribLocation(_skinProgram, "aJoints");
        _skinWeightsLocation = GLES20.GlGetAttribLocation(_skinProgram, "aWeights");
        _skinViewProjectionLocation = GLES20.GlGetUniformLocation(_skinProgram, "uViewProjection");
        _skinModelLocation = GLES20.GlGetUniformLocation(_skinProgram, "uModel");
        _skinBonesLocation = GLES20.GlGetUniformLocation(_skinProgram, "uBones");
        if (_skinBonesLocation < 0)
            _skinBonesLocation = GLES20.GlGetUniformLocation(_skinProgram, "uBones[0]");
        _skinColorFactorLocation = GLES20.GlGetUniformLocation(_skinProgram, "uColorFactor");
        _skinAlphaFactorLocation = GLES20.GlGetUniformLocation(_skinProgram, "uAlphaFactor");
        _skinEmissiveFactorLocation = GLES20.GlGetUniformLocation(_skinProgram, "uEmissiveFactor");
        _skinRoughnessLocation = GLES20.GlGetUniformLocation(_skinProgram, "uRoughness");
        _skinMetallicLocation = GLES20.GlGetUniformLocation(_skinProgram, "uMetallic");
        _skinNormalScaleLocation = GLES20.GlGetUniformLocation(_skinProgram, "uNormalScale");
        _skinOcclusionStrengthLocation = GLES20.GlGetUniformLocation(_skinProgram, "uOcclusionStrength");
        _skinSurfaceKindLocation = GLES20.GlGetUniformLocation(_skinProgram, "uSurfaceKind");
        _skinCameraPosLocation = GLES20.GlGetUniformLocation(_skinProgram, "uCameraPos");
        _skinShaderQualityLocation = GLES20.GlGetUniformLocation(_skinProgram, "uShaderQuality");
        _skinTextureLocation = GLES20.GlGetUniformLocation(_skinProgram, "uTexture");
        _skinNormalTextureLocation = GLES20.GlGetUniformLocation(_skinProgram, "uNormalTexture");
        _skinMetallicRoughnessTextureLocation = GLES20.GlGetUniformLocation(_skinProgram, "uMetallicRoughnessTexture");
        _skinOcclusionTextureLocation = GLES20.GlGetUniformLocation(_skinProgram, "uOcclusionTexture");
        _skinUseTextureLocation = GLES20.GlGetUniformLocation(_skinProgram, "uUseTexture");
        _skinUseNormalMapLocation = GLES20.GlGetUniformLocation(_skinProgram, "uUseNormalMap");
        _skinUseMetallicRoughnessMapLocation = GLES20.GlGetUniformLocation(_skinProgram, "uUseMetallicRoughnessMap");
        _skinUseOcclusionMapLocation = GLES20.GlGetUniformLocation(_skinProgram, "uUseOcclusionMap");
        _skinAlphaModeLocation = GLES20.GlGetUniformLocation(_skinProgram, "uAlphaMode");

        _gpuModels.Clear();
        _textures.Clear();
        lock (_sceneLock)
            _sceneUploaded = false;
    }

    private bool EnsureSceneUploaded()
    {
        if (_sceneUploaded)
            return true;

        LaboratorySceneData? scene;
        lock (_sceneLock)
            scene = _sceneData;

        if (scene == null)
            return false;

        _onLoadingProgress?.Invoke(0.91f, "Uploading meshes to GPU...");
        _roomBatches = scene.RoomBatches;
        _props = scene.Props;
        _characters = scene.Characters;
        _assetTextures = scene.AssetTextures;
        _roomTextures = scene.RoomTextures;
        _officeDoorNorthLeaf = scene.OfficeDoorNorthLeaf;
        _officeDoorSouthLeaf = scene.OfficeDoorSouthLeaf;
        _officeKeypadLedLocked = scene.OfficeKeypadLedLocked;
        _officeKeypadLedUnlocked = scene.OfficeKeypadLedUnlocked;
        _thirdPersonCamera = scene.HasPlayerCharacter;

        _frameCharacterBones = new Matrix4x4[_characters.Length][];
        for (var i = 0; i < _characters.Length; i++)
            _frameCharacterBones[i] = new Matrix4x4[LaboratoryCharacterModel.MaxSkinBones];
        _frameCharacterWorlds = new Matrix4x4[_characters.Length];
        _frameWeaponWorlds = new Matrix4x4?[_characters.Length];

        var buffer = ByteBuffer.AllocateDirect(scene.RoomVertices.Length * sizeof(float));
        buffer.Order(ByteOrder.NativeOrder()!);
        _roomVertices = buffer.AsFloatBuffer();
        _roomVertices.Put(scene.RoomVertices);
        _roomVertices.Position(0);

        _gpuModels.Clear();
        foreach (var prop in _props)
            UploadSkinnedModel(prop.Model);
        foreach (var character in _characters)
        {
            UploadSkinnedModel(character.CharacterModel);
            if (character.WeaponModel != null)
                UploadSkinnedModel(character.WeaponModel);
        }

        if (_officeDoorNorthLeaf != null) UploadSkinnedModel(_officeDoorNorthLeaf);
        if (_officeDoorSouthLeaf != null) UploadSkinnedModel(_officeDoorSouthLeaf);
        if (_officeKeypadLedLocked != null) UploadSkinnedModel(_officeKeypadLedLocked);
        if (_officeKeypadLedUnlocked != null) UploadSkinnedModel(_officeKeypadLedUnlocked);

        _onLoadingProgress?.Invoke(0.96f, "Uploading textures to GPU...");
        LoadTextures();
        _sceneUploaded = true;
        _onLoadingProgress?.Invoke(1.0f, "Ready");
        if (!_readyNotified)
        {
            _readyNotified = true;
            _onSceneReady?.Invoke();
        }
        return true;
    }

    public void OnSurfaceChanged(KhronosGL10? gl, int width, int height)
    {
        GLES20.GlViewport(0, 0, width, height);
        _viewportAspect = (float)width / Math.Max(height, 1);
        global::Android.Opengl.Matrix.PerspectiveM(_projection, 0, 45f, _viewportAspect, 0.1f, 100f);
    }

    public void OnDrawFrame(KhronosGL10? gl)
    {
        GLES20.GlDisable(CullFaceCapability);
        GLES20.GlClear(GLES20.GlColorBufferBit | GLES20.GlDepthBufferBit);
        if (!EnsureSceneUploaded())
            return;

        var snapshot = _laboratory.CreateSnapshot();
        _hidePlayerCharacter = LaboratoryScene.ShouldHidePlayerCharacter(snapshot);
        var fovDegrees = LaboratoryScene.ComputeFieldOfViewDegrees(snapshot);
        global::Android.Opengl.Matrix.PerspectiveM(_projection, 0, fovDegrees, _viewportAspect, 0.1f, 100f);
        LaboratoryScene.ComputeCamera(snapshot, _thirdPersonCamera, out var camera, out var target);
        global::Android.Opengl.Matrix.SetLookAtM(_view, 0,
            camera.X, camera.Y, camera.Z,
            target.X, target.Y, target.Z,
            0, 1, 0);
        global::Android.Opengl.Matrix.MultiplyMM(_viewProjection, 0, _projection, 0, _view, 0);

        var elapsedSeconds = (float)_animationClock.Elapsed.TotalSeconds;
        for (var i = 0; i < _characters.Length; i++)
        {
            _animator.Evaluate(
                _characters[i],
                elapsedSeconds,
                snapshot,
                _frameCharacterBones[i],
                out _frameCharacterWorlds[i],
                out _frameWeaponWorlds[i]);
        }

        GLES20.GlActiveTexture(GLES20.GlTexture0);

        // 1. Static room pass (unbind VBO/IBO before client-side FloatBuffer pointers)
        GLES20.GlBindBuffer(GLES20.GlArrayBuffer, 0);
        GLES20.GlBindBuffer(GLES20.GlElementArrayBuffer, 0);
        if (_roomVertices != null)
        {
            GLES20.GlUseProgram(_roomProgram);
            GLES20.GlUniformMatrix4fv(_roomViewProjectionLocation, 1, false, _viewProjection, 0);
            GLES20.GlUniform1i(_roomTextureLocation, 0);

            const int roomStride = 8 * sizeof(float);
            _roomVertices.Position(0);
            GLES20.GlEnableVertexAttribArray(_roomPositionLocation);
            GLES20.GlVertexAttribPointer(_roomPositionLocation, 3, GLES20.GlFloat, false, roomStride, _roomVertices);
            _roomVertices.Position(3);
            GLES20.GlEnableVertexAttribArray(_roomTexCoordLocation);
            GLES20.GlVertexAttribPointer(_roomTexCoordLocation, 2, GLES20.GlFloat, false, roomStride, _roomVertices);
            _roomVertices.Position(5);
            GLES20.GlEnableVertexAttribArray(_roomColorLocation);
            GLES20.GlVertexAttribPointer(_roomColorLocation, 3, GLES20.GlFloat, false, roomStride, _roomVertices);

            for (var i = 0; i < _roomBatches.Length; i++)
            {
                if (!_roomBatches[i].Transparent)
                    DrawRoomBatch(_roomBatches[i]);
            }

            GLES20.GlDisableVertexAttribArray(_roomPositionLocation);
            GLES20.GlDisableVertexAttribArray(_roomTexCoordLocation);
            GLES20.GlDisableVertexAttribArray(_roomColorLocation);
        }

        // 2. GLB lab props, animated office doors, animated characters, and live-attached weapons pass (GPU VBO + IBO)
        if (_props.Length > 0 || _characters.Length > 0 || _officeDoorNorthLeaf != null)
        {
            GLES20.GlUseProgram(_skinProgram);
            GLES20.GlUniformMatrix4fv(_skinViewProjectionLocation, 1, false, _viewProjection, 0);
            GLES20.GlUniform1i(_skinTextureLocation, 0);
            GLES20.GlUniform1i(_skinNormalTextureLocation, 1);
            GLES20.GlUniform1i(_skinMetallicRoughnessTextureLocation, 2);
            GLES20.GlUniform1i(_skinOcclusionTextureLocation, 3);
            GLES20.GlUniform3f(_skinCameraPosLocation, camera.X, camera.Y, camera.Z);
            GLES20.GlUniform1i(_skinShaderQualityLocation, _quality.ShaderQuality);

            GLES20.GlEnableVertexAttribArray(_skinPositionLocation);
            GLES20.GlEnableVertexAttribArray(_skinNormalLocation);
            GLES20.GlEnableVertexAttribArray(_skinTexCoordLocation);
            GLES20.GlEnableVertexAttribArray(_skinJointsLocation);
            GLES20.GlEnableVertexAttribArray(_skinWeightsLocation);

            DrawPropsPass(transparent: false);
            DrawOfficeDoorPass(snapshot);
            DrawSkinnedPass(transparent: false);

            GLES20.GlEnable(GLES20.GlBlend);
            GLES20.GlBlendFunc(GLES20.GlSrcAlpha, GLES20.GlOneMinusSrcAlpha);
            GLES20.GlDepthMask(false);
            DrawPropsPass(transparent: true);
            DrawSkinnedPass(transparent: true);
            GLES20.GlDepthMask(true);
            GLES20.GlDisable(GLES20.GlBlend);

            GLES20.GlDisableVertexAttribArray(_skinPositionLocation);
            GLES20.GlDisableVertexAttribArray(_skinNormalLocation);
            GLES20.GlDisableVertexAttribArray(_skinTexCoordLocation);
            GLES20.GlDisableVertexAttribArray(_skinJointsLocation);
            GLES20.GlDisableVertexAttribArray(_skinWeightsLocation);
            GLES20.GlBindBuffer(GLES20.GlArrayBuffer, 0);
            GLES20.GlBindBuffer(GLES20.GlElementArrayBuffer, 0);
        }

        GLES20.GlBindTexture(GLES20.GlTexture2d, 0);
    }

    private void DrawPropsPass(bool transparent)
    {
        if (_props.Length == 0)
            return;

        GLES20.GlUniformMatrix4fv(_skinBonesLocation, 1, false, _identityBoneFloats, 0);
        for (var i = 0; i < _props.Length; i++)
        {
            var prop = _props[i];
            var gpuModel = _gpuModels[prop.Model];
            if (transparent && !gpuModel.HasTransparentBatches)
                continue;

            CopyMatrix(prop.WorldTransform, _modelMatrixFloats, 0);
            GLES20.GlUniformMatrix4fv(_skinModelLocation, 1, false, _modelMatrixFloats, 0);
            DrawGpuSkinnedModel(gpuModel, transparent);
        }
    }

    private void DrawOfficeDoorPass(LaboratorySnapshot snapshot)
    {
        if (_officeDoorNorthLeaf == null && _officeDoorSouthLeaf == null && _officeKeypadLedLocked == null)
            return;

        GLES20.GlUniformMatrix4fv(_skinBonesLocation, 1, false, _identityBoneFloats, 0);
        LaboratoryScene.ComputeOfficeDoorTransforms(snapshot, out var northWorld, out var southWorld);

        if (_officeDoorNorthLeaf != null && _gpuModels.TryGetValue(_officeDoorNorthLeaf, out var northGpu))
        {
            CopyMatrix(northWorld, _modelMatrixFloats, 0);
            GLES20.GlUniformMatrix4fv(_skinModelLocation, 1, false, _modelMatrixFloats, 0);
            DrawGpuSkinnedModel(northGpu, transparent: false);
        }
        if (_officeDoorSouthLeaf != null && _gpuModels.TryGetValue(_officeDoorSouthLeaf, out var southGpu))
        {
            CopyMatrix(southWorld, _modelMatrixFloats, 0);
            GLES20.GlUniformMatrix4fv(_skinModelLocation, 1, false, _modelMatrixFloats, 0);
            DrawGpuSkinnedModel(southGpu, transparent: false);
        }

        var ledModel = snapshot.IsOfficeDoorUnlocked ? _officeKeypadLedUnlocked : _officeKeypadLedLocked;
        if (ledModel != null && _gpuModels.TryGetValue(ledModel, out var ledGpu))
        {
            GLES20.GlUniformMatrix4fv(_skinModelLocation, 1, false, _identityBoneFloats, 0);
            DrawGpuSkinnedModel(ledGpu, transparent: false);
        }
    }

    private void DrawSkinnedPass(bool transparent)
    {
        for (var i = 0; i < _characters.Length; i++)
        {
            var character = _characters[i];
            if (_hidePlayerCharacter && character.Role == LaboratoryCharacterRole.Player)
                continue;
            var charModel = _gpuModels[character.CharacterModel];
            if (!transparent || charModel.HasTransparentBatches)
            {
                CopyMatrix(_frameCharacterWorlds[i], _modelMatrixFloats, 0);
                GLES20.GlUniformMatrix4fv(_skinModelLocation, 1, false, _modelMatrixFloats, 0);

                var boneCount = Math.Max(1, character.CharacterModel.Bones.Length);
                var bones = _frameCharacterBones[i];
                for (var b = 0; b < boneCount; b++)
                    CopyMatrix(bones[b], _boneMatrixFloats, b * 16);
                GLES20.GlUniformMatrix4fv(_skinBonesLocation, boneCount, false, _boneMatrixFloats, 0);

                DrawGpuSkinnedModel(charModel, transparent);
            }

            if (character.WeaponModel != null && _frameWeaponWorlds[i].HasValue)
            {
                var weaponModel = _gpuModels[character.WeaponModel];
                if (!transparent || weaponModel.HasTransparentBatches)
                {
                    CopyMatrix(_frameWeaponWorlds[i]!.Value, _modelMatrixFloats, 0);
                    GLES20.GlUniformMatrix4fv(_skinModelLocation, 1, false, _modelMatrixFloats, 0);
                    GLES20.GlUniformMatrix4fv(_skinBonesLocation, 1, false, _identityBoneFloats, 0);

                    DrawGpuSkinnedModel(weaponModel, transparent);
                }
            }
        }
    }

    private void DrawGpuSkinnedModel(GpuSkinnedModel model, bool transparent)
    {
        const int stride = LaboratoryCharacterModel.SkinnedFloatsPerVertex * sizeof(float);
        for (var c = 0; c < model.Chunks.Length; c++)
        {
            var chunk = model.Chunks[c];
            GLES20.GlBindBuffer(GLES20.GlArrayBuffer, chunk.Vbo);
            GLES20.GlBindBuffer(GLES20.GlElementArrayBuffer, chunk.Ibo);

            GLES20.GlVertexAttribPointer(_skinPositionLocation, 3, GLES20.GlFloat, false, stride, 0);
            GLES20.GlVertexAttribPointer(_skinNormalLocation, 3, GLES20.GlFloat, false, stride, 3 * sizeof(float));
            GLES20.GlVertexAttribPointer(_skinTexCoordLocation, 2, GLES20.GlFloat, false, stride, 6 * sizeof(float));
            GLES20.GlVertexAttribPointer(_skinJointsLocation, 4, GLES20.GlFloat, false, stride, 8 * sizeof(float));
            GLES20.GlVertexAttribPointer(_skinWeightsLocation, 4, GLES20.GlFloat, false, stride, 12 * sizeof(float));

            for (var b = 0; b < chunk.Batches.Length; b++)
            {
                var batch = chunk.Batches[b];
                int alphaMode;
                if (!transparent)
                {
                    alphaMode = batch.Transparent ? 1 : 0;
                }
                else
                {
                    if (!batch.Transparent)
                        continue;
                    alphaMode = 2;
                }

                var useTexture = batch.Texture != null;
                var useNormalMap = _quality.UseNormalMaps && batch.NormalTexture != null && _textures.ContainsKey(batch.NormalTexture);
                var useMrMap = _quality.UsePbrMaps && batch.MetallicRoughnessTexture != null && _textures.ContainsKey(batch.MetallicRoughnessTexture);
                var useOccMap = _quality.UsePbrMaps && batch.OcclusionTexture != null && _textures.ContainsKey(batch.OcclusionTexture);
                GLES20.GlUniform1i(_skinUseTextureLocation, useTexture ? 1 : 0);
                GLES20.GlUniform1i(_skinUseNormalMapLocation, useNormalMap ? 1 : 0);
                GLES20.GlUniform1i(_skinUseMetallicRoughnessMapLocation, useMrMap ? 1 : 0);
                GLES20.GlUniform1i(_skinUseOcclusionMapLocation, useOccMap ? 1 : 0);
                GLES20.GlUniform1i(_skinAlphaModeLocation, alphaMode);
                GLES20.GlUniform3f(_skinColorFactorLocation, batch.ColorFactor.X, batch.ColorFactor.Y, batch.ColorFactor.Z);
                GLES20.GlUniform1f(_skinAlphaFactorLocation, batch.AlphaFactor);
                GLES20.GlUniform3f(_skinEmissiveFactorLocation, batch.EmissiveFactor.X, batch.EmissiveFactor.Y, batch.EmissiveFactor.Z);
                GLES20.GlUniform1f(_skinRoughnessLocation, batch.RoughnessFactor);
                GLES20.GlUniform1f(_skinMetallicLocation, batch.MetallicFactor);
                GLES20.GlUniform1f(_skinNormalScaleLocation, batch.NormalScale);
                GLES20.GlUniform1f(_skinOcclusionStrengthLocation, batch.OcclusionStrength);
                GLES20.GlUniform1i(_skinSurfaceKindLocation, (int)batch.SurfaceKind);
                if (batch.Texture != null)
                {
                    GLES20.GlActiveTexture(GLES20.GlTexture0);
                    GLES20.GlBindTexture(GLES20.GlTexture2d, _textures[batch.Texture]);
                }
                if (useNormalMap)
                {
                    GLES20.GlActiveTexture(GLES20.GlTexture1);
                    GLES20.GlBindTexture(GLES20.GlTexture2d, _textures[batch.NormalTexture!]);
                }
                if (useMrMap)
                {
                    GLES20.GlActiveTexture(GLES20.GlTexture2);
                    GLES20.GlBindTexture(GLES20.GlTexture2d, _textures[batch.MetallicRoughnessTexture!]);
                }
                if (useOccMap)
                {
                    GLES20.GlActiveTexture(GLES20.GlTexture3);
                    GLES20.GlBindTexture(GLES20.GlTexture2d, _textures[batch.OcclusionTexture!]);
                }
                if (useNormalMap || useMrMap || useOccMap)
                    GLES20.GlActiveTexture(GLES20.GlTexture0);
                GLES20.GlDrawElements(GLES20.GlTriangles, batch.IndexCount, GLES20.GlUnsignedShort, batch.FirstIndex * sizeof(ushort));
            }
        }
    }

    private void DrawRoomBatch(LaboratoryMeshBatch batch)
    {
        var useTexture = batch.Texture != null;
        GLES20.GlUniform1i(_roomUseTextureLocation, useTexture ? 1 : 0);
        GLES20.GlUniform1i(_roomTransparentLocation, batch.Transparent ? 1 : 0);
        if (batch.Texture != null)
            GLES20.GlBindTexture(GLES20.GlTexture2d, _textures[batch.Texture]);
        GLES20.GlDrawArrays(GLES20.GlTriangles, batch.FirstVertex, batch.VertexCount);
    }

    private void UploadSkinnedModel(LaboratorySkinnedModel model)
    {
        if (_gpuModels.ContainsKey(model))
            return;

        var gpuChunks = new GpuSkinnedChunk[model.Chunks.Length];
        var hasTransparent = false;

        for (var i = 0; i < model.Chunks.Length; i++)
        {
            var chunk = model.Chunks[i];
            if (chunk.Batches.Any(b => b.Transparent))
                hasTransparent = true;

            var buffers = new int[2];
            GLES20.GlGenBuffers(2, buffers, 0);
            var vbo = buffers[0];
            var ibo = buffers[1];

            using var vertexBytes = ByteBuffer.AllocateDirect(chunk.Vertices.Length * sizeof(float));
            vertexBytes.Order(ByteOrder.NativeOrder()!);
            using var vertexBuffer = vertexBytes.AsFloatBuffer();
            vertexBuffer.Put(chunk.Vertices);
            vertexBuffer.Position(0);

            GLES20.GlBindBuffer(GLES20.GlArrayBuffer, vbo);
            GLES20.GlBufferData(GLES20.GlArrayBuffer, chunk.Vertices.Length * sizeof(float), vertexBuffer, GLES20.GlStaticDraw);

            var signedIndices = new short[chunk.Indices.Length];
            System.Buffer.BlockCopy(chunk.Indices, 0, signedIndices, 0, chunk.Indices.Length * sizeof(ushort));
            using var indexBytes = ByteBuffer.AllocateDirect(signedIndices.Length * sizeof(short));
            indexBytes.Order(ByteOrder.NativeOrder()!);
            using var indexBuffer = indexBytes.AsShortBuffer();
            indexBuffer.Put(signedIndices);
            indexBuffer.Position(0);

            GLES20.GlBindBuffer(GLES20.GlElementArrayBuffer, ibo);
            GLES20.GlBufferData(GLES20.GlElementArrayBuffer, signedIndices.Length * sizeof(short), indexBuffer, GLES20.GlStaticDraw);

            gpuChunks[i] = new GpuSkinnedChunk(vbo, ibo, chunk.Batches);
        }

        GLES20.GlBindBuffer(GLES20.GlArrayBuffer, 0);
        GLES20.GlBindBuffer(GLES20.GlElementArrayBuffer, 0);
        _gpuModels[model] = new GpuSkinnedModel(gpuChunks, hasTransparent);
    }

    private void LoadTextures()
    {
        _textures.Clear();
        // Reuse a single native DirectByteBuffer across all texture uploads to prevent Android OOM
        // caused by allocating dozens of multi-megabyte direct buffers in a tight loop.
        ByteBuffer? scratchBuffer = null;
        try
        {
            ByteBuffer AcquireBuffer(int byteLength)
            {
                if (scratchBuffer == null || scratchBuffer.Capacity() < byteLength)
                {
                    scratchBuffer?.Dispose();
                    scratchBuffer = ByteBuffer.AllocateDirect(byteLength);
                }
                scratchBuffer.Clear();
                scratchBuffer.Limit(byteLength);
                return scratchBuffer;
            }

            if (_roomTextures is { Length: > 0 })
            {
                foreach (var roomTexture in _roomTextures)
                    UploadRoomTexture(roomTexture.Name, roomTexture.Pixels, roomTexture.Width, roomTexture.Height, AcquireBuffer(roomTexture.Pixels.Length));
            }
            else
            {
                foreach (var name in new[] { "floor", "wall", "ceiling" })
                {
                    var pixels = LaboratoryScene.CreateTexture(name, 512, out var width, out var height);
                    UploadRoomTexture(name, pixels, width, height, AcquireBuffer(pixels.Length));
                }
            }

            foreach (var assetTexture in _assetTextures)
            {
                var pixelBuffer = AcquireBuffer(assetTexture.Pixels.Length);
                pixelBuffer.Put(assetTexture.Pixels);
                pixelBuffer.Position(0);
                var ids = new int[1];
                GLES20.GlGenTextures(1, ids, 0);
                GLES20.GlBindTexture(GLES20.GlTexture2d, ids[0]);
                var canMipmap = _quality.UseMipmaps && IsPowerOfTwo(assetTexture.Width) && IsPowerOfTwo(assetTexture.Height);
                GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMinFilter, canMipmap ? GLES20.GlLinearMipmapLinear : GLES20.GlLinear);
                GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMagFilter, GLES20.GlLinear);
                GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
                GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);
                GLES20.GlTexImage2D(GLES20.GlTexture2d, 0, GLES20.GlRgba, assetTexture.Width, assetTexture.Height, 0,
                    GLES20.GlRgba, GLES20.GlUnsignedByte, pixelBuffer);
                if (canMipmap)
                {
                    GLES20.GlGenerateMipmap(GLES20.GlTexture2d);
                    if (_anisotropy > 1f)
                        GLES20.GlTexParameterf(GLES20.GlTexture2d, TextureMaxAnisotropyExt, _anisotropy);
                }
                _textures.Add(assetTexture.Name, ids[0]);
            }
            GLES20.GlBindTexture(GLES20.GlTexture2d, 0);
        }
        finally
        {
            scratchBuffer?.Dispose();
        }
    }

    private static bool IsPowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;

    private static float QueryMaxAnisotropy()
    {
        try
        {
            var extensions = GLES20.GlGetString(GLES20.GlExtensions);
            if (string.IsNullOrEmpty(extensions) ||
                !extensions.Contains("GL_EXT_texture_filter_anisotropic", StringComparison.Ordinal))
                return 1f;
            var values = new float[1];
            GLES20.GlGetFloatv(MaxTextureMaxAnisotropyExt, values, 0);
            return float.IsFinite(values[0]) && values[0] >= 1f ? values[0] : 1f;
        }
        catch
        {
            return 1f;
        }
    }

    private void UploadRoomTexture(string name, byte[] pixels, int width, int height, ByteBuffer pixelBuffer)
    {
        pixelBuffer.Put(pixels);
        pixelBuffer.Position(0);
        var ids = new int[1];
        GLES20.GlGenTextures(1, ids, 0);
        GLES20.GlBindTexture(GLES20.GlTexture2d, ids[0]);
        GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMinFilter, GLES20.GlLinearMipmapLinear);
        GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureMagFilter, GLES20.GlLinear);
        GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapS, GLES20.GlRepeat);
        GLES20.GlTexParameteri(GLES20.GlTexture2d, GLES20.GlTextureWrapT, name == "wall" ? GLES20.GlClampToEdge : GLES20.GlRepeat);
        GLES20.GlTexImage2D(GLES20.GlTexture2d, 0, GLES20.GlRgba, width, height, 0, GLES20.GlRgba, GLES20.GlUnsignedByte, pixelBuffer);
        GLES20.GlGenerateMipmap(GLES20.GlTexture2d);
        if (_anisotropy > 1f)
            GLES20.GlTexParameterf(GLES20.GlTexture2d, TextureMaxAnisotropyExt, _anisotropy);
        _textures.Add(name, ids[0]);
    }

    private const string FragmentShaderSource = @"
precision mediump float;
uniform sampler2D uTexture;
uniform bool uUseTexture;
uniform bool uTransparent;
varying vec2 vTexCoord;
varying vec3 vColor;
void main() {
    vec4 texel = uUseTexture ? texture2D(uTexture, vTexCoord) : vec4(1.0);
    gl_FragColor = vec4(vColor * texel.rgb, uTransparent ? texel.a : 1.0);
}";

    private const string SkinnedFragmentShaderSource = @"
#extension GL_OES_standard_derivatives : enable
#ifdef GL_FRAGMENT_PRECISION_HIGH
precision highp float;
#else
precision mediump float;
#endif
uniform sampler2D uTexture;
uniform sampler2D uNormalTexture;
uniform sampler2D uMetallicRoughnessTexture;
uniform sampler2D uOcclusionTexture;
uniform bool uUseTexture;
uniform bool uUseNormalMap;
uniform bool uUseMetallicRoughnessMap;
uniform bool uUseOcclusionMap;
uniform int uAlphaMode;
uniform float uAlphaFactor;
uniform vec3 uColorFactor;
uniform vec3 uEmissiveFactor;
uniform float uRoughness;
uniform float uMetallic;
uniform float uNormalScale;
uniform float uOcclusionStrength;
uniform int uSurfaceKind;
uniform vec3 uCameraPos;
uniform int uShaderQuality;
varying vec2 vTexCoord;
varying vec3 vWorldPos;
varying vec3 vWorldNormal;

const float PI = 3.14159265359;

#ifdef GL_OES_standard_derivatives
vec3 perturbNormal(vec3 N, vec3 p, vec2 uv, float scale) {
    vec3 mapN = texture2D(uNormalTexture, uv).xyz * 2.0 - 1.0;
    mapN.xy *= scale;
    vec3 dp1 = dFdx(p);
    vec3 dp2 = dFdy(p);
    vec2 duv1 = dFdx(uv);
    vec2 duv2 = dFdy(uv);
    vec3 dp2perp = cross(dp2, N);
    vec3 dp1perp = cross(N, dp1);
    vec3 T = dp2perp * duv1.x + dp1perp * duv2.x;
    vec3 B = dp2perp * duv1.y + dp1perp * duv2.y;
    float invmax = inversesqrt(max(dot(T, T), dot(B, B)) + 1e-8);
    mat3 TBN = mat3(T * invmax, B * invmax, N);
    return normalize(TBN * mapN);
}
#endif

vec3 applyMicroSkinNormal(vec3 N, vec3 p, float viewDist) {
    float fade = 1.0 - smoothstep(0.45, 2.1, viewDist);
    if (fade <= 0.001)
        return N;
    vec3 q = p * 480.0;
    vec3 g = vec3(
        sin(q.x) * cos(q.y * 1.13 + q.z * 0.71),
        sin(q.y * 1.07 + q.z * 0.89) * cos(q.x * 0.93),
        sin(q.z * 1.19 + q.x * 0.67) * cos(q.y * 0.83));
    vec3 tangentOffset = g - N * dot(g, N);
    return normalize(N + tangentOffset * (0.028 * fade));
}

float distributionGGX(float ndh, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float denom = ndh * ndh * (a2 - 1.0) + 1.0;
    return a2 / (PI * denom * denom + 1e-5);
}

float geometrySchlickGGX(float ndv, float roughness) {
    float r = roughness + 1.0;
    float k = (r * r) / 8.0;
    return ndv / (ndv * (1.0 - k) + k + 1e-5);
}

float geometrySmith(float ndv, float ndl, float roughness) {
    return geometrySchlickGGX(ndv, roughness) * geometrySchlickGGX(ndl, roughness);
}

vec3 fresnelSchlick(float cosTheta, vec3 F0) {
    return F0 + (1.0 - F0) * pow(clamp(1.0 - cosTheta, 1e-5, 1.0), 5.0);
}

vec3 fresnelSchlickRoughness(float cosTheta, vec3 F0, float roughness) {
    return F0 + (max(vec3(1.0 - roughness), F0) - F0) * pow(clamp(1.0 - cosTheta, 1e-5, 1.0), 5.0);
}

vec3 sampleLabEnvironment(vec3 R, float roughness) {
    float up = clamp(R.y * 0.5 + 0.5, 0.0, 1.0);
    vec3 floorCol = vec3(0.14, 0.16, 0.19);
    vec3 wallCol = vec3(0.27, 0.31, 0.37);
    vec3 ceilCol = vec3(0.68, 0.74, 0.82);
    vec3 env = up < 0.5
        ? mix(floorCol, wallCol, up * 2.0)
        : mix(wallCol, ceilCol, (up - 0.5) * 2.0);
    float panel = smoothstep(0.68, 0.96, R.y) * (1.0 - roughness * 0.85);
    env += vec3(0.45, 0.48, 0.52) * panel;
    return mix(env, vec3(0.32, 0.35, 0.40), roughness * 0.45);
}

vec3 evalDirectGGX(vec3 N, vec3 V, vec3 L, vec3 lightColor, vec3 albedo, vec3 F0, float roughness, float metallic, int surfaceKind) {
    float ndlRaw = dot(N, L);
    float ndl = max(ndlRaw, 0.0);
    float ndv = max(dot(N, V), 0.001);
    vec3 H = normalize(V + L);
    float ndh = max(dot(N, H), 0.0);
    float hdv = max(dot(H, V), 0.0);

    vec3 F = fresnelSchlick(hdv, F0);
    vec3 kD = (1.0 - F) * (1.0 - metallic);

    vec3 diffuse;
    if (surfaceKind == 1) {
        float wrap = clamp((ndlRaw + 0.32) / 1.32, 0.0, 1.0);
        float sssBand = exp(-((ndlRaw - 0.08) * (ndlRaw - 0.08)) / 0.18) * (1.0 - metallic);
        vec3 sssTint = vec3(1.0, 0.36, 0.20) * (0.22 * sssBand);
        diffuse = (kD * albedo / PI) * (wrap + sssTint);
    } else {
        diffuse = (kD * albedo / PI) * ndl;
    }

    vec3 specular = vec3(0.0);
    if (ndl > 0.0) {
        if (surfaceKind == 1) {
            float r1 = clamp(roughness, 0.34, 0.70);
            float r2 = clamp(roughness * 0.46, 0.18, 0.36);
            float spec1 = (distributionGGX(ndh, r1) * geometrySmith(ndv, ndl, r1)) / (4.0 * ndv * ndl + 1e-4);
            float spec2 = (distributionGGX(ndh, r2) * geometrySmith(ndv, ndl, r2)) / (4.0 * ndv * ndl + 1e-4);
            specular = F * (spec1 * 0.78 + spec2 * 0.22) * ndl;
        } else {
            float D = distributionGGX(ndh, roughness);
            float G = geometrySmith(ndv, ndl, roughness);
            specular = (D * G * F) / (4.0 * ndv * ndl + 1e-4) * ndl;
            if (surfaceKind == 2) {
                float rCoat = 0.06;
                float Dc = distributionGGX(ndh, rCoat);
                float Gc = geometrySmith(ndv, ndl, rCoat);
                vec3 Fc = fresnelSchlick(hdv, vec3(0.04));
                specular += (Dc * Gc * Fc) / (4.0 * ndv * ndl + 1e-4) * ndl * 0.85;
            }
        }
    }

    return (diffuse + specular) * lightColor;
}

vec3 acesFilm(vec3 x) {
    float a = 2.51;
    float b = 0.03;
    float c = 2.43;
    float d = 0.59;
    float e = 0.14;
    return clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0);
}

void main() {
    vec4 texel = uUseTexture
        ? (uShaderQuality >= 3 ? texture2D(uTexture, vTexCoord, -0.35) : texture2D(uTexture, vTexCoord))
        : vec4(1.0);
    float alpha = texel.a * uAlphaFactor;
    if (uAlphaMode == 1 && alpha < 0.5)
        discard;
    if (uAlphaMode == 2 && (alpha < 0.02 || alpha >= 0.5))
        discard;

    vec3 N = normalize(vWorldNormal);
    if (!gl_FrontFacing)
        N = -N;

    vec3 keyLightDir = vec3(-0.3481553, 0.7957836, 0.4973647);
    vec3 baseAlbedo = uColorFactor * texel.rgb;

    if (uShaderQuality == 0) {
        float diffuse = 0.48 + 0.52 * max(0.0, dot(N, keyLightDir));
        vec3 lit = clamp(max(baseAlbedo * diffuse, uEmissiveFactor), 0.0, 1.0);
        gl_FragColor = vec4(lit, uAlphaMode == 2 ? alpha : 1.0);
        return;
    }

#ifdef GL_OES_standard_derivatives
    if (uShaderQuality >= 2 && uUseNormalMap) {
        N = perturbNormal(N, vWorldPos, vTexCoord, uNormalScale);
    }
#endif

    vec3 toCamera = uCameraPos - vWorldPos;
    float viewDist = length(toCamera);
    vec3 V = toCamera / max(viewDist, 1e-5);

    float roughness = uRoughness;
    float metallic = uMetallic;
    if (uShaderQuality >= 2 && uUseMetallicRoughnessMap) {
        vec4 mrSample = texture2D(uMetallicRoughnessTexture, vTexCoord);
        roughness *= mrSample.g;
        metallic *= mrSample.b;
    }
    roughness = clamp(roughness, 0.05, 1.0);
    metallic = clamp(metallic, 0.0, 1.0);

    float ao = 1.0;
    if (uShaderQuality >= 2 && uUseOcclusionMap) {
        ao = mix(1.0, texture2D(uOcclusionTexture, vTexCoord).r, uOcclusionStrength);
    }

    vec3 fillLightDir = vec3(0.6196, 0.3943, -0.6759);

    if (uShaderQuality >= 3) {
        if (uSurfaceKind == 1 && !uUseNormalMap) {
            N = applyMicroSkinNormal(N, vWorldPos, viewDist);
        }

        vec3 albedo = pow(max(baseAlbedo, vec3(1e-6)), vec3(2.2));
        vec3 emissive = pow(max(uEmissiveFactor, vec3(1e-6)), vec3(2.2));
        vec3 F0 = mix(vec3(0.04), albedo, metallic);
        if (uSurfaceKind == 1)
            F0 = vec3(0.028);

        vec3 rimLightDir = vec3(0.1997, 0.5193, -0.8309);
        vec3 direct = vec3(0.0);
        direct += evalDirectGGX(N, V, keyLightDir, vec3(2.15, 2.08, 1.98), albedo, F0, roughness, metallic, uSurfaceKind);
        direct += evalDirectGGX(N, V, fillLightDir, vec3(0.64, 0.72, 0.84), albedo, F0, roughness, metallic, uSurfaceKind);
        direct += evalDirectGGX(N, V, rimLightDir, vec3(0.46, 0.52, 0.62), albedo, F0, roughness, metallic, uSurfaceKind);

        float ndv = max(dot(N, V), 0.001);
        vec3 Fenv = fresnelSchlickRoughness(ndv, F0, roughness);
        vec3 kDenv = (1.0 - Fenv) * (1.0 - metallic);
        vec3 hemi = mix(vec3(0.22, 0.24, 0.28), vec3(0.46, 0.49, 0.53), N.y * 0.5 + 0.5);
        vec3 diffuseAmbient = kDenv * albedo * hemi;

        vec3 R = reflect(-V, N);
        vec3 envSpec = sampleLabEnvironment(R, roughness) * Fenv * mix(0.95, 0.28, roughness);
        if (uSurfaceKind == 2) {
            vec3 eyeCoat = sampleLabEnvironment(R, 0.06) * fresnelSchlick(ndv, vec3(0.04)) * 0.85;
            envSpec += eyeCoat;
        }

        vec3 skinRim = vec3(0.0);
        if (uSurfaceKind == 1) {
            float rimFactor = pow(max(1.0 - ndv, 1e-5), 3.2);
            skinRim = albedo * vec3(0.24, 0.11, 0.07) * rimFactor;
        }

        vec3 linearColor = (diffuseAmbient + envSpec) * ao + direct * mix(1.0, ao, 0.5) + skinRim + emissive;
        vec3 mapped = acesFilm(linearColor * 1.12);
        vec3 lit = pow(max(mapped, vec3(1e-6)), vec3(1.0 / 2.2));
        gl_FragColor = vec4(lit, uAlphaMode == 2 ? alpha : 1.0);
        return;
    }

    float r = clamp(roughness, 0.12, 1.0);
    vec3 albedo = uShaderQuality >= 2 ? pow(max(baseAlbedo, vec3(0.0)), vec3(2.2)) : baseAlbedo;
    float wrap = uShaderQuality >= 2 ? 0.28 : 0.20;
    float ndl1 = clamp((dot(N, keyLightDir) + wrap) / (1.0 + wrap), 0.0, 1.0);
    float ndl2 = max(0.0, dot(N, fillLightDir));

    vec3 hemi = mix(vec3(0.24, 0.26, 0.30), vec3(0.46, 0.48, 0.50), N.y * 0.5 + 0.5) * ao;
    vec3 diffuseLight = hemi + vec3(0.66, 0.65, 0.62) * ndl1 + vec3(0.20, 0.23, 0.27) * ndl2;

    vec3 H1 = normalize(keyLightDir + V);
    float shininess = mix(96.0, 8.0, r * r);
    float specStrength = mix(0.48, 0.03, r);
    vec3 specTint = mix(vec3(1.0), albedo, metallic);
    vec3 spec = specTint * (pow(max(0.0, dot(N, H1)), shininess) * specStrength);
    float rim = pow(1.0 - max(0.0, dot(N, V)), 3.0) * 0.10 * (1.0 - r * 0.6);

    vec3 emissive = uShaderQuality >= 2 ? pow(max(uEmissiveFactor, vec3(0.0)), vec3(2.2)) : uEmissiveFactor;
    vec3 lit = max(albedo * (1.0 - metallic * 0.55) * diffuseLight + spec + vec3(rim), emissive);
    if (uShaderQuality >= 2)
        lit = pow(clamp(lit, 0.0, 1.0), vec3(1.0 / 2.2));
    else
        lit = clamp(lit, 0.0, 1.0);

    gl_FragColor = vec4(lit, uAlphaMode == 2 ? alpha : 1.0);
}";

    private static int CreateProgram(string vertexSource, string fragmentSource, string label)
    {
        var vertex = LoadShader(GLES20.GlVertexShader, vertexSource, label);
        var fragment = LoadShader(GLES20.GlFragmentShader, fragmentSource, label);
        var program = GLES20.GlCreateProgram();
        GLES20.GlAttachShader(program, vertex);
        GLES20.GlAttachShader(program, fragment);
        GLES20.GlLinkProgram(program);
        GLES20.GlDeleteShader(vertex);
        GLES20.GlDeleteShader(fragment);
        var linked = new int[1];
        GLES20.GlGetProgramiv(program, GLES20.GlLinkStatus, linked, 0);
        if (linked[0] == 0)
        {
            var log = GLES20.GlGetProgramInfoLog(program);
            GLES20.GlDeleteProgram(program);
            throw new InvalidOperationException($"{label} shader linking failed: {log}");
        }
        return program;
    }

    private static int LoadShader(int type, string source, string label)
    {
        var shader = GLES20.GlCreateShader(type);
        GLES20.GlShaderSource(shader, source);
        GLES20.GlCompileShader(shader);
        var status = new int[1];
        GLES20.GlGetShaderiv(shader, GLES20.GlCompileStatus, status, 0);
        if (status[0] != 0)
            return shader;
        var log = GLES20.GlGetShaderInfoLog(shader);
        GLES20.GlDeleteShader(shader);
        throw new InvalidOperationException($"{label} shader compilation failed: {log}");
    }

    private static void CopyMatrix(Matrix4x4 m, float[] destination, int offset)
    {
        destination[offset + 0] = m.M11;
        destination[offset + 1] = m.M12;
        destination[offset + 2] = m.M13;
        destination[offset + 3] = m.M14;
        destination[offset + 4] = m.M21;
        destination[offset + 5] = m.M22;
        destination[offset + 6] = m.M23;
        destination[offset + 7] = m.M24;
        destination[offset + 8] = m.M31;
        destination[offset + 9] = m.M32;
        destination[offset + 10] = m.M33;
        destination[offset + 11] = m.M34;
        destination[offset + 12] = m.M41;
        destination[offset + 13] = m.M42;
        destination[offset + 14] = m.M43;
        destination[offset + 15] = m.M44;
    }

    private static float[] CreateIdentityMatrixFloats()
    {
        var floats = new float[16];
        CopyMatrix(Matrix4x4.Identity, floats, 0);
        return floats;
    }

    private readonly record struct GpuSkinnedChunk(int Vbo, int Ibo, LaboratorySkinnedBatch[] Batches);
    private sealed record GpuSkinnedModel(GpuSkinnedChunk[] Chunks, bool HasTransparentBatches);
}
#endif
