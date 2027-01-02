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

    private readonly LaboratoryModel _laboratory;
    private readonly GraphicsQualitySettings _quality;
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
    private int _skinCameraPosLocation;
    private int _skinShaderQualityLocation;
    private int _skinTextureLocation;
    private int _skinNormalTextureLocation;
    private int _skinUseTextureLocation;
    private int _skinUseNormalMapLocation;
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
        _skinCameraPosLocation = GLES20.GlGetUniformLocation(_skinProgram, "uCameraPos");
        _skinShaderQualityLocation = GLES20.GlGetUniformLocation(_skinProgram, "uShaderQuality");
        _skinTextureLocation = GLES20.GlGetUniformLocation(_skinProgram, "uTexture");
        _skinNormalTextureLocation = GLES20.GlGetUniformLocation(_skinProgram, "uNormalTexture");
        _skinUseTextureLocation = GLES20.GlGetUniformLocation(_skinProgram, "uUseTexture");
        _skinUseNormalMapLocation = GLES20.GlGetUniformLocation(_skinProgram, "uUseNormalMap");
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
                GLES20.GlUniform1i(_skinUseTextureLocation, useTexture ? 1 : 0);
                GLES20.GlUniform1i(_skinUseNormalMapLocation, useNormalMap ? 1 : 0);
                GLES20.GlUniform1i(_skinAlphaModeLocation, alphaMode);
                GLES20.GlUniform3f(_skinColorFactorLocation, batch.ColorFactor.X, batch.ColorFactor.Y, batch.ColorFactor.Z);
                GLES20.GlUniform1f(_skinAlphaFactorLocation, batch.AlphaFactor);
                GLES20.GlUniform3f(_skinEmissiveFactorLocation, batch.EmissiveFactor.X, batch.EmissiveFactor.Y, batch.EmissiveFactor.Z);
                GLES20.GlUniform1f(_skinRoughnessLocation, batch.RoughnessFactor);
                if (batch.Texture != null)
                {
                    GLES20.GlActiveTexture(GLES20.GlTexture0);
                    GLES20.GlBindTexture(GLES20.GlTexture2d, _textures[batch.Texture]);
                }
                if (useNormalMap)
                {
                    GLES20.GlActiveTexture(GLES20.GlTexture1);
                    GLES20.GlBindTexture(GLES20.GlTexture2d, _textures[batch.NormalTexture!]);
                    GLES20.GlActiveTexture(GLES20.GlTexture0);
                }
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

            var vertexBytes = ByteBuffer.AllocateDirect(chunk.Vertices.Length * sizeof(float));
            vertexBytes.Order(ByteOrder.NativeOrder()!);
            var vertexBuffer = vertexBytes.AsFloatBuffer();
            vertexBuffer.Put(chunk.Vertices);
            vertexBuffer.Position(0);

            GLES20.GlBindBuffer(GLES20.GlArrayBuffer, vbo);
            GLES20.GlBufferData(GLES20.GlArrayBuffer, chunk.Vertices.Length * sizeof(float), vertexBuffer, GLES20.GlStaticDraw);

            var signedIndices = new short[chunk.Indices.Length];
            System.Buffer.BlockCopy(chunk.Indices, 0, signedIndices, 0, chunk.Indices.Length * sizeof(ushort));
            var indexBytes = ByteBuffer.AllocateDirect(signedIndices.Length * sizeof(short));
            indexBytes.Order(ByteOrder.NativeOrder()!);
            var indexBuffer = indexBytes.AsShortBuffer();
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
        if (_roomTextures is { Length: > 0 })
        {
            foreach (var roomTexture in _roomTextures)
                UploadRoomTexture(roomTexture.Name, roomTexture.Pixels, roomTexture.Width, roomTexture.Height);
        }
        else
        {
            foreach (var name in new[] { "floor", "wall", "ceiling" })
            {
                var pixels = LaboratoryScene.CreateTexture(name, 512, out var width, out var height);
                UploadRoomTexture(name, pixels, width, height);
            }
        }
        foreach (var assetTexture in _assetTextures)
        {
            var pixelBuffer = ByteBuffer.AllocateDirect(assetTexture.Pixels.Length);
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
                GLES20.GlGenerateMipmap(GLES20.GlTexture2d);
            _textures.Add(assetTexture.Name, ids[0]);
        }
        GLES20.GlBindTexture(GLES20.GlTexture2d, 0);
    }

    private static bool IsPowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;

    private void UploadRoomTexture(string name, byte[] pixels, int width, int height)
    {
        var pixelBuffer = ByteBuffer.AllocateDirect(pixels.Length);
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
precision mediump float;
uniform sampler2D uTexture;
uniform sampler2D uNormalTexture;
uniform bool uUseTexture;
uniform bool uUseNormalMap;
uniform int uAlphaMode;
uniform float uAlphaFactor;
uniform vec3 uColorFactor;
uniform vec3 uEmissiveFactor;
uniform float uRoughness;
uniform vec3 uCameraPos;
uniform int uShaderQuality;
varying vec2 vTexCoord;
varying vec3 vWorldPos;
varying vec3 vWorldNormal;

#ifdef GL_OES_standard_derivatives
vec3 perturbNormal(vec3 N, vec3 p, vec2 uv) {
    vec3 mapN = texture2D(uNormalTexture, uv).xyz * 2.0 - 1.0;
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

void main() {
    vec4 texel = uUseTexture ? texture2D(uTexture, vTexCoord) : vec4(1.0);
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
        N = perturbNormal(N, vWorldPos, vTexCoord);
    }
#endif

    vec3 V = normalize(uCameraPos - vWorldPos);
    vec3 fillLightDir = vec3(0.6196, 0.3943, -0.6759);
    float r = clamp(uRoughness, 0.12, 1.0);

    vec3 albedo = uShaderQuality >= 2 ? pow(max(baseAlbedo, vec3(0.0)), vec3(2.2)) : baseAlbedo;
    float wrap = uShaderQuality >= 2 ? 0.28 : 0.20;
    float ndl1 = clamp((dot(N, keyLightDir) + wrap) / (1.0 + wrap), 0.0, 1.0);
    float ndl2 = max(0.0, dot(N, fillLightDir));

    vec3 hemi = mix(vec3(0.24, 0.26, 0.30), vec3(0.46, 0.48, 0.50), N.y * 0.5 + 0.5);
    vec3 diffuseLight = hemi + vec3(0.66, 0.65, 0.62) * ndl1 + vec3(0.20, 0.23, 0.27) * ndl2;

    vec3 H1 = normalize(keyLightDir + V);
    float shininess = mix(96.0, 8.0, r * r);
    float specStrength = mix(0.48, 0.03, r);
    float spec = pow(max(0.0, dot(N, H1)), shininess) * specStrength;
    float rim = pow(1.0 - max(0.0, dot(N, V)), 3.0) * 0.10 * (1.0 - r * 0.6);

    vec3 emissive = uShaderQuality >= 2 ? pow(max(uEmissiveFactor, vec3(0.0)), vec3(2.2)) : uEmissiveFactor;
    vec3 lit = max(albedo * diffuseLight + vec3(spec + rim), emissive);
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
