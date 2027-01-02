using System.Diagnostics;
using System.Numerics;
using Silk.NET.OpenGL;
using ISilkWindow = Silk.NET.Windowing.IWindow;

namespace MauiSilkOpenGL.OpenGL;

internal sealed unsafe class LaboratoryGlRenderer : IDisposable
{
    private readonly GL _gl;
    private readonly LaboratoryModel _laboratory;
    private readonly GraphicsQualitySettings _quality;
    private readonly uint _roomVao;
    private readonly uint _roomVbo;
    private readonly uint _roomProgram;
    private readonly int _roomViewLocation;
    private readonly int _roomProjectionLocation;
    private readonly int _roomTextureLocation;
    private readonly int _roomUseTextureLocation;
    private readonly int _roomTransparentLocation;

    private readonly uint _skinProgram;
    private readonly int _skinViewLocation;
    private readonly int _skinProjectionLocation;
    private readonly int _skinModelLocation;
    private readonly int _skinBonesLocation;
    private readonly int _skinColorFactorLocation;
    private readonly int _skinAlphaFactorLocation;
    private readonly int _skinEmissiveFactorLocation;
    private readonly int _skinRoughnessLocation;
    private readonly int _skinCameraPosLocation;
    private readonly int _skinShaderQualityLocation;
    private readonly int _skinTextureLocation;
    private readonly int _skinNormalTextureLocation;
    private readonly int _skinUseTextureLocation;
    private readonly int _skinUseNormalMapLocation;
    private readonly int _skinAlphaModeLocation;

    private readonly Dictionary<string, uint> _textures = new(StringComparer.Ordinal);
    private readonly Dictionary<LaboratorySkinnedModel, GpuSkinnedModel> _gpuModels = new(ReferenceEqualityComparer.Instance);
    private readonly object _loadLock = new();
    private readonly CancellationTokenSource _loadCts = new();
    private LaboratorySceneData? _loadedScene;
    private LaboratoryMeshBatch[] _roomBatches = [];
    private LaboratoryPropInstance[] _props = [];
    private LaboratoryCharacterInstance[] _characters = [];
    private LaboratorySkinnedModel? _officeDoorNorthLeaf;
    private LaboratorySkinnedModel? _officeDoorSouthLeaf;
    private LaboratorySkinnedModel? _officeKeypadLedLocked;
    private LaboratorySkinnedModel? _officeKeypadLedUnlocked;
    private bool _thirdPersonCamera;
    private bool _sceneUploaded;
    private bool _hidePlayerCharacter;
    private float _loadingProgress;
    private string _loadingStatus = "Preparing laboratory...";
    private readonly LaboratoryCharacterAnimator _animator = new();
    private readonly Stopwatch _animationClock = Stopwatch.StartNew();
    private readonly Matrix4x4[] _identityBones = [Matrix4x4.Identity];
    private Matrix4x4[][] _frameCharacterBones = [];
    private Matrix4x4[] _frameCharacterWorlds = [];
    private Matrix4x4?[] _frameWeaponWorlds = [];

    public bool IsReady => _sceneUploaded;

    public (float Progress, string Status) GetLoadingState()
    {
        lock (_loadLock)
            return (_loadingProgress, _loadingStatus);
    }

    public LaboratoryGlRenderer(GL gl, LaboratoryModel laboratory, GraphicsQuality? graphicsQuality = null)
    {
        _gl = gl;
        _laboratory = laboratory;
        _quality = GraphicsQualitySettings.For(graphicsQuality ?? GraphicsQualitySettings.DefaultQuality);

        _roomProgram = CreateRoomProgram();
        _roomViewLocation = _gl.GetUniformLocation(_roomProgram, "uView");
        _roomProjectionLocation = _gl.GetUniformLocation(_roomProgram, "uProjection");
        _roomTextureLocation = _gl.GetUniformLocation(_roomProgram, "uTexture");
        _roomUseTextureLocation = _gl.GetUniformLocation(_roomProgram, "uUseTexture");
        _roomTransparentLocation = _gl.GetUniformLocation(_roomProgram, "uTransparent");

        _skinProgram = CreateSkinnedProgram();
        _skinViewLocation = _gl.GetUniformLocation(_skinProgram, "uView");
        _skinProjectionLocation = _gl.GetUniformLocation(_skinProgram, "uProjection");
        _skinModelLocation = _gl.GetUniformLocation(_skinProgram, "uModel");
        _skinBonesLocation = _gl.GetUniformLocation(_skinProgram, "uBones");
        if (_skinBonesLocation < 0)
            _skinBonesLocation = _gl.GetUniformLocation(_skinProgram, "uBones[0]");
        _skinColorFactorLocation = _gl.GetUniformLocation(_skinProgram, "uColorFactor");
        _skinAlphaFactorLocation = _gl.GetUniformLocation(_skinProgram, "uAlphaFactor");
        _skinEmissiveFactorLocation = _gl.GetUniformLocation(_skinProgram, "uEmissiveFactor");
        _skinRoughnessLocation = _gl.GetUniformLocation(_skinProgram, "uRoughness");
        _skinCameraPosLocation = _gl.GetUniformLocation(_skinProgram, "uCameraPos");
        _skinShaderQualityLocation = _gl.GetUniformLocation(_skinProgram, "uShaderQuality");
        _skinTextureLocation = _gl.GetUniformLocation(_skinProgram, "uTexture");
        _skinNormalTextureLocation = _gl.GetUniformLocation(_skinProgram, "uNormalTexture");
        _skinUseTextureLocation = _gl.GetUniformLocation(_skinProgram, "uUseTexture");
        _skinUseNormalMapLocation = _gl.GetUniformLocation(_skinProgram, "uUseNormalMap");
        _skinAlphaModeLocation = _gl.GetUniformLocation(_skinProgram, "uAlphaMode");

        _roomVao = _gl.GenVertexArray();
        _roomVbo = _gl.GenBuffer();
        _gl.BindVertexArray(_roomVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _roomVbo);
        const uint roomStride = 8 * sizeof(float);
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, roomStride, (void*)0);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, roomStride, (void*)(3 * sizeof(float)));
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(2, 3, VertexAttribPointerType.Float, false, roomStride, (void*)(5 * sizeof(float)));
        _gl.EnableVertexAttribArray(2);
        _gl.BindVertexArray(0);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, 0);

        var token = _loadCts.Token;
        var qualityMode = _quality.Quality;
        _ = Task.Run(() =>
        {
            try
            {
                var scene = LaboratoryScene.CreateScene((progress, status) =>
                {
                    lock (_loadLock)
                    {
                        _loadingProgress = progress;
                        _loadingStatus = status;
                    }
                }, token, qualityMode);

                lock (_loadLock)
                {
                    if (!token.IsCancellationRequested)
                    {
                        _loadedScene = scene;
                        _loadingProgress = 0.92f;
                        _loadingStatus = "Uploading to GPU...";
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                lock (_loadLock)
                    _loadingStatus = $"Load failed: {ex.Message}";
            }
        }, token);
    }

    private bool EnsureSceneUploaded()
    {
        if (_sceneUploaded)
            return true;

        LaboratorySceneData? scene;
        lock (_loadLock)
            scene = _loadedScene;

        if (scene == null)
            return false;

        _roomBatches = scene.RoomBatches;
        _props = scene.Props;
        _characters = scene.Characters;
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

        _gl.BindVertexArray(_roomVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _roomVbo);
        fixed (float* data = scene.RoomVertices)
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(scene.RoomVertices.Length * sizeof(float)), data, BufferUsageARB.StaticDraw);
        _gl.BindVertexArray(0);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, 0);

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

        LoadTextures(scene.RoomTextures, scene.AssetTextures);
        lock (_loadLock)
        {
            _loadingProgress = 1.0f;
            _loadingStatus = "Ready";
            _loadedScene = null;
        }
        _sceneUploaded = true;
        return true;
    }

    public void Render(ISilkWindow window)
    {
        if (!EnsureSceneUploaded())
            return;

        _gl.Disable(EnableCap.CullFace);
        var snapshot = _laboratory.CreateSnapshot();
        _hidePlayerCharacter = LaboratoryScene.ShouldHidePlayerCharacter(snapshot);
        LaboratoryScene.ComputeCamera(snapshot, _thirdPersonCamera, out var camera, out var target);
        var view = Matrix4x4.CreateLookAt(camera, target, Vector3.UnitY);
        var size = window.FramebufferSize;
        var aspect = size.X > 0 && size.Y > 0 ? (float)size.X / size.Y : 1f;
        var fovRadians = LaboratoryScene.ComputeFieldOfViewDegrees(snapshot) * (MathF.PI / 180f);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(fovRadians, aspect, 0.1f, 100f);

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

        _gl.ActiveTexture(TextureUnit.Texture0);

        // 1. Opaque static room pass
        _gl.UseProgram(_roomProgram);
        _gl.BindVertexArray(_roomVao);
        _gl.UniformMatrix4(_roomViewLocation, 1, false, (float*)&view);
        _gl.UniformMatrix4(_roomProjectionLocation, 1, false, (float*)&projection);
        _gl.Uniform1(_roomTextureLocation, 0);
        for (var i = 0; i < _roomBatches.Length; i++)
        {
            if (!_roomBatches[i].Transparent)
                DrawRoomBatch(_roomBatches[i]);
        }

        // 2. Opaque GLB lab props, animated office doors, animated characters, and live-attached weapons pass
        if (_props.Length > 0 || _characters.Length > 0 || _officeDoorNorthLeaf != null)
        {
            _gl.UseProgram(_skinProgram);
            _gl.UniformMatrix4(_skinViewLocation, 1, false, (float*)&view);
            _gl.UniformMatrix4(_skinProjectionLocation, 1, false, (float*)&projection);
            _gl.Uniform1(_skinTextureLocation, 0);
            _gl.Uniform1(_skinNormalTextureLocation, 1);
            _gl.Uniform3(_skinCameraPosLocation, camera.X, camera.Y, camera.Z);
            _gl.Uniform1(_skinShaderQualityLocation, _quality.ShaderQuality);

            DrawPropsPass(transparent: false);
            DrawOfficeDoorPass(snapshot);
            DrawSkinnedPass(transparent: false);

            // 3. Translucent pass (hair/eyelashes + translucent prop glass like bio-pods & cabinets)
            _gl.Enable(EnableCap.Blend);
            _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            _gl.DepthMask(false);
            DrawPropsPass(transparent: true);
            DrawSkinnedPass(transparent: true);
            _gl.DepthMask(true);
            _gl.Disable(EnableCap.Blend);
        }

        _gl.BindTexture(TextureTarget.Texture2D, 0);
        _gl.BindVertexArray(0);
    }

    private void DrawPropsPass(bool transparent)
    {
        if (_props.Length == 0)
            return;

        fixed (Matrix4x4* idPtr = _identityBones)
            _gl.UniformMatrix4(_skinBonesLocation, 1, false, (float*)idPtr);

        for (var i = 0; i < _props.Length; i++)
        {
            var prop = _props[i];
            var gpuModel = _gpuModels[prop.Model];
            if (transparent && !gpuModel.HasTransparentBatches)
                continue;

            var world = prop.WorldTransform;
            _gl.UniformMatrix4(_skinModelLocation, 1, false, (float*)&world);
            DrawGpuSkinnedModel(gpuModel, transparent);
        }
    }

    private void DrawOfficeDoorPass(LaboratorySnapshot snapshot)
    {
        if (_officeDoorNorthLeaf == null && _officeDoorSouthLeaf == null && _officeKeypadLedLocked == null)
            return;

        fixed (Matrix4x4* idPtr = _identityBones)
            _gl.UniformMatrix4(_skinBonesLocation, 1, false, (float*)idPtr);

        LaboratoryScene.ComputeOfficeDoorTransforms(snapshot, out var northWorld, out var southWorld);
        if (_officeDoorNorthLeaf != null && _gpuModels.TryGetValue(_officeDoorNorthLeaf, out var northGpu))
        {
            _gl.UniformMatrix4(_skinModelLocation, 1, false, (float*)&northWorld);
            DrawGpuSkinnedModel(northGpu, transparent: false);
        }
        if (_officeDoorSouthLeaf != null && _gpuModels.TryGetValue(_officeDoorSouthLeaf, out var southGpu))
        {
            _gl.UniformMatrix4(_skinModelLocation, 1, false, (float*)&southWorld);
            DrawGpuSkinnedModel(southGpu, transparent: false);
        }

        var ledModel = snapshot.IsOfficeDoorUnlocked ? _officeKeypadLedUnlocked : _officeKeypadLedLocked;
        if (ledModel != null && _gpuModels.TryGetValue(ledModel, out var ledGpu))
        {
            var identity = Matrix4x4.Identity;
            _gl.UniformMatrix4(_skinModelLocation, 1, false, (float*)&identity);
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
                var world = _frameCharacterWorlds[i];
                _gl.UniformMatrix4(_skinModelLocation, 1, false, (float*)&world);
                fixed (Matrix4x4* bonesPtr = _frameCharacterBones[i])
                    _gl.UniformMatrix4(_skinBonesLocation, (uint)Math.Max(1, character.CharacterModel.Bones.Length), false, (float*)bonesPtr);
                DrawGpuSkinnedModel(charModel, transparent);
            }

            if (character.WeaponModel != null && _frameWeaponWorlds[i].HasValue)
            {
                var weaponModel = _gpuModels[character.WeaponModel];
                if (!transparent || weaponModel.HasTransparentBatches)
                {
                    var weaponWorld = _frameWeaponWorlds[i]!.Value;
                    _gl.UniformMatrix4(_skinModelLocation, 1, false, (float*)&weaponWorld);
                    fixed (Matrix4x4* idPtr = _identityBones)
                        _gl.UniformMatrix4(_skinBonesLocation, 1, false, (float*)idPtr);
                    DrawGpuSkinnedModel(weaponModel, transparent);
                }
            }
        }
    }

    private void DrawGpuSkinnedModel(GpuSkinnedModel model, bool transparent)
    {
        for (var c = 0; c < model.Chunks.Length; c++)
        {
            var chunk = model.Chunks[c];
            _gl.BindVertexArray(chunk.Vao);
            for (var b = 0; b < chunk.Batches.Length; b++)
            {
                var batch = chunk.Batches[b];
                int alphaMode;
                if (!transparent)
                {
                    // Opaque pass: draw pure opaque batches normally (0), and solid cutout cores of transparent batches with depth write (1).
                    alphaMode = batch.Transparent ? 1 : 0;
                }
                else
                {
                    if (!batch.Transparent)
                        continue;
                    // Soft-blend pass: draw only semi-transparent edges (0.02 <= alpha < 0.5) over depth-tested geometry.
                    alphaMode = 2;
                }

                var useTexture = batch.Texture != null;
                var useNormalMap = _quality.UseNormalMaps && batch.NormalTexture != null && _textures.ContainsKey(batch.NormalTexture);
                _gl.Uniform1(_skinUseTextureLocation, useTexture ? 1 : 0);
                _gl.Uniform1(_skinUseNormalMapLocation, useNormalMap ? 1 : 0);
                _gl.Uniform1(_skinAlphaModeLocation, alphaMode);
                _gl.Uniform3(_skinColorFactorLocation, batch.ColorFactor.X, batch.ColorFactor.Y, batch.ColorFactor.Z);
                _gl.Uniform1(_skinAlphaFactorLocation, batch.AlphaFactor);
                _gl.Uniform3(_skinEmissiveFactorLocation, batch.EmissiveFactor.X, batch.EmissiveFactor.Y, batch.EmissiveFactor.Z);
                _gl.Uniform1(_skinRoughnessLocation, batch.RoughnessFactor);
                if (batch.Texture != null)
                {
                    _gl.ActiveTexture(TextureUnit.Texture0);
                    _gl.BindTexture(TextureTarget.Texture2D, _textures[batch.Texture]);
                }
                if (useNormalMap)
                {
                    _gl.ActiveTexture(TextureUnit.Texture1);
                    _gl.BindTexture(TextureTarget.Texture2D, _textures[batch.NormalTexture!]);
                    _gl.ActiveTexture(TextureUnit.Texture0);
                }
                _gl.DrawElements(PrimitiveType.Triangles, (uint)batch.IndexCount, DrawElementsType.UnsignedShort, (void*)(batch.FirstIndex * sizeof(ushort)));
            }
        }
    }

    private void DrawRoomBatch(LaboratoryMeshBatch batch)
    {
        var useTexture = batch.Texture != null;
        _gl.Uniform1(_roomUseTextureLocation, useTexture ? 1 : 0);
        _gl.Uniform1(_roomTransparentLocation, batch.Transparent ? 1 : 0);
        if (batch.Texture != null)
            _gl.BindTexture(TextureTarget.Texture2D, _textures[batch.Texture]);
        _gl.DrawArrays(PrimitiveType.Triangles, batch.FirstVertex, (uint)batch.VertexCount);
    }

    private void UploadSkinnedModel(LaboratorySkinnedModel model)
    {
        if (_gpuModels.ContainsKey(model))
            return;

        const uint stride = LaboratoryCharacterModel.SkinnedFloatsPerVertex * sizeof(float);
        var gpuChunks = new GpuSkinnedChunk[model.Chunks.Length];
        var hasTransparent = false;

        for (var i = 0; i < model.Chunks.Length; i++)
        {
            var chunk = model.Chunks[i];
            if (chunk.Batches.Any(b => b.Transparent))
                hasTransparent = true;

            var vao = _gl.GenVertexArray();
            var vbo = _gl.GenBuffer();
            var ibo = _gl.GenBuffer();
            _gl.BindVertexArray(vao);

            _gl.BindBuffer(BufferTargetARB.ArrayBuffer, vbo);
            fixed (float* vData = chunk.Vertices)
                _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(chunk.Vertices.Length * sizeof(float)), vData, BufferUsageARB.StaticDraw);

            _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, ibo);
            fixed (ushort* iData = chunk.Indices)
                _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(chunk.Indices.Length * sizeof(ushort)), iData, BufferUsageARB.StaticDraw);

            _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
            _gl.EnableVertexAttribArray(0);
            _gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, (void*)(3 * sizeof(float)));
            _gl.EnableVertexAttribArray(1);
            _gl.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, stride, (void*)(6 * sizeof(float)));
            _gl.EnableVertexAttribArray(2);
            _gl.VertexAttribPointer(3, 4, VertexAttribPointerType.Float, false, stride, (void*)(8 * sizeof(float)));
            _gl.EnableVertexAttribArray(3);
            _gl.VertexAttribPointer(4, 4, VertexAttribPointerType.Float, false, stride, (void*)(12 * sizeof(float)));
            _gl.EnableVertexAttribArray(4);

            _gl.BindVertexArray(0);
            _gl.BindBuffer(BufferTargetARB.ArrayBuffer, 0);
            _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, 0);

            gpuChunks[i] = new GpuSkinnedChunk(vao, vbo, ibo, chunk.Batches);
        }

        _gpuModels[model] = new GpuSkinnedModel(gpuChunks, hasTransparent);
    }

    private void LoadTextures(
        IReadOnlyList<LaboratoryCharacterTexture>? roomTextures,
        IReadOnlyList<LaboratoryCharacterTexture> assetTextures)
    {
        if (roomTextures is { Count: > 0 })
        {
            foreach (var roomTexture in roomTextures)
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
        foreach (var assetTexture in assetTextures)
        {
            var texture = _gl.GenTexture();
            _gl.BindTexture(TextureTarget.Texture2D, texture);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)(_quality.UseMipmaps ? TextureMinFilter.LinearMipmapLinear : TextureMinFilter.Linear));
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            fixed (byte* data = assetTexture.Pixels)
                _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba, (uint)assetTexture.Width, (uint)assetTexture.Height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, data);
            if (_quality.UseMipmaps)
                _gl.GenerateMipmap(TextureTarget.Texture2D);
            _textures.Add(assetTexture.Name, texture);
        }
        _gl.BindTexture(TextureTarget.Texture2D, 0);
    }

    private void UploadRoomTexture(string name, byte[] pixels, int width, int height)
    {
        var texture = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, texture);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.Repeat);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)(name == "wall" ? TextureWrapMode.ClampToEdge : TextureWrapMode.Repeat));
        fixed (byte* data = pixels)
            _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, data);
        _gl.GenerateMipmap(TextureTarget.Texture2D);
        _textures.Add(name, texture);
    }

    private uint CreateRoomProgram()
    {
        var vertexSource = "#version 330 core\n" + @"
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec2 aTexCoord;
layout (location = 2) in vec3 aColor;
uniform mat4 uView;
uniform mat4 uProjection;
out vec2 vTexCoord;
out vec3 vColor;
void main() {
    gl_Position = uProjection * uView * vec4(aPosition, 1.0);
    vTexCoord = aTexCoord;
    vColor = aColor;
}";
        var fragmentSource = CreateFragmentShaderSource();
        return LinkProgram(vertexSource, fragmentSource, "Laboratory");
    }

    private uint CreateSkinnedProgram()
    {
        var vertexSource = "#version 330 core\n" + @"
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec3 aNormal;
layout (location = 2) in vec2 aTexCoord;
layout (location = 3) in vec4 aJoints;
layout (location = 4) in vec4 aWeights;
uniform mat4 uView;
uniform mat4 uProjection;
uniform mat4 uModel;
uniform mat4 uBones[28];
out vec2 vTexCoord;
out vec3 vWorldPos;
out vec3 vWorldNormal;
void main() {
    mat4 skin = aWeights.x * uBones[int(aJoints.x + 0.5)]
              + aWeights.y * uBones[int(aJoints.y + 0.5)]
              + aWeights.z * uBones[int(aJoints.z + 0.5)]
              + aWeights.w * uBones[int(aJoints.w + 0.5)];
    vec4 worldPos = uModel * (skin * vec4(aPosition, 1.0));
    vWorldPos = worldPos.xyz;
    vWorldNormal = normalize((uModel * (skin * vec4(aNormal, 0.0))).xyz);
    vTexCoord = aTexCoord;
    gl_Position = uProjection * uView * worldPos;
}";
        var fragmentSource = CreateSkinnedFragmentShaderSource();
        return LinkProgram(vertexSource, fragmentSource, "Laboratory skinned");
    }

    private static string CreateFragmentShaderSource() => "#version 330 core\n" + @"
uniform sampler2D uTexture;
uniform bool uUseTexture;
uniform bool uTransparent;
in vec2 vTexCoord;
in vec3 vColor;
out vec4 FragColor;
void main() {
    vec4 texel = uUseTexture ? texture(uTexture, vTexCoord) : vec4(1.0);
    FragColor = vec4(vColor * texel.rgb, uTransparent ? texel.a : 1.0);
}";

    private static string CreateSkinnedFragmentShaderSource() => "#version 330 core\n" + @"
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
in vec2 vTexCoord;
in vec3 vWorldPos;
in vec3 vWorldNormal;
out vec4 FragColor;

vec3 perturbNormal(vec3 N, vec3 p, vec2 uv) {
    vec3 mapN = texture(uNormalTexture, uv).xyz * 2.0 - 1.0;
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

void main() {
    vec4 texel = uUseTexture ? texture(uTexture, vTexCoord) : vec4(1.0);
    float alpha = texel.a * uAlphaFactor;
    if (uAlphaMode == 1 && alpha < 0.5)
        discard;
    if (uAlphaMode == 2 && (alpha < 0.02 || alpha >= 0.5))
        discard;

    vec3 N = normalize(vWorldNormal);
    if (!gl_FrontFacing)
        N = -N;

    const vec3 keyLightDir = vec3(-0.3481553, 0.7957836, 0.4973647);
    vec3 baseAlbedo = uColorFactor * texel.rgb;

    if (uShaderQuality == 0) {
        float diffuse = 0.48 + 0.52 * max(0.0, dot(N, keyLightDir));
        vec3 lit = clamp(max(baseAlbedo * diffuse, uEmissiveFactor), 0.0, 1.0);
        FragColor = vec4(lit, uAlphaMode == 2 ? alpha : 1.0);
        return;
    }

    if (uShaderQuality >= 2 && uUseNormalMap) {
        N = perturbNormal(N, vWorldPos, vTexCoord);
    }

    vec3 V = normalize(uCameraPos - vWorldPos);
    const vec3 fillLightDir = vec3(0.6196, 0.3943, -0.6759);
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

    FragColor = vec4(lit, uAlphaMode == 2 ? alpha : 1.0);
}";

    private uint LinkProgram(string vertexSource, string fragmentSource, string label)
    {
        var vertex = CompileShader(ShaderType.VertexShader, vertexSource, label);
        var fragment = CompileShader(ShaderType.FragmentShader, fragmentSource, label);
        var program = _gl.CreateProgram();
        _gl.AttachShader(program, vertex);
        _gl.AttachShader(program, fragment);
        _gl.LinkProgram(program);
        _gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out var linked);
        _gl.DetachShader(program, vertex);
        _gl.DetachShader(program, fragment);
        _gl.DeleteShader(vertex);
        _gl.DeleteShader(fragment);
        if (linked == 0)
        {
            var log = _gl.GetProgramInfoLog(program);
            _gl.DeleteProgram(program);
            throw new InvalidOperationException($"{label} shader linking failed: {log}");
        }
        return program;
    }

    private uint CompileShader(ShaderType type, string source, string label)
    {
        var shader = _gl.CreateShader(type);
        _gl.ShaderSource(shader, source);
        _gl.CompileShader(shader);
        _gl.GetShader(shader, ShaderParameterName.CompileStatus, out var compiled);
        if (compiled != 0)
            return shader;
        var log = _gl.GetShaderInfoLog(shader);
        _gl.DeleteShader(shader);
        throw new InvalidOperationException($"{label} {type} compilation failed: {log}");
    }

    public void Dispose()
    {
        _loadCts.Cancel();
        _loadCts.Dispose();
        foreach (var texture in _textures.Values)
            _gl.DeleteTexture(texture);
        foreach (var model in _gpuModels.Values)
        {
            foreach (var chunk in model.Chunks)
            {
                _gl.DeleteBuffer(chunk.Ibo);
                _gl.DeleteBuffer(chunk.Vbo);
                _gl.DeleteVertexArray(chunk.Vao);
            }
        }
        _gl.DeleteBuffer(_roomVbo);
        _gl.DeleteVertexArray(_roomVao);
        _gl.DeleteProgram(_skinProgram);
        _gl.DeleteProgram(_roomProgram);
    }

    private readonly record struct GpuSkinnedChunk(uint Vao, uint Vbo, uint Ibo, LaboratorySkinnedBatch[] Batches);
    private sealed record GpuSkinnedModel(GpuSkinnedChunk[] Chunks, bool HasTransparentBatches);
}
